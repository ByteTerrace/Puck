using System.Diagnostics;
using System.Reflection;

namespace Puck.Laws;

/// <summary>A law: a named statement about vNext's behaviour that holds, or fails by throwing.</summary>
public sealed record Law(string Name, Action Check, bool Slow = false, bool Alone = false, double Within = Runner.Within);

/// <summary>Marks a static, parameterless method as a law.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LawAttribute(string name) : Attribute {
    public string Name { get; } = name;
    public bool Slow { get; init; }
    /// <summary>Needs the desktop or measures performance. Run without other laws.</summary>
    public bool Alone { get; init; }
    /// <summary>The time it may take, in seconds.</summary>
    public double Within { get; init; } = Runner.Within;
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
    /// <summary>
    /// How long one law may run, unless it names more (<see cref="LawAttribute.Within"/>), in seconds. It is there to end a hang, not to
    /// judge speed, so a law names more when it takes over a third of this on an idle machine: others are slower, or busy.
    /// </summary>
    public const double Within = 60;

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
            case ["--plant", .. var what]:
                try { return Planting.Run(what); }
                catch (LawFailure e) { Console.WriteLine($"FAIL {e.Message}"); return 1; }
        }
        if (Planting.Check() is { } refused) {
            Console.WriteLine($"FAIL source refused: {refused}");
            return 1;
        }
        return Run(args, Discover(), Console.Out);
    }

    internal static string? Current => Watch.Current?.Name;

    internal static int Run(string[] args, IEnumerable<Law> laid, TextWriter output, TimeSpan? notice = null) {
        var discovered = laid.ToList();
        int Fail(string reason) {
            output.WriteLine($"FAIL {reason}");
            return 1;
        }

        var (fast, list, first) = (false, false, false);
        var (filters, named) = (new List<string>(), new HashSet<string>());
        var (required, without) = (new List<string>(), new List<string>());
        for (var i = 0; i < args.Length; i++) {
            var arg = args[i];
            switch (arg) {
                case "--fast": fast = true; break;
                case "--list": list = true; break;
                case "--first-failure": first = true; break;
                case "--law" or "--require" or "--without":
                    if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
                        return Fail($"{arg} needs a law name{(arg == "--law" ? "" : " prefix")}");
                    if (arg == "--require") required.Add(args[i]);
                    else if (arg == "--without") without.Add(args[i]);
                    else if (discovered.Any(l => l.Name == args[i])) named.Add(args[i]);
                    else return Fail($"--law needs a whole name, and none is '{args[i]}'");
                    break;
                default:
                    if (arg.StartsWith("--", StringComparison.Ordinal)) return Fail($"unexpected option {arg}");
                    filters.Add(arg);
                    break;
            }
        }
        var laws = discovered
            .Where(l => (filters.Count == 0 && named.Count == 0) || named.Contains(l.Name) || filters.Any(f => l.Name.Contains(f, StringComparison.Ordinal)))
            .Where(l => !without.Any(w => l.Name.StartsWith(w, StringComparison.Ordinal)))
            .OrderBy(l => l.Name, StringComparer.Ordinal)
            .ToList();
        if (laws.GroupBy(l => l.Name).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
            return Fail($"two laws are named '{duplicate.Key}'");
        if (laws.Count == 0) return Fail("no law matches; run with --list to see the names");
        foreach (var prefix in required) {
            if (!laws.Any(l => l.Name.StartsWith(prefix, StringComparison.Ordinal)))
                return Fail($"no selected law starts with required prefix '{prefix}'");
        }
        if (list) {
            foreach (var law in laws) output.WriteLine(law.Name);
            return 0;
        }
        bool Required(Law law) => required.Any(p => law.Name.StartsWith(p, StringComparison.Ordinal));
        var total = Stopwatch.StartNew();
        var skipped = laws.Where(l => fast && l.Slow && !Required(l)).ToList();
        var pending = new Queue<Law>(laws.Except(skipped).OrderBy(l => l.Alone).ThenByDescending(l => l.Within).ThenByDescending(l => l.Slow));
        var running = new List<Watch>();
        var absent = new List<string>();
        var unreached = new List<string>();
        var (passed, failed) = (0, 0);
        var timeout = false;
        // Laws also run their own compiler builds, processes and node threads.
        var lanes = Math.Clamp(Environment.ProcessorCount, 2, 12);
        while (true) {
            while ((!first || failed == 0) && running.Count < lanes && pending.TryPeek(out var next)
                && (running.Count == 0 || !next.Alone && !running[0].Law.Alone)) {
                running.Add(new Watch(pending.Dequeue(), notice ?? TimeSpan.FromSeconds(20)));
            }
            if (running.Count == 0) break;
            Task.WaitAny([.. running.Select(w => w.Work)], 100);
            foreach (var watch in running.ToArray()) {
                var law = watch.Law;
                var done = watch.Work.IsCompleted;
                var took = watch.Elapsed(output);
                var late = took.TotalSeconds >= law.Within;
                if (!done && !late) continue;

                running.Remove(watch);
                watch.TimedOut = late;
                timeout |= late;
                var line = $"{law.Name} ({took.TotalMilliseconds:0.0} ms)";
                var error = late ? new LawFailure($"time limit of {law.Within:0.###} s exceeded")
                    : watch.Work.IsCanceled ? new TaskCanceledException(watch.Work) : watch.Work.Exception?.InnerException;
                if (error is null) {
                    passed++;
                    output.WriteLine($"pass {line}");
                } else if (error is Desktop.Blocked) {
                    unreached.Add(law.Name);
                } else if (error is LawFailure { NotRun: true } && !Required(law)) {
                    absent.Add($"{line}: {error.Message.ReplaceLineEndings(" | ")}");
                } else {
                    failed++;
                    var why = error is LawFailure ? error.Message : $"{error.GetType().Name}: {error.Message}";
                    output.WriteLine($"FAIL {line}: {why.ReplaceLineEndings(" | ")}");
                }
            }
        }
        foreach (var law in skipped) output.WriteLine($"skip {law.Name} (slow)");
        foreach (var line in absent) output.WriteLine(line);
        unreached.AddRange(pending.Select(l => l.Name));
        var missed = unreached.Count == 0 ? "" : $", {unreached.Count} not reached";
        output.WriteLine($"{passed} of {laws.Count} laws hold, {failed} failed, {absent.Count} not run, {skipped.Count} skipped{missed} ({total.Elapsed.TotalMilliseconds:0} ms)");
        if (unreached.Count != 0) output.WriteLine($"NOT REACHED: {string.Join(", ", unreached)}");
        if (skipped.Count == laws.Count) return Fail("no law left after skipping slow laws; run without --fast");
        if (timeout && Current is null) {
            // A native call cannot be interrupted. Only now is it safe to end the programs still running.
            output.Flush();
            Descendants.End();
            Environment.Exit(1);
        }
        return failed == 0 && unreached.Count == 0 ? 0 : 1;
    }

    internal static IEnumerable<Law> Discover() {
        foreach (var type in typeof(Runner).Assembly.GetTypes()) {
            foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)) {
                if (method.GetCustomAttribute<LawAttribute>() is { } law) {
                    yield return new Law(law.Name, method.CreateDelegate<Action>(), law.Slow, law.Alone, law.Within);
                } else if (method.GetCustomAttribute<LawSourceAttribute>() is not null) {
                    foreach (var made in (IEnumerable<Law>)method.Invoke(null, null)!) {
                        yield return made;
                    }
                }
            }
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
