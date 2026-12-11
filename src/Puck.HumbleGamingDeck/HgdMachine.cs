namespace Puck.HumbleGamingDeck;

/// <summary>
/// The NTSC Deck driven one master tick at a time: the CPU and its DMA unit, the PPU and the console's nametable RAM, the
/// APU, two standard controllers, and the cartridge board. Within a master tick that ends both a PPU dot and a CPU cycle
/// the PPU dot comes first, so the CPU cycle sees the dot's effects; the NMI line follows the PPU after every dot and the
/// IRQ line, the board's and the APU's requests together, is sampled at every CPU cycle.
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

    /// <summary>Advances a cumulative budget of master ticks; previous manual stepping overshoot is carried. Ticks that end
    /// no dot and carry no M2 edge or read point are skipped as a run, which leaves the state stepping each through
    /// <see cref="StepMasterTick"/> would.</summary>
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
    // Whole CPU cycles from a falling edge, each the events StepMasterTick runs over its ticks in the same order: the
    // first dot, M2's rise, the second dot, the read point, the third dot, and the falling edge, whose board IRQ sample
    // comes before a dot that ends on the same tick (Clock.StepsWholeCycles holds that order for every phase).
    private void RunWholeCycles<TBoard>(ulong cycles) where TBoard : struct, IBoardTiming {
        var apu = Apu;
        var audio = Audio;
        var bus = Bus;
        var cpu = Cpu;
        var dma = Dma;
        var mapper = Bus.Mapper;
        var ppu = Ppu;
        var cpuDivider = ((ulong)Clock.CpuDivider);
        var ppuDivider = ((ulong)Clock.PpuDivider);
        var firstDot = (ppuDivider - ((ulong)Clock.PpuPhase));
        var riseHalfTick = ((2 * ((ulong)Clock.RiseTickInCycle)) - ((ulong)Clock.RiseHalfTickLead));
        var dotOnFall = (Clock.PpuPhase == 0);
        var start = Clock.MasterTicks;

        for (var cycle = 0UL; (cycle < cycles); ++cycle) {
            var tick = (start + (cycle * cpuDivider));
            bool boardIrq;

            ppu.StepDot(masterTick: (tick + firstDot));
            cpu.Nmi = ppu.NmiOutput;
            if (TBoard.Times) {
                mapper.ObserveM2(high: true, masterHalfTick: ((2 * tick) + riseHalfTick));
            }
            ppu.StepDot(masterTick: ((tick + firstDot) + ppuDivider));
            cpu.Nmi = ppu.NmiOutput;
            dma.Step(
                apu: apu,
                bus: bus,
                cpu: cpu
            );
            if (dotOnFall) {
                boardIrq = (TBoard.Times && mapper.Irq);
                ppu.StepDot(masterTick: ((tick + firstDot) + (2 * ppuDivider)));
                cpu.Nmi = ppu.NmiOutput;
            } else {
                ppu.StepDot(masterTick: ((tick + firstDot) + (2 * ppuDivider)));
                cpu.Nmi = ppu.NmiOutput;
                boardIrq = (TBoard.Times && mapper.Irq);
            }
            bus.CommitWrite();
            cpu.Irq = ((boardIrq && mapper.Irq) || apu.Irq);
            cpu.Nmi = ppu.NmiOutput;
            cpu.CompleteCycle();
            apu.StepCpuCycle();
            audio.Sample(apu: apu);
            if (TBoard.Times) {
                mapper.ObserveM2(high: false, masterHalfTick: (2 * (tick + cpuDivider)));
            }
        }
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

    /// <summary>Advances the reference clock one tick. M2's rise reaches the board half a tick before a dot that ends on
    /// the same tick; the cycle's transaction (the CPU's or the DMA unit's) runs at the read point in the middle of M2's
    /// high phase, after that tick's dot, and its write, if any, lands as M2 falls, followed by the interrupt sampling,
    /// the APU's cycle and the board's view of the falling edge.</summary>
    public void StepMasterTick() {
        var edge = Clock.StepTick(
            edgeHalfTick: out var edgeHalfTick,
            ppuDot: out var ppuDot
        );

        if (m_boardTimes && (edge == HgdM2Edge.Rising)) {
            Bus.Mapper.ObserveM2(high: true, masterHalfTick: edgeHalfTick);
        }

        // The board's IRQ output trails its inputs: a request raised by the address a dot drives, or by the write that
        // lands, on the tick M2 falls reaches the CPU's next sample, while an acknowledgement that lands then counts.
        // Only the falling tick samples it.
        var boardIrq = (m_boardTimes && (edge == HgdM2Edge.Falling) && Bus.Mapper.Irq);

        if (ppuDot) {
            Ppu.StepDot(masterTick: Clock.MasterTicks);
            Cpu.Nmi = Ppu.NmiOutput;
        }
        if (Clock.AtReadPoint) {
            Dma.Step(
                apu: Apu,
                bus: Bus,
                cpu: Cpu
            );
        }
        if (edge == HgdM2Edge.Falling) {
            Bus.CommitWrite();
            Cpu.Irq = ((boardIrq && Bus.Mapper.Irq) || Apu.Irq);
            Cpu.Nmi = Ppu.NmiOutput;
            Cpu.CompleteCycle();
            Apu.StepCpuCycle();
            Audio.Sample(apu: Apu);
            if (m_boardTimes) {
                Bus.Mapper.ObserveM2(high: false, masterHalfTick: edgeHalfTick);
            }
        }
    }
    /// <summary>Captures all components, including CPU latches and the master-clock phase.</summary>
    /// <returns>An independent snapshot with a complete section table.</returns>
    public HgdMachineSnapshot Snapshot() {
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
        Audio.Configure(sampleRate: Audio.SampleRate);
    }
}
