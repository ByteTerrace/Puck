using Puck.Cli.Affected;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Gate.Tests;

public sealed class GateVNextLawTests : GateRunLaws {
    private const string Project = "experimental/vNext/bootstrap/Laws";
    private const string Solution = "experimental/vNext/vNext.slnx";

    private static GateStep[] Fast(AffectedPlan plan) => [.. GatePlan.Fast(plan: GatePlan.Expand(
        affected: plan, fileList: "", gpu: false, gpuJobs: 1, sources: false))];

    [InlineData("experimental/vNext/README.md")]
    [InlineData("experimental/vNext/bootstrap/Laws/Runner.cs")]
    [InlineData("experimental/vNext/spec/vectors/value.bin")]
    [Theory]
    public void AnyVNextEditSelectsItsOwnBuildThenFastLaws(string path) {
        using var branches = new Branches();

        branches.Checkout.Write(name: path, text: "class Before {}\n");
        var since = branches.Checkout.Commit(message: "before");

        branches.Checkout.Write(name: path, text: "// comment\nclass Before {}\n");
        var affected = Plan(branches: branches, target: since).Affected;
        var steps = Fast(plan: affected);

        Assert.Equal(expected: ["vNext build", "vNext laws"], actual: steps.Select(selector: static step => step.Name));
        Assert.Equal(expected: ["build", Solution, "-c", "Release"], actual: steps[0].Arguments[..4]);
        Assert.Contains(collection: steps[0].Arguments, expected: "-warnaserror");
        Assert.Equal(expected: ["run", "--project", Project, "-c", "Release", "--no-build", "--", "--fast"], actual: steps[1].Arguments);
        using var description = new StringWriter();

        AffectedCommand.Describe(into: description, plan: affected);
        Assert.Contains(actualString: description.ToString(), expectedSubstring: $"dotnet {string.Join(separator: ' ', value: steps[0].Arguments)}");
        Assert.Contains(actualString: description.ToString(), expectedSubstring: $"dotnet run --project {Project} -c Release --no-build");
    }
    [Fact]
    public void ExperimentalSiblingsSelectNothingEvenForADeletion() {
        using var branches = new Branches();
        const string Old = "experimental/Old/Thing.cs";

        branches.Checkout.Write(name: Old, text: "class Old {}\n");
        var since = branches.Checkout.Commit(message: "old tree");

        File.Delete(path: Path.Combine(path1: branches.Checkout.Root, path2: Old));
        branches.Checkout.Write(name: "experimental/vNext-old/Thing.cs", text: "class Old {}\n");
        var affected = Plan(branches: branches, target: since).Affected;
        using var description = new StringWriter();

        AffectedCommand.Describe(into: description, plan: affected);
        Assert.Empty(collection: description.ToString());
        Assert.Empty(collection: Fast(plan: affected));
    }
    [Fact]
    public void RootChangesKeepTheirOwnChecksAndAddVNextOnlyOnceWhenMixed() {
        using var branches = new Branches();

        branches.Checkout.Write(name: "tests/Example.Tests/Example.Tests.csproj", text: "<Project />");
        var root = Fast(plan: Plan(branches: branches).Affected);

        Assert.Equal(expected: ["build Example.Tests", "suites", "docs check"], actual: root.Select(selector: static step => step.Name));
        branches.Checkout.Write(name: Solution, text: "<Solution />");
        branches.Checkout.Write(name: "experimental/vNext/spec/frame.md", text: "frame");
        var mixed = Fast(plan: Plan(branches: branches).Affected);

        Assert.Equal(expected: ["vNext build", "vNext laws", "build Example.Tests", "suites", "docs check"], actual: mixed.Select(selector: static step => step.Name));
    }
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    [Theory]
    public void FullGateReportsMissingPrerequisitesAndHonoursTheRunnersVerdict(bool gpu, int exit) {
        using var branches = new Branches();
        using var directory = new TemporaryDirectory(prefix: "puck-gate-vnext-");
        const string Missing = "gpu/draw (1.0 ms): not run: no device";
        const string Counts = "1 of 2 laws hold, 0 failed, 1 not run, 0 skipped (2 ms)";
        var runner = new FakeRunner(build: new GateStepResult(ExitCode: 0, Output: "")) {
            Laws = new GateStepResult(ExitCode: exit, Output: (gpu ? $"FAIL {Missing}" : $"{Missing}\n{Counts}")),
        };

        branches.Checkout.Write(name: Solution, text: "<Solution />");
        var result = Gate(branches: branches, directory: directory, gpu: gpu, runner: runner, target: "HEAD");

        Assert.Contains(collection: runner.Builds, filter: static build => (build[1] == Solution));
        string[] args = ["run", "--project", Project, "-c", "Release", "--no-build"];

        Assert.Equal(expected: (gpu ? [.. args, "--", "--require", "gpu/"] : args), actual: Assert.Single(collection: runner.Runs));
        Assert.Equal(actual: result.ExitCode, expected: exit);
        Assert.Contains(actualString: result.Output, expectedSubstring: Missing);
        if (!gpu) { Assert.Contains(actualString: result.Output, expectedSubstring: Counts); }
    }
}
