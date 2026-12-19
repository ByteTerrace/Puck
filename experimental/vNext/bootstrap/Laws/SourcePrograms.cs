using System.Text;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Random ticks in the language itself, each calling a fn made the same way. Most do not check as written; the compiler's
/// own fixes make them check, and then every proof it carried into PIR is put to the interpreter, which refuses a false one
/// (a divisor that is zero, a plain sum past its type, an index past its table), and the emitted code must leave the same state.
/// Beside each goes node code of the same making, which keeps arrays of structs and numbers and reaches them by index.
/// </summary>
public static class SourcePrograms {
    sealed class Generator(Random rng) {
        static readonly string[] Types = ["i32", "u32", "u8", "i64", "u64", "i128", "u128", "fixed", "bool"];
        readonly StringBuilder sb = new();
        readonly List<(string Name, string Type, bool Mutable)> scope = [];
        int next, depth, loops;
        /// <summary>What the names that stand throughout begin with: a fn's are not the state's.</summary>
        string own = "";
        /// <summary>Whether the code has the arrays of <see cref="Arrays"/> behind <c>block</c>.</summary>
        bool arrays;
        const int Items = 8, Numbers = 16;
        const string Arrays = "items: [Item; 8] = 0\n  words: [u64; 16] = 0\n  bytes: [u8; 16] = 0";

        string Pick(params string[] a) => a[rng.Next(a.Length)];
        void Line(string s) => sb.Append(' ', 2 * (depth + 1)).Append(s).Append('\n');

        /// <summary>An index of an array: a loop's counter as it is or moved, or any number held inside. The fixes hold what a proof does not.</summary>
        string Index(int count) {
            var near = scope.Where(v => v.Name[0] == 'i').Select(v => v.Name).ToList();
            if (near.Count > 0 && rng.Next(5) != 0) {
                var i = near[^(1 + rng.Next(Math.Min(2, near.Count)))];
                return rng.Next(6) switch { 0 => $"min({i} + 1, {count - 1})", 1 => $"{i} & {count - 1}", 2 => $"min({i} * 2, {count - 1})", _ => i };
            }
            return rng.Next(3) switch { 0 => rng.Next(count).ToString(), 1 => $"{Value("u32", 1)} & {count - 1}", _ => $"min({Value(Pick("u32", "u8"), 1)}, {count - 1})" };
        }

        /// <summary>An element or a member of one, or null for a type no array has.</summary>
        string? Element(string type) => type switch {
            "u32" => $"block.items[{Index(Items)}].{Pick("flags", "value", "step")}", "i64" => $"block.items[{Index(Items)}].score",
            "u64" => $"block.words[{Index(Numbers)}]", "u8" => rng.Next(2) == 0 ? $"block.bytes[{Index(Numbers)}]" : $"block.items[{Index(Items)}].kind", _ => null,
        };

        string Value(string type, int deep) {
            if (arrays && rng.Next(4) == 0 && Element(type) is { } element) {
                return element;
            }
            var have = scope.Where(v => v.Type == type).Select(v => v.Name).ToList();
            if (deep <= 0 || rng.Next(5) == 0) {
                return have.Count > 0 && rng.Next(4) != 0 ? have[rng.Next(have.Count)] : type switch {
                    "bool" => Pick("true", "false"), "fixed" => Pick("0.5", "-2", "0", "3.25", "1000"), "u8" => Pick("0", "1", "7", "255"),
                    "u32" => Pick("0", "1", "3", "31", "4000000000"), "u64" => Pick("0", "1", "63", "18446744073709551615"),
                    "u128" => Pick("0", "1", "64", "18446744073709551616", "340282366920938463463374607431768211455"), "i128" => Pick("0", "-1", "64", "-18446744073709551616", "170141183460469231731687303715884105727"), _ => Pick("0", "1", "-1", "5", "-2147483647", "2147483647"),
                };
            }
            string V(string t) => Value(t, deep - 1);
            if (type is "u32" or "u64" && rng.Next(6) == 0) {
                return rng.Next(2) == 0 ? $"{Pick("rotl", "rotr")}({V(type)}, {V(type)})" : $"{Pick("bswap", "popcount", "lzcnt", "tzcnt")}({V(type)})";
            }
            return type switch {
                "bool" => rng.Next(5) switch {
                    4 => $"add_carry({V("u64")}, {V("u64")}, {V("bool")}).carry",
                    0 => $"({V("bool")} and {V("bool")})", 1 => $"({V("bool")} or {V("bool")})", 2 => $"(not {V("bool")})",
                    _ => Pick("i32", "u32", "i64", "fixed", "u8", "u128", "i128") is var t ? $"({V(t)} {Pick("<", "<=", ">", ">=", "==", "!=")} {V(t)})" : "",
                },
                "fixed" => rng.Next(6) switch {
                    0 => $"clamp({V("fixed")}, -4, 4)", 1 => $"({V("fixed")} / {V("fixed")})", 2 => $"fixed({V(Pick("i32", "u8", "i64", "i128"))})", 3 => $"abs({V("fixed")})",
                    4 => $"(if {V("bool")} then {V("fixed")} else {V("fixed")})", _ => $"({V("fixed")} {Pick("+", "-", "*")} {V("fixed")})",
                },
                _ => rng.Next(13) switch {
                    0 => $"({V(type)} / {V(type)})", 1 => $"({V(type)} % {V(type)})", 2 => $"({V(type)} {Pick("<<", ">>")} {V(type)})", 3 => $"({V(type)} {Pick("&", "|", "^")} {V(type)})",
                    4 => $"wrap({V(type)} {Pick("+", "-", "*")} {V(type)})", 5 => $"sat({V(type)} {Pick("+", "-", "*")} {V(type)})", 6 => $"{Pick("min", "max")}({V(type)}, {V(type)})",
                    7 => $"(if {V("bool")} then {V(type)} else {V(type)})", 8 when type == "i64" => $"{Pick("round", "floor")}({V("fixed")})", 8 when type == "u32" => $"primes[{V("u32")}]",
                    8 when type == "u128" => $"mul_wide({V("u64")}, {V("u64")})", 8 when type == "i128" => $"mul_wide({V("i64")}, {V("i64")})",
                    8 when type == "u64" => rng.Next(2) == 0 ? $"sub_borrow({V("u64")}, {V("u64")}, {V("bool")}).difference" : $"{Pick("wrap", "sat")}(u64({V("u128")}))",
                    9 when type != "i32" => $"{type}({V("i32")})", 10 when type != "u32" => $"sat({type}({V("u32")}))", 11 => $"clamp({V(type)}, 1, 100)",
                    _ => $"({V(type)} {Pick("+", "-", "*")} {V(type)})",
                },
            };
        }

        void Statement() {
            if (arrays && rng.Next(3) == 0) {
                var type = Pick("u32", "u32", "i64", "u64", "u8");
                var to = Element(type)!;
                Line(rng.Next(5) switch {
                    0 => $"{to} = wrap({to} {Pick("+", "-", "*")} {Value(type, 1)})", 1 => $"raise(&block.items[{Index(Items)}], {Value("u32", 1)})",
                    2 => $"if {Element("u32")} & {Pick("1", "4", "128", "65535")} {Pick("!=", "==")} 0 {{ {to} = {Value(type, 1)} }}", _ => $"{to} = {Value(type, 2)}",
                });
                return;
            }
            switch (rng.Next(depth < 4 ? 11 : 5)) {
                case 5 or 6: {
                    Line($"if {Value("bool", 2)} {{");
                    Block(rng.Next(1, 4));
                    if (rng.Next(2) == 0) {
                        Line("} else {");
                        Block(rng.Next(1, 4));
                    }
                    Line("}");
                    break;
                }
                case 7: {
                    var n = $"i{next++}";
                    // Two bare numbers count in u32, or in i32 when either is negative (spec/lang.md §4).
                    var signed = rng.Next(4) == 0;
                    var (from, to) = signed ? (Pick("-4", "-1", "1 - 3"), Pick("-1", "2", "5")) : (Pick("0", "1", "2", own + "b"), Pick("3", "5", own + "b", own + "c"));
                    // The fix for a missing bound writes 1024, and two nested loops of that keep the interpreter for minutes.
                    Line($"for {n} in {from}..{to}{(signed || (char.IsDigit(from[0]) && char.IsDigit(to[0])) ? Pick("", " bound 4", " bound 7") : Pick(" bound 4", " bound 7"))} {{");
                    loops++;
                    scope.Add((n, signed ? "i32" : "u32", false));
                    Block(rng.Next(1, 4), n);
                    loops--;
                    Line("}");
                    break;
                }
                case 8:
                    Line($"while {Value("bool", 2)} bound {rng.Next(1, 6)} {{");
                    loops++;
                    Block(rng.Next(1, 4));
                    loops--;
                    Line("}");
                    break;
                case 9 when loops > 0:
                    Line($"if {Value("bool", 1)} {{ {Pick("break", "continue", own == "" ? "return" : $"return {Value("i64", 1)}")} }}");
                    break;
                case 10:
                    Line($"none({Value("i32", 1)})");
                    break;
                case 0: {
                    var (n, t) = ($"n{next++}", Types[rng.Next(Types.Length)]);
                    var var = rng.Next(2) == 0;
                    Line($"{(var ? "var" : "let")} {n}: {t} = {Value(t, 3)}");
                    scope.Add((n, t, var));
                    break;
                }
                default: {
                    var targets = scope.Where(v => v.Mutable).ToList();
                    var (name, type, _) = targets[rng.Next(targets.Count)];
                    Line($"{name} = {Value(type, 3)}");
                    break;
                }
            }
        }

        void Block(int n, string? counter = null) {
            var kept = scope.Count;
            depth++;
            for (var i = 0; i < n; i++) {
                Statement();
            }
            depth--;
            scope.RemoveRange(kept, scope.Count - kept);
            if (counter is not null) {
                scope.RemoveAll(v => v.Name == counter);
            }
        }

        /// <summary>A tick; or <paramref name="walks"/>, a node function over a block that holds the same fields and the arrays.</summary>
        public string Program(bool walks) {
            (string Name, string Type)[] fields = [("a", "i32"), ("b", "u32"), ("c", "u8"), ("d", "i64"), ("x", "fixed"), ("y", "fixed"), ("w", "u128"), ("v", "i128"), ("on", "bool")];
            void Code(string name) {
                own = name;
                scope.Clear();
                scope.AddRange(fields.Select(f => (own + f.Name, f.Type, true)));
                for (var i = 0; i < 8; i++) {
                    Statement();
                }
            }
            arrays = walks;
            sb.Append($"module Fuzz\nstate {{\n{string.Concat(fields.Select(f => $"  {f.Name}: {f.Type} = {(f.Type == "bool" ? "false" : "0")}\n"))}{(walks ? $"  {Arrays}\n" : "")}}}\nconst primes: [u32; 5] = (2, 3, 5, 7, 11)\n");
            sb.Append("fn none(v: i32) { let same = v }\n");
            if (walks) {
                sb.Append("struct Item { flags: u32 value: u32 kind: u8 step: u32 score: i64 }\nfn raise(item: &Item, by: u32) { if item.flags & 1 == 0 { item.value = wrap(item.value + by + item.step) } }\n");
                sb.Append($"export fn run(block: &State) -> i64 {{\n{string.Concat(fields.Select(f => $"  var f{f.Name} = block.{f.Name}\n"))}");
                Code("f");
                fields.ToList().ForEach(f => Line($"block.{f.Name} = f{f.Name}"));
                Line($"return {Value("i64", 2)}");
                return sb.Append("}\n").ToString();
            }
            sb.Append($"fn step({string.Join(", ", fields.Select(f => $"p{f.Name}: {f.Type}"))}) -> i64 {{\n{string.Concat(fields.Select(f => $"  var f{f.Name} = p{f.Name}\n"))}");
            Code("f");
            Line($"return {Value("i64", 2)}");
            sb.Append("}\ntick {\n");
            Code("");
            Line($"d = step({string.Join(", ", fields.Select(f => f.Name))})");
            return sb.Append("}\n").ToString();
        }
    }

    /// <summary>A fact a condition proves stays in its arm: here the else arm never runs, and its facts are false outside it.</summary>
    [Law("front/facts-stay-in-their-arm")]
    public static void FactsStay() {
        var c = FrontLaws.Compile("module M\nstate { d: i64 = 0 }\ntick { d = if d <= d then d ^ d else sat(d - d) }\n");
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var memory = BitConverter.GetBytes(long.MinValue);
        new Interpreter(c.Modules["M"].Pir!, memory).Call("tick", [0], [0]);
        Assert.Equal(0L, BitConverter.ToInt64(memory), "d ^ d");
    }

    [Law("front/proofs-hold", Slow = true)]
    public static void ProofsHold() => Check(100, 3);

    public static unsafe void Check(int programs, int seed) {
        for (var n = 0; n < 2 * programs; n++) {
            var (p, walks) = (n / 2, n % 2 != 0);
            var entry = walks ? "run" : "tick";
            var text = new Generator(new Random((seed * 100_003) + p)).Program(walks);
            var first = text.Length;
            var c = FrontLaws.Compile(text);
            for (var round = 0; round < 40 && !c.Succeeded; round++) {
                // A fix adds a word or two around what it mends, so a repaired program stays near the one it mends.
                Assert.True(text.Length < 4 * first, $"program {p} of seed {seed}: its fixes took it from {first} characters to {text.Length}: {c.Diagnostics[0].Code} {c.Diagnostics[0].Problem}");
                var next = Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics);
                if (next == text) {
                    break;
                }
                text = next;
                c = FrontLaws.Compile(text);
            }
            Assert.True(c.Succeeded, $"program {p} of seed {seed} is brought to check by its fixes:\n{string.Join("\n", c.Diagnostics)}\n{text}");
            var product = c.Modules["Fuzz"];
            using var native = Native.Load(product.Pir!, [entry]);
            var inlined = Compiler.Inliner.Run(product.Pir!, [entry]);
            using var whole = Native.Load(inlined, [entry]);
            var rng = new Random(p);
            for (var run = 0; run < 6; run++) {
                var memory = new byte[(product.State.Size + 15) / 16 * 16];
                if (walks) {
                    rng.NextBytes(memory);
                }
                BitConverter.GetBytes(run < 2 ? (UInt128)run : new UInt128((ulong)rng.NextInt64(), (ulong)rng.NextInt64()) >> rng.Next(127)).CopyTo(memory, product.State.Locate("w").Offset);
                BitConverter.GetBytes(run == 0 ? 0 : run == 1 ? Int128.MinValue : new Int128((ulong)rng.NextInt64() << rng.Next(2), (ulong)rng.NextInt64()) >> rng.Next(127)).CopyTo(memory, product.State.Locate("v").Offset);
                BitConverter.GetBytes(run < 2 ? run : rng.Next() - rng.Next()).CopyTo(memory, product.State.Locate("a").Offset);
                BitConverter.GetBytes(run < 2 ? (uint)run : (uint)rng.NextInt64() >> rng.Next(32)).CopyTo(memory, product.State.Locate("b").Offset);
                memory[product.State.Locate("c").Offset] = (byte)(run == 0 ? 0 : rng.Next(256));
                BitConverter.GetBytes(run == 0 ? 0 : run == 1 ? long.MinValue : rng.NextInt64() >> rng.Next(64)).CopyTo(memory, product.State.Locate("d").Offset);
                BitConverter.GetBytes(run == 0 ? 0 : run == 1 ? -long.MaxValue : rng.NextInt64(-1L << 40, 1L << 40)).CopyTo(memory, product.State.Locate("x").Offset);
                BitConverter.GetBytes(run == 0 ? 0 : rng.NextInt64(-200_000, 200_000)).CopyTo(memory, product.State.Locate("y").Offset);
                memory[product.State.Locate("on").Offset] = (byte)rng.Next(2);
                var (machine, other, third) = ((byte[])memory.Clone(), (byte[])memory.Clone(), (byte[])memory.Clone());
                var gives = new List<long>();
                foreach (var (pir, state) in new[] { (product.Pir!, memory), (inlined, other) }) {
                    try {
                        gives.AddRange(new Interpreter(pir, state).Call(entry, [0], [0]).Select(r => (long)r[0]));
                    } catch (Refusal r) {
                        throw new LawFailure($"program {p} of seed {seed}, run {run}: a proof does not hold: {r.Message}\n{text}\n{Printer.Print(pir)}");
                    }
                }
                fixed (byte* m = machine, w = third) {
                    gives.AddRange([native.Call(entry, (nint)m, 0), whole.Call(entry, (nint)w, 0)]);
                }
                Assert.True(!walks || gives.TrueForAll(g => g == gives[0]), $"program {p} of seed {seed}, run {run}: it gives {string.Join(", ", gives)}: the interpreter, inlined in it, the code, inlined\n{text}");
                Assert.Bytes(memory, machine, $"program {p} of seed {seed}, run {run}: the code's state against the interpreter's\n{text}");
                Assert.Bytes(memory, other, $"program {p} of seed {seed}, run {run}: the state with calls inlined against without, in the interpreter\n{text}");
                Assert.Bytes(memory, third, $"program {p} of seed {seed}, run {run}: the inlined code's state against the interpreter's\n{text}");
            }
        }
    }
}
