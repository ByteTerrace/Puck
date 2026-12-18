using Xunit;

namespace Puck.Cli.Gate.Tests;

public sealed class FastGateLawTests {
    [Fact]
    public void Fast_builds_each_selected_light_suite_and_runs_that_exact_set_once() {
        var plan = GatePlan.Fast(plan: [
            new GateStep(Name: "build", Kind: GateStepKind.Build, Arguments: ["build", "Puck.slnx"]),
            new GateStep(Name: "suites", Kind: GateStepKind.Suites, Arguments: ["Puck.Cli.Tests", "Puck.World.Tests", "Puck.Mcp.Tests"]),
            new GateStep(Name: "format", Kind: GateStepKind.Puck, Arguments: ["format"], Sources: true),
            new GateStep(Name: "docs", Kind: GateStepKind.DocsCheck, Arguments: ["docs", "check"]),
        ]).ToArray();

        Assert.Equal(expected: ["build Puck.Cli.Tests", "build Puck.Mcp.Tests", "suites", "format", "docs"], actual: plan.Select(selector: static step => step.Name));
        Assert.Equal(expectedSpan: ["Puck.Cli.Tests", "Puck.Mcp.Tests"], actualArray: plan[2].Arguments);
        Assert.Equal(expected: GatePlan.SuiteArguments(suite: "Puck.Cli.Tests")[2], actual: plan[0].Arguments[1]);
    }
    [Fact]
    public void The_fast_gate_takes_the_same_change_and_job_bound() {
        Assert.Empty(collection: CliRoot.UsageErrors(result: SuiteRoot.Create().Parse(args: ["gate", "--merge-base", "HEAD", "--suite-jobs", "1", "--fast"])));
    }
}
