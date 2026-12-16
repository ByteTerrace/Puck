using Puck.Cli.Mesh;
using Puck.SdfVm;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>
/// <c>puck kernel-statistics --kernel</c> refuses a stem that names no kernel, so a misspelling exits 2 naming it
/// instead of creating nothing and reporting success.
/// </summary>
public sealed class KernelStatisticsLawTests {
    [Fact]
    public void AStemThatNamesNoKernelIsRefused() {
        var real = SdfKernelSet.StemOf(kernel: SdfKernelSet.Kernels[0]);
        var (exit, output) = ConsoleCapture.Run(run: () => KernelStatisticsCommand.Admit(only: [real, (real + "-misspelt")]));

        Assert.Equal(expected: 2, actual: exit);
        Assert.Contains(expectedSubstring: (real + "-misspelt"), actualString: output);
        Assert.Equal(expected: 0, actual: ConsoleCapture.Run(run: () => KernelStatisticsCommand.Admit(only: [real])).ExitCode);
    }
}
