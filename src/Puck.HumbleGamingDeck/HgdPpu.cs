namespace Puck.HumbleGamingDeck;

/// <summary>
/// The RP2C02G picture processing unit: one dot per call, 341 dots on each of 262 lines, with the pre-render line one dot
/// shorter on odd frames while rendering is enabled. It owns the eight CPU-visible registers and their internal scroll
/// latches (<c>v</c>, <c>t</c>, fine X and the write toggle), the read buffer and I/O latch, palette RAM, primary and
/// secondary object memory, and the background and sprite pipelines, and it writes one nine-bit pixel code per visible
/// dot: six palette bits and the three emphasis bits. Every memory access below $3F00 goes through the cartridge board,
/// which also observes each address the PPU drives.
/// <para>
/// A CPU access lands between two dots: a read at the cycle's read point, a write as M2 falls. The rendering pipeline
/// sees a $2001 write two dots after it lands; the second write to $2006 reaches <c>v</c> at once, and the I/O latch holds
/// its value without decaying. Those last refinements belong to the NTSC accuracy work that pins them against the PPU test
/// suites.
/// </para>
/// </summary>
public sealed partial class HgdPpu : ISnapshotable {
    /// <summary>The visible picture's width in pixels.</summary>
    public const int Width = 256;
    /// <summary>The visible picture's height in lines.</summary>
    public const int Height = 240;

    private const int DotsPerLine = 341;
    private const int LastDot = (DotsPerLine - 1);
    private const int PreRenderLine = 261;
    private const int VblankLine = 241;
    // Toggling rendering takes effect about three to four dots after the CPU's write cycle begins; the write lands as M2
    // falls, two dots before the pipeline sees it. https://www.nesdev.org/wiki/PPU_registers#PPUMASK
    private const int MaskDelayDots = 2;

    private readonly HgdBoard m_mapper;
    private readonly bool m_boardTimes;
    private readonly HgdNametableRam m_nametables;

    private readonly byte[] m_palette = new byte[32];
    private readonly byte[] m_oam = new byte[256];
    private readonly byte[] m_secondaryOam = new byte[32];
    // The picture being drawn is state. The completed frame is its hand-off copy for readers: derived at vertical blank
    // and on a restore, never serialized.
    private readonly ushort[] m_frame = new ushort[(Width * Height)];
    private readonly ushort[] m_completedFrame = new ushort[(Width * Height)];

    private int m_dot;
    private int m_line;
    private bool m_oddFrame;
    private long m_frameIndex;
    private ulong m_masterTick;
    // The frame code of each palette-relative index, palette RAM masked by $2001's greyscale bit with its emphasis bits
    // above: derived, never serialized. Invariant: it is current whenever m_pixelCodesStale is false; a palette write,
    // the pipeline's $2001 copy changing, and a restore set the flag, and StepPictureTile rebuilds it.
    private readonly ushort[] m_pixelCodes = new ushort[32];
    private bool m_pixelCodesStale = true;
    // Where the dots fall on the master clock: derived from the machine's clock, never serialized (ResumeDots).
    private ulong m_nextDotTick = 4UL;
    private ulong m_dotTicks = 4UL;

    private bool m_warmingUp = true;

    private byte m_control;
    private byte m_mask;
    private byte m_maskWritten;
    private int m_maskDelay;
    private bool m_vblank;
    private bool m_spriteZeroHit;
    private bool m_spriteOverflow;
    private bool m_suppressVblank;
    private byte m_oamAddress;
    private ushort m_v;
    private ushort m_t;
    private byte m_fineX;
    private bool m_writeToggle;
    private byte m_readBuffer;
    private byte m_ioLatch;

    /// <summary>Initializes a new instance of the <see cref="HgdPpu"/> class at power-on: line 0, dot 0, an even frame,
    /// every register clear, and register writes that set scroll and rendering ignored until the first pre-render
    /// line.</summary>
    /// <param name="mapper">The cartridge board every PPU memory access below $3F00 reaches.</param>
    /// <param name="nametables">The console's nametable RAM, whose pages the board selects.</param>
    /// <exception cref="ArgumentNullException"><paramref name="mapper"/> or <paramref name="nametables"/> is
    /// <see langword="null"/>.</exception>
    public HgdPpu(HgdBoard mapper, HgdNametableRam nametables) {
        ArgumentNullException.ThrowIfNull(argument: mapper);
        ArgumentNullException.ThrowIfNull(argument: nametables);

        m_mapper = mapper;
        m_boardTimes = mapper.TimesOnEdges;
        m_nametables = nametables;
    }

    /// <summary>Gets the current dot within the line, from 0 through 340.</summary>
    public int Dot => m_dot;
    /// <summary>Gets the current line, from 0 through 261; 261 is the pre-render line.</summary>
    public int Line => m_line;
    /// <summary>Gets the number of frames whose vertical blank has begun since power-on.</summary>
    public long FrameIndex => m_frameIndex;
    /// <summary>Gets the dots from now through the one that copies the completed picture and counts the frame, at least
    /// one, as if no dot were skipped: an odd frame's skipped dot makes the true count one less.</summary>
    public int DotsToFrame {
        get {
            var toCopy = (((VblankLine - m_line) * DotsPerLine) + (1 - m_dot));

            return (((toCopy >= 0) ? toCopy : (toCopy + DotsPerFrame)) + 1);
        }
    }
    /// <summary>The dots in one frame with no dot skipped.</summary>
    public const int DotsPerFrame = ((PreRenderLine + 1) * DotsPerLine);
    /// <summary>Gets the PPU's NMI output: the vertical-blank flag while $2000 bit 7 enables it.</summary>
    public bool NmiOutput => (m_vblank && ((m_control & 0x80) != 0));
    /// <summary>Gets the 256 bytes of primary object memory, 64 four-byte sprite entries, for inspection.</summary>
    public ReadOnlySpan<byte> ObjectMemory => m_oam;
    /// <summary>Gets the last completed picture: <see cref="Width"/> by <see cref="Height"/> row-major pixel codes, each
    /// six palette bits with the three emphasis bits of $2001 above them, copied as vertical blank begins so a reader never
    /// sees a frame the PPU is still drawing. A snapshot carries only the picture being drawn, so a restore presents that
    /// until the next vertical blank.</summary>
    public ReadOnlySpan<ushort> Frame => m_completedFrame;

    private bool RenderingEnabled => ((m_mask & 0x18) != 0);
    private bool RenderingLine => ((m_line < Height) || (m_line == PreRenderLine));

    /// <summary>Reads a CPU-visible register with every side effect: $2002 clears the vertical-blank flag and the write
    /// toggle, $2004 reads object memory, $2007 reads through the read buffer and increments <c>v</c>.</summary>
    /// <param name="register">The register index, the CPU address's low three bits.</param>
    /// <returns>The byte the PPU drives; bits it does not drive come from its I/O latch.</returns>
    public byte ReadRegister(int register) {
        switch (register & 7) {
            case 2: {
                    // A read in the dot before the flag sets returns it clear and keeps it from setting this frame.
                    // https://www.nesdev.org/wiki/PPU_frame_timing#VBL_Flag_Timing
                    if ((m_line == VblankLine) && (m_dot == 1)) {
                        m_suppressVblank = true;
                    }

                    var status = ((byte)((m_vblank ? 0x80 : 0) | (m_spriteZeroHit ? 0x40 : 0) | (m_spriteOverflow ? 0x20 : 0)));

                    m_ioLatch = ((byte)(status | (m_ioLatch & 0x1F)));
                    m_vblank = false;
                    m_writeToggle = false;

                    return m_ioLatch;
                }
            case 4:
                m_ioLatch = ReadObjectMemory();

                return m_ioLatch;
            case 7: {
                    var address = ((ushort)(m_v & 0x3FFF));

                    if (address >= 0x3F00) {
                        m_ioLatch = ((byte)((ReadPalette(address: address) & PaletteMask) | (m_ioLatch & 0xC0)));
                        m_readBuffer = ReadMemory(address: ((ushort)(address - 0x1000)));
                    } else {
                        m_ioLatch = m_readBuffer;
                        m_readBuffer = ReadMemory(address: address);
                    }
                    IncrementAfterDataAccess();

                    return m_ioLatch;
                }
            default:
                return m_ioLatch;
        }
    }
    /// <summary>Returns what a register read would drive, changing nothing.</summary>
    /// <param name="register">The register index, the CPU address's low three bits.</param>
    /// <returns>The byte a read would drive now; $2007 reports the read buffer below the palette.</returns>
    public byte PeekRegister(int register) =>
        (register & 7) switch {
            2 => ((byte)((m_vblank ? 0x80 : 0) | (m_spriteZeroHit ? 0x40 : 0) | (m_spriteOverflow ? 0x20 : 0) | (m_ioLatch & 0x1F))),
            4 => ReadObjectMemory(),
            7 => (((m_v & 0x3FFF) >= 0x3F00)
                ? ((byte)((ReadPalette(address: ((ushort)(m_v & 0x3FFF))) & PaletteMask) | (m_ioLatch & 0xC0)))
                : m_readBuffer),
            _ => m_ioLatch,
        };
    /// <summary>Writes a CPU-visible register. Until the first pre-render line after power-on the PPU ignores writes to
    /// $2000, $2001, $2005 and $2006; every write still loads the I/O latch.</summary>
    /// <param name="register">The register index, the CPU address's low three bits.</param>
    /// <param name="value">The data byte.</param>
    public void WriteRegister(int register, byte value) {
        m_ioLatch = value;
        switch (register & 7) {
            case 0:
                if (!m_warmingUp) {
                    m_control = value;
                    m_t = ((ushort)((m_t & 0x73FF) | ((value & 3) << 10)));
                }

                break;
            case 1:
                if (!m_warmingUp) {
                    m_maskWritten = value;
                    m_maskDelay = MaskDelayDots;
                }

                break;
            case 3:
                m_oamAddress = value;

                break;
            case 4:
                WriteObjectMemory(value: value);

                break;
            case 5:
                if (!m_warmingUp) {
                    if (!m_writeToggle) {
                        m_t = ((ushort)((m_t & 0x7FE0) | (value >> 3)));
                        m_fineX = ((byte)(value & 7));
                    } else {
                        m_t = ((ushort)((m_t & 0x0C1F) | ((value & 7) << 12) | ((value & 0xF8) << 2)));
                    }
                    m_writeToggle = !m_writeToggle;
                }

                break;
            case 6:
                if (!m_warmingUp) {
                    if (!m_writeToggle) {
                        m_t = ((ushort)((m_t & 0x00FF) | ((value & 0x3F) << 8)));
                    } else {
                        m_t = ((ushort)((m_t & 0x7F00) | value));
                        m_v = m_t;
                        ObserveAddress(address: ((ushort)(m_v & 0x3FFF)));
                    }
                    m_writeToggle = !m_writeToggle;
                }

                break;
            case 7: {
                    var address = ((ushort)(m_v & 0x3FFF));

                    if (address >= 0x3F00) {
                        m_palette[PaletteIndex(address: address)] = ((byte)(value & 0x3F));
                        m_pixelCodesStale = true;
                    } else {
                        m_mapper.PpuWrite(
                            address: address,
                            nametables: m_nametables,
                            value: value
                        );
                    }
                    IncrementAfterDataAccess();

                    break;
                }
        }
    }
    /// <summary>Writes one byte of object memory at $2003's address and increments it, the transfer an OAM DMA put cycle
    /// makes through $2004.</summary>
    /// <param name="value">The data byte.</param>
    public void WriteObjectMemoryPort(byte value) =>
        WriteRegister(
            register: 4,
            value: value
        );
    /// <summary>Gets a master tick no later than the next dot that sets or clears the vertical-blank flag, the only dots
    /// that move <see cref="NmiOutput"/> without a register access. It is one dot early when no dot is skipped on the
    /// way.</summary>
    public ulong NextVblankEdgeTick {
        get {
            var toSet = DotsTo(line: VblankLine);
            var toClear = DotsTo(line: PreRenderLine);
            var dots = Math.Min(val1: toSet, val2: toClear);

            return (m_nextDotTick + (((ulong)Math.Max(val1: 0, val2: (dots - 1))) * m_dotTicks));
        }
    }

    /// <summary>Sets where the dots fall on the master clock: the next ends on <paramref name="nextDotTick"/>, and each
    /// later one <paramref name="dotTicks"/> after the one before. A machine sets it at power-on and after a restore,
    /// from its clock.</summary>
    /// <param name="nextDotTick">The master tick the next dot ends on.</param>
    /// <param name="dotTicks">The master ticks per dot; positive.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="dotTicks"/> is zero.</exception>
    public void ResumeDots(ulong nextDotTick, int dotTicks) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: dotTicks);
        m_nextDotTick = nextDotTick;
        m_dotTicks = ((ulong)dotTicks);
    }
    /// <summary>Steps every dot that ends on or before a master tick and has not been stepped, exactly as stepping each
    /// as its tick ended would: a machine lets the PPU fall behind the CPU between the events that can observe or change
    /// it, and catches it up before each.</summary>
    /// <param name="throughTick">The master tick through which every dot has ended.</param>
    public void CatchUp(ulong throughTick) {
        if (throughTick < m_nextDotTick) {
            return;
        }

        RunDots(count: (((throughTick - m_nextDotTick) / m_dotTicks) + 1));
    }
    /// <summary>Advances one dot.</summary>
    /// <param name="masterTick">The master tick the dot ends on, forwarded with every address the board observes.</param>
    public void StepDot(ulong masterTick) {
        m_nextDotTick = (masterTick + m_dotTicks);
        StepDotAt(masterTick: masterTick);
    }

    // The dots from the next one to dot 1 of a line, counting no skipped dot: zero when the next dot is that one.
    private int DotsTo(int line) {
        var dots = (((line - m_line) * DotsPerLine) + (1 - m_dot));

        return ((dots < 0) ? (dots + DotsPerFrame) : dots);
    }
    // Steps the next dots, each on its own master tick: a run of picture dots, or of idle dots after the picture, as one
    // span, and any other dot through StepDotAt. A span starts only with no $2001 write waiting to land, which is the
    // one thing StepDotAt does on every dot.
    private void RunDots(ulong count) {
        var tick = m_nextDotTick;

        while (count != 0) {
            var span = 0;

            if (m_maskDelay == 0) {
                if ((m_line < Height) && (m_dot < LastDot)) {
                    span = ((int)Math.Min(val1: count, val2: ((ulong)(LastDot - m_dot))));
                    if (RenderingEnabled) {
                        StepRenderedSpan(
                            count: span,
                            tick: tick
                        );
                    } else {
                        StepBackdropSpan(count: span);
                    }
                } else if ((m_line >= Height) && (m_line < PreRenderLine)) {
                    span = SkipIdleDots(count: count);
                }
            }
            if (span == 0) {
                StepDotAt(masterTick: tick);
                span = 1;
            } else {
                m_masterTick = (tick + (((ulong)(span - 1)) * m_dotTicks));
            }
            tick += (((ulong)span) * m_dotTicks);
            count -= ((ulong)span);
        }
        m_nextDotTick = tick;
    }
    // Skips up to count dots on the lines after the picture and before the pre-render line, where a dot does nothing but
    // advance, stopping before dot 1 of the vertical-blank line, which StepDotAt steps. Returns the dots skipped.
    private int SkipIdleDots(ulong count) {
        if ((m_line == VblankLine) && (m_dot == 1)) {
            return 0;
        }

        var stop =((m_line < VblankLine) || ((m_line == VblankLine) && (m_dot < 1)))
            ? (((VblankLine - m_line) * DotsPerLine) + (1 - m_dot))
            : ((PreRenderLine - m_line) * DotsPerLine) - m_dot;
        var skip = ((int)Math.Min(val1: count, val2: ((ulong)stop)));

        for (var left = skip; (left != 0);) {
            var rest = (DotsPerLine - m_dot);

            if (left < rest) {
                m_dot += left;

                break;
            }
            left -= rest;
            m_dot = 0;
            BeginLine();
            ++m_line;
        }

        return skip;
    }
    private void StepDotAt(ulong masterTick) {
        if ((m_maskDelay != 0) && (--m_maskDelay == 0)) {
            m_mask = m_maskWritten;
            m_pixelCodesStale = true;
        }
        m_masterTick = masterTick;

        var line = m_line;

        if (line < Height) {
            if (RenderingEnabled) {
                StepVisibleDot();
            } else if (((uint)(m_dot - 1)) < Width) {
                m_frame[((line * Width) + m_dot - 1)] = BackdropCode();
            }
        } else if (line == PreRenderLine) {
            if (RenderingEnabled) {
                StepPreRenderDot();
            }
            if (m_dot == 1) {
                m_vblank = false;
                m_spriteZeroHit = false;
                m_spriteOverflow = false;
                m_warmingUp = false;
            }
        } else if ((line == VblankLine) && (m_dot == 1)) {
            if (!m_suppressVblank) {
                m_vblank = true;
            }
            m_suppressVblank = false;
            m_frame.CopyTo(array: m_completedFrame, index: 0);
            ++m_frameIndex;
        }
        AdvancePosition();
    }
    /// <inheritdoc/>
    public void SaveState(StateWriter writer) =>
        TransferState(transfer: new StateSaveTransfer(writer: writer));
    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">The reader does not contain a complete PPU state.</exception>
    /// <exception cref="InvalidDataException">The serialized dot, line, or sprite-pipeline position is out of
    /// range.</exception>
    public void LoadState(StateReader reader) {
        TransferState(transfer: new StateLoadTransfer(reader: reader));
        // The picture a restore presents is the drawn one: whole from vertical blank until the next frame's first line,
        // and a restore inside the visible lines shows the lines drawn so far over the previous frame's rest.
        m_frame.CopyTo(array: m_completedFrame, index: 0);
        if (
            (((uint)m_dot) >= DotsPerLine) ||
            (((uint)m_line) > PreRenderLine) ||
            (((uint)m_spriteCount) > 8) ||
            (((uint)m_nextSpriteCount) > 8) ||
            (((uint)m_secondaryIndex) > 32) ||
            (((uint)m_copyRemaining) > 3) ||
            (((uint)m_maskDelay) > MaskDelayDots)
        ) {
            throw new InvalidDataException(message: "Snapshot PPU position or sprite pipeline is out of range.");
        }
        BuildSpriteLine();
        m_pixelCodesStale = true;
    }

    private byte PaletteMask => (((m_mask & 1) != 0) ? ((byte)0x30) : ((byte)0x3F));

    private static int PaletteIndex(ushort address) {
        var index = address & 0x1F;

        // $3F10, $3F14, $3F18 and $3F1C are the same cells as $3F00, $3F04, $3F08 and $3F0C.
        return (((index & 0x13) == 0x10) ? index & 0x0F : index);
    }
    private byte ReadPalette(ushort address) =>
        m_palette[PaletteIndex(address: address)];
    private byte ReadMemory(ushort address) {
        ObserveAddress(address: address);

        return m_mapper.PpuRead(
            address: address,
            nametables: m_nametables
        );
    }
    // A $2007 access during rendering clocks both scroll counters instead of adding the $2000 increment.
    // https://www.nesdev.org/wiki/PPU_scrolling#$2007_reads_and_writes
    private void IncrementAfterDataAccess() {
        if (RenderingEnabled && RenderingLine) {
            IncrementCoarseX();
            IncrementY();
        } else {
            m_v = ((ushort)((m_v + (((m_control & 4) != 0) ? 32 : 1)) & 0x7FFF));
            // Outside rendering the address bus rests on v, so the increment reaches the board.
            ObserveAddress(address: ((ushort)(m_v & 0x3FFF)));
        }
    }
    // Only a board that times on edges sees the address lines move.
    private void ObserveAddress(ushort address) {
        if (m_boardTimes) {
            m_mapper.ObservePpuAddress(
                address: address,
                masterTick: m_masterTick
            );
        }
    }
    private void AdvancePosition() {
        var dot = (m_dot + 1);

        if (dot < 340) {
            m_dot = dot;

            return;
        }
        // The pre-render line's last dot is skipped on odd frames while rendering is enabled; the skip follows the value
        // last written to $2001 rather than the pipeline's delayed copy.
        if ((dot == 340) && (m_line == PreRenderLine) && m_oddFrame && ((m_maskWritten & 0x18) != 0)) {
            dot = DotsPerLine;
        }
        if (dot < DotsPerLine) {
            m_dot = dot;

            return;
        }

        m_dot = 0;
        BeginLine();
        ++m_line;
        if (m_line > PreRenderLine) {
            m_line = 0;
            m_oddFrame = !m_oddFrame;
        }
    }
    private void TransferState<TTransfer>(TTransfer transfer) where TTransfer : struct, IStateTransfer {
        transfer.Int32(value: ref m_dot);
        transfer.Int32(value: ref m_line);
        transfer.Boolean(value: ref m_oddFrame);
        transfer.Int64(value: ref m_frameIndex);
        transfer.UInt64(value: ref m_masterTick);
        transfer.Boolean(value: ref m_warmingUp);
        transfer.Byte(value: ref m_control);
        transfer.Byte(value: ref m_mask);
        transfer.Byte(value: ref m_maskWritten);
        transfer.Int32(value: ref m_maskDelay);
        transfer.Boolean(value: ref m_vblank);
        transfer.Boolean(value: ref m_spriteZeroHit);
        transfer.Boolean(value: ref m_spriteOverflow);
        transfer.Boolean(value: ref m_suppressVblank);
        transfer.Byte(value: ref m_oamAddress);
        transfer.UInt16(value: ref m_v);
        transfer.UInt16(value: ref m_t);
        transfer.Byte(value: ref m_fineX);
        transfer.Boolean(value: ref m_writeToggle);
        transfer.Byte(value: ref m_readBuffer);
        transfer.Byte(value: ref m_ioLatch);
        transfer.Block(values: m_palette.AsSpan());
        transfer.Block(values: m_oam.AsSpan());
        transfer.Block(values: m_secondaryOam.AsSpan());
        transfer.Block(values: m_frame.AsSpan());
        TransferBackgroundState(transfer: transfer);
        TransferSpriteState(transfer: transfer);
    }
}
