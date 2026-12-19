using System.Diagnostics;
using System.Reflection;

namespace Puck.Laws;

/// <summary>A law: a named statement about vNext's behaviour that holds, or fails by throwing.</summary>
public sealed record Law(string Name, Action Check, bool Slow = false, int Most = Runner.Most, int Keeps = Runner.Keeps, double Within = Runner.Within, bool Timed = false) {
    /// <summary>What it may take, with room for the garbage that lies while it measures time, in MiB.</summary>
    public int Bound => Timed ? Most + Runner.Garbage : Most;
}

/// <summary>Marks a static, parameterless method as a law.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LawAttribute(string name) : Attribute {
    public string Name { get; } = name;
    public bool Slow { get; init; }
    /// <summary>The memory it may take above what was held when it began, in MiB.</summary>
    public int Most { get; init; } = Runner.Most;
    /// <summary>The memory it may leave behind, in MiB: a graphics driver stays loaded once a device was opened.</summary>
    public int Keeps { get; init; } = Runner.Keeps;
    /// <summary>The time it may take, in seconds.</summary>
    public double Within { get; init; } = Runner.Within;
    /// <summary>
    /// It measures time in this process, such as frames or the cost of a call. A collection stops every thread, so the runner forces none
    /// while it runs, and judges its memory with <see cref="Runner.Garbage"/> more. What it keeps is judged as any law's.
    /// </summary>
    public bool Timed { get; init; }
}

/// <summary>Marks a static method returning <c>IEnumerable&lt;Law&gt;</c>: laws made from data, one per vector.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LawSourceAttribute : Attribute;

/// <summary>Reserve "not run: reason" for a missing prerequisite detected by a law.</summary>
public sealed class LawFailure(string message) : Exception(message) {
    const string Prefix = "not run: ";
    public bool NotRun => Message.StartsWith(Prefix, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(Message[Prefix.Length..]);
}

public static class Runner {
    // The runner shares its machine with other agents and a game, so each law's memory is bounded, and a law that takes or keeps too
    // much fails by its own name, whatever ran before it. Measured by --memory on 2026-12-19 on Windows and
    // Linux: half the laws take 2 MiB or less, and all but sixteen under 53. One that names a bound has half again the most it took, alone or not,
    // but for the laws of the runner itself, which take what they mean to.

    /// <summary>What one law may hold above what the process held when it began, unless it names more (<see cref="LawAttribute.Most"/>), in MiB.</summary>
    public const int Most = 80;
    /// <summary>What one law may leave behind that no collection frees, unless it names more (<see cref="LawAttribute.Keeps"/>), in MiB.</summary>
    public const int Keeps = 24;
    /// <summary>The garbage that may lie while a law that measures time runs, in MiB: the collector lets up to the processor's last cache lie, 96 on one of our machines.</summary>
    public const int Garbage = 128;
    /// <summary>What all the laws may leave behind between them, in MiB: compiled fixtures that several share, and code.</summary>
    public const int Kept = 128;
    /// <summary>
    /// How long one law may run, unless it names more (<see cref="LawAttribute.Within"/>), in seconds. It is there to end a hang, not to
    /// judge speed, so a law names more when it takes over a third of this on an idle machine: others are slower, or busy.
    /// </summary>
    public const double Within = 60;
    /// <summary>What a law may leave uncollected before the runner collects for the next one, in bytes.</summary>
    const long Slack = 2L << 20;

    /// <summary>
    /// Runs every law whose name contains any filter argument (all laws without one).
    /// <c>--law name</c> selects the law of exactly that name, beside what the filters select.
    /// <c>--fast</c> reports and skips slow laws unless a required prefix covers them.
    /// <c>--require prefix</c> demands that selected laws under that prefix exist and run.
    /// <c>--memory</c> also prints what each law and fixture took and kept, beside its bounds.
    /// <c>--list</c> prints the names only.
    /// <c>--first-failure</c> ends the run with the first law that fails, which is all that planting asks.
    /// <c>--again name seed</c> runs a random law's programs of one seed, and <c>--soak minutes [name ...]</c> new ones until the time is up (Seeds.cs).
    /// <c>--plant [--jobs n] [--retry] [word ...]</c> says which small bugs the laws notice (Planting.cs).
    /// <c>--write-vectors</c> rewrites the generated positive vectors under spec/vectors (see Vectors.cs).
    /// </summary>
    public static int Main(string[] args) {
        if (args is ["--write-vectors"]) {
            var written = VectorFiles.WriteGenerated();
            Console.WriteLine($"wrote {written} generated vector files under {Paths.Vectors}");
            return 0;
        }
        _ = Scratch.Run;  // before any law, and before the lists of laws, so nothing finds the machine's temporary directory
        switch (args) {
            case ["--again", var law, var seed]: return Seeds.RunAgain(law, seed);
            case ["--soak", var minutes, .. var names]: return Seeds.Soak(minutes, names);
            case ["--plant", .. var what]: return Planting.Run(what);
        }
        return Run(args, Discover(), Console.Out);
    }

    /// <summary>The law that runs now.</summary>
    internal static string? Current { get; private set; }

    /// <param name="notice">How long a law runs before it is named, or <see cref="Watch.Notice"/>.</param>
    /// <param name="end">Ends this run from inside a law that passed its bound: the process, unless a law of the runner stands something in.</param>
    internal static int Run(string[] args, IEnumerable<Law> laid, TextWriter output, Meter? meter = null, TimeSpan? notice = null, Action? end = null) {
        var discovered = laid.ToList();
        output = TextWriter.Synchronized(output);
        end ??= () => {
            Descendants.End();
            Environment.Exit(1);
        };
        meter ??= Meter.Own;
        var fast = false;
        var list = false;
        var first = false;
        var figures = false;
        var filters = new List<string>();
        var named = new List<string>();
        var required = new List<string>();
        var without = new List<string>();
        for (var i = 0; i < args.Length; i++) {
            var arg = args[i];
            if (arg == "--fast") {
                fast = true;
            } else if (arg == "--list") {
                list = true;
            } else if (arg == "--first-failure") {
                first = true;
            } else if (arg == "--memory") {
                figures = true;
            } else if (arg == "--require") {
                if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal)) {
                    output.WriteLine("FAIL --require needs a law name prefix, for example --require gpu/");
                    return 1;
                }
                required.Add(args[i]);
            } else if (arg == "--without" && i + 1 < args.Length) {
                without.Add(args[++i]);
            } else if (arg == "--law") {
                if (++i == args.Length || !discovered.Any(l => l.Name == args[i])) {
                    output.WriteLine($"FAIL --law needs a law's whole name{(i < args.Length ? $", and none is '{args[i]}'" : "")}; run with --list to see the names");
                    return 1;
                }
                named.Add(args[i]);
            } else if (arg.StartsWith("--", StringComparison.Ordinal)) {
                output.WriteLine($"FAIL unexpected option {arg}; use --fast, --list, --memory, --first-failure, --law name, --without prefix, --require prefix or --write-vectors alone");
                return 1;
            } else {
                filters.Add(arg);
            }
        }
        var laws = discovered
            .Where(l => (filters.Count == 0 && named.Count == 0) || named.Contains(l.Name) || filters.Any(f => l.Name.Contains(f, StringComparison.Ordinal)))
            .Where(l => !without.Any(w => l.Name.StartsWith(w, StringComparison.Ordinal)))
            .OrderBy(l => l.Name, StringComparer.Ordinal)
            .ToList();
        var duplicate = laws.GroupBy(l => l.Name).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) {
            output.WriteLine($"FAIL two laws are named '{duplicate.Key}'; give each law its own name");
            return 1;
        }
        if (laws.Count == 0) {
            output.WriteLine("FAIL no law matches; run with --list to see the names");
            return 1;
        }
        foreach (var prefix in required) {
            if (!laws.Any(l => l.Name.StartsWith(prefix, StringComparison.Ordinal))) {
                output.WriteLine($"FAIL no selected law starts with required prefix '{prefix}'; check the filters with --list");
                return 1;
            }
        }
        if (list) {
            foreach (var law in laws) {
                output.WriteLine(law.Name);
            }
            return 0;
        }
        var failed = 0;
        var notRun = 0;
        var skipped = 0;
        var outer = Current;  // a law of the runner runs laws
        var total = Stopwatch.StartNew();
        var start = meter.Settled();
        var (floor, largest) = (start, (Name: "none", Took: 0L, Most));
        static long MiB(long bytes) => bytes + (1 << 19) >> 20;
        foreach (var law in laws) {
            if (first && failed > 0) {
                break;
            }
            var mustRun = required.Any(p => law.Name.StartsWith(p, StringComparison.Ordinal));
            if (fast && law.Slow && !mustRun) {
                skipped++;
                output.WriteLine($"skip {law.Name} (slow)");
                continue;
            }
            Current = law.Name;
            // A slow law is where time is measured, so it says what else the machine did; a failure does, whatever the law.
            var around = new Circumstances(law.Slow);
            var clock = Stopwatch.StartNew();
            var known = meter.Fixtures.Count;
            // What was only passing through when the last law ended is gone by now, and the level falls with it.
            floor = Math.Min(floor, meter.Held);
            var watch = new Watch(law.Name, law.Within, notice ?? Watch.Notice, output, spent => {
                output.WriteLine($"FAIL {law.Name} ({spent.TotalMilliseconds:0.0} ms): it has run {spent.TotalSeconds:0.#} s, and its bound is {law.Within:0.#}; find where it waits, or give it a larger Within and say why. Nothing can stop a law inside the runner, so the run ends here{around.Said()}");
                var reached = laws.IndexOf(law);
                output.WriteLine($"{reached - failed - notRun - skipped} of {laws.Count} laws hold, {failed + 1} failed, {notRun} not run, {skipped} skipped, {laws.Count - reached - 1} not reached ({total.Elapsed.TotalMilliseconds:0} ms)");
                output.Flush();
                end();
            });
            var (took, aside, thrown) = meter.Watch(floor, law.Check, sweeps: !law.Timed);
            watch.Dispose();
            if (watch.Passed) {
                return 1;
            }
            var left = 0L;
            if (took > largest.Took) {
                largest = (law.Name, took, law.Bound);
            }
            // The floor a law is measured from already holds what the fixtures it asked for keep, and they answer for that themselves.
            var began = floor + aside;
            floor = began;
            if (meter.Held - floor > Slack) {
                var settled = meter.Settled();
                (left, floor) = (settled - floor, settled);
            }
            try {
                if (Desktop.Mine) {
                    Desktop.LetGo();
                    throw new LawFailure($"it still has the desktop; dispose its turn, on the thread that took it{(thrown is null ? "" : $" (and it failed: {thrown.Message})")}");
                }
                if (thrown is not null) {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(thrown);
                }
                // Planting runs several of these at once, and what it asks is what the laws make of a bug, not of the collector.
                if (Planting.Asks) {
                    (took, left, aside) = (0, 0, 0);
                    known = meter.Fixtures.Count;
                }
                if (took > (long)law.Bound << 20) {
                    throw new LawFailure($"it took {MiB(took)} MiB above the {MiB(began)} it began with, and its bound is {law.Bound}; bound what it makes, or give it a larger Most and say why");
                }
                if (left > (long)law.Keeps << 20) {
                    throw new LawFailure($"it leaks: {MiB(left)} MiB stay held after it, and its bound is {law.Keeps}; free what it makes, or give it a larger Keeps and say why");
                }
                foreach (var f in meter.Fixtures.Skip(known)) {
                    if (f.Took > (long)f.Most << 20) {
                        throw new LawFailure($"the fixture '{f.Name}', which it was the first to ask for, took {MiB(f.Took)} MiB to make, and its bound is {f.Most}; bound what it makes, or give it a larger most and say why");
                    }
                    if (f.Kept > (long)f.Keeps << 20) {
                        throw new LawFailure($"the fixture '{f.Name}', which it was the first to ask for, keeps {MiB(f.Kept)} MiB, and its bound is {f.Keeps}; free what making it uses, or give it a larger keeps and say why");
                    }
                }
                if (left + aside > 0 && floor - start > (long)Kept << 20) {
                    throw new LawFailure($"the laws so far keep {MiB(floor - start)} MiB between them, {MiB(left + aside)} of it since this one, and the bound is {Kept}; find what holds it");
                }
                output.WriteLine($"pass {law.Name} ({clock.Elapsed.TotalMilliseconds:0.0} ms){(law.Slow ? around.Said() : "")}");
            } catch (LawFailure e) when (e.NotRun && !mustRun) {
                notRun++;
                output.WriteLine($"{law.Name} ({clock.Elapsed.TotalMilliseconds:0.0} ms): {e.Message.ReplaceLineEndings(" | ")}");
            } catch (Exception e) {
                failed++;
                var failure = e is LawFailure ? e.Message : $"{e.GetType().Name}: {e.Message}";
                output.WriteLine($"FAIL {law.Name} ({clock.Elapsed.TotalMilliseconds:0.0} ms): {failure.ReplaceLineEndings(" | ")}{around.Said()}");
            }
            // A law that did not run took nothing that says anything of its bound.
            if (figures && thrown is not LawFailure { NotRun: true }) {
                output.WriteLine($"memory of {law.Name}: took {MiB(took)} of {law.Bound}, keeps {MiB(left)} of {law.Keeps}");
            }
        }
        Current = outer;
        // The process's own bound follows from the others: what it began with, what all may keep, the largest law, and a fixture made while it holds that.
        var whole = start + ((long)Kept + laws.Max(l => l.Bound) + meter.Fixtures.Select(f => f.Most).DefaultIfEmpty(0).Max() << 20);
        output.WriteLine($"memory: {MiB(Math.Max(start, meter.Highest))} MiB at most of {MiB(whole)}; began with {MiB(start)}, keeps {MiB(floor - start)} of {Kept}; the largest law took {MiB(largest.Took)} of {largest.Most} ({largest.Name})");
        if (meter.Fixtures.Count > 0) {
            output.WriteLine($"fixtures, as MiB taken and kept: {string.Join(", ", meter.Fixtures.OrderByDescending(f => f.Took).Select(f => $"{f.Name} {MiB(f.Took)} and {MiB(f.Kept)}"))}");
        }
        if (figures) {
            foreach (var f in meter.Fixtures) {
                output.WriteLine($"memory of the fixture '{f.Name}': took {MiB(f.Took)} of {f.Most}, keeps {MiB(f.Kept)} of {f.Keeps}");
            }
        }
        var passed = laws.Count - failed - notRun - skipped;
        output.WriteLine($"{passed} of {laws.Count} laws hold, {failed} failed, {notRun} not run, {skipped} skipped ({total.Elapsed.TotalMilliseconds:0} ms)");
        if (skipped == laws.Count) {
            output.WriteLine("FAIL no law left after skipping slow laws; run without --fast");
            return 1;
        }
        return failed == 0 ? 0 : 1;
    }

    internal static IEnumerable<Law> Discover() {
        foreach (var type in typeof(Runner).Assembly.GetTypes()) {
            foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)) {
                if (method.GetCustomAttribute<LawAttribute>() is { } law) {
                    var m = method;
                    yield return new Law(law.Name, () => Invoke(m), law.Slow, law.Most, law.Keeps, law.Within, law.Timed);
                } else if (method.GetCustomAttribute<LawSourceAttribute>() is not null) {
                    foreach (var made in (IEnumerable<Law>)method.Invoke(null, null)!) {
                        yield return made;
                    }
                }
            }
        }
    }

    static void Invoke(MethodInfo method) {
        try {
            method.Invoke(null, null);
        } catch (TargetInvocationException e) when (e.InnerException is not null) {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
        }
    }
}

/// <summary>Assertions that fail with the reason in words.</summary>
public static class Assert {
    public static void True(bool condition, string because) {
        if (!condition) {
            throw new LawFailure(because);
        }
    }

    public static void Equal<T>(T expected, T actual, string what) {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) {
            throw new LawFailure($"{what}: expected {expected}, got {actual}");
        }
    }

    public static void Bytes(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, string what) {
        if (expected.SequenceEqual(actual)) {
            return;
        }
        var at = 0;
        while (at < expected.Length && at < actual.Length && expected[at] == actual[at]) {
            at++;
        }
        throw new LawFailure($"{what}: bytes differ at offset {at} (expected {expected.Length} bytes, got {actual.Length})");
    }

    /// <summary>Runs <paramref name="action"/> and requires a refusal with <paramref name="code"/>.</summary>
    public static Formats.Refusal Refuses(string code, Action action, string what) {
        try {
            action();
        } catch (Formats.Refusal r) {
            if (r.Code != code) {
                throw new LawFailure($"{what}: expected refusal {code}, got {r.Code}: {r.Message}");
            }
            return r;
        }
        throw new LawFailure($"{what}: expected refusal {code}, but it was accepted");
    }
}

/// <summary>Where vNext's files are, found from the running assembly.</summary>
public static class Paths {
    public static string Root { get; } = FindRoot();
    public static string Spec => Path.Combine(Root, "spec");
    public static string Vectors => Path.Combine(Root, "spec", "vectors");
    public static string PirFixtures => Path.Combine(Root, "bootstrap", "Pir", "fixtures");

    static string FindRoot() {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent) {
            if (File.Exists(Path.Combine(dir.FullName, "vNext.slnx"))) {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException($"no vNext.slnx above {AppContext.BaseDirectory}; run the laws from experimental/vNext");
    }
}
