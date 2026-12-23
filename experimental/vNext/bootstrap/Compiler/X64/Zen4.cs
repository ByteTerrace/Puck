namespace Puck.Compiler.X64;

/// <summary>Upper target: an AMD Zen 4 core at the Steam Machine's 4.8 GHz, its pipeline widths and buffers, and instruction timings.</summary>
/// <remarks>
/// Each row starts from Zen 2's (<see cref="Zen2"/>), adjusted by the differences uops.info measured between ZEN2 and ZEN4
/// (Abel and Reineke, instructions.xml; AMD's documented ports where no measurement exists). Widths, buffers, forwarding, and
/// misprediction costs come from Agner Fog's <i>The microarchitecture of Intel, AMD and VIA CPUs</i> (§3.13, §22–24), with sizes he omits
/// taken from AMD's published figures. The Steam Machine (family 25 model 124) settled the divider, forwarding, vector load,
/// branch misprediction cost, and misprediction rate, and moved five instruction rows; the <see cref="Core.Miss"/> recovery delay stays Agner's.
/// </remarks>
public static class Zen4 {
    // ALU0–3 take the ALU queues; three loads, two stores and two branch units (Agner §24.9); FP0–3 (FP0 and FP3 multiply, FP1 and FP2
    // shuffle, FP2 and FP3 add); the units that hold square roots and divisions.
    const int Alu = 0xF, One = 2, Two = 4, Ends = 0x9, Loads = 0x70, Stores = 0x180, Jumps = 0x600, F0 = 0x800, F1 = 0x1000, F2 = 0x2000, F3 = 0x4000,
        Roots = 0x8000, Quotients = 0x10000, F01 = F0 | F1, F03 = F0 | F3, F12 = F1 | F2, F23 = F2 | F3, Float = F01 | F23;
    const Uses Into = Uses.RmIn | Uses.RegOut, Both = Into | Uses.RegIn, Set = Uses.Sets, Packs = Both | Uses.Vectors;

    /// <summary>A Zen 4 core at the Steam Machine's clock.</summary>
    public static readonly Core Core = new() {
        Name = "Zen 4, the Steam Machine",
        // 4.8 GHz, the Steam Machine's highest clock.
        Clock = (625, 3),
        // Six instructions or µops a cycle, a reorder buffer of 320 (Agner §24.5, §24.8).
        Dispatch = 6,
        Operations = 6,
        Reorder = 320,
        // Zen 2's 108 with the 44 more integer registers Zen 4 has (224 against 180, Agner §22.8, §24.8).
        Renames = 152,
        // 96 entries shared between the ALUs and the AGUs, four queues of 24, Zen 3's layout, which Zen 4 keeps.
        Queues = 4,
        Depth = 24,
        // AMD's guide for Zen 3 (56665, §2.10.1): a queue takes at most two instructions a cycle, and those of ALU0 to ALU2 serve the three AGUs too. Zen 4 is
        // said to keep that layout (Chips and Cheese); AMD's own guide for Zen 4 (57647) was not read. With both, spec/loops.txt is 12.7 % off and not 14.0 %.
        Takes = 2,
        Shared = 0x7,
        Loads = Loads,
        Stores = Stores,
        Data = 0,  // Not measured.
        Jumps = Jumps,
        Kept = 64,
        // Four cycles from L1, one more through a scaled index (Agner §24.16), as measured on the Steam Machine. A vector load and movq out of it
        // take 9 cycles there, so with movq out at 3 cycles a vector load takes 6.
        Load = (4, 5, 6),
        // Measured on the Steam Machine: a store and the load it forwards to take 8.8 cycles together, 9 for vectors, and a load that
        // covers only part of the store takes 19. Of loads matching a covering store with the same address registers, only a mov is renamed:
        // it takes the store's data at no cost with 12 other stores between, or 66 instructions, as far as the chain can show (12 stores
        // back: 6.56 cycles a copy, the stores' own). A load folded into and, adc, cmp, test, mul or mulx is not renamed, at any distance:
        // 6 cycles after the store's data (and [m] 7.0 to 7.3 a copy, 8 at none; mul [m] 9).
        Forward = new(Split: 19, Mov: (13, 9), Folded: (0, 6), Plain: 9, Vector: 9),
        // Measured on the Steam Machine: 9 cycles, and one more per 8 bits of quotient (r64: 9 for 1 bit, 15 for 62, 17 for a quotient of
        // 64 from rdx:rax; r32: 12 for 31). One starts every 7 to 9 cycles with rdx zero and every 12 at 128/64, so it holds its unit 5 less.
        Divide = (9, 8, -5),
        // Measured on the Steam Machine: mul and mulx start every cycle alone, but every 2 beside one or two cmovs (ALU0 and ALU3) and
        // every 1.08 beside one shl (ALU1 and ALU2); beside k cmovs every (k + 2) / 2. So the high half holds ALU0 or ALU3 two cycles.
        High = (Ends, 2),
        // Measured on the Steam Machine: a branch misprediction costs 18.5 to 18.8 cycles in all; Again stays Agner's estimate (§3.13: 15–18).
        // Fresh inputs mispredict at the same rate here as on Steam Deck, probe by probe, so the share stays Steam Deck's.
        Miss = (18, 19, 30),
        // uops.info: pdep and pext one µop of 3 cycles, one each cycle, whatever the mask.
        Scatter = (3, 0, -2),
        Rows = Rows,
        Fuses = Fuses,
    };

    /// <summary>Returns the Zen 4 timing row for <paramref name="i"/>; throws if the opcode has no entry.</summary>
    static Timing Rows(in Instruction i) => (i.Map, i.Opcode) switch {
        (0, 0x33) when !i.Memory && i.Reg == i.Rm => new(1, Alu, Uses.RegOut | Set),
        (0, < 0x40) => Whole(i.Opcode >> 3, (i.Opcode & 2) != 0 ? Both : Uses.RegIn | Uses.RmIn | Uses.RmOut),
        (0, 0x80 or 0x81 or 0x83) => Whole(i.Extension, Uses.RmIn | Uses.RmOut),
        (0, >= 0x50 and < 0x58) => new(0, 0, Uses.RmIn),
        (0, >= 0x58 and < 0x60) => new(0, 0, Uses.RmOut),
        (0, 0x63) or (1, 0xBE or 0xBF) => new(1, Alu, Into),
        (0, 0x69 or 0x6B) => new(3, One, Into | Set),
        (0, 0x84 or 0x85) => new(1, Alu, Uses.RegIn | Uses.RmIn | Set),
        (0, 0x87) when !i.Memory => new(0, 0, Uses.RegIn | Uses.RegOut | Uses.RmIn | Uses.RmOut, 1, 2),
        // A locked exchange, compare-exchange or add: one each 8 cycles against Zen 2's 17 (uops.info, XCHG, CMPXCHG_LOCK, XADD_LOCK).
        (0, 0x87) => new(8, Stores, Uses.RegIn | Uses.RegOut | Uses.RmIn | Uses.RmOut, 8),
        (0, 0x88 or 0x89) => new(0, 0, Uses.RegIn | Uses.RmOut),
        (0, 0x8B) => new(0, 0, Into),
        // uops.info: base, index and displacement take 2 cycles and two µops; base and scaled index without one, a cycle.
        (0, 0x8D) => i.Index >= 0 && i.Disp != 0 ? new(2, One | Two, Uses.RegOut, 1, 2) : new(1, Alu, Uses.RegOut),
        (0, 0x99) => new(1, Alu, Uses.AxIn | Uses.DxOut),
        (0, >= 0xB8 and < 0xC0) => new(0, Alu, Uses.RmOut),
        // Shifts and rotates run on ALU1 and ALU2 alone (uops.info: SHL, ROL, one each half cycle).
        (0, 0xC1) => new(1, One | Two, Uses.Changes),
        (0, 0xC7) => new(0, i.Memory ? 0 : Alu, Uses.RmOut),
        (0, 0xD3) => new(1, One | Two, Uses.Changes | Uses.CxIn),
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
        // uops.info: cpuid one each 146 cycles against Zen 2's 126.
        (1, 0xA2) => new(146, Alu, Uses.AxIn | Uses.CxIn | Uses.AxOut | Uses.BxOut | Uses.CxOut | Uses.DxOut, 146),
        (1, 0xAE) => new(8, F01, Uses.None, 8),
        // uops.info: shld and shrd take 2 cycles, four µops and one each 1.5 cycles, against 3, six and 3 on Zen 2.
        (1, 0xA4 or 0xAC) => new(2, One | Two, Uses.RegIn | Uses.Changes, 3, 7),
        (1, 0xAF) => new(3, One, Both | Set),
        (1, 0xB1) => new(8, Stores, Uses.AxIn | Uses.AxOut | Uses.RegIn | Uses.RmIn | Uses.RmOut | Set, 8, 5),
        (1, 0xC1) => new(8, Stores, Uses.RegIn | Uses.RegOut | Uses.RmIn | Uses.RmOut | Set, 8, 2),
        (1, 0xB6 or 0xB7) => i.Memory ? new(0, 0, Into) : new(1, Alu, Into),
        (1, 0xB8 or 0xBD) => new(1, Alu, Into | Set),
        // uops.info: tzcnt is one µop of a cycle, where Zen 2 takes two of 2.
        (1, 0xBC) => new(1, Alu, Into | Set),
        (1, 0xBA) => new(1, One | Two, Uses.RmIn | Uses.CarryOut),
        // uops.info: every cmovcc and setcc is one µop on ALU0 or ALU3, the two-µop conditions of Zen 2 too.
        (1, >= 0x40 and < 0x50) => new(1, Ends, Both | Condition(i.Opcode)),
        (1, >= 0x90 and < 0xA0) => new(1, Ends, Uses.RmIn | Uses.RmOut | Condition(i.Opcode)),
        (1, >= 0xC8 and < 0xD0) => new(1, Alu, Uses.RmIn | Uses.RmOut),
        // uops.info: vzeroupper is one µop, where Zen 2 takes twelve.
        (1, 0x77) => new(0, 0, Uses.None),

        (1, 0x10 or 0x28 or 0x6F) => new(0, 0, Into | Uses.Vectors),
        (1, 0x11 or 0x29 or 0x7F) => new(0, 0, Uses.RegIn | Uses.RmOut | Uses.Vectors),
        // uops.info: a move between a general and a vector register takes a cycle more than on Zen 2, and two µops into a vector one.
        (1, 0x6E) => new(4, F3, Into | Uses.RegVector, 1, 2),
        // Measured on the Steam Machine: in and out again take 7 cycles, not 8. The chains fix only the sum; the two µops in take the 4.
        (1, 0x7E) => new(3, F2, Uses.RegIn | Uses.RmOut | Uses.RegVector),
        // uops.info: cvtsi2sd a cycle less than on Zen 2 (8 against 9).
        (1, 0x2A) => new(6, F3, Into | Uses.RegVector, 1, 2),
        (1, 0x2C or 0x2D) => new(6, F3, Into | Uses.RmVector, 1, 2),
        (1, 0x2E) => new(5, F01, Uses.RegIn | Uses.RmIn | Uses.Vectors | Set, 1, 2),
        // uops.info: sqrtsd 21 cycles, one each 8.4; sqrtss 15, one each 5.
        (1, 0x51) => i.Prefix == 0xF2 ? new(21, Roots, Packs, 9) : new(15, Roots, Packs, 5),
        (1, 0x57 or 0xEF) when (i.Vex ? i.First == i.Rm : i.Reg == i.Rm) && !i.Memory => new(0, 0, Uses.RegOut | Uses.RegVector),
        (1, 0x58 or 0x5C) => new(3, F23, Packs),
        (1, 0x59) => new(3, F01, Packs),
        // uops.info: minsd and maxsd take 2 cycles on FP2 or FP3.
        (1, 0x5D or 0x5F) => new(2, F23, Packs),
        // uops.info: divsd 13 cycles, one each 5; divss 11, one each 3.
        (1, 0x5E) => i.Prefix == 0xF2 ? new(13, Roots, Packs, 5) : new(11, Roots, Packs, 3),
        (1, 0x57 or 0xDB or 0xEB or 0xEF) => new(1, Float, Packs),
        // uops.info: integer vector additions, subtractions and compares run on all four pipes.
        (1, 0xD4 or 0xFA or 0xFB or 0xFE or 0x76 or 0x75 or 0x74 or 0xFC or 0xFD or 0xF8 or 0xF9 or 0xDC or 0xDD or 0xD8 or 0xD9 or 0xDA or 0xDE) => new(1, Float, Packs),
        // Measured on the Steam Machine (design/zen4/pipes.py): integer products on the pipes of the floating-point ones, shuffles on three pipes.
        (1, 0xF4) => new(3, F01, Packs),
        // Cycles taken over from Zen 2, where they are measured.
        (1, 0xF6 or 0xD5) => new(3, F01, Packs),
        (3, 0x02 or 0x0E) => new(1, Float, Packs),
        (1, 0xD7) => new(5, F12, Into | Uses.RmVector),
        (2, 0x41) => new(3, F03, Into | Uses.Vectors, 2),
        (1, 0x62 or 0x6C or 0xC6) => new(1, F1 | F23, Packs),
        (1, 0x70) => new(1, F1 | F23, Into | Uses.Vectors),
        // Measured there too: shifts by a constant on the pipes of the floating-point sums.
        (1, 0x71 or 0x72 or 0x73) => new(1, F23, Uses.RmIn | (i.First > 0 ? Uses.FirstOut : Uses.RmOut) | Uses.Vectors),
        (2, 0xF0 or 0xF1) when i.Prefix == 0xF2 => new(3, One, Both),
        (2, 0xF0) => new(1, Alu, Into),
        (2, 0xF1) => new(1, Alu, Uses.RegIn | Uses.RmOut),
        // adcx (66) and adox (F3) add with the carry, CF or OF alone, in one ALU µop of a cycle as adc (uops.info); mulx is the VEX form.
        (2, 0xF6) when !i.Vex && i.Prefix == 0x66 => new(1, Alu, Both | Uses.CarryIn | Uses.CarryOut),
        (2, 0xF6) when !i.Vex && i.Prefix == 0xF3 => new(1, Alu, Both | Uses.FlagsIn | Uses.FlagsOut),
        (2, 0xF6) when i.Vex => new(3, One, Uses.RmIn | Uses.DxIn | Uses.RegOut | Uses.FirstOut | Uses.Later, 1, 2),
        // uops.info: pdep (F2) and pext (F3) one µop of 3 cycles on ALU1, against Zen 2's microcode.
        (2, 0xF5) when i.Prefix is 0xF2 or 0xF3 => Core.Deposited(new(0, One, Into | Uses.FirstIn), i.Wide ? 64 : 32),
        (2, 0xF2) => new(1, Alu, Into | Uses.FirstIn | Uses.Sets),
        // uops.info: bextr, shlx, sarx and shrx on ALU1 or ALU2.
        (2, 0xF7) => new(1, One | Two, Into | Uses.FirstIn),
        // Measured on the Steam Machine: movq in, ptest, and cmovz take 10 cycles, so ptest takes 5; two µops (uops.info).
        (2, 0x17) => new(5, F12, Uses.RegIn | Uses.RmIn | Uses.Vectors | Set, 1, 2),
        // uops.info: pshufb 2 cycles.
        (2, 0x00) => new(2, F12, Packs),
        // uops.info: pmulld 3 cycles, one each half cycle.
        (2, 0x40) => new(3, F01, Packs),
        (2, 0x38 or 0x3A or 0x3B or 0x3C or 0x3E or 0x3F or 0x39 or 0x3D) => new(1, Float, Packs),
        // Measured on the Steam Machine (design/zen4/pipes.py): vpcmpeqq and vpcmpgtq 2 cycles, on the pipes of the products.
        (2, 0x29 or 0x37) => new(2, F01, Packs),
        (2, 0x58 or 0x59 or 0x78 or 0x79) => new(1, F12, Into | Uses.Vectors),
        // uops.info: sha256rnds2 one each cycle, against 2 on Zen 2; sha256msg1 3 cycles, sha256msg2 4 (the Steam Machine; uops.info 5).
        (2, 0xCB) => new(4, F01, Packs | Uses.FirstIn, 2),  // sha256rnds2 also reads xmm0: First is 0 without VEX.
        (2, 0xCC) => new(3, F01, Packs, 1, 2),
        (2, 0xCD) => new(4, F01, Packs, 4, 4),
        // uops.info: vpermq one µop of 4 cycles, one each half cycle.
        (3, 0x00) => new(4, F12, Into | Uses.Vectors),
        (3, 0x0F) => new(2, F12, Packs),
        // Measured on the Steam Machine: pinsrq and pextrq take 8 cycles together, so each takes 4.
        (3, 0x16) => new(4, F2, Uses.RegIn | Uses.RmOut | Uses.RegVector, 2, 2),
        (3, 0x22) => new(4, F12, Both | Uses.RegVector, 2, 2),
        // uops.info: vinserti128 and vextracti128 a cycle, more than one a cycle.
        (3, 0x38) => new(1, F12, Packs),
        (3, 0x39) => new(1, F12, Uses.RegIn | Uses.RmOut | Uses.Vectors),
        // Measured here (design/zen4/evex): vpternlogd and vpternlogq take a cycle through each input, four each cycle, and two of 64 bytes.
        (3, 0x25) => new(1, Float, Both | Uses.FirstIn | Uses.Vectors, i.Size == 64 ? 2 : 1),
        (3, 0x4C) => new(1, F01, Packs),  // vpblendvb also reads the mask that its immediate names, which no row can say.
        // Measured on the Steam Machine: pclmulqdq and vpclmulqdq 4 cycles in a chain, one each 2 cycles side by side.
        (3, 0x44) => new(4, F01, Packs, 4, 4),
        // uops.info: rorx on ALU1 or ALU2.
        (3, 0xF0) => new(1, One | Two, Into),
        _ => throw new InvalidOperationException($"Missing Zen 4 timing entry for opcode {i.Map}/0x{i.Opcode:x2}; add a case to {nameof(Zen4)}.{nameof(Rows)}."),
    };

    /// <summary>
    /// Returns whether Zen 4 fuses <paramref name="c"/> (<c>add</c>, <c>or</c>, <c>and</c>, <c>sub</c>, <c>xor</c>, <c>cmp</c>, or <c>test</c>)
    /// with a following conditional jump (Agner §24.4), excluding RIP-relative memory operands and operands with both a displacement and an immediate.
    /// </summary>
    static bool Fuses(Instruction c) {
        if (c.Map != 0 || c.Memory && (c.Base < 0 || c.Disp != 0 && c.Opcode is 0x80 or 0x81 or 0x83 or 0xF6 or 0xF7)) {
            return false;
        }
        bool Op(int op) => op is 0 or 1 or 4 or 5 or 6 or 7;
        return c.Opcode < 0x40 ? Op(c.Opcode >> 3) : c.Opcode is 0x80 or 0x81 or 0x83 && Op(c.Extension) || c.Opcode is 0x84 or 0x85 || c.Opcode is 0xF6 or 0xF7 && c.Extension == 0;
    }

    /// <summary>ALU group-1 timing (<c>add</c>, <c>or</c>, <c>adc</c>, <c>sbb</c>, <c>and</c>, <c>sub</c>, <c>xor</c>, <c>cmp</c>).</summary>
    static Timing Whole(int op, Uses uses) => new(1, Alu, (op == 7 ? uses & ~(uses.HasFlag(Uses.RegOut) ? Uses.RegOut : Uses.RmOut) : uses) | (op is 2 or 3 ? Uses.CarryIn : 0) | Set);

    static Uses Condition(int opcode) => (opcode & 14) switch { 2 => Uses.CarryIn, 6 => Uses.CarryIn | Uses.FlagsIn, _ => Uses.FlagsIn };
}
