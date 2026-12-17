using BenchmarkDotNet.Running;
using Puck.State;
using Xunit;

namespace Puck.Cli.Bench.Tests;

// Check the scenarios BenchmarkDotNet will run. Independent parameter order and extra sample sizes are immaterial.
public sealed class StateKernelMatrixLawTests {
    private static void AssertBreakpoints(IEnumerable<int> capacities, int maximum) {
        var sizes = capacities.ToHashSet();

        Assert.Contains(expected: 0, collection: sizes);
        Assert.Contains(expected: 1, collection: sizes);
        Assert.Equal(expected: maximum, actual: sizes.Max());
        for (var power = 2; (power <= maximum); power *= 2) {
            for (var size = (power - 1); (size <= Math.Min(val1: maximum, val2: (power + 1))); size++) {
                Assert.Contains(expected: size, collection: sizes);
            }
        }
    }

    [Fact]
    public void TheArithmeticMatrixCrossesKindOperandWidthAndOutcome() {
        using var run = BenchmarkConverter.TypeToBenchmarks(typeof(StateArithmeticKernels));
        var operations = run.BenchmarksCases.GroupBy(keySelector: static row => row.Descriptor.WorkloadMethod.Name).ToArray();

        Assert.NotEmpty(collection: operations);
        foreach (var operation in operations) {
            var cases = operation.Select(selector: static row => (
                (KernelKind)row.Parameters[nameof(StateArithmeticKernels.Kind)],
                (KernelOperands)row.Parameters[nameof(StateArithmeticKernels.OperandWidth)],
                (KernelOutcome)row.Parameters[nameof(StateArithmeticKernels.Outcome)]
            )).ToHashSet();

            foreach (var kind in Enum.GetValues<KernelKind>()) {
                foreach (var width in Enum.GetValues<KernelOperands>()) {
                    foreach (var outcome in Enum.GetValues<KernelOutcome>()) {
                        Assert.Contains(expected: (kind, width, outcome), collection: cases);
                    }
                }
            }
        }
    }

    [Fact]
    public void TheBulkMatrixCoversZeroOneEveryPowerOfTwoAndItsNeighboursToTheRowMaximum() {
        using var run = BenchmarkConverter.TypeToBenchmarks(typeof(StateBulkKernels));

        AssertBreakpoints(capacities: run.BenchmarksCases.Select(selector: static row => (int)row.Parameters[nameof(StateBulkKernels.Capacity)]), maximum: StateCapacity.MaxRows);
    }

    [Fact]
    public void EveryExpressionShapeEvaluatesItsAdvertisedWorkloadAcrossTheSizeBreakpoints() {
        using var run = BenchmarkConverter.TypeToBenchmarks(typeof(StateExpressionKernels));
        var scenarios = run.BenchmarksCases.ToLookup(
            keySelector: static row => ((KernelRead)row.Parameters[nameof(StateExpressionKernels.Read)], (KernelShape)row.Parameters[nameof(StateExpressionKernels.Shape)]),
            elementSelector: static row => (int)row.Parameters[nameof(StateExpressionKernels.Tokens)]
        );

        foreach (var read in Enum.GetValues<KernelRead>()) {
            foreach (var shape in Enum.GetValues<KernelShape>()) {
                var sizes = scenarios[(read, shape)];

                AssertBreakpoints(capacities: sizes, maximum: 256);
                foreach (var tokens in sizes) {
                    var scenario = new StateExpressionKernels { Read = read, Shape = shape, Tokens = tokens };

                    scenario.Setup();
                    Assert.Equal(expected: Expected(read: read, shape: shape, tokens: tokens), actual: scenario.Evaluate());
                }
            }
        }
    }

    // A sum of n values takes 2n-1 tokens. A spare token negates the first value in a chain or the
    // last independent value. Probe cell k holds k+1, so an indirect read advances by one more cell.
    private static long Expected(KernelRead read, KernelShape shape, int tokens) {
        var count = ((tokens + 1) / 2);
        var negated = ((shape == KernelShape.DependentChain) ? 0 : (count - 1));
        var sum = 0L;

        for (var index = 0; (index < count); index++) {
            var key = read switch {
                KernelRead.Literal => index,
                KernelRead.Indirect => ((index + 1) % StateKernelReader.CellCount),
                _ => (index % StateKernelReader.CellCount),
            };

            sum += ((((tokens % 2) == 0) && (index == negated)) ? -(key + 1) : (key + 1));
        }
        return sum;
    }
}
