using System.Diagnostics;
using System.Reflection;

namespace Puck.Laws;

/// <summary>A law: a named statement about vNext's behaviour that holds, or fails by throwing.</summary>
public sealed record Law(string Name, Action Check, bool Slow = false);

/// <summary>Marks a static, parameterless method as a law.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LawAttribute(string name) : Attribute {
    public string Name { get; } = name;
    public bool Slow { get; init; }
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
    /// The most private memory the runner may ever hold, in bytes: it shares its machine with other agents and a game. The
    /// law that takes it past this fails by name, and the managed heap alone can never pass 512 MiB (Laws.csproj), so a
    /// runaway law stops itself rather than the machine.
    /// </summary>
    public const long PeakBound = 384L << 20;

    /// <summary>The process's peak so far: private commit on Windows, resident memory on Linux, which keeps no peak of the first.</summary>
    internal static long Peak() {
        if (OperatingSystem.IsWindows()) {
            using var p = Process.GetCurrentProcess();
            return p.PeakPagedMemorySize64;
        }
        var line = File.ReadLines("/proc/self/status").First(l => l.StartsWith("VmHWM:", StringComparison.Ordinal));
        return long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^2], System.Globalization.CultureInfo.InvariantCulture) << 10;
    }

    /// <summary>
    /// Runs every law whose name contains any filter argument (all laws without one).
    /// <c>--fast</c> reports and skips slow laws unless a required prefix covers them.
    /// <c>--require prefix</c> demands that selected laws under that prefix exist and run.
    /// <c>--list</c> prints the names only.
    /// <c>--write-vectors</c> rewrites the generated positive vectors under spec/vectors (see Vectors.cs).
    /// </summary>
    public static int Main(string[] args) {
        if (args is ["--write-vectors"]) {
            var written = VectorFiles.WriteGenerated();
            Console.WriteLine($"wrote {written} generated vector files under {Paths.Vectors}");
            return 0;
        }
        return Run(args, Discover(), Console.Out);
    }

    internal static int Run(string[] args, IEnumerable<Law> discovered, TextWriter output, Func<long>? peak = null) {
        peak ??= Peak;
        var fast = false;
        var list = false;
        var filters = new List<string>();
        var required = new List<string>();
        for (var i = 0; i < args.Length; i++) {
            var arg = args[i];
            if (arg == "--fast") {
                fast = true;
            } else if (arg == "--list") {
                list = true;
            } else if (arg == "--require") {
                if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal)) {
                    output.WriteLine("FAIL --require needs a law name prefix, for example --require gpu/");
                    return 1;
                }
                required.Add(args[i]);
            } else if (arg.StartsWith("--", StringComparison.Ordinal)) {
                output.WriteLine($"FAIL unexpected option {arg}; use --fast, --list, --require prefix or --write-vectors alone");
                return 1;
            } else {
                filters.Add(arg);
            }
        }
        var laws = discovered
            .Where(l => filters.Count == 0 || filters.Any(f => l.Name.Contains(f, StringComparison.Ordinal)))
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
        var total = Stopwatch.StartNew();
        var highest = peak();
        foreach (var law in laws) {
            var mustRun = required.Any(p => law.Name.StartsWith(p, StringComparison.Ordinal));
            if (fast && law.Slow && !mustRun) {
                skipped++;
                output.WriteLine($"skip {law.Name} (slow)");
                continue;
            }
            var clock = Stopwatch.StartNew();
            try {
                law.Check();
                var (before, now) = (highest, peak());
                highest = Math.Max(highest, now);
                if (now > PeakBound && before <= PeakBound) {
                    throw new LawFailure($"it took the runner's peak memory from {before >> 20} to {now >> 20} MiB, and the bound is {PeakBound >> 20}; bound what it makes");
                }
                output.WriteLine($"pass {law.Name} ({clock.Elapsed.TotalMilliseconds:0.0} ms)");
            } catch (LawFailure e) when (e.NotRun && !mustRun) {
                notRun++;
                output.WriteLine($"{law.Name} ({clock.Elapsed.TotalMilliseconds:0.0} ms): {e.Message.ReplaceLineEndings(" | ")}");
            } catch (Exception e) {
                failed++;
                var failure = e is LawFailure ? e.Message : $"{e.GetType().Name}: {e.Message}";
                output.WriteLine($"FAIL {law.Name} ({clock.Elapsed.TotalMilliseconds:0.0} ms): {failure.ReplaceLineEndings(" | ")}");
            }
        }
        output.WriteLine($"peak {peak() >> 20} MiB of {PeakBound >> 20}");
        var passed = laws.Count - failed - notRun - skipped;
        output.WriteLine($"{passed} of {laws.Count} laws hold, {failed} failed, {notRun} not run, {skipped} skipped ({total.Elapsed.TotalMilliseconds:0} ms)");
        if (skipped == laws.Count) {
            output.WriteLine("FAIL no law left after skipping slow laws; run without --fast");
            return 1;
        }
        return failed == 0 ? 0 : 1;
    }

    static IEnumerable<Law> Discover() {
        foreach (var type in typeof(Runner).Assembly.GetTypes()) {
            foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)) {
                if (method.GetCustomAttribute<LawAttribute>() is { } law) {
                    var m = method;
                    yield return new Law(law.Name, () => Invoke(m), law.Slow);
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
