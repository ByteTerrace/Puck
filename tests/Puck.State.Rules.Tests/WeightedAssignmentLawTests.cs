using Xunit;

namespace Puck.State.Rules.Tests;

public sealed class WeightedAssignmentLawTests {
    [Fact]
    public void ColdAndRepairAgreeWithAnExhaustiveOracleOnEverySmallGraph() {
        int[,] costs = { { -5, 1, int.MinValue }, { int.MaxValue, 1, -1 } };
        for (var graph = 0; graph < 64; graph++) {
            ulong[] edges = [(ulong)(graph & 7), (ulong)(graph >> 3)];
            var model = new WeightedAssignment(costs, edges);
            for (var availability = 0UL; availability < 8; availability++) {
                var initial = model.Solve(availability, out _);
                Check(model, initial, Oracle(availability));
                if (initial is null) {
                    continue;
                }

                for (var target = 0; target < 3; target++) {
                    var next = availability & ~(1UL << target);
                    Check(model, model.Withdraw(initial, target, out _), Oracle(next));
                }
            }

            long? Oracle(ulong available) {
                long? best = null;
                for (var left = 0; left < 3; left++) {
                    for (var right = 0; right < 3; right++) {
                        if (left != right && (edges[0] & available & (1UL << left)) != 0 &&
                            (edges[1] & available & (1UL << right)) != 0) {
                            var cost = (long)costs[0, left] + costs[1, right];
                            if (best is null || cost < best) {
                                best = cost;
                            }
                        }
                    }
                }
                return best;
            }
        }
    }

    [Fact]
    public void ManualLegalityDoesNotRequireOptimalityAndAnOldCertificateIsStale() {
        int[,] costs = { { 0, 7, 1 }, { 5, 0, 2 } };
        var model = new WeightedAssignment(costs, [0b111, 0b111]);
        Assert.True(model.Satisfies([1, 0], 0b111));
        Assert.False(model.Satisfies([1, 1], 0b111));
        Assert.False(model.Satisfies([1, 0], 0b110));

        var solution = Assert.IsType<WeightedAssignment.Solution>(model.Solve(0b111, out _));
        Assert.Equal(0L, solution.Cost);
        Assert.False(model.Verify(solution, 0b110));
        var repaired = Assert.IsType<WeightedAssignment.Solution>(model.Withdraw(solution, 0, out _));
        Assert.True(model.Verify(repaired, 0b110));
        var same = model.Withdraw(repaired, 0, out var noOp);
        Assert.Same(repaired, same);
        Assert.Equal(0, noOp.Total);
    }

    [Fact]
    public void ClosingTheOnlyAlternativeLeavesNoFullAssignment() {
        var costs = new int[16, 64];
        ulong[] allowed = [3, 1, .. Enumerable.Range(2, 14).Select(static source => 1UL << source)];
        costs[0, 1] = 1;
        var model = new WeightedAssignment(costs, allowed);
        var solution = Assert.IsType<WeightedAssignment.Solution>(model.Solve(ulong.MaxValue, out _));
        Assert.True(model.Verify(solution, ulong.MaxValue));
        Assert.Equal(1, solution.Targets[0]);
        Assert.Equal(0, solution.Targets[1]);
        Assert.Equal(1L, solution.Cost);
        Assert.Null(model.Withdraw(solution, 1, out _));
        Assert.Null(model.Solve(ulong.MaxValue & ~2UL, out _));
    }

    [Fact]
    public void DenseRepairAndColdAgreeAfterEachSuccessiveTargetClosure() {
        var random = new Random(381);
        for (var sample = 0; sample < 24; sample++) {
            var costs = new int[16, 64];
            var allowed = new ulong[16];
            for (var source = 0; source < 16; source++) {
                for (var target = 0; target < 64; target++) {
                    costs[source, target] = random.Next(-1000, 1001);
                    if (random.Next(4) != 0) {
                        allowed[source] |= 1UL << target;
                    }
                }
            }
            var model = new WeightedAssignment(costs, allowed);
            var available = ulong.MaxValue;
            var previous = Assert.IsType<WeightedAssignment.Solution>(model.Solve(available, out _));
            for (var step = 0; step < 12; step++) {
                var target = previous.Targets[step];
                available &= ~(1UL << target);
                var repaired = Assert.IsType<WeightedAssignment.Solution>(model.Withdraw(previous, target, out var repair));
                var cold = Assert.IsType<WeightedAssignment.Solution>(model.Solve(available, out var fresh));
                Check(model, repaired, cold.Cost);
                Assert.True(model.Verify(cold, available));
                if (step == 0) {
                    Assert.True(repair.Total < fresh.Total);
                }
                previous = repaired;
            }
        }
    }

    private static void Check(WeightedAssignment model, WeightedAssignment.Solution? solution, long? expected) {
        Assert.Equal(expected, solution?.Cost);
        if (solution is not null) {
            Assert.True(model.Verify(solution, solution.Available));
        }
    }
}
