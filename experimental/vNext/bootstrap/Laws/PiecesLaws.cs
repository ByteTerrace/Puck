using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// Checks incremental per-function caching across single-function edits (spec/plan.md §1, "Pieces of a function").
/// Every resulting message, and every image byte for byte, must match a clean build.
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
        property(x: u32 in 0..10) { small(x = x) >= 5 }

        /// Saturates only where `small` may give more than 25.
        export fn lean(x: u32 in 0..10) -> u32 { return sat(small(x = x) + 4294967270) }

        /// A number the checker may work out where it is called.
        fn base() -> u32 in 0..=100 { return 7 }

        /// A number that takes a loop too long to unroll.
        fn stirred(n: u64 in 0..=4000) -> u64 {
          var s: u64 = 5
          for i in 0..n { s = wrap(s * 5 + i) ^ (s >> 9) }
          return s
        }

        /// A product with that number.
        fn times(x: u64, n: u64 in 0..=4000) -> u64 { return wrap(x * stirred(n = n)) }

        /// With `n` known, the loop in `times` becomes a number.
        export fn known(x: u64) -> u64 { return times(x = x, n = 1000) }

        /// Twice `base`.
        export fn uses() -> u32 { return base() * 2 }

        /// Runs `do` for each number below `n`.
        export fn each(n: u32 in 0..=9, do: fn(i: u32 in 0..9)) { for i in 0..n { do(i = i) } }

        /// Sums with a block.
        export fn summed(n: u32 in 0..=9) -> u32 {
          var all: u32 = 0
          each(n = n, do = (i) { all = wrap(all * 3 + i) })
          return all
        }

        /// A name, and whom it is told to.
        export struct Held { last: [u8] = "" }

        fn heard(to: &Held, name: [u8]) -> u64 { return length(name) + length(to.last) }

        /// Tells `name` to `to`.
        export fn hear(to: &Held, name: [u8]) -> u64 { return heard(to = &to, name = name) }

        fn hum(to: &Held) -> u64 { return hear(to = &to, name = stack([u8; 3])) }

        fn alike(a: T, b: T) -> bool where T in any { return false }

        /// How many `alike` says are like the first.
        fn likes(items: [T]) -> u64 where T in any {
          var n: u64 = 0
          for i in 1..length(items) { if alike(a = items[0], b = items[i]) { n += 1 } }
          return n
        }

        /// Asks about names.
        export fn namesakes(of: [Held]) -> u64 { return likes(items = of) }

        """;

    const string Numbers = """
        module Numbers

        export fn number(index: u32 in 0..4) -> u32 { return index + 2 }

        """;

    const string Tells = """
        /// Names a function of `Grows` in a comment alone: `Grows.two`.
        module Tells
        import Grows
        import Numbers

        const values: [u32; 4] = [for i in 0..4 { Numbers.number(index = i) }]
        export fn at(index: u32 in 0..4) -> u32 { return values[index] }

        /// Calls `Grows.one` and `Grows.known`.
        export fn told(x: u64) -> u64 { return wrap(Grows.one(x = x) + Grows.known(x = x) + 1) }

        /// Counts with a block of its own what `Grows.each` runs.
        export fn counted(n: u32 in 0..=9) -> u32 {
          var all: u32 = 0
          Grows.each(n = n, do = (i) { if i % 2 == 0 { all = wrap(all + i) } })
          return all
        }

        /// Tells it a name of its own.
        export fn sung(to: &Grows.Held) -> u64 { return Grows.hear(to = &to, name = stack([u8; 4])) }

        """;

    /// <summary>Behaviour in all its places: called, given as a block that writes and reads around it, in a block, and handed on.</summary>
    const string Handed = """
        /// Rules and loops for others.
        module Handed

        struct Pair { a: u32 b: u32 in 0..=20 }
        const most = 9

        /// Runs `do` for each number below `n`.
        export fn each(n: u32 in 0..=most, do: fn(i: u32 in 0..9)) { for i in 0..n { do(i = i) } }

        /// Hands on what it is given.
        export fn twice(n: u32 in 0..=most, do: fn(i: u32)) {
          each(n = n, do = do)
          each(n = n, do = (i) { do(i = i + 1) })
        }

        /// The first number for which `test` holds, or `most`.
        export fn first(n: u32 in 0..=most, test: fn(i: u32) -> bool) -> u32 {
          for i in 0..n { if test(i = i) { return i } }
          return most
        }

        /// A struct, a counter and memory in blocks.
        export fn mixed(n: u32 in 0..=most) -> u32 {
          let list = stack([u32; 9])
          var pair = Pair(a = 1, b = 3)
          twice(n = n, do = (i) {
            pair.a = wrap(pair.a * 3 + i)
            if pair.b < 20 { pair.b += 1 }
            each(n = 3, do = (k) { list[k] = wrap(list[k] + pair.b) })
          })
          let at = first(n = n, test = (i) { list[i % 3] > pair.b * 4 })
          return wrap(pair.a + list[0] + at)
        }
        fn late(i: u32) -> bool { return i > 6 }
        /// By name.
        export fn after(n: u32 in 0..=most) -> u32 { return first(n = n, test = late) }
        property(n: u32 in 0..=9) { first(n = n, test = (i) { i == 4 }) == (if n > 4 then 4 else most) }
        example { mixed(n = 0) == 10 }

        """;

    /// <summary>Sequential single-file edits applied on top of the previous step.</summary>
    static readonly (string What, string File, string Was, string Now)[] Steps = [
        ("a second call of `mid`, in another function", "grows.puck", "export fn two(x: u64) -> u64 { return x }", "export fn two(x: u64) -> u64 { return wrap(mid(x = x, n = 3) + x) }"),
        ("`small` says less of its result and keeps its body", "grows.puck", "-> u32 in 0..20 {", "-> u32 in 0..30 {"),
        ("the body of a function that calls another module", "tells.puck", "Grows.known(x = x) + 1", "Grows.known(x = x) + 2"),
        ("text moves above the function in Numbers", "numbers.puck", "export fn number(", "\n\nexport fn number("),
        ("the function the checker runs to fill the table in Tells", "numbers.puck", "return index + 2", "return index + 3"),
        ("the body of a function called with nothing unknown", "grows.puck", "fn base() -> u32 in 0..=100 { return 7 }", "fn base() -> u32 in 0..=100 { return 8 }"),
        // A step whose name ends in `!` must leave a message.
        ("a caller holds the result to less than `small` says!", "grows.puck", "export fn lean(x: u32 in 0..10) -> u32 { return", "fn held(x: u32 in 0..10) -> u32 in 0..20 { return small(x = x) }\nexport fn lean(x: u32 in 0..10) -> u32 { return"),
        ("text moves above that message!", "grows.puck", "/// Adds five.", "/// Adds five.\n// It moves what follows."),
        ("a second mistake, before the first!", "grows.puck", "export fn two(x: u64) -> u64 { return", "export fn two(x: u64) -> u64 { return nothing +"),
        ("the second mistake goes, and the first stays!", "grows.puck", "return nothing +", "return"),
        ("`small` says enough again", "grows.puck", "-> u32 in 0..30 {", "-> u32 in 0..20 {"),
        ("a constant takes the name of a local elsewhere!", "grows.puck", "fn base()", "const s: u32 = 1\nfn base()"),
        ("and gives it back", "grows.puck", "const s: u32 = 1\nfn base()", "fn base()"),
        ("what a `property` block calls asks the processor!", "grows.puck", "{ return x + 5 }", "{ return x + 5 + (cpuid(leaf = 0, subleaf = 0).x & 0) }"),
        ("and no more", "grows.puck", "{ return x + 5 + (cpuid(leaf = 0, subleaf = 0).x & 0) }", "{ return x + 5 }"),
        ("a function that a comment of another module names gets another name", "grows.puck", "export fn two(", "export fn deux("),
        ("and its name again", "grows.puck", "export fn deux(", "export fn two("),
        ("the body of a function that takes behaviour, used here and in another module", "grows.puck", "{ for i in 0..n { do(i = i) } }", "{ for i in 0..n { do(i = 8 - i) } }"),
        ("what a block does", "tells.puck", "if i % 2 == 0 {", "if i % 2 == 1 {"),
        ("what a behaviour takes!", "grows.puck", "do: fn(i: u32 in 0..9))", "do: fn(i: u32 in 0..9, more: u32))"),
        ("and again what it took", "grows.puck", "do: fn(i: u32 in 0..9, more: u32))", "do: fn(i: u32 in 0..9))"),
        ("a function keeps a view that functions around it and in another module are given!", "grows.puck", "{ return length(name) + length(to.last) }", "{ to.last = name return length(name) }"),
        ("text moves above the call that gave it!", "tells.puck", "/// Tells it a name", "// It moves what follows.\n/// Tells it a name"),
        ("and keeps it no more", "grows.puck", "{ to.last = name return length(name) }", "{ return length(name) + length(to.last) }"),
        ("a function begins to compare what a caller of its caller gives it, which holds a view!", "grows.puck", "where T in any { return false }", "where T in any { return a == b }"),
        ("text moves above the call that gave it that!", "grows.puck", "/// Asks about names.", "/// Asks about names.\n// It moves what follows."),
        ("and compares no more", "grows.puck", "where T in any { return a == b }", "where T in any { return false }"),
        ("the second call goes again", "grows.puck", "export fn two(x: u64) -> u64 { return wrap(mid(x = x, n = 3) + x) }", "export fn two(x: u64) -> u64 { return x }"),
    ];

    public static void Kept() {
        var (why, kept) = Run();
        Assert.Equal(null, why, "an edit against a build from nothing");
        Assert.True(kept.KeptChecked > 0 && kept.KeptEmitted > 0, $"nothing is kept of a stage: {kept.KeptChecked} checked, {kept.KeptEmitted} emitted");
        Console.WriteLine($"build/one-function: {Steps.Length} incremental edits matched clean builds (reused {kept.KeptChecked} checked, {kept.KeptEmitted} emitted)");
    }

    static (string? Why, Pieces Kept) Run() {
        Source[] sources = [new("numbers.puck", Numbers) { Standard = true }, new("grows.puck", Grows), new("tells.puck", Tells)];
        string? differs = null;
        var session = new Session { Rechecks = (kept, said, afresh) => differs ??= afresh() is var (all, told) ? Differ(kept, said, all, told) : null };
        // As `serve` does: another session makes the pieces of the first build, and this one takes them over.
        var first = new Session();
        first.Compile(sources, false);
        session.Adopt(first);
        session.Compile(sources, false);
        if (differs is not null) return ($"the first build from adopted pieces: {differs}", session.FunctionPieces);
        foreach (var (what, file, was, now) in Steps) {
            var found = sources.Count(s => Path.GetFileName(s.Path) == file && s.Text.Contains(was, StringComparison.Ordinal));
            Assert.Equal(1, found, $"{what}: expected exactly 1 source containing `{was}`");
            sources = [.. sources.Select(s => Path.GetFileName(s.Path) == file ? s.WithText(s.Text.Replace(was, now, StringComparison.Ordinal)) : s)];
            var (again, fresh) = (session.Compile(sources, false), new Session { InOrder = true }.Compile(sources, false));
            if (differs is not null) return ($"{what}: {differs}", session.FunctionPieces);
            if (Said([.. again.Diagnostics, .. again.Words, .. again.Remarks]) is var said && Said([.. fresh.Diagnostics, .. fresh.Words, .. fresh.Remarks]) is var told && said != told) {
                return ($"{what}: the messages are\n{said}\nand from nothing\n{told}", session.FunctionPieces);
            }
            // Remarks on comments (D) stand in every step.
            Assert.Equal(what.EndsWith('!'), fresh.Diagnostics.Concat(fresh.Words).Any(d => d.Code[0] != 'D'), $"{what}: whether a message is left:\n{told}\n");
            foreach (var (name, p) in fresh.Modules) {
                if (!again.Modules.TryGetValue(name, out var q)) return ($"{what}: `{name}` is missing", session.FunctionPieces);
                if (p.Image != q.Image || p.BuildKey != q.BuildKey || !p.Machine!.Text.AsSpan().SequenceEqual(q.Machine!.Text)) return ($"{what}: `{name}` is not what a build from nothing makes", session.FunctionPieces);
            }
        }
        return (null, session.FunctionPieces);
    }

    // ---- Checks alone

    public static void Checks() => Checks(0, 10, MappedModules.Std.Value, m => m.Name is "Boxes" or "Heaps" or "Lists" or "Maps" or "Populations");

    public static void Checks(int seed) => Checks(seed, 4, new Session().Compile(MappedModules.Sources("worlds", "src/std"), false), _ => true);

    /// <summary>
    /// Checks modules with one body touched, one declaration gone and one declared number raised, for each of
    /// them in turn, from the bodies kept of the module as it is. Each check must say and make what a check from nothing does.
    /// </summary>
    /// <param name="seed">Chooses which one of <paramref name="shares"/> parts of the edits is made.</param>
    static void Checks(int seed, int shares, Compiled made, Func<ModuleProduct, bool> which) {
        var handed = new Session().Compile([new("handed.puck", Handed)], false);
        Assert.True(handed.Succeeded, $"the program with behaviour is refused: {string.Join('\n', handed.Diagnostics.Take(3))}");
        var (edits, checked_, taken) = (0, 0, 0);
        var wrong = new System.Collections.Concurrent.ConcurrentQueue<string>();
        Parallel.ForEach(made.Modules.Values.Where(which).Select(m => (Of: made, m)).Concat(handed.Modules.Values.Select(m => (Of: handed, m))), new ParallelOptions { MaxDegreeOfParallelism = 4 }, x => {
            var pieces = new Pieces();
            var count = 0;
            foreach (var (what, text) in Edits(x.m.Symbol!.Syntax).Where((_, i) => i % shares == seed % shares).Prepend(("as it is", x.m.Symbol!.Source.Text)).Append(("as it is again", x.m.Symbol!.Source.Text))) {
                // The check with its blocks does all that the one without does; the latter is only what a product is built from.
                foreach (var blocks in count++ % 8 == 0 ? new[] { false, true } : [true]) {
                    var (afresh, told) = Checked(x.Of, x.m, text, blocks, null);
                    var (kept, said) = Checked(x.Of, x.m, text, blocks, pieces);
                    if (Differ(kept, said, afresh, told) is { } why) wrong.Enqueue($"`{x.m.Name}`, {what}{(blocks ? ", with its blocks" : "")}: {why}");
                }
            }
            Interlocked.Add(ref edits, count);
            Interlocked.Add(ref checked_, pieces.Checks);
            Interlocked.Add(ref taken, pieces.KeptChecked);
        });
        Assert.True(wrong.IsEmpty, $"{wrong.Count} edits differ, among them\n{string.Join('\n', wrong.DistinctBy(w => w[..w.IndexOf('`', 1)]).Take(8))}");
        Assert.True(taken > 0, "no body is taken as kept");
        Console.WriteLine($"front/one-declaration: {edits} edits of one body or declaration say and make what a check from nothing does, taking {taken} bodies as kept and checking {checked_} (seed {seed})");
    }

    /// <summary>The source of a module with one of its items changed, for each item in turn.</summary>
    static IEnumerable<(string What, string Text)> Edits(Syntax module) {
        var text = module.Tree.Source.Text;
        foreach (var item in module.Nodes) {
            var name = item.Declared is { } d ? item.TextOf(d) : $"{item.Kind}".ToLowerInvariant();
            var block = item.Kind is SyntaxKind.Struct or SyntaxKind.Enum or SyntaxKind.State ? null : item.Child(SyntaxKind.Block);
            if (block is { } b) {
                yield return ($"a line more in `{name}`", text.Insert(b.Span.Start + 1, "\n"));
            }
            yield return ($"`{name}` gone", string.Concat(text.AsSpan(0, item.Span.Start), text.AsSpan(item.Span.End)));
            // Raises the last number of the declaration: an end of a range, a length or a value.
            var head = text[item.Span.Start..(block?.Span.Start ?? item.Span.End)];
            if (System.Text.RegularExpressions.Regex.Matches(head, @"(?<![\w.])\d+(?![\w.])").LastOrDefault() is { } n) {
                yield return ($"a number of `{name}` raised", text.Remove(item.Span.Start + n.Index, n.Length).Insert(item.Span.Start + n.Index, $"{ulong.Parse(n.Value) + 1}"));
            }
        }
    }

    static (ModuleSymbol Module, IReadOnlyList<Diagnostic> Said) Checked(Compiled of, ModuleProduct module, string text, bool blocks, Pieces? pieces) {
        var said = new Diagnostics();
        var syntax = Front.Parse(new Source(module.Symbol!.Source.Path, text), said).Root.Nodes.First(n => n.Kind == SyntaxKind.Module);
        var imports = Checker.ImportsOf(syntax).Where(i => of.Modules.ContainsKey(i.Name)).ToDictionary(i => i.Name, i => of.Modules[i.Name].Interface, StringComparer.Ordinal);
        var made = Checker.Check(syntax, said, imports, known: [.. of.Modules.Keys], examples: blocks, below: of.Modules, pieces: pieces);
        return (made, said.All);
    }

    /// <summary>What two checks of one text say or make differently, or null.</summary>
    static string? Differ(ModuleSymbol kept, IReadOnlyList<Diagnostic> said, ModuleSymbol afresh, IReadOnlyList<Diagnostic> told) {
        if (Said(said) is var a && Said(told) is var b && a != b) return $"the messages are\n{a}\nand from nothing\n{b}";
        static IEnumerable<string> Of(ModuleSymbol m) {
            yield return "asked " + string.Join(' ', m.Asked);
            yield return "imports " + string.Join(' ', m.Externals.Select(e => $"{e.Name} {e.Symbol} {e.Effect} {e.Span}"));
            yield return "tables " + string.Join(' ', m.Tables.Select(t => $"{t.Name} {t.Element} {string.Join(',', t.Values)}"));
            yield return "names " + string.Join(' ', m.References);
            foreach (var f in m.Functions.Concat(new[] { m.Begin, m.Tick, m.Migrate, m.Entry }.OfType<FunctionSymbol>())) {
                yield return $"{f.Name} {f.Effect} {f.Node} {f.Beyond} {f.Shades} {f.OutsideGpu} {f.Result} {string.Join(' ', f.Parameters.Select(p => $"{p.Name}: {p.Type} at {p.Span}"))} calls {string.Join(' ', f.Calls.Select(c => $"{c.Callee.Name} {c.Callee.Effect} {c.Span}"))}"
                    + $" outside {string.Join(' ', f.OutsideCalls.Select(c => $"{c.Callee.Name} {c.Callee.Span} {c.Span}"))} lets {string.Join(' ', f.Lets.Select(v => $"{v.Name}: {v.Type} at {v.Span}"))}";
            }
        }
        if (Of(kept).Zip(Of(afresh)).FirstOrDefault(x => x.First != x.Second) is { First: not null } first) {
            var at = Math.Max(0, first.First.Zip(first.Second).TakeWhile(c => c.First == c.Second).Count() - 60);
            static string Near(string s, int at) => s[at..Math.Min(s.Length, at + 300)];
            return $"the check gives\n{Near(first.First, 0)} … {Near(first.First, at)}\nand from nothing\n… {Near(first.Second, at)}";
        }
        if (kept.Functions.Count != afresh.Functions.Count) return $"{kept.Functions.Count} functions, and {afresh.Functions.Count} from nothing";
        if (said.Any(d => !d.Remark)) return null;
        var (one, other) = (Lowering.Lower(kept), Lowering.Lower(afresh));
        foreach (var (f, g) in one.Functions.Zip(other.Functions)) {
            var (x, y) = (Puck.Pir.Printer.Print(new Puck.Pir.Module("", Formats.Seq<Puck.Pir.PushBlock>.Empty, new[] { f })), Puck.Pir.Printer.Print(new Puck.Pir.Module("", Formats.Seq<Puck.Pir.PushBlock>.Empty, new[] { g })));
            if (x != y) return $"`{f.Name}` lowers to\n{x}\nand from nothing to\n{y}";
            if (!Puck.Pir.Rewrite.All(f.Body).Select(i => i.Mark).SequenceEqual(Puck.Pir.Rewrite.All(g.Body).Select(i => i.Mark))) return $"`{f.Name}` lowers with other places than from nothing";
        }
        return null;
    }

    static string Said(IReadOnlyList<Diagnostic> all) => string.Join('\n', all.Select(d => $"{d} {string.Join(' ', d.Fix)} {string.Join(' ', d.Message.Places)}"));
}
