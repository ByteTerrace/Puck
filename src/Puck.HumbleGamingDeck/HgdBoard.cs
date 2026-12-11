namespace Puck.HumbleGamingDeck;

/// <summary>
/// A cartridge board: its bus transactions, edge observations and complete mutable state, over what every implemented
/// board shares: the validated image, its one <see cref="HgdBoardMemory"/>, and the PPU window below $3F00, which reads
/// and writes pattern memory through the board's mapped windows and routes a nametable access by the board's current
/// <see cref="Wiring"/>. A board adds its CPU window, its bank registers and its state. The PPU and the CPU bus call the
/// PPU window's members directly, without a virtual call.
/// </summary>
public abstract class HgdBoard : ISnapshotable {
    private readonly HgdCartridge m_cartridge;
    private readonly bool m_readsPrgWindows;

    // M2's edges: every edge with a half tick below m_m2Cursor has been applied. The NTSC Deck at alignment zero rises at
    // half tick 9 and falls at 24 of every 24; a machine configures its own (ConfigureM2).
    private ulong m_m2Cursor = 1UL;
    private ulong m_m2Period = 24UL;
    private ulong m_riseResidue = 9UL;
    private ulong m_fallResidue;
    // m_m2Cursor modulo m_m2Period, kept so a catch-up needs no division for the span's start.
    private ulong m_cursorPhase = 1UL;

    /// <summary>Initializes a new instance of the <see cref="HgdBoard"/> class over a fresh <see cref="HgdBoardMemory"/>,
    /// which installs a trainer at $7000 when the image has one.</summary>
    /// <param name="cartridge">The validated, immutable image.</param>
    /// <param name="readsPrgWindows">Whether a read of $8000-$FFFF is the PRG byte the mapped windows hold, with no other
    /// effect, as on every implemented board; a board that decodes that range otherwise passes <see langword="false"/>
    /// and reads it through <see cref="CpuPeek"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="cartridge"/> is <see langword="null"/>.</exception>
    protected HgdBoard(HgdCartridge cartridge, bool readsPrgWindows = true) {
        ArgumentNullException.ThrowIfNull(argument: cartridge);
        m_cartridge = cartridge;
        m_readsPrgWindows = readsPrgWindows;
        Memory = new(cartridge: cartridge);
        Wiring = HgdBoardMemory.HeaderWiring(mirroring: cartridge.Header.Mirroring);
    }

    /// <summary>Gets the decoded board header.</summary>
    public HgdCartridgeHeader Header => m_cartridge.Header;
    /// <summary>Gets the board's active-high interrupt request.</summary>
    public abstract bool Irq {
        get;
    }
    /// <summary>Gets whether the board times on bus edges. A machine calls <see cref="ObservePpuAddress"/> and samples
    /// <see cref="Irq"/> only for a board that does, so one that times nothing pays for neither; the value never
    /// changes.</summary>
    public abstract bool TimesOnEdges {
        get;
    }
    /// <summary>Gets the lowest CPU address whose read can depend on what the PPU last drove, or $10000 when none can: a
    /// machine that lets the PPU lag the CPU brings it up to date before such a read. The value never changes.</summary>
    public virtual int PpuReadFloor => 0x10000;
    /// <summary>Gets the lowest CPU address whose write can change what the PPU reads or drives, the IRQ line, or
    /// anything that counts M2 edges, or $10000 when none can: a machine that lets the PPU lag the CPU brings it, and the
    /// board's M2 edges, up to date before such a write. The value never changes.</summary>
    public virtual int PpuWriteFloor => 0x4020;
    /// <summary>Gets the number of further CPU cycles, counted in M2 falling edges, through which <see cref="Irq"/>
    /// certainly holds its value whatever the PPU drives, as long as no CPU write reaches the board: a lower bound a
    /// machine that lets the PPU lag uses to sample the line without bringing the PPU up to date. It is
    /// <see cref="long.MaxValue"/> for a board whose line only a CPU write can move.</summary>
    public virtual long IrqSteadyCycles => long.MaxValue;
    /// <summary>Gets the half master tick before which every M2 edge has reached the board.</summary>
    public ulong M2HalfTick => m_m2Cursor;
    /// <summary>Gets the battery-backed RAM a save file persists, empty when the board keeps none.</summary>
    /// <remarks>The save contains declared PRG NVRAM followed by CHR NVRAM; volatile RAM is excluded.</remarks>
    public Span<byte> BatteryRam => Memory.BatteryRam;

    /// <summary>Gets the board's memory, which owns every RAM byte and the ROM windows.</summary>
    protected HgdBoardMemory Memory {
        get;
    }
    /// <summary>Gets or sets how the board drives CIRAM A10. A board with a register that changes the wiring sets it where
    /// that register changes and after it loads state, so a nametable access never recomputes it.</summary>
    protected HgdNametableWiring Wiring {
        get;
        set;
    }

    /// <summary>Reads the cartridge CPU window, $8000-$FFFF straight from the mapped PRG windows unless the board was
    /// constructed to read that range through <see cref="CpuPeek"/>.</summary>
    /// <param name="address">The CPU address, from $4020 through $FFFF.</param>
    /// <param name="openBus">The previously driven CPU data bus.</param>
    /// <returns>The value driven by the board, or open bus when it drives nothing.</returns>
    public byte CpuRead(ushort address, byte openBus) =>
        (((address >= 0x8000) && m_readsPrgWindows)
            ? Memory.ReadPrg(address: address)
            : CpuPeek(
                address: address,
                openBus: openBus
            ));
    /// <summary>Peeks the cartridge CPU window without changing board state.</summary>
    /// <param name="address">The CPU address.</param>
    /// <param name="openBus">The undriven value.</param>
    /// <returns>The current mapped byte.</returns>
    public abstract byte CpuPeek(ushort address, byte openBus);
    /// <summary>Writes the cartridge CPU window.</summary>
    /// <param name="address">The CPU address.</param>
    /// <param name="value">The driven data byte.</param>
    public abstract void CpuWrite(ushort address, byte value);
    /// <summary>Reads the PPU window: pattern memory below $2000 and the nametables from $2000, which the board routes to
    /// a page of the console's nametable RAM or to memory of its own.</summary>
    /// <param name="address">The fourteen-bit PPU address, below $3F00.</param>
    /// <param name="nametables">The console's nametable RAM, whose page the board selects.</param>
    /// <returns>The byte the board drives.</returns>
    public byte PpuRead(ushort address, HgdNametableRam nametables) =>
        Memory.ReadPpu(
            address: address,
            nametables: nametables,
            wiring: Wiring
        );
    /// <summary>Reads the PPU window without clocking board logic.</summary>
    /// <param name="address">The fourteen-bit PPU address, below $3F00.</param>
    /// <param name="nametables">The console's nametable RAM, whose page the board selects.</param>
    /// <returns>The byte the board would drive.</returns>
    public byte PpuPeek(ushort address, HgdNametableRam nametables) =>
        PpuRead(
            address: address,
            nametables: nametables
        );
    /// <summary>Writes the PPU window.</summary>
    /// <param name="address">The fourteen-bit PPU address, below $3F00.</param>
    /// <param name="value">The data byte.</param>
    /// <param name="nametables">The console's nametable RAM, whose page the board selects.</param>
    public void PpuWrite(ushort address, byte value, HgdNametableRam nametables) =>
        Memory.WritePpu(
            address: address,
            nametables: nametables,
            value: value,
            wiring: Wiring
        );
    /// <summary>Observes each PPU address-line transition independently of a memory read, for a board with
    /// <see cref="TimesOnEdges"/>. Every M2 edge before the transition reaches the board first: the rises up to and
    /// including <paramref name="masterTick"/>'s and the falls before it, since a dot follows M2's rise on its tick and
    /// precedes its fall.</summary>
    /// <param name="address">The new PPU address.</param>
    /// <param name="masterTick">The master tick of the dot, or of the CPU access, that drives the address.</param>
    public abstract void ObservePpuAddress(ushort address, ulong masterTick);
    /// <summary>Sets where M2's edges fall: one rise and one fall every <paramref name="period"/> half master ticks, at
    /// the given residues. A board starts with the NTSC Deck's edges at alignment zero.</summary>
    /// <param name="period">The half master ticks in one CPU cycle; positive.</param>
    /// <param name="riseResidue">The rising edges' half tick modulo the period.</param>
    /// <param name="fallResidue">The falling edges' half tick modulo the period.</param>
    /// <exception cref="ArgumentOutOfRangeException">The period is zero, or a residue is not below it.</exception>
    public void ConfigureM2(ulong period, ulong riseResidue, ulong fallResidue) {
        ArgumentOutOfRangeException.ThrowIfZero(value: period);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: riseResidue, other: period);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: fallResidue, other: period);
        m_m2Period = period;
        m_riseResidue = riseResidue;
        m_fallResidue = fallResidue;
        m_cursorPhase = (m_m2Cursor % period);
    }
    /// <summary>Delivers every M2 edge before a half master tick, in order, exactly as observing each as it happened
    /// would; an edge already delivered is not delivered again.</summary>
    /// <param name="masterHalfTick">The half master tick before which every edge has happened: twice the master tick
    /// of a CPU write landing as M2 falls, or twice a completed tick plus one.</param>
    public void CatchUpM2(ulong masterHalfTick) {
        if (masterHalfTick <= m_m2Cursor) {
            return;
        }

        var length = (masterHalfTick - m_m2Cursor);
        var period = m_m2Period;
        var toRise = Wrap(value: ((m_riseResidue + period) - m_cursorPhase), period: period);
        var toFall = Wrap(value: ((m_fallResidue + period) - m_cursorPhase), period: period);

        m_m2Cursor = masterHalfTick;
        m_cursorPhase = Reduce(value: (m_cursorPhase + length), period: period);
        AdvanceM2(
            fallFirst: (toFall < toRise),
            falls: EdgesWithin(distance: toFall, length: length, period: period),
            rises: EdgesWithin(distance: toRise, length: length, period: period)
        );
    }
    /// <summary>Takes every M2 edge before a half master tick as already delivered, the position a restore resumes
    /// from.</summary>
    /// <param name="masterHalfTick">The half master tick before which every edge has happened.</param>
    public void ResumeM2(ulong masterHalfTick) {
        m_m2Cursor = masterHalfTick;
        m_cursorPhase = (masterHalfTick % m_m2Period);
    }
    /// <inheritdoc/>
    public abstract void SaveState(StateWriter writer);
    /// <inheritdoc/>
    public abstract void LoadState(StateReader reader);

    /// <summary>Applies the M2 edges of a span of half master ticks during which the PPU drove no address the board
    /// observes, so any state the edges move is a closed form of their counts and order: they alternate, a rise and a
    /// fall each period.</summary>
    /// <param name="rises">The rising edges in the span.</param>
    /// <param name="falls">The falling edges in the span.</param>
    /// <param name="fallFirst">Whether the span's first edge, if it holds any, is a fall.</param>
    protected virtual void AdvanceM2(ulong rises, ulong falls, bool fallFirst) { }

    // The edges, one every period starting distance in, within a span of length half ticks.
    private static ulong EdgesWithin(ulong distance, ulong length, ulong period) {
        if (length <= distance) {
            return 0UL;
        }

        var rest = ((length - 1UL) - distance);

        return ((rest < period) ? 1UL : (1UL + Quotient(value: rest, period: period)));
    }
    // A span between a board's observations is a few periods, so short quotients count by subtraction; a long one, as
    // at the end of a frame, divides.
    private static ulong Quotient(ulong value, ulong period) {
        if (value >= (8UL * period)) {
            return (value / period);
        }

        var quotient = 0UL;

        for (; (value >= period); value -= period) {
            ++quotient;
        }

        return quotient;
    }
    private static ulong Reduce(ulong value, ulong period) =>
        (value - (Quotient(value: value, period: period) * period));
    // A value below twice the period, reduced below it.
    private static ulong Wrap(ulong value, ulong period) =>
        ((value >= period) ? (value - period) : value);
}
