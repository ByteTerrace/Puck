using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// A declared interface (spec/lang.md §9, spec/plan.md §1): functions with signatures and effects, and the cost bounds every
/// one keeps. Its interface product is made from the declaration alone, so every module that implements it has the same
/// interface hash and one importer's image binds to any of them. A <c>platform</c> interface is an OS's services: the
/// modules that implement it are os modules, which alone (with programs) declare fixed conventions and call host.sym.
/// </summary>
public sealed record DeclaredInterface(string Name, bool Platform, ModuleInterface Face, Syntax Syntax);

public static class InterfaceChecker {
    static readonly Dictionary<string, Ty> Types = new(StringComparer.Ordinal) {
        ["bool"] = Ty.Bool, ["i8"] = new Ty.Plain(PType.Of(Kind.I8)), ["i16"] = new Ty.Plain(PType.Of(Kind.I16)), ["i32"] = Ty.I32, ["i64"] = Ty.I64,
        ["u8"] = new Ty.Plain(PType.Of(Kind.U8)), ["u16"] = new Ty.Plain(PType.Of(Kind.U16)), ["u32"] = Ty.U32, ["u64"] = Ty.U64,
        ["float32"] = Ty.Float32, ["ptr"] = Ty.Ptr, ["Host"] = Ty.Host,
    };

    public static DeclaredInterface? Check(Syntax s, Diagnostics d) {
        var source = s.Tree.Source;
        if (s.Token(TokenKind.Name, 1) is not { } nameToken) {
            return null;
        }
        var name = s.TextOf(nameToken);
        var platform = s.Has("platform");
        var exports = new List<InterfaceExport>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in s.All(SyntaxKind.InterfaceFunction)) {
            if (f.Declared is not { } n) {
                continue;
            }
            var fname = f.TextOf(n);
            if (!names.Add(fname)) {
                d.Add("N002", source, n.Span, $"the interface already declares '{fname}'; names are distinct", new Edit(f.Span, ""));
                continue;
            }
            var ok = true;
            Ty? TypeOf(Syntax node) {
                var text = node.Text;
                if (Types.TryGetValue(text, out var t)) {
                    return t;
                }
                d.Add("T017", source, node.Span, $"{text} is no type an export passes; an interface's functions pass numbers, bools, float32, ptr and Host", new Edit(node.Span, "ptr"));
                ok = false;
                return null;
            }
            var parameterNodes = (f.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? []).ToList();
            var parameters = new List<Ty?>();
            var parameterNames = new List<string>();
            foreach (var p in parameterNodes) {
                if (p.Nodes.Count == 0 || p.Token(TokenKind.Name) is not { } pn) {
                    ok = false;
                    continue;
                }
                var pname = p.TextOf(pn);
                if (parameterNames.Contains(pname)) {
                    var fresh = Enumerable.Range(2, 1000).Select(k => pname + k).First(k => !parameterNames.Contains(k));
                    d.Add("N002", source, pn.Span, $"'{pname}' already names a parameter of '{fname}'; names are distinct", new Edit(pn.Span, fresh));
                    ok = false;
                }
                parameterNames.Add(pname);
                parameters.Add(TypeOf(p.Nodes[^1]));
            }
            var resultNode = f.Nodes.LastOrDefault(x => x.Kind is SyntaxKind.NamedType or SyntaxKind.ArrayType);
            var result = resultNode is { Tree: not null } r && r.Span.Start > (f.Child(SyntaxKind.Parameters)?.Span.End ?? 0) ? TypeOf(r) : null;
            if (!ok) {
                continue;
            }
            // A pure one may read what it is given and is no node code; it uses floats when its signature has one.
            var effect = !f.Has("pure") ? Effect.Node : parameters.Append(result).Contains(Ty.Float32) ? Effect.Present : Effect.Sim;
            var signature = new Signature(Convention.Puck, parameters.Select(p => Checker.AbiOf(p!)!.Value).ToArray(), result is null ? null : Checker.AbiOf(result));
            exports.Add(new InterfaceExport(fname, signature, parameters.Select(p => p!).ToArray(), result ?? Ty.None, effect, 0, 0) { Names = f.Positional ? (Seq<string>?)null : parameterNames.ToArray() });
        }
        var cost = s.Child(SyntaxKind.Cost);
        if (cost is null) {
            d.Add("A009", source, nameToken.Span, $"interface '{name}' states no cost bounds, so no importer can prove its own; add cost {{ operations N, stack N KiB }}", new Edit(Span.At(s.Span.End - 1), "  cost { operations 65536, stack 256 KiB }\n"));
            return null;
        }
        ulong operations = 0, stack = 0;
        foreach (var item in cost.Value.All(SyntaxKind.BudgetItem)) {
            var word = item.Token(TokenKind.Name) is { } w ? item.TextOf(w) : "";
            var number = item.Token(TokenKind.Number) is { } num && ulong.TryParse(item.TextOf(num), System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
            if (System.Numerics.BitOperations.RoundUpToPowerOf2(number) is var whole && whole != number && item.Token(TokenKind.Number) is { } odd) {
                d.Add("A009", source, odd.Span, $"a bound is a power of two, for each cost is proved to one: {number} would let more through", new Edit(odd.Span, $"{whole}"));
                number = whole;
            }
            var unit = item.Has("MiB") ? 1UL << 20 : item.Has("KiB") ? 1UL << 10 : 1;
            switch (word) {
                case "operations": operations = number; break;
                case "stack": stack = number * unit; break;
                default:
                    d.Add("N010", source, item.Span, $"'{word}' is no cost an interface bounds; they are operations and stack", new Edit(item.Span, "operations 65536"));
                    break;
            }
        }
        if (operations == 0 || stack == 0) {
            d.Add("A009", source, cost.Value.Span, $"interface '{name}' bounds {(operations == 0 ? "no operations" : "no stack")}; state both, operations N and stack N KiB", new Edit(cost.Value.Span, "cost { operations 65536, stack 256 KiB }"));
            return null;
        }
        var (o, st) = (ModuleInterface.Class(operations), ModuleInterface.Class(stack));
        var face = new ModuleInterface(name, Seq<(string, Digest)>.Empty, exports.Select(e => e with { Operations = o, Stack = st }).ToArray(), Seq<Ty>.Empty, Seq<InterfaceConstant>.Empty, platform);
        return new DeclaredInterface(name, platform, face, s);
    }

    /// <summary>
    /// Checks a module's own interface against the one it implements, and gives the declared one, which becomes the
    /// module's: the same functions in the same order, each with the same signature and types, an effect the declared one
    /// allows, and proved costs within the bounds. It exports no type or constant: an importer sees the declaration alone.
    /// </summary>
    public static ModuleInterface Conform(ModuleInterface own, DeclaredInterface declared) {
        var want = declared.Face.Exports;
        var have = own.Exports;
        var missing = want.Select(e => e.Name).Except(have.Select(e => e.Name)).ToList();
        var extra = own.Names.Except(want.Select(e => e.Name)).ToList();
        Require.That(missing.Count == 0 && extra.Count == 0, "N014", $"'{own.Module}' implements '{declared.Name}' but {(missing.Count > 0 ? $"does not export {string.Join(", ", missing)}" : "")}{(missing.Count > 0 && extra.Count > 0 ? " and " : "")}{(extra.Count > 0 ? $"also exports {string.Join(", ", extra)}, which the interface does not declare" : "")}; export exactly its functions, in its order");
        Require.That(have.Select(e => e.Name).SequenceEqual(want.Select(e => e.Name)), "N014", $"'{own.Module}' exports {string.Join(", ", have.Select(e => e.Name))} but '{declared.Name}' declares {string.Join(", ", want.Select(e => e.Name))}; export its functions in its order");
        for (var i = 0; i < want.Count; i++) {
            var (w, h) = (want[i], have[i]);
            Require.That(w.Signature.Text == h.Signature.Text && w.Parameters.SequenceEqual(h.Parameters) && w.Result == h.Result, "T025",
                $"'{own.Module}.{h.Name}' is {Spelled(h)} but '{declared.Name}' declares {Spelled(w)}; give it the interface's signature");
            Require.That(w.Effect.HasFlag(h.Effect), "E010",
                $"'{own.Module}.{h.Name}' {(h.Effect == Effect.Node ? "is node code" : "uses floats, and no float in its signature says so")}, and '{declared.Name}' declares it pure; keep it within the interface's effect");
            Require.That(h.Operations <= w.Operations && h.Stack <= w.Stack, "R010",
                $"'{own.Module}.{h.Name}' is proved to 2^{h.Operations} operations and 2^{h.Stack} bytes of stack, and '{declared.Name}' bounds them at 2^{w.Operations} and 2^{w.Stack}; shorten it, or raise the interface's cost");
        }
        return declared.Face.ForImplementation(own.Raw);

        static string Spelled(InterfaceExport e) => $"fn({string.Join(", ", e.Parameters)}) -> {(e.Result == Ty.None ? "()" : e.Result)}";
    }
}
