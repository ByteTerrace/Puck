using System.Diagnostics;

namespace Puck.Laws;

public sealed record Law(string Name, Action Check, Action<int>? Sample = null, bool Alone = false, int Within = 60);

public sealed class LawFailure(string message) : Exception(message) {
    public bool NotRun => Message.StartsWith("not run: ", StringComparison.Ordinal);
}

public static class Runner {
    static readonly Law[] Quick = [
        new("front/one-lane", OneLaneLaws.Check),
        new("front/proofs-hold", SourcePrograms.ProofsHold, seed => SourcePrograms.Check(20, seed), Within: 180),
        new("front/formulas", FormulaLaws.Formulas, seed => FormulaLaws.Check(seed, 40), Within: 180),
        new("front/formulas-wide", FormulaLaws.Wide, seed => FormulaLaws.Check(seed, 10, 192), Within: 180),
        new("front/wide-integers", WideLaws.Check, seed => WideLaws.Check(seed, 10), Within: 180),
        new("front/wide-plants", WideLaws.Planted),
        new("front/lets-plants", LetsLaws.Planted, LetsLaws.Planted, Within: 180),
        new("front/lets-chains", LetsLaws.Chained),
        new("front/ranges", RangeLaws.Promises, seed => RangeLaws.Check(seed, 40), Within: 180),
        new("front/ranges-hold", WitnessLaws.Hold, seed => WitnessLaws.Hold(seed, 20, 20, 10_000), Within: 180),
        new("front/ranges-plants", WitnessLaws.Planted, Within: 180),
        new("front/range-arith", RangeLaws.Arithmetic, RangeLaws.Arithmetic),
        new("prices/keep", PriceLaws.Keep),
        new("times/keep", TimesLaws.Keep),
        new("front/usual", UsualLaws.Usual, Within: 180),
        new("front/decimals", DecimalLaws.Kept, Within: 180),  // 22-28 s alone, past 60 s beside the fast set in a landing (12-21)
        new("front/flow", FlowLaws.Flow, seed => FlowLaws.Run(30, seed)),
        new("abi/calls", AbiLaws.Calls),
        new("abi/results", AbiResults.Results, seed => AbiResults.Run(seed, 30, 10)),
        new("x86/unbounded", UnboundedLaws.Kept),
        new("x86/faults", X64Faults.Faults),
        new("x86/pure", PureLaws.Emission, Within: 180),  // emits and prices every std function twice; pricing every dispatch slot made it 15 s alone, past 60 s beside the fast set in landings (12-20)
        new("x86/lengths", DecodeLaws.Lengths),
        new("x86/printed", PrintLaws.Printed, Within: 180),  // drives the assembler through every family member: 18 to 48 s in landings (12-20)
        new("x86/model", ModelLaws.Model),
        new("x86/products", ModelLaws.Products),
        new("x86/reloads", ModelLaws.Reloads),
        new("x86/deposits", DepositLaws.Deposits, DepositLaws.Sample),
        new("x86/carries", CarryLaws.Chains),
        new("x86/divisible", DivisibleLaws.Check, DivisibleLaws.Check),
        new("x86/cores", CoreLaws.Rows, Within: 180),  // prices every row on both cores at every dispatch slot: 10 s alone, past 60 s beside the fast set in landings (12-20)
        new("build/callee-edits", EditLaws.Callees, Within: 180),
        new("build/relied", ReliedLaws.Kept),
        new("build/one-function", PiecesLaws.Kept, Within: 180),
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
        new("node/save-life", NodeLaws.SaveLife, seed => NodeLaws.SaveLife(seed, 1), Within: 180),
        new("random/replay", NodeLaws.Draws),
    ];

    static IEnumerable<Law> All() {
        Law[] laws = [
            .. Quick,
            new("front/refused", FrontLaws.Refused),
            new("front/explained", ExplainLaws.Explained),
            new("front/examples", ExampleLaws.Hold, Within: 180),  // a process for each example: 67 s alone on the Deck (12-21)
            // Not in the fast set: a change that moves a price fails it until the landing keeps the board, and the landing runs the fast set before
            // it keeps the board (12-20, 21:3x). The landing runs it after keeping, where it says the board kept is the board priced again.
            new("prices/board", PriceLaws.Board, Within: 600),  // prices the board twice side by side at every dispatch slot: past 180 s alone in a quiet landing (12-21)
            new("usual/records", CallRecordLaws.Hold, Within: 600),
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
                    Console.WriteLine($"{law.Name}-new: seed {seed}, repeat with --again {law.Name} {seed}");
                    sample(seed);
                }, Alone: law.Alone, Within: law.Within);
            }
        }
    }

    public static async Task<int> Main(string[] args) {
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

    // A type initializer, an aggregate or a reflected call hides what threw inside it; say each message down to the first cause and, for a crash, where it threw.
    static string Cause(Exception e) {
        var said = new List<string> { e.Message };
        while (e is TypeInitializationException or AggregateException or System.Reflection.TargetInvocationException && e.InnerException is { } inner) {
            e = inner;
            said.Add($"{e.GetType().Name}: {e.Message}");
        }
        // A failed assertion says what failed; anything else is a crash, and its first frames say where.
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
            Assert.True(laws.Any(l => l.Name.StartsWith(prefix, StringComparison.Ordinal)), $"no selected law matches required prefix '{prefix}'");
        }
        if (list) {
            foreach (var law in laws) Console.WriteLine(law.Name);
            return 0;
        }
        var total = Stopwatch.StartNew();
        var (passed, failed, absent) = (0, 0, 0);
        // Laws still running at their limit beside others. A busy machine is no failure, so each gets its limit once more when the others are done.
        var late = new System.Collections.Concurrent.ConcurrentQueue<(Law Law, Task Task, Stopwatch Timer)>();
        async ValueTask Check(Law law, bool beside) =>
            await Finish(law, Task.Factory.StartNew(law.Check, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default), Stopwatch.StartNew(), beside);
        async ValueTask Finish(Law law, Task task, Stopwatch timer, bool beside) {
            string Line() => $"{law.Name} ({timer.Elapsed.TotalMilliseconds:0.0} ms)";
            try {
                await task.WaitAsync(TimeSpan.FromSeconds(law.Within));
                Console.WriteLine($"pass {Line()}");
                Interlocked.Increment(ref passed);
            } catch (LawFailure e) when (e.NotRun && !Required(law)) {
                Console.WriteLine($"{Line()}: {e.Message}");
                Interlocked.Increment(ref absent);
            } catch (TimeoutException) when (beside && !task.IsCompleted) {
                late.Enqueue((law, task, timer));
            } catch (Exception e) {
                var why = e is TimeoutException ? $"time limit of {law.Within} s exceeded" : Cause(e);
                Console.WriteLine($"FAIL {Line()}: {why.ReplaceLineEndings(" | ")}");
                Interlocked.Increment(ref failed);
            }
        }

        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 12) };
        await Parallel.ForEachAsync(laws.Where(l => !l.Alone), options, (law, _) => Check(law, laws.Count > 1));
        while (late.TryDequeue(out var l)) await Finish(l.Law, l.Task, l.Timer, false);
        foreach (var law in laws.Where(l => l.Alone)) await Check(law, false);
        Console.WriteLine($"{passed} of {laws.Count} laws hold, {failed} failed, {absent} not run ({total.Elapsed.TotalMilliseconds:0} ms)");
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
