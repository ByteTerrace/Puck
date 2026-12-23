using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Puck.Laws;

/// <param name="Before">Makes what the law needs, such as a node, before its time of <paramref name="Within"/> seconds begins. It has <paramref name="Making"/> seconds of its own.</param>
public sealed record Law(string Name, Action Check, Action<int>? Sample = null, bool Alone = false, int Within = 60, Action? Before = null, int Making = 60);

public sealed class LawFailure(string message) : Exception(message) {
    public bool NotRun => Message.StartsWith("not run: ", StringComparison.Ordinal);
}

public static class Runner {
    // The gate of a landing, and what runs without arguments: at most two minutes of a busy desktop. A random law draws few cases here, from one seed.
    static readonly Law[] Fast = [
        // The longest first, while the threads are free.
        new("front/proofs-hold", SourcePrograms.ProofsHold, seed => Console.WriteLine($"front/proofs-hold: {SourcePrograms.Check(50, seed)}"), Within: 180),
        new("front/long-integers", LongLaws.Hold, LongLaws.Hold, Within: 180),
        new("build/one-function", PiecesLaws.Kept, Within: 180),
        new("front/one-declaration", PiecesLaws.Checks, PiecesLaws.Checks, Within: 180),
        new("front/ranges-hold", WitnessLaws.Hold, seed => WitnessLaws.Hold(seed, 20, 20, 10_000), Within: 180),
        new("node/own-fault", NodeLaws.OwnFault, Within: 120),
        new("node/as-written", NodeLaws.AsWritten, Within: 120),
        new("cores/machine", CoresLaws.Machine, Within: 180),
        new("front/cases", CaseLaws.Hold),
        new("front/checked", CheckedLaws.Hold),
        new("front/rename", RenameLaws.Hold),
        new("front/examples", ExampleLaws.Hold, Within: 180),
        new("front/refused", FrontLaws.Refused),
        new("front/explained", ExplainLaws.Explained),
        new("compiler/same", CompilerLaws.Same, CompilerLaws.Same, Within: 180),
        new("compiler/cycles", CycleLaws.Check, CycleLaws.Check),
        new("compiler/fixtures", FixtureLaws.Hold),
        new("front/formulas", FormulaLaws.Formulas, FormulaLaws.Check, Within: 180),
        new("front/wide-integers", WideLaws.Check, seed => WideLaws.Check(seed, 10), Within: 180),
        new("front/flow", FlowLaws.Flow, seed => FlowLaws.Run(200, seed), Within: 180),
        new("front/scripts", ScriptLaws.Hold, seed => ScriptLaws.Hold(seed, 400), Within: 180),
        new("front/recursion", RecursionLaws.Hold, seed => RecursionLaws.Run(seed, 200)),
        new("front/restart", RestartLaws.Hold, RestartLaws.Hold, Within: 180),
        new("front/populations", PopulationLaws.Hold, PopulationLaws.Hold),
        new("front/apart", ApartLaws.Check, ApartLaws.Check),
        new("front/effects", EffectLaws.Inferred),
        new("front/any-type", OpenLaws.Check, OpenLaws.Check, Within: 180),
        new("cores/ranges", CoresLaws.Ranges, seed => CoresLaws.Run(seed, 200), Within: 180),
        new("x86/programs", X64Programs.Programs, seed => X64Programs.Differ(400, seed), Within: 180),
        new("x86/forms", X64Forms.Forms, seed => X64Forms.Run(seed, 12), Within: 180),
        new("x86/pressure", X64Pressure.Pressure, seed => X64Pressure.Run(seed, 8, 25), Within: 180),
        new("x86/declared", X64Declared.Declared, X64Declared.Run, Within: 300),
        new("x86/moves", X64Moves.Moves, seed => X64Moves.Run(seed, 4000)),
        new("x86/ends", EndLaws.Code, EndLaws.Sample, Within: 180),
        new("x86/faults", X64Faults.Faults),
        new("x86/versions", VersionLaws.Joined),
        new("x86/model", ModelLaws.Model),
        new("x86/deposits", DepositLaws.Deposits, DepositLaws.Sample),
        new("x86/tables", TableLaws.Tables, TableLaws.Sample),
        new("x86/rules", RuleLaws.Check, RuleLaws.Check),
        new("x86/abreast", AbreastLaws.Check, AbreastLaws.Check, Within: 180),
        new("abi/calls", AbiLaws.Calls),
        new("fixed/tables", FixedLaws.Tables),
        new("spirv/values", GpuValueLaws.EmittedValues, seed => GpuValueLaws.Emitted(seed, 12)),
        new("spirv/forms", GpuValueLaws.EmittedForms),
        new("std/arenas", MemoryLaws.Arenas, MemoryLaws.Arenas),
        new("std/heaps", HeapLaws.Heaps, HeapLaws.Heaps, Within: 120),
        new("std/sha256-paths", Sha256Laws.Paths),
        new("m2/replay", M2Replay.Replay),
        new("random/replay", NodeLaws.Draws),
        new("node/save-life", NodeLaws.SaveLife, NodeLaws.SaveLife, Within: 180),
        new("node/ends", NodeLaws.Ends),
        new("node/edit-that-fails", NodeLaws.EditThatFails, Within: 120),
        new("node/sleeps-through-edits", NodeLaws.SleepsThroughEdits, Within: 120),
        new("node/populations", PopulationLaws.Moves),
        new("stub/ends", EndLaws.Choice),
        new("serve/saves", ServeLaws.Saves),
        new("laws/limits", Schedule.Limits),
    ];

    // Beside the work, with `--all`: what is long, asks for a device, or says what a change costs. None of it holds a landing.
    static readonly Law[] Beside = [
        new("prices/board", PriceLaws.Board, Within: 600),
        new("prices/measured", MeasuredLaws.Measured, Within: 300),
        new("usual/records", CallRecordLaws.Hold, Within: 600),
        new("front/scripts-edited", ScriptLaws.Edits),
        new("node/long-integers", LongLaws.Loads, LongLaws.Loads, Within: 180),
        new("node/starts-together", NodeLaws.StartsTogether),
        new("serve/standby", ServeLaws.Standing),
        new("run/ahead", AheadLaws.FirstRun, Within: 180),
        new("run/stopped", AheadLaws.Stopped, Alone: true, Within: 240),
        new("stub/copies-record", StubLaws.CopiesRecord),
        new("stub/way-back", StubLaws.WayBack),
        new("stub/record-every-byte", StubLaws.RecordEveryByte, Within: 180),
        new("std/p384-references", StdLaws.P384References),
        new("gpu/edits", GpuEdits.Edits),
        new("gpu/values", GpuValueLaws.DeviceValues, seed => GpuValueLaws.OnDevice(seed, 4), Alone: true),
        // It makes a node, a world and a launcher, 21 s on the desktop that was measured. The Steam Deck takes a few times as long.
        new("played/run", PlayedLaws.Played, Alone: true, Before: PlayedLaws.Make, Making: 120),
    ];

    static IEnumerable<Law> All() {
        foreach (var law in Fast.Concat(Beside)) {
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
        if (Environment.GetEnvironmentVariable(Compiler.Program.OnTrial) is { Length: > 0 } trial) Compiler.Front.From = trial;
        // A law may verify PIR before it uses anything of the compiler, which gives the search for cycles of calls.
        Puck.Compiler.Front.Serve();
        try {
            if (args is ["--record"] or ["--record", "--anywhere"]) {
                CallRecordLaws.Record(anywhere: args.Length == 2);
                return 0;
            }
            _ = Scratch.Run;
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
        if (e is not LawFailure && e.StackTrace?.Split('\n').Select(l => l.Trim()).Where(l => !l.StartsWith("at System.", StringComparison.Ordinal)).Take(3) is { } frames) said.AddRange(frames);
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
                    case "--fast": laws.AddRange(Fast); break;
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
            if (laws.Count == 0) laws.AddRange(list || required.Count != 0 ? all : Fast);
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

    public static void True(bool condition, [InterpolatedStringHandlerArgument(nameof(condition))] ref Because because) {
        if (!condition) throw new LawFailure(because.ToString());
    }

    /// <summary>A message with values in it, which are worked out only where the assertion fails.</summary>
    [InterpolatedStringHandler]
    public ref struct Because {
        DefaultInterpolatedStringHandler text;

        public Because(int letters, int values, bool condition, out bool fails) {
            fails = !condition;
            if (fails) text = new(letters, values);
        }

        public void AppendLiteral(string s) => text.AppendLiteral(s);
        public void AppendFormatted<T>(T value, string? format = null) => text.AppendFormatted(value, format);
        public override string ToString() => text.ToStringAndClear();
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
