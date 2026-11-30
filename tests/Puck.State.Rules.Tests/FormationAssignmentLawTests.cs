using Xunit;

namespace Puck.State.Rules.Tests;

public sealed class FormationAssignmentLawTests {
    [Fact]
    public void ColdAndRepairAgreeWithAnExhaustiveOracleOnEverySmallGraph() {
        int[,] costs = { { -5, 1, int.MinValue }, { int.MaxValue, 1, -1 } };
        for (var graph = 0; graph < 64; graph++) {
            ulong[] edges = [(ulong)(graph & 7), (ulong)(graph >> 3)];
            var model = new FormationAssignment(costs, edges);
            for (var availability = 0UL; availability < 8; availability++) {
                var initial = model.Solve(availability, out _);
                Check(model, initial, Oracle(availability));
                if (initial is null) {
                    continue;
                }

                for (var tile = 0; tile < 3; tile++) {
                    var next = availability & ~(1UL << tile);
                    Check(model, model.Withdraw(initial, tile, out _), Oracle(next));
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
        var model = new FormationAssignment(costs, [0b111, 0b111]);
        Assert.True(model.Satisfies([1, 0], 0b111));
        Assert.False(model.Satisfies([1, 1], 0b111));
        Assert.False(model.Satisfies([1, 0], 0b110));

        var solution = Assert.IsType<FormationAssignment.Solution>(model.Solve(0b111, out _));
        Assert.Equal(0L, solution.Cost);
        Assert.False(model.Verify(solution, 0b110));
        var repaired = Assert.IsType<FormationAssignment.Solution>(model.Withdraw(solution, 0, out _));
        Assert.True(model.Verify(repaired, 0b110));
        var same = model.Withdraw(repaired, 0, out var noOp);
        Assert.Same(repaired, same);
        Assert.Equal(0, noOp.Total);
    }

    [Fact]
    public void ClosingTheOnlyAlternativeProvesTheSquadCannotFit() {
        var costs = new int[16, 64];
        ulong[] allowed = [3, 1, .. Enumerable.Range(2, 14).Select(static unit => 1UL << unit)];
        costs[0, 1] = 1;
        var model = new FormationAssignment(costs, allowed);
        var solution = Assert.IsType<FormationAssignment.Solution>(model.Solve(ulong.MaxValue, out _));
        Assert.True(model.Verify(solution, ulong.MaxValue));
        Assert.Equal(1, solution.Tiles[0]);
        Assert.Equal(0, solution.Tiles[1]);
        Assert.Equal(1L, solution.Cost);
        Assert.Null(model.Withdraw(solution, 1, out _));
        Assert.Null(model.Solve(ulong.MaxValue & ~2UL, out _));
    }

    [Fact]
    public void DenseRepairAndColdAgreeAfterEachSuccessiveTileClosure() {
        var random = new Random(381);
        for (var sample = 0; sample < 24; sample++) {
            var costs = new int[16, 64];
            var allowed = new ulong[16];
            for (var unit = 0; unit < 16; unit++) {
                for (var tile = 0; tile < 64; tile++) {
                    costs[unit, tile] = random.Next(-1000, 1001);
                    if (random.Next(4) != 0) {
                        allowed[unit] |= 1UL << tile;
                    }
                }
            }
            var model = new FormationAssignment(costs, allowed);
            var available = ulong.MaxValue;
            var previous = Assert.IsType<FormationAssignment.Solution>(model.Solve(available, out _));
            for (var step = 0; step < 12; step++) {
                var tile = previous.Tiles[step];
                available &= ~(1UL << tile);
                var repaired = Assert.IsType<FormationAssignment.Solution>(model.Withdraw(previous, tile, out var repair));
                var cold = Assert.IsType<FormationAssignment.Solution>(model.Solve(available, out var fresh));
                Check(model, repaired, cold.Cost);
                Assert.True(model.Verify(cold, available));
                if (step == 0) {
                    Assert.True(repair.Total < fresh.Total);
                }
                previous = repaired;
            }
        }
    }

    private static void Check(FormationAssignment model, FormationAssignment.Solution? solution, long? expected) {
        Assert.Equal(expected, solution?.Cost);
        if (solution is not null) {
            Assert.True(model.Verify(solution, solution.Available));
        }
    }
}
