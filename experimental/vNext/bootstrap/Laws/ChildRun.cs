using System.Diagnostics;

namespace Puck.Laws;

/// <summary>
/// This runner run by a law, in a child process: so a crash, another environment or a compositor around it is the child's. The asking law
/// takes the desktop first and the child, which is told so, does not: it can neither wait for its own parent nor lose the turn to another checkout.
/// </summary>
internal sealed record ChildRun(string[] Lines, string Summary, int Exit) {
    /// <summary>Set for a child whose parent has the desktop for it: the parent's process.</summary>
    internal const string HasDesktop = "PUCK_LAWS_DESKTOP";

    public IEnumerable<string> Failures => Lines.Where(l => l.StartsWith("FAIL", StringComparison.Ordinal));

    /// <summary>Whether exactly <paramref name="count"/> laws ran, and every one held.</summary>
    public bool Held(int count) => Exit == 0 && Summary.StartsWith($"{count} of {count} laws hold", StringComparison.Ordinal);

    /// <summary>The runner's options that select these laws alone, each by its whole name.</summary>
    public static string[] Only(params string[] laws) => [.. laws.SelectMany(l => new[] { "--law", l })];

    /// <summary>Runs it with these options, under a program if one is named, and gives what it said on both its outputs.</summary>
    public static ChildRun Of(string[] options, Action<ProcessStartInfo>? prepare = null, string[]? under = null) {
        using var turn = Watch.Current is { Alone: true } ? Desktop.Turn() : null;
        string[] command = [.. under ?? [], "dotnet", typeof(ChildRun).Assembly.Location, .. options];
        var start = new ProcessStartInfo(command[0], command[1..]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (turn is not null) start.Environment[HasDesktop] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        else start.Environment.Remove(HasDesktop);
        // Most children measure time, and tiered compilation stops their threads to replace what has run a while (gpu-linux/present).
        start.Environment["DOTNET_TieredCompilation"] = "0";
        prepare?.Invoke(start);
        using var p = Process.Start(start)!;
        var (output, errors) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        p.WaitForExit();
        var lines = (output.Result + "\n" + errors.Result).Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        return new(lines, lines.LastOrDefault(l => l.Contains("laws hold", StringComparison.Ordinal)) ?? "(no summary)", p.ExitCode);
    }
}
