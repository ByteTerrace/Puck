using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Represents a declared interface (<c>spec/lang.md §9</c>, <c>spec/plan.md §1</c>).</summary>
/// <remarks>
/// Its interface hash is derived solely from the declaration, so importers bind identically to any implementing module.
/// Platform implementations must be raw. Like entry modules, they may declare fixed calling conventions and call <c>host.sym</c>.
/// </remarks>
public sealed record DeclaredInterface(string Name, bool Platform, ModuleInterface Face, Syntax Syntax);

public static class InterfaceChecker {
    public static DeclaredInterface? Check(Syntax s, Diagnostics d) {
        if (Session.ByPuck) throw new InvalidOperationException($"the checker in C# is asked for `{s.Name(1)}` in a command of the checker in Puck");
        var source = s.Tree.Source;
        if (s.Token(TokenKind.Name, 1) is not { } nameToken) {
            return null;
        }
        var name = s.TextOf(nameToken);
        var platform = s.Has("platform");
        var exports = new List<InterfaceExport>();
        foreach (var f in Checker.Heads(s, d)) {
            var parameters = f.Parameters.Select(p => p.Type).ToArray();
            // A pure signature allows the Present effect only for a float32 parameter or result, otherwise Sim.
            var effect = !f.Syntax.Has("pure") ? Effect.Node : parameters.Append(f.Result).Contains(Ty.Float32) ? Effect.Present : Effect.Sim;
            exports.Add(new InterfaceExport(f.Name, Checker.SignatureOf(parameters, f.Result), parameters, f.Result, effect) { Names = f.Names, OutsideGpu = "an interface implementation" });
        }
        var face = new ModuleInterface(name, Seq<(string, Ty)>.Empty, exports.ToArray(), Seq<Ty>.Empty, Seq<InterfaceConstant>.Empty, platform);
        return new DeclaredInterface(name, platform, face, s);
    }

    /// <summary>Validates a module's exports against <paramref name="declared"/> and returns the interface bound to the declared hash.</summary>
    /// <remarks>The module must export the exact same functions in order with matching signatures and compatible effects; it exports no types or constants.</remarks>
    public static ModuleInterface Conform(ModuleInterface own, DeclaredInterface declared) {
        var want = declared.Face.Exports;
        var have = own.Exports;
        var missing = want.Select(e => e.Name).Except(have.Select(e => e.Name)).ToList();
        var extra = own.Names.Except(want.Select(e => e.Name)).ToList();
        Require.That(missing.Count == 0 && extra.Count == 0, "N014", $"Module `{own.Module}` does not match interface `{declared.Name}`: {(missing.Count > 0 ? $"missing {string.Join(", ", missing.Select(m => $"`{m}`"))}" : "")}{(missing.Count > 0 && extra.Count > 0 ? "; " : "")}{(extra.Count > 0 ? $"unexpected {string.Join(", ", extra.Select(e => $"`{e}`"))}" : "")}");
        Require.That(have.Select(e => e.Name).SequenceEqual(want.Select(e => e.Name)), "N014", $"Module `{own.Module}` exports {string.Join(", ", have.Select(e => $"`{e.Name}`"))}, but interface `{declared.Name}` declares {string.Join(", ", want.Select(e => $"`{e.Name}`"))} in that order");
        for (var i = 0; i < want.Count; i++) {
            var (w, h) = (want[i], have[i]);
            Require.That(w.Signature.Text == h.Signature.Text && w.Parameters.SequenceEqual(h.Parameters) && w.Result == h.Result, "T025",
                $"Function `{own.Module}.{h.Name}` has signature `{Spelled(h)}`, but interface `{declared.Name}` declares `{Spelled(w)}`");
            Require.That(h.Facts.All(f => f.OfResult), "T025", $"Function `{own.Module}.{h.Name}` says facts of its parameters, and interface `{declared.Name}` does not: whoever calls it by the interface proves nothing");
            Require.That(w.Effect.HasFlag(h.Effect), "E010",
                $"Function `{own.Module}.{h.Name}` has effect `{h.Effect}` outside `{declared.Name}`’s allowed effect `{w.Effect}`");
        }
        return declared.Face.ForImplementation(own.Raw, own.Inputs, own.Numbers);

        static string Spelled(InterfaceExport e) => $"fn({string.Join(", ", e.Parameters)}) -> {(e.Result == Ty.None ? "()" : e.Result)}";
    }
}
