using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws for what a specialization's variant reaches: only the binned views kernel compiles one
/// (<see cref="SdfShadeKernels.Plan"/>), so a variant changes neither the identity of a request without that kernel nor
/// the pipeline identity of any other kernel, and a change of variant rebuilds only what it compiles into.
/// </summary>
public sealed class SdfShadeKernelsVariantLawTests {
    [Fact]
    public void AVariantNamesOnlyTheBinnedViewsKernel() {
        var kernels = new SdfKernelSet(
            bytecode: [.. SdfKernelSet.Kernels.Select(selector: static kernel => new ReadOnlyMemory<byte>(array: [((byte)kernel)]))],
            sources: [.. SdfKernelSet.Kernels.Select(selector: static _ => (SdfKernelSource?)null)]
        );
        SdfShadeProgram[] programs = [SdfShadeProgram.Compile(new SdfShadeDefinition("variant", [], []))];
        const uint Unbinned = (SdfShadeKernels.AllReady & ~SdfShadeHlsl.ReadyViewsBinned);
        var plainUnbinned = new SdfShadeKernels(kernels: kernels, programs: programs, ready: Unbinned);
        var plainBinned = new SdfShadeKernels(kernels: kernels, programs: programs);
        var every = Enum.GetValues<SdfShadeVariant>().Aggregate(seed: SdfShadeVariant.Full, func: static (all, flag) => (all | flag));

        for (var variant = SdfShadeVariant.Full; (variant <= every); variant++) {
            var unbinned = new SdfShadeKernels(kernels: kernels, programs: programs, ready: Unbinned, variant: variant);
            var binned = new SdfShadeKernels(kernels: kernels, programs: programs, variant: variant);

            Assert.Equal(expected: SdfShadeVariant.Full, actual: unbinned.Variant);
            Assert.Equal(expected: plainUnbinned.Identity, actual: unbinned.Identity);
            Assert.True(unbinned.Covers(request: plainUnbinned));
            Assert.Equal(expected: (variant == SdfShadeVariant.Full), actual: (binned.Identity == plainBinned.Identity));
            Assert.Equal(expected: (variant == SdfShadeVariant.Full), actual: binned.Covers(request: plainBinned));
            // A unit holding the binned kernel covers a request without it whatever its variant.
            Assert.True(binned.Covers(request: plainUnbinned));
            foreach (var kernel in SdfShadeKernels.Specialized) {
                Assert.Equal(expected: ((kernel == SdfKernel.ViewsShade) ? binned.Identity : plainBinned.Identity), actual: binned.IdentityOf(kernel: kernel));
            }
        }
    }
}
