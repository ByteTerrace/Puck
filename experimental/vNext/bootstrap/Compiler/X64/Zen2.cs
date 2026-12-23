namespace Puck.Compiler.X64;

/// <summary>Baseline target: the Steam Deck's AMD Zen 2 core at 3.5 GHz, its pipeline widths and buffers, and instruction timings.</summary>
/// <remarks>
/// Latencies and ports from uops.info (Abel and Reineke, <i>Characterizing Latency, Throughput, and Port Usage of Instructions
/// on Intel Microarchitectures</i>, 2019, Zen 2 rows).
/// Pipeline widths from AMD's <i>Software Optimization Guide for AMD Family 17h Models 30h and Greater Processors</i> (56305)
/// and Agner Fog's <i>The microarchitecture of Intel, AMD and VIA CPUs</i>. Steam Deck cycle counts take precedence for common instructions.
/// </remarks>
public static class Zen2 {
    const int Width = 6, Alu = 0xF, Jumps = 0x9, One = 2, Two = 4, Loads = 0x30, Stores = 0x40, F0 = 0x80, F1 = 0x100, F2 = 0x200, F3 = 0x400, Roots = 0x800, Quotients = 0x1000, F01 = F0 | F1, F12 = F1 | F2, F23 = F2 | F3, F013 = F01 | F3, Float = F01 | F23;
    const Uses Into = Uses.RmIn | Uses.RegOut, Both = Into | Uses.RegIn, Set = Uses.Sets, Packs = Both | Uses.Vectors;

    /// <summary>The Steam Deck's core.</summary>
    public static readonly Core Core = new() {
        Name = "Zen 2, the Steam Deck",
        Clock = (2000, 7),
        // Steam Deck measurements: 6 movs or 6 nops take 1.20 cycles, 4 movs with a fused cmp and je 1.00; 1 xchg with
        // 4 movs, 2 with 2 and 3 alone, 6 operations each, 1.00.
        Dispatch = 5,
        Operations = Width,
        Reorder = 224,
        Renames = 108,
        Queues = 4,
        Depth = 16,
        Takes = 5,  // No limit but that of dispatch: none was measured.
        Shared = 0,
        Loads = Loads,
        Stores = Stores,
        // Beside 29 adds, 4 stores made a loop of 8 cycles take 9 on Steam Deck, and 8 stores 10, of a register, a number or a vector alike; 8 loads or nops added nothing.
        Data = Alu,
        Jumps = Jumps,
        Kept = 48,
        Load = (4, 5, 7),
        // A load that covers part of a store waits 20 cycles after both. A covering store with the same address registers and displacement
        // forwards its data immediately to a scalar load, a mov or one folded into another op alike, while at most 6 other stores came after it: on
        // Steam Deck it reloaded with no penalty up to 6 stores back, and paid 6.6 to 7 cycles from 7 to 10,
        // whatever else ran between (64 leas cost 0), for mov, a folded and or adc, mul [m] and mulx [m], through rbp or rsp. Otherwise the load
        // takes the store's data 7 cycles later (8 for vectors).
        Forward = new(Split: 20, Mov: (7, 7), Folded: (7, 7), Plain: 7, Vector: 8),
        // 12 cycles plus one a pair of quotient bits, whatever the sign, operand width or divisor: Steam Deck measurements for 0–62 bits yielded 12–43.
        Divide = (12, 2, 2),
        // The high half of mul and mulx takes any ALU for a cycle.
        High = (Alu, 1),
        // pdep and pext: on Steam Deck, about 3 ns and 1.1 ns per set bit of the mask (19 cycles at 2 bits, 208 at 48), holding
        // the unit a cycle past the result. uops.info's 18 cycles holds only for few bits.
        Scatter = (11, 4, 1),
        // Dispatch waits 20 cycles after a mispredicted branch resolves, which reproduces the 23 cycles a branch misprediction cost in all over 9 std probes on
        // Steam Deck. Fresh inputs mispredicted 8.7 of 29 data jumps over 15 std functions (the median of 7 passes): about 30%.
        Miss = (20, 23, 30),
        Rows = Rows,
        Fuses = Fuses,
    };

    /// <summary>Returns the Zen 2 timing row for <paramref name="i"/>; throws if the opcode has no entry.</summary>
    static Timing Rows(in Instruction i) => (i.Map, i.Opcode) switch {
        (0, 0x33) when !i.Memory && i.Reg == i.Rm => new(1, Alu, Uses.RegOut | Set),
        (0, < 0x40) => Whole(i.Opcode >> 3, (i.Opcode & 2) != 0 ? Both : Uses.RegIn | Uses.RmIn | Uses.RmOut),
        (0, 0x80 or 0x81 or 0x83) => Whole(i.Extension, Uses.RmIn | Uses.RmOut),
        (0, >= 0x50 and < 0x58) => new(0, 0, Uses.RmIn),
        (0, >= 0x58 and < 0x60) => new(0, 0, Uses.RmOut),
        (0, 0x63) or (1, 0xBE or 0xBF) => new(1, Alu, Into),
        (0, 0x69 or 0x6B) => new(3, One, Into | Set),
        (0, 0x84 or 0x85) => new(1, Alu, Uses.RegIn | Uses.RmIn | Set),
        // xchg of two registers is renamed: two in a chain with an add take the add's one cycle on Steam Deck; the
        // memory form locks.
        (0, 0x87) when !i.Memory => new(0, 0, Uses.RegIn | Uses.RegOut | Uses.RmIn | Uses.RmOut, 1, 2),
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
            // Worst-case quotient width; usual mode overrides via Hints.Quotients.
            _ => Core.Divided(new(0, Quotients, Uses.RmIn | Uses.AxIn | Uses.DxIn | Uses.AxOut | Uses.DxOut | Set, 0, 2), i.Wide ? 64 : 32),
        },
        (0, 0xF9) => new(1, Alu, Uses.CarryOut),
        // dec writes every flag but the carry.
        (0, 0xFF) when i.Extension == 1 => new(1, Alu, Uses.RmIn | Uses.RmOut | Uses.FlagsOut),
        (0, 0xFF) => new(0, Jumps, Uses.RmIn, 1, 2),
        // Assume the return target is predicted, so execution need not wait for the stack load.
        (0, 0xC3) => new(0, Jumps, Uses.None),
        (0, 0xE8) => new(0, Jumps, Uses.None),
        (0, 0xE9 or 0xEB) => new(0, Jumps, Uses.None),
        (0, >= 0x70 and < 0x80) or (1, >= 0x80 and < 0x90) => new(1, Jumps, Condition(i.Opcode)),
        (0, 0x90 or 0xCC) or (1, 0x1F or 0xB9) => new(0, 0, Uses.None),
        (1, 0x01) => new(40, Alu, Uses.CxIn | Uses.AxOut | Uses.DxOut, 40),
        (1, 0xA2) => new(126, Alu, Uses.AxIn | Uses.CxIn | Uses.AxOut | Uses.BxOut | Uses.CxOut | Uses.DxOut, 126),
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
        // A zero idiom xors a register with itself: the two sources are reg and rm in the legacy form, vvvv and rm in the VEX form.
        (1, 0x57 or 0xEF) when (i.Vex ? i.First == i.Rm : i.Reg == i.Rm) && !i.Memory => new(0, 0, Uses.RegOut | Uses.RegVector),
        (1, 0x58 or 0x5C) => new(3, F23, Packs),
        (1, 0x59) => new(3, F01, Packs),
        (1, 0x5D or 0x5F) => new(1, F01, Packs),
        // DIVSD on Zen 2: https://uops.info/html-instr/DIVSD_XMM_XMM.html
        (1, 0x5E) => i.Prefix == 0xF2 ? new(13, Roots, Packs, 5) : new(10, Roots, Packs, 4),
        (1, 0x57 or 0xDB or 0xEB or 0xEF) => new(1, Float, Packs),
        (1, 0xD4 or 0xFA or 0xFB or 0xFE or 0x76 or 0x75 or 0x74 or 0xFC or 0xFD or 0xF8 or 0xF9 or 0xDA or 0xDE) => new(1, F013, Packs),
        // Measured on Steam Deck, each in a chain and against others that take known units.
        (1, 0xDC or 0xD8 or 0xDD or 0xD9) => new(1, F0 | F3, Packs),
        (1, 0xD5) => new(3, F0, Packs),
        (3, 0x02 or 0x0E) => new(1, F013, Packs),
        (1, 0xF6) => new(3, F0, Packs),
        (1, 0xD7) => new(5, F2, Into | Uses.RmVector),
        (2, 0x41) => new(3, F0, Into | Uses.Vectors, 2),
        (1, 0xF4) => new(3, F0, Packs),
        (1, 0x62 or 0x6C or 0xC6) => new(1, F12, Packs),
        (1, 0x70) => new(1, F12, Into | Uses.Vectors),
        (1, 0x71 or 0x72 or 0x73) => new(1, F2, Uses.RmIn | (i.First > 0 ? Uses.FirstOut : Uses.RmOut) | Uses.Vectors),
        (2, 0xF0 or 0xF1) when i.Prefix == 0xF2 => new(3, One, Both),
        (2, 0xF0) => new(1, Alu, Into),
        (2, 0xF1) => new(1, Alu, Uses.RegIn | Uses.RmOut),
        // adcx (66) and adox (F3) add with the carry, CF or OF alone, in one ALU µop of a cycle as adc (uops.info); mulx is the VEX form.
        (2, 0xF6) when !i.Vex && i.Prefix == 0x66 => new(1, Alu, Both | Uses.CarryIn | Uses.CarryOut),
        (2, 0xF6) when !i.Vex && i.Prefix == 0xF3 => new(1, Alu, Both | Uses.FlagsIn | Uses.FlagsOut),
        (2, 0xF6) when i.Vex => new(3, One, Uses.RmIn | Uses.DxIn | Uses.RegOut | Uses.FirstOut | Uses.Later, 1, 2),
        // pdep (F2) and pext (F3) run in microcode, 6 and 7 µops (uops.info): at the longest every bit of the mask is set; usual mode takes
        // the set bits of Hints.Widths.
        (2, 0xF5) when i.Prefix is 0xF2 or 0xF3 => Core.Deposited(new(0, Alu, Into | Uses.FirstIn, 0, i.Prefix == 0xF2 ? 6 : 7), i.Wide ? 64 : 32),
        (2, 0xF2) => new(1, Alu, Into | Uses.FirstIn | Uses.Sets),
        (2, 0xF7) => new(1, Alu, Into | Uses.FirstIn),
        (2, 0x17) => new(3, F12, Uses.RegIn | Uses.RmIn | Uses.Vectors | Set, 1, 2),
        (2, 0x00) => new(1, F12, Packs),
        (2, 0x40) => new(4, F0, Packs, 2),
        (2, 0x38 or 0x3A or 0x3B or 0x3C or 0x3E or 0x3F or 0x39 or 0x3D or 0x29 or 0x37) => new(1, F013, Packs),
        (2, 0x59) => new(1, F2, Into | Uses.Vectors),
        (2, 0x78 or 0x79 or 0x58) => new(4, F2, Into | Uses.Vectors),
        (2, 0xCB) => new(4, F01, Packs | Uses.FirstIn, 4),  // sha256rnds2 also reads xmm0: First is 0 without VEX.
        (2, 0xCC) => new(2, F01, Packs, 1, 2),
        (2, 0xCD) => new(3, F01, Packs, 4, 4),
        (3, 0x00) => new(6, F12, Into | Uses.Vectors, 2, 2),
        (3, 0x0F) => new(1, F12, Packs),
        (3, 0x16) => new(4, F2, Uses.RegIn | Uses.RmOut | Uses.RegVector, 2, 2),
        // pinsrd: 4 cycles from the general register (3 for the move, 1 for the insert), as measured in chains on Steam Deck; uops.info lists only "at most 6".
        (3, 0x22) => new(4, F12, Both | Uses.RegVector, 2, 2),
        (3, 0x38) => new(1, F2, Packs),
        (3, 0x39) => new(3, F2, Uses.RegIn | Uses.RmOut | Uses.Vectors),
        (3, 0x4C) => new(1, F0, Packs),  // vpblendvb also reads the mask that its immediate names, which no row can say.
        // On Steam Deck, 1, 2, 4 and 8 pclmulqdq take 2 cycles each, and 2 of them add 2 cycles to 16 adds: their 4 operations share a dispatch cycle with nothing.
        (3, 0x44) => new(4, F01, Packs, 4, Width),
        (3, 0xF0) => new(1, Alu, Into),
        _ => throw new InvalidOperationException($"Missing Zen 2 timing entry for opcode {i.Map}/0x{i.Opcode:x2}; add a case to {nameof(Zen2)}.{nameof(Rows)}."),
    };

    /// <summary>A <c>cmp</c> or <c>test</c>, of registers, memory or an immediate, which Zen 2 fuses with the conditional jump after it.</summary>
    static bool Fuses(Instruction c) =>
        c.Map == 0 && (c.Opcode < 0x40 ? c.Opcode >> 3 == 7 : c.Opcode is 0x80 or 0x81 or 0x83 && c.Extension == 7 || c.Opcode is 0x84 or 0x85 || c.Opcode is 0xF6 or 0xF7 && c.Extension == 0);

    /// <summary>ALU group-1 timing (<c>add</c>, <c>or</c>, <c>adc</c>, <c>sbb</c>, <c>and</c>, <c>sub</c>, <c>xor</c>, <c>cmp</c>).</summary>
    static Timing Whole(int op, Uses uses) => new(1, Alu, (op == 7 ? uses & ~(uses.HasFlag(Uses.RegOut) ? Uses.RegOut : Uses.RmOut) : uses) | (op is 2 or 3 ? Uses.CarryIn : 0) | Set);

    static Uses Condition(int opcode) => (opcode & 14) switch { 2 => Uses.CarryIn, 6 => Uses.CarryIn | Uses.FlagsIn, _ => Uses.FlagsIn };
}
