using Puck.Cli.Motion;
using Puck.Confinement;

using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>
/// CONTRACT UNDER TEST: <c>puck motion</c> answers before it boots a World. <c>--list</c> prints every scenario of a
/// scenario file without booting; an omitted, missing or malformed scenario file, a scenario the file lacks and an
/// output directory whose path holds a space are refused by name with exit 2.
/// </summary>
public sealed class MotionCommandLawTests : IDisposable {
    private const string SampleScenarios = """
        {
          "schema": "puck.motion.scenarios.v1",
          "layout": "motion",
          "settle": 10,
          "pose": [0, 0, 0, 0],
          "scenarios": [
            { "name": "walk-start", "note": "Walk start.", "form": "suited", "capture": [0, 4] },
            { "name": "pilot-jump", "note": "Pilot jump.", "form": "pilot", "capture": [0, 6] },
            { "name": "flight-landing", "note": "Flight landing.", "form": "suited", "capture": [0, 8] }
          ]
        }
        """;

    private readonly DirectoryInfo m_directory = Directory.CreateTempSubdirectory(prefix: "puck-motion-command-");

    private static (int ExitCode, string Output, string Error) Invoke(params string[] arguments) => ConsoleCapture.RunSplit(run: () => MotionCommand.Create().Parse(args: arguments).Invoke());
    private string WriteSampleScenarios() {
        var path = Path.Combine(path1: m_directory.FullName, path2: "sample.scenarios.json");

        File.WriteAllText(contents: SampleScenarios, path: path);

        return path;
    }

    public void Dispose() => ConfinedDirectory.RemoveTree(path: m_directory.FullName);
    [Fact]
    public void ListNamesEveryScenarioOfTheScenarioFileAndBootsNothing() {
        var file = WriteSampleScenarios();
        var (exit, output, _) = Invoke("--list", "--scenarios", file);

        Assert.Equal(actual: exit, expected: 0);

        var names = output.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n').Select(selector: static line => line[..line.IndexOf(value: ':')]).ToArray();

        Assert.Contains(collection: names, expected: "walk-start");
        Assert.Contains(collection: names, expected: "pilot-jump");
        Assert.Contains(collection: names, expected: "flight-landing");
        Assert.Equal(expected: names.Length, actual: names.Distinct().Count());
    }
    [Fact]
    public void AnOmittedMissingOrMalformedScenarioFileIsRefused() {
        var omitted = Invoke("--list");

        Assert.Equal(actual: omitted.ExitCode, expected: 2);
        Assert.Contains(actualString: omitted.Error, expectedSubstring: "--scenarios");

        var missing = Invoke("--list", "--scenarios", Path.Combine(path1: m_directory.FullName, path2: "none.json"));

        Assert.Equal(actual: missing.ExitCode, expected: 2);
        Assert.Contains(actualString: missing.Error, expectedSubstring: "does not exist");

        var bad = Path.Combine(path1: m_directory.FullName, path2: "bad.json");

        File.WriteAllText(contents: """{"schema":"puck.motion.scenarios.v1","scenarios":[{"name":"a"}]}""", path: bad);

        var malformed = Invoke("--list", "--scenarios", bad);

        Assert.Equal(actual: malformed.ExitCode, expected: 2);
        Assert.Contains(actualString: malformed.Error, expectedSubstring: "names no capture ticks");
    }
    [Fact]
    public void AScenarioTheFileLacksAndAnOutputPathWithASpaceAreRefused() {
        var file = WriteSampleScenarios();
        var unknown = Invoke("--scenarios", file, "--scenario", "no-such-scenario");

        Assert.Equal(actual: unknown.ExitCode, expected: 2);
        Assert.Contains(actualString: unknown.Error, expectedSubstring: "has no such scenario");

        var spaced = Invoke("--scenarios", file, "--scenario", "walk-start", "--output", Path.Combine(path1: m_directory.FullName, path2: "a b"));

        Assert.Equal(actual: spaced.ExitCode, expected: 2);
        Assert.Contains(actualString: spaced.Error, expectedSubstring: "holds no space");
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: m_directory.FullName, path2: "a b")));
    }
}
