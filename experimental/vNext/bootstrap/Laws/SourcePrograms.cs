using System.Numerics;
using System.Text;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Random ticks in the language itself, each calling a fn made the same way. Most do not check as written; the compiler's
/// own fixes make them check, and then every proof it carried into PIR is put to the interpreter, which refuses a false one
/// (a divisor that is zero, a plain sum past its type, an index past its table), and the emitted code must leave the same state.
/// Beside each goes node code of the same making over the module's own state, which keeps arrays of structs and numbers and reaches them by index.
/// </summary>
public static class SourcePrograms {
    sealed class Generator(Random rng, bool walks) {
        static readonly string[] Whole = ["i8", "i16", "i32", "i64", "i128", "u8", "u16", "u32", "u64", "u128"];
        static readonly string[] Types = [.. Whole, "i32", "u32", "i64", "u64", "fixed", "fixed", "fixed32", "bool", "vec2", "Pair"];
        /// <summary>Whether it is node code, over a struct in memory with arrays in it, and not a tick over state.</summary>
        readonly bool node = !walks && rng.Next(3) == 0;
        /// <summary>Whether the code being written has the struct's address.</summary>
        bool memory;
        readonly StringBuilder sb = new();
        readonly List<(string Name, string Type, bool Mutable)> scope = [];
        int next, depth, loops;
        /// <summary>What the names that stand throughout begin with: a fn's are not the state's.</summary>
        string own = "";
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
            if (walks && rng.Next(4) == 0 && Element(type) is { } element) {
                return element;
            }
            var have = scope.Where(v => v.Type == type).Select(v => v.Name).ToList();
            if (deep <= 0 || rng.Next(5) == 0) {
                return have.Count > 0 && rng.Next(4) != 0 ? have[rng.Next(have.Count)] : type switch {
                    "bool" => Pick("true", "false"), "fixed" or "fixed32" => Pick("0.5", "-2", "0", "3.25", "1000"), "u8" => Pick("0", "1", "7", "255"),
                    "i8" => Pick("0", "1", "-1", "5", "-128", "127"), "i16" => Pick("0", "1", "-1", "300", "-32768", "32767"), "u16" => Pick("0", "1", "255", "65535"),
                    "u32" => Pick("0", "1", "3", "31", "4000000000"), "u64" => Pick("0", "1", "63", "18446744073709551615"),
                    "vec2" => Pick("(0.5, -2)", "(0, 0)", "(3.25, 1000)"), "Pair" => Pick("Pair(n = 1, f = 0.5, w = 3)", "Pair(n = -1, f = 0, w = 0)"),
                    "u128" => Pick("0", "1", "64", "18446744073709551616", "340282366920938463463374607431768211455"), "i128" => Pick("0", "-1", "64", "-18446744073709551616", "170141183460469231731687303715884105727"), _ => Pick("0", "1", "-1", "5", "-2147483647", "2147483647"),
                };
            }
            string V(string t) => Value(t, deep - 1);
            if (type is "u32" or "u64" && rng.Next(6) == 0) {
                return rng.Next(2) == 0 ? $"{Pick("rotl", "rotr")}({V(type)}, {V(type)})" : $"{Pick("bswap", "popcount", "lzcnt", "tzcnt")}({V(type)})";
            }
            if (memory && rng.Next(6) == 0 && type is "i64" or "i32" or "fixed" or "u64" or "Pair" or "u8") {
                return type switch {
                    "i64" => $"Room(p).seats[{V("u32")}]", "i32" => $"Room(p).pairs[{V("u32")}].n", "fixed" => $"Room(p).pairs[{V("u32")}].f", "u64" => $"Room(p).pairs[{V("u32")}].w", "u8" => $"load(u8, p + {rng.Next(64)})", _ => $"Room(p).pairs[{V("u32")}]",
                };
            }
            if (rng.Next(9) == 0 && type is "i32" or "fixed" or "u64") {
                return type == "i32" ? $"({V("Pair")}).n" : type == "u64" ? $"({V("Pair")}).w" : rng.Next(3) == 0 ? $"({V("Pair")}).f" : $"({V("vec2")}).{Pick("x", "y")}";
            }
            return type switch {
                "vec2" => rng.Next(9) switch {
                    0 or 1 => $"({V("fixed")}, {V("fixed")})", 2 => $"({V("vec2")} * {V("fixed")})", 3 => $"{Pick("min", "max")}({V("vec2")}, {V("vec2")})", 4 => $"clamp({V("vec2")}, (-4, -1), (4, 1))",
                    5 => $"(if {V("bool")} then {V("vec2")} else {V("vec2")})", 6 => Pick($"(-{V("vec2")})", $"abs({V("vec2")})"), 7 => $"({V("vec2")} / {V("fixed")})", _ => $"({V("vec2")} {Pick("+", "-")} {V("vec2")})",
                },
                "Pair" => rng.Next(4) == 0 ? $"(if {V("bool")} then {V("Pair")} else {V("Pair")})" : $"Pair(n = {V("i32")}, f = {V("fixed")}, w = {V("u64")})",
                "bool" => rng.Next(5) switch {
                    4 => $"add_carry({V("u64")}, {V("u64")}, {V("bool")}).carry",
                    0 => $"({V("bool")} and {V("bool")})", 1 => $"({V("bool")} or {V("bool")})", 2 => $"(not {V("bool")})",
                    _ => Pick([.. Whole, "i32", "u32", "fixed", "fixed", "fixed32"]) is var t ? $"({V(t)} {Pick("<", "<=", ">", ">=", "==", "!=")} {V(t)})" : "",
                },
                "fixed" => rng.Next(10) switch {
                    0 => $"clamp({V("fixed")}, -4, 4)", 1 => $"({V("fixed")} / {V("fixed")})", 2 => $"fixed({V(Pick(Whole))})", 3 => $"abs({V("fixed")})",
                    4 => $"(if {V("bool")} then {V("fixed")} else {V("fixed")})", 5 => $"{Pick("min", "max")}({V("fixed")}, {V("fixed")})", 6 => $"(-{V("fixed")})", 7 => $"wide({V("fixed32")})",
                    _ => $"({V("fixed")} {Pick("+", "-", "*")} {V("fixed")})",
                },
                // Nothing is computed in a fixed32: it is widened first (T005).
                "fixed32" => rng.Next(6) switch {
                    0 => $"clamp({V("fixed32")}, -4, 4)", 1 => $"{Pick("min", "max")}({V("fixed32")}, {V("fixed32")})", 2 => $"(if {V("bool")} then {V("fixed32")} else {V("fixed32")})", 3 => $"abs({V("fixed32")})",
                    _ => $"narrow({V("fixed")})",
                },
                _ => rng.Next(16) switch {
                    0 => $"({V(type)} / {V(type)})", 1 => $"({V(type)} % {V(type)})", 2 => $"({V(type)} {Pick("<<", ">>")} {V(type)})", 3 => $"({V(type)} {Pick("&", "|", "^")} {V(type)})",
                    4 => $"wrap({V(type)} {Pick("+", "-", "*")} {V(type)})", 5 => $"sat({V(type)} {Pick("+", "-", "*")} {V(type)})", 6 => $"{Pick("min", "max")}({V(type)}, {V(type)})",
                    7 => $"(if {V("bool")} then {V(type)} else {V(type)})", 8 when type == "i64" => $"{Pick("round", "floor")}({V("fixed")})", 8 when type == "u32" => $"primes[{V("u32")}]",
                    8 when type == "u128" => $"mul_wide({V("u64")}, {V("u64")})", 8 when type == "i128" => $"mul_wide({V("i64")}, {V("i64")})",
                    8 when type == "u64" => $"sub_borrow({V("u64")}, {V("u64")}, {V("bool")}).difference", 8 => $"sat({Pick("round", "floor")}({V("fixed")}))",
                    9 or 10 => Pick([.. Whole.Where(w => w != type)]) is var from ? Pick($"{type}({V(from)})", $"wrap({type}({V(from)}))", $"sat({type}({V(from)}))") : "",
                    11 => $"clamp({V(type)}, 1, 100)", 12 => $"clamp({V(type)}, {V(type)}, {V(type)})", 13 => type[0] == 'i' ? Pick($"abs({V(type)})", $"(-{V(type)})") : $"(~{V(type)})",
                    _ => $"({V(type)} {Pick("+", "-", "*")} {V(type)})",
                },
            };
        }

        void Statement() {
            if (walks && rng.Next(3) == 0) {
                var type = Pick("u32", "u32", "i64", "u64", "u8");
                var to = Element(type)!;
                Line(rng.Next(5) switch {
                    0 => $"{to} = wrap({to} {Pick("+", "-", "*")} {Value(type, 1)})", 1 => $"raise(&block.items[{Index(Items)}], {Value("u32", 1)})",
                    2 => $"if {Element("u32")} & {Pick("1", "4", "128", "65535")} {Pick("!=", "==")} 0 {{ {to} = {Value(type, 1)} }}", _ => $"{to} = {Value(type, 2)}",
                });
                return;
            }
            if (memory && rng.Next(5) == 0) {
                Line(rng.Next(6) switch {
                    0 => $"Room(p).seats[{Value("u32", 2)}] = {Value("i64", 2)}", 1 => $"Room(p).pairs[{Value("u32", 2)}].n = {Value("i32", 2)}", 2 => $"Room(p).pairs[{Value("u32", 1)}] = {Value("Pair", 2)}",
                    3 => $"Room(p).pairs[{Value("u32", 2)}].f = {Value("fixed", 2)}", 4 => $"{Pick("add", "exchange")}(u64, address(Room(p).pairs[{Value("u32", 1)}].w), {Value("u64", 2)})", _ => $"swap_if(u64, address(Room(p).pairs[{Value("u32", 1)}].w), {Value("u64", 1)}, {Value("u64", 1)})",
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
                    Line($"if {Value("bool", 1)} {{ {Pick("break", "continue", own == "" ? "return" : $"return {(memory ? "0" : Value("i64", 1))}")} }}");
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
                    if (type is "vec2" or "Pair" && rng.Next(2) == 0) {
                        var (part, of) = type == "vec2" ? (Pick("x", "y"), "fixed") : Pick("n", "f", "w") is var m ? (m, m switch { "n" => "i32", "f" => "fixed", _ => "u64" }) : default;
                        Line($"{name}.{part} = {Value(of, 3)}");
                        break;
                    }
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

        /// <summary>A tick, or node code over a struct at an address; or, where it walks, a node function over state that holds arrays too.</summary>
        public string Program() {
            var fields = Fields;
            void Code(string name) {
                own = name;
                scope.Clear();
                scope.AddRange(fields.Select(f => (own + f.Name, f.Type, true)));
                for (var i = 0; i < 8; i++) {
                    Statement();
                }
            }
            sb.Append("module Fuzz\nstruct Pair { n: i32 f: fixed w: u64 }\n");
            sb.Append(node ? $"struct Room {{ {string.Concat(fields.Select(f => $"{f.Name}: {f.Type} "))}seats: [i64; 5] pairs: [Pair; 3] }}\n"
                : $"state {{\n{string.Concat(fields.Select(f => $"  {f.Name}: {f.Type} = {f.Type switch { "bool" => "false", "vec2" => "(0, 0)", "Pair" => "Pair(n = 0, f = 0, w = 0)", _ => "0" }}\n"))}{(walks ? $"  {Arrays}\n" : "")}}}\n");
            sb.Append("const primes: [u32; 5] = (2, 3, 5, 7, 11)\nfn none(v: i32) { let same = v }\n");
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
            if (node) {
                // The struct's members become variables, and go back at the end; its arrays are used where they lie.
                sb.Append($"}}\nexport fn work(p: ptr) -> i64 {{\n{string.Concat(fields.Select(f => $"  var m{f.Name} = Room(p).{f.Name}\n"))}");
                memory = true;
                Code("m");
                foreach (var f in fields) {
                    Line($"Room(p).{f.Name} = m{f.Name}");
                }
                Line($"return step({string.Join(", ", fields.Select(f => "m" + f.Name))})");
            } else {
                sb.Append("}\ntick {\n");
                Code("");
                Line($"d = step({string.Join(", ", fields.Select(f => f.Name))})");
            }
            return sb.Append("}\n").ToString();
        }
    }

    static readonly (string Name, string Type)[] Fields = [("a", "i32"), ("b", "u32"), ("c", "u8"), ("d", "i64"), ("x", "fixed"), ("y", "fixed"), ("w", "u128"), ("v", "i128"), ("on", "bool"), ("h", "i16"), ("g", "fixed32"), ("s", "vec2"), ("q", "Pair")];

    /// <summary>Every scalar of a program's state, or of the struct its node code is given, and where it lies.</summary>
    static IEnumerable<(int At, PType Type)> Leaves(ModuleProduct product, bool ticks) {
        var pair = product.Symbol!.Placement("Pair");
        IEnumerable<(int, PType)> Of(int at, string type) => type switch {
            "bool" => [(at, PType.Bool)],
            "vec2" => [(at, PType.Fixed), (at + 8, PType.Fixed)],
            "Pair" => [(at + pair.Offsets["n"], PType.I32), (at + pair.Offsets["f"], PType.Fixed), (at + pair.Offsets["w"], PType.Of(Kind.U64))],
            _ => [(at, PType.Of(Enum.Parse<Kind>(type, true)))],
        };
        var leaves = Fields.SelectMany(f => Of(ticks ? product.State.Locate(f.Name).Offset : product.Symbol.Placement("Room").Offsets[f.Name], f.Type));
        return ticks ? leaves : leaves.Concat(Enumerable.Range(0, 5).SelectMany(i => Of(product.Symbol.Placement("Room").Offsets["seats"] + (8 * i), "i64")))
            .Concat(Enumerable.Range(0, 3).SelectMany(i => Of(product.Symbol.Placement("Room").Offsets["pairs"] + (pair.Size * i), "Pair")));
    }

    /// <summary>
    /// What a field holds when the code begins: a number the program itself names, or one beside it, for its conditions and bounds lie there;
    /// an end of its type; or any.
    /// </summary>
    static BigInteger Start(Random rng, PType t, IReadOnlyList<BigInteger> said) {
        var (low, high) = t.Kind == Kind.Bool ? (0, 1) : t.IsFixed ? (-Formats.Fixed.Max(t.Kind == Kind.Fixed ? FixedType.Fixed : FixedType.Fixed32), Formats.Fixed.Max(t.Kind == Kind.Fixed ? FixedType.Fixed : FixedType.Fixed32))
            : (Int.MinOf(Enum.Parse<IntType>(t.Kind.ToString())), Int.MaxOf(Enum.Parse<IntType>(t.Kind.ToString())));
        var v = rng.Next(5) switch {
            0 => low, 1 => high,
            2 or 3 when said.Count > 0 => (said[rng.Next(said.Count)] * (t.IsFixed ? 65536 : 1)) + rng.Next(-1, 2),
            _ => ((new BigInteger(rng.NextInt64()) << 64) + rng.NextInt64()) * (rng.Next(2) == 0 ? 1 : -1) >> rng.Next(128 - Math.Min(127, t.Width), 128),
        };
        return BigInteger.Min(BigInteger.Max(v, low), high);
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
    public static void ProofsHold() => Console.WriteLine($"front/proofs-hold: {Check(100, 3)}");

    /// <summary>The law's body with a count and a seed, so a longer run is one argument away.</summary>
    public static unsafe Beliefs Check(int programs, int seed) {
        var tried = new Beliefs();
        for (var n = 0; n < 2 * programs; n++) {
            var (p, walks) = (n / 2, n % 2 != 0);
            var text = new Generator(new Random((seed * 100_003) + p), walks).Program();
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
            var entry = walks ? "run" : product.Symbol!.Tick is null ? "work" : "tick";
            using var native = Native.Load(product.Pir!, [entry]);
            var inlined = Compiler.Inliner.Run(product.Pir!, [entry]);
            using var whole = Native.Load(inlined, [entry]);
            // The same module with every range the checker believed put to the value itself (Lowering.Believed).
            var (believed, beliefs) = Lowering.Believed(product.Symbol!);
            var leaves = Leaves(product, entry != "work").ToList();
            var bytes = entry != "work" ? (product.State.Size + 15) / 16 * 16 : product.Symbol!.Placement("Room").Size;
            var rng = new Random(p);
            List<BigInteger> said = [.. System.Text.RegularExpressions.Regex.Matches(text, "(?<![\\w.])-?\\d+(?![\\w.])").Select(m => BigInteger.Parse(m.Value))];
            for (var run = 0; run < 6; run++) {
                var memory = new byte[bytes];
                if (walks) {
                    rng.NextBytes(memory);  // the arrays hold whole numbers, so any bytes
                }
                foreach (var (at, t) in leaves) {
                    var bits = run == 0 ? 0 : Literals.Bits(t, Start(rng, t, said));
                    for (var i = 0; i < t.Width / 8; i++) {
                        memory[at + i] = (byte)(bits >> (8 * i));
                    }
                }
                // A tick takes its state and its surroundings, and node code one address; each leaves what it gives beside the memory.
                BigInteger Meaning(Module pir, byte[] over, Action<Prove, BigInteger[]>? tried = null) =>
                    new Interpreter(pir, over) { Tried = tried }.Call(entry, entry == "tick" ? [[0], [0]] : [[0]]) is [var result] ? result[0] : 0;
                long Code(Native code, byte* over) => entry == "tick" ? code.Call(entry, (nint)over, 0) & 0 : code.Call(entry, (nint)over);
                var (machine, other, third, again) = ((byte[])memory.Clone(), (byte[])memory.Clone(), (byte[])memory.Clone(), (byte[])memory.Clone());
                try {
                    Meaning(believed, again, (f, v) => {
                        if (beliefs.TryGetValue(f, out var e)) {
                            tried.Add(e, v);
                        }
                    });
                } catch (Refusal r) {
                    throw new LawFailure($"program {p} of seed {seed}, run {run}: the checker believed a range that the value leaves: {r.Message}\n{text}");
                }
                BigInteger gives = 0;
                foreach (var (pir, state) in new[] { (inlined, other), (product.Pir!, memory) }) {
                    try {
                        gives = Meaning(pir, state);
                    } catch (Refusal r) {
                        throw new LawFailure($"program {p} of seed {seed}, run {run}: a proof does not hold: {r.Message}\n{text}\n{Printer.Print(pir)}");
                    }
                }
                long first_, second;
                fixed (byte* m = machine, w = third) {
                    (first_, second) = (Code(native, m), Code(whole, w));
                }
                Assert.Equal(((long)gives, (long)gives), (first_, second), $"program {p} of seed {seed}, run {run}: what it gives, as code and inlined\n{text}");
                Assert.Bytes(memory, again, $"program {p} of seed {seed}, run {run}: the state with every belief checked against without, in the interpreter\n{text}");
                Assert.Bytes(memory, machine, $"program {p} of seed {seed}, run {run}: the code's state against the interpreter's\n{text}");
                Assert.Bytes(memory, other, $"program {p} of seed {seed}, run {run}: the state with calls inlined against without, in the interpreter\n{text}");
                Assert.Bytes(memory, third, $"program {p} of seed {seed}, run {run}: the inlined code's state against the interpreter's\n{text}");
            }
        }
        return tried;
    }
}
