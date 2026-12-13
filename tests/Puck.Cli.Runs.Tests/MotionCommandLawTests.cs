using Puck.Cli.Motion;
using Puck.Confinement;

using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>
/// CONTRACT UNDER TEST: <c>puck motion</c> answers before it boots a World. A scenario file that is missing or does not
/// parse, a scenario the file lacks and an output directory whose path holds a space are refused by name with exit 2.
/// </summary>
public sealed class MotionCommandLawTests : IDisposable {
    // Every law here is refused before a World boots, so the world is never read.
    private const string World = "world.puck";
    private const string ValidScenarios = """{"schema":"puck.motion.scenarios.v1","scenarios":[{"name":"walk-start","capture":[0]}]}""";
    private readonly DirectoryInfo m_directory = Directory.CreateTempSubdirectory(prefix: "puck-motion-command-");

    private static (int ExitCode, string Output, string Error) Invoke(params string[] arguments) => ConsoleCapture.RunSplit(run: () => MotionCommand.Create().Parse(args: ["--world", World, .. arguments]).Invoke());

    public void Dispose() => ConfinedDirectory.RemoveTree(path: m_directory.FullName);
    [Fact]
    public void AMissingOrMalformedScenarioFileIsRefused() {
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
        var scenarios = Path.Combine(path1: m_directory.FullName, path2: "motion.scenarios.json");

        File.WriteAllText(contents: ValidScenarios, path: scenarios);

        var unknown = Invoke("--scenarios", scenarios, "--scenario", "no-such-scenario");

        Assert.Equal(actual: unknown.ExitCode, expected: 2);
        Assert.Contains(actualString: unknown.Error, expectedSubstring: "has no such scenario");

        var spaced = Invoke("--scenarios", scenarios, "--scenario", "walk-start", "--output", Path.Combine(path1: m_directory.FullName, path2: "a b"));

        Assert.Equal(actual: spaced.ExitCode, expected: 2);
        Assert.Contains(actualString: spaced.Error, expectedSubstring: "holds no space");
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: m_directory.FullName, path2: "a b")));
    }
}
