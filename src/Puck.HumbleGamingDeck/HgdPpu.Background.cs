using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Puck.HumbleGamingDeck;

// The background pipeline and the pixel multiplexer.
// https://www.nesdev.org/wiki/PPU_rendering and https://www.nesdev.org/wiki/PPU_scrolling
public sealed partial class HgdPpu {
    private ushort m_fetchAddress;
    private byte m_nametableLatch;
    private byte m_attributeLatch;
    private byte m_patternLowLatch;
    private byte m_patternHighLatch;
    private ushort m_patternLowShifter;
    private ushort m_patternHighShifter;
    private ushort m_attributeLowShifter;
    private ushort m_attributeHighShifter;

    // One rendering dot on a visible line, then its pixel. Inside the dot the shifters move first (dots 2-257 and
    // 322-337), a reload then fills their low bytes (every eighth dot from 9 through 257, and 329 and 337), and the pixel
    // emitted afterwards reads the shifted state: pixel 0 on dot 1 shows the first tile fetched on the previous line, and
    // a reload on dot 9 lands after eight shifts. Dots 1-256 also clear secondary object memory and evaluate the next
    // line's sprites, and dots 257-320 fetch them.
    private void StepVisibleDot() {
        var dot = m_dot;

        if (((uint)(dot - 1)) < Width) {
            StepPictureDot(dot: dot);
        } else if (dot <= 320) {
            if (dot == 0) {
                m_oamBus = m_secondaryOam[0];

                return;
            }
            if (dot == 257) {
                ShiftBackground();
                ReloadBackground();
                CopyHorizontalPosition();
                m_nextSpriteCount = m_spritesFound;
            }
            m_oamAddress = 0;
            FetchSprites(dot: dot);
        } else {
            StepPrefetchDot(dot: dot);
            m_oamBus = m_secondaryOam[0];
        }
    }
    // Dots 1-256 of a visible line while rendering: the background work, sprite clearing or evaluation, then the pixel.
    [MethodImpl(methodImplOptions: MethodImplOptions.AggressiveInlining)]
    private void StepPictureDot(int dot) {
        var phase = (dot - 1) & 7;

        if (dot >= 2) {
            ShiftBackground();
        }
        if ((phase == 0) && (dot >= 9)) {
            ReloadBackground();
        }
        FetchBackground(phase: phase);
        if (dot == 256) {
            IncrementY();
        }
        if (dot <= 64) {
            ClearSecondaryDot(dot: dot);
        } else if ((dot & 1) != 0) {
            m_oamBus = m_oam[m_oamAddress];
        } else {
            EvaluateSprites();
        }
        EmitRenderedPixel(x: (dot - 1));
    }
    // A run of dots 0-339 of a visible line while rendering, with no $2001 write waiting to land: the dots StepDot would
    // step one by one, a tile, a sprite slot or a prefetched tile at a time where the run holds all eight of its dots,
    // and otherwise one by one without StepDot's per-dot dispatch. Dot 340 ends the line, which StepDot steps.
    private void StepRenderedSpan(int count, ulong tick) {
        var dot = m_dot;
        var end = (dot + count);

        while (dot < end) {
            var whole = ((end - dot) >= 8);

            if (whole && (((uint)(dot - 1)) < Width) && (((dot - 1) & 7) == 0)) {
                StepPictureTile(
                    dot: dot,
                    tick: tick
                );
            } else if (whole && (dot >= 257) && (dot <= 313) && (((dot - 257) & 7) == 0)) {
                StepSpriteSlot(
                    dot: dot,
                    tick: tick
                );
            } else if (whole && ((dot == 321) || (dot == 329))) {
                StepPrefetchTile(
                    dot: dot,
                    tick: tick
                );
            } else {
                m_masterTick = tick;
                m_dot = dot;
                StepVisibleDot();
                ++dot;
                tick += m_dotTicks;

                continue;
            }
            dot += 8;
            tick += (8 * m_dotTicks);
        }
        m_dot = dot;
    }
    // The eight dots of sprite slot (dot - 257) / 8 on a visible line, as StepVisibleDot would step them: the two
    // nametable fetches the PPU discards (only their addresses reach the board), then the pattern planes, with the
    // object bus showing the slot's four secondary bytes in turn. Dot 257 first finishes the background's line.
    private void StepSpriteSlot(int dot, ulong tick) {
        var step = m_dotTicks;
        var slot = ((dot - 257) >> 3);
        var entry = (slot * 4);

        if (dot == 257) {
            ShiftBackground();
            ReloadBackground();
            CopyHorizontalPosition();
            m_nextSpriteCount = m_spritesFound;
        }
        m_oamAddress = 0;
        m_masterTick = tick;
        m_fetchSpriteY = m_secondaryOam[entry];
        PutAddress(address: NametableAddress);
        m_fetchSpriteTile = m_secondaryOam[(entry + 1)];
        m_masterTick = (tick + (2 * step));
        m_nextSpriteAttributes[slot] = m_secondaryOam[(entry + 2)];
        PutAddress(address: NametableAddress);
        m_masterTick = (tick + (3 * step));
        m_oamBus = m_secondaryOam[(entry + 3)];
        m_nextSpriteX[slot] = m_oamBus;
        PutAddress(address: SpritePatternAddress(slot: slot));
        m_masterTick = (tick + (5 * step));
        m_nextSpriteLow[slot] = SpritePattern(
            slot: slot,
            value: LatchFetch()
        );
        PutAddress(address: ((ushort)(SpritePatternAddress(slot: slot) + 8)));
        m_masterTick = (tick + (7 * step));
        m_nextSpriteHigh[slot] = SpritePattern(
            slot: slot,
            value: LatchFetch()
        );
    }
    // The eight dots of a tile prefetched for the next line, from dot 321 or 329, as StepVisibleDot would step them: the
    // background fetches, the shifts from dot 322 with the reload at 329, and the object bus resting on secondary memory.
    private void StepPrefetchTile(int dot, ulong tick) {
        if (dot == 329) {
            ShiftBackground();
            ReloadBackground();
        }
        FetchTile(tick: tick);
        ShiftBackgroundSeven();
        m_oamBus = m_secondaryOam[0];
    }
    // A whole tile has no intervening CPU access. Keep every address transition on its own tick, sharing
    // the phase operations with the single-dot path without dispatching through its switch for each fetch.
    private void FetchTile(ulong tick) {
        var step = m_dotTicks;

        m_masterTick = tick;
        PutAddress(address: NametableAddress);
        m_nametableLatch = LatchFetch();
        m_masterTick = (tick + (2 * step));
        PutAddress(address: AttributeAddress);
        m_masterTick = (tick + (3 * step));
        LatchAttribute();
        m_masterTick = (tick + (5 * step));
        LatchPatternLow();
        m_masterTick = (tick + (7 * step));
        LatchPatternHigh();
    }
    // Seven shifts at once: zeros into the low plane, ones into the high plane, and each attribute shifter's bit 0 into
    // itself.
    private void ShiftBackgroundSeven() {
        m_patternLowShifter = ((ushort)(m_patternLowShifter << 7));
        m_patternHighShifter = ((ushort)((m_patternHighShifter << 7) | 0x7F));
        m_attributeLowShifter = ((ushort)((m_attributeLowShifter << 7) | (((m_attributeLowShifter & 1) != 0) ? 0x7F : 0)));
        m_attributeHighShifter = ((ushort)((m_attributeHighShifter << 7) | (((m_attributeHighShifter & 1) != 0) ? 0x7F : 0)));
    }
    // The eight dots of one tile, from the dot after a tile boundary (8k + 1), as eight StepPictureDot calls would step
    // them. Within the tile the shifters only shift after the first dot's reload, so pixel i reads bit 15 - fine X - i of
    // the shifters as they stand after that reload, which stays inside the bits they held (fine X + i is at most 14);
    // the fetches only fill latches the next reload reads; sprite evaluation and the pixels touch none of the
    // background's state; and the board sees the fetch addresses in order, each with its own dot's tick.
    private void StepPictureTile(int dot, ulong tick) {
        if (dot >= 9) {
            ShiftBackground();
            ReloadBackground();
        }
        FetchTile(tick: tick);
        if (dot == 249) {
            IncrementY();
        }
        // A tile starts on an odd dot and never straddles dot 64. Each pair either clears one byte
        // (dot 64 also starts evaluation) or reads one byte and advances the evaluation state machine.
        if (dot <= 64) {
            m_secondaryOam.AsSpan(start: (dot >> 1), length: 4).Fill(value: 0xFF);
            m_oamBus = 0xFF;
            if (dot == 57) {
                BeginEvaluation();
            }
        } else {
            for (var pair = 0; (pair < 4); ++pair) {
                m_oamBus = m_oam[m_oamAddress];
                EvaluateSprites();
            }
        }

        if (m_pixelCodesStale) {
            BuildPixelCodes();
        }

        var codes = m_pixelCodes;
        var mask = m_mask;
        var low = m_patternLowShifter;
        var high = m_patternHighShifter;
        var attributeLow = m_attributeLowShifter;
        var attributeHigh = m_attributeHighShifter;
        var left = (dot - 1);
        // Pixel i reads bit 7 - i of each window: bits 15 - fine X down to 8 - fine X of the shifter. The leftmost tile
        // shows no background while $2001 bit 1 masks it.
        var window = (8 - m_fineX);
        var showBackground = (((mask & 0x08) != 0) && ((left != 0) || ((mask & 0x02) != 0)));
        var lowWindow = (showBackground ? ((low >> window) & 0xFF) : 0);
        var highWindow = (showBackground ? ((high >> window) & 0xFF) : 0);
        var nibbles = PixelNibbles;
        // Pixel i's palette-relative index in nibble 7 - i: the two pattern bits under the two attribute bits, the whole
        // nibble cleared where the pattern is transparent, so a transparent pixel indexes the backdrop.
        var indices = (nibbles[lowWindow] | (nibbles[highWindow] << 1) | (nibbles[((attributeLow >> window) & 0xFF)] << 2) |
            (nibbles[((attributeHigh >> window) & 0xFF)] << 3)) & (nibbles[(lowWindow | highWindow)] * 15U);
        // The tile's pixels lie inside the picture row: left is a multiple of 8 below the width.
        var pixels = m_frame.AsSpan(start: ((m_line * Width) + left), length: 8);

        if (BinaryPrimitives.ReadUInt64LittleEndian(source: m_spriteLine.AsSpan(start: left, length: 8)) == 0) {
            for (var pixel = 0; (pixel < 8); ++pixel) {
                pixels[pixel] = codes[((indices >> (28 - (4 * pixel))) & 15)];
            }
        } else {
            for (var pixel = 0; (pixel < 8); ++pixel) {
                var background = ((int)((indices >> (28 - (4 * pixel))) & 15));
                var sprite = SpritePixel(
                    background: background,
                    x: (left + pixel)
                );

                pixels[pixel] = codes[(((sprite != 0) ? sprite : background) & 0x1F)];
            }
        }
        ShiftBackgroundSeven();
    }
    // Each byte's bits spread one to a nibble, bit 7 into nibble 7 (bits 28-31) down to bit 0 into nibble 0.
    private static readonly uint[] PixelNibbles = CreatePixelNibbles();

    private static uint[] CreatePixelNibbles() {
        var table = new uint[256];

        for (var value = 0; (value < table.Length); ++value) {
            for (var bit = 0; (bit < 8); ++bit) {
                table[value] |= ((uint)((value >> bit) & 1)) << (4 * bit);
            }
        }

        return table;
    }
    private void BuildPixelCodes() {
        var emphasis = ((m_mask & 0xE0) << 1);
        var paletteMask = PaletteMask;

        for (var index = 0; (index < m_pixelCodes.Length); ++index) {
            m_pixelCodes[index] = ((ushort)((ReadPalette(address: ((ushort)index)) & paletteMask) | emphasis));
        }
        m_pixelCodesStale = false;
    }
    // One rendering dot on the pre-render line: the visible line's background work without its pixels or sprite
    // evaluation, with the vertical position copied on dots 280-304.
    private void StepPreRenderDot() {
        var dot = m_dot;

        if (((uint)(dot - 1)) < Width) {
            var phase = (dot - 1) & 7;

            if (dot >= 2) {
                ShiftBackground();
            }
            if ((phase == 0) && (dot >= 9)) {
                ReloadBackground();
            }
            FetchBackground(phase: phase);
            if (dot == 256) {
                IncrementY();
            }
        } else if (dot <= 320) {
            if (dot == 0) {
                m_oamBus = m_secondaryOam[0];

                return;
            }
            if (dot == 257) {
                ShiftBackground();
                ReloadBackground();
                CopyHorizontalPosition();
                m_nextSpriteCount = 0;
            } else if ((dot >= 280) && (dot <= 304)) {
                // Vertical position: fine Y, coarse Y and the vertical nametable bit.
                m_v = ((ushort)((m_v & 0x041F) | (m_t & 0x7BE0)));
            }
            m_oamAddress = 0;
            FetchSprites(dot: dot);
        } else {
            StepPrefetchDot(dot: dot);
            m_oamBus = m_secondaryOam[0];
        }
    }
    // Dots 321-340: the next line's first two tiles, then two nametable fetches the PPU discards.
    private void StepPrefetchDot(int dot) {
        if ((dot >= 322) && (dot <= 337)) {
            ShiftBackground();
        }
        if ((dot == 329) || (dot == 337)) {
            ReloadBackground();
        }
        if (dot <= 336) {
            FetchBackground(phase: (dot - 1) & 7);
        } else if ((dot & 1) != 0) {
            PutAddress(address: NametableAddress);
        } else {
            m_nametableLatch = LatchFetch();
        }
    }
    // Horizontal position: coarse X and the horizontal nametable bit.
    private void CopyHorizontalPosition() =>
        m_v = ((ushort)((m_v & 0x7BE0) | (m_t & 0x041F)));

    private ushort NametableAddress => ((ushort)(0x2000 | (m_v & 0x0FFF)));

    private void FetchBackground(int phase) {
        switch (phase) {
            case 0:
                PutAddress(address: NametableAddress);

                break;
            case 1:
                m_nametableLatch = LatchFetch();

                break;
            case 2:
                PutAddress(address: AttributeAddress);

                break;
            case 3:
                LatchAttribute();

                break;
            case 5:
                LatchPatternLow();

                break;
            case 7:
                LatchPatternHigh();

                break;
        }
    }

    private ushort AttributeAddress => ((ushort)(0x23C0 | (m_v & 0x0C00) | ((m_v >> 4) & 0x38) | ((m_v >> 2) & 0x07)));
    private ushort BackgroundPatternAddress => ((ushort)(((m_control & 0x10) << 8) | (m_nametableLatch << 4) | ((m_v >> 12) & 7)));

    private void LatchAttribute() {
        // Coarse Y bit 1 contributes four bits of shift, coarse X bit 1 contributes two.
        var shift = ((m_v >> 4) & 4) | (m_v & 2);

        m_attributeLatch = ((byte)((LatchFetch() >> shift) & 3));
        PutAddress(address: BackgroundPatternAddress);
    }
    private void LatchPatternLow() {
        m_patternLowLatch = LatchFetch();
        PutAddress(address: ((ushort)(BackgroundPatternAddress + 8)));
    }
    private void LatchPatternHigh() {
        m_patternHighLatch = LatchFetch();
        IncrementCoarseX();
    }
    // A fetch drives its address on one dot and latches the data on the next; the board observes the address as it is
    // driven, which is when a board clocking on PPU A12 sees it change. A pattern fetch's address leads its read by a dot
    // more, so A12 rises at dot 260 for sprite patterns and dot 324 for the next line's first background pattern.
    // https://www.nesdev.org/wiki/MMC3#IRQ_Specifics
    private void PutAddress(ushort address) {
        m_fetchAddress = address;
        ObserveAddress(address: address);
    }
    private byte LatchFetch() =>
        m_mapper.PpuRead(
            address: m_fetchAddress,
            nametables: m_nametables
        );
    // Shifting brings a 0 into the low pattern plane, a 1 into the high plane, and each attribute shifter's reload latch,
    // which bit 0 holds; rendering re-enabled over shifters the fetches have not refilled draws those bits.
    // https://github.com/100thCoin/AccuracyCoin (BG Serial In)
    private void ShiftBackground() {
        m_patternLowShifter <<= 1;
        m_patternHighShifter = ((ushort)((m_patternHighShifter << 1) | 1));
        m_attributeLowShifter = ((ushort)((m_attributeLowShifter << 1) | (m_attributeLowShifter & 1)));
        m_attributeHighShifter = ((ushort)((m_attributeHighShifter << 1) | (m_attributeHighShifter & 1)));
    }
    private void ReloadBackground() {
        m_patternLowShifter = ((ushort)((m_patternLowShifter & 0xFF00) | m_patternLowLatch));
        m_patternHighShifter = ((ushort)((m_patternHighShifter & 0xFF00) | m_patternHighLatch));
        m_attributeLowShifter = ((ushort)((m_attributeLowShifter & 0xFF00) | (((m_attributeLatch & 1) != 0) ? 0xFF : 0)));
        m_attributeHighShifter = ((ushort)((m_attributeHighShifter & 0xFF00) | (((m_attributeLatch & 2) != 0) ? 0xFF : 0)));
    }
    private void IncrementCoarseX() {
        if ((m_v & 0x001F) == 31) {
            m_v = ((ushort)((m_v & ~0x001F) ^ 0x0400));
        } else {
            ++m_v;
        }
    }
    private void IncrementY() {
        if ((m_v & 0x7000) != 0x7000) {
            m_v += 0x1000;

            return;
        }

        m_v &= 0x0FFF;

        var coarseY = (m_v >> 5) & 31;

        if (coarseY == 29) {
            coarseY = 0;
            m_v ^= 0x0800;
        } else if (coarseY == 31) {
            coarseY = 0;
        } else {
            ++coarseY;
        }
        m_v = ((ushort)((m_v & ~0x03E0) | (coarseY << 5)));
    }
    // A visible pixel while rendering is enabled: the first opaque sprite unless the background wins its priority, else
    // an opaque background pixel, else the backdrop.
    private void EmitRenderedPixel(int x) {
        var background = BackgroundPixel(x: x);
        var sprite = SpritePixel(
            background: background,
            x: x
        );
        var code = ReadPalette(address: ((ushort)((sprite != 0) ? sprite : background)));

        m_frame[((m_line * Width) + x)] = ((ushort)((code & PaletteMask) | ((m_mask & 0xE0) << 1)));
    }
    // A visible pixel while rendering is disabled: the backdrop, unless v points into palette RAM, which then shows the
    // colour it addresses.
    private ushort BackdropCode() {
        int code = (((m_v & 0x3F00) == 0x3F00) ? ReadPalette(address: m_v) : m_palette[0]);

        return ((ushort)((code & PaletteMask) | ((m_mask & 0xE0) << 1)));
    }
    // No rendering fetches move v and no CPU access or pending mask write can change the code in this span.
    // Intersect its dots with 1..256. Dot 340 still turns the line over through StepDotAt.
    private void StepBackdropSpan(int count) {
        var first = Math.Max(val1: m_dot, val2: 1);

        m_dot += count;
        var end = Math.Min(val1: m_dot, val2: (Width + 1));

        if (first < end) {
            m_frame.AsSpan(start: ((m_line * Width) + first - 1), length: (end - first)).Fill(value: BackdropCode());
        }
    }
    // The palette-relative index of the background pixel at x: two attribute bits above two pattern bits, zero when the
    // pattern bits are zero or the background is hidden.
    private int BackgroundPixel(int x) {
        if (((m_mask & 0x08) == 0) || ((x < 8) && ((m_mask & 0x02) == 0))) {
            return 0;
        }

        var bit = (15 - m_fineX);
        var pattern = ((m_patternLowShifter >> bit) & 1) | (((m_patternHighShifter >> bit) & 1) << 1);

        if (pattern == 0) {
            return 0;
        }

        return (((m_attributeLowShifter >> bit) & 1) << 2) | (((m_attributeHighShifter >> bit) & 1) << 3) | pattern;
    }
    private void TransferBackgroundState<TTransfer>(TTransfer transfer) where TTransfer : struct, IStateTransfer {
        transfer.UInt16(value: ref m_fetchAddress);
        transfer.Byte(value: ref m_nametableLatch);
        transfer.Byte(value: ref m_attributeLatch);
        transfer.Byte(value: ref m_patternLowLatch);
        transfer.Byte(value: ref m_patternHighLatch);
        transfer.UInt16(value: ref m_patternLowShifter);
        transfer.UInt16(value: ref m_patternHighShifter);
        transfer.UInt16(value: ref m_attributeLowShifter);
        transfer.UInt16(value: ref m_attributeHighShifter);
    }
}
