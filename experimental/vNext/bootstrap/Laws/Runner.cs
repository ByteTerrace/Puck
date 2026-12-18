using System.Diagnostics;
using System.Reflection;

namespace Puck.Laws;

/// <summary>A law: a named statement about vNext's behaviour that holds, or fails by throwing.</summary>
public sealed record Law(string Name, Action Check);

/// <summary>Marks a static, parameterless method as a law.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LawAttribute(string name) : Attribute {
    public string Name { get; } = name;
}

/// <summary>Marks a static method returning <c>IEnumerable&lt;Law&gt;</c>: laws made from data, one per vector.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LawSourceAttribute : Attribute;

/// <summary>A law's failure, with the reason in words.</summary>
public sealed class LawFailure(string message) : Exception(message);

public static class Runner {
    /// <summary>
    /// Runs every law whose name contains each filter argument (all laws without one). Prints one line per law,
    /// then a count; exits 1 if any law failed or none matched. <c>--list</c> prints the names only.
    /// <c>--write-vectors</c> rewrites the generated positive vectors under spec/vectors (see Vectors.cs).
    /// </summary>
    public static int Main(string[] args) {
        var list = args.Contains("--list");
        if (args.Contains("--write-vectors")) {
            var written = VectorFiles.WriteGenerated();
            Console.WriteLine($"wrote {written} generated vector files under {Paths.Vectors}");
            return 0;
        }
        var filters = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
        var laws = Discover()
            .Where(l => filters.All(f => l.Name.Contains(f, StringComparison.Ordinal)))
            .OrderBy(l => l.Name, StringComparer.Ordinal)
            .ToList();
        var duplicate = laws.GroupBy(l => l.Name).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) {
            Console.WriteLine($"FAIL two laws are named '{duplicate.Key}'; give each law its own name");
            return 1;
        }
        if (laws.Count == 0) {
            Console.WriteLine("FAIL no law matches; run with --list to see the names");
            return 1;
        }
        if (list) {
            foreach (var law in laws) {
                Console.WriteLine(law.Name);
            }
            return 0;
        }
        var failed = 0;
        var total = Stopwatch.StartNew();
        foreach (var law in laws) {
            var clock = Stopwatch.StartNew();
            string? failure = null;
            try {
                law.Check();
            } catch (Exception e) {
                failure = e is LawFailure ? e.Message : $"{e.GetType().Name}: {e.Message}";
            }
            var ms = clock.Elapsed.TotalMilliseconds;
            if (failure is null) {
                Console.WriteLine($"pass {law.Name} ({ms:0.0} ms)");
            } else {
                failed++;
                Console.WriteLine($"FAIL {law.Name} ({ms:0.0} ms): {failure.ReplaceLineEndings(" | ")}");
            }
        }
        Console.WriteLine($"{laws.Count - failed} of {laws.Count} laws hold, {failed} failed ({total.Elapsed.TotalMilliseconds:0} ms)");
        return failed == 0 ? 0 : 1;
    }

    static IEnumerable<Law> Discover() {
        foreach (var type in typeof(Runner).Assembly.GetTypes()) {
            foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)) {
                if (method.GetCustomAttribute<LawAttribute>() is { } law) {
                    var m = method;
                    yield return new Law(law.Name, () => Invoke(m));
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
