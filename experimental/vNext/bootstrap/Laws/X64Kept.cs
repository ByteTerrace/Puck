using System.Collections.Concurrent;
using Puck.Compiler;
using Puck.Compiler.X64;

namespace Puck.Laws;

// x86/kept: a register that still holds a number is not loaded with it again (`Assembler.Move`), and never holds another.
// 1. Code assembled by hand gives the number after every form that writes the register between two loads of it, and after a label that
//    another way reaches with another number. With a label that keeps what the registers held (`Plants.LabelKeeps`) it must give the wrong one.
//    A second load into the same register is no byte, and a number of ten bytes that another register holds is a copy of three.
// 2. The assembler's table of what an instruction may write (`Assembler.Written`) names every register that the table of x86/declared
//    names, over all code of std, the node and the worlds. A table that lacks `rdx` must fail.
// 3. std has fewer loads of ten bytes than it has where every number is loaded again (`Plants.NothingKept`), and is no byte longer anywhere.
// 4. Drawn code of loads, operations, jumps ahead and labels leaves in every register what the same code leaves where every number is
//    loaded again, for every way through it; it is shorter; and with `Plants.LabelKeeps` some drawn code must leave another number.
public static unsafe class X64Kept {
    static readonly ulong[] Numbers = [One, Other, 0x4000_0000_0000_0000, 0x1FFF_FFFF_FFFF_FFFF, 77, 0xFFFF_FFFF];
    /// <summary>Registers that no convention asks a function to keep; <c>r9</c> holds what the function is given.</summary>
    static readonly Gpr[] Free = [Gpr.Rax, Gpr.Rcx, Gpr.Rdx, Gpr.R8, Gpr.R10, Gpr.R11];

    /// <summary>Code that <paramref name="seed"/> draws: a function of one number that folds what its registers hold at the end into <c>rax</c>.</summary>
    static byte[] Drawn(int seed, string? plant) {
        var rng = new Random(seed);
        Gpr Any() => Free[rng.Next(Free.Length)];
        Plants.Now = plant;
        try {
            var a = new Assembler();
            a.Move(Gpr.R9, Given);
            foreach (var r in Free) a.Move(r, (ulong)(11 * (int)r + 3));
            var ahead = new List<(Label Label, int At)>();
            for (var step = 0; step < 60; step++) {
                foreach (var (label, _) in ahead.Where(l => l.At == step)) a.Bind(label);
                var (d, s) = (Any(), Any());
                switch (rng.Next(20)) {
                    case < 8: a.Move(d, Numbers[rng.Next(Numbers.Length)]); break;
                    case 8: a.Arith((Alu)rng.Next(7), d, s); break;
                    case 9: a.Arith(Alu.Cmp, d, s); break;
                    case 10: a.Arith(rng.Next(2) == 0 ? Alu.Add : Alu.Xor, d, rng.Next(1, 100)); break;
                    case 11: if (rng.Next(2) == 0) a.Negate(d); else a.Shifted(rng.Next(2) == 0 ? Shift.Left : Shift.Right, d, rng.Next(1, 9)); break;
                    case 12: a.Move(d, s); break;
                    case 13: a.Exchange(d, s); break;
                    case 14: a.Address(d, new Mem(s, rng.Next(-9, 9))); break;
                    case 15: a.Push(s); a.Pop(d); break;
                    case 16: if (rng.Next(2) == 0) a.MultiplyWide(s, false); else a.SignIntoRdx(true); break;
                    case 17: a.Select(Cc.Below, d, s); break;
                    default:
                        // A jump ahead that the given number decides, or one that always goes.
                        var label = a.NewLabel();
                        ahead.Add((label, step + rng.Next(1, 12)));
                        if (rng.Next(5) == 0) {
                            a.Jump(label);
                        } else {
                            a.Test(Gpr.R9, 1 << rng.Next(8), 8);
                            a.Jump(Cc.Equal, label);
                        }
                        break;
                }
            }
            foreach (var (label, at) in ahead.Where(l => l.At >= 60)) a.Bind(label);
            foreach (var r in Free.Skip(1)) {
                a.Shifted(Shift.Left, Gpr.Rax, 7);
                a.Arith(Alu.Xor, Gpr.Rax, r);
            }
            a.Return();
            return a.Finish().Code;
        } finally {
            Plants.Now = null;
        }
    }

    /// <summary>Holds <paramref name="programs"/> drawn codes to themselves with every number loaded again; returns the bytes saved and whether the planted label showed.</summary>
    public static (int Saved, bool Shown) Run(int seed, int programs) {
        var (saved, shown) = (0, false);
        for (var p = 0; p < programs; p++) {
            var draw = seed * 100_003 + p;
            var (plain, kept, planted) = (Drawn(draw, Plants.NothingKept), Drawn(draw, null), Drawn(draw, Plants.LabelKeeps));
            Assert.True(kept.Length <= plain.Length, $"drawn code {p} of seed {seed} is {kept.Length} bytes, and {plain.Length} where every number is loaded again");
            saved += plain.Length - kept.Length;
            using var one = Mapped.Settled(plain, []);
            using var two = Mapped.Settled(kept, []);
            using var three = Mapped.Settled(planted, []);
            for (var given = 0L; given < 256; given++) {
                var (want, got) = (((delegate* unmanaged<long, long>)one.Base)(given), ((delegate* unmanaged<long, long>)two.Base)(given));
                Assert.True(want == got, $"drawn code {p} of seed {seed}, given {given}: 0x{got:x} where every number loaded again gives 0x{want:x}\n{Convert.ToHexString(kept)}");
                shown |= ((delegate* unmanaged<long, long>)three.Base)(given) != want;
            }
        }
        return (saved, shown);
    }

    public static void Again(int seed) {
        var (saved, _) = Run(seed, 300);
        Console.WriteLine($"x86/kept: seed {seed}; 300 drawn codes leave what they leave with every number loaded again, in {saved} bytes fewer");
    }

    const ulong One = 0x7FFF_FFFF_FFFF_FFFF, Other = 0x8000_0000_0000_0001;
    static Gpr Given => OperatingSystem.IsWindows() ? Gpr.Rcx : Gpr.Rdi;

    /// <summary>What code that <paramref name="write"/> assembles, a function of one number, leaves in <c>rax</c>.</summary>
    static (ulong Result, int Bytes) Run(Action<Assembler> write, long given = 0) {
        var a = new Assembler();
        write(a);
        a.Return();
        var code = a.Finish().Code;
        using var mapped = Mapped.Settled(code, []);
        return ((ulong)((delegate* unmanaged<long, long>)mapped.Base)(given), code.Length);
    }

    public static void Kept() {
        // ---- by hand: the forms that write a register between two loads of the same number into it
        (string Name, Gpr Register, Action<Assembler> Form)[] forms = [
            ("add", Gpr.R10, a => a.Arith(Alu.Add, Gpr.R10, 1)),
            ("add of a register", Gpr.R10, a => a.Arith(Alu.Add, Gpr.R10, Gpr.R10)),
            ("sub from memory", Gpr.R10, a => { a.Push(Gpr.R10); a.Arith(Alu.Sub, Gpr.R10, new Mem(Gpr.Rsp, 0)); a.Pop(Gpr.R11); }),
            ("mov", Gpr.R10, a => a.Move(Gpr.R10, Given)),
            ("mov of 32 bits", Gpr.R10, a => a.Move32(Gpr.R10, Gpr.R10)),
            ("load", Gpr.R10, a => { a.Push(Given); a.Load(Gpr.R10, new Mem(Gpr.Rsp, 0)); a.Pop(Gpr.R11); }),
            ("pop", Gpr.R10, a => { a.Push(Given); a.Pop(Gpr.R10); }),
            ("lea", Gpr.R10, a => a.Address(Gpr.R10, new Mem(Gpr.R10, 5))),
            ("neg", Gpr.R10, a => a.Negate(Gpr.R10)),
            ("not", Gpr.R10, a => a.Not(Gpr.R10)),
            ("shl", Gpr.R10, a => a.Shifted(Shift.Left, Gpr.R10, 3)),
            ("imul", Gpr.R10, a => a.Multiply(Gpr.R10, Gpr.R10)),
            ("imul by a number", Gpr.R10, a => a.Multiply(Gpr.R10, Gpr.R10, 3)),
            ("cmov", Gpr.R10, a => { a.Arith(Alu.Cmp, Given, Given); a.Select(Cc.Equal, Gpr.R10, Given); }),
            ("setcc", Gpr.R10, a => { a.Arith(Alu.Cmp, Given, Given); a.Set(Cc.Equal, Gpr.R10); }),
            ("bswap", Gpr.R10, a => a.SwapBytes(Gpr.R10, 8)),
            ("movzx", Gpr.R10, a => a.Extend(Gpr.R10, Gpr.R10, 1, false)),
            ("movsx", Gpr.R10, a => a.Extend(Gpr.R10, Gpr.R10, 2, true)),
            ("xchg", Gpr.R10, a => a.Exchange(Gpr.R10, Gpr.R11)),
            ("xchg, the other operand", Gpr.R11, a => a.Exchange(Gpr.R10, Gpr.R11)),
            ("xor to zero", Gpr.R10, a => a.Zero(Gpr.R10)),
            ("lzcnt", Gpr.R10, a => a.LeadingZeros(Gpr.R10, Gpr.R10)),
            ("popcnt", Gpr.R10, a => a.CountOnes(Gpr.R10, Gpr.R10, 8)),
            ("shrd", Gpr.R10, a => a.ShiftRightDouble(Gpr.R10, Given, 7)),
            ("mul, the low word", Gpr.Rax, a => { a.Move(Gpr.R11, 3UL); a.MultiplyWide(Gpr.R11, false); }),
            ("mul, the high word", Gpr.Rdx, a => { a.Move(Gpr.Rax, 3UL); a.Move(Gpr.R11, 3UL); a.MultiplyWide(Gpr.R11, false); }),
            ("div, the rest", Gpr.Rdx, a => { a.Move(Gpr.Rax, 7UL); a.Zero(Gpr.Rdx); a.Move(Gpr.R11, 3UL); a.Divide(Gpr.R11, false, 3); }),
            ("cqo", Gpr.Rdx, a => { a.Move(Gpr.Rax, 3UL); a.SignIntoRdx(true); }),
        ];
        foreach (var (name, register, form) in forms) {
            var (got, _) = Run(a => {
                a.Move(Gpr.R10, One);
                a.Move(Gpr.R11, 77UL);
                a.Move(register, One);
                form(a);
                a.Move(register, One);
                a.Move(Gpr.Rax, register);
            }, 12345);
            Assert.True(got == One, $"after {name}, {register} is loaded with 0x{One:x} again and holds 0x{got:x}: the assembler takes the form to leave the register as it was");
        }

        // ---- a label that another way reaches with another number
        static void Joined(Assembler a) {
            var join = a.NewLabel();
            a.Move(Gpr.R10, One);
            a.Test(Given, Given);
            a.Jump(Cc.Equal, join);
            a.Move(Gpr.R10, Other);
            a.Bind(join);
            a.Move(Gpr.R10, Other);
            a.Move(Gpr.Rax, Gpr.R10);
        }
        foreach (var given in new[] { 0L, 1L }) {
            Assert.True(Run(Joined, given).Result == Other, $"after a label, the load of 0x{Other:x} gives 0x{Run(Joined, given).Result:x} for {given}");
        }
        Plants.Now = Plants.LabelKeeps;
        try {
            Assert.True(Run(Joined, 0).Result == One, "planted: with a label that keeps what the registers held, the way that jumps must arrive with the number of before");
        } finally {
            Plants.Now = null;
        }

        // ---- what is saved, in bytes
        var twice = Run(a => { a.Move(Gpr.R10, One); a.Move(Gpr.R10, One); a.Move(Gpr.Rax, Gpr.R10); });
        Assert.True(twice == (One, 10 + 3 + 1), $"a second load into the same register takes no byte: 0x{twice.Result:x} in {twice.Bytes} bytes");
        var copied = Run(a => { a.Move(Gpr.R10, One); a.Move(Gpr.R11, One); a.Move(Gpr.Rax, Gpr.R11); });
        Assert.True(copied == (One, 10 + 3 + 3 + 1), $"a number of ten bytes that another register holds is copied: 0x{copied.Result:x} in {copied.Bytes} bytes");
        var narrow = Run(a => { a.Move(Gpr.R10, 77); a.Move(Gpr.R11, 77UL); a.Move(Gpr.Rax, Gpr.R11); });
        Assert.True(narrow == (77, 6 + 6 + 3 + 1), $"a number of 32 bits is loaded as it is, not copied: {narrow.Result} in {narrow.Bytes} bytes");
        var called = new Assembler();
        called.Move(Gpr.R10, One);
        called.Call(Gpr.Rax);
        called.Move(Gpr.R10, One);
        Assert.True(called.Finish().Code.Length == 10 + 2 + 10, "a call leaves no register known");

        // ---- the table of written registers, over all code
        var seen = new ConcurrentBag<Emitter.Emitted>();
        Emitter.Watch.Value = seen.Add;
        try {
            foreach (var sources in new[] { MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu"), MappedModules.Sources("worlds", "src/std") }) {
                var c = new Session().Compile(sources, true);
                Assert.True(c.All.Count == 0, string.Join('\n', c.All.Take(5)));
            }
        } finally {
            Emitter.Watch.Value = null;
        }
        var (steps, lacking) = (0, 0);
        foreach (var e in seen) {
            var code = e.Code.Code;
            foreach (var (_, from, to) in e.Spans) {
                for (var at = from; at < to;) {
                    var step = Instruction.Read(code, at);
                    at = step.Next;
                    if (step.IsJump) continue;  // A jump is no part of what the assembler reads: it is laid when the code is finished.
                    var (declared, table) = (X64Declared.Of(code, step).Gprs, Assembler.Written(step));
                    Assert.True((declared & ~table) == 0, $"{e.Function.Name} at {step.At}: [{Convert.ToHexString(code, step.At, step.Next - step.At)}] writes registers 0x{declared:x4}, and the assembler's table names 0x{table:x4}");
                    lacking += (declared & ~(table & ~(1 << (int)Gpr.Rdx))) != 0 ? 1 : 0;
                    steps++;
                }
            }
        }
        Assert.True(seen.Count > 500 && steps > 100_000, $"only {seen.Count} functions and {steps} instructions were emitted; too few to hold the table to");
        Assert.True(lacking > 0, "planted: a table that lacks rdx must name fewer registers than some instruction writes");

        // ---- std, against every number loaded again
        static Dictionary<string, (int Loads, int Bytes)> Made(string? plant) {
            var all = new ConcurrentBag<Emitter.Emitted>();
            (Plants.Now, Emitter.Watch.Value) = (plant, all.Add);
            try {
                var c = new Session().Compile(MappedModules.Sources("src/std"), true);
                Assert.True(c.All.Count == 0, string.Join('\n', c.All.Take(5)));
            } finally {
                (Plants.Now, Emitter.Watch.Value) = (null, null);
            }
            var made = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
            foreach (var e in all) {
                var (code, loads) = (e.Code.Code, 0);
                foreach (var (_, from, to) in e.Spans) {
                    for (var at = from; at < to;) {
                        var step = Instruction.Read(code, at);
                        at = step.Next;
                        loads += step is { Map: 0, Opcode: >= 0xB8 and < 0xC0, Wide: true } ? 1 : 0;
                    }
                }
                // A function may be emitted more than once, for each target; its longest code stands for it on both sides.
                made[e.Function.Name] = made.TryGetValue(e.Function.Name, out var was) && was.Item2 >= code.Length ? was : (loads, code.Length);
            }
            return made;
        }
        // ---- drawn code
        var (saved, shown) = Run(1, 300);
        Assert.True(saved > 3000, $"300 drawn codes are only {saved} bytes shorter than with every number loaded again: they draw too few loads that a register still holds");
        Assert.True(shown, "planted: with a label that keeps what the registers held, some drawn code must leave another number");

        var (before, after) = (Made(Plants.NothingKept), Made(null));
        var longer = after.Where(x => before.TryGetValue(x.Key, out var b) && x.Value.Bytes > b.Bytes).Select(x => x.Key).ToList();
        Assert.True(longer.Count == 0, $"keeping numbers made {longer.Count} functions of std longer: {string.Join(", ", longer.Take(5))}");
        var (was10, now10) = (before.Values.Sum(x => x.Loads), after.Values.Sum(x => x.Loads));
        Assert.True(now10 < was10 - 50, $"std has {now10} loads of ten bytes, and {was10} where every number is loaded again: too few are saved");
        Console.WriteLine($"x86/kept: {forms.Length} forms by hand; 300 drawn codes are right in {saved} bytes fewer; {steps} instructions of {seen.Count} functions write no register the table does not name; std has {now10} loads of ten bytes where it had {was10}, and {after.Values.Sum(x => x.Bytes)} bytes where it had {before.Values.Sum(x => x.Bytes)}");
    }
}
