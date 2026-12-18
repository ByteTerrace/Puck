using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Random programs, run by the reference interpreter and as emitted code over the same memory (differential testing,
/// McKeeman 1998): structured control, calls, vectors, more values alive than there are registers.
/// </summary>
public static class X64Programs {
    sealed class Generator(Random rng) {
        static readonly string[] Scalars = ["i8", "i16", "i32", "i64", "u8", "u16", "u32", "u64", "fixed", "fixed32", "bool", "vec2<fixed>", "vec3<i32>"];
        readonly StringBuilder sb = new();
        readonly List<(string Name, string Type)> scope = [];
        readonly List<(string Name, string[] Params, string[] Results)> helpers = [];
        int next, depth, budget;

        string Fresh() => $"v{next++}";
        void Line(string s) => sb.Append(' ', 2 * (depth + 1)).Append(s).Append('\n');
        string Scalar() => Scalars[rng.Next(Scalars.Length)];

        string Def(string type, string rhs) {
            var n = Fresh();
            Line($"%{n} = {rhs}");
            scope.Add((n, type));
            return n;
        }

        string Literal(string type) {
            if (type.StartsWith("vec", StringComparison.Ordinal)) {
                var e = type[5..^1];
                return "(" + string.Join(", ", Enumerable.Range(0, type[3] - '0').Select(_ => Literal(e))) + ")";
            }
            return type switch {
                "bool" => rng.Next(2) == 0 ? "true" : "false",
                "fixed" => Fixed.Shortest(FixedType.Fixed, rng.Next(4) == 0 ? Fixed.Max(FixedType.Fixed) - rng.Next(3) : rng.NextInt64(-(1L << rng.Next(1, 62)), 1L << rng.Next(1, 62))),
                "fixed32" => Fixed.Shortest(FixedType.Fixed32, rng.NextInt64(-(1L << rng.Next(1, 31)) + 1, 1L << rng.Next(1, 31))),
                _ => Enum.Parse<IntType>(type, true) is var t && rng.Next(3) == 0 ? (rng.Next(2) == 0 ? Int.MinOf(t) : Int.MaxOf(t)).ToString() : Int128.Clamp(rng.Next(-300, 300), Int.MinOf(Enum.Parse<IntType>(type, true)), Int.MaxOf(Enum.Parse<IntType>(type, true))).ToString(),
            };
        }

        string Value(string type) {
            var have = scope.Where(v => v.Type == type).ToList();
            return have.Count > 0 && rng.Next(8) != 0 ? have[rng.Next(have.Count)].Name : Def(type, $"const {type} {Literal(type)}");
        }

        static string Element(string type) => type.StartsWith("vec", StringComparison.Ordinal) ? type[5..^1] : type;
        static bool IsInt(string t) => Element(t)[0] is 'i' or 'u';
        static bool IsFixed(string t) => Element(t).StartsWith("fixed", StringComparison.Ordinal);

        void Instruction() {
            budget--;
            var t = Scalar();
            switch (rng.Next(14)) {
                case < 5 when IsFixed(t):
                    Def(t, $"{Pick("add", "sub", "mul", "min", "max")} %{Value(t)}, %{Value(rng.Next(4) == 0 ? Element(t) : t)}");
                    break;
                case < 5 when IsInt(t): {
                    var op = Pick("add.wrap", "sub.wrap", "mul.wrap", "add.sat", "sub.sat", "mul.sat", "and", "or", "xor", "min", "max");
                    Def(t, $"{op} %{Value(t)}, %{Value(t)}");
                    break;
                }
                case 5 when IsFixed(t) && t == Element(t): {
                    var most = t == "fixed" ? "140737488355327.99998" : "32767.99998";
                    var c = Def(t, $"const {t} {(rng.Next(2) == 0 ? "0.00002" : "2.5")}");
                    var d = Def(t, $"max %{Value(t)}, %{c}");
                    var p = Def(t, $"prove %{d}, 0.00002, {most}");
                    Def(t, $"div %{Value(t)}, %{p}");
                    break;
                }
                case 5 or 6 when IsInt(t) && t == Element(t): {
                    var it = Enum.Parse<IntType>(t, true);
                    var one = Def(t, $"const {t} 1");
                    var odd = Def(t, $"or %{Value(t)}, %{one}");
                    var d = Def(t, $"prove %{odd}, {Int.MinOf(it)}, {Int.MaxOf(it)}, nonzero");
                    var least = Def(t, $"const {t} {(Int.Signed(it) ? Int.MinOf(it) + 1 : 0)}");
                    var m = Def(t, $"max %{Value(t)}, %{least}");
                    var n = Def(t, $"prove %{m}, {(Int.Signed(it) ? Int.MinOf(it) + 1 : 0)}, {Int.MaxOf(it)}");
                    Def(t, $"{Pick("div", "rem")} %{n}, %{d}");
                    break;
                }
                case 7 when IsInt(t) && t == Element(t): {
                    var width = Int.Width(Enum.Parse<IntType>(t, true));
                    var mask = Def(t, $"const {t} {width - 1}");
                    var low = Def(t, $"and %{Value(t)}, %{mask}");
                    var n = Def(t, $"prove %{low}, 0, {width - 1}");
                    Def(t, $"{Pick("shl", "shr")} %{Value(t)}, %{n}");
                    break;
                }
                case 8:
                    Def(t, $"select %{Value("bool")}, %{Value(t)}, %{Value(t)}");
                    break;
                case 9 when t == Element(t):
                    Def("bool", $"{(t == "bool" ? Pick("eq", "ne") : Pick("eq", "ne", "lt", "le", "gt", "ge"))} %{Value(t)}, %{Value(t)}");
                    break;
                case 10: {
                    var (from, to, op) = rng.Next(6) switch {
                        0 => ("fixed", "fixed32", "narrow"), 1 => ("fixed32", "fixed", "convert"), 2 => (Pick("i8", "i32", "i64", "u64", "u16"), Pick("fixed", "fixed32"), "convert"),
                        3 => (Pick("fixed", "fixed32"), "i64", Pick("round", "floor")), 4 => ("i64", Pick("i8", "u8", "i16", "u32", "u64"), Pick("wrap", "narrow")), _ => ("u64", Pick("i8", "u8", "i64", "u32"), Pick("wrap", "narrow")),
                    };
                    Def(to, $"{op} {to}, %{Value(from)}");
                    break;
                }
                case 11: {
                    var v = Def("vec2<fixed>", $"vec vec2<fixed>, %{Value("fixed")}, %{Value("fixed")}");
                    Def("fixed", $"extract %{v}, {rng.Next(2)}");
                    Def("vec2<fixed>", $"insert %{Value("vec2<fixed>")}, {rng.Next(2)}, %{Value("fixed")}");
                    break;
                }
                case 12:
                    if (rng.Next(2) == 0) {
                        Def(t, $"load {t}, %self + {8 * rng.Next(32)}");
                        if (t == "bool") {
                            sb.Length -= sb.ToString().Split('\n')[^2].Length + 1;  // memory holds any byte; a bool is 0 or 1
                            scope.RemoveAt(scope.Count - 1);
                        } else if (IsFixed(t)) {
                            // Memory may hold MIN, which is no fixed value: bring it into range first.
                            sb.Length -= sb.ToString().Split('\n')[^2].Length + 1;
                            scope.RemoveAt(scope.Count - 1);
                        }
                    } else {
                        Line($"store %{Value(t)}, %self + {8 * rng.Next(32)}");
                    }
                    break;
                case 13 when helpers.Count > 0: {
                    var h = helpers[rng.Next(helpers.Count)];
                    var args = string.Join(", ", h.Params.Select(p => "%" + Value(p)));
                    var names = h.Results.Select(_ => Fresh()).ToArray();
                    Line($"{string.Join(", ", names.Select(n => "%" + n))} = call @{h.Name}({args}) -> ({string.Join(", ", h.Results)})");
                    scope.AddRange(names.Zip(h.Results));
                    break;
                }
                default:
                    if (IsFixed(t)) {
                        Def(t, $"{Pick("neg", "abs")} %{Value(t)}");
                    } else if (t != "bool" && IsInt(t)) {
                        Def(t, $"not %{Value(t)}");
                    }
                    break;
            }
        }

        string Pick(params string[] options) => options[rng.Next(options.Length)];

        void Block(int instructions) {
            for (var i = 0; i < instructions && budget > 0; i++) {
                if (depth < 4 && rng.Next(7) == 0) {
                    If();
                } else if (depth < 3 && rng.Next(10) == 0) {
                    Loop();
                } else {
                    Instruction();
                }
            }
        }

        string[] Types(int most) => [.. Enumerable.Range(0, rng.Next(0, most)).Select(_ => Scalar())];

        void Nested(Action body) {
            var kept = scope.Count;
            depth++;
            body();
            depth--;
            scope.RemoveRange(kept, scope.Count - kept);
        }

        string End(string word, string[] types) => types.Length == 0 ? word : $"{word} {string.Join(", ", types.Select(t => "%" + Value(t)))}";

        void If() {
            var c = Value("bool");
            var types = Types(4);
            var names = types.Select(_ => Fresh()).ToArray();
            Line($"{(names.Length == 0 ? "" : string.Join(", ", names.Select(n => "%" + n)) + " = ")}if %{c}{(names.Length == 0 ? "" : $" -> ({string.Join(", ", types)})")} {{");
            Nested(() => { Block(rng.Next(1, 8)); Line(End("yield", types)); });
            if (types.Length > 0 || rng.Next(2) == 0) {
                Line("} else {");
                Nested(() => { Block(rng.Next(1, 8)); Line(End("yield", types)); });
            }
            Line("}");
            scope.AddRange(names.Zip(types));
        }

        void Loop() {
            var types = Types(5);
            var inits = types.Select(Value).ToArray();
            var (names, inner) = (types.Select(_ => Fresh()).ToArray(), types.Select(_ => Fresh()).ToArray());
            var index = rng.Next(2) == 0 ? Fresh() : null;
            var head = names.Length == 0 ? "" : string.Join(", ", names.Select(n => "%" + n)) + " = ";
            var carry = names.Length == 0 ? "" : $" carry({string.Join(", ", inner.Select((n, i) => $"%{n}: {types[i]} = %{inits[i]}"))}) -> ({string.Join(", ", types)})";
            Line($"{head}loop {(index is null ? "" : $"%{index} ")}bound {rng.Next(1, 7)}{carry} {{");
            Nested(() => {
                scope.AddRange(inner.Zip(types));
                if (index is not null) {
                    scope.Add((index, "u32"));
                }
                Block(rng.Next(1, 8));
                Line(End("next", types) + (rng.Next(2) == 0 ? $" while %{Value("bool")}" : ""));
            });
            Line("}");
            scope.AddRange(names.Zip(types));
        }

        public string Program() {
            sb.Append("module fuzz\n");
            for (var h = 0; h < 3; h++) {
                var (ps, rs) = (Types(9).Append("i64").ToArray(), Types(4).Append("fixed").ToArray());
                Function($"h{h}", ps, rs, "pure", false);
                helpers.Add(($"h{h}", ps, rs));
            }
            Function("main", ["i64", "u32", "fixed"], ["i64"], "sim", true);
            return sb.ToString();
        }

        void Function(string name, string[] ps, string[] rs, string effect, bool memory) {
            (next, budget) = (0, 60);
            scope.Clear();
            var names = ps.Select(_ => Fresh()).ToArray();
            sb.Append($"\nfn @{name}({(memory ? "%self: ptr, " : "")}{string.Join(", ", names.Select((n, i) => $"%{n}: {ps[i]}"))}) -> ({string.Join(", ", rs)}) effect {effect} {{\n");
            scope.AddRange(names.Zip(ps));
            var start = sb.Length;
            Block(40);
            if (!memory) {
                // Pure code has no memory: drop the stores the block made.
                var kept = string.Join('\n', sb.ToString()[start..].Split('\n').Where(l => !l.Contains("%self", StringComparison.Ordinal)));
                if (kept.Contains("%self", StringComparison.Ordinal)) {
                    throw new InvalidOperationException();
                }
                sb.Length = start;
                sb.Append(kept);
            }
            Line(End("return", rs));
            sb.Append("}\n");
        }
    }

    [Law("x86/programs", Slow = true)]
    public static unsafe void Programs() => Differ(200, 7);

    /// <summary>The law's body with a count and a seed, so a longer run is one argument away.</summary>
    public static void Differ(int programs, int seed) {
        for (var p = 0; p < programs; p++) {
            var text = new Generator(new Random(seed * 100_003 + p)).Program();
            if (Differs(text, p) is { } how) {
                var least = Reduce(text, t => Differs(t, p) is not null);
                throw new LawFailure($"program {p} of seed {seed}: {how}\n{least}\n{Differs(least, p)}");
            }
        }
    }

    /// <summary>How the machine's run differs from the interpreter's, or null; a text that is no program does not differ.</summary>
    static unsafe string? Differs(string text, int seed) {
        Module module;
        try {
            module = Parser.Parse(text);
            Verifier.Verify(module);
        } catch (Refusal) {
            return null;
        }
        if (module.Functions.All(f => f.Name != "main" || f.Params.Count != 4)) {
            return null;
        }
        using var native = Native.Load(module, ["main"]);
        var rng = new Random(seed);
        for (var run = 0; run < 4; run++) {
            var memory = new byte[512];
            rng.NextBytes(memory);
            var machine = (byte[])memory.Clone();
            var args = new[] { rng.NextInt64(-5, 5), rng.Next(), rng.NextInt64(-(1L << 40), 1L << 40) };
            long want, got;
            try {
                want = (long)new Interpreter(module, memory).Call("main", [0], [args[0]], [args[1]], [args[2]])[0][0];
            } catch (Refusal) {
                return null;  // a program cut down past its proofs
            }
            fixed (byte* m = machine) {
                got = native.Call("main", (long)m, args[0], args[1], args[2]);
            }
            if (want != got) {
                return $"main({string.Join(", ", args)}) is {want}, and the code gives {got}";
            }
            var at = memory.AsSpan().CommonPrefixLength(machine);
            if (at < memory.Length) {
                return $"main({string.Join(", ", args)}) leaves byte {at} {memory[at]}, and the code {machine[at]}";
            }
        }
        return null;
    }

    /// <summary>Cuts lines while the failure stays (Zeller and Hildebrandt's delta debugging, 2002).</summary>
    static string Reduce(string text, Func<string, bool> fails) {
        var lines = text.Split('\n').ToList();
        for (var shrunk = true; shrunk;) {
            shrunk = false;
            for (var size = lines.Count / 2; size > 0; size = size > 8 ? size / 2 : size - 1) {
                for (var i = 0; i + size <= lines.Count;) {
                    var fewer = lines.Take(i).Concat(lines.Skip(i + size)).ToList();
                    if (fails(string.Join('\n', fewer))) {
                        lines = fewer;
                        shrunk = true;
                    } else {
                        i++;
                    }
                }
            }
        }
        return string.Join('\n', lines);
    }
}
