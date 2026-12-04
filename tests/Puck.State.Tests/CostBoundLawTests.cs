using Xunit;

using Puck.Maths;

namespace Puck.State.Tests;

public sealed class CostBoundLawTests {
    [Fact]
    public void UncertaintyAndOverflowSurviveCompositionExceptProvedZeroRepetition() {
        var unknown = CostBound.Unmodeled(reason: "missing kernel");

        Assert.True(condition: (unknown + CostBound.Known(cycles: 5)).IsUnmodeled);
        Assert.True(condition: CostBound.Max(
            left: CostBound.Known(cycles: long.MaxValue),
            right: unknown
        ).IsUnmodeled);
        Assert.True(condition: (CostBound.Known(cycles: long.MaxValue) + CostBound.Known(cycles: 1)).IsOverflow);
        Assert.True(condition: (CostBound.Known(cycles: long.MaxValue) * 2).IsOverflow);
        Assert.Equal(
            CostBound.Zero,
            (unknown * 0)
        );
        Assert.Equal(
            CostBound.Zero,
            (CostBound.Overflow * 0)
        );
    }
}
