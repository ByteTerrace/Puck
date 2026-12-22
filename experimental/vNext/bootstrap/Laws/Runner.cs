using System.Diagnostics;

namespace Puck.Laws;

public sealed record Law(string Name, Action Check, Action<int>? Sample = null, bool Alone = false, int Within = 60);

public sealed class LawFailure(string message) : Exception(message) {
    public bool NotRun => Message.StartsWith("not run: ", StringComparison.Ordinal);
}

public static class Runner {
    // About a minute on each machine, said in README.md: laws that end in seconds, of each part of the compiler and the node.
    static readonly string[] Minute = [
        "laws/schedule", "front/refused", "front/explained", "front/cases", "front/wide-plants", "front/range-arith", "front/lets-chains", "front/lets-plants",
        "front/wide-integers", "why/decision", "why/operands", "why/scalar", "x86/model", "x86/products", "x86/reloads", "x86/faults", "x86/lengths",
        "x86/carries", "x86/moves", "x86/tables", "x86/divisible", "abi/calls", "abi/results", "build/relied", "serve/saves", "random/replay",
        "node/edit-that-fails", "node/edit-after-stop", "m2/replay", "prices/keep", "times/keep",
    ];

    static readonly Law[] Quick = [
        new("laws/schedule", Schedule.Hold),
        // First, while the threads are free: it runs four programs at once and takes the longest of all beside others.
        new("front/proofs-hold", SourcePrograms.ProofsHold, seed => Console.WriteLine($"front/proofs-hold: {SourcePrograms.Check(20, seed).Programs.AsDrawn} of 40 drawn programs accepted"), Within: 180),  // whole random programs: 41 s alone on a busy machine
        new("why/scalar", WhyLaws.Scalar),
        new("why/crossing", WhyLaws.Crossing),
        new("why/decision", WhyLaws.Decision),
        new("why/save", WhyLaws.Save),
        new("why/against", WhyLaws.Against),
        new("why/scoop", WhyLaws.Scoop),
        new("why/loops", WhyLaws.Loops),
        new("why/wide", WhyLaws.Wide),
        new("why/nested", WhyLaws.Nested),
        new("why/lanes", WhyLaws.Lanes),
        new("why/population", WhyLaws.Population),
        new("why/facts", WhyLaws.Facts),
        new("why/resume", WhyLaws.Resume),
        new("why/compute", WhyLaws.Compute),
        new("why/scripts", WhyLaws.Scripts),
        new("why/stopped", WhyLaws.Stopped, Within: 60),
        new("why/closed", WhyLaws.Closed),
        new("why/operands", WhyLaws.Operands),
        new("why/rebound", WhyLaws.Rebound),
        new("why/waiting", WhyLaws.Waiting),
        new("front/one-lane", OneLaneLaws.Check),
        new("compiler/cycles", CycleLaws.Check, CycleLaws.Check, Alone: true),  // 400 drawn call graphs and one of 20,000 functions, in Puck and in C#; alone, since it says how long each takes
        new("front/formulas", FormulaLaws.Formulas, seed => FormulaLaws.Check(seed, 40), Within: 180),
        new("front/formulas-wide", FormulaLaws.Wide, seed => FormulaLaws.Check(seed, 10, 192), Within: 180),
        new("front/wide-integers", WideLaws.Check, seed => WideLaws.Check(seed, 10), Within: 180),
        new("front/wide-plants", WideLaws.Planted),
        new("front/long-integers", LongLaws.Hold, Within: 180),  // 55 s of 60 on the Deck beside nothing else
        new("std/arenas", MemoryLaws.Arenas, MemoryLaws.Arenas, Alone: true),  // an arena beside a model of it, natively, with faults planted; alone, since it says how long a room takes
        new("std/rooms", MemoryLaws.Rooms, MemoryLaws.Rooms, Within: 120),  // lists and a map that grow in an arena, against List and Dictionary
        new("std/heaps", HeapLaws.Heaps, HeapLaws.Heaps, Alone: true, Within: 120),  // a heap beside a model of it, and four cores that free each other's blocks; alone, since it says how long a block takes
        new("std/big-integers", BigLaws.Check, BigLaws.Check, Alone: true),  // BigIntegers against BigInteger, natively; alone, since it says how long each takes
        new("node/long-integers", LongLaws.Loads, LongLaws.Loads),
        new("front/lets-plants", LetsLaws.Planted, LetsLaws.Planted, Within: 180),
        new("front/lets-chains", LetsLaws.Chained),
        new("front/ranges", RangeLaws.Promises, seed => RangeLaws.Check(seed, 40), Within: 180),
        new("front/populations", PopulationLaws.Hold, PopulationLaws.Hold, Within: 60),
        new("front/cases", CaseLaws.Hold, Within: 60),
        new("front/lookups", LookupLaws.Hold, Within: 60),
        new("front/given", GivenLaws.Hold, Within: 60),
        new("front/until", UntilLaws.Hold, Within: 60),
        new("front/queries", GivenLaws.Queries, Within: 60),
        new("front/ranges-hold", WitnessLaws.Hold, seed => WitnessLaws.Hold(seed, 20, 20, 10_000), Within: 180),
        new("front/ranges-plants", WitnessLaws.Planted, Within: 180),
        new("front/scripts", ScriptLaws.Hold, seed => ScriptLaws.Hold(seed, 400), Within: 180),
        new("front/scripts-edited", ScriptLaws.Edits),
        new("front/scripts-plants", ScriptLaws.Planted, Within: 180),
        new("front/recursion", RecursionLaws.Hold, seed => RecursionLaws.Run(seed, 200), Within: 60),
        new("front/restart", RestartLaws.Hold, RestartLaws.Hold, Within: 60),
        new("front/any-type", OpenLaws.Check, OpenLaws.Check, Within: 180),
        new("front/any-type-plants", OpenLaws.Planted, Within: 180),
        new("front/range-arith", RangeLaws.Arithmetic, RangeLaws.Arithmetic),
        new("prices/keep", PriceLaws.Keep),
        new("times/keep", TimesLaws.Keep),
        new("front/usual", UsualLaws.Usual, Within: 180),
        new("front/decimals", DecimalLaws.Kept, Within: 180),  // 22-28 s alone; exceeds 60 s in parallel with the fast set
        new("front/flow", FlowLaws.Flow, seed => FlowLaws.Run(30, seed)),
        new("abi/calls", AbiLaws.Calls),
        new("abi/results", AbiResults.Results, seed => AbiResults.Run(seed, 30, 10)),
        new("cores/ranges", CoresLaws.Ranges, seed => CoresLaws.Run(seed, 60)),
        new("cores/machine", CoresLaws.Machine, Within: 180),  // compiles the stub three times and runs up to eight threads: 29 s beside others
        new("x86/unbounded", UnboundedLaws.Kept),
        new("x86/kept", X64Kept.Kept, X64Kept.Again, Within: 180),  // compiles std twice, the node and the worlds: 25 s alone
        new("x86/faults", X64Faults.Faults),
        new("x86/pure", PureLaws.Emission, Within: 180),  // emits and estimates every std function twice across all dispatch slots: 15 s alone, exceeds 60 s in parallel
        new("x86/lengths", DecodeLaws.Lengths),
        new("x86/printed", PrintLaws.Printed, Within: 180),  // drives the assembler through every family member: 18-48 s in parallel
        new("x86/model", ModelLaws.Model),
        new("x86/products", ModelLaws.Products),
        new("x86/reloads", ModelLaws.Reloads),
        new("x86/deposits", DepositLaws.Deposits, DepositLaws.Sample),
        new("x86/ends", EndLaws.Code, EndLaws.Sample, Within: 180),  // compiles std, the node and every world: 24 s alone
        new("x86/tables", TableLaws.Tables, TableLaws.Sample),
        new("stub/ends", EndLaws.Choice),
        new("node/ends", NodeLaws.Ends),
        new("node/own-fault", NodeLaws.OwnFault, Within: 120),
        new("node/stopped-world", NodeLaws.StoppedWorld, Within: 180),
        new("node/edit-after-stop", NodeLaws.EditAfterStop, Within: 120),
        new("node/edit-that-fails", NodeLaws.EditThatFails, Within: 120),
        new("node/starts-together", NodeLaws.StartsTogether),
        new("x86/carries", CarryLaws.Chains),
        new("front/apart", ApartLaws.Check, ApartLaws.Check),  // 6 s alone
        new("x86/abreast", AbreastLaws.Check, AbreastLaws.Check, Within: 180),  // compiles every loop of its programs with and without lanes, on both cores: 20 s alone
        new("x86/divisible", DivisibleLaws.Check, DivisibleLaws.Check),
        new("x86/cores", CoreLaws.Rows, Within: 180),  // estimates every row on both cores at every dispatch slot: 10 s alone, exceeds 60 s in parallel
        new("build/callee-edits", EditLaws.Callees, Within: 180),
        new("build/relied", ReliedLaws.Kept),
        new("build/one-function", PiecesLaws.Kept, Within: 180),  // compares each edit with two builds from nothing: 51 s alone
        new("front/one-declaration", PiecesLaws.Checks, PiecesLaws.Checks, Within: 180),  // edits each body and declaration of std and the worlds, a quarter of them a run: 23 s alone
        new("x86/programs", X64Programs.Programs, seed => X64Programs.Differ(40, seed), Within: 180),
        new("x86/forms", X64Forms.Forms, seed => X64Forms.Run(seed, 2), Within: 180),
        new("x86/members", MemberLaws.Members, MemberLaws.Run, Within: 180),
        new("x86/moves", X64Moves.Moves, seed => X64Moves.Run(seed, 400)),
        new("x86/declared", X64Declared.Declared, seed => X64Declared.Run(seed, 10), Within: 300),
        new("x86/demands", X64Demands.Demands, seed => X64Demands.Run(seed, 60), Within: 180),
        new("x86/pressure", X64Pressure.Pressure, seed => X64Pressure.Run(seed, 4, 25), Within: 180),
        new("front/effects", EffectLaws.Inferred),
        new("spirv/values", GpuValueLaws.EmittedValues, seed => GpuValueLaws.Emitted(seed, 3)),
        new("spirv/forms", GpuValueLaws.EmittedForms),
        new("m2/replay", M2Replay.Replay),
        new("node/populations", PopulationLaws.Moves, Within: 60),
        new("node/save-life", NodeLaws.SaveLife, seed => NodeLaws.SaveLife(seed, 1), Within: 180),
        new("random/replay", NodeLaws.Draws),
        new("serve/saves", ServeLaws.Saves),
        new("serve/standby", ServeLaws.Standing),
        new("run/ahead", AheadLaws.FirstRun, Within: 180),  // compiles the node and the launcher twice, by separate processes
    ];

    static IEnumerable<Law> All() {
        Law[] laws = [
            .. Quick,
            new("front/refused", FrontLaws.Refused),
            new("front/explained", ExplainLaws.Explained),
            new("compiler/same", CompilerLaws.Same, CompilerLaws.Same, Within: 180),  // the front end in Puck that puckc reads with, over every file of the tree and 1,500 texts drawn from them
            new("front/examples", ExampleLaws.Hold, Within: 180),  // spawns one process per example: 67 s alone on the Steam Deck
            // Excluded from the fast set: timing changes fail this test until the baseline is updated after the fast set passes.
            new("prices/board", PriceLaws.Board, Within: 600),  // estimates the timing baseline twice in parallel across all dispatch slots: exceeds 180 s alone
            new("usual/records", CallRecordLaws.Hold, Within: 600),
            new("node/as-written", NodeLaws.AsWritten, Within: 120),
            new("usual/widths", QuotientLaws.Widths),
            new("prices/measured", MeasuredLaws.Measured, Within: 300),
            new("prices/again", AgainLaws.Again),
            new("stub/copies-record", StubLaws.CopiesRecord),
            new("stub/way-back", StubLaws.WayBack),
            new("stub/record-every-byte", StubLaws.RecordEveryByte, Within: 180),
            new("gpu/edits", GpuEdits.Edits),
            new("played/run", PlayedLaws.Played, Alone: true),
            new("gpu/values", GpuValueLaws.DeviceValues, seed => GpuValueLaws.OnDevice(seed, 4), Alone: true),
            new("xxh3/reference", Xxh3Laws.Reference),
            new("std/xxh3", Xxh3Laws.Language),
            new("std/utf8", Utf8Laws.Hold, Utf8Laws.Hold),
            new("std/sha256-paths", Sha256Laws.Paths),
            new("std/sha384", StdLaws.Sha384),
            new("std/p384-references", StdLaws.P384References),
            .. FixedLaws.Tables(),
            new("x86/moves-judged", X64Moves.Judged, Alone: true),
            new("x86/unbounded-spins", UnboundedLaws.Spins, Alone: true),
        ];
        foreach (var law in laws) {
            yield return law;
            if (law.Sample is { } sample) {
                yield return new Law(law.Name + "-new", () => {
                    var seed = Random.Shared.Next(1_000_000);
                    Console.WriteLine($"{law.Name}-new: seed {seed}; repeat with --again {law.Name} {seed}");
                    sample(seed);
                }, Alone: law.Alone, Within: law.Within);
            }
        }
    }

    public static async Task<int> Main(string[] args) {
        // A law may verify PIR before it uses anything of the compiler, which gives the search for cycles of calls.
        Puck.Compiler.Front.Serve();
        if (args is ["--example", var name, var directory]) {
            return ExampleLaws.Machine(name, directory);
        }
        try {
            if (args is ["--record"] or ["--record", "--anywhere"]) {
                CallRecordLaws.Record(anywhere: args.Length == 2);
                return 0;
            }
            _ = Scratch.Run;
            Puck.Compiler.Lowering.Watched = true;
            return await Run(args);
        } catch (Exception e) {
            Console.WriteLine($"FAIL {e.Message}");
            return 1;
        }
    }

    // Unwraps reflection, aggregate, and type-initializer exceptions to report the root cause.
    internal static string Cause(Exception e) {
        var said = new List<string> { e.Message };
        while (e is TypeInitializationException or AggregateException or System.Reflection.TargetInvocationException && e.InnerException is { } inner) {
            e = inner;
            said.Add($"{e.GetType().Name}: {e.Message}");
        }
        // Include stack frames only for unexpected crashes; assertion failures already describe what failed.
        if (e is not LawFailure && e.StackTrace?.Split('\n').Take(3).Select(l => l.Trim()) is { } frames) said.AddRange(frames);
        return string.Join(" <- ", said);
    }

    static async Task<int> Run(string[] args) {
        var all = All().ToArray();
        var required = new List<string>();
        var laws = new List<Law>();
        var list = false;
        bool Required(Law law) => required.Any(p => law.Name.StartsWith(p, StringComparison.Ordinal));
        if (args is ["--again", var name, var number]) {
            var law = all.FirstOrDefault(l => l.Sample != null && (l.Name == name || l.Name + "-new" == name));
            if (law is null || !int.TryParse(number, out var seed)) throw new LawFailure("--again needs a random law and its seed");
            laws.Add(law with { Check = () => law.Sample!(seed) });
        } else {
            for (var i = 0; i < args.Length; i++) {
                var arg = args[i];
                switch (arg) {
                    case "--list": list = true; break;
                    case "--fast": laws.AddRange(Quick); break;
                    case "--minute": laws.AddRange(all.Where(l => Minute.Contains(l.Name))); break;
                    case "--all": laws.AddRange(all); break;
                    case "--require" when i + 1 < args.Length: required.Add(args[++i]); break;
                    default:
                        var exact = arg == "--law" && i + 1 < args.Length;
                        if (exact) arg = args[++i];
                        var matches = all.Where(l => l.Name == arg || !exact && l.Name.StartsWith(arg.TrimEnd('/') + "/", StringComparison.Ordinal)).ToList();
                        if (matches.Count == 0) throw new LawFailure($"unknown law or group '{arg}', see --list");
                        laws.AddRange(matches);
                        break;
                }
            }
            if (laws.Count == 0) laws.AddRange(list || required.Count != 0 ? all : Quick);
            laws = laws.Distinct().ToList();
        }
        foreach (var prefix in required) {
            Assert.True(laws.Any(l => l.Name.StartsWith(prefix, StringComparison.Ordinal)), $"no selected test matches required prefix '{prefix}'");
        }
        if (list) {
            foreach (var law in laws) Console.WriteLine(law.Name);
            return 0;
        }
        var total = Stopwatch.StartNew();
        var outcomes = await Schedule.Run(laws, Required, Console.WriteLine, Math.Clamp(Environment.ProcessorCount, 2, 12));
        // Everything each law wrote, also of those that passed, for whoever wants to read it after the run.
        var said = Path.Combine(Scratch.Runs, "said.txt");
        File.WriteAllText(said, string.Concat(outcomes.Select(o => $"== {o.Line}\n{o.Said}")));
        var (passed, failed, absent) = (outcomes.Count(o => o.Verdict == Verdict.Passed), outcomes.Count(o => o.Verdict == Verdict.Failed), outcomes.Count(o => o.Verdict == Verdict.NotRun));
        Console.WriteLine($"{passed} of {laws.Count} tests passed, {failed} failed, {absent} not run ({total.Elapsed.TotalMilliseconds:0} ms); all that they wrote is in {said}");
        return failed == 0 ? 0 : 1;
    }
}

public static class Assert {
    public static void True(bool condition, string because) {
        if (!condition) throw new LawFailure(because);
    }

    public static void Equal<T>(T expected, T actual, string what) {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new LawFailure($"{what}: expected {expected}, got {actual}");
    }

    public static void Bytes(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, string what) {
        if (expected.SequenceEqual(actual)) return;
        var at = 0;
        while (at < expected.Length && at < actual.Length && expected[at] == actual[at]) at++;
        throw new LawFailure($"{what}: bytes differ at offset {at} (expected {expected.Length} bytes, got {actual.Length})");
    }
}

// Root of the experimental/vNext tree, located from the running assembly directory.
public static class Paths {
    public static string Root { get; } = FindRoot();
    public static string Vectors => Path.Combine(Root, "spec", "vectors");

    static string FindRoot() {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent) {
            if (File.Exists(Path.Combine(dir.FullName, "vNext.slnx"))) return dir.FullName;
        }
        throw new InvalidOperationException($"no vNext.slnx above {AppContext.BaseDirectory}; run the laws from experimental/vNext");
    }
}
