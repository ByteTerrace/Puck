namespace Puck.Compiler.X64;

/// <summary>What an instruction reads and writes besides its memory.</summary>
[Flags]
public enum Uses {
    None = 0, RegIn = 1, RegOut = 2, RmIn = 4, RmOut = 8, FirstIn = 16, FirstOut = 32, AxIn = 64, AxOut = 128, DxIn = 256, DxOut = 512, CxIn = 1024,
    CarryIn = 2048, CarryOut = 4096, FlagsIn = 8192, FlagsOut = 16384, RegVector = 32768, RmVector = 65536, Vectors = RegVector | RmVector,
    /// <summary>The high half of a product, in rdx or in reg, comes a cycle after the low one.</summary>
    Later = 131072,
    Sets = CarryOut | FlagsOut, Changes = RmIn | RmOut | Sets,
}

/// <summary>How long after its inputs an instruction's result is there, where it may run, for how many cycles it holds that place, and how many of the five that start in a cycle it counts for.</summary>
public readonly record struct Timing(int Latency, int Places, Uses Uses, int Holds = 1, int Counts = 1);

/// <summary>An instruction of ours, read back from its bytes (Intel SDM vol. 2, "Instruction Format").</summary>
public readonly record struct Instruction(int At, int Next, int Map, int Opcode, int Prefix, bool Wide, int Reg, int First, int Rm, bool Memory, int Base, int Index, int Scale, long Disp, long Immediate, int Size) {
    /// <summary>Which of a group that shares an opcode it is.</summary>
    public int Extension => Reg & 7;
    public bool IsJump => (Map, Opcode) is (0, 0xE9 or 0xEB or >= 0x70 and < 0x80) or (1, >= 0x80 and < 0x90);
    public bool IsConditional => IsJump && (Map, Opcode) is not (0, 0xE9 or 0xEB);
    public bool IsCall => (Map, Opcode) == (0, 0xE8) || (Map, Opcode, Extension) == (0, 0xFF, 2);
    public bool IsReturn => (Map, Opcode) == (0, 0xC3);
    /// <summary>The program ends here.</summary>
    public bool IsFault => (Map, Opcode) is (0, 0xCC) or (1, 0xB9);
    public int Target => Next + (int)Immediate;

    public static Instruction Read(ReadOnlySpan<byte> code, int at) {
        var (p, prefix, wide, whole, map, r, x, b, first) = (at, 0, false, false, 0, 0, 0, 0, 0);
        while (code[p] is 0x66 or 0xF2 or 0xF3 or 0xF0) {
            prefix = code[p++];
        }
        if (code[p] == 0xC5) {                                          // only vzeroupper
            return new(at, p + 3, 1, 0x77, 0, false, 0, 0, 0, false, 0, -1, 1, 0, 0, 0);
        }
        if (code[p] == 0xC4) {
            var (one, two) = (~code[p + 1], code[p + 2]);
            (r, x, b, map) = (one >> 4 & 8, one >> 3 & 8, one >> 2 & 8, code[p + 1] & 31);
            (wide, whole, first, prefix) = (two >= 0x80, (two & 4) != 0, ~two >> 3 & 15, (two & 3) switch { 0 => 0, 1 => 0x66, 2 => 0xF3, _ => 0xF2 });
            p += 3;
        } else {
            if ((code[p] & 0xF0) == 0x40) {
                int rex = code[p++];
                (wide, r, x, b) = ((rex & 8) != 0, rex << 1 & 8, rex << 2 & 8, rex << 3 & 8);
            }
            if (code[p] == 0x0F) {
                map = code[++p] switch { 0x38 => 2, 0x3A => 3, _ => 1 };
                p += map == 1 ? 0 : 1;
            }
        }
        int opcode = code[p++];
        var (reg, rm, memory, index, scale, disp, relative) = (0, opcode & 7 | b, false, -1, 1, 0L, false);
        if (map >= 2 || (map == 0 ? opcode is < 0x40 or 0x63 or 0x69 or 0x6B or >= 0x80 and < 0x90 or 0xC1 or 0xC7 or 0xD3 or 0xF6 or 0xF7 or 0xFF
            : opcode is not (0x77 or >= 0x80 and < 0x90 or 0xA2 or >= 0xC8 and < 0xD0))) {
            int modrm = code[p++];
            (reg, rm, memory) = (modrm >> 3 & 7 | r, modrm & 7 | b, modrm < 0xC0);
            if (memory) {
                relative = (modrm & 0xC7) == 5;
                if ((modrm & 7) == 4) {
                    int sib = code[p++];
                    (rm, scale) = (sib & 7 | b, 1 << (sib >> 6));
                    index = (sib >> 3 & 7 | x) is not 4 and var i ? i : -1;
                }
                if (relative || modrm >= 0x80) {
                    disp = BitConverter.ToInt32(code[p..]);
                    p += 4;
                } else if (modrm >= 0x40) {
                    disp = (sbyte)code[p++];
                }
            }
        }
        var bytes = (map, opcode) switch {
            (0, 0x80 or 0x83 or 0x6B or 0xC1 or 0xEB or >= 0x70 and < 0x80) or (0, 0xF6) => 1,
            (0, 0xF7) when (reg & 7) != 0 => 0,
            (0, 0x81 or 0x69 or 0xC7 or 0xF7 or 0xE8 or 0xE9) or (1, >= 0x80 and < 0x90) => 4,
            (0, >= 0xB8 and < 0xC0) => wide ? 8 : 4,
            (1, 0x70 or 0x72 or 0x73 or 0xC6 or 0xBA or 0xA4 or 0xAC) or (3, _) => 1,
            _ => 0,
        };
        var immediate = bytes switch { 1 => (sbyte)code[p], 4 => BitConverter.ToInt32(code[p..]), 8 => BitConverter.ToInt64(code[p..]), _ => 0L };
        p += bytes;
        var vector = map == 1 && opcode is 0x10 or 0x11 or 0x28 or 0x29 or 0x6F or 0x7F;
        var size = whole ? 32 : vector && prefix != 0xF3 ? 16 : (map, opcode) is (0, 0x80 or 0x84 or 0x88 or 0xF6) or (1, 0xB6 or 0xBE) ? 1 : prefix == 0x66 && map == 0 || (map, opcode) is (1, 0xB7 or 0xBF) ? 2
            : wide || (map, opcode) is (0, 0xFF or >= 0x50 and < 0x60) ? 8 : 4;
        return new(at, p, map, opcode, prefix, wide, reg, first, rm, memory, relative ? -1 : rm, index, scale, relative ? p + disp : disp, immediate, size);
    }
}

/// <summary>
/// The Steam Deck's processor, AMD's Zen 2, as far as straight code shows it: five instructions start in a cycle, in order; each then runs as
/// soon as its inputs are there and one of its places is free; they end in order, and only so many may be under way. Memory is taken as near.
/// </summary>
/// <remarks>
/// Latencies and places are those of uops.info (Abel and Reineke, <i>uops.info: Characterizing Latency, Throughput, and Port Usage of
/// Instructions on Intel Microarchitectures</i>, 2019; its Zen 2 rows, read 2026-12-19), the pipeline's widths those of AMD's <i>Software
/// Optimization Guide for AMD Family 17h Models 30h and Greater Processors</i> (publication 56305) and Agner Fog's <i>The microarchitecture of Intel, AMD and VIA CPUs</i>.
/// What our code is mostly made of was measured again on the Deck, in cycles that the processor counts, and that decides.
/// </remarks>
public sealed class Zen2 {
    const int Alu = 0xF, Jumps = 0x9, One = 2, Two = 4, Loads = 0x30, Stores = 0x40, F0 = 0x80, F1 = 0x100, F2 = 0x200, F3 = 0x400, Roots = 0x800, Quotients = 0x1000, F01 = F0 | F1, F12 = F1 | F2, F23 = F2 | F3, F013 = F01 | F3, Float = F01 | F23;
    const Uses Into = Uses.RmIn | Uses.RegOut, Both = Into | Uses.RegIn, Set = Uses.Sets, Packs = Both | Uses.Vectors;

    /// <summary>An instruction's form. One that the assembler learns to write needs its row here, or the compiler stops.</summary>
    public static Timing Of(in Instruction i) => (i.Map, i.Opcode) switch {
        (0, 0x33) when !i.Memory && i.Reg == i.Rm => new(1, Alu, Uses.RegOut | Set),
        (0, < 0x40) => Whole(i.Opcode >> 3, (i.Opcode & 2) != 0 ? Both : Uses.RegIn | Uses.RmIn | Uses.RmOut),
        (0, 0x80 or 0x81 or 0x83) => Whole(i.Extension, Uses.RmIn | Uses.RmOut),
        (0, >= 0x50 and < 0x58) => new(0, 0, Uses.RmIn),
        (0, >= 0x58 and < 0x60) => new(0, 0, Uses.RmOut),
        (0, 0x63) or (1, 0xBE or 0xBF) => new(1, Alu, Into),
        (0, 0x69 or 0x6B) => new(3, One, Into | Set),
        (0, 0x84 or 0x85) => new(1, Alu, Uses.RegIn | Uses.RmIn | Set),
        (0, 0x87) => new(17, Stores, Uses.RegIn | Uses.RegOut | Uses.RmIn | Uses.RmOut, 17),
        (0, 0x88 or 0x89) => new(0, 0, Uses.RegIn | Uses.RmOut),
        (0, 0x8B) => new(0, 0, Into),
        (0, 0x8D) => i.Index >= 0 && (i.Scale > 1 || i.Disp != 0) ? new(2, One | Two, Uses.RegOut) : new(1, Alu, Uses.RegOut),
        (0, 0x99) => new(1, Alu, Uses.AxIn | Uses.DxOut),
        (0, >= 0xB8 and < 0xC0) => new(0, Alu, Uses.RmOut),
        (0, 0xC1) => new(1, Alu, Uses.Changes),
        (0, 0xC7) => new(0, i.Memory ? 0 : Alu, Uses.RmOut),
        (0, 0xD3) => new(1, Alu, Uses.Changes | Uses.CxIn),
        (0, 0xF6 or 0xF7) => i.Extension switch {
            0 => new(1, Alu, Uses.RmIn | Set), 2 => new(1, Alu, Uses.RmIn | Uses.RmOut), 3 => new(1, Alu, Uses.Changes),
            4 or 5 => new(3, One, Uses.RmIn | Uses.AxIn | Uses.AxOut | Uses.DxOut | Uses.Later | Set, 1, 2),
            // For the widest quotient.
            _ => Divided(new(0, Quotients, Uses.RmIn | Uses.AxIn | Uses.DxIn | Uses.AxOut | Uses.DxOut | Set, 0, 2), i.Wide ? 64 : 32),
        },
        (0, 0xF9) => new(1, Alu, Uses.CarryOut),
        (0, 0xFF) => new(0, Jumps, Uses.RmIn, 1, 2),
        // Where it goes was foretold, so nothing waits for the address that it loads.
        (0, 0xC3) => new(0, Jumps, Uses.None),
        (0, 0xE8) => new(0, Jumps, Uses.None),
        (0, 0xE9 or 0xEB) => new(0, Jumps, Uses.None),
        (0, >= 0x70 and < 0x80) or (1, >= 0x80 and < 0x90) => new(1, Jumps, Condition(i.Opcode)),
        (0, 0x90 or 0xCC) or (1, 0x1F or 0xB9) => new(0, 0, Uses.None),
        (1, 0x01) => new(40, Alu, Uses.CxIn | Uses.AxOut | Uses.DxOut, 40),
        (1, 0xA2) => new(126, Alu, Uses.AxIn | Uses.CxIn | Uses.AxOut | Uses.DxOut, 126),
        (1, 0xAE) => new(8, F01, Uses.None, 8),
        (1, 0xA4 or 0xAC) => new(3, Two, Uses.RegIn | Uses.Changes, 3, 10),
        (1, 0xAF) => new(3, One, Both | Set),
        (1, 0xB1) => new(17, Stores, Uses.AxIn | Uses.AxOut | Uses.RegIn | Uses.RmIn | Uses.RmOut | Set, 17, 5),
        (1, 0xC1) => new(17, Stores, Uses.RegIn | Uses.RegOut | Uses.RmIn | Uses.RmOut | Set, 17, 2),
        (1, 0xB6 or 0xB7) => i.Memory ? new(0, 0, Into) : new(1, Alu, Into),
        (1, 0xB8 or 0xBD) => new(1, Alu, Into | Set),
        (1, 0xBC) => new(2, One | Two, Into | Set, 1, 2),
        (1, 0xBA) => new(1, Alu, Uses.RmIn | Uses.CarryOut),
        (1, >= 0x40 and < 0x50) => Condition(i.Opcode).HasFlag(Uses.CarryIn | Uses.FlagsIn) || (i.Opcode & 15) >= 12 ? new(1, Jumps, Both | Condition(i.Opcode), 2, 2) : new(1, Alu, Both | Condition(i.Opcode)),
        (1, >= 0x90 and < 0xA0) => new(1, Alu, Uses.RmIn | Uses.RmOut | Condition(i.Opcode)),
        (1, >= 0xC8 and < 0xD0) => new(1, Alu, Uses.RmIn | Uses.RmOut),
        (1, 0x77) => new(0, 0, Uses.None, 1, 5),

        (1, 0x10 or 0x28 or 0x6F) => new(0, 0, Into | Uses.Vectors),
        (1, 0x11 or 0x29 or 0x7F) => new(0, 0, Uses.RegIn | Uses.RmOut | Uses.Vectors),
        (1, 0x6E) => new(3, F3, Into | Uses.RegVector),
        (1, 0x7E) => new(3, F2, Uses.RegIn | Uses.RmOut | Uses.RegVector),
        (1, 0x2A) => new(7, F3, Into | Uses.RegVector, 1, 2),
        (1, 0x2C or 0x2D) => new(6, F3, Into | Uses.RmVector, 1, 2),
        (1, 0x2E) => new(5, F01, Uses.RegIn | Uses.RmIn | Uses.Vectors | Set, 1, 2),
        (1, 0x51) => i.Prefix == 0xF2 ? new(20, Roots, Packs, 9) : new(14, Roots, Packs, 6),
        (1, 0x57 or 0xEF) when i.Reg == i.Rm && !i.Memory => new(0, 0, Uses.RegOut | Uses.RegVector),
        (1, 0x58 or 0x5C) => new(3, F23, Packs),
        (1, 0x59) => new(3, F01, Packs),
        (1, 0x5D or 0x5F) => new(1, F01, Packs),
        // DIVSD on Zen 2: https://uops.info/html-instr/DIVSD_XMM_XMM.html
        (1, 0x5E) => i.Prefix == 0xF2 ? new(13, Roots, Packs, 5) : new(10, Roots, Packs, 4),
        (1, 0x57 or 0xDB or 0xEB or 0xEF) => new(1, Float, Packs),
        (1, 0xD4 or 0xFA or 0xFE or 0x76) => new(1, F013, Packs),
        (1, 0xF4) => new(3, F0, Packs),
        (1, 0x62 or 0x6C or 0xC6) => new(1, F12, Packs),
        (1, 0x70) => new(1, F12, Into | Uses.Vectors),
        (1, 0x72 or 0x73) => new(1, F2, Uses.RmIn | (i.First > 0 ? Uses.FirstOut : Uses.RmOut) | Uses.Vectors),
        (2, 0xF0 or 0xF1) when i.Prefix == 0xF2 => new(3, One, Both),
        (2, 0xF0) => new(1, Alu, Into),
        (2, 0xF1) => new(1, Alu, Uses.RegIn | Uses.RmOut),
        (2, 0xF6) => new(3, One, Uses.RmIn | Uses.DxIn | Uses.RegOut | Uses.FirstOut | Uses.Later, 1, 2),
        (2, 0xF2) => new(1, Alu, Into | Uses.FirstIn | Uses.Sets),
        (2, 0xF7) => new(1, Alu, Into | Uses.FirstIn),
        (2, 0x17) => new(3, F12, Uses.RegIn | Uses.RmIn | Uses.Vectors | Set, 1, 2),
        (2, 0x00) => new(1, F12, Packs),
        (2, 0x40) => new(4, F0, Packs, 2),
        (2, 0x38 or 0x3A or 0x3B or 0x3C or 0x3E or 0x3F or 0x39 or 0x3D) => new(1, F013, Packs),
        (2, 0x59) => new(1, F2, Into | Uses.Vectors),
        (2, 0xCB) => new(4, F01, Packs, 4),
        (2, 0xCC) => new(2, F01, Packs, 1, 2),
        (2, 0xCD) => new(3, F01, Packs, 4, 4),
        (3, 0x00) => new(6, F12, Into | Uses.Vectors, 2, 2),
        (3, 0x0F) => new(1, F12, Packs),
        (3, 0x16) => new(4, F2, Uses.RegIn | Uses.RmOut | Uses.RegVector, 2, 2),
        (3, 0x22) => new(6, F12, Both | Uses.RegVector, 2, 2),
        (3, 0x38) => new(1, F2, Packs),
        (3, 0x39) => new(3, F2, Uses.RegIn | Uses.RmOut | Uses.Vectors),
        (3, 0x44) => new(4, F01, Packs, 6, 4),
        (3, 0xF0) => new(1, Alu, Into),
        _ => throw new InvalidOperationException($"nobody has said how long the instruction {i.Map}/{i.Opcode:x2} takes; give it a row in {nameof(Zen2)}.{nameof(Of)}"),
    };

    /// <summary>
    /// The bits that a quotient mostly has, of two whole numbers of 32 bits, of two of 64, and of 128 bits by a word. Nothing is known of the numbers, so any
    /// length is as likely as another, and the first two then have a sixth of their bits; the last is what the Deck's clock gives for the divisions of std.
    /// </summary>
    public const int HalfQuotient = 5, WholeQuotient = 10, LongQuotient = 32;

    /// <summary>
    /// A division whose quotient has so many bits: 12 cycles and one for each two bits, whatever the width, the sign and the divisor, and the next may start two
    /// cycles after it. Measured on the Deck for quotients of 0 to 62 bits: 12 to 43 cycles.
    /// </summary>
    public static Timing Divided(in Timing f, int bits) => f with { Latency = 12 + bits / 2, Holds = 14 + bits / 2 };

    /// <summary>The forms of a stretch. A compare or a test and the jump after it are one to the processor, and run where jumps do.</summary>
    public static Timing[] Of(ReadOnlySpan<Instruction> steps) {
        var forms = new Timing[steps.Length];
        for (var k = 0; k < steps.Length; k++) {
            forms[k] = Of(steps[k]);
            if (k > 0 && steps[k].IsConditional && steps[k - 1] is { Map: 0 } c && (c.Opcode < 0x40 ? c.Opcode >> 3 == 7 : c.Opcode is 0x80 or 0x81 or 0x83 && c.Extension == 7 || c.Opcode is 0x84 or 0x85 || c.Opcode is 0xF6 or 0xF7 && c.Extension == 0)) {
                (forms[k - 1], forms[k]) = (forms[k - 1] with { Places = Jumps }, forms[k] with { Latency = 0, Places = 0, Counts = 0 });
            }
        }
        return forms;
    }

    /// <summary>One of the eight that share their encodings: add, or, adc, sbb, and, sub, xor, cmp.</summary>
    static Timing Whole(int op, Uses uses) => new(1, Alu, (op == 7 ? uses & ~(uses.HasFlag(Uses.RegOut) ? Uses.RegOut : Uses.RmOut) : uses) | (op is 2 or 3 ? Uses.CarryIn : 0) | Set);

    static Uses Condition(int opcode) => (opcode & 14) switch { 2 => Uses.CarryIn, 6 => Uses.CarryIn | Uses.FlagsIn, _ => Uses.FlagsIn };

    const int Carry = 32, Flags = 33, Under = 224, Written = 108, Window = 512, Kept = 48, Sources = 13;

    /// <summary>The cycles that a run has been moved on by, beside which all others count.</summary>
    public ulong Past;
    long now, retired, judged, taken = -1;
    int started, order, writes, stores;
    readonly long[] ready = new long[34], ended = new long[Under], wrote = new long[Written], queue = new long[64], busy = new long[Window];
    /// <summary>What the registers and the stack hold, by which addresses are told apart.</summary>
    public Known Known { get; private init; } = new();
    /// <summary>When each was last written, so that two addresses by the same writing are known alike before they are reckoned.</summary>
    readonly long[] wroteTo = [.. Enumerable.Range(1, 16).Select(r => (long)-r)];
    readonly record struct Place((long Of, long Index, long At) Where, int Size, (long Base, long Index) By, long Disp);
    readonly (Place Place, long Ready)[] kept = new (Place, long)[Kept];

    public Zen2() => Array.Fill(queue, -1);

    Zen2(Zen2 o) {
        (Known, Fooled, taken, judged, Past, now, retired, started, order, writes, stores) = (o.Known.Copy(), o.Fooled, o.taken, o.judged, o.Past, o.now, o.retired, o.started, o.order, o.writes, o.stores);
        (ready, ended, wrote, queue, busy, wroteTo, kept) = ([.. o.ready], [.. o.ended], [.. o.wrote], [.. o.queue], [.. o.busy], [.. o.wroteTo], [.. o.kept]);
    }

    public Zen2 Copy() => new(this);

    /// <summary>When the last instruction so far has ended.</summary>
    public ulong Cycles => Saturated(Past, (ulong)retired);
    public static ulong Saturated(ulong a, ulong b) => a + b < a ? ulong.MaxValue : a + b;

    /// <summary>The later of two ways to one place goes on, and waits for what either brings there.</summary>
    public static Zen2 Join(Zen2 a, Zen2 b) {
        if (b.Cycles > a.Cycles) {
            (a, b) = (b, a);
        }
        var apart = a.Past - b.Past;
        for (var r = 0; r < a.ready.Length; r++) {
            a.ready[r] = Math.Max(a.ready[r], apart < long.MaxValue ? b.ready[r] - (long)apart : 0);
        }
        a.Known.Meet(b.Known);
        return a;
    }

    /// <summary>Waits until all is done, and then for what a call runs in so many cycles and returns from.</summary>
    public void Wait(ulong cycles) {
        Known.Return();
        Past = Saturated(Past, cycles);
        (now, started) = (retired, 0);
        Array.Fill(ready, retired);
    }

    /// <summary>Where one of these places is free for so long, from a cycle on.</summary>
    long Free(int places, long from, int holds) {
        for (var at = from; ; at++) {
            for (var one = places & -places; one <= places; one <<= 1) {
                if ((one & places) == 0) {
                    continue;
                }
                var free = true;
                for (var k = 0; free && k < holds; k++) {
                    var had = busy[(at + k) % Window];
                    free = had >> Sources != at + k || (had & one) == 0;
                }
                if (free) {
                    for (var k = 0; k < holds; k++) {
                        ref var had = ref busy[(at + k) % Window];
                        had = (had >> Sources == at + k ? had : at + k << Sources) | (long)one;
                    }
                    return at;
                }
            }
        }
    }

    /// <summary>Of the integer places that can run an instruction, the one where the fewest wait or start now, and the first spot to be free there.</summary>
    (int Place, int Spot) Queue(int places) {
        var (best, least, spot) = (0, int.MaxValue, 0);
        for (var one = 0; one < 4; one++) {
            if ((places >> one & 1) == 0) {
                continue;
            }
            var (wait, first) = (0, one * 16);
            for (var k = one * 16; k < one * 16 + 16; k++) {
                wait += queue[k] >= now ? 1 : 0;
                first = queue[k] < queue[first] ? k : first;
            }
            if (wait < least) {
                (best, least, spot) = (1 << one, wait, first);
            }
        }
        return (best, spot);
    }

    void Start(int counts) {
        if (started + counts > 5) {
            now += counts > 5 ? counts / 5 : 1;
            started = 0;
        }
        started += Math.Min(counts, 5);
        var from = ended[order % Under];
        if (from > now) {
            (now, started) = (from, counts);
        }
    }

    void Held(long until, int counts) {
        if (until > now) {
            (now, started) = (until, counts);
        }
    }

    /// <summary>Runs one instruction after all before it.</summary>
    public void Run(in Instruction i, in Timing f) {
        var uses = f.Uses;
        var (reg, rm, first) = (uses.HasFlag(Uses.RegVector) ? 16 + i.Reg : i.Reg, uses.HasFlag(Uses.RmVector) ? 16 + i.Rm : i.Rm, uses.HasFlag(Uses.Vectors) ? 16 + i.First : i.First);
        var stack = i.Map == 0 ? i.Opcode is >= 0x50 and < 0x58 || i.IsCall ? -8 : i.Opcode is >= 0x58 and < 0x60 || i.IsReturn ? 8 : 0 : 0;
        Start(f.Counts);
        var (places, spot) = (f.Places, 0);
        if (places is > 0 and <= Alu) {
            (places, spot) = Queue(places);
            Held(queue[spot], f.Counts);
        }
        var writesWhole = (uses & (Uses.RegOut | Uses.RmOut | Uses.AxOut)) != 0 && !(i.Memory && !uses.HasFlag(Uses.RegOut));
        if (writesWhole) {
            Held(wrote[writes % Written], f.Counts);
        }
        var (start, inputs) = (now, 0L);
        void In(Uses use, int r) {
            if ((uses & use) != 0) {
                inputs = Math.Max(inputs, ready[r]);
            }
        }
        In(Uses.RegIn, reg);
        In(Uses.FirstIn, first);
        In(Uses.AxIn, 0);
        In(Uses.CxIn, 1);
        In(Uses.DxIn, 2);
        In(Uses.CarryIn, Carry);
        In(Uses.FlagsIn, Flags);
        if ((uses & (Uses.FlagsIn | Uses.RegIn)) == (Uses.FlagsIn | Uses.RegIn) && f.Counts == 2) {
            inputs = Math.Max(inputs, ready[Flags] + 1);
        }
        var address = 0L;
        var (reads, stored) = (i.Memory && uses.HasFlag(Uses.RmIn) || stack == 8 && !i.IsReturn, i.Memory && uses.HasFlag(Uses.RmOut) || stack == -8);
        if (i.Memory || i.Opcode == 0x8D && i.Map == 0) {
            address = Math.Max(i.Base < 0 ? 0 : ready[i.Base], i.Index < 0 ? 0 : ready[i.Index]);
        } else {
            In(Uses.RmIn, rm);
        }
        if (i.Map == 0 && i.Opcode == 0x8D) {
            (inputs, reads, stored) = (address, false, false);
        }
        var place = stack != 0 ? new((Known[4].Of, -1, Known[4].By + (stack < 0 ? -8 : 0)), 8, default, 0) : i.Memory ? new(Known.Address(i), i.Size, (i.Base < 0 ? 0 : wroteTo[i.Base], i.Index < 0 ? 0 : wroteTo[i.Index]), i.Disp) : default(Place);
        if (reads) {
            inputs = Math.Max(inputs, Load(place, Math.Max(start, address), i.Scale > 1 || uses.HasFlag(Uses.RegVector), uses.HasFlag(Uses.RegVector)));
        }
        var done = Math.Max(start, inputs);
        if (f.Places != 0) {
            var at = Free(places, Math.Max(start, inputs), f.Holds);
            if (places <= Alu) {
                queue[spot] = at;
            }
            done = at + f.Latency;
            if (uses.HasFlag(Uses.Later)) {
                Free(Alu, done, 1);
            }
        }
        var whole = done + (uses.HasFlag(Uses.Later) ? 1 : 0);
        if (stored) {
            kept[stores++ % Kept] = (place, done);
            done = whole = Math.Max(done, Free(Stores, Math.Max(start, address), 1) + 1);
        }
        void Out(Uses use, int r, long when, bool memory = false) {
            if ((uses & use) == 0 || memory) {
                return;
            }
            ready[r] = when;
            if (r < 16) {
                wroteTo[r] = order;
            }
        }
        Out(Uses.FirstOut, first, done);
        Out(Uses.RegOut, reg, whole);
        Out(Uses.RmOut, rm, done, i.Memory);
        Out(Uses.AxOut, 0, done);
        Out(Uses.DxOut, 2, whole);
        Out(Uses.CarryOut, Carry, done);
        Out(Uses.FlagsOut, Flags, done);
        Known.Run(i, uses);
        if (i.IsConditional) {
            judged = done;
        }
        retired = Math.Max(retired, whole);
        ended[order++ % Under] = retired;
        if (writesWhole) {
            wrote[writes++ % Written] = retired;
        }
        if (i.IsJump && !i.IsConditional || i.IsCall || i.IsReturn) {
            Taken();
        }
    }

    /// <summary>Whether it guesses each jump wrong that it has to guess, or each right.</summary>
    public bool Fooled { get; init; }
    /// <summary>The cycles from when a jump is found to have been guessed wrong until what follows starts: with it the model loses as much as the Deck did, 23 cycles a guess over nine probes of std.</summary>
    const int Again = 20;

    /// <summary>After a jump that was guessed wrong nothing starts until it is known where it goes, and then what follows is fetched anew.</summary>
    public void Guess() {
        if (Fooled) {
            Held(judged + Again, 0);
        }
    }

    /// <summary>Only one jump that goes elsewhere starts in a cycle.</summary>
    public void Taken() {
        if (now == taken) {
            (now, started) = (now + 1, 0);
        }
        taken = now;
    }

    /// <summary>
    /// When a word from memory is there. One that was just stored by the same registers and distance is the stored register itself; by other
    /// ones it comes from the stores under way, and where several of those make it, only after all of them.
    /// </summary>
    long Load(Place p, long from, bool slower, bool vector) {
        var at = Free(Loads, from, 1) + (vector ? 7 : slower ? 5 : 4);
        for (var k = stores - 1; k >= Math.Max(0, stores - Kept); k--) {
            var (s, there) = kept[k % Kept];
            if (s.Where.Of != p.Where.Of || s.Where.Index != p.Where.Index || s.Where.At >= p.Where.At + p.Size || p.Where.At >= s.Where.At + s.Size) {
                continue;
            }
            return s.Where.At > p.Where.At || s.Where.At + s.Size < p.Where.At + p.Size ? Math.Max(at, there) + 20 : s.By == p.By && s.Disp == p.Disp && stores - k <= 8 && !vector ? Math.Max(from, there) : Math.Max(at, there + (vector ? 8 : 7));
        }
        return at;
    }
}
