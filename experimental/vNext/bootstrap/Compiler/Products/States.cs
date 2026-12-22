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
    /// <summary>Worlds at a time: with an empty cache more of them compile the same modules side by side and take longer.</summary>
    const int Together = 4;

    /// <summary>Prints each difference, and with <paramref name="keep"/> writes the states down. Returns whether all worlds played, and to the states written down.</summary>
    public static bool Say(string home, bool keep, Action<string> say) {
        var folders = Directory.GetDirectories(Path.Combine(home, "worlds")).Order(StringComparer.Ordinal).ToArray();
        var played = folders.AsParallel().AsOrdered().WithDegreeOfParallelism(Together).Select(f => Play(home, f)).ToArray();
        var broken = played.Where(p => p.Code != 0 || p.States.Length == 0).ToArray();
        foreach (var p in broken) say($"{p.World} did not play to its end:\n{p.Said.Trim()}");
        var file = Path.Combine(home, Board);
        var was = (File.Exists(file) ? File.ReadAllLines(file) : []).Where(l => l.Length > 0 && l[0] != '#').ToDictionary(l => l.Split(' ')[0], StringComparer.Ordinal);
        var now = played.SelectMany(p => p.States).ToDictionary(l => l.Split(' ')[0], StringComparer.Ordinal);
        // A world that did not play has said so already, under the name of its folder.
        var gone = broken.Length > 0 ? [] : was.Keys.Except(now.Keys).ToArray();
        var differ = now.Where(p => was.GetValueOrDefault(p.Key) != p.Value).ToArray();
        foreach (var (world, line) in differ) say(was.TryGetValue(world, out var before) ? $"{world} ends in another state: `{before}` before, `{line}` now" : $"{world} is new: `{line}`");
        foreach (var world in gone) say($"{world} is gone");
        if (broken.Length > 0) return false;
        if (keep) File.WriteAllText(file, $"# What each world holds after {Ticks} ticks with seed 7 and no input, whatever its machine code is: `puckc states --keep` writes this.\n" + string.Concat(now.Values.Order(StringComparer.Ordinal).Select(l => l + "\n")));
        else if (differ.Length + gone.Length == 0) say($"all {now.Count} worlds end in the state that {Board} says");
        return keep || differ.Length + gone.Length == 0;
    }

    static (string World, int Code, string[] States, string Said) Play(string home, string folder) {
        var world = Path.GetFileName(folder);
        var start = MachineTrials.Itself(typeof(States).Assembly.Location, ["run", folder, "--ticks", $"{Ticks}", "--fresh", "--seed", "7", "--out", Path.Combine(home, "out", "states")]);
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

    [GeneratedRegex(@"^(\w+ tick \d+), state [0-9a-f]+, holds ([0-9a-f]+)", RegexOptions.Multiline)]
    private static partial Regex End();
}
