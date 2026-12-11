namespace Puck.HumbleGamingDeck;

/// <summary>
/// The NTSC Deck on a master clock: the CPU and its DMA unit, the PPU and the console's nametable RAM, the APU, two
/// standard controllers, and the cartridge board. Within a master tick that ends both a PPU dot and a CPU cycle the PPU
/// dot comes first, so the CPU cycle sees the dot's effects; the NMI line follows the PPU after every dot and the IRQ line,
/// the board's and the APU's requests together, is sampled at every CPU cycle. <see cref="StepMasterTick"/> is the
/// one-tick reference; <see cref="RunCycles"/> reaches the same state running whole CPU cycles with the PPU caught up
/// lazily.
/// </summary>
public sealed class HgdMachine : ISnapshotableMachine {
    private readonly HgdMachineIdentity m_identity;
    private readonly ISnapshotable[] m_components;
    private readonly bool m_boardTimes;
    private readonly bool m_wholeCycles;

    private readonly string[] m_componentNames = ["clock", "cpu", "dma", "bus", "ppu", "nametables", "apu", "controllers", "mapper"];
    private readonly StateWriter m_writer = new();

    /// <summary>Initializes a new instance of the <see cref="HgdMachine"/> class with independent mutable components.</summary>
    /// <param name="configuration">The image, model, and explicit power-up profile.</param>
    /// <exception cref="ArgumentNullException"><paramref name="configuration"/> is <see langword="null"/>.</exception>
    public HgdMachine(HgdMachineConfiguration configuration) {
        ArgumentNullException.ThrowIfNull(argument: configuration);

        Configuration = configuration;
        var mapper = configuration.Cartridge.CreateMapper();

        m_boardTimes = mapper.TimesOnEdges;

        Clock = new(configuration: configuration);
        m_wholeCycles = Clock.StepsWholeCycles;
        Nametables = new();
        Ppu = new(
            mapper: mapper,
            nametables: Nametables
        );
        Apu = new();
        Controllers = new();
        Dma = new();
        Bus = new(
            apu: Apu,
            controllers: Controllers,
            dma: Dma,
            mapper: mapper,
            ppu: Ppu,
            workRamFill: configuration.PowerOn.WorkRamFill
        );
        Cpu = new(
            bus: new HgdCpuBus(bus: Bus),
            model: configuration.Model
        );
        m_identity = HgdMachineIdentity.Compute(configuration: configuration);
        m_components = [Clock, Cpu, Dma, Bus, Ppu, Nametables, Apu, Controllers, mapper];
        ResumeTimelines();
    }

    /// <summary>Gets the machine's immutable execution inputs.</summary>
    public HgdMachineConfiguration Configuration {
        get;
    }
    /// <summary>Gets the master clock.</summary>
    public HgdClock Clock {
        get;
    }
    /// <summary>Gets the CPU and its resumable microsequencer.</summary>
    public HgdCpu<HgdCpuBus> Cpu {
        get;
    }
    /// <summary>Gets the NES CPU address map.</summary>
    public HgdSystemBus Bus {
        get;
    }
    /// <summary>Gets the picture processing unit.</summary>
    public HgdPpu Ppu {
        get;
    }
    /// <summary>Gets the console's nametable RAM.</summary>
    public HgdNametableRam Nametables {
        get;
    }
    /// <summary>Gets the audio processing unit.</summary>
    public HgdApu Apu {
        get;
    }
    /// <summary>Gets the controller ports.</summary>
    public HgdControllers Controllers {
        get;
    }
    /// <summary>Gets the DMA unit.</summary>
    public HgdDma Dma {
        get;
    }
    /// <summary>Gets the number of frames whose vertical blank has begun since power-on.</summary>
    public long FrameIndex => Ppu.FrameIndex;

    /// <summary>Gets the presentation-side audio stage, disabled until configured; it is not machine state.</summary>
    public HgdAudioOutput Audio {
        get;
    } = new();

    /// <summary>Gets the completed master-tick count.</summary>
    public ulong MasterTicks => Clock.MasterTicks;

    /// <summary>Advances a cumulative budget of master ticks; previous manual stepping overshoot is carried. Every
    /// component ends where stepping each tick through <see cref="StepMasterTick"/> would leave it: whole CPU cycles run
    /// with the PPU caught up only before what can observe or change it, and the ticks that end no dot and carry no M2
    /// edge or read point are skipped as a run.</summary>
    /// <param name="masterTicks">The master-tick budget, independent of instruction boundaries.</param>
    /// <exception cref="OverflowException">The accumulated run target exceeds <see cref="ulong.MaxValue"/>.</exception>
    public void RunCycles(ulong masterTicks) {
        Clock.AddBudget(masterTicks: masterTicks);
        // Up to the next falling edge tick by tick, then whole CPU cycles, then the rest of the budget tick by tick.
        while (Clock.CpuPhase != 0) {
            if (!StepEventTick()) {
                return;
            }
        }
        if (m_wholeCycles) {
            var cycles = ((Clock.RunTargetCycles - Clock.MasterTicks) / ((ulong)Clock.CpuDivider));

            if (cycles != 0) {
                if (m_boardTimes) {
                    RunWholeCycles<TimedBoard>(cycles: cycles);
                } else {
                    RunWholeCycles<UntimedBoard>(cycles: cycles);
                }
            }
        }
        while (StepEventTick()) { }
    }
    // Steps the next tick that does anything, after the quiet ticks before it; false, having stepped nothing, when the
    // run target is reached first.
    private bool StepEventTick() {
        Clock.SkipQuietTicks();
        if (Clock.MasterTicks >= Clock.RunTargetCycles) {
            return false;
        }
        StepMasterTick();

        return true;
    }
    // Whole CPU cycles from a falling edge, with the PPU left behind the CPU and caught up only before what can observe
    // or change it, which leaves every component where StepMasterTick over the same ticks would:
    // - the bus catches the PPU up before a PPU register access and before a board access that reaches what the PPU
    //   drives (HgdSystemBus.Now is the transaction's tick: the read point, or the falling edge a write lands on), and a
    //   dot ending on that tick precedes the transaction there;
    // - NMI output moves without a register access only on the dots that set and clear the vertical-blank flag, so a
    //   falling edge at or past the next of them catches the PPU up before sampling it;
    // - the board's IRQ is steady for HgdBoard.IrqSteadyCycles falling edges after the point the PPU last reached when it
    //   was read, unless a CPU write reaches the board; past them it is sampled exactly, before the falling tick's dot
    //   and after the write that lands on it, as StepMasterTick samples it;
    // - the board receives M2's edges as closed forms (HgdBoard.CatchUpM2) when it observes an address or a write;
    // - the falling edge sets the CPU's NMI input from the caught-up output, so the per-dot copies StepMasterTick makes
    //   between falling edges, which only a falling edge reads, need no counterpart.
    // The clock's whole-cycle order (Clock.StepsWholeCycles) puts the read point after the cycle's second dot and the
    // falling edge after its third.
    private void RunWholeCycles<TBoard>(ulong cycles) where TBoard : struct, IBoardTiming {
        var apu = Apu;
        var audio = Audio;
        var bus = Bus;
        var cpu = Cpu;
        var dma = Dma;
        var mapper = Bus.Mapper;
        var ppu = Ppu;
        var cpuDivider = ((ulong)Clock.CpuDivider);
        var readTick = ((ulong)Clock.ReadTickInCycle);
        var start = Clock.MasterTicks;
        var nmiTick = ppu.NextVblankEdgeTick;
        var irqSteady = (TBoard.Times ? mapper.IrqSteadyCycles : long.MaxValue);
        // The board's IRQ line as last read with the PPU caught up, which it holds while irqSteady stays positive.
        var irqLine = (TBoard.Times && mapper.Irq);
        var boardWrites = bus.BoardWrites;

        for (var cycle = 0UL; (cycle < cycles); ++cycle) {
            var tick = (start + (cycle * cpuDivider));
            var fall = (tick + cpuDivider);
            var irqBefore = false;

            bus.Now = (tick + readTick);
            dma.Step(
                apu: apu,
                bus: bus,
                cpu: cpu
            );
            if (TBoard.Times) {
                if (irqSteady <= 0) {
                    ppu.CatchUp(throughTick: (fall - 1));
                    irqLine = mapper.Irq;
                }
                irqBefore = irqLine;
            }
            bus.Now = fall;
            bus.CommitWrite();
            if (TBoard.Times) {
                var exact = ((irqSteady <= 0) || (bus.BoardWrites != boardWrites));

                if (exact) {
                    ppu.CatchUp(throughTick: fall);
                    boardWrites = bus.BoardWrites;
                    irqLine = mapper.Irq;
                    irqSteady = mapper.IrqSteadyCycles;
                } else {
                    --irqSteady;
                }
                cpu.Irq = ((irqBefore && irqLine) || apu.Irq);
            } else {
                cpu.Irq = apu.Irq;
            }
            if (fall >= nmiTick) {
                ppu.CatchUp(throughTick: fall);
                nmiTick = ppu.NextVblankEdgeTick;
            }
            cpu.Nmi = ppu.NmiOutput;
            cpu.CompleteCycle();
            apu.StepCpuCycle();
            audio.Sample(apu: apu);
        }
        ppu.CatchUp(throughTick: (start + (cycles * cpuDivider)));
        Clock.AdvanceCycles(cycles: cycles);
    }

    private interface IBoardTiming {
        static abstract bool Times {
            get;
        }
    }
    private readonly struct TimedBoard : IBoardTiming {
        public static bool Times => true;
    }
    private readonly struct UntimedBoard : IBoardTiming {
        public static bool Times => false;
    }

    /// <summary>Advances the reference clock one tick. A dot that ends on the tick comes first; the cycle's transaction
    /// (the CPU's or the DMA unit's) runs at the read point in the middle of M2's high phase, after that tick's dot, and
    /// its write, if any, lands as M2 falls, followed by the interrupt sampling and the APU's cycle. The board receives
    /// M2's edges when it next observes an address or a write (<see cref="HgdBoard.CatchUpM2"/>).</summary>
    public void StepMasterTick() {
        var edge = Clock.StepTick(
            edgeHalfTick: out _,
            ppuDot: out var ppuDot
        );
        var tick = Clock.MasterTicks;

        // The board's IRQ output trails its inputs: a request raised by the address a dot drives, or by the write that
        // lands, on the tick M2 falls reaches the CPU's next sample, while an acknowledgement that lands then counts.
        // Only the falling tick samples it.
        var boardIrq = (m_boardTimes && (edge == HgdM2Edge.Falling) && Bus.Mapper.Irq);

        if (ppuDot) {
            Ppu.StepDot(masterTick: tick);
            Cpu.Nmi = Ppu.NmiOutput;
        }
        if (Clock.AtReadPoint) {
            Bus.Now = tick;
            Dma.Step(
                apu: Apu,
                bus: Bus,
                cpu: Cpu
            );
        }
        if (edge == HgdM2Edge.Falling) {
            Bus.Now = tick;
            Bus.CommitWrite();
            Cpu.Irq = ((boardIrq && Bus.Mapper.Irq) || Apu.Irq);
            Cpu.Nmi = Ppu.NmiOutput;
            Cpu.CompleteCycle();
            Apu.StepCpuCycle();
            Audio.Sample(apu: Apu);
        }
    }
    /// <summary>Captures all components, including CPU latches and the master-clock phase.</summary>
    /// <returns>An independent snapshot with a complete section table.</returns>
    public HgdMachineSnapshot Snapshot() {
        SettleEdges();

        var capture = new SnapshotCapture(
            sectionCount: m_components.Length,
            writer: m_writer
        );

        capture.Save(
            components: m_components,
            names: m_componentNames
        );

        return new(identity: m_identity, takenAt: MasterTicks, image: capture.Finish());
    }
    /// <summary>Restores a capture whose image, model, profile, and layout match this machine.</summary>
    /// <param name="snapshot">The capture to restore.</param>
    /// <exception cref="ArgumentNullException">The snapshot is null.</exception>
    /// <exception cref="InvalidOperationException">Identity or serialized length does not match.</exception>
    /// <exception cref="InvalidDataException">A serialized component position is outside its valid range.</exception>
    public void Restore(HgdMachineSnapshot snapshot) {
        ArgumentNullException.ThrowIfNull(argument: snapshot);
        snapshot.RestoreInto(
            expected: m_identity,
            identityFields: "configuration, model, power-on profile, image hashes",
            machine: this
        );
    }
    /// <inheritdoc/>
    public void SerializeState(StateWriter writer) {
        SettleEdges();
        foreach (var component in m_components) {
            component.SaveState(writer: writer);
        }
    }
    /// <inheritdoc/>
    /// <remarks>Restoration discards queued presentation audio and starts a fresh stream at the configured rate.</remarks>
    /// <exception cref="InvalidOperationException">The reader does not contain a complete machine state.</exception>
    /// <exception cref="InvalidDataException">A serialized component position is outside its valid range.</exception>
    public void RestoreState(StateReader reader) {
        foreach (var component in m_components) {
            component.LoadState(reader: reader);
        }
        ResumeTimelines();
        Audio.Configure(sampleRate: Audio.SampleRate);
    }

    // The board's M2 edges and the PPU's dots on the master clock are derived from the clock, never serialized: set them
    // from it at power-on and after a restore, with every edge of the completed ticks delivered.
    private void ResumeTimelines() {
        Bus.Mapper.ConfigureM2(
            fallResidue: Clock.M2FallResidue,
            period: Clock.M2Period,
            riseResidue: Clock.M2RiseResidue
        );
        Bus.Mapper.ResumeM2(masterHalfTick: ((2 * Clock.MasterTicks) + 1));
        Ppu.ResumeDots(
            dotTicks: Clock.PpuDivider,
            nextDotTick: Clock.NextDotTick
        );
    }
    // Delivers the board every M2 edge of the completed ticks, which its serialized state includes.
    private void SettleEdges() =>
        Bus.Mapper.CatchUpM2(masterHalfTick: ((2 * Clock.MasterTicks) + 1));
}
