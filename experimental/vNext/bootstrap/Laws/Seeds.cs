using System.Diagnostics;
using System.Globalization;

namespace Puck.Laws;

/// <summary>
/// The laws that try random programs, each from a seed. Every one has a law of its name with a fixed seed, the same for everybody, and
/// another, <c>name-new</c>, that takes a new seed in every run and says which, so each gate on each machine tries programs nobody has.
/// <c>--again name seed</c> runs one again; <c>--soak minutes [name ...]</c> goes on with new seeds for as long as it is told to.
/// </summary>
public static class Seeds {
    /// <param name="Name">The law it belongs to.</param>
    /// <param name="Round">Some programs of a seed, about a second of them.</param>
    sealed record Seeded(string Name, Action<int> Round, int Most = Runner.Most, int Keeps = Runner.Keeps);

    static readonly Seeded[] All = [
        new("x86/programs", seed => X64Programs.Differ(40, seed)),
        new("x86/forms", seed => X64Forms.Run(seed, 2), GpuValueLaws.Judging),
        new("front/proofs-hold", seed => SourcePrograms.Check(20, seed)),
        new("front/flow", seed => FlowLaws.Run(30, seed)),
        new("spirv/values", seed => GpuValueLaws.Emitted(seed, 0, 3), GpuValueLaws.Judging),
        new("gpu/values", seed => GpuValueLaws.OnDevice(seed, 0, 4), GpuValueLaws.Judging + 48, 48),
        new("node/save-life", seed => NodeLaws.SaveLife(seed, 9), 160, 48),
        new("stub/life", seed => StubLaws.Life(seed, 2, 20)),
    ];

    /// <summary>Under a million, so that a person can copy it.</summary>
    static int New() => Random.Shared.Next(1_000_000);

    static string Again(string name, int seed) => $"dotnet run --project experimental/vNext/bootstrap/Laws -c Release -- --again {name} {seed}";

    static void Try(Seeded s, int seed) {
        try {
            s.Round(seed);
        } catch (LawFailure f) when (f.NotRun) {
            throw;
        } catch (Exception e) {
            throw new LawFailure($"seed {seed}; run it again with '{Again(s.Name, seed)}': {(e is LawFailure ? e.Message : e.ToString())}");
        }
    }

    [LawSource]
    public static IEnumerable<Law> Laws() => Planting.Asks ? [] : All.Select(s => new Law($"{s.Name}-new", () => {
        var seed = New();
        Console.WriteLine($"{s.Name}-new: seed {seed}");
        Try(s, seed);
    }, false, s.Most, s.Keeps));

    /// <summary>One round of one law with the seed given.</summary>
    internal static int RunAgain(string name, string seed) {
        if (All.FirstOrDefault(s => s.Name == name || $"{s.Name}-new" == name) is not { } one || !int.TryParse(seed, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) {
            Console.WriteLine($"FAIL --again takes a law and its seed; the laws are {string.Join(", ", All.Select(s => s.Name))}");
            return 1;
        }
        try {
            one.Round(n);
        } catch (LawFailure f) {
            Console.WriteLine($"FAIL {name}, seed {n}: {f.Message}");
            return 1;
        }
        Console.WriteLine($"pass {name}, seed {n}");
        return 0;
    }

    /// <summary>New seeds, a round of each law in turn, until the minutes are up or five have failed.</summary>
    internal static int Soak(string minutes, string[] names) {
        var some = All.Where(s => names.Length == 0 || names.Any(n => s.Name.Contains(n, StringComparison.Ordinal))).ToList();
        if (some.Count == 0 || !double.TryParse(minutes, NumberStyles.Float, CultureInfo.InvariantCulture, out var most) || most <= 0) {
            Console.WriteLine($"FAIL --soak takes minutes and any of {string.Join(", ", All.Select(s => s.Name))}");
            return 1;
        }
        var (clock, told, failed) = (Stopwatch.StartNew(), 0.0, 0);
        var rounds = some.ToDictionary(s => s.Name, _ => 0);
        var quiet = new StringWriter();
        var console = Console.Out;
        while (clock.Elapsed.TotalMinutes < most && failed < 5 && some.Count > 0) {
            foreach (var s in some.ToList()) {
                var seed = New();
                Console.SetOut(quiet);  // each round says what it did, and a soak does thousands
                try {
                    Try(s, seed);
                    rounds[s.Name]++;
                } catch (LawFailure f) when (f.NotRun) {
                    console.WriteLine($"{s.Name}: {f.Message}");
                    some.Remove(s);
                } catch (LawFailure f) {
                    failed++;
                    console.WriteLine($"FAIL {s.Name}: {f.Message}");
                } finally {
                    Console.SetOut(console);
                    quiet.GetStringBuilder().Clear();
                }
            }
            if (clock.Elapsed.TotalMinutes >= told + 1 || clock.Elapsed.TotalMinutes >= most) {
                told = clock.Elapsed.TotalMinutes;
                console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{told:0.0} min: {string.Join(", ", rounds.Select(r => $"{r.Key} {r.Value}"))} rounds, {failed} failed"));
            }
        }
        return failed > 0 || rounds.Values.Sum() == 0 ? 1 : 0;
    }
}
