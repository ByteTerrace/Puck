using System.Runtime.CompilerServices;

namespace Puck.HumbleGamingDeck;

/// <summary>
/// The CPU address map and its data-bus latch: 2 KiB of work RAM mirrored through $1FFF, the PPU's eight registers
/// mirrored through $3FFF, the APU and I/O registers at $4000-$4017, and the cartridge from $4020. The latch holds the
/// last value driven on the data bus, which a read of anything that drives nothing returns. A $4015 read is internal to
/// the 2A03 and leaves the latch as it was.
/// https://www.nesdev.org/wiki/CPU_memory_map and https://www.nesdev.org/wiki/Open_bus_behavior
/// </summary>
public sealed class HgdSystemBus : ISnapshotable {
    private readonly byte[] m_workRam = new byte[2048];
    private readonly HgdPpu m_ppu;
    private readonly HgdApu m_apu;
    private readonly HgdControllers m_controllers;
    private readonly HgdDma m_dma;

    private readonly int m_boardReadFloor;
    private readonly int m_boardWriteFloor;

    private byte m_openBus;
    private bool m_writePending;
    private ushort m_pendingAddress;
    private byte m_pendingValue;

    /// <summary>Initializes a new instance of the <see cref="HgdSystemBus"/> class with deterministic work RAM.</summary>
    /// <param name="mapper">The machine's independently owned cartridge board.</param>
    /// <param name="ppu">The PPU behind $2000-$3FFF.</param>
    /// <param name="apu">The APU behind $4000-$4013, $4015 and $4017 writes.</param>
    /// <param name="controllers">The controller ports behind $4016 and $4017.</param>
    /// <param name="dma">The DMA unit a $4014 write starts.</param>
    /// <param name="workRamFill">The power-up byte for all 2 KiB of work RAM.</param>
    /// <exception cref="ArgumentNullException">Any component is <see langword="null"/>.</exception>
    public HgdSystemBus(HgdBoard mapper, HgdPpu ppu, HgdApu apu, HgdControllers controllers, HgdDma dma, byte workRamFill = 0) {
        ArgumentNullException.ThrowIfNull(argument: mapper);
        ArgumentNullException.ThrowIfNull(argument: ppu);
        ArgumentNullException.ThrowIfNull(argument: apu);
        ArgumentNullException.ThrowIfNull(argument: controllers);
        ArgumentNullException.ThrowIfNull(argument: dma);

        Mapper = mapper;
        m_ppu = ppu;
        m_apu = apu;
        m_controllers = controllers;
        m_dma = dma;
        m_boardReadFloor = mapper.PpuReadFloor;
        m_boardWriteFloor = mapper.PpuWriteFloor;
        m_workRam.AsSpan().Fill(value: workRamFill);
    }

    /// <summary>Gets the board that owns $4020-$FFFF.</summary>
    public HgdBoard Mapper {
        get;
    }
    /// <summary>Gets or sets the master tick the current transaction lands on: a read's read point, or the falling edge a
    /// write lands on. A PPU register access, and a board access that reaches what the PPU drives, first brings the PPU
    /// up through this tick (<see cref="HgdPpu.CatchUp"/>), and a board write brings the board's M2 edges up to it.</summary>
    public ulong Now {
        get;
        set;
    }
    /// <summary>Gets the last value driven on the CPU data bus.</summary>
    public byte OpenBus => m_openBus;

    /// <summary>Reads one byte from the CPU address map with every side effect the read has.</summary>
    /// <param name="address">The CPU address.</param>
    /// <returns>The data-bus value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte Read(ushort address) {
        // The cartridge first: every opcode and operand fetch from ROM lands there.
        if (address >= 0x4020) {
            if (address >= m_boardReadFloor) {
                m_ppu.CatchUp(throughTick: Now);
            }
            m_openBus = Mapper.CpuRead(
                address: address,
                openBus: m_openBus
            );
        } else if (address < 0x2000) {
            m_openBus = m_workRam[address & 0x7FF];
        } else {
            return ReadRegister(address: address);
        }

        return m_openBus;
    }
    private byte ReadRegister(ushort address) {
        if (address < 0x4000) {
            m_ppu.CatchUp(throughTick: Now);
            m_openBus = m_ppu.ReadRegister(register: address);
        } else if (address == 0x4015) {
            return m_apu.ReadStatus(openBus: m_openBus);
        } else if (address == 0x4016) {
            m_openBus = m_controllers.Read(
                openBus: m_openBus,
                port: 0
            );
        } else if (address == 0x4017) {
            m_openBus = m_controllers.Read(
                openBus: m_openBus,
                port: 1
            );
        }

        return m_openBus;
    }
    /// <summary>Writes one byte; the value stays on the data bus whether or not anything decodes the address.</summary>
    /// <param name="address">The CPU address.</param>
    /// <param name="value">The driven data byte.</param>
    public void Write(ushort address, byte value) {
        m_openBus = value;
        if (address < 0x2000) {
            m_workRam[address & 0x7FF] = value;
        } else if (address < 0x4000) {
            m_ppu.CatchUp(throughTick: Now);
            m_ppu.WriteRegister(
                register: address,
                value: value
            );
        } else if (address == 0x4014) {
            m_dma.RequestObjectMemory(page: value);
        } else if (address == 0x4016) {
            m_controllers.Write(value: value);
        } else if (address <= 0x4017) {
            m_apu.WriteRegister(
                address: address,
                value: value
            );
        } else if (address >= 0x4020) {
            // Invariant: the board's M2 edges never run ahead of the PPU's next dot, whose address observation would
            // otherwise find edges applied at the wrong A12 level; the PPU comes up to the write before the edges do.
            if (address >= m_boardWriteFloor) {
                m_ppu.CatchUp(throughTick: Now);
                Mapper.CatchUpM2(masterHalfTick: (2 * Now));
                BoardWrites++;
            }
            Mapper.CpuWrite(
                address: address,
                value: value
            );
        }
    }
    /// <summary>Gets or sets the count of writes that reached the board at or above its <see cref="HgdBoard.PpuWriteFloor"/>,
    /// which a machine compares to notice one: it is not machine state.</summary>
    public uint BoardWrites {
        get;
        set;
    }
    /// <summary>Holds a CPU-cycle write until M2 falls, when <see cref="CommitWrite"/> lands it; the cycle's transaction
    /// runs earlier, at the read point.</summary>
    /// <param name="address">The CPU address.</param>
    /// <param name="value">The driven data byte.</param>
    public void PostWrite(ushort address, byte value) {
        m_writePending = true;
        m_pendingAddress = address;
        m_pendingValue = value;
    }
    /// <summary>Lands the write <see cref="PostWrite"/> holds, if any, with every side effect <see cref="Write"/> has.</summary>
    public void CommitWrite() {
        if (!m_writePending) {
            return;
        }

        m_writePending = false;
        Write(
            address: m_pendingAddress,
            value: m_pendingValue
        );
    }
    /// <summary>Peeks without changing the data bus or any component's state.</summary>
    /// <param name="address">The CPU address.</param>
    /// <returns>The byte a read would return now.</returns>
    public byte Peek(ushort address) {
        if (address < 0x2000) {
            return m_workRam[address & 0x7FF];
        }
        if (address < 0x4000) {
            return m_ppu.PeekRegister(register: address);
        }

        return address switch {
            0x4015 => m_apu.PeekStatus(openBus: m_openBus),
            0x4016 => m_controllers.Peek(
                openBus: m_openBus,
                port: 0
            ),
            0x4017 => m_controllers.Peek(
                openBus: m_openBus,
                port: 1
            ),
            >= 0x4020 => Mapper.CpuPeek(
                address: address,
                openBus: m_openBus
            ),
            _ => m_openBus,
        };
    }
    /// <summary>Stores a byte in work RAM without driving the data bus, a debugger's write outside replay.</summary>
    /// <param name="address">The CPU address; only $0000-$1FFF reaches work RAM, and any other address is ignored.</param>
    /// <param name="value">The byte to store.</param>
    public void Poke(ushort address, byte value) {
        if (address < 0x2000) {
            m_workRam[address & 0x7FF] = value;
        }
    }
    /// <inheritdoc/>
    public void SaveState(StateWriter writer) =>
        TransferState(transfer: new StateSaveTransfer(writer: writer));
    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">The reader does not contain complete work RAM and open-bus
    /// state.</exception>
    public void LoadState(StateReader reader) =>
        TransferState(transfer: new StateLoadTransfer(reader: reader));

    private void TransferState<TTransfer>(TTransfer transfer) where TTransfer : struct, IStateTransfer {
        transfer.Block(values: m_workRam.AsSpan());
        transfer.Byte(value: ref m_openBus);
        transfer.Boolean(value: ref m_writePending);
        transfer.UInt16(value: ref m_pendingAddress);
        transfer.Byte(value: ref m_pendingValue);
    }
}
/// <summary>The statically specialized CPU adapter for the NES address map.</summary>
public readonly struct HgdCpuBus : IHgdCpuBus {
    private readonly HgdSystemBus m_bus;

    /// <summary>Initializes a new instance of the <see cref="HgdCpuBus"/> struct over the machine's bus.</summary>
    /// <param name="bus">The bus whose reads and writes it forwards.</param>
    /// <exception cref="ArgumentNullException"><paramref name="bus"/> is <see langword="null"/>.</exception>
    public HgdCpuBus(HgdSystemBus bus) {
        ArgumentNullException.ThrowIfNull(argument: bus);

        m_bus = bus;
    }

    /// <inheritdoc/>
    public byte Read(ushort address) =>
        m_bus.Read(address: address);
    /// <inheritdoc/>
    /// <remarks>The write lands as M2 falls; see <see cref="HgdSystemBus.PostWrite"/>.</remarks>
    public void Write(ushort address, byte value) =>
        m_bus.PostWrite(
            address: address,
            value: value
        );
}
