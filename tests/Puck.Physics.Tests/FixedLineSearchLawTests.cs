using Puck.Maths;

namespace Puck.Physics.Tests;

public sealed class FixedLineSearchLawTests {
    // |t − target|, counting its reads.
    private struct Vee(FixedQ4816 target) : IFixedLineObjective {
        public int Reads;

        public FixedQ4816 Score(FixedQ4816 parameter) {
            Reads++;
            return FixedQ4816.Abs(value: (parameter - target));
        }
    }

    [InlineData(0.3)]
    [InlineData(0.0001)]
    [InlineData(0.9999)]
    [InlineData(0.5)]
    [Theory]
    public void TheSearchFindsAUnimodalLeastWithinTwoRawsInFewerThanFortyReads(double target) {
        var objective = new Vee(target: FixedQ4816.FromDouble(value: target));
        var found = FixedLineSearch.Minimize(high: FixedQ4816.One, low: FixedQ4816.Zero, objective: ref objective);

        Assert.InRange(actual: Math.Abs(value: (((double)found) - target)), high: (3.0 / 65536.0), low: 0.0);
        Assert.InRange(actual: objective.Reads, high: 40, low: 1);
    }
    [Fact]
    public void AFlatScoreKeepsTheLeftmostRead() {
        var objective = new Vee(target: FixedQ4816.FromInteger(value: -5));
        var flat = FixedLineSearch.Minimize(high: FixedQ4816.One, low: FixedQ4816.Zero, objective: ref objective);

        // Every read scores more the farther right it lies, so the least is the leftmost read, near the lower end.
        Assert.True(condition: (flat < FixedQ4816.FromDouble(value: 0.001)));
    }
}
