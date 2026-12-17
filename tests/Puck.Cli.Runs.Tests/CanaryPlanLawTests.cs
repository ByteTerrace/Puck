using Puck.Cli.Canary;

using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>
/// Proves what <c>puck test --plan</c> counts for a canary: the World boots, runner-started processes and summed per-boot
/// ceilings of a proof, from its manifest alone, and where its legs run; and that planning the live canary loads its
/// manifest strictly and builds and boots nothing.
/// </summary>
public sealed class CanaryPlanLawTests {
    // Synthetic manifests isolate boot shape and timeout arithmetic from the shipped canary's contents.
    private static CanaryLeg Leg(string name) => new(
        Assertions: [],
        Commands: [],
        Name: name,
        ScriptPath: $"{name}.script.txt",
        WorldPath: "world.json"
    );
    private static CanaryManifest Manifest(string id, CanaryBootShape shape, int timeoutSeconds = 10, CanaryLeg? positive = null, bool exclusive = false, params string[] requirements) => new(
        Binding: id,
        BootShape: shape,
        DirectoryPath: id,
        Discriminating: Leg(name: "discriminating"),
        Exclusive: exclusive,
        Fixtures: [],
        Id: id,
        Positive: (positive ?? Leg(name: "positive")),
        Requirements: requirements,
        TimeoutSeconds: timeoutSeconds,
        Title: id
    );

    [Fact]
    public void EachLegShapeCountsTheProcessesItStartsAndTheTimeItMaySpend() {
        var relaunch = new CanaryRelaunch(Commands: [], ScriptPath: "relaunch.script.txt", WorldFileName: "saved.world.json");
        CanaryRun.CanaryCost[] costs = [
            CanaryRun.Cost(manifest: Manifest(id: "lone", shape: CanaryBootShape.Headless)),
            CanaryRun.Cost(manifest: Manifest(id: "relaunch", shape: CanaryBootShape.Headless, positive: (Leg(name: "positive") with { Relaunch = relaunch }))),
            CanaryRun.Cost(manifest: Manifest(id: "stub", shape: CanaryBootShape.Stub)),
            CanaryRun.Cost(manifest: Manifest(id: "windowed", shape: CanaryBootShape.Windowed, timeoutSeconds: 30)),
        ];

        Assert.Equal(expected: [2, 3, 4, 2], actual: costs.Select(selector: static cost => cost.WorldBoots));
        Assert.Equal(expected: [2, 3, 0, 2], actual: costs.Select(selector: static cost => cost.WorldProcesses));
        Assert.Equal(expected: [0, 0, 5, 0], actual: costs.Select(selector: static cost => cost.StubLaunches));
        // Every boot at its manifest's ceiling: a relaunched leg boots twice, a stub proof launches five times.
        Assert.Equal(expected: [20, 30, 50, 60], actual: costs.Select(selector: static cost => cost.BudgetSeconds));
    }
    [Fact]
    public void OnlyAManifestThatDeclaresItRunsAloneAndEveryGraphicsDeviceLegHoldsAGpuSlot() {
        foreach (var (manifest, placement) in (((CanaryManifest Manifest, string Placement)[])[
            (Manifest(id: "headless", shape: CanaryBootShape.Headless), "parallel"),
            (Manifest(id: "stub", shape: CanaryBootShape.Stub), "parallel"),
            (Manifest(id: "windowed", shape: CanaryBootShape.Windowed), "gpu"),
            (Manifest(id: "headless-gpu", shape: CanaryBootShape.Headless, requirements: "gpu"), "gpu"),
            (Manifest(id: "headless-pad", shape: CanaryBootShape.Headless, requirements: "input:dualsense"), "parallel"),
            (Manifest(id: "declared", shape: CanaryBootShape.Headless, exclusive: true), "alone"),
            (Manifest(id: "declared-windowed", shape: CanaryBootShape.Windowed, exclusive: true), "alone"),
        ])) {
            Assert.Equal(expected: (manifest.Id, placement), actual: (manifest.Id, CanaryRun.Cost(manifest: manifest).Placement));
        }
    }
    // The live proof: planning it strictly loads its manifest, prints its cost, and builds neither the World nor the stub.
    // The text plan, since --json swaps the process-wide standard output, which concurrent laws capture through.
    [Fact]
    public void PlanningTheLiveCanaryLoadsItStrictlyAndBootsNothing() {
        var (exitCode, output, error) = ConsoleCapture.RunSplit(run: static () => SuiteRoot.Invoke(args: ["test", "--plan", Path.Combine(path1: RepositoryPaths.RequireRoot(), path2: "tests/Puck.World.Canaries/self-update")]));

        Assert.True(condition: (exitCode == 0), userMessage: error);
        Assert.Contains(actualString: output, expectedSubstring: "test plan canary self-update: legs=2 world-boots=4 spawns=5 ceiling=");
        Assert.Contains(actualString: output, expectedSubstring: "Puck.Launcher.Stub 1.");
        Assert.DoesNotContain(actualString: error, expectedSubstring: "building");
    }
}
