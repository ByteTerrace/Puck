using Xunit;

namespace Puck.Cli.Bench.Tests;

/// <summary>
/// CONTRACT UNDER TEST: <c>puck bench route</c> is one lane over two ways of playing a route — one the World plays (a
/// <c>routes</c> row or a .puck source) and a tour this verb walks (a sweep plan, or the boot) — and refuses, before it builds
/// or boots anything, an option the route's way of playing does not read, naming the option. A caller cancelling before a lane starts
/// gets the cancellation exit even if its inputs are missing.
/// </summary>
public sealed class BenchRouteLawTests {
    [InlineData("--window: walks a tour", "--route", "gallery-quick", "--window")]
    [InlineData("--gpu-pass: walks a tour", "--route", "gallery-quick", "--gpu-pass", "world/glass")]
    [InlineData("--loops: plays a route the World plays", "--route", "boot", "--loops", "2")]
    [InlineData("--remote: plays a route the World plays", "--route", "boot", "--remote", "local")]
    [InlineData("--chapter: a route the World plays takes one chapter prefix", "--route", "gallery-quick", "--chapter", "a", "b")]
    [InlineData("--route: --chapter selects a tour's stops", "--route", "boot", "--chapter", "a")]
    [InlineData("--route: --headless walks a tour only with --window", "--route", "boot", "--headless")]
    [InlineData("does not exist", "--route", "missing.sweep.json")]
    [Theory]
    public void ARouteRefusesWhatItsWayOfPlayingDoesNotReadBeforeItBuilds(string refusal, params string[] arguments) {
        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["bench", "route", .. arguments]));

        Assert.Equal(expected: CliExit.Refused, actual: exit);
        Assert.Contains(expectedSubstring: refusal, actualString: error);
    }
    [Fact]
    public void ARetiredLaneIsNoLongerABenchCommand() {
        foreach (var retired in new[] { "frames", "rules" }) {
            var (exit, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["bench", retired]));

            Assert.Equal(expected: CliExit.Refused, actual: exit);
            Assert.Contains(expectedSubstring: retired, actualString: error);
        }
    }
    [Fact]
    public async Task CountersHonoursCancellationBeforeReadingAnyInput() {
        var command = CountersBench.Create();

        CliExit.Guard(command: command);
        using var cancellation = new CancellationTokenSource();

        cancellation.Cancel();

        // The caller cancelled before the action starts, so the lane reads none of the files its arguments name.
        var exit = await command.Parse(args: ["--world", "tests/Puck.Counters/avatar.puck", "--script", "tests/Puck.Counters/avatar.script.txt"]).InvokeAsync(cancellationToken: cancellation.Token);

        Assert.Equal(actual: exit, expected: CliExit.Cancelled);
    }
}
