using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// `puckc plant`: plants one simple mistake after the other in the functions that `property` and `example` blocks reach, and tells which of them no
/// block notices, each with an input for which the function answers otherwise. It is known as mutation testing (DeMillo, Lipton and Sayward, 1978).
/// </summary>
/// <remarks>
/// <para>What keeps it quick: the checker refuses many mistakes, since ranges stop fitting; the interpreter tries the rest on a few drawn cases and
/// finds most of them; only what is left becomes machine code (<see cref="MachineTrials"/>), on every input that `check` tries.</para>
/// <para>What keeps it honest: a mistake that nobody notices is told only with an input that shows a difference. One that leaves the code of its
/// function as it was, and one for which thousands of inputs find no difference, may change nothing, and is only counted.</para>
/// </remarks>
static partial class Planting {
    /// <summary>Drawn cases and steps with which the interpreter tries a mistake before it becomes machine code.</summary>
    const int First = 12;
    const long FirstSteps = 200_000;
    /// <summary>Drawn inputs at a time, and how many times, on which a function is held against the one with the mistake, where not all are.</summary>
    const int Compared = 4_000, Rounds = 5;
    /// <summary>The most bytes of inputs at a time: fewer are drawn of a function that points at much.</summary>
    const int MostBytes = 4 << 20;
    /// <summary>Inputs that show a mistake and that the sentences pass over, before all of them are taken to be such.</summary>
    const int Passed = 40;
    /// <summary>Most inputs that are gathered from the calls of the blocks to one function, and the most interpreter steps for that.</summary>
    const int MostAsked = 2_000;
    /// <summary>The most numbers of all these inputs: fewer inputs are gathered of a function that points at much.</summary>
    const int MostNumbers = 200_000;
    const long MostSteps = 20_000_000;
    /// <summary>Most sessions side by side, and how many mistakes one checks before a new one takes its place.</summary>
    const int Workers = 8, Renewed = 24;
    /// <summary>The processor time after which a block with a mistake is taken not to end, and so to notice it.</summary>
    static readonly TimeSpan Silence = TimeSpan.FromSeconds(2);
    /// <summary>The most places of one function that are told one by one; past them it is the function that nobody asks about.</summary>
    const int Told = 3;

    /// <summary>One edit of the source and what it puts for what.</summary>
    sealed record Mistake(Span At, string Now, string Said);

    // ---- where mistakes go, and which

    /// <summary>The places in a function's body or a constant's value, each with the mistakes to try there in order. Types, loop limits and strings are left as they are.</summary>
    static IEnumerable<Mistake[]> Places(Syntax of) => of.Kind == SyntaxKind.Constant ? In(of.Nodes[^1]) : of.Child(SyntaxKind.Block) is { } body ? In(body) : [];

    static IEnumerable<Mistake[]> In(Syntax n) {
        switch (n.Kind) {
            case SyntaxKind.NamedType or SyntaxKind.RangedType or SyntaxKind.ArrayType or SyntaxKind.ViewType or SyntaxKind.ReferenceType or SyntaxKind.MaybeType or SyntaxKind.Text:
                yield break;
            case SyntaxKind.If or SyntaxKind.Conditional when n.Nodes is [var condition, ..] && condition.Kind is not (SyntaxKind.Let or SyntaxKind.Error) && !(condition.Kind == SyntaxKind.Binary && Turned(condition).Length > 0):
                yield return [new(condition.Span, $"not ({condition.Text})", "the branch taken the other way")];
                break;
            case SyntaxKind.Binary when Turned(n) is { Length: > 0 } others: {
                var sign = n.Operator!.Value;
                yield return [.. others.Select(o => new Mistake(sign.Span, o, $"`{o}` for `{n.TextOf(sign)}`"))];
                break;
            }
            case SyntaxKind.Unary when n is { Nodes: [var of], Operator: { } sign } && n.TextOf(sign) is "-" or "not":
                yield return [new(n.Span, $"({of.Text})", $"no `{n.TextOf(sign)}`")];
                break;
            case SyntaxKind.Number when Off(n.Text) is { Length: > 0 } near:
                yield return [.. near.Select(v => new Mistake(n.Span, v, $"`{v}` for `{n.Text}`"))];
                break;
            case SyntaxKind.Name when n.Text is "true" or "false":
                yield return [new(n.Span, n.Text == "true" ? "false" : "true", $"`{(n.Text == "true" ? "false" : "true")}` for `{n.Text}`")];
                break;
            case SyntaxKind.Invoke when n.Nodes[0] is { Kind: SyntaxKind.Name } callee && Other(callee.Text) is { } other:
                yield return [new(callee.Span, other, $"`{other}` for `{callee.Text}`")];
                break;
        }
        // `while c bound n` and `for i in a..b bound n`: a limit says how often a loop may turn, and one more or less changes nothing.
        var limit = n.Kind is SyntaxKind.While or SyntaxKind.For ? Limit(n) : int.MaxValue;
        foreach (var part in n.Nodes.Where(p => p.Kind == SyntaxKind.Block || p.Span.Start < limit)) {
            foreach (var place in In(part)) yield return place;
        }
    }

    static int Limit(Syntax loop) {
        for (var i = loop.First; i < loop.End; i++) {
            var t = loop.Tree.TokenAt(i);
            if (t.Kind == TokenKind.OpenBrace) break;
            if (t.Kind == TokenKind.Name && loop.TextOf(t) == "bound") return t.Start;
        }
        return int.MaxValue;
    }

    /// <summary>What to put for an operator: a comparison moved by one and turned, a sum for a difference, and their like.</summary>
    static string[] Turned(Syntax n) => n.Operator is not { } sign ? [] : n.TextOf(sign) switch {
        "<" => ["<=", ">="], "<=" => ["<", ">"], ">" => [">=", "<="], ">=" => [">", "<"], "==" => ["!="], "!=" => ["=="],
        "+" => ["-"], "-" => ["+"], "*" => ["+"], "/" => ["*"], "%" => ["/"], "<<" => [">>"], ">>" => ["<<"], "&" => ["|"], "|" => ["&"], "^" => ["|"],
        "and" => ["or"], "or" => ["and"], _ => [],
    };

    static string? Other(string function) => function switch { "min" => "max", "max" => "min", "floor" => "round", "round" => "floor", "all" => "any", "any" => "all", _ => null };

    [GeneratedRegex(@"^(\d+)([a-z]\w*)?$")]
    private static partial Regex Whole();
    [GeneratedRegex(@"^(\d+\.)(\d+)([a-z]\w*)?$")]
    private static partial Regex Decimal();

    /// <summary>A number one off: a whole number by one, a decimal in its last place.</summary>
    static string[] Off(string number) {
        if (Whole().Match(number) is { Success: true } w) {
            var n = BigInteger.Parse(w.Groups[1].Value, CultureInfo.InvariantCulture);
            return n.IsZero ? [$"1{w.Groups[2].Value}"] : [$"{n + 1}{w.Groups[2].Value}", $"{n - 1}{w.Groups[2].Value}"];
        }
        if (Decimal().Match(number) is { Success: true } d) {
            var (digits, places) = (d.Groups[2].Value, d.Groups[2].Length);
            var n = BigInteger.Parse(digits, CultureInfo.InvariantCulture);
            return [$"{d.Groups[1].Value}{(n + (digits.All(c => c == '9') ? -1 : 1)).ToString(CultureInfo.InvariantCulture).PadLeft(places, '0')}{d.Groups[3].Value}"];
        }
        return [];
    }

    // ---- trying one

    enum End { Refused, Same, Unreached, Noticed, Unnoticed, Passed, Undecided }

    /// <summary>A module with its blocks as code, and what each of its functions hashes to with all it calls.</summary>
    internal sealed class Made {
        public Compiled All { get; }
        readonly ModuleProduct product;
        public ModuleInterface Face => product.Interface;
        public ModuleInterface Internals => product.Internals!;
        public Module Pir { get; }
        public Dictionary<string, Digest> Bodies { get; }
        /// <summary>The names of the functions that are there for the blocks alone: private ones without a block of their own, which only blocks reach.</summary>
        public HashSet<string> Helpers { get; }

        public Made(Compiled all, string name, Module? original = null) {
            All = all;
            product = all.Modules[name];
            Pir = original ?? (Session.ByPuck ? product.Tests?.Pir(all.Modules.Values) ?? product.Pir! : Lowering.Lower(product.Examples ?? product.LateExamples?.Invoke() ?? product.Symbol!, others: all.Modules.Values));
            versions = new(() => {
                var from = new Dictionary<string, string>(StringComparer.Ordinal);
                var empty = Pir.Functions.Where(f => f.IsOpen).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
                var made = Puck.Pir.Versions.Made(Pir, (version, source, _) => {
                    from[version.Name] = source?.Name ?? version.Name;
                    // One with its types can still be open for what it is handed.
                    if (version.IsOpen) empty.Add(version.Name);
                });
                return (made, from, empty);
            });
            Bodies = Compiler.Bodies.Of(Pir, e => all.Modules.TryGetValue(e.Library, out var p) && p.Bodies.TryGetValue(e.Symbol, out var body) ? body : null);
            var blocks = Blocks.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
            var own = Blocks.Select(b => Written(b.Name)).ToHashSet(StringComparer.Ordinal);
            var asked = WrittenFunctions.Where(f => IsExported(f.Name) || own.Contains(Written(f.Name))).Select(f => f.Name).ToArray();
            HashSet<string> Reached(IEnumerable<string> roots) => [.. Linked([.. roots]).Functions.Select(f => f.Name)];
            Helpers = [.. Reached(blocks).Except(Reached(asked)).Intersect(WrittenFunctions.Select(f => f.Name)).Select(Written)];
        }

        public bool IsExported(string name) => Face.Exports.Any(e => e.Name == name) || Face.Generics.Any(g => g.Versions.Any(v => v.As.Name == name));
        public InterfaceExport? Signature(string name) => product.Signature(name);

        internal IReadOnlyList<string> ParamNames(InterfaceExport f) {
            if (f.Names is { } names) return names;
            // A positional export omits the names from its public interface. Its properties still refer to them.
            using var tree = Front.Parse(product.Source!, new Diagnostics());
            var module = tree.Root.All(SyntaxKind.Module).First(m => m.Name(1) == product.Name);
            var syntax = module.All(SyntaxKind.Function).First(n => n.Titled == Written(f.Name));
            return [.. syntax.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter).Select(p => p.Name()!) ?? []];
        }

        /// <summary>Whether <paramref name="with"/> has other code than this in a function that is not there for the blocks alone.</summary>
        public bool Differs(Made with) {
            var blocks = with.Blocks.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
            return with.Bodies.Any(b => !blocks.Contains(b.Key) && !Helpers.Contains(Written(b.Key)) && Bodies.GetValueOrDefault(b.Key) != b.Value);
        }

        public IEnumerable<InterfaceExport> Blocks => Internals.Exports.Where(e => Trials.IsTestBlock(e.Name));
        public IEnumerable<InterfaceExport> WrittenFunctions => Face.Exports.Concat(Face.Generics.SelectMany(g => g.Versions).Select(v => v.As))
            .Concat(Internals.Exports.Where(e => !Trials.IsTestBlock(e.Name) && !Usuals.IsBlock(e.Name)));
        public Module Linked(params string[] roots) => All.Linked(Pir, roots);
        /// <summary>
        /// The module with a function for each version that its own functions ask for, by the name of each version that of the function it is made from, and the names
        /// of the functions that leave something open, of which the module only has empty ones.
        /// </summary>
        public (Module Module, IReadOnlyDictionary<string, string> From, IReadOnlySet<string> Empty) Versions => versions.Value;
        readonly Lazy<(Module, IReadOnlyDictionary<string, string>, IReadOnlySet<string>)> versions;

        readonly Dictionary<string, List<BigInteger[][]>> asked = new(StringComparer.Ordinal);

        /// <summary>
        /// What the blocks call <paramref name="f"/> with, as the interpreter sees it over the cases that `check` draws: at most <see cref="MostAsked"/>
        /// inputs, each once, with what their references and views point at.
        /// </summary>
        public List<BigInteger[][]> Asked(InterfaceExport f) {
            lock (asked) {
                if (asked.TryGetValue(f.Name, out var known)) return known;
                var (seen, all, steps) = (new HashSet<string>(StringComparer.Ordinal), new List<BigInteger[][]>(), MostSteps);
                var takes = new Arguments(f.Parameters);
                var most = Math.Min(MostAsked, MostNumbers / Math.Max(1, takes.Items.Count));
                Trials.Runner? runner = null;
                void Calling(BigInteger[][] args) {
                    if (all.Count < most && takes.Read(args, runner!.Peek) is { } input && seen.Add(string.Join(' ', input.Select(v => string.Join(',', v))))) all.Add(input);
                }
                foreach (var b in Blocks) {
                    var code = Linked(b.Name);
                    if (!code.Functions.Any(x => x.Name == f.Name)) continue;
                    var block = Trials.Block(code, b.Name, [.. b.Parameters]);
                    runner = new Trials.Runner(code, block.Name, block.Takes, f.Name, Calling) { Most = FirstSteps };
                    for (var n = 0; n < block.Drawn && runner.Spent < MostSteps / 8 && steps - runner.Spent > 0; n++) runner.Fails(block.Input(n));
                    steps -= runner.Spent;
                }
                return asked[f.Name] = all;
            }
        }

        /// <summary>The sentences right after <paramref name="f"/> that take what it takes, by the same names. A number may be of a narrower range there.</summary>
        public Sentences Sentences(InterfaceExport f) {
            var names = ParamNames(f);
            return new(this, f, [.. Blocks.Where(b => Trials.TestOf(b.Name).Function == f.Name && b.Name.EndsWith(FunctionSymbol.Every, StringComparison.Ordinal)
                && f.Parameters.Select((t, i) => (Name: names[i], Type: t)).All(p => b.Names!.Zip(b.Parameters).Any(q => q.First == p.Name && (q.Second == p.Type || (q.Second is Ty.Plain && q.Second.Pir == p.Type.Pir)))))]);
        }
    }

    /// <summary>The sentences about one function that are drawn from the inputs it takes, and so can pass over some of them.</summary>
    internal sealed class Sentences(Made home, InterfaceExport f, List<InterfaceExport> all) {
        /// <summary>Draws of what a sentence takes besides the function's own arguments.</summary>
        const int Draws = 8;

        /// <summary>
        /// Whether an author has said of this input that nothing is promised for it: every sentence takes the function's arguments, and for these it
        /// ends without calling the function, as `n % 2 == 0 or wrap(n * inverse(n = n)) == 1` does for even numbers. A sentence that asks the function
        /// of something else instead, such as `n | 1`, has not said so, nor one whose range leaves this input out: it may have been too slow to try.
        /// Nor has anyone where no sentence takes the arguments.
        /// </summary>
        public bool PassOver(BigInteger[][] input) {
            if (all.Count == 0) return false;
            var names = home.ParamNames(f);
            foreach (var s in all) {
                var code = home.Linked(s.Name);
                var takes = s.Parameters.ToList();
                var block = Trials.Block(code, s.Name, takes);
                var asks = false;
                var runner = new Trials.Runner(code, s.Name, takes, f.Name, _ => asks = true) { Most = FirstSteps };
                for (var n = 0; n < Draws; n++) {
                    var drawn = block.Input(n);
                    var at = 0;
                    for (var i = 0; i < s.Parameters.Count; i++) {
                        var parts = Edges.Parts([s.Parameters[i]], []);
                        var count = parts.Count;
                        if (names.ToList().IndexOf(s.Names![i]) is >= 0 and var place) {
                            Array.Copy(input, f.Parameters.Take(place).Sum(t => Edges.Parts([t], []).Count), drawn, at, count);
                            if (parts.Where((q, k) => q is Edges.Number { Domain: var d } && (drawn[at + k][0] < d.Low || drawn[at + k][0] > d.High)).Any()) return false;
                        }
                        at += count;
                    }
                    runner.Fails(drawn);
                    if (asks || runner.Exceeded) return false;
                }
            }
            return true;
        }
    }

    /// <summary>A mistake on its way: where it ended, and the module with it while it is not settled.</summary>
    sealed class Case(Syntax function, Mistake mistake, int place) {
        public Syntax Function => function;
        public Mistake Mistake => mistake;
        public int Place => place;
        public string Name { get; } = function.TextOf(function.Declared!.Value);
        public End How;
        public Made? With;
        public List<InterfaceExport> Reached = [];
        public string? Shown;
        /// <summary>Why the checker in Puck stopped where it should have refused the mistake with a message or taken it.</summary>
        public string? Untold;
        /// <summary>Whether a function that would show the difference takes or gives what cannot be drawn or compared.</summary>
        public bool Hidden;
    }

    /// <summary>The name a function was written with: that of a version, or of an entry the compiler made of it, without what it added.</summary>
    static string Written(string name) => name.Split(Function.Made)[0];

    /// <summary>Plants every mistake in the module of <paramref name="at"/> and says what nobody notices. Returns how many places those are, or null where no `property` and no `example` asks anything.</summary>
    public static int? Say(IReadOnlyList<Source> sources, Source at, string? only, bool all, Action<string> log) {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        MachineTrials.Expect();
        var needed = Needed(sources, at);
        var before = GC.GetTotalMemory(true);
        var first = new Session { Kept = 1 };
        var start = first.Check(needed);
        if (start.All.Count > 0 || new Trials().Try(start) is { Count: > 0 }) throw new IOException($"{at.Shown} does not pass `puckc check`, so no mistake can be told from those it has");
        if (start.Modules.Values.FirstOrDefault(m => m.Source! == at) is not { Tests: not null } product) return null;
        var home = new Made(start, product.Name);
        // Only shaders call the overload of a function that takes float32.
        var functions = product.Inside.Syntax.All(SyntaxKind.Function).Concat(product.Inside.Syntax.All(SyntaxKind.Constant))
            .Where(f => f.Declared is { } name && !Reach.Shades(f) && !home.Helpers.Contains(f.TextOf(name)) && (only is null || f.TextOf(name) == only)).ToList();
        var cases = functions.SelectMany(f => Places(f).SelectMany((p, n) => p.Select(m => new Case(f, m, n)))).ToList();

        // Every worker keeps a session, which checks again only what a mistake changes, and takes a new one before what that keeps of all of them fills the heap.
        // As many side by side as the heap has room for, with as much again for what each makes and throws away.
        var fit = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / Math.Max(1, 2 * (GC.GetTotalMemory(true) - before));
        var idle = new ConcurrentBag<(Session Session, int Checks)>([(first, 0)]);
        Parallel.ForEach(cases, new ParallelOptions { MaxDegreeOfParallelism = (int)Math.Clamp(fit, 1, Math.Min(Workers, Environment.ProcessorCount)) }, c => {
            if (!idle.TryTake(out var own) || own.Checks == Renewed) {
                own = (new Session { Kept = 1 }, 0);
                own.Session.Check(needed);
            }
            try {
                Try(c, own.Session, needed, at, home, product.Name);
            } catch (Refusal r) when (r.Code == FromPuck.Code) {
                // That session stopped halfway, so the next mistake gets another.
                (c.How, c.Untold) = (End.Refused, r.Text[(r.Text.IndexOf('\n') + 1)..].Split('\n')[0]);
                return;
            }
            if (c.With is not null) Machine(c);
            if (c.How == End.Unnoticed) Show(c, home);
            // Its blocks hold on to the whole module with the mistake.
            (c.With, c.Reached) = (null, []);
            idle.Add((own.Session, own.Checks + 1));
        });

        foreach (var c in cases.Where(c => c.Untold is not null)) {
            var (line, column) = at.Position(c.Mistake.At.Start);
            log($"{at.Shown}:{line}:{column}: the checker takes {c.Mistake.Said} in `{c.Name}` no more and says nothing of it: {c.Untold}");
        }
        var told = cases.Where(c => c.How == End.Unnoticed).GroupBy(c => (c.Function.Id, c.Place)).Select(g => g.First()).ToList();
        foreach (var function in told.GroupBy(c => c.Function.Id)) {
            foreach (var c in all ? function : function.Take(Told)) {
                var text = new System.Text.StringBuilder();
                var (line, column) = at.Position(c.Mistake.At.Start);
                text.Append(CultureInfo.InvariantCulture, $"{at.Shown}:{line}:{column}: nobody notices {c.Mistake.Said} in `{c.Name}`");
                Excerpt.Show(text, at, c.Mistake.At);
                text.Append("\n  shown by: ").Append(c.Shown);
                log(text.ToString());
            }
            if (!all && function.Count() > Told) log($"  and {function.Count() - Told} more places in `{function.First().Name}`, which --all tells");
        }
        foreach (var c in all ? cases.Where(c => c.How is End.Undecided or End.Passed) : []) {
            var (line, column) = at.Position(c.Mistake.At.Start);
            log($"{at.Shown}:{line}:{column}: {c.Mistake.Said} in `{c.Name}` {(c.How == End.Passed ? $"shows only for inputs that each `property` passes over, such as {c.Shown}" : c.Hidden ? "is not noticed, and no input can be drawn to show it" : "shows no difference on any input tried")}");
        }
        // What a constant asks is reached with it, even if no mistake there changes the constant.
        var named = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new Queue<Syntax>(functions.Where(f => f.Kind == SyntaxKind.Constant));
        while (waiting.TryDequeue(out var of)) {
            foreach (var name in Reach.Names(of).Where(named.Add).ToList()) {
                foreach (var f in functions.Where(f => f.Kind == SyntaxKind.Function && f.TextOf(f.Declared!.Value) == name)) waiting.Enqueue(f);
            }
        }
        var unreached = cases.Where(c => c.How != End.Refused && c.Function.Kind == SyntaxKind.Function && !named.Contains(c.Name)).GroupBy(c => c.Function.Id).Where(g => g.All(c => c.How == End.Unreached)).Select(g => $"`{g.First().Name}`").ToList();
        if (unreached.Count > 0) log($"no `property` and no `example` reaches {string.Join(", ", unreached)}");
        int Count(End how) => cases.Count(c => c.How == how);
        string In(SyntaxKind kind, string name) => functions.Count(f => f.Kind == kind) is var n && kind == SyntaxKind.Constant && n == 0 ? "" : $"{(kind == SyntaxKind.Constant ? " and " : "")}{n} {name}{(n == 1 ? "" : "s")}";
        string Some(int n, string one, string many) => n == 0 ? "" : $", {n} {(n == 1 ? one : many)}";
        log($"planted {cases.Count} {(cases.Count == 1 ? "mistake" : "mistakes")} in {In(SyntaxKind.Function, "function")}{In(SyntaxKind.Constant, "constant")} of {product.Name}: {Count(End.Noticed)} noticed, {Count(End.Unnoticed)} not"
            + Some(Count(End.Refused), "refused by the checker", "refused by the checker") + Some(Count(End.Same), "leaves the code as it was", "leave the code as it was")
            + Some(Count(End.Passed), "shows only for inputs that each `property` passes over", "show only for inputs that each `property` passes over")
            + Some(cases.Count(c => c.How == End.Undecided && !c.Hidden), "shows no difference on any input tried", "show no difference on any input tried")
            + Some(cases.Count(c => c.How == End.Undecided && c.Hidden), "is not noticed and cannot be shown", "are not noticed and cannot be shown") + Some(Count(End.Unreached), "is not reached", "are not reached")
            + $" ({clock.Elapsed.TotalSeconds:0.0} s)");
        return told.Count;
    }

    /// <summary>The source of a module and of all it imports.</summary>
    static List<Source> Needed(IReadOnlyList<Source> sources, Source at) => [.. Needed(sources, null, at)];

    /// <summary>The sources of the modules that <paramref name="takes"/> picks by their names, and of all that these import.</summary>
    internal static Source[] Needed(IReadOnlyList<Source> sources, Func<string, bool>? takes, params Source[] at) {
        var modules = sources.Select(s => (Source: s, Root: Front.Parse(s, new Diagnostics()).Root)).SelectMany(t => t.Root.All(SyntaxKind.Module).Select(m => (t.Source, Module: m, Name: m.Declared is { } n ? m.TextOf(n) : ""))).ToList();
        var needed = new List<Source>();
        var waiting = new Queue<Source>([.. at, .. modules.Where(m => takes?.Invoke(m.Name) == true).Select(m => m.Source)]);
        while (waiting.TryDequeue(out var s)) {
            if (needed.Contains(s)) continue;
            needed.Add(s);
            var imports = modules.Where(m => m.Source == s).SelectMany(m => Checker.ImportsOf(m.Module)).Select(i => i.Name).Append(Checker.ViewsIn).Append(Hashing.In).ToHashSet(StringComparer.Ordinal);
            foreach (var m in modules.Where(m => imports.Contains(m.Name))) waiting.Enqueue(m.Source);
        }
        return [.. needed];
    }

    /// <summary>Checks the module with a mistake, and has the interpreter try the blocks it reaches on a few cases. What is still open keeps its code.</summary>
    static void Try(Case c, Session session, List<Source> sources, Source at, Made home, string name) {
        var wrong = new Source(at.Path, at.Text[..c.Mistake.At.Start] + c.Mistake.Now + at.Text[c.Mistake.At.End..]);
        var made = session.Check([.. sources.Select(s => s == at ? wrong : s)]);
        if (made.Diagnostics.Count > 0 || !made.Modules.TryGetValue(name, out var product) || product.Tests is null) {
            c.How = End.Refused;
            return;
        }
        var with = new Made(made, name);
        if (!home.Differs(with)) {
            c.How = End.Same;
            return;
        }
        // The blocks of the function itself come first, and of all blocks the sentences before the examples.
        c.Reached = [.. with.Blocks.Where(b => home.Bodies.GetValueOrDefault(b.Name) != with.Bodies[b.Name]).OrderBy(b => Written(b.Name) != c.Name).ThenBy(b => b.Name.EndsWith(FunctionSymbol.Example, StringComparison.Ordinal))];
        if (c.Reached.Count == 0) {
            c.How = End.Unreached;
            return;
        }
        foreach (var b in c.Reached) {
            var code = with.Linked(b.Name);
            var block = Trials.Block(code, b.Name, [.. b.Parameters]);
            var runner = new Trials.Runner(code, block.Name, block.Takes) { Most = FirstSteps };
            for (var n = 0; n < Math.Min(First, block.Drawn); n++) {
                if (runner.Fails(block.Input(n)) is null) continue;
                if (runner.Exceeded) break;
                c.How = End.Noticed;
                return;
            }
        }
        c.With = with;
    }

    /// <summary>Tries the blocks that a mistake reaches as machine code, on every input that `check` would try.</summary>
    static void Machine(Case c) {
        var code = c.With!.Linked([.. c.Reached.Select(b => b.Name)]);
        var ended = MachineTrials.Try([.. c.Reached.Select(b => (code, Trials.Block(c.With.Linked(b.Name), b.Name, [.. b.Parameters])))], Silence, true);
        c.How = ended.All(e => e.How == MachineTrials.Ending.Held) ? End.Unnoticed : End.Noticed;
    }

    // ---- an input that shows the difference

    /// <summary>
    /// Finds an input for which the function answers otherwise with the mistake than without. A private function without a block of its own is
    /// asked through those that call it, since nobody else can.
    /// </summary>
    static void Show(Case c, Made home) {
        c.How = End.Undecided;
        var with = c.With!;
        var own = home.Blocks.Select(b => Written(b.Name)).ToHashSet(StringComparer.Ordinal);
        bool Asked(InterfaceExport f) => home.IsExported(f.Name) || own.Contains(f.Name.Split(Function.Made)[0]);
        var written = home.WrittenFunctions.ToList();
        var changed = written.Where(f => with.Bodies.TryGetValue(f.Name, out var now) && now != home.Bodies.GetValueOrDefault(f.Name) && Asked(f)).OrderBy(f => Written(f.Name) != c.Name).ToList();
        if (changed.Any(f => Written(f.Name) == c.Name)) changed.RemoveAll(f => Written(f.Name) != c.Name);
        var (hidden, compared) = (false, false);
        foreach (var f in changed) {
            if (!Pair.Runs(f)) {
                hidden = true;
                continue;
            }
            compared = true;
            var pair = new Pair(f, home, with);
            var sentences = home.Sentences(f);
            BigInteger[][]? input = null;
            bool Shows(BigInteger[][] now) => pair.Differs(now) && !sentences.PassOver(now);
            // What the blocks ask comes first: an input that they ask and whose other answer they do not notice says the most.
            var asks = home.Asked(f);
            for (var at = 0; at < asks.Count && input is null; at++) {
                if (pair.First(at, asks.Count, n => asks[(int)n]) is not { } found) break;
                at = (int)found;
                if (Shows(asks[at])) input = asks[at];
            }
            // An input that differs only in what nobody can read, or that is passed over, is looked past, but not for ever.
            var (passed, unread) = (0, 0);
            for (long at = 0; at < pair.Count && input is null && passed + unread < Passed; at++) {
                if (pair.First(at, pair.Count, pair.Nth) is not { } found) break;
                at = found;
                var one = pair.Nth(at);
                if (!pair.Differs(one)) {
                    unread++;
                } else if (sentences.PassOver(one)) {
                    (passed, c.Shown) = (passed + 1, c.Shown ?? pair.Asked(one));
                } else {
                    input = one;
                }
            }
            if (input is null) {
                if (passed == 0) continue;
                c.How = End.Passed;
                return;
            }
            c.Shown = pair.Said(pair.Smaller(input, Shows));
            c.How = End.Unnoticed;
            return;
        }
        c.Hidden = hidden && !compared;
    }

    /// <summary>A function beside itself with the mistake: both get the same input, each with memory of its own for what it may write.</summary>
    internal sealed class Pair {
        const string Beside = "planted", Name = "differs";
        readonly InterfaceExport f;
        readonly IReadOnlyList<string> names;
        readonly List<Ty> takes;
        /// <summary>The parameters through which the function may write, and the first item of each parameter in an input.</summary>
        readonly List<int> writes;
        readonly int[] items;
        readonly Module both;
        readonly Trials.Runner runner;
        readonly Arguments all, gives;
        readonly MachineTrials.Block drawn;

        static bool Writes(Ty t) => t is Ty.Ref or Ty.View { Writes: true };

        /// <summary>Whether inputs for a function can be drawn and its answers compared.</summary>
        public static bool Runs(InterfaceExport f) => f.Parameters.Count > 0 && f.Parameters.All(Edges.Draws)
            && (f.Result == Ty.None ? f.Parameters.Any(Writes) : f.Result is not Ty.Ref && Edges.Draws(Held(f.Result)));

        /// <summary>The view that an optional one holds, whose registers say by the length that it is not there; else the type itself.</summary>
        static Ty Held(Ty t) => t is Ty.Maybe { Of: Ty.View v } ? v : t;

        public Pair(InterfaceExport f, Made home, Made with) {
            this.f = f;
            names = home.ParamNames(f);
            takes = [.. f.Parameters];
            writes = [.. Enumerable.Range(0, takes.Count).Where(i => Writes(takes[i]))];
            items = [.. Enumerable.Range(0, takes.Count + 1).Select(i => new Arguments(takes.Take(i)).Items.Count)];
            List<Ty> twice = [.. takes, .. writes.Select(i => takes[i])];
            (all, gives) = (new(twice), new(f.Result == Ty.None ? [] : [Held(f.Result)]));
            both = Linker.Merge([home.Linked(f.Name), with.Linked(f.Name) with { Name = Beside }]);
            runner = new Trials.Runner(both, f.Name, takes);
            // What is written stays so from one input to the next, and then only inputs that are laid out anew will do.
            drawn = Trials.Block(both, f.Name, takes, Compared, writes.Count == 0);
            Count = drawn.Whole ? (long)drawn.All! : (long)Rounds * drawn.Drawn;
            both = both with { Functions = both.Functions.Append(Difference()).ToArray() };
            drawn = drawn with { Name = Name, Takes = twice };
        }

        /// <summary>How many inputs the two are held against each other on, and each of them.</summary>
        public long Count { get; }
        /// <summary>How many of them the machine code tries at once.</summary>
        public long Batch => Math.Max(1, Math.Min(Compared, MostBytes / all.Size));
        public BigInteger[][] Nth(long n) => drawn.Whole ? Edges.Nth(drawn.Parts, n) : drawn.Input((int)n);
        public BigInteger[][] Smaller(BigInteger[][] input, Func<BigInteger[][], bool> shows) => runner.Smaller(drawn.Parts, input, shows);

        /// <summary>Whether the machine code came to an end on the inputs of the last <see cref="First"/>. A null from there says nothing of code that no process runs or that did not end.</summary>
        public bool Ended { get; private set; }
        /// <summary>Whether both stopped on the last input that the interpreter tried, so that there was no answer to compare.</summary>
        public bool Stopped { get; private set; }

        /// <summary>The first place from <paramref name="from"/> on for whose input the machine code of the two differs, or null.</summary>
        public long? First(long from, long end, Func<long, BigInteger[][]> input) {
            Ended = true;
            // All at once where nothing has differed yet: the inputs then need not be sent.
            if (from == 0 && drawn.Whole && end == Count) {
                var how = MachineTrials.Try([(both, drawn)], Silence)[0];
                Ended = how.How is not (MachineTrials.Ending.NotRun or MachineTrials.Ending.Endless);
                return how.How is not (MachineTrials.Ending.Failed or MachineTrials.Ending.Stopped) || how.At < 0 ? null : how.Whole ? how.At : Place(drawn.Input((int)how.At));
            }
            for (; from < end; from += Batch) {
                var start = from;
                var how = MachineTrials.Try([(both, drawn with { Whole = false, Drawn = (int)Math.Min(Batch, end - start), Input = n => Twice(input(start + n)) })], Silence)[0];
                Ended &= how.How is not (MachineTrials.Ending.NotRun or MachineTrials.Ending.Endless);
                if (how.How is MachineTrials.Ending.Failed or MachineTrials.Ending.Stopped && how.At >= 0) return start + how.At;
            }
            return null;
        }

        /// <summary>The place of an input among all of them.</summary>
        long Place(BigInteger[][] input) => (long)drawn.Parts.Cast<Edges.Number>().Zip(input).Aggregate(BigInteger.Zero, (n, x) => n * x.First.Size + (x.First.Closed ? x.First.Known.ToList().IndexOf(x.Second[0]) : x.Second[0] - x.First.Domain.Low));

        BigInteger[][] Twice(BigInteger[][] input) => [.. input, .. writes.SelectMany(i => input[items[i]..items[i + 1]])];

        // ---- what they answer

        /// <summary>What a call gave and what it left in what it may write, or nothing where it stopped.</summary>
        sealed record Answer(bool Stops, BigInteger[][] Gives, BigInteger[][] Left);

        Answer Of(bool mistaken, BigInteger[][] input) {
            try {
                var given = runner.Call(mistaken ? $"{Beside}.{f.Name}" : f.Name, input, false);
                // Of a view that is longer than those drawn, where it lies and its length.
                if (f.Result is Ty.Maybe { Of: Ty.View } && given[1][0] == ulong.MaxValue) given = [];
                return new(false, given.Length == 0 ? [] : gives.Read(given, runner.Peek) ?? given, writes.Count == 0 ? [] : runner.Left());
            } catch (Exception e) when (e is Refusal or InvalidOperationException or ArithmeticException or ArgumentException or IndexOutOfRangeException) {
                return new(true, [], []);
            }
        }

        static bool Same(BigInteger[][] a, BigInteger[][] b) => a.Length == b.Length && a.Zip(b).All(x => x.First.AsSpan().SequenceEqual(x.Second));

        /// <summary>Whether the interpreter finds that they differ, in what a program can read.</summary>
        public bool Differs(BigInteger[][] input) {
            var (one, two) = (Of(false, input), Of(true, input));
            Stopped = one.Stops && two.Stops;
            return one.Stops != two.Stops || !Same(one.Gives, two.Gives) || !Same(one.Left, two.Left);
        }

        /// <summary>The call with an input, as the language writes it.</summary>
        public string Asked(BigInteger[][] input) => $"`{Written(f.Name)}({Edges.Said(names.Zip(f.Parameters), input)})`";

        /// <summary>The call with an input that shows the difference, and that difference.</summary>
        public string Said(BigInteger[][] input) {
            const int Long = 200;
            var version = f.Name.Contains(Function.Made, StringComparison.Ordinal) ? $" as `{f.Name[(f.Name.IndexOf(Function.Made, StringComparison.Ordinal) + 1)..]}`" : "";
            var (one, two, asked) = (Of(false, input), Of(true, input), Asked(input) + version);
            string Whole(Answer a) => a.Stops ? "nothing: it stops" : f.Result == Ty.None ? "done" : a.Gives.Length == 0 ? "none" : Edges.Said([("it", Held(f.Result))], a.Gives)["it = ".Length..];
            string Both(string first, string second) => $"`{first}`, and with the mistake `{second}`";
            if (one.Stops || two.Stops || !Same(one.Gives, two.Gives)) {
                var (first, second) = (Whole(one), Whole(two));
                return one.Stops || two.Stops || Math.Max(first.Length, second.Length) <= Long ? $"{asked} is {Both(first, second)}" : $"{asked} gives {Part("", Held(f.Result), one.Gives, two.Gives)}";
            }
            var p = writes.First(i => !Same(one.Left[items[i]..items[i + 1]], two.Left[items[i]..items[i + 1]]));
            return $"{asked} leaves {Part(names[p], takes[p], one.Left[items[p]..items[p + 1]], two.Left[items[p]..items[p + 1]])}";

            // The first number in which two values differ, by its place.
            string Part(string name, Ty t, BigInteger[][] first, BigInteger[][] second) {
                var of = t is Ty.View { Count: null } v ? new Ty.Array(v.Element, Edges.Longest) : t;
                var (a, b) = (first.SelectMany(x => x).ToList(), second.SelectMany(x => x).ToList());
                var k = Enumerable.Range(0, a.Count).First(n => a[n] != b[n]);
                var (place, leaf) = Edges.Place(of, k);
                return $"`{name}{place}` = {Both(Edges.Said(leaf, () => a[k]), Edges.Said(leaf, () => b[k]))}";
            }
        }

        /// <summary>
        /// A function that calls the two and gives 1 where they differ: in an answer, or in the memory of what they may write. An optional answer that
        /// is not there has no value to compare. Bytes that no value has may differ too, which the interpreter then tells.
        /// </summary>
        Function Difference() {
            var (body, count) = (new List<Instr>(), 0);
            Value New(PType type) => new($"v{count++}", type);
            Value Add(Value v, Func<Value, Instr> made) {
                body.Add(made(v));
                return v;
            }
            Value[] args = [.. all.Leaves.Select(l => New(l.Type))];
            int Register(int parameter) => takes.Take(parameter).Sum(t => t.Leaves.Count());
            var own = Register(takes.Count);
            var beside = args[..own];
            var rooms = new List<(Value One, Value Two, int Bytes)>();
            foreach (var i in writes) {
                var (at, twin) = (Register(i), own + writes.TakeWhile(w => w != i).Sum(w => takes[w].Leaves.Count()));
                beside[at] = args[twin];
                rooms.Add((args[at], args[twin], takes[i] is Ty.View v ? (int)(v.Count ?? Edges.Longest) * v.Stride : new Ty.View(((Ty.Ref)takes[i]).Target, false).Stride));
            }
            Value[] Called(string name, Value[] with) {
                Value[] results = [.. f.Result.Leaves.Select(New)];
                body.Add(new Call(results, name, with));
                return results;
            }
            var (one, two) = (Called(f.Name, args[..own]), Called($"{Beside}.{f.Name}", beside));
            Value Number(Value at) => Add(New(PType.Of(Kind.U64)), v => new Conversion(v, ConvertOp.Convert, at));
            Value Bits(Arith op, Value a, Value b) => Add(New(a.Type), v => new Binary(v, op, Mode.Proved, a, b));
            Value Same(Value a, Value b) => a.Type.Kind == Kind.Ptr ? Same(Number(a), Number(b)) : !a.Type.IsVector ? Add(New(PType.Bool), v => new Compare(v, Cmp.Eq, a, b))
                : Enumerable.Range(0, a.Type.Lanes).Select(i => Same(Add(New(a.Type.Element), v => new Extract(v, a, i)), Add(New(b.Type.Element), v => new Extract(v, b, i)))).Aggregate((x, y) => Bits(Arith.And, x, y));
            var each = one.Zip(two, Same).ToList();
            if (f.Result is Ty.Maybe { Of: not Ty.View }) {
                // Alike where both are none.
                var none = Add(New(PType.Bool), v => new Pir.Unary(v, UnaryOp.Not, one[^1]));
                each = [each[^1], Bits(Arith.Or, none, each.SkipLast(1).Aggregate((x, y) => Bits(Arith.And, x, y)))];
            }
            var four = PType.Vec(Kind.U64, 4);
            foreach (var (first, second, bytes) in rooms) {
                Value Load(Value from, int at) => Add(New(four), v => new Load(v, from, at));
                var apart = Enumerable.Range(0, (bytes + 31) / 32).Select(k => Bits(Arith.Xor, Load(first, 32 * k), Load(second, 32 * k))).Aggregate((x, y) => Bits(Arith.Or, x, y));
                each.Add(Same(apart, Add(New(four), v => new Const(v, new UInt128[4]))));
            }
            var same = each.Aggregate((x, y) => Bits(Arith.And, x, y));
            var (zero, line) = (Add(New(PType.U32), v => new Const(v, new UInt128[] { 0 })), Add(New(PType.U32), v => new Const(v, new UInt128[] { 1 })));
            var gives = Add(New(PType.U32), v => new Pir.Select(v, same, zero, line));
            body.Add(new Return(new[] { gives }));
            Value[] takesAll = [.. args, new Value("report", PType.Ptr)];
            // Code of a node calls what a tick may not.
            var effect = both.Functions.Where(g => g.Name == f.Name || g.Name == $"{Beside}.{f.Name}").Aggregate(Effect.Sim, (e, g) => e | g.Effect);
            return new Function(Name, new Pir.Binding?[takesAll.Length], new[] { PType.U32 }, new Pir.Binding?[1], effect, Stage.None, null, new Region(takesAll, body.ToArray()), Seq<int>.Empty);
        }
    }
}
