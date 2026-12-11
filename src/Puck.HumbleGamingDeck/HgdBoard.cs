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

    /// <summary>Initializes a new instance of the <see cref="HgdBoard"/> class over a fresh <see cref="HgdBoardMemory"/>,
    /// which installs a trainer at $7000 when the image has one.</summary>
    /// <param name="cartridge">The validated, immutable image.</param>
    /// <exception cref="ArgumentNullException"><paramref name="cartridge"/> is <see langword="null"/>.</exception>
    protected HgdBoard(HgdCartridge cartridge) {
        ArgumentNullException.ThrowIfNull(argument: cartridge);
        m_cartridge = cartridge;
        Memory = new(cartridge: cartridge);
        Wiring = HgdBoardMemory.HeaderWiring(mirroring: cartridge.Header.Mirroring);
    }

    /// <summary>Gets the decoded board header.</summary>
    public HgdCartridgeHeader Header => m_cartridge.Header;
    /// <summary>Gets the board's active-high interrupt request.</summary>
    public abstract bool Irq {
        get;
    }
    /// <summary>Gets whether the board times on bus edges. A machine calls <see cref="ObserveM2"/> and
    /// <see cref="ObservePpuAddress"/> and samples <see cref="Irq"/> only for a board that does, so one that times nothing
    /// pays for none of them; the value never changes.</summary>
    public abstract bool TimesOnEdges {
        get;
    }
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

    /// <summary>Reads the cartridge CPU window.</summary>
    /// <param name="address">The CPU address, from $4020 through $FFFF.</param>
    /// <param name="openBus">The previously driven CPU data bus.</param>
    /// <returns>The value driven by the board, or open bus when it drives nothing.</returns>
    public byte CpuRead(ushort address, byte openBus) =>
        CpuPeek(
            address: address,
            openBus: openBus
        );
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
    /// <see cref="TimesOnEdges"/>.</summary>
    /// <param name="address">The new PPU address.</param>
    /// <param name="masterTick">The transition's master tick.</param>
    public abstract void ObservePpuAddress(ushort address, ulong masterTick);
    /// <summary>Observes each CPU M2 edge for board timing, for a board with <see cref="TimesOnEdges"/>.</summary>
    /// <param name="high">The new M2 level.</param>
    /// <param name="masterHalfTick">The edge's elapsed time in half master ticks.</param>
    public abstract void ObserveM2(bool high, ulong masterHalfTick);
    /// <inheritdoc/>
    public abstract void SaveState(StateWriter writer);
    /// <inheritdoc/>
    public abstract void LoadState(StateReader reader);
}
