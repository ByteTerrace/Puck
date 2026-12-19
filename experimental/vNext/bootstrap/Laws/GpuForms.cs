using System.Text;
using Puck.Formats;
using Puck.Pir;
using Puck.SpirV;

namespace Puck.Laws;

/// <summary>
/// Every form an instruction of the GPU subset has: each operation, mode, scalar kind, number of lanes and broadcast that both the verifier
/// and the back end take, found by asking them. One form is one program of <see cref="GpuPrograms"/>'s shape, so the same laws judge it.
/// </summary>
public static class GpuForms {
    /// <summary>A form by its name, and the line of PIR that is it: <c>%r = ...</c> over the operands it names.</summary>
    sealed record Form(string Name, PType Result, string Line, (string Name, PType Type, string How)[] Operands);

    static readonly Kind[] Scalars = [.. Enum.GetValues<Kind>().Where(k => k != Kind.Ptr)];
    static string Word(Enum e) => e.ToString().ToLowerInvariant();

    /// <summary>The operand types an operation on this many lanes may have: both whole, or either a scalar.</summary>
    static IEnumerable<(PType A, PType B)> Shapes(Kind k, int lanes) =>
        lanes == 1 ? [(PType.Of(k), PType.Of(k))] : [(PType.Vec(k, lanes), PType.Vec(k, lanes)), (PType.Vec(k, lanes), PType.Of(k)), (PType.Of(k), PType.Vec(k, lanes))];

    static IEnumerable<Form> All() {
        foreach (var k in Scalars) {
            for (var lanes = 1; lanes <= 4; lanes++) {
                var t = new PType(k, lanes);
                foreach (var op in Enum.GetValues<Arith>()) {
                    foreach (var mode in Enum.GetValues<Mode>()) {
                        foreach (var (a, b) in Shapes(k, lanes)) {
                            var word = Word(op) + (mode == Mode.Proved ? "" : "." + Word(mode));
                            // A plain sum's operands are small enough to be exact, and a least value's twin is kept away.
                            var small = mode == Mode.Proved && op is Arith.Add or Arith.Sub or Arith.Mul && k is Kind.I32 or Kind.U32;
                            string[] ways = op is Arith.Shl or Arith.Shr ? ["0", "1", "31"] : op is Arith.Div or Arith.Rem && t.IsInt ? t.IsSigned ? ["3", "-2", "2147483647", "-2147483648"] : ["1", "3", "65536", "4294967295"] : [""];
                            foreach (var way in ways) {
                                yield return new($"{word} {a}, {b}{(way == "" ? "" : " by " + way)}", t, $"{word} %x, %y",
                                    [("x", a, small ? op == Arith.Sub && k == Kind.U32 ? "over" : "small" : ""), ("y", b, way != "" ? way : small ? "small" : "")]);
                            }
                        }
                    }
                }
                foreach (var op in Enum.GetValues<UnaryOp>()) {
                    yield return new($"{Word(op)} {t}", t, $"{Word(op)} %x", [("x", t, k == Kind.I32 && op is UnaryOp.Neg or UnaryOp.Abs ? "half" : "")]);
                }
                foreach (var op in Enum.GetValues<Cmp>()) {
                    yield return new($"{Word(op)} {t}", PType.Bool, $"{Word(op)} %x, %y", [("x", t, ""), ("y", t, "")]);
                }
                yield return new($"select {t}", t, "select %cond, %x, %y", [("cond", PType.Bool, ""), ("x", t, ""), ("y", t, "")]);
                yield return new($"clamp {t}", t, "clamp %x, %y, %z", [("x", t, ""), ("y", t, ""), ("z", t, "")]);
                foreach (var op in Enum.GetValues<ConvertOp>()) {
                    foreach (var from in Scalars) {
                        yield return new($"{Word(op)} {new PType(from, lanes)} to {t}", t, $"{Word(op)} {t}, %x", [("x", new(from, lanes), "")]);
                    }
                }
                if (lanes > 1) {
                    var e = t.Element;
                    yield return new($"vec {t}", t, $"vec {t}, {string.Join(", ", "xyzw"[..lanes].Select(c => "%" + c))}", [.. "xyzw"[..lanes].Select(c => (c.ToString(), e, ""))]);
                    for (var lane = 0; lane < lanes; lane++) {
                        yield return new($"extract {t}, {lane}", e, $"extract %x, {lane}", [("x", t, "")]);
                        yield return new($"insert {t}, {lane}", t, $"insert %x, {lane}, %y", [("x", t, ""), ("y", e, "")]);
                    }
                }
            }
        }
    }

    /// <summary>The form as a program: its operands from the parameters, and its result in the lanes of its kind.</summary>
    static string Program(Form f, int number) {
        var sb = new StringBuilder($"\nfn @p{number}({GpuPrograms.Parameters}) -> {GpuPrograms.Results} effect gpu {{\n");
        var next = 0;
        string Def(string rhs) {
            sb.Append($"  %t{next} = {rhs}\n");
            return $"%t{next++}";
        }
        foreach (var ((name, type, how), place) in f.Operands.Select((o, i) => (o, i))) {
            var e = type.Element;
            if (how.Length > 0 && (char.IsDigit(how[0]) || how[0] == '-')) {
                // A vector's lanes are told apart where they can be.
                var others = how[0] == '-' ? new[] { how, "-3", "-65536", "-7" } : how == "0" ? ["0", "5", "16", "30"] : how == "31" ? ["31", "8", "0", "1"] : [how, "7", "2", "10"];
                sb.Append($"  %{name} = const {type} {(type.IsVector ? $"({string.Join(", ", others.Take(type.Lanes))})" : how)}\n");
                continue;
            }
            string Lane(int k) {
                var from = (place % 2 == 0 ? "a" : "b", (k + (place / 2)) % 4);
                switch (type.Kind) {
                    case Kind.Float32:
                        return Def($"extract %d, {(k + place) % 4}");
                    case Kind.Bool:
                        return Def($"ne {Def($"and {Def($"extract %{from.Item1}, {from.Item2}")}, {Def($"const u32 {1 << k}")}")}, {Def("const u32 0")}");
                }
                var w = Def($"extract %{from.Item1}, {from.Item2}");
                var i = type.Kind == Kind.I32 ? Def($"wrap i32, {w}") : type.Kind == Kind.U32 ? w : Def($"convert {e}, {w}");
                return how switch { "small" => Def($"and {i}, {Def($"const {e} 32767")}"), "over" => Def($"or {i}, {Def($"const {e} 32768")}"), "half" => Def($"shr {i}, {Def($"const {e} 1")}"), _ => i };
            }
            var lanes = Enumerable.Range(0, type.Lanes).Select(Lane).ToArray();
            sb.Append(type.IsVector ? $"  %{name} = vec {type}, {string.Join(", ", lanes)}\n" : $"  %{name} = {(type.Kind == Kind.Bool ? "and" : "max")} {lanes[0]}, {lanes[0]}\n");
        }
        sb.Append($"  %r = {f.Line}\n");
        var results = Enumerable.Range(0, f.Result.Lanes).Select(k => f.Result.IsVector ? Def($"extract %r, {k}") : "%r").ToList();
        var out0 = f.Result.Kind == Kind.Bool ? results.Select(r => Def($"select {r}, {Def("const u32 3")}, {Def("const u32 5")}")).ToList() : results;
        string Give(Kind k, params Kind[] also) {
            var mine = f.Result.Kind == k || also.Contains(f.Result.Kind) ? out0 : [];
            return Def($"vec {Word(k)}x4, {string.Join(", ", mine.Concat(Enumerable.Range(0, 4 - mine.Count).Select(_ => Def($"const {Word(k)} 0"))).ToArray())}");
        }
        var (words, integers, reals) = (Give(Kind.U32, Kind.Bool), Give(Kind.I32), Give(Kind.Float32));
        sb.Append($"  return {words}, {integers}, {reals}\n");
        return sb.Append("}\n").ToString();
    }

    /// <summary>The forms that stand, as programs numbered from 0, and how many the verifier takes for gpu code that the back end refuses.</summary>
    public static (IReadOnlyList<(int Number, string Text)> Programs, IReadOnlyList<string> Names, IReadOnlyList<string> Refused) Standing { get; } = Find();

    static (IReadOnlyList<(int, string)>, IReadOnlyList<string>, IReadOnlyList<string>) Find() {
        var (programs, names, refused) = (new List<(int, string)>(), new List<string>(), new List<string>());
        foreach (var f in All()) {
            string text;
            try {
                // The line itself, over parameters of its own types: what the verifier says of it as gpu code.
                var only = $"module form\nfn @f({string.Join(", ", f.Operands.Select(o => $"%{o.Name}0: {o.Type}"))}) -> ({f.Result}) effect gpu {{\n" +
                    string.Concat(f.Operands.Select(o => char.IsDigit(o.How.FirstOrDefault()) || o.How.StartsWith('-') ? $"  %{o.Name} = const {o.Type} {(o.Type.IsVector ? $"({string.Join(", ", Enumerable.Repeat(o.How, o.Type.Lanes))})" : o.How)}\n"
                        : $"  %c{o.Name} = const bool true\n  %{o.Name} = select %c{o.Name}, %{o.Name}0, %{o.Name}0\n")) + $"  %r = {f.Line}\n  return %r\n}}\n";
                Verifier.Verify(Parser.Parse(only));
            } catch (Refusal) {
                continue;  // not an instruction of the subset
            }
            try {
                text = Program(f, programs.Count);
                _ = Backend.Compile(Parser.Parse(GpuPrograms.Module([(programs.Count, text)], false, 64, 16)), "show");
            } catch (Refusal r) when (r.Code == "PIR11") {
                refused.Add(f.Name);
                continue;
            }
            programs.Add((programs.Count, text));
            names.Add(f.Name);
        }
        return (programs, names, refused);
    }
}
