using System.Collections.Concurrent;
using System.Numerics;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// `puckc both --run`: compiles the functions as the checker in Puck gives them, with those of C# where it gives none, and says of each that is other
/// than in C# what running it shows. State, `tick` and what else has no name for the checker in Puck stay those of C#.
/// </summary>
static partial class Both {
    /// <summary>Whether <see cref="Lowering.Lower"/> takes what the checker in Puck gives. It is set before anything is compiled.</summary>
    public static bool Mixes { get; set; }

    /// <summary>The functions of modules with the numbers of a world that are those of C# on trial, with the reason. It is filled while <see cref="Mixes"/> is set.</summary>
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Unmixed = new(StringComparer.Ordinal);

    /// <summary>How a line begins with which a world on trial says that it plays code of C#.</summary>
    internal const string OfNumbers = "not run, since C# makes the code of";

    /// <summary>The variable that names a script, as <c>Module.function</c>, whose steps do nothing in a world that is played to see whether it notices.</summary>
    internal const string IdlesBy = "PUCK_BOTH_IDLES";
    internal static string? Idles { get; } = Environment.GetEnvironmentVariable(IdlesBy) is { Length: > 0 } name ? name : null;
    /// <summary>The module <paramref name="m"/> with the script of <see cref="Idles"/> doing nothing, if it has that.</summary>
    internal static Module Idled(Module m) => Idles is { } idle && idle.StartsWith($"{m.Name}.", StringComparison.Ordinal) ? Wrong(m, idle[(m.Name.Length + 1)..]) : m;

    /// <summary>The name of the function in which a block or a function that begins the counts of a recursion was written, which has to come from the same checker.</summary>
    static string Whole(string function) => new[] { "'block", Cycle.Suffix }.Select(s => function.IndexOf(s, StringComparison.Ordinal)).Where(at => at > 0).DefaultIfEmpty(function.Length).Min() is var at ? function[..at] : function;

    /// <summary>
    /// The module <paramref name="made"/> of C# with the functions of the checker in Puck in the place of its own, before any pass. Types, exports, the state and what a function
    /// does as a whole (its effect, how deep it calls itself) stay those of C# where the checker in Puck does not take the whole module, since it does not know them there.
    /// </summary>
    /// <param name="others">The modules that this one reaches.</param>
    /// <param name="left">Is told of each function that the checker in Puck gives and that does not fit into the module, with the reason.</param>
    /// <param name="bad">Is told of each that is no valid PIR, with the fault.</param>
    /// <param name="lacks">Is told of each function of C# that the checker in Puck does not give, with the reason.</param>
    internal static Module Mixed(Tree tree, DeclaredInterface? declared, bool tests, Module made, IEnumerable<ModuleProduct> others, Action<string, string>? left = null, Action<string, string>? bad = null, Action<string, string>? lacks = null, Seq<Seq<UInt128>>? given = null, LayoutDescriptor? before = null) {
        // Of a file with several modules it looks at one, and is given a tree with that alone.
        using var alone = tree.Root.All(SyntaxKind.Module).Count() > 1 ? Only(tree.Source, made.Name) : null;
        tree = alone ?? tree;
        var all = others.Where(o => o.Name != made.Name).DistinctBy(o => o.Name).ToDictionary(o => o.Name, StringComparer.Ordinal);
        string Lend(string[] names) => Bodies.Lent(names, other => all.GetValueOrDefault(other) is { Travels: true } p ? p.Pir : null);
        var asked = tests ? Front.Asked.Tests : Front.Asked.None;
        var r = Front.Checked(tree, [.. all.Values.Select(o => o.Interface)], Lend, asked: asked, interfaces: declared is null ? [] : [declared], given: given, before: before);
        if (r.Pir.Length == 0 && given is not null) {
            r = Front.Checked(tree, [.. all.Values.Select(o => o.Interface)], Lend, asked: asked | Front.Asked.Unfolded, interfaces: declared is null ? [] : [declared], given: given, before: before);
        }
        var (text, reason, stops, marks) = (r.Pir, r.Why, r.Stops, r.Marks);
        // What runs in place of a function that the checker in Puck does not give is that of C#, and shows nothing of Puck.
        void Lacks(HashSet<string> has) {
            var whys = stops.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Where(l => l[0].Length > 0).DistinctBy(l => l[0]).ToDictionary(l => l[0], l => l[2], StringComparer.Ordinal);
            foreach (var f in made.Functions.Select(f => Whole(f.Name)).Distinct().Where(f => !has.Contains(f))) lacks?.Invoke(f, whys.GetValueOrDefault(f) ?? reason ?? "Puck does not make it");
        }
        if (text.Length == 0) {
            Lacks([]);
            return made;
        }
        // A test that stopped changes nothing for the functions.
        var isWhole = reason is null || stops.Split('\n', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } stopped && stopped.All(l => IsTest(l.Split('\t')[0]));
        var (puck, wrong) = Valid(text, marks, isWhole, name => made.Functions.FirstOrDefault(f => f.Name == name), name => made.Tables.Any(t => t.Name == name));
        foreach (var (f, fault) in wrong) bad?.Invoke(f, fault);
        var ours = puck.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var functions = made.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var (tables, externals) = (made.Tables.ToDictionary(t => t.Name, StringComparer.Ordinal), made.Externals.ToDictionary(e => e.Name, StringComparer.Ordinal));
        var (moreTables, moreExternals) = (puck.Tables.ToDictionary(t => t.Name, StringComparer.Ordinal), puck.Externals.ToDictionary(e => e.Name, StringComparer.Ordinal));
        Lacks([.. ours.Keys.Select(Whole)]);
        foreach (var whole in puck.Functions.GroupBy(f => Whole(f.Name))) {
            if (whole.Any(f => wrong.ContainsKey(f.Name))) continue;
            var takes = whole.SelectMany(f => f.Takes).OfType<Behaviour>().Select(t => t.Name).ToArray();
            // A block that only one of the two makes, since the other put it into its function, is nobody else's.
            if (whole.Select(f => Unlike(f, takes)).FirstOrDefault(w => w is not null) is { } why) {
                left?.Invoke(whole.Key, why);
                continue;
            }
            foreach (var f in whole) {
                functions[f.Name] = isWhole ? f : functions.TryGetValue(f.Name, out var his) ? f with { Effect = his.Effect, Inbound = his.Inbound, Depth = his.Depth, Counted = his.Counted, Calls = his.Calls }
                    : f with { Effect = functions.GetValueOrDefault(whole.Key)?.Effect ?? f.Effect };
                foreach (var name in Bodies.Uses(f)) {
                    if (moreTables.TryGetValue(name, out var table)) tables.TryAdd(name, table);
                    if (moreExternals.TryGetValue(name, out var external)) externals.TryAdd(name, external);
                }
            }
        }
        string[] order = [.. made.Functions.Select(f => f.Name)];
        var mixed = made with { Functions = [.. order.Select(n => functions[n]), .. functions.Where(f => !order.Contains(f.Key)).Select(f => f.Value)], Tables = [.. tables.Values], Externals = [.. externals.Values] };
        return Idled(mixed);

        // Why a function cannot stand in the module of C#, or null.
        string? Unlike(Function f, string[] takes) {
            // What a block takes from around it is between it and its function.
            if (!f.Name.Contains("'block", StringComparison.Ordinal)) {
                // Tests of other modules begin a state by this function. In C# they do it themselves.
                if (!functions.TryGetValue(f.Name, out var his)) return f.Name == "state'begun" ? null : "C# does not make it";
                if (!f.Params.Select(p => p.Type).SequenceEqual(his.Params.Select(p => p.Type)) || !f.Results.SequenceEqual(his.Results)) return "it takes or gives other registers";
            }
            foreach (var name in Bodies.Uses(f).Except(takes)) {
                if (moreTables.TryGetValue(name, out var table) && tables.TryGetValue(name, out var other) && table != other) return $"the table `{name}` has other numbers";
                if (moreExternals.TryGetValue(name, out var external) && externals.TryGetValue(name, out var outside) && external with { Effect = outside.Effect } != outside) return $"it calls `{name}` in another way";
                if (!moreTables.ContainsKey(name) && !moreExternals.ContainsKey(name) && !tables.ContainsKey(name) && !externals.ContainsKey(name) && !ours.ContainsKey(name) && !functions.ContainsKey(name) && !made.Cells.Contains(name)) return $"it uses `{name}`, which is in neither module";
            }
            return null;
        }
    }

    /// <summary>What is known of a function whose code is other than in C#, from the best on.</summary>
    enum Judged { Code, Inputs, Tests, Compiler, Unreached, Wrong }

    /// <summary>The steps of the interpreter for one test, and the inputs that it draws, to see which functions the test calls.</summary>
    const long MostSteps = 400_000;
    const int MostDrawn = 40;
    /// <summary>The functions that are judged side by side: each takes up to a gigabyte.</summary>
    const int Together = 4;

    /// <summary>
    /// Compiles the modules that `puckc both` compares with the functions of the checker in Puck, runs their tests, and says of each function that is other than in C#
    /// whether it is the same machine code, gives the same for the same inputs, is only called by tests, or by none.
    /// </summary>
    public static bool Run(string home, IReadOnlyList<string> asked, Answers reference, Action<string> say) {
        if (Checked(home, asked, reference, say, alone: true) is not { } programs) return false;
        var kept = Kept(home);
        var good = true;
        // Each file that no program of the checkout has, such as a case, is one of its own.
        var files = Readable(home, Alone(home, Paths(home, asked)), say);
        var each = files.Select(f => Files.Find([f]).Select(x => Files.Read(home, x)).ToArray()).ToArray();
        reference.Share(each);
        var alone = files.AsParallel().AsOrdered().Select((file, i) => {
            var sources = each[i];
            var source = sources.First(s => s.Path == Path.GetRelativePath(home, file).Replace('\\', '/'));
            using var tree = Front.Parse(source, new Diagnostics());
            return (File: file, HasWorld: tree.Root.All(SyntaxKind.World).Any(), Program: new Compared(sources, reference.Check(sources, source), [.. tree.Root.All(SyntaxKind.Module).Select(m => m.Name(1)!)]));
        }).ToArray();
        foreach (var one in alone.Where(p => !p.Program.Made.Succeeded)) say($"not run, since C# refuses it: {string.Join(", ", one.Program.Ours)}");
        programs.AddRange(alone.Select(p => p.Program).Where(p => p.Made.Succeeded));
        var all = new List<(string Function, bool Test, Judged How, string Said)>();
        // Each script that takes a struct or none, with the file or the folder whose worlds may run it.
        var scripts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in programs) {
            string[] names = [.. p.Ours.Order(StringComparer.Ordinal)];
            var (left, bad, lacking) = (new ConcurrentBag<string>(), new ConcurrentBag<string>(), new ConcurrentBag<string>());
            var plain = names.AsParallel().AsOrdered().Select(name => {
                var original = p.Made.Of(name);
                return new Planting.Made(p.Made.Product, name, Lowering.Passed(original.All, new Stages()));
            }).ToArray();

            // Link each caller to the functions its imports supplied. A test may need versions absent from the module alone.
            var products = new Dictionary<string, ModuleProduct>(StringComparer.Ordinal);
            Module Mix(string name, Module made, bool tests, Action<string, string>? stays = null, Action<string, string>? lacks = null) {
                var m = p.All[name];
                using var tree = Front.Parse(m.Source!, new Diagnostics());
                var declared = m.Implements is { } face ? p.Made.Interfaces[face] : null;
                return Mixed(tree, declared, tests, made, products.Values, stays, (f, fault) => bad.Add(NoPir(name, f, fault)), lacks, before: p.Made.Before(name));
            }
            ModuleProduct Make(string name) {
                if (products.TryGetValue(name, out var known)) return known;
                var m = p.All[name];
                var original = p.Made.Of(name);
                foreach (var other in m.Imports.Where(p.All.ContainsKey)) Make(other);
                var pir = Lowering.Passed(Mix(name, original.Main, tests: false), new Stages());
                return products[name] = m with { Pir = pir, Bodies = Bodies.Of(pir, e => Builder.BodyOf(e, products)) };
            }
            foreach (var name in p.All.Keys) Make(name);
            var mixed = p.Made.Product with { Modules = products };
            var with = names.AsParallel().AsOrdered().Select(name => {
                var original = p.Made.Of(name);
                var pir = Mix(name, original.All, original.Tests is not null, (f, why) => left.Add($"{name}.{f}: {why}"), (f, why) => lacking.Add($"{name}.{f}: {why}"));
                return new Planting.Made(mixed, name, Lowering.Passed(pir, new Stages()));
            }).ToArray();
            good &= bad.IsEmpty;
            foreach (var line in bad.Order(StringComparer.Ordinal)) say(line);
            // Puck gives another function here, and nobody has run it.
            good &= left.IsEmpty;
            foreach (var line in left.Order(StringComparer.Ordinal)) say($"NOT RUN, since it does not fit into the module of C#: {line}");
            foreach (var line in lacking.Order(StringComparer.Ordinal)) say($"not run, since the checker in Puck does not give it: {line}");
            foreach (var wrong in Trials.Failures(mixed, with)) {
                good = false;
                say($"FAILS with the code of the checker in Puck: {wrong}");
            }

            // Which functions each test calls, as the interpreter sees it.
            var called = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
            Parallel.ForEach(with.SelectMany(w => w.Blocks.Select(b => (w, b))), x => {
                var code = x.w.Linked(x.b.Name);
                var block = Trials.Block(code, x.b.Name, [.. x.b.Parameters]);
                var runner = new Trials.Runner(code, block.Name, block.Takes, _ => true, (f, _) => called.TryAdd(code.Functions.First(g => g.Name == f).Name.Contains('.') ? f : $"{x.w.Pir.Name}.{f}", true)) { Most = MostSteps };
                for (var n = 0; n < Math.Min(MostDrawn, block.Drawn) && runner.Spent < MostSteps; n++) runner.Fails(block.Input(n));
            });

            foreach (var name in names) {
                var source = p.All[name].Source!;
                using var tree = Front.Parse(source, new Diagnostics());
                var module = tree.Root.All(SyntaxKind.Module).First(m => m.Name(1) == name);
                foreach (var s in module.All(SyntaxKind.Script))
                    scripts[$"{name}.{s.Titled}"] = alone.FirstOrDefault(a => a.Program == p).File ?? Path.GetDirectoryName(source.File!)!;
            }
            var judged = new ConcurrentBag<(string Function, bool Test, Judged How, string Said)>();
            Parallel.ForEach(plain.Zip(with).SelectMany(m => Others(m.First, m.Second).Select(f => (m.First, m.Second, f))), new() { MaxDegreeOfParallelism = Together }, x => {
                var (one, two, f) = x;
                var name = $"{one.Pir.Name}.{f}";
                var symbol = one.Signature(f);
                var (how, said) = Judge(one, two, f, symbol, called.Keys);
                judged.Add((name, IsTest(f), how, said));
            });
            var rows = judged.ToArray();
            var file = alone.FirstOrDefault(a => a.Program == p).File;
            if (Cases.Run(file, new Session()) is { } earlier) {
                foreach (var (one, two) in plain.Zip(with).Where(m => rows.Any(r => r.Function == $"{m.First.Pir.Name}.{Migration}") && earlier.Modules.ContainsKey(m.First.Pir.Name))) {
                    var name = one.Pir.Name;
                    var (how, said) = Migrates(earlier, p.All[name].State, one, two);
                    rows = [.. rows.Where(r => r.Function != $"{name}.{Migration}"), ($"{name}.{Migration}", false, how, said)];
                    if (how != Judged.Wrong) say($"both `migrate`s of {name} make the same of {said}");
                }
            }
            // Only the default is the whole compiler.
            if (asked.Count == 0) {
                var (same, ran) = Itself(home, reference.Folder, rows.Where(r => !r.Test).Select(r => r.Function), say);
                good &= same;
                if (same) rows = [.. rows.Select(r => (r.How is Judged.Unreached || !r.Test && r.How is Judged.Tests) && ran.Contains(r.Function) ? r with { How = Judged.Compiler } : r)];
            }
            all.AddRange(rows);
        }
        foreach (var r in all.Where(r => r.How == Judged.Wrong).OrderBy(r => r.Function, StringComparer.Ordinal)) {
            good = false;
            say($"DIFFERS {r.Function}: {r.Said}");
        }
        foreach (var test in (bool[])[false, true]) {
            var some = all.Where(r => r.Test == test).OrderBy(r => r.Function, StringComparer.Ordinal).ToArray();
            say($"{some.Length} {(test ? "tests" : "functions")} are other than in C# after the first pass:");
            foreach (var (how, what) in new[] {
                (Judged.Code, "are the same machine code in the end"), (Judged.Inputs, "give the same for the same inputs"),
                (Judged.Tests, test ? "pass, and fail where C# has them fail" : "are only called by tests, and take or give what cannot be drawn"), (Judged.Compiler, "run in the compiler, which does the same with them"), (Judged.Unreached, test ? "were not judged" : "are not known to run anywhere"), (Judged.Wrong, "do something else"),
            }) {
                var these = some.Where(r => r.How == how).ToArray();
                if (these.Length > 0) say($"  {these.Length} {what}: {string.Join(", ", these.Select(r => $"{r.Function}{(kept.Contains(r.Function) ? "*" : "")}{(r.Said.Length > 0 && how != Judged.Wrong ? $" ({r.Said})" : "")}"))}");
            }
        }
        // No input can be drawn for the steps of a script. What no test calls has to show in a world.
        var silent = all.Where(r => r.How == Judged.Unreached && scripts.ContainsKey(r.Function)).Select(r => r.Function).Order(StringComparer.Ordinal).ToArray();
        var worlds = alone.Where(a => a.HasWorld).Select(a => a.File).ToHashSet(StringComparer.Ordinal);
        bool Plays(string f) => worlds.Contains(scripts[f]) || Lies(scripts[f], Path.Combine(home, "worlds"));
        string[] unseen = [.. silent.Where(f => !Plays(f)), .. States.Unnoticed(home, [.. silent.Where(Plays).Select(f => (f, scripts[f]))])];
        if (unseen.Length > 0) say($"{unseen.Length} scripts that no test calls and no world notices: {string.Join(", ", unseen.Order(StringComparer.Ordinal))}");
        else if (all.Any(r => scripts.ContainsKey(r.Function))) say("each script that is other than in C# is the same machine code, or called by a test, or noticed by a world");
        // The process that plays a world gets the seed on trial from this one, and by that compiles what the checker in Puck gives.
        if (Paths(home, asked).Any(path => Lies(path, Path.Combine(home, "worlds")))) good &= States.Say(home, false, say);
        return good & States.Alike(home, [.. alone.Where(p => p.HasWorld && p.Program.Made.Succeeded).Select(p => p.File)], say, reference.Folder);
    }

    /// <summary>The functions of a module whose own code the checker in Puck gives otherwise. A block and what a recursion calls count as their function.</summary>
    static IEnumerable<string> Others(Planting.Made one, Planting.Made two) {
        var known = one.Pir.Functions.ToDictionary(f => f.Name, f => Bodies.Own.Of(f).Text, StringComparer.Ordinal);
        return two.Pir.Functions.Where(f => known.GetValueOrDefault(f.Name) != Bodies.Own.Of(f).Text).Select(f => Whole(f.Name)).Distinct().Where(known.ContainsKey);
    }

    const string Migration = "migrate";
    /// <summary>The ticks of the program before, after each of which its state is handed to both.</summary>
    const int Handed = 60;

    /// <summary>Whether both <c>migrate</c>s make the same of what a module of the program before has after each of its ticks, and whether that is a state at all.</summary>
    static (Judged, string) Migrates(Compiled earlier, LayoutDescriptor after, Planting.Made one, Planting.Made two) {
        const int home = 4096, room = 4096;
        var module = earlier.Modules[one.Pir.Name];
        static byte[] Begun(LayoutDescriptor of) {
            var state = new byte[Measure.Struct(of.Root, LayoutRule.State).Size];
            of.Defaults.CopyTo(state, 0);
            return state;
        }
        // What the function makes of `last`, before which stand `first` and after which the world is, which says nothing.
        static byte[] Ran(Module code, string name, byte[]? first, byte[] last) {
            var at = Measure.Round(first?.Length ?? 0, 16);
            var world = at + Measure.Round(last.Length, 16);
            var memory = new byte[world + room];
            first?.CopyTo(memory, 0);
            last.CopyTo(memory, at);
            using var run = new Interpreter(code, memory) { MemoryBase = home };
            BigInteger[][] all = [[home + at], [home + world]];
            run.Call(name, first is null ? all : [[home], .. all]);
            Require.That(first is null || run.Memory.AsSpan(0, first.Length).SequenceEqual(first), "PIR99", "the state before is written to");
            return run.Memory[at..(at + last.Length)];
        }
        var (his, own, old) = (one.Linked(Migration), two.Linked(Migration), Begun(module.State));
        var tick = module.Pir!.Functions.Any(f => f.Name == "tick") ? earlier.Linked(module.Pir, ["tick"]) : null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var n = 0; n <= Handed; n++) {
            var (wanted, got) = (Ran(his, Migration, old, Begun(after)), Ran(own, Migration, old, Begun(after)));
            if (!wanted.AsSpan().SequenceEqual(got)) return (Judged.Wrong, $"after {n} ticks of the program before, byte {wanted.AsSpan().CommonPrefixLength(got)} of the state is another one");
            Restore.Check(after, got);
            seen.Add(Convert.ToHexString(got));
            if (tick is null) break;
            old = Ran(tick, "tick", null, old);
        }
        return (Judged.Inputs, $"{seen.Count} states");
    }

    /// <summary>What running a function both ways shows.</summary>
    static (Judged, string) Judge(Planting.Made one, Planting.Made two, string f, InterfaceExport? symbol, ICollection<string> called) {
        var isOpen = one.Pir.Functions.Any(g => Whole(g.Name) == f && g.IsOpen);
        // No processor runs a shader, but what the graphics card gets of both can be compared. What only shaders call is in the code of these.
        if (one.Pir.Functions.Where(g => Whole(g.Name) == f && g.Stage != Stage.None).Select(g => g.Name).ToArray() is { Length: > 0 } stages) {
            byte[][] Shaders(Planting.Made made) => [.. stages.Select(s => Front.Shader(Bodies.Linked(made.Pir, [s], name => made.All.Modules.GetValueOrDefault(name)?.Pir, true), s))];
            var (his, own) = (Shaders(one), Shaders(two));
            return his.Zip(own).All(x => x.First.AsSpan().SequenceEqual(x.Second)) ? (Judged.Code, "a shader") : (Judged.Unreached, $"a shader of {own.Sum(b => b.Length)} bytes, and in C# of {his.Sum(b => b.Length)}");
        }
        if (one.Pir.Functions.Any(g => Whole(g.Name) == f && g.Effect == Effect.Gpu)) return (Judged.Unreached, "of shaders");
        if (Code(one, f) is var (code, versions) && Code(two, f)?.Code == code) return (Judged.Code, isOpen ? $"{versions} versions" : "");
        if (symbol is not null && Trials.IsTestBlock(symbol.Name)) return Alike(one, two, symbol);
        if (symbol is not null && Planting.Pair.Runs(symbol)) {
            var pair = new Planting.Pair(symbol, one, two);
            var asks = one.Asked(symbol);
            var drawn = Math.Min(pair.Count, pair.Batch);
            var (tried, stopped) = (0L, 0L);
            foreach (var (count, input) in new (long, Func<long, BigInteger[][]>)[] { (asks.Count, n => asks[(int)n]), (drawn, pair.Nth) }) {
                for (long at = 0; at < count; at++) {
                    // The machine code tries all of them at once. Once it finds a difference that nobody can read, such as the address of what a function got, the interpreter goes on alone.
                    if (at == 0 && pair.First(0, count, input) is null && pair.Ended) {
                        tried += count;
                        break;
                    }
                    if (pair.Differs(input(at))) return (Judged.Wrong, pair.Said(pair.Smaller(input(at), pair.Differs)));
                    tried++;
                    if (pair.Stopped) stopped++;
                }
            }
            // Two that stop on all that they are given have answered nothing.
            if (stopped == tried) return (called.Any(IsCalled) ? Judged.Tests : Judged.Unreached, $"both stop on each of {tried} inputs");
            // Only another thread could tell a value from the same one read again.
            var (reads, more) = (Reads(one, f), Reads(two, f));
            return (Judged.Inputs, $"{drawn} drawn, {asks.Count} of tests{(stopped > 0 ? $", both stop on {stopped}" : "")}{(one.Face.Raw && more > reads ? $"; reads memory in {more} places, and in C# in {reads}" : "")}");
        }
        return called.Any(IsCalled) ? (Judged.Tests, "") : (Judged.Unreached, "");

        bool IsCalled(string c) => $"{one.Pir.Name}.{f}" is var name && (Whole(c) == name || isOpen && c.StartsWith($"{name}'", StringComparison.Ordinal));
    }

    /// <summary>
    /// The machine code of a function for both targets, with that of its blocks. A function that leaves something open has none of its own: it is that of the versions
    /// that its module asks for, with their number, or null without any. A call is only the name there, and no function's code hangs on another one's.
    /// </summary>
    static (string Code, int Versions)? Code(Planting.Made made, string f) {
        var (m, from, empty) = made.Versions;
        string Source(string name) => from.TryGetValue(name, out var source) && source != name ? Source(source) : name;
        var all = m.Functions.Where(g => !empty.Contains(g.Name) && Whole(Source(g.Name)) == f).ToArray();
        if (all.Length == 0) return null;
        return (string.Join('\n', all.SelectMany(g => new[] { Tier.Low, Tier.Upper }, (g, tier) => {
            var code = Emitter.Emit(Selector.Select(m, g, false, Mapped.Platform, tier));
            return $"{g.Name} {Convert.ToHexString(code.Code)} {string.Join(' ', code.Fixups)} {string.Join(' ', code.Constants.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => Convert.ToHexString(c.Value)))}";
        })), all.Count(g => Source(g.Name) == f));
    }

    /// <summary>The places in a function and its blocks that read memory.</summary>
    static int Reads(Planting.Made made, string f) => made.Pir.Functions.Where(g => Whole(g.Name) == f).Sum(g => Rewrite.All(g.Body).OfType<Load>().Count());

    /// <summary>
    /// Whether a test of the checker in Puck fails where that of C# does. Since both pass as the functions are, each function that the test calls is made to give something
    /// else, one after the other: a test that asks nothing would still pass. A function that only one of them calls says nothing, as where the other compares a short text in place.
    /// </summary>
    static (Judged, string) Alike(Planting.Made one, Planting.Made two, InterfaceExport test) {
        List<Ty> takes = [.. test.Parameters];
        var (first, second) = (one.Linked(test.Name), two.Linked(test.Name));
        var block = Trials.Block(first, test.Name, takes);
        var (tried, failed) = (0, 0);
        foreach (var name in first.Functions.Select(f => f.Name).Intersect(second.Functions.Select(f => f.Name)).Where(n => Whole(n) != test.Name).Prepend("")) {
            using var a = new Trials.Runner(Wrong(first, name), test.Name, takes) { Most = MostSteps };
            using var b = new Trials.Runner(Wrong(second, name), test.Name, takes) { Most = MostSteps };
            for (var n = 0; n < Math.Min(MostDrawn, block.Drawn) && a.Spent < MostSteps; n++) {
                var (wanted, got) = (a.Fails(block.Input(n)), b.Fails(block.Input(n)));
                if (a.Exceeded || b.Exceeded) break;
                tried++;
                if (wanted is not null) failed++;
                if ((wanted is null) != (got is null)) return (Judged.Wrong, $"where `{name}` gives something else, the test {(wanted is null ? "passes" : "fails")} in C# and {(got is null ? "passes" : "fails")} in Puck");
            }
        }
        return failed > 0 ? (Judged.Tests, "") : (Judged.Unreached, tried == 0 ? "takes too many steps for the interpreter" : "no wrong function fails it");
    }

    /// <summary>The module with the function <paramref name="name"/> doing something else: its first number has another last bit, or it does nothing where it gives nothing.</summary>
    static Module Wrong(Module m, string name) => name.Length == 0 ? m : m with { Functions = m.Functions.Select(f => {
        if (f.Name != name) return f;
        if (f.Results.Count == 0) return f with { Body = f.Body with { Body = new Instr[] { new Return(Array.Empty<Value>()) } } };
        if (f.Body.Body[^1] is not Return { Values: var gives } || gives[0].Type is { IsVector: true } or { IsFloat: true } or { Kind: Kind.Ptr }) return f;
        var (bit, other) = (new Value("wrong'bit", gives[0].Type), new Value("wrong'other", gives[0].Type));
        return f with { Body = f.Body with { Body = [.. f.Body.Body.SkipLast(1), new Const(bit, new UInt128[] { 1 }), new Binary(other, Arith.Xor, Mode.Wrap, gives[0], bit), new Return([other, .. gives.Skip(1)])] } };
    }).ToArray() };

    // ---- the compiler made of itself

    /// <summary>Where a compiler on trial notes which functions it runs, a byte for each of <see cref="marks"/>. The address stands in its code, so all processes have it free: 64-bit systems put nothing there by themselves.</summary>
    const long MarksAt = 0x0000_1234_0000_0000;
    const int MarksSize = 1 << 16;
    /// <summary>The variable that names the file which <see cref="Mark"/> leaves.</summary>
    internal const string MarksIn = "PUCK_BOTH_MARKS";
    /// <summary>The variable that has a process compile what the checker in Puck gives, and names the file with <see cref="marks"/>.</summary>
    internal const string MixesBy = "PUCK_BOTH_MIXES";
    /// <summary>The functions that note that they run, as <c>Module.function</c>, in the order of their bytes.</summary>
    static string[] marks = [];

    /// <summary>Makes room for the marks, and writes them into <paramref name="file"/> with the number of this process behind it when that ends.</summary>
    internal static unsafe void Mark(string file) {
        CodePages.Allocate(MarksSize, unchecked((nint)MarksAt));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => File.WriteAllBytes($"{file}.{Environment.ProcessId}", new ReadOnlySpan<byte>((void*)MarksAt, MarksSize));
    }

    /// <summary>Compiles from here on what the checker in Puck gives, with a mark in each function that <paramref name="file"/> names.</summary>
    internal static void Mix(string file) => (Mixes, marks) = (true, File.ReadAllLines(file));

    /// <summary>The whole compiler with a mark at the beginning of each function of <see cref="marks"/>.</summary>
    internal static Module Marked(Module whole) => marks.Length == 0 ? whole : whole with { Functions = whole.Functions.Select(f => {
        var at = Array.IndexOf(marks, Whole(f.Name.Contains('.') ? f.Name : $"{whole.Name}.{f.Name}"));
        // The address of a mark is a number, and only a function that may do anything makes one of that, as may only one like it call it.
        if (at < 0) return f with { Effect = Effect.Node };
        var (number, place, one) = (new Value("mark'number", PType.Of(Kind.U64)), new Value("mark'place", PType.Ptr), new Value("mark'one", PType.Of(Kind.U8)));
        return f with { Effect = Effect.Node, Body = f.Body with { Body = [new Const(number, new UInt128[] { (UInt128)MarksAt }), new Conversion(place, ConvertOp.Convert, number), new Const(one, new UInt128[] { 1 }), new Pir.Store(one, place, at), .. f.Body.Body] } };
    }).ToArray() };

    /// <summary>
    /// Makes the seed of what the checker in Puck gives of the compiler, and has that make the seed again, the ordinary way, check the compiler and what it imports, link the launcher and play the
    /// worlds. All has to come out as it does of what the checker of C# gives. Returns whether they do, and which of <paramref name="functions"/> ran for it. Each step is a process of its own, since a process of puckc has 2 GiB at most.
    /// </summary>
    static (bool Good, HashSet<string> Ran) Itself(string home, string? against, IEnumerable<string> functions, Action<string> say) {
        var folder = Directory.CreateDirectory(Path.Combine(home, "out", "both")).FullName;
        var (code, made, noted, marked) = (Path.Combine(folder, "front.code"), Path.Combine(folder, "again.code"), Path.Combine(folder, "ran"), Path.Combine(folder, "marked"));
        string[] all = [.. functions.Order(StringComparer.Ordinal)];
        var (good, ran) = (true, new HashSet<string>(StringComparer.Ordinal));
        string[] comparison = against is null ? ["both"] : ["both", "--against", against];
        var wanted = Said(Started(comparison, Front.From!));
        var linked = Linked(Front.From!);
        // Once as it is, and once with the marks, which leave less to inline.
        foreach (var names in new[] { [], all }) {
            var what = names.Length == 0 ? "the compiler made of what the checker in Puck gives" : "that compiler with marks";
            File.WriteAllLines(marked, names);
            File.Delete(code);
            var trouble = Started(["hashes", code], Front.From!, (MixesBy, marked));
            if (!File.Exists(code)) {
                say($"FAILS: nothing makes {what}:\n{trouble}");
                return (false, ran);
            }
            File.Delete(made);
            trouble = Started(["hashes", made], code, (MarksIn, noted));
            var same = File.Exists(made) && File.ReadAllBytes(made).AsSpan().SequenceEqual(Front.Seed);
            say(same ? $"{what} makes the same seed" : $"FAILS: {what} makes {(File.Exists(made) ? "another seed" : $"no seed:\n{trouble}")}");
            var said = Said(Started(comparison, code, (MarksIn, noted)));
            var alike = said == wanted;
            say(alike ? $"{what} says the same of the compiler's modules when it checks them" : $"FAILS: {what} says something else of the compiler's modules when it checks them:\n{said}");
            var links = Linked(code) == linked;
            say(links ? $"{what} links the same launchers for Windows and Linux" : $"FAILS: {what} links another launcher");
            // What its functions make lies in a cache by its digest, and would leave it nothing to do.
            if (Directory.Exists(Path.Combine(folder, Digest.Of(File.ReadAllBytes(code)).ToString()))) Directory.Delete(Path.Combine(folder, Digest.Of(File.ReadAllBytes(code)).ToString()), true);
            trouble = Started(["states"], code, (MarksIn, noted));
            var plays = trouble.StartsWith("all ", StringComparison.Ordinal);
            say($"{(plays ? "" : "FAILS: ")}with {what}, {trouble.Trim()}");
            good &= same && alike && links && plays;
        }
        return (good, ran);

        // All but which seed it was and how long it took.
        static string Said(string all) => string.Join('\n', all.ReplaceLineEndings("\n").Split('\n').Where(l => !l.StartsWith("the checker that did this", StringComparison.Ordinal) && !l.StartsWith("it worked", StringComparison.Ordinal)));

        // The digests of the launchers, or what is wrong with one.
        string Linked(string seed) {
            var (stub, exe) = (Path.Combine("src", "stub"), Path.Combine(folder, "launcher"));
            string[] sources = [Path.Combine("src", "std"), Path.Combine(stub, "test-root"), .. Directory.GetFiles(Path.Combine(home, stub), "*.puck")];
            return string.Join('\n', new[] { ("windows", "win"), ("linux", "linux") }.Select(p => {
                File.Delete(exe);
                var trouble = Started(["link", .. sources, Path.Combine(stub, p.Item2), "--platform", p.Item1, "--out", exe], seed, (MarksIn, noted));
                return File.Exists(exe) ? Digest.Of(File.ReadAllBytes(exe)).ToString() : throw new InvalidOperationException($"the launcher for {p.Item1} does not link:\n{trouble}");
            }));
        }

        string Started(string[] args, string seed, params (string Name, string File)[] also) {
            var start = MachineTrials.Itself(typeof(Both).Assembly.Location, args);
            start.Environment[Program.OnTrial] = seed;
            foreach (var (name, file) in also) start.Environment[name] = file;
            start.WorkingDirectory = home;
            start.RedirectStandardOutput = start.RedirectStandardError = true;
            using var process = System.Diagnostics.Process.Start(start)!;
            var wrong = process.StandardError.ReadToEndAsync();
            var said = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            foreach (var file in Directory.GetFiles(folder, $"{Path.GetFileName(noted)}.*")) {
                ran.UnionWith(File.ReadAllBytes(file).Zip(all).Where(b => b.First != 0).Select(b => b.Second));
                File.Delete(file);
            }
            return said + wrong.Result;
        }
    }
}
