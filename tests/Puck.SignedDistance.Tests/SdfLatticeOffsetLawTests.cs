using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfLatticeOffsetLawTests {
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AResolvedSolidCannotDiscardAnUnresolvedComponent(bool otherSolid, bool connected) {
        // The ball spans several samples in every direction. The distant
        // positive minimum can be isolated or joined by a folded outer shell.
        const int Width = 15, Height = 9;
        var values = new float[Width * Height * Height];
        for (var i = 0; i < values.Length; i++) {
            var point = new Vector3(i % Width, i / Width % Height, i / (Width * Height));
            var ball = Vector3.Distance(point, new Vector3(4f)) - 2.1f;
            var other = Vector3.Distance(point, new Vector3(11.5f, 4f, 4f)) - 0.2f;
            var value = otherSolid ? MathF.Min(ball, other) : ball;
            if (connected && point.Y == 4f && point.Z == 4f && point.X is >= 7f and <= 10f) { value = 0.36f; }
            values[i] = value;
        }
        using var grid = new SdfSampledLattice(Vector3.Zero, Vector3.One, Width, Height, Height, values, new int[values.Length]);
        using var scan = grid.BeginFloorOffset();
        while (!scan.Advance(WorkBudget.Until(1))) { }
        if (otherSolid && !connected) {
            Assert.True(grid.FloorOffset > 0.3f);
        } else {
            Assert.Equal(0f, grid.FloorOffset);
        }
    }
}
