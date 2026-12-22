using System.Collections.Concurrent;
using Puck.Compiler;
using Puck.Compiler.X64;

namespace Puck.Laws;

// Verifies every register written by an emitted instruction span (including deferred cold fragments) is
// declared by the operation: a definition's home, `Emitter.Demands`, allocator temps, call clobbers, return
// restores, or a register saved and restored within the same span, in a register or a slot. Decodes bytes with an independent write
// table (missing opcodes fail). Also checks `rsp` changes and `vzeroupper` occur only at calls/returns, and
// callee-saved writes are prologue-saved or span-restored. Reports which `Emitter.Scratch` registers each form
// writes. Both omitted-`r10` and omitted-`Emitter.Demands` checks must fail.
public static class X64Declared {
    static readonly Gpr[] Kept = [Gpr.Rbx, Gpr.Rbp, Gpr.R12, Gpr.R13, Gpr.R14, Gpr.R15];
    static readonly Gpr[] Clobbered = [Gpr.Rax, Gpr.Rcx, Gpr.Rdx, Gpr.Rsi, Gpr.Rdi, Gpr.R8, Gpr.R9, Gpr.R10, Gpr.R11];

    /// <summary>Bit masks of general and vector registers written by an instruction, plus stack, upper-lane clear, and call flags.</summary>
    public readonly record struct Writes(int Gprs, int Vectors, bool Stack, bool Uppers, bool Call);

    public static void Declared() => Run(5, 40);

    public static void Run(int seed, int programs) {
        var seen = new ConcurrentBag<Emitter.Emitted>();
        Emitter.Watch.Value = seen.Add;
        try {
            foreach (var sources in new[] {
                MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu"),
                MappedModules.Sources([.. Directory.GetFiles(Path.Combine(Paths.Root, "src", "stub"), "*.puck"), $"src/stub/{(OperatingSystem.IsWindows() ? "win" : "linux")}", "src/stub/test-root", "src/std"]),
                MappedModules.Sources("worlds", "src/std"),
            }) {
                var c = new Session().Compile(sources, true);
                Assert.True(c.All.Count == 0, string.Join('\n', c.All.Take(5)));
            }
            X64Programs.Differ(programs, seed);
            X64Forms.Run(seed, 1);
        } finally {
            Emitter.Watch.Value = null;
        }
        var all = seen.ToArray();
        Assert.True(all.Length > 500, $"only {all.Length} functions emitted; too few to verify");

        var faults = Judge(all, 0, true, out var forms, out var spans, out var cold);
        Assert.True(faults.Count == 0, $"{faults.Count} undeclared register writes (first 8): {string.Join("\n", faults.Take(8))}");
        Assert.True(Judge(all, Demand.Bit(Gpr.R10), true, out _, out _, out _).Count > 0, "omitting `r10` from declared writes must fail");
        Assert.True(Judge(all, 0, false, out _, out _, out _).Count > 0, "omitting `Emitter.Demands` must fail");
        var writing = forms.Where(f => f.Value != 0).OrderBy(f => f.Key, StringComparer.Ordinal).ToList();
        Console.WriteLine($"x86/declared: {all.Length} functions, {spans} spans ({cold} cold), {forms.Count} forms; {writing.Count} forms write scratch registers:");
        foreach (var (form, mask) in writing) {
            Console.WriteLine($"  {form}: {Named(mask)}");
        }
    }

    static string Named(int mask) => string.Join(" ", Enumerable.Range(0, 32).Where(k => (mask >> k & 1) != 0).Select(k => k < 16 ? ((Gpr)k).ToString().ToLowerInvariant() : $"xmm{k - 16}"));

    static string Form(Operation o) => o.Code switch {
        Code.Unary => $"Unary.{o.UnaryOp}",
        Code.Convert => $"Convert.{o.ConvertOp}",
        Code.Atomic => $"Atomic.{o.AtomicOp}",
        Code.Packed => $"Packed.{o.PackedOp}",
        Code.Label or Code.Jump or Code.JumpUnless or Code.Turn or Code.Moves or Code.Parameters or Code.Return or Code.Call or Code.Arith or Code.Compare or Code.Select
            or Code.Load or Code.Store or Code.Update or Code.Address or Code.AddressOf or Code.Buffer or Code.Divide or Code.MultiplyWide or Code.MultiplyCarryless
            or Code.Checksum or Code.Deposit or Code.Extract or Code.Carry or Code.Xcr0 or Code.Fault or Code.Accumulate => $"{o.Code}",
    } + $" {o.Kind}";

    static List<string> Judge(Emitter.Emitted[] all, ulong dropped, bool rdx, out Dictionary<string, int> forms, out int spans, out int cold) {
        var faults = new List<string>();
        forms = [];
        (spans, cold) = (0, 0);
        foreach (var e in all) {
            var (f, homes, code) = (e.Function, e.Homes, e.Code.Code);
            foreach (var (i, from, to) in e.Spans) {
                spans++;
                cold += from >= e.Body ? 1 : 0;
                var o = f.Operations[i];
                var (gprs, vectors) = (0, 0);
                foreach (var d in o.Defines) {
                    if (homes.Homes[d] is { InRegister: true } h) {
                        if (f.IsFloat[d]) vectors |= 1 << h.Number; else gprs |= 1 << h.Number;
                    }
                }
                var mayStack = o.Code is Code.Call or Code.Return;
                if (o.Code == Code.Call) {
                    gprs |= Clobbered.Aggregate(0, (m, r) => m | 1 << (int)r);
                    vectors = 0xFFFF;
                }
                if (o.Code == Code.Return) {
                    gprs |= homes.Saved.Aggregate(1 << (int)Gpr.Rbp, (m, r) => m | 1 << (int)r);
                    foreach (var p in o.Call!.Results) {
                        if (p.Kind == PlaceKind.Gpr) gprs |= 1 << p.Number; else if (p.Kind == PlaceKind.Xmm) vectors |= 1 << p.Number;
                    }
                }
                // What the operation declares (Emitter.Demands), and the temps the allocator gave it.
                if (rdx) {
                    var held = Emitter.Demands(o).Held & ~dropped;
                    var d = Emitter.Demands(o);
                    gprs |= (int)(held & 0xFFFF);
                    vectors |= (int)(held >> Demand.Vectors & 0xFFFF);
                    // A copy, call, return or parameter list stages through registers no value holds there (Allocator.Result.Free).
                    var free = i < homes.Free.Length ? homes.Free[i] : 0;
                    gprs |= (int)(free & 0xFFFF);
                    vectors |= (int)(free >> Demand.Vectors & 0xFFFF);
                    // Registers the allocator loaded spilled values into for the operation, or stores them from.
                    foreach (var r in homes.Reloads.GetValueOrDefault(i) ?? []) {
                        if (f.IsFloat[r.Value]) vectors |= 1 << r.Register; else gprs |= 1 << r.Register;
                    }
                    if (homes.Temps.TryGetValue(i, out var given)) {
                        for (var k = 0; k < given.Length; k++) {
                            if (k < d.Temps) gprs |= 1 << given[k]; else vectors |= 1 << given[k];
                        }
                    }
                }
                var taken = 0;
                // What each register holds: its own value at the start (0..15 general, 16..31 vector), a copy of another's, or a new one.
                var holds = Enumerable.Range(0, 32).ToArray();
                var fresh = 32;
                // What each 8-byte slot the span stored to holds, for a register parked in one and loaded back (Spare.Slot).
                var parked = new Dictionary<(int, int, long), int>();
                var later = new List<(Instruction Step, int Register)>();
                for (var at = from; at < to;) {
                    Instruction step;
                    Writes w;
                    try {
                        step = Instruction.Read(code, at);
                        w = Of(code, step);
                    } catch (Exception x) when (x is InvalidOperationException or IndexOutOfRangeException or ArgumentOutOfRangeException) {
                        faults.Add($"{f.Name} op {i} ({Form(o)}) at {at}: {x.Message}");
                        break;
                    }
                    at = step.Next;
                    var copied = step is { Map: 0, Opcode: 0x8B or 0x89, Memory: false, Wide: true } ? holds[step.Opcode == 0x8B ? step.Rm : step.Reg]
                        : step is { Map: 0, Opcode: 0x8B, Memory: true, Wide: true } ? parked.GetValueOrDefault((step.Base, step.Index, step.Disp), -1) : -1;
                    if (step is { Map: 0, Opcode: 0x89, Memory: true, Wide: true }) parked[(step.Base, step.Index, step.Disp)] = holds[step.Reg];
                    if (w.Call) parked.Clear();
                    for (var r = 0; r < 32; r++) {
                        if (((r < 16 ? w.Gprs >> r : w.Vectors >> (r - 16)) & 1) == 0) continue;
                        holds[r] = copied >= 0 ? copied : fresh++;
                        later.Add((step, r));
                    }
                    if (w.Stack && !mayStack) {
                        faults.Add($"{f.Name} op {i} ({Form(o)}) at {step.At}: moves rsp");
                    }
                    if (w.Uppers && !mayStack) {
                        faults.Add($"{f.Name} op {i} ({Form(o)}) at {step.At}: clears the upper lanes of every vector register");
                    }
                    if (w.Call && o.Code != Code.Call) {
                        faults.Add($"{f.Name} op {i} ({Form(o)}) at {step.At}: calls, which only a call may");
                    }
                }
                // Track registers written and restored within the same span; allowed, and listed per form.
                foreach (var (step, r) in later) {
                    // Demand.Vectors is 16, so a register's index here is its bit in a demand's mask.
                    var (declared, scratching, restored) = (r < 16 ? (gprs >> r & 1) != 0 : (vectors >> (r - 16) & 1) != 0, (Emitter.Scratch >> r & 1) != 0, holds[r] == r);
                    var named = r < 16 ? ((Gpr)r).ToString() : $"xmm{r - 16}";
                    if (scratching || !declared && restored) {
                        taken |= 1 << r;
                    }
                    if (!declared && !restored && !(r == (int)Gpr.Rsp && mayStack)) {
                        faults.Add($"{f.Name} op {i} ({Form(o)}) at {step.At}: writes {named}, which it does not declare [{Convert.ToHexString(code, step.At, step.Next - step.At)}]");
                    }
                    if (r < 16 && Kept.Contains((Gpr)r) && !homes.Saved.Contains((Gpr)r) && o.Code != Code.Return && !restored) {
                        faults.Add($"{f.Name} op {i} ({Form(o)}) at {step.At}: writes callee-saved {named}, which the prologue did not save");
                    }
                }
                forms[Form(o)] = forms.GetValueOrDefault(Form(o)) | taken;
            }
        }
        return faults;
    }

    // Independent table of registers written by each emitted opcode (Intel SDM vol. 2); memory operands write no register.
    public static Writes Of(ReadOnlySpan<byte> code, Instruction step) {
        var i = step;
        var p = i.At;
        while (code[p] is 0x66 or 0xF2 or 0xF3 or 0xF0) p++;
        var vex = code[p] == 0xC4;
        int G(int r) => 1 << r;
        var rm = i.Memory ? 0 : G(i.Rm);
        var vrm = i.Memory ? 0 : G(i.Rm);
        Writes R(int gprs) => new(gprs, 0, false, false, false);
        Writes V(int vectors) => new(0, vectors, false, false, false);
        var ext = i.Reg & 7;
        Writes Unknown() => throw new InvalidOperationException($"x86/declared has no row for opcode {i.Map}/0x{i.Opcode:x2} /{ext} (prefix 0x{i.Prefix:x2}{(vex ? ", VEX" : "")})");
        return (i.Map, i.Opcode) switch {
            (0, < 0x40) when (i.Opcode & 7) < 4 => (i.Opcode >> 3) == 7 ? R(0) : R((i.Opcode & 2) != 0 ? G(i.Reg) : rm),
            (0, >= 0x50 and < 0x58) => new(0, 0, true, false, false),
            (0, >= 0x58 and < 0x60) => new(G(i.Rm), 0, true, false, false),
            (0, 0x63 or 0x69 or 0x6B or 0x8B or 0x8D) => R(G(i.Reg)),
            (0, 0x80 or 0x81 or 0x83) => R(ext == 7 ? 0 : rm),
            (0, 0x84 or 0x85) => R(0),
            (0, 0x87) => R(G(i.Reg) | rm),
            (0, 0x88 or 0x89 or 0xC1 or 0xD3 or 0xC7) when i.Opcode != 0xC7 || ext == 0 => R(rm),
            (0, 0x99) => R(G((int)Gpr.Rdx)),
            (0, >= 0xB8 and < 0xC0) => R(G(i.Rm)),
            (0, 0xF6 or 0xF7) => ext switch {
                0 or 1 => R(0),
                2 or 3 => R(rm),
                _ => R(G((int)Gpr.Rax) | (i.Opcode == 0xF7 ? G((int)Gpr.Rdx) : 0)),
            },
            (0, 0xFF) => ext switch {
                0 or 1 => R(rm),
                2 => new(0, 0, false, false, true),
                4 => R(0),
                6 => new(0, 0, true, false, false),
                _ => Unknown(),
            },
            (0, 0xE8) => new(0, 0, false, false, true),
            (0, 0xC3 or 0xE9 or 0xEB or 0x90 or 0xCC or 0xF9) or (0, >= 0x70 and < 0x80) or (1, >= 0x80 and < 0x90) or (1, 0x1F or 0xB9) => R(0),
            (1, 0x01) when code[i.Next - 1] == 0xD0 => R(G((int)Gpr.Rax) | G((int)Gpr.Rdx)),
            (1, 0xA2) => R(G((int)Gpr.Rax) | G((int)Gpr.Rbx) | G((int)Gpr.Rcx) | G((int)Gpr.Rdx)),
            (1, 0xAE) => R(0),
            (1, 0xA4 or 0xAC) => R(rm),
            (1, 0xAF or 0xB6 or 0xB7 or 0xBE or 0xBF or 0xB8 or 0xBC or 0xBD) or (1, >= 0x40 and < 0x50) => R(G(i.Reg)),
            (1, 0xB1) => R(G((int)Gpr.Rax) | rm),
            (1, 0xC1) => R(G(i.Reg) | rm),
            (1, 0xBA) => R(ext == 4 ? 0 : rm),
            (1, >= 0x90 and < 0xA0) or (1, >= 0xC8 and < 0xD0) => R(rm),
            (1, 0x77) => new(0, 0, false, true, false),
            (1, 0x10 or 0x28 or 0x6F or 0x6E or 0x2A or 0x51 or 0x57 or 0x58 or 0x59 or 0x5C or 0x5D or 0x5E or 0x5F) => V(G(i.Reg)),
            (1, 0xDB or 0xEB or 0xEF or 0xD4 or 0xFA or 0xFB or 0xFE or 0x76 or 0xF4 or 0x62 or 0x6C or 0xC6 or 0x70) => V(G(i.Reg)),
            (1, 0x74 or 0xD8 or 0xDA or 0xDC or 0xDE or 0xF8 or 0xFC) => V(G(i.Reg)),  // On bytes: equal, held difference, least, held sum, greatest, difference, sum.
            (1, 0x75 or 0xD5 or 0xD9 or 0xDD or 0xF9 or 0xFD) => V(G(i.Reg)),  // On 16 bits: equal, product, held difference, held sum, difference, sum.
            (1, 0xD7) => R(G(i.Reg)),  // `vpmovmskb` puts the top bit of each byte into a general register.
            (1, 0xF6) => V(G(i.Reg)),  // `vpsadbw` adds the differences of each eight bytes.
            (1, 0x11 or 0x29 or 0x7F) => V(vrm),
            (1, 0x7E) when i.Prefix == 0xF3 => V(G(i.Reg)),
            (1, 0x7E) => R(rm),
            (1, 0x2C or 0x2D) => R(G(i.Reg)),
            (1, 0x2E) => R(0),
            // The shifts by an immediate write vvvv under VEX, r/m otherwise.
            (1, 0x71 or 0x72 or 0x73) => V(vex ? G(i.First) : vrm),
            (2, 0xF0 or 0xF1) when i.Prefix == 0xF2 => R(G(i.Reg)),
            (2, 0xF0) => R(G(i.Reg)),
            (2, 0xF1) => R(rm),
            (2, 0xF6) => R(G(i.Reg) | G(i.First)),
            (2, 0xF2 or 0xF7) => R(G(i.Reg)),
            (2, 0xF5) => R(G(i.Reg)),  // bzhi, and pdep and pext (prefix F2, F3), write only their destination.
            (2, 0x17) => R(0),
            (2, 0x00 or 0x29 or 0x37 or 0x40 or 0x41 or 0x58 or 0x59 or 0x78 or 0x79 or 0xCB or 0xCC or 0xCD) or (2, >= 0x38 and < 0x40) => V(G(i.Reg)),
            (3, 0x00 or 0x02 or 0x0E or 0x0F or 0x22 or 0x25 or 0x38 or 0x44 or 0x4C) => V(G(i.Reg)),
            (3, 0x16) => R(rm),
            (3, 0x39) => V(vrm),
            (3, 0xF0) => R(G(i.Reg)),
            _ => Unknown(),
        };
    }
}
