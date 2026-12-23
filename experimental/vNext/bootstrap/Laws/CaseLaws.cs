using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Puck.Laws;

/// <summary>
/// front/cases: each program under cases/ and each page says and does what it should, as <c>puckc check --each</c> tells (<see cref="Compiler.Cases"/>).
/// </summary>
static partial class CaseLaws {
    /// <summary>The cases that the checker in Puck does not judge as they say yet. It names only the first fault, or says the wrong one. One that comes right has to leave this list.</summary>
    static readonly string[] Open = [
        "E003-long-lanes", "N004-1", "S003-1", "S003-2", "T033-own-bits", "T048-crew-scripted", "beacons-shown", "fact-variable-multiplier", "i256-product",
        "match-numbers", "near-held-values", "obstacle-1", "open-type-with-array", "reference-to-local",
    ];

    /// <summary>A law of this process would ask the checker in C#, so a command does the work.</summary>
    public static void Hold() {
        var start = new ProcessStartInfo(Compiler.MachineTrials.Host, [typeof(Compiler.Session).Assembly.Location, "check", "--each", "cases", "spec", "design", "README.md"]) {
            WorkingDirectory = Paths.Root, RedirectStandardOutput = true, RedirectStandardError = true, Environment = { [Compiler.Standby.Alone] = "1" },
        };
        using var process = Process.Start(start)!;
        var (output, error) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        process.WaitForExit();
        var said = output.Result.ReplaceLineEndings("\n");
        var last = Last().Match(said);
        Assert.True(last.Success, $"`puckc check --each` ends without a count:\n{said}{error.Result}");
        string[] wrong = [.. File().Matches(said).Select(m => Path.GetFileNameWithoutExtension(m.Groups[1].Value.Replace('\\', '/')))];
        Assert.True(!wrong.Except(Open).Any(), $"{string.Join(", ", wrong.Except(Open))} say or do otherwise:\n{said}");
        Assert.True(!Open.Except(wrong).Any(), $"{string.Join(", ", Open.Except(wrong))} are right now and no longer belong in the list of {nameof(CaseLaws)}");
        Console.WriteLine($"front/cases: programs and pages say and do what they should, but for {Open.Length} cases that are known. {last.Value}");
    }

    [GeneratedRegex(@"^(\S.*):$", RegexOptions.Multiline)]
    private static partial Regex File();
    [GeneratedRegex(@"^(All \d+ programs|\d+ of \d+ programs) say .*$", RegexOptions.Multiline)]
    private static partial Regex Last();
}
