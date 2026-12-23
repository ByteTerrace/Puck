using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>What the compiler knows of one function at one target when it has made its machine code, and what a tick spends in it.</summary>
/// <remarks>
/// A function that stands in the image of its own module is told as it stands there. One that every caller has the body of, and a version that a caller made for its types, are told as
/// they would stand alone, and where it ran, with the ranges that its callers give it.
/// </remarks>
public sealed record FunctionFacts(string File, string Name) {
    /// <summary>Something in the code that has a place in the sources: a check, a dear instruction.</summary>
    public readonly record struct Spot(string What, string File, int Line);

    /// <summary>The line of the declaration, or 0 for what has none.</summary>
    public int Line { get; init; }
    /// <summary>The digest of the function after the passes, without the names of its values and its own, and of the same without its numbers.</summary>
    public string Code { get; init; } = "";
    public string Form { get; init; } = "";
    /// <summary>The other functions with the same code, and those whose code is the same but for its numbers. A version of the same generic function is none of them.</summary>
    public IReadOnlyList<string> Same { get; init; } = [];
    public IReadOnlyList<string> Alike { get; init; } = [];
    public bool Exported { get; init; }
    /// <summary>In how many images it stands as a function. In the others every caller has its body.</summary>
    public int Stands { get; init; }
    /// <summary>The version of the same function whose code this one shares in its image (<see cref="MachineCode.Standing"/>), or null for one with code of its own.</summary>
    public string? Joined { get; init; }
    /// <summary>The PIR operations after the passes, without constants, proofs and what ends a region.</summary>
    public int Operations { get; init; }
    public int Bytes { get; init; }
    public int Instructions { get; init; }
    /// <summary>The registers that hold values, and the most bytes of stack with those of the functions that it calls in its image.</summary>
    public int Registers { get; init; }
    public ulong Stack { get; init; }
    /// <summary>Instructions that write and that read a slot on the stack where a value lies for want of a register.</summary>
    public int Spills { get; init; }
    public int Reloads { get; init; }
    public int Calls { get; init; }
    /// <summary>The bytes of the widest vector, or 0.</summary>
    public int Vector { get; init; }
    public int Branches { get; init; }
    public int Loops { get; init; }
    /// <summary>Picoseconds of a call, for one of a recursion without the calls that it makes of it, and 0 where it calls a recursion, whose depth nobody knows. <see cref="Assumed"/> says that a loop has no number of turns that anybody knows, and that <see cref="Cost.Few"/> are taken.</summary>
    public ulong Usual { get; init; }
    /// <summary>0 for the functions of the node and of the compiler, which no tick waits for.</summary>
    public ulong Longest { get; init; }
    public bool Assumed { get; init; }
    /// <summary>The branches that ask whether something fits, is there or goes on, which the passes could not prove.</summary>
    public IReadOnlyList<Spot> Checks { get; init; } = [];
    public IReadOnlyList<Spot> Dear { get; init; } = [];
    /// <summary>Calls in a tick and the picoseconds that they take with what they call, by what was counted (<see cref="Usuals.Measure"/>).</summary>
    public double Runs { get; init; }
    public double Spent { get; init; }
    /// <summary>The same in the job of the compiler that <see cref="Often.Reading"/> plays.</summary>
    public double JobRuns { get; init; }
    public double JobSpent { get; init; }

    /// <summary>The usual picoseconds of a call: as it was counted, or by the price model alone where nothing ran it.</summary>
    public double Each() => Runs > 0 ? Spent / Runs : JobRuns > 0 ? JobSpent / JobRuns : Usual;

    /// <summary>This, with what another program knows of the same function. The one that stands in the image of its module says how it is.</summary>
    internal FunctionFacts With(FunctionFacts other) => (Stands == 0 && other.Stands > 0 ? other : this) with {
        Stands = Stands + other.Stands, Runs = Runs + other.Runs, Spent = Spent + other.Spent, JobRuns = JobRuns + other.JobRuns, JobSpent = JobSpent + other.JobSpent,
    };
}

/// <summary>The facts of the functions of one or more programs. Those of a program are kept in the build cache by its text, so that asking again costs nothing for what has not changed.</summary>
/// <param name="Worlds">The worlds that played, and in <paramref name="Silent"/> those that cannot play alone, each with the reason.</param>
public sealed partial record Facts(FunctionFacts[] All, string[] Worlds, string[] Silent) {
    /// <summary>The facts of <paramref name="programs"/>, from the build cache where it has them.</summary>
    /// <param name="upper">Whether they are of the code for the upper target, and not of that for the baseline target.</param>
    /// <param name="timed">Whether to price the calls and to count how often they run. Without that a function is told as it stands in an image, and those that every caller has the body of are not there.</param>
    /// <param name="wrong">The mistakes of the first program that has any.</param>
    internal static Facts? Of(IReadOnlyList<ReferencePages.Program> programs, Shelf shelf, bool upper, bool timed, out IReadOnlyList<Diagnostic> wrong) {
        var records = Programs.Home() is { } home && Directory.Exists(CallRecords.FolderOf(home)) ? Directory.GetFiles(CallRecords.FolderOf(home), "*.txt").Order(StringComparer.Ordinal).Select(File.ReadAllText).ToList() : [];
        string[] worlds = [.. programs.SelectMany(p => p.Worlds).Distinct().Order(StringComparer.Ordinal)];
        var parts = new List<Facts>();
        var session = new Session(shelf);
        wrong = [];
        foreach (var program in programs) {
            var key = new ByteWriter().U8(upper ? 1 : 0).U8(timed ? 1 : 0).D(Shelf.Of(program.Sources)).Each(program.Library && timed ? records.Concat(worlds) : [], static (w, t) => w.Text(t));
            var name = Digest.Of(key.ToArray());
            if (shelf.Take("facts", name) is { } kept) {
                parts.Add(JsonSerializer.Deserialize<Facts>(kept)!);
                continue;
            }
            Emitter.Keeps.Value = true;
            try {
                var made = session.Compile(program.Sources, true);
                if (made.All.Count > 0) {
                    wrong = made.All;
                    return null;
                }
                // A module from the build cache has its code made here, for what the back end notes of it.
                foreach (var m in made.Modules.Values) _ = m.Pir;
                Parallel.ForEach(made.Worlds.SelectMany(w => w.Made.Values).Concat(made.Modules.Values), m => _ = m.Machines);
                parts.Add(new Making(made, upper, program.Library || program.Worlds.Count > 0, shelf).Run(program, worlds, timed));
            } finally {
                Emitter.Keeps.Value = false;
            }
            shelf.Keep("facts", name, () => JsonSerializer.SerializeToUtf8Bytes(parts[^1]));
            shelf.Write();
        }
        // A function of the library that a world runs is one with that of the library.
        FunctionFacts[] all = [.. parts.SelectMany(p => p.All).GroupBy(f => (f.File, f.Name)).Select(g => g.Aggregate((a, b) => a.With(b)))];
        var (codes, forms) = (all.ToLookup(f => f.Code), all.ToLookup(f => f.Form));
        static string[] Others(FunctionFacts f, IEnumerable<FunctionFacts> twins) => [.. twins.Select(t => t.Name).Where(n => n.Split('\'')[0] != f.Name.Split('\'')[0]).Distinct()];
        return new([.. all.Select(f => f with { Same = Others(f, codes[f.Code]), Alike = Others(f, forms[f.Form]) })], [.. parts.SelectMany(p => p.Worlds)], [.. parts.SelectMany(p => p.Silent)]);
    }

    /// <summary>Makes the facts of one program that was compiled with <see cref="Emitter.Keeps"/>.</summary>
    sealed partial class Making(Compiled made, bool upper, bool ticks, Shelf shelf) {
        readonly Tier tier = upper ? Tier.Upper : Tier.Low;
        readonly Core core = upper ? Zen4.Core : Zen2.Core;
        readonly ConcurrentDictionary<string, FunctionFacts> all = new();
        /// <summary>The modules of the program, each that a world has with the numbers that the world gives it.</summary>
        readonly Dictionary<string, ModuleProduct> modules = ModulesOf(made);
        static Dictionary<string, ModuleProduct> ModulesOf(Compiled made) => made.Worlds.SelectMany(w => w.Made.Values).Concat(made.Modules.Values).DistinctBy(m => m.Name).ToDictionary(m => m.Name, StringComparer.Ordinal);

        /// <summary>The modules as they are written, by their names. A product of the build cache would be checked again to say that.</summary>
        readonly Dictionary<string, Syntax> written = made.Modules.Values.Select(m => m.Source).OfType<Source>().Distinct().AsParallel().SelectMany(s => Front.Parse(s, new Diagnostics()).Root.All(SyntaxKind.Module).ToArray())
            .DistinctBy(n => Checker.NameOf(n, 1)).Where(n => Checker.NameOf(n, 1) is not null).ToDictionary(n => Checker.NameOf(n, 1)!, StringComparer.Ordinal);

        public Facts Run(ReferencePages.Program program, string[] worlds, bool timed) {
            // The libraries of a world and of the node are told with the library.
            var own = modules.Values.Where(m => m.Source is { } s && (program.Library || !s.Standard));
            // Several images may hold the same function. It is told as it stands in the one of its own module, and else in the first of them.
            var found = own.SelectMany(Versions).GroupBy(v => Often.Named(v.Of.Name, v.Name), StringComparer.Ordinal).ToList();
            Parallel.ForEach(found, g => {
                var (of, name, code) = g.OrderBy(v => v.Code is null).ThenBy(v => HomeOf(v.Of, v.Name)?.Name != v.Of.Name).ThenBy(v => v.Of.Name, StringComparer.Ordinal).First();
                all[g.Key] = FactOf(of, name, code ?? Alone(Bodies.Linked(of.Pir!, [name], Pir), name), timed) with { Stands = g.Count(v => v.Code is not null) };
            });
            var often = new Often();
            if (timed) {
                // What ran, with what was counted: the time of a call, and the code of what stands nowhere.
                var ran = Often.CodeOf(program, made, worlds, shelf, out often).SelectMany(r => new Lazy<MachineCode?>(() => Whole(r)) is var whole ? r.Calls.Select(c => (r.Of, r.Code, Name: c.Key, Calls: c.Value, Whole: whole)) : [])
                    .Where(r => r.Calls != 0 && r.Code.Functions.First(f => f.Name == r.Name) is { Stage: Stage.None, Effect: not Effect.Gpu }).ToList();
                var spent = new (MachineCode Code, double Time)[ran.Count];
                Parallel.For(0, ran.Count, k => {
                    var r = ran[k];
                    var alone = r.Whole.Value is { } whole && whole.Functions.Any(f => f.Name == r.Name && f.Work is not null) ? whole : Alone(r.Code, r.Name);
                    spent[k] = (alone, r.Calls * TimeOf(alone, r.Name, false).Picoseconds);
                });
                Parallel.ForEach(Enumerable.Range(0, ran.Count).GroupBy(k => Often.Named(ran[k].Of.Name, ran[k].Name), StringComparer.Ordinal), g => {
                    var first = ran[g.First()];
                    var (was, runs, took) = (all.TryGetValue(g.Key, out var known) ? known : FactOf(first.Of, first.Name, spent[g.First()].Code, true), g.Sum(k => ran[k].Calls), g.Sum(k => spent[k].Time));
                    all[g.Key] = often.Reads ? was with { JobRuns = runs, JobSpent = took } : was with { Runs = runs, Spent = took };
                });
                times.Keep();
            }
            return new([.. all.Values.OrderBy(f => f.File, StringComparer.Ordinal).ThenBy(f => f.Name, StringComparer.Ordinal)], [.. often.Reads ? [] : often.Worlds], [.. often.Silent]);
        }

        /// <summary>
        /// The picoseconds of a call. The functions of the node and of the compiler are in no tick, and have loops in calls in loops: for them a rough time is enough,
        /// so they share the times of what they call (<see cref="Cost.Shares"/>), and nobody asks for the longest call.
        /// </summary>
        KeptTimes.Time TimeOf(MachineCode code, string name, bool longest) => times.Of(code, name, longest, () => {
            if (!ticks) return new(shared(code).Own(name, out var isUnknown) ?? 0, isUnknown);
            var cost = Cost.Of(code, core, modules, tier, Cost.Few);
            return new(cost.Time(name, longest), cost.IsUnknown);
        });
        readonly Func<MachineCode, Cost> shared = Cost.For(upper ? Zen4.Core : Zen2.Core, ModulesOf(made), upper ? Tier.Upper : Tier.Low, Cost.Few, watched: 8, shares: true);
        readonly KeptTimes times = new(shelf, $"{(upper ? "upper" : "low")} {(ticks ? "tick" : "about")}", ModulesOf(made), upper);

        Module? Pir(string module) => made.Modules.GetValueOrDefault(module)?.Pir;

        /// <summary>The functions of a module that have code: those that stand in its image, with that code, and each version of a generic one for the types that it names.</summary>
        IEnumerable<(ModuleProduct Of, string Name, MachineCode? Code)> Versions(ModuleProduct m) => m.Machines is not { } both ? [] : [
            .. (upper ? both.Upper : both.Low).Functions.Where(f => f.Work is not null).Select(f => (m, f.Name, (MachineCode?)(upper ? both.Upper : both.Low))),
            .. m.Interface.Generics.SelectMany(g => g.Versions).Select(v => v.As.Name).Where(n => m.Pir!.Functions.FirstOrDefault(f => f.Name == n) is { Stage: Stage.None } f && f.Effect != Effect.Gpu).Select(n => (m, n, (MachineCode?)null)),
        ];

        /// <summary>One function of <paramref name="linked"/> as it would stand alone, with the bodies of what it calls.</summary>
        MachineCode Alone(Module linked, string name) => Linker.Compile(Inliner.Run(WorkedOut.In(Bodies.Ordered(linked, [name])), [name]), [name], false, tier: tier);

        /// <summary>All that ran of a module together, called as the world or the node calls it, so that a function knows the ranges that its callers give it (<see cref="Inliner"/>). Null where nothing calls it from outside.</summary>
        MachineCode? Whole(Often.Ran ran) => ran.Outside.Keys.ToArray() is { Length: > 0 } roots ? Linker.Compile(Inliner.Run(WorkedOut.In(Bodies.Ordered(ran.Code, roots)), roots), roots, false, tier: tier) : null;

        /// <summary>The module that <paramref name="name"/>, seen from <paramref name="of"/>, is written in.</summary>
        ModuleProduct? HomeOf(ModuleProduct of, string name) => made.Modules.GetValueOrDefault(Often.Named(of.Name, name).Split('.')[0]);

        FunctionFacts FactOf(ModuleProduct of, string name, MachineCode code, bool timed) {
            var placed = code.Function(name);
            var (work, steps) = (placed.Work!, Instruction.All(code.Text, placed.Offset, placed.Offset + placed.Size));
            var there = HomeOf(of, name);
            var declared = there is not null && written.TryGetValue(there.Name, out var syntax) && syntax.Nodes.FirstOrDefault(n => n.Kind == SyntaxKind.Function && n.Declared is { } d && n.TextOf(d) == Reach.Written(Often.Named(of.Name, name).Split('.', 2)[1])) is { Tree: not null } found ? found : (Syntax?)null;
            bool Slot(Instruction i) => i.Memory && i.Base == (int)Gpr.Rbp && -i.Disp > work.Slots.From && -i.Disp <= work.Slots.To;
            var slots = steps.Where(Slot).ToList();
            // The names of values, by the order in which they stand.
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            var text = Name().Replace(Printer.Print(new Module("", Seq<PushBlock>.Empty, new[] { work.Of with { Name = "f" } })), n => names.TryGetValue(n.Value, out var had) ? had : names[n.Value] = $"%{names.Count}");
            var (usual, longest) = (timed ? TimeOf(code, name, false) : default, timed && ticks ? TimeOf(code, name, true) : default);
            return new(there?.Source?.Path ?? "", Often.Named(of.Name, name)) {
                Line = declared is { } d ? d.Tree.Source.Position(d.Span.Start).Line : 0, Exported = declared is { Exported: true } || name is "tick" or "begin", Joined = code.Functions.First(f => f.Offset == placed.Offset).Name is var first && first != name ? Often.Named(of.Name, first) : null,
                Code = $"{Bodies.Hash(text)}", Form = $"{Bodies.Hash(Number().Replace(text, "#"))}",
                Operations = Rewrite.All(work.Of.Body).Count(i => i is not (Const or Prove) && !i.IsTerminator), Bytes = placed.Size, Instructions = steps.Count, Registers = work.Registers, Stack = placed.Stack,
                Spills = slots.Count(i => i.Stores), Reloads = slots.Count(i => !i.Stores), Calls = steps.Count(i => i.IsCall), Vector = steps.Where(i => i.Size >= 16).Select(i => i.Size).DefaultIfEmpty().Max(),
                Branches = steps.Count(i => i.IsConditional), Loops = placed.Loops.Count, Usual = usual.Picoseconds, Longest = longest.Picoseconds, Assumed = usual.IsUnknown || longest.IsUnknown,
                Checks = [.. Rewrite.All(work.Of.Body).Select(i => (By: i, What: CheckOf(of, name, i))).Where(c => c.What is not null).Select(c => Place(of, name, c.By.Mark, c.What!))],
                Dear = [.. steps.Where(i => core.Of(i).Latency >= Long).Select(i => Place(of, name, work.Ways.LastOrDefault(w => w.From <= i.At - placed.Offset && i.At - placed.Offset < w.To).By?.Mark ?? default, Listing.Text(i, placed.Offset).Split(' ')[0]))],
            };
        }
        /// <summary>The cycles from which on an instruction is a dear one: a division, a root, a <c>pdep</c> of Zen 2.</summary>
        const int Long = 10;
        [GeneratedRegex(@"%[\w.']+")]
        private static partial Regex Name();
        /// <summary>A number that is no part of a name or a type.</summary>
        [GeneratedRegex(@"(?<![\w%.'@])-?\d[\w.]*")]
        private static partial Regex Number();

        FunctionFacts.Spot Place(ModuleProduct of, string name, Mark mark, string what) =>
            HomeOf(of, mark.In ?? name)?.Source is { } source && (mark.In is null ? mark.At : mark.Of) is > 0 and var at && at < source.Text.Length ? new(what, source.Path, source.Position(at).Line) : new(what, "", 0);

        /// <summary>What an operation checks, or null: an author's `else`, or a question that the compiler added.</summary>
        string? CheckOf(ModuleProduct of, string name, Instr i) {
            if (i is Pir.Fault) return "stops";
            if (i is not If x) return null;
            if (HomeOf(of, i.Mark.In ?? name) is not { } home || !written.TryGetValue(home.Name, out var syntax) || (i.Mark.In is null ? i.Mark.At : i.Mark.Of) is not (> 0 and var at)) return x.Answers == Answers.Mostly ? "added" : null;
            var s = syntax;
            while (s.Span.Start != at || s.Kind is not (SyntaxKind.Let or SyntaxKind.Var or SyntaxKind.Assign or SyntaxKind.Return or SyntaxKind.Call or SyntaxKind.If or SyntaxKind.While or SyntaxKind.For or SyntaxKind.Match)) {
                if (s.Nodes.FirstOrDefault(n => n.Span.Start <= at && at < n.Span.End) is not { Tree: not null } inner) return x.Answers == Answers.Mostly ? "added" : null;
                s = inner;
            }
            // The body of a statement has statements of its own.
            var parts = s.Nodes.Where(n => n.Kind != SyntaxKind.Block).SelectMany(Reach.Within).ToList();
            var asks = s.Has("else") && s.Kind is not (SyntaxKind.If or SyntaxKind.Match) || s.Kind == SyntaxKind.If && s.Has("let") || parts.Any(p => p.Kind == SyntaxKind.Instead);
            if (!asks) return x.Answers == Answers.Mostly ? "added" : null;
            return parts.Any(p => p.Kind is SyntaxKind.Element or SyntaxKind.Part) ? "bounds" : parts.Any(p => p.Kind == SyntaxKind.Invoke) ? "none" : "range";
        }
    }
}
