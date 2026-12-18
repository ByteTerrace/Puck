using Xunit;

namespace Puck.Cli.Gate.Tests;

public sealed class FastGateLawTests {
    [Fact]
    public void The_fast_gate_takes_the_same_change_and_job_bound() {
        Assert.Empty(collection: CliRoot.UsageErrors(result: SuiteRoot.Create().Parse(args: ["gate", "--merge-base", "HEAD", "--suite-jobs", "1", "--fast"])));
    }
}
