using System.Text.RegularExpressions;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>
/// `puckc states`: plays every world of the checkout and names those that end in another state than <c>spec/states.txt</c> says. A mistake in what the
/// worlds use is a number like any other, and only this comparison hears it: a compiler that makes itself byte for byte can still compile every world wrong.
/// </summary>
static partial class States {
    const string Board = "spec/states.txt";
    /// <summary>Ten minutes at 60 ticks a second. Starting a world takes longer than playing it so far.</summary>
    const ulong Ticks = 36_000;
    /// <summary>For the worlds of a case, which show what they are for in a few seconds.</summary>
    const ulong TicksOfCases = 600;
    /// <summary>Worlds at a time: with an empty cache more of them compile the same modules side by side and take longer.</summary>
    const int Together = 4;

    /// <summary>Prints each difference, and with <paramref name="keep"/> writes the states down. Returns whether all worlds played, and to the states written down.</summary>
    public static bool Say(string home, bool keep, Action<string> say) {
        var folders = Directory.GetDirectories(Path.Combine(home, "worlds")).Order(StringComparer.Ordinal).ToArray();
        var played = folders.AsParallel().AsOrdered().WithDegreeOfParallelism(Together).Select(f => Play(home, f)).ToArray();
        var broken = played.Where(p => p.Code != 0 || p.States.Length == 0).ToArray();
        foreach (var p in broken) say($"{p.World} did not play to its end:\n{p.Said.Trim()}");
        var file = Path.Combine(home, Board);
        var was = (File.Exists(file) ? File.ReadAllLines(file) : []).Where(l => l.Length > 0 && l[0] != '#').ToDictionary(Name, StringComparer.Ordinal);
        var now = played.SelectMany(p => p.States).ToDictionary(Name, StringComparer.Ordinal);
        // A world that did not play has said so already, under the name of its folder.
        var gone = broken.Length > 0 ? [] : was.Keys.Except(now.Keys).ToArray();
        var differ = now.Where(p => was.GetValueOrDefault(p.Key) != p.Value).ToArray();
        foreach (var (world, line) in differ) say(was.TryGetValue(world, out var before) ? $"{world} ends in another state: `{before}` before, `{line}` now" : $"{world} is new: `{line}`");
        foreach (var world in gone) say($"{world} is gone");
        if (broken.Length > 0) return false;
        if (keep) File.WriteAllText(file, $"# What each world holds after {Ticks} ticks with seed 7 and no input, whatever its machine code is: `puckc states --keep` writes this.\n" + string.Concat(now.Values.Order(StringComparer.Ordinal).Select(l => l + "\n")));
        else if (differ.Length + gone.Length == 0) say($"all {now.Count} worlds end in the state that {Board} says");
        foreach (var p in played) Unplayed(p.Said, say);
        return keep || differ.Length + gone.Length == 0;
    }

    /// <summary>Says again what a world on trial says of code in it that is not of the checker in Puck.</summary>
    static void Unplayed(string said, Action<string> say) {
        foreach (var line in said.ReplaceLineEndings("\n").Split('\n').Where(l => l.StartsWith(Both.OfNumbers, StringComparison.Ordinal))) say(line);
    }

    /// <summary>The world that a line is of, with its key if it has one.</summary>
    static string Name(string line) => line[..line.IndexOf(" tick ", StringComparison.Ordinal)];

    /// <summary>
    /// Plays the worlds of each of <paramref name="cases"/> with the code of C# and with that of the checker on trial that this process works with, and names those
    /// that end in another state. Returns whether none does.
    /// </summary>
    public static bool Alike(string home, IReadOnlyList<string> cases, Action<string> say, string? against) {
        if (cases.Count == 0) return true;
        // A store lies deep below its folder, and in that of a checkout some paths would be longer than Windows takes.
        var folder = Directory.CreateTempSubdirectory("puck").FullName;
        var played = cases.AsParallel().AsOrdered().WithDegreeOfParallelism(Together).Select((file, nth) => {
            var (his, own) = (Of(false), Of(true));
            return (Name: Path.GetRelativePath(home, file).Replace('\\', '/'), His: his, Own: own);
            (string World, int Code, string[] States, string Said) Of(bool onTrial) =>
                Play(home, file, Path.Combine(folder, $"{nth}{(onTrial ? 'b' : 'a')}"), ticks: TicksOfCases, onTrial: onTrial, against: against);
        }).ToArray();
        Directory.Delete(folder, true);
        var good = true;
        foreach (var (name, his, own) in played) {
            Unplayed(own.Said, say);
            var ends = true;
            foreach (var (p, by) in new[] { (his, "C#"), (own, "the checker in Puck") }.Where(x => x.Item1.Code != 0 || x.Item1.States.Length == 0)) {
                ends = good = false;
                say($"{name} does not play to its end with the code of {by}:\n{p.Said.Trim()}");
            }
            if (!ends) continue;
            foreach (var world in his.States.Except(own.States).Concat(own.States.Except(his.States)).Select(Name).Distinct()) {
                good = false;
                string End(string[] states) => states.FirstOrDefault(l => Name(l) == world) is { } line ? $"`{line}`" : "there is no such world";
                say($"DIFFERS {name}: {End(his.States)} in C#, and with the code of the checker in Puck {End(own.States)}");
            }
        }
        if (good) say($"the worlds of {cases.Count} cases end after {TicksOfCases} ticks as with the code of C#");
        return good;
    }

    /// <summary>
    /// Which of <paramref name="scripts"/>, each with the case or the folder of its worlds, could do nothing without any of these ending in another state. They are
    /// played with the code of the checker on trial that this process works with.
    /// </summary>
    public static string[] Unnoticed(string home, IReadOnlyList<(string Script, string Path)> scripts) {
        if (scripts.Count == 0) return [];
        var folder = Directory.CreateTempSubdirectory("puck").FullName;
        string[] Ends(string path, string name, string? idles) => Play(home, path, Path.Combine(folder, name), ticks: TicksOfCases, idles: idles) is { Code: 0 } p ? p.States : [];
        var right = scripts.Select(s => s.Path).Distinct().Select((path, nth) => (path, nth)).AsParallel().WithDegreeOfParallelism(Together).ToDictionary(p => p.path, p => Ends(p.path, $"{p.nth}", null), StringComparer.Ordinal);
        string[] unnoticed = [.. scripts.Select((s, nth) => (s, nth)).AsParallel().AsOrdered().WithDegreeOfParallelism(Together).Where(x => Ends(x.s.Path, $"{x.nth}i", x.s.Script).SequenceEqual(right[x.s.Path])).Select(x => x.s.Script)];
        Directory.Delete(folder, true);
        return unnoticed;
    }

    /// <summary>
    /// `puckc hashes`: makes the seed and plays every world once for each of two numbers that the tables of the front end hash from, with nothing kept from before, and
    /// returns whether both come to the same bytes and states. A hash may decide how long something takes and nothing else.
    /// </summary>
    public static bool Hashes(string home, Action<string> say) {
        ulong[] seeds = [0x9E3779B97F4A7C15, 0x0123456789ABCDEF];
        var all = seeds.Select((seed, k) => {
            var folder = Path.Combine(home, "out", "hashes", $"{k}");
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, "front.code");
            var start = MachineTrials.Itself(typeof(States).Assembly.Location, ["hashes", file]);
            start.CreateNoWindow = false;
            start.Environment[Front.HashedBy] = $"{seed}";
            start.WorkingDirectory = home;
            using var making = System.Diagnostics.Process.Start(start)!;
            making.WaitForExit();
            if (making.ExitCode != 0) throw new InvalidOperationException($"the compiler does not make its seed when its tables hash from {seed}");
            var folders = Directory.GetDirectories(Path.Combine(home, "worlds")).Order(StringComparer.Ordinal);
            var played = folders.AsParallel().AsOrdered().WithDegreeOfParallelism(Together).Select(f => Play(home, f, folder, seed)).ToArray();
            foreach (var p in played.Where(p => p.Code != 0 || p.States.Length == 0)) throw new InvalidOperationException($"{p.World} did not play to its end when the tables hash from {seed}:\n{p.Said.Trim()}");
            return (Seed: File.ReadAllBytes(file), States: played.SelectMany(p => p.States).ToArray());
        }).ToArray();
        var alike = all[0].Seed.AsSpan().SequenceEqual(all[1].Seed);
        say(alike ? $"both seeds are the same {all[0].Seed.Length:N0} bytes" : "the two seeds differ: a hash decides something in src/compiler");
        var apart = all[0].States.Except(all[1].States).ToArray();
        foreach (var line in apart) say($"with the other number this world ends in another state: `{line}`");
        if (apart.Length == 0 && all[0].States.Length == all[1].States.Length) say($"all {all[0].States.Length} worlds end in the same state");
        return alike && apart.Length == 0 && all[0].States.Length == all[1].States.Length;
    }

    static (string World, int Code, string[] States, string Said) Play(string home, string folder, string? to = null, ulong? hashed = null, ulong ticks = Ticks, bool onTrial = true, string? against = null, string? idles = null) {
        var world = Path.GetFileName(folder);
        var start = MachineTrials.Itself(typeof(States).Assembly.Location, ["run", folder, "--ticks", $"{ticks}", "--fresh", "--seed", "7", "--out", to ?? Path.Combine(home, "out", "states")]);
        if (hashed is { } seed) start.Environment[Front.HashedBy] = $"{seed}";
        // Without this name it works with the seed of its own.
        if (!onTrial) {
            start.Environment.Remove(Program.OnTrial);
            start.Environment[Program.InCSharp] = "1";
            if (against is not null) start.Environment[Both.SavedWorlds] = against;
        }
        if (idles is not null) start.Environment[Both.IdlesBy] = idles;
        // The process that stands by serves one command at a time.
        start.Environment["PUCK_ALONE"] = "1";
        start.WorkingDirectory = home;
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        using var run = System.Diagnostics.Process.Start(start)!;
        var wrong = run.StandardError.ReadToEndAsync();
        var said = run.StandardOutput.ReadToEnd();
        run.WaitForExit();
        return (world, run.ExitCode, [.. End().Matches(said).Select(m => $"{m.Groups[1].Value} holds {m.Groups[2].Value}")], said + wrong.Result);
    }

    [GeneratedRegex(@"^(\w+(?: [0-9a-f]+)? tick \d+), state [0-9a-f]+, holds ([0-9a-f]+)", RegexOptions.Multiline)]
    private static partial Regex End();
}
