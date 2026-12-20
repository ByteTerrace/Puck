using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// A declared interface (spec/lang.md §9, spec/plan.md §1): functions with signatures and effects. Its interface product
/// is made from the declaration alone, so every module that implements it has the same interface hash and one importer's
/// image binds to any of them. A <c>platform</c> interface is an OS's services: the modules that implement it are os
/// modules, which alone (with programs) declare fixed conventions and call host.sym.
/// </summary>
public sealed record DeclaredInterface(string Name, bool Platform, ModuleInterface Face, Syntax Syntax);

public static class InterfaceChecker {
    public static DeclaredInterface? Check(Syntax s, Diagnostics d) {
        var source = s.Tree.Source;
        if (s.Token(TokenKind.Name, 1) is not { } nameToken) {
            return null;
        }
        var name = s.TextOf(nameToken);
        var platform = s.Has("platform");
        var exports = new List<InterfaceExport>();
        foreach (var f in Checker.Heads(s, d)) {
            var parameters = f.Parameters.Select(p => p.Type).ToArray();
            // A pure one may read what it is given and is no node code; it uses floats when its signature has one.
            var effect = !f.Syntax.Has("pure") ? Effect.Node : parameters.Append(f.Result).Contains(Ty.Float32) ? Effect.Present : Effect.Sim;
            exports.Add(new InterfaceExport(f.Name, Checker.SignatureOf(parameters, f.Result), parameters, f.Result, effect) { Names = f.Names, OutsideGpu = "what each implementation brings" });
        }
        var face = new ModuleInterface(name, Seq<(string, Ty)>.Empty, exports.ToArray(), Seq<Ty>.Empty, Seq<InterfaceConstant>.Empty, platform);
        return new DeclaredInterface(name, platform, face, s);
    }

    /// <summary>
    /// Checks a module's own interface against the one it implements, and gives the declared one, which becomes the
    /// module's: the same functions in the same order, each with the same signature and types, and an effect the declared one
    /// allows. It exports no type or constant: an importer sees the declaration alone.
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
        }
        return declared.Face.ForImplementation(own.Raw, own.Inputs, own.Numbers);

        static string Spelled(InterfaceExport e) => $"fn({string.Join(", ", e.Parameters)}) -> {(e.Result == Ty.None ? "()" : e.Result)}";
    }
}
