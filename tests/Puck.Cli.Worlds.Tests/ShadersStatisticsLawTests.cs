using Puck.Cli.Shaders;
using Puck.SdfVm;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>
/// <c>puck shaders statistics --kernel</c> refuses a stem that names no kernel, so a misspelling exits 2 naming it
/// instead of creating nothing and reporting success; the refusal comes before any device opens.
/// </summary>
public sealed class ShadersStatisticsLawTests {
    [Fact]
    public void AStemThatNamesNoKernelIsRefused() {
        var real = SdfKernelSet.StemOf(kernel: SdfKernelSet.Kernels[0]);
        var (exit, output) = ConsoleCapture.Run(run: () => StatisticsCommand.Admit(only: [real, (real + "-misspelt")]));

        Assert.Equal(expected: 2, actual: exit);
        Assert.Contains(expectedSubstring: (real + "-misspelt"), actualString: output);
        Assert.Equal(expected: 0, actual: ConsoleCapture.Run(run: () => StatisticsCommand.Admit(only: [real])).ExitCode);
    }
    [Fact]
    public void TheVerbRefusesAnUnknownKernelBeforeOpeningADevice() {
        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["shaders", "statistics", "--kernel", "sdf-no-such-kernel"]));

        Assert.Equal(expected: 2, actual: exit);
        Assert.StartsWith(expectedStartString: "puck shaders statistics: --kernel sdf-no-such-kernel", actualString: error);
    }
}
