using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// Edits one function at a time in a session that keeps each function's pieces, and requires every image to be byte for
/// byte what a build from nothing makes (spec/plan.md §1, "Pieces of a function"). A kept inlining taken without asking
/// how often each callee is called, an emitter's key without a table's values, and a lowering key without the module
/// around the function must each fail it, and none may reach a flow compiling the same edits beside it.
/// </summary>
public static class PiecesLaws {
    const string Grows = """
        module Grows

        /// A body with a loop no unrolling removes: copied into its one caller, and called where it has two.
        fn mid(x: u64, n: u64 in 0..=40) -> u64 {
          var s: u64 = x
          for i in 0..n { s = wrap(s * 3 + x + i) }
          return wrap(s ^ (s >> 7) ^ (x << 3) ^ (s * 5) ^ (x >> 11) ^ (s << 13))
        }

        /// Calls `mid`.
        export fn one(x: u64) -> u64 { return mid(x = x, n = x & 31) }

        /// Gives its input.
        export fn two(x: u64) -> u64 { return x }

        /// Adds five.
        export fn small(x: u32 in 0..10) -> u32 in 0..20 { return x + 5 }

        /// Saturates only where `small` may give more than 25.
        export fn lean(x: u32 in 0..10) -> u32 { return sat(small(x = x) + 4294967270) }

        /// A number the checker may work out where it is called.
        fn base() -> u32 in 0..=100 { return 7 }

        /// Twice `base`.
        export fn uses() -> u32 { return base() * 2 }

        """;

    /// <summary>Each edit, in the file it is made in, from the sources the step before left.</summary>
    static readonly (string What, string File, string Was, string Now)[] Steps = [
        ("one std function's body", "segments.puck", "return a.p * b.q > b.p * a.q", "return a.p * b.q >= b.p * a.q"),
        ("a second call of `mid`, in another function", "grows.puck", "export fn two(x: u64) -> u64 { return x }", "export fn two(x: u64) -> u64 { return wrap(mid(x = x, n = 3) + x) }"),
        ("`small` says less of its result and keeps its body", "grows.puck", "-> u32 in 0..20 {", "-> u32 in 0..30 {"),
        ("text moves above every function of a std module", "segments.puck", "fn past(", "\n\nfn past("),
        ("a std function the checker runs to fill Sha256's tables", "primes.puck", "if rank == 0 { return 2 }", "if rank == 0 { return 3 }"),
        ("the body of a function called with nothing unknown", "grows.puck", "fn base() -> u32 in 0..=100 { return 7 }", "fn base() -> u32 in 0..=100 { return 8 }"),
        ("the second call goes again", "grows.puck", "export fn two(x: u64) -> u64 { return wrap(mid(x = x, n = 3) + x) }", "export fn two(x: u64) -> u64 { return x }"),
    ];

    public static void Kept() {
        var (why, kept) = Run(MappedModules.Sources("src/std"));
        Assert.Equal(null, why, "the law as it is");
        Assert.True(kept.KeptLowered > 0 && kept.KeptInlined > 0 && kept.KeptEmitted > 0, $"a kind of piece was never taken as kept: lowered {kept.KeptLowered}, inlined {kept.KeptInlined}, emitted {kept.KeptEmitted}");
        (string Plant, Action<bool> Set)[] plants = [
            ("the inliner takes a kept body without asking how often each callee is called", on => Pieces.Unsited = on),
            ("the emitter's key forgets a table's values", on => Pieces.Tableless = on),
            ("lowering's key holds a function's tokens and nothing of its module", on => Pieces.Alone = on),
        ];
        // A planted run needs only the modules the edits reach. Sessions over all of std side by side pass the heap that every law shares.
        var reached = Reached(MappedModules.Sources("src/std"), "Segments", "Sweeps", "Primes", "Sha256");
        foreach (var (plant, set) in plants) {
            // A flow started before the plant compiles the same edits beside it and must not see it.
            using var go = new ManualResetEventSlim();
            var beside = Task.Run(() => { go.Wait(); return Run(reached).Why; });
            set(true);
            try {
                go.Set();
                var (planted, _) = Run(reached);
                Assert.True(planted is not null, $"{plant}: the law passes");
                Assert.Equal(null, beside.Result, $"{plant}: a flow beside the plant");
                Console.WriteLine($"  {plant}: {planted}");
            } finally {
                go.Set();
                set(false);
            }
        }
        Console.WriteLine($"build/one-function: {Steps.Length} edits in one session make the images a build from nothing makes, taking kept {kept.KeptLowered} lowered, {kept.KeptInlined} inlined and {kept.KeptEmitted} emitted functions and making {kept.Lowered}, {kept.Inlined} and {kept.Emitted} afresh; {plants.Length} plants each fail it");
    }

    /// <summary>The named modules of <paramref name="all"/> and every module they import.</summary>
    static Source[] Reached(IEnumerable<Source> all, params string[] names) {
        static IEnumerable<string> Said(Source s, string word) => System.Text.RegularExpressions.Regex.Matches(s.Text, $@"^(?:raw )?{word} (\w+)", System.Text.RegularExpressions.RegexOptions.Multiline).Select(m => m.Groups[1].Value);
        var by = all.ToDictionary(s => Said(s, "module").First(), StringComparer.Ordinal);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        void Reach(string name) {
            if (by.TryGetValue(name, out var s) && reached.Add(name)) foreach (var import in Said(s, "import")) Reach(import);
        }
        foreach (var name in names) Reach(name);
        return [.. reached.Select(n => by[n])];
    }

    static (string? Why, Pieces Kept) Run(IEnumerable<Source> std) {
        Source[] sources = [.. std, new("grows.puck", Grows)];
        var session = new Session();
        if (Built(session, sources, "as it is") is var (_, first) && first is not null) return (first, session.FunctionPieces);
        foreach (var (what, file, was, now) in Steps) {
            var found = sources.Count(s => Path.GetFileName(s.Path) == file && s.Text.Contains(was, StringComparison.Ordinal));
            Assert.Equal(1, found, $"{what}: sources that hold `{was}`");
            sources = [.. sources.Select(s => Path.GetFileName(s.Path) == file ? new Source(s.Path, s.Text.Replace(was, now, StringComparison.Ordinal)) : s)];
            var (again, why) = Built(session, sources, what);
            var (fresh, whyFresh) = Built(new Session(), sources, what);
            if (again is null || fresh is null) return (why ?? whyFresh, session.FunctionPieces);
            foreach (var (name, p) in fresh) {
                if (!again.TryGetValue(name, out var q)) return ($"{what}: `{name}` is missing", session.FunctionPieces);
                if (p.Image != q.Image || !p.Machine!.Text.AsSpan().SequenceEqual(q.Machine!.Text)) return ($"{what}: `{name}` is not what a build from nothing makes", session.FunctionPieces);
            }
        }
        return (null, session.FunctionPieces);
    }

    static (IReadOnlyDictionary<string, ModuleProduct>? Made, string? Why) Built(Session session, Source[] sources, string what) {
        var made = session.Compile(sources, false);
        return made.Succeeded ? (made.Modules, null) : (null, $"{what}:\n{string.Join('\n', made.Diagnostics)}");
    }
}
