using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// Generate random PIR functions for differential testing (McKeeman 1998, spec/pir.md §4), including broadcasts,
// nested branches, bounded loops and helper calls. Each test entry returns 8 integers and 4 floats.
// Vertex trials forward only the integers to the pixel.
public static class GpuPrograms {
    // Common signature: two u32x4 vectors, one i32x4, four exact float32 lanes, and push-constant members.
    public const string Parameters = "%a: u32x4, %b: u32x4, %c: i32x4, %d: float32x4, %f: float32, %g: float32x2, %u: u32x3, %i: i32";
    public const string Results = "(u32x4, i32x4, float32x4)";

    sealed class Generator(Random rng, string name) {
        static readonly string[] Kinds = ["u32", "i32", "float32", "bool"];
        readonly StringBuilder all = new(), sb = new();
        readonly List<(string Name, string Type)> scope = [];
        readonly List<(string Name, string[] Params, string[] Results)> helpers = [];
        int next, depth, budget;
        // Expected result types for the current region; generation biases toward them.
        string[] wanted = [];
        // Values already picked as candidates. Favor unpicked values to expose more results.
        readonly HashSet<string> used = [];
        // Most recently picked value, avoided immediately so binary ops rarely reuse one operand twice.
        string last = "";

        string Pick(params string[] a) => a[rng.Next(a.Length)];
        static string Element(string t) => Formats.Kinds.Parse(t)!.Value.Kind.Name;
        static int Lanes(string t) => Formats.Kinds.Parse(t)!.Value.Lanes;
        static string Vec(string e, int lanes) => lanes == 1 ? e : $"{e}x{lanes}";
        static bool Whole(string t) => Element(t) is "u32" or "i32";
        string Type() => wanted.Length > 0 && rng.Next(3) != 0 ? wanted[rng.Next(wanted.Length)] : Vec(Kinds[rng.Next(10) switch { < 3 => 0, < 6 => 1, < 9 => 2, _ => 3 }], rng.Next(2) == 0 ? 1 : rng.Next(2, 5));

        string Fresh() => $"v{next++}";
        void Line(string s) => sb.Append(' ', 2 * (depth + 1)).Append(s).Append('\n');

        string Def(string type, string rhs) {
            var n = Fresh();
            Line($"%{n} = {rhs}");
            scope.Add((n, type));
            return n;
        }

        string Literal(string type) {
            if (Lanes(type) > 1) return "(" + string.Join(", ", Enumerable.Range(0, Lanes(type)).Select(_ => Literal(Element(type)))) + ")";
            return type switch {
                "bool" => Pick("true", "false"),
                "u32" => Word(rng).ToString(),
                "i32" => ((int)Word(rng)).ToString(),
                _ => Literals.Print(PType.Float32, BitConverter.SingleToUInt32Bits(rng.Next(3) == 0 ? rng.Next(-4, 5) : MathF.ScaleB(rng.Next(-1 << 12, 1 << 12), rng.Next(-16, 6)))),
            };
        }

        // Emit a fresh constant per use to limit constant folding across expressions.
        string Constant(string type, string literal) {
            var n = Fresh();
            Line($"%{n} = const {type} {literal}");
            return n;
        }

        // Prefer the newest unused value; otherwise bias toward recent values.
        (string Name, string Type)? Taken(IEnumerable<(string Name, string Type)> from) {
            var all = from.ToList();
            if (all.Count == 0) return null;
            var idle = all.Where(v => !used.Contains(v.Name)).ToList();
            var one = idle.Count > 0 && rng.Next(4) != 0 ? idle[^1] : rng.Next(2) == 0 ? all[all.Count - 1 - rng.Next(Math.Min(all.Count, 4))] : all[rng.Next(all.Count)];
            used.Add(last = one.Name);
            return one;
        }

        // Returns a value of type from scope, a comparison, a lane extract, a vec, or a constant.
        string Value(string type) {
            if (Taken(scope.Where(v => v.Type == type && v.Name != last)) is { } one && rng.Next(12) != 0) return one.Name;
            if (type == "bool" && rng.Next(12) != 0) {
                var e = Pick("u32", "i32", "float32");
                return Def(type, $"{Pick("lt", "le", "gt", "ge", "eq", "ne")} %{Value(e)}, %{Value(e)}");
            }
            if (Lanes(type) == 1 && Taken(scope.Where(v => v.Type != type && Element(v.Type) == type)) is { } wide && rng.Next(4) != 0) {
                return Def(type, $"extract %{wide.Name}, {rng.Next(Lanes(wide.Type))}");
            }
            return Lanes(type) > 1 && rng.Next(2) == 0 ? Def(type, $"vec {type}, {string.Join(", ", Enumerable.Range(0, Lanes(type)).Select(_ => "%" + Value(Element(type))).ToArray())}")
                : Constant(type, Literal(type));
        }
        // Formats two operands, optionally broadcasting a scalar on either side for vector types.
        string Pair(string type) => Lanes(type) == 1 ? $"%{Value(type)}, %{Value(type)}" : rng.Next(4) switch {
            0 => $"%{Value(Element(type))}, %{Value(type)}", 1 => $"%{Value(type)}, %{Value(Element(type))}", _ => $"%{Value(type)}, %{Value(type)}",
        };
        // Masks lanes to 0..=32767 so proved integer arithmetic cannot overflow.
        string Small(string type) => Def(type, $"and %{Value(type)}, %{Constant(Element(type), "32767")}");

        void Instruction() {
            budget--;
            var t = Type();
            var (e, n) = (Element(t), Lanes(t));
            switch (rng.Next(e == "float32" ? 14 : 17)) {
                case < 3 when Whole(t): Def(t, $"{Pick("add.wrap", "sub.wrap", "mul.wrap", "and", "or", "xor", "min", "max")} {Pair(t)}"); break;
                case < 5 when e == "float32": Def(t, $"{Pick("add", "sub", "mul", "mul", "div", "min", "max")} {Pair(t)}"); break;
                case < 5 when e == "bool": Def(t, $"{Pick("and", "or", "xor")} {Pair(t)}"); break;
                case 3 when Whole(t): {
                    var (x, y) = (Small(t), Small(t));
                    Def(t, e == "i32" ? $"{Pick("add", "sub", "mul")} %{x}, %{y}" : $"{Pick("add", "mul")} %{x}, %{y}");
                    break;
                }
                case 4 or 5 when Whole(t): {
                    var by = rng.Next(2) == 0 ? t : e;
                    if (rng.Next(2) == 0) {
                        // Proved divisor excluding 0 and -1, and non-negative dividend for signed remainder.
                        var below = e == "i32" && rng.Next(3) == 0;
                        var proved = below ? Def(by, $"prove %{Def(by, $"min %{Value(by)}, %{Constant(e, "-2")}")}, -2147483648, -2")
                            : Def(by, $"prove %{Def(by, $"max %{Value(by)}, %{Constant(e, "1")}")}, 1, {(e == "u32" ? uint.MaxValue : int.MaxValue)}");
                        if (e == "i32" && !below && rng.Next(2) == 0) Def(t, $"rem %{Def(t, $"prove %{Small(t)}, 0, 32767")}, %{proved}");
                        else Def(t, $"{(e == "u32" ? Pick("div", "rem") : "div")} %{Value(t)}, %{proved}");
                        break;
                    }
                    // The verifier tracks a vector constant by min/max lane, so mixed signs could span -1.
                    var negative = rng.Next(3) == 0;
                    string Divisor() => e == "u32" ? Pick("1", "2", "3", "7", "10", "255", "65536", "2147483648", "4294967295") : negative ? Pick("-2", "-3", "-10", "-65536", "-2147483648") : Pick("1", "2", "3", "7", "65536", "2147483647");
                    var c = Constant(by, Lanes(by) == 1 ? Divisor() : $"({string.Join(", ", Enumerable.Range(0, n).Select(_ => Divisor()))})");
                    var over = by == t && rng.Next(4) == 0 ? Value(e) : Value(t);  // occasionally broadcast scalar dividend
                    if (e == "i32" && !negative && rng.Next(3) == 0) {
                        Def(t, $"rem %{Def(t, $"prove %{Small(t)}, 0, 32767")}, %{c}");
                        break;
                    }
                    Def(t, $"{(e == "u32" ? Pick("div", "rem") : "div")} %{over}, %{c}");
                    break;
                }
                case 6 when Whole(t): {
                    var by = rng.Next(2) == 0 ? t : e;
                    if (rng.Next(2) == 0) {
                        Def(t, $"{Pick("shl.wrap", "shr", "shr")} %{Value(t)}, %{Def(by, $"prove %{Def(by, $"and %{Value(by)}, %{Constant(e, "31")}")}, 0, 31")}");
                        break;
                    }
                    string Places() => Pick("0", "1", "5", "8", "16", "30", "31");
                    var c = Constant(by, Lanes(by) == 1 ? Places() : $"({string.Join(", ", Enumerable.Range(0, n).Select(_ => Places()))})");
                    Def(t, $"{Pick("shl.wrap", "shr", "shr")} %{Value(t)}, %{c}");
                    break;
                }
                case 7:
                    if (e == "float32") {
                        Def(t, $"{Pick("neg", "abs")} %{Value(t)}");
                    } else if (e == "i32" && rng.Next(2) == 0) {
                        // Halve i32 first to avoid neg/abs overflow on int.MinValue.
                        var half = Def(t, $"shr %{Value(t)}, %{Constant("i32", "1")}");
                        Def(t, $"{Pick("neg", "abs")} %{half}");
                    } else {
                        Def(t, $"not %{Value(t)}");
                    }
                    break;
                case 8:
                    if (rng.Next(2) == 0) {
                        Def("u32", $"{Pick("rotl", "rotr")} %{Value("u32")}, %{Value("u32")}");
                    } else {
                        Def("u32", $"{Pick("bswap", "popcount", "lzcnt", "tzcnt")} %{Value("u32")}");
                    }
                    break;
                case 9 or 10:
                    Def("bool", $"{(e == "bool" ? Pick("eq", "ne") : Pick("eq", "ne", "lt", "le", "gt", "ge"))} %{Value(e)}, %{Value(e)}");
                    break;
                case 11: Def(t, $"select %{Value("bool")}, %{Value(t)}, %{Value(t)}"); break;
                case 12 when e != "bool": Def(t, $"clamp %{Value(t)}, %{Value(t)}, %{Value(t)}"); break;
                case 13: {
                    var (from, to) = (Vec(Pick("u32", "i32"), n), n);
                    if (rng.Next(3) == 0) {
                        Def(Vec("float32", to), $"convert {Vec("float32", to)}, %{Value(from)}");
                    } else {
                        var other = Vec(Element(from) == "u32" ? "i32" : "u32", to);
                        Def(other, $"{Pick("wrap", "narrow")} {other}, %{Value(from)}");
                    }
                    break;
                }
                case 14 when n > 1: Def(t, $"insert %{Value(t)}, {rng.Next(n)}, %{Value(e)}"); break;
                case 15 when n > 1: Def(t, $"vec {t}, {string.Join(", ", Enumerable.Range(0, n).Select(_ => "%" + Value(e)).ToArray())}"); break;
                case 16 when helpers.Count > 0: {
                    var h = helpers[rng.Next(helpers.Count)];
                    var args = string.Join(", ", h.Params.Select(p => "%" + Value(p)).ToArray());
                    var names = h.Results.Select(_ => Fresh()).ToArray();
                    Line($"{string.Join(", ", names.Select(x => "%" + x))} = call @{h.Name}({args}) -> ({string.Join(", ", h.Results)})");
                    scope.AddRange(names.Zip(h.Results));
                    break;
                }
            }
        }

        void Block(int instructions) {
            for (var i = 0; i < instructions && budget > 0; i++) {
                if (depth < 4 && rng.Next(8) == 0) {
                    If();
                } else if (depth < 3 && rng.Next(10) == 0) {
                    Loop();
                } else {
                    Instruction();
                }
            }
        }

        string[] Types(int least, int most) => [.. Enumerable.Range(0, rng.Next(least, most)).Select(_ => Type())];

        void Nested(string[] gives, Action body) {
            var (kept, outer) = (scope.Count, wanted);
            wanted = gives;
            depth++;
            body();
            depth--;
            wanted = outer;
            scope.RemoveRange(kept, scope.Count - kept);
        }

        // Builds terminator operands, favoring unread values created inside this region.
        string End(string word, string[] types, int kept = 0) {
            string One(string type) => Taken(scope.Skip(kept).Where(v => v.Type == type && v.Name != last))?.Name ?? Value(type);
            return types.Length == 0 ? word : $"{word} {string.Join(", ", types.Select(t => "%" + One(t)).ToArray())}";
        }

        void If() {
            var c = Value("bool");
            var types = Types(rng.Next(6) == 0 ? 0 : 1, 4);
            var names = types.Select(_ => Fresh()).ToArray();
            Line($"{(names.Length == 0 ? "" : string.Join(", ", names.Select(n => "%" + n)) + " = ")}if %{c}{(names.Length == 0 ? "" : $" -> ({string.Join(", ", types)})")} {{");
            Nested(types, () => { var kept = scope.Count; Block(rng.Next(0, 6)); Line(End("yield", types, kept)); });
            if (types.Length > 0 || rng.Next(2) == 0) {
                Line("} else {");
                Nested(types, () => { var kept = scope.Count; Block(rng.Next(0, 6)); Line(End("yield", types, kept)); });
            }
            Line("}");
            scope.AddRange(names.Zip(types));
        }

        void Loop() {
            var types = Types(1, 4);
            var inits = types.Select(Value).ToArray();
            var (names, inner) = (types.Select(_ => Fresh()).ToArray(), types.Select(_ => Fresh()).ToArray());
            var index = rng.Next(3) != 0 ? Fresh() : null;
            Line($"{string.Join(", ", names.Select(n => "%" + n))} = loop {(index is null ? "" : $"%{index} ")}bound {rng.Next(1, 8)} carry({string.Join(", ", inner.Select((n, i) => $"%{n}: {types[i]} = %{inits[i]}"))}) -> ({string.Join(", ", types)}) {{");
            Nested(types, () => {
                if (index is not null) scope.Add((index, "u32"));
                scope.AddRange(inner.Zip(types));
                var kept = scope.Count;
                Block(rng.Next(1, 7));
                var go = rng.Next(3) switch {
                    0 => "",
                    // One choice in three tests the loop index when present, allowing a range of exit iterations.
                    1 when index is not null => $" while %{Def("bool", $"{Pick("lt", "ne")} %{index}, %{Constant("u32", rng.Next(0, 7).ToString())}")}",
                    _ => $" while %{Value("bool")}",
                };
                Line(End("next", types, kept) + go);
            });
            Line("}");
            scope.AddRange(names.Zip(types));
        }

        void Function(string name, string parameters, string[] results, int most, Action end) {
            sb.Clear();
            (depth, budget) = (0, most);
            Block(most);
            end();
            all.Append($"\nfn @{name}({parameters}) -> ({string.Join(", ", results)}) effect {(rng.Next(2) == 0 ? "gpu" : "floats")} {{\n").Append(sb).Append("}\n");
        }

        // Mix selected integer and boolean lanes into 8 outputs. Rotate before XOR to reduce cancellation.
        void Finish() {
            var made = scope.Skip(8).Where(v => !used.Contains(v.Name)).ToList();
            made.AddRange(scope.Where(v => !made.Contains(v)).OrderBy(_ => rng.Next()).Take(Math.Max(0, 14 - made.Count)).ToList());
            var lanes = new string?[8];
            var at = 0;
            foreach (var (from, type) in made.Where(v => Element(v.Type) != "float32")) {
                for (var k = 0; k < Lanes(type); k++, at = (at + 1) % lanes.Length) {
                    var e = Element(type);
                    var one = Lanes(type) == 1 ? from : Def(e, $"extract %{from}, {k}");
                    var word = e switch { "u32" => one, "i32" => Def("u32", $"wrap u32, %{one}"), _ => Def("u32", $"select %{one}, %{Constant("u32", "3")}, %{Constant("u32", "5")}") };
                    lanes[at] = lanes[at] is { } before ? Def("u32", $"xor %{Def("u32", $"rotl %{before}, %{Constant("u32", "7")}")}, %{word}") : word;
                }
            }
            for (var i = 0; i < lanes.Length; i++) {
                lanes[i] ??= Constant("u32", "0");
                if (i >= 4) lanes[i] = Def("i32", $"wrap i32, %{lanes[i]}");
            }
            // Apply one extra float op per output lane so results generally require rounding.
            var floats = Enumerable.Range(0, 4).Select(_ => Def("float32", $"{Pick("add", "sub", "mul", "div")} %{Value("float32")}, %{Value("float32")}")).ToList();
            string Join(string kind, IEnumerable<string?> parts) => Def($"{kind}x4", $"vec {kind}x4, {string.Join(", ", parts.Select(p => "%" + p))}");
            Line($"return %{Join("u32", lanes[..4])}, %{Join("i32", lanes[4..])}, %{Join("float32", floats)}");
        }

        public string Program() {
            // Emit float-effect helpers first because float-effect functions cannot call gpu-effect helpers.
            for (var h = rng.Next(3); h > 0; h--) {
                scope.Clear();
                var (ps, rs) = (Types(1, 5), Types(1, 3));
                var names = ps.Select(_ => Fresh()).ToArray();
                scope.AddRange(names.Zip(ps));
                Function($"{name}_{h}", string.Join(", ", names.Select((n, i) => $"%{n}: {ps[i]}")), rs, 10, () => Line(End("return", rs)));
                helpers.Add(($"{name}_{h}", ps, rs));
            }
            var made = all.ToString().Replace("effect gpu", "effect floats", StringComparison.Ordinal);
            all.Clear().Append(made);
            scope.Clear();
            scope.AddRange(Parameters.Split(", ").Select(p => p[1..].Split(": ")).Select(p => (p[0], p[1])));
            Function(name, Parameters, ["u32x4", "i32x4", "float32x4"], 36, Finish);
            return all.ToString();
        }
    }
    // Generates edge-biased u32 values (type boundaries, powers of two ±1, small signed, or random).
    public static uint Word(Random rng) => rng.Next(6) switch {
        0 => new uint[] { 0, 1, 2, 31, 32, 0x7FFFFFFF, 0x80000000, 0x80000001, uint.MaxValue }[rng.Next(9)],
        1 => (1u << rng.Next(32)) + (uint)rng.Next(-1, 2),
        2 => (uint)rng.Next(-20, 21),
        3 => (uint)rng.NextInt64(1L << 32) >> rng.Next(32),
        _ => (uint)rng.NextInt64(1L << 32),
    };
    // Keep both halves of every result visible through the existing 32-bit attachments.
    public static string Wide(int number) {
        var kind = number % 4 == 1 ? "unit64" : "fixed64";
        var op = (number % 4) switch { 0 => "mul", 1 => "mul", 2 => "add", _ => "sub" };
        // Use one batch in four for the rolled division and root loops.
        var result = (number % 128) switch {
            32 => "%den = const fixed64 -1.25\n  %p = div %fx, %den",
            33 => "%zero = const unit64 0\n  %one = const unit64 1\n  %inside = clamp %fx, %zero, %one\n  %nonnegative = prove %inside, 0, 1\n  %p = sqrt %nonnegative",
            _ => $"%p = {op} %fx, %fy",
        };
        // Cross the signed boundary in both directions, including after a wide sum.
        var projected = (number % 128) switch {
            64 => "%base = convert i128, %x\n  %extra = convert i128, %sy\n  %total = add %base, %extra\n  %q = narrow u64, %total",
            65 => "%positive = narrow u128, %sx\n  %q = wrap u64, %positive",
            66 => "%whole = round i128, %fx\n  %q = wrap u64, %whole",
            67 => "%whole = floor i128, %fx\n  %q = wrap u64, %whole",
            97 => "%level = convert i128, %sx\n  %lo = const i128 0\n  %hi = const i128 1024\n  %lit = clamp %level, %lo, %hi\n  %q = wrap u64, %lit",
            _ => $"%q = {op}.sat %x, %y",
        };
        // Use a fragment batch. Vertex batches export only the two integer results.
        var distances = number % 128 == 64 ? """
            %ax = convert i128, %sx
            %ay = convert i128, %sy
            %dot = mul %ax, %ay
            %square = mul %ax, %ax
            %distance = wrap u128, %square
            %along = convert float32, %dot
            %apart = convert float32, %distance
            %coord = convert float32, %ax
            %offset = convert float32, %ay
            %light = vec float32x4, %along, %apart, %coord, %offset
            return %out, %signed, %light
            """ : "return %out, %signed, %d";
        return $$"""
            fn @p{{number}}({{Parameters}}) -> {{Results}} effect gpu {
              %s = const u64 32
              %al = extract %a, 0
              %ah = extract %a, 1
              %bl = extract %b, 0
              %bh = extract %b, 1
              %l = convert u64, %al
              %h = convert u64, %ah
              %m = convert u64, %bl
              %n = convert u64, %bh
              %top = shl.wrap %h, %s
              %other = shl.wrap %n, %s
              %x = or %l, %top
              %y = or %m, %other
              %sx = wrap i64, %x
              %sy = wrap i64, %y
              %fx = raw {{kind}}, %sx
              %fy = raw {{kind}}, %sy
              {{result}}
              %raw = raw i64, %p
              %bits = wrap u64, %raw
              %upper = shr %bits, %s
              %p0 = wrap u32, %bits
              %p1 = wrap u32, %upper
              {{projected}}
              %qh = shr %q, %s
              %q0 = wrap u32, %q
              %q1 = wrap u32, %qh
              %r = {{op}}.sat %sx, %sy
              %rb = wrap u64, %r
              %rh = shr %rb, %s
              %r0 = wrap i32, %rb
              %r1 = wrap i32, %rh
              %w = {{op}}.wrap %sx, %sy
              %wb = wrap u64, %w
              %wh = shr %wb, %s
              %w0 = wrap i32, %wb
              %w1 = wrap i32, %wh
              %out = vec u32x4, %p0, %p1, %q0, %q1
              %signed = vec i32x4, %r0, %r1, %w0, %w1
              {{distances}}
            }

            """;
    }

    // Returns PIR source for program number under seed (@p{number} plus its helpers).
    public static string Program(int seed, int number) => new Generator(new Random((seed * 100_003) + number), $"p{number}").Program();

    // Wraps programs into a vertex/fragment shader module. Each instance carries its program index and operands;
    // integers pass flat across stages, and float32 inputs derive from exact integer conversions scaled by powers of two.
    // Programs run in the fragment stage unless inVertex is true, in which case integer results pass through to fragment.
    public static string Module(IReadOnlyList<(int Number, string Text)> programs, bool inVertex, int columns, int rows) {
        const string Inputs = "%k: u32 @location(0), %a: u32x4 @location(1), %b: u32x4 @location(2), %c: i32x4 @location(3)";
        var sb = new StringBuilder($"module values\n\npush p size 64 {{\n  0 f: float32\n  8 g: float32x2\n  16 u: u32x3\n  28 i: i32\n  32 scale: float32x4\n  48 turn: float32x4\n}}\n");
        foreach (var p in programs) sb.Append(p.Text);
        var names = 0;
        // Binary dispatch tree over program index; the compiler inlines every leaf call.
        (string, string, string) Choose(int from, int to, string indent, StringBuilder into) {
            var (u, i, f) = ($"u{names}", $"i{names}", $"f{names++}");
            if (to - from == 1) {
                into.Append($"{indent}%{u}, %{i}, %{f} = call @p{programs[from].Number}(%a, %b, %c, %d, %f, %g, %u, %i) -> {Results}\n");
                return (u, i, f);
            }
            var half = (from + to) / 2;
            into.Append($"{indent}%at{u} = const u32 {half}\n{indent}%below{u} = lt %k, %at{u}\n{indent}%{u}, %{i}, %{f} = if %below{u} -> {Results} {{\n");
            var (x, y, z) = Choose(from, half, indent + "  ", into);
            into.Append($"{indent}  yield %{x}, %{y}, %{z}\n{indent}}} else {{\n");
            (x, y, z) = Choose(half, to, indent + "  ", into);
            into.Append($"{indent}  yield %{x}, %{y}, %{z}\n{indent}}}\n");
            return (u, i, f);
        }
        const string Push = """
              %f = push p.f : float32
              %g = push p.g : float32x2
              %u = push p.u : u32x3
              %i = push p.i : i32
              %scale = push p.scale : float32x4
              %turn = push p.turn : float32x4
              %eight = const i32 8
              %part = shr %c, %eight
              %real = convert float32x4, %part
              %near = mul %real, %scale
              %d = mul %near, %turn

            """;
        var run = new StringBuilder(Push);
        var (ru, ri, rf) = Choose(0, programs.Count, "  ", run);
        // Triangle vertices (0.1, 0.1), (0.9, 0.3), and (0.3, 0.9) cover only the instance's pixel center.
        var place = $$"""
              %one = const i32 1
              %first = lt %v, %one
              %middle = eq %v, %one
              %low = const float32x2 (0.1, 0.1)
              %right = const float32x2 (0.9, 0.3)
              %down = const float32x2 (0.3, 0.9)
              %rest = select %middle, %right, %down
              %corner = select %first, %low, %rest
              %number = wrap u32, %n
              %columns = const u32 {{columns}}
              %x = rem %number, %columns
              %y = div %number, %columns
              %pixel = vec u32x2, %x, %y
              %origin = convert float32x2, %pixel
              %point = add %origin, %corner
              %half = const float32x2 ({{columns / 2}}, {{rows / 2}})
              %grown = div %point, %half
              %back = const float32 1
              %spot = sub %grown, %back
              %px = extract %spot, 0
              %py = extract %spot, 1
              %far = const float32 0
              %near1 = const float32 1
              %position = vec float32x4, %px, %py, %far, %near1

            """;
        var inVertexOnly = inVertex ? run.ToString() : "";
        sb.Append($"\nfn @place(%v: i32 @vertex_index, %n: i32 @instance_index, {Inputs}) -> (float32x4 @position, ");
        sb.Append(inVertex ? "u32x4 @location(0), i32x4 @location(1)" : "u32 @location(0), u32x4 @location(1), u32x4 @location(2), i32x4 @location(3)");
        sb.Append($") effect gpu stage vertex{(inVertex ? " push p" : "")} {{\n{place}{inVertexOnly}  return %position, {(inVertex ? $"%{ru}, %{ri}" : "%k, %a, %b, %c")}\n}}\n");
        const string Pixels = "u32x4 @location(0), i32x4 @location(1), float32x4 @location(2)";
        sb.Append(inVertex
            ? $"\nfn @show(%x: u32x4 @location(0), %y: i32x4 @location(1)) -> ({Pixels}) effect gpu stage fragment {{\n  %z = const float32x4 (0, 0, 0, 0)\n  return %x, %y, %z\n}}\n"
            : $"\nfn @show({Inputs}) -> ({Pixels}) effect gpu stage fragment push p {{\n{run}  return %{ru}, %{ri}, %{rf}\n}}\n");
        return sb.ToString();
    }
}
