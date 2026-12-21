using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// Checks that editing a callee invalidates the build key of every dependent image and no other
/// (spec/plan.md §1, "What a function relies on"), and that 3 injected faults each fail without
/// leaking into a concurrent build.
/// </summary>
public static class ReliedLaws {
    const string Gives = """
        module Gives

        /// Adds five.
        export fn small(x: u32 in 0..10) -> u32 in 0..20 { return x + 5 }

        property(x: u32 in 0..10) { small(x = x) >= 5 }

        /// Gives its input.
        export fn other(x: u32) -> u32 { return x }

        """;

    static readonly Source[] Plain = [
        new("gives.puck", Gives),
        new("leans.puck", """
            module Leans
            import Gives

            /// Saturates only where `small` may give more than 25: while it gives at most 20, the add needs no test.
            export fn lean(x: u32 in 0..10) -> u32 {
              let y = Gives.small(x = x)
              return sat(y + 4294967270)
            }

            """),
        new("beside.puck", """
            module Beside
            import Gives

            /// Calls only `other`.
            export fn beside(x: u32) -> u32 { return Gives.other(x = x) }

            """),
        new("apart.puck", """
            module Apart

            /// Imports nothing.
            export fn apart(x: u32) -> u32 { return x }

            """),
    ];

    /// <summary>Edits and the modules whose build keys must change relative to the previous step.</summary>
    static readonly (string What, string Was, string Now, string[] Moved)[] Steps = [
        ("`small` says less of its result and keeps its bytes", "-> u32 in 0..20", "-> u32 in 0..30", ["Gives", "Leans"]),
        ("`small`'s every says less", "small(x = x) >= 5", "small(x = x) >= 4", []),
        ("`small`'s body changes and its sentence stays", "return x + 5", "return x + 6", ["Gives", "Leans"]),
    ];

    public static void Kept() {
        Assert.Equal(null, Run(), "baseline run");
        (string Plant, Action Set)[] plants = [
            ("the key forgets `small`'s sentence", () => Relied.Unkeyed = new HashSet<string> { "Gives.small" }),
            ("the key forgets `small`'s body", () => Relied.Unkeyed = new HashSet<string> { "Gives.small()" }),
            ("`lean`'s record forgets `small`'s sentence", () => Relied.Forgotten = new HashSet<string> { "Gives.small" }),
        ];
        foreach (var (plant, set) in plants) {
            // A concurrent build started before fault injection must not observe the fault.
            using var go = new ManualResetEventSlim();
            var beside = Task.Run(() => { go.Wait(); return Run(); });
            set();
            try {
                go.Set();
                var why = Run();
                Assert.True(why is not null, $"{plant}: test passed unexpectedly");
                Assert.Equal(null, beside.Result, $"{plant}: concurrent build observed injected fault");
                Console.WriteLine($"  {plant}: {why!.ReplaceLineEndings(" ")}");
            } finally {
                go.Set();
                (Relied.Unkeyed, Relied.Forgotten) = (new HashSet<string>(), new HashSet<string>());
            }
        }
        Console.WriteLine($"build/relied: {Steps.Length} edits invalidated only dependent keys; {plants.Length} injected faults caught");
    }

    /// <summary>What went wrong, or null.</summary>
    static string? Run() {
        var session = new Session();
        var sources = Plain;
        var before = Built(session, sources, "as it is", out var why);
        if (before is null) return why;
        var steps = Steps.Append(("restored", "", "", ["Gives", "Leans"]));
        foreach (var (what, was, now, moved) in steps) {
            sources = what == "restored" ? Plain : [.. sources.Select(s => s.Path == "gives.puck" ? new Source(s.Path, Once(s.Text, was, now)) : s)];
            var (again, fresh) = (Built(session, sources, what, out why), Built(new Session(), sources, what, out var whyFresh));
            if (again is null || fresh is null) return why ?? whyFresh;
            foreach (var name in Plain.Select(s => s.Text.Split('\n')[0][7..].Trim())) {
                if (again[name].Image != fresh[name].Image || again[name].BuildKey != fresh[name].BuildKey) return $"{what}: `{name}` is not what a build from nothing makes";
                if (moved.Contains(name) != (again[name].BuildKey != before[name].BuildKey)) return $"{what}: the key of `{name}` {(moved.Contains(name) ? "stays" : "moves")}";
            }
            if (what.StartsWith("`small` says less", StringComparison.Ordinal) && Text(again["Gives"], "small") is var kept && !kept.AsSpan().SequenceEqual(Text(before["Gives"], "small"))) {
                return $"{what}: the bytes of `small` change, so the edit does not keep them";
            }
            if (what.StartsWith("`small` says less", StringComparison.Ordinal) && again["Leans"].Image == before["Leans"].Image) return $"{what}: `Leans` is made as before, so it did not rely on the sentence";
            if (!again["Leans"].Relied["lean"].Any(r => r.Question == "Gives.small" && r.Answer == again["Gives"].Interface.HashOf("small"))) return $"{what}: `lean`'s record lacks `small`'s sentence";
            before = again;
        }
        return null;
    }

    static byte[] Text(ModuleProduct p, string function) => p.Machine!.Text[p.Machine.Function(function).Offset..(p.Machine.Function(function).Offset + p.Machine.Function(function).Size)];

    static string Once(string text, string was, string now) {
        var at = text.IndexOf(was, StringComparison.Ordinal);
        Assert.True(at >= 0 && text.IndexOf(was, at + 1, StringComparison.Ordinal) < 0, $"`{was}` must appear exactly once in callee");
        return string.Concat(text.AsSpan(0, at), now, text.AsSpan(at + was.Length));
    }

    static IReadOnlyDictionary<string, ModuleProduct>? Built(Session session, Source[] sources, string what, out string? why) {
        try {
            var made = session.Compile(sources, false);
            why = made.Succeeded ? null : $"{what}:\n{string.Join('\n', made.Diagnostics)}";
            return made.Succeeded ? made.Modules : null;
        } catch (Formats.Refusal r) {
            why = $"{what}: refused: {r.Message}";
            return null;
        }
    }
}
