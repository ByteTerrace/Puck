using System.Diagnostics;

namespace Puck.Compiler;

/// <summary>
/// Whether the code of <c>src/compiler</c> for the upper target makes the same seed as its code for Zen 2, which is what <c>puckc</c> runs everywhere else. Another process
/// reads the sources with that code and makes all of the seed, taking nothing from the build cache, so the two never see what the other one found.
/// </summary>
/// <remarks>
/// That process begins at once with the code that an earlier run left, beside the one that makes the seed here. What it makes counts only if that code is, byte for byte,
/// what this compiler makes now. Otherwise it begins again with the right one.
/// </remarks>
sealed class UpperSeed : IDisposable {
    readonly string folder;
    readonly Stopwatch since = Stopwatch.StartNew();
    byte[]? runs;
    Process? process;
    /// <summary>What the other process prints. It is shown only if its answer counts and is wrong.</summary>
    Task<string>[] prints = [];

    static string FolderOf(string tree) => Path.Combine(tree, "out", "seed");
    string Code => Path.Combine(folder, "upper.code");
    string Made => Path.Combine(folder, "by-upper.code");
    static string FunctionsOf(string seed) => Path.ChangeExtension(seed, ".functions");

    /// <param name="likely">Whether the seed may come out as it is, so that beginning now is worth it.</param>
    public UpperSeed(string tree, bool likely) {
        folder = FolderOf(tree);
        if (likely && File.Exists(Code)) Begin(File.ReadAllBytes(Code));
    }

    /// <summary>Leaves the code for the upper target to the next run.</summary>
    public static void Keep(string tree, Front.Seedling upper) {
        Directory.CreateDirectory(FolderOf(tree));
        Files.Whole(Path.Combine(FolderOf(tree), "upper.code"), upper.Code);
    }

    /// <summary>What the other process does: it reads with the code that it was started with, and leaves the seed that it makes in <paramref name="made"/>.</summary>
    public static int Make(string tree, string made) {
        // Its instructions on 64 bytes run nowhere else yet. The last name is the one at fault if this process ends here.
        if (Halves.Wrong(name => Console.Write($"{name} ")) is { } wrong) {
            Console.WriteLine(wrong);
            return 1;
        }
        Console.WriteLine();
        var (seed, _) = Front.Grow(tree, null, false);
        File.WriteAllLines(FunctionsOf(made), seed.Functions);
        File.WriteAllBytes(made, seed.Code);
        return 0;
    }

    void Begin(byte[] code) {
        runs = code;
        File.Delete(Made);
        File.Delete(FunctionsOf(Made));
        var start = MachineTrials.Itself(typeof(UpperSeed).Assembly.Location, ["seed", Code, Made]);
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        process = Process.Start(start)!;
        prints = [process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync()];
    }

    /// <summary>Ends the other process, whose answer nobody needs.</summary>
    public void Leave() {
        if (process is null) return;
        if (!process.HasExited) process.Kill(true);
        process.WaitForExit();
        Task.WaitAll(prints);
        process.Dispose();
        process = null;
    }

    public void Dispose() => Leave();

    /// <summary>Whether <paramref name="upper"/>, the code of the same functions for the upper target, makes <paramref name="seed"/> too. If not, the files stay for a look.</summary>
    public bool Agrees(Front.Seedling seed, Front.Seedling upper, Action<string> say, Action<string> wrong) {
        // Code with a mistake may never end.
        var most = 5 * since.Elapsed + TimeSpan.FromMinutes(1);
        if (process is null || !upper.Code.AsSpan().SequenceEqual(runs)) {
            Leave();
            Directory.CreateDirectory(folder);
            Files.Whole(Code, upper.Code);
            Begin(upper.Code);
        }
        var others = seed.Others(upper);
        var how = $"{others.Length} of its {seed.Functions.Length:N0} functions have other code there, and making a seed need not run each of them{(others.Length > 0 ? $": {string.Join(", ", others.Take(12))}{(others.Length > 12 ? " and more" : "")}" : "")}";
        var what = !process!.WaitForExit(most) ? $"was not done after {most.TotalSeconds:0} s"
            : process.ExitCode != 0 || !File.Exists(Made) ? $"ended with code {process.ExitCode} and made no seed"
            : seed.Apart(new(File.ReadAllBytes(Made), File.ReadAllLines(FunctionsOf(Made)))) is { } apart ? $"makes another seed: {apart}" : null;
        Leave();
        var ours = Path.Combine(folder, "by-baseline.code");
        if (what is null) {
            foreach (var seen in new[] { Made, ours }) {
                File.Delete(seen);
                File.Delete(FunctionsOf(seen));
            }
            say($"The compiler's code for the upper target makes the same bytes. {how}.");
            return true;
        }
        File.WriteAllBytes(ours, seed.Code);
        File.WriteAllLines(FunctionsOf(ours), seed.Functions);
        foreach (var printed in prints.Select(p => p.Result.Trim()).Where(p => p.Length > 0)) wrong(printed);
        wrong($"puckc: the compiler's code for the upper target {what}. {how}.");
        wrong($"puckc: that code is {Code}; the seed that the code for Zen 2 makes is {ours}{(File.Exists(Made) ? $", and the other one is {Made}" : "")}. Beside each seed lies a list of its functions.");
        return false;
    }
}
