using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfEditReachLawTests {
    private static SdfProgram Program(int edit, float x) {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new SdfMaterial(Vector3.One));
        var origin = new Vector3(x, 0f, 0f);
        _ = builder.BeginInstance(origin, 3f).ResetPoint().PushField().Translate(origin).Sphere(radius: 1.5f, material: material);
        if (edit != 0) {
            _ = builder.ResetPoint().Translate(origin + Vector3.UnitY).Sphere(radius: 1f, material: material,
                blend: edit < 0 ? SdfBlendOp.Subtraction : SdfBlendOp.Union);
        }
        _ = builder.ResetPoint().PopField().EndInstance();
        _ = builder.BeginInstance(new Vector3(20, 0, 0), 2f).ResetPoint().Translate(new Vector3(20, 0, 0))
            .Sphere(radius: 1f, material: material).ResetPoint().EndInstance();
        return builder.Build();
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(1, 0)]
    [InlineData(0, 5)]
    public void ChangedVoxelsAndCrossingEdgesLieInsideBothDirections(int edit, int x) {
        var before = Program(0, 0);
        var after = Program(edit, x);
        var a = new SdfFieldEvaluator(before);
        var b = new SdfFieldEvaluator(after);
        var cell = FixedQ4816.FromDouble(0.25);
        var reach = SdfEditReach.Between(before, after, cell);
        Assert.False(reach.IsEmpty || reach.IsEverywhere);
        Assert.Equal(reach, SdfEditReach.Between(after, before, cell));
        Assert.False(reach.Contains(FixedVector3.UnitX * FixedQ4816.FromInteger(20)));
        Assert.True(SdfEditReach.Between(before, Program(0, 0), cell).IsEmpty);
        var changed = 0;
        for (var i = -16; i <= 88; i++) {
            for (var j = -12; j <= 12; j++) {
                for (var k = -12; k <= 12; k++) {
                    var point = FixedVector3.FromVector3(new Vector3(i, j, k) * 0.25f);
                    var pos = FixedPosition.FromLocal(point);
                    Assert.True(a.TryDistance(pos, out var left, out var oldMaterial));
                    Assert.True(b.TryDistance(pos, out var right, out var newMaterial));
                    if ((left <= FixedQ4816.Zero) == (right <= FixedQ4816.Zero) &&
                        (left > cell && right > cell || left < -cell && right < -cell ||
                         left == right && oldMaterial == newMaterial)) { continue; }
                    changed++;
                    Assert.True(reach.Contains(point));
                }
            }
        }
        Assert.True(changed > 0);
    }

    [Fact]
    public void OnlyExactUnchangedPagesSurviveAndTheOldReaderStands() {
        var before = Program(0, 0);
        var after = Program(0, 5);
        var step = FixedQ4816.FromDouble(0.25);
        SdfDistanceGrid Grid(SdfProgram program) => SdfDistanceGrid.TryCoverBox(
            exact: new SdfFieldEvaluator(program), min: FixedVector3.Zero,
            max: FixedVector3.FromVector3(new Vector3(24, 2, 2)), cellSize: step)!;
        var previous = Grid(before);
        var partial = Grid(after);
        var fresh = Grid(after);
        for (var x = 0; x < previous.CornerCountX; x++) {
            Assert.True(previous.TryCornerDistance(x, 0, 0, out _, out _));
        }
        var kept = partial.CarryPages(previous, SdfEditReach.Between(before, after, step));
        Assert.InRange(kept, 1L, previous.BakedCornerCount - 1L);
        for (var x = 0; x < partial.CornerCountX; x++) {
            Assert.True(fresh.TryCornerDistance(x, 0, 0, out var distance, out var material));
            Assert.True(partial.TryCornerDistance(x, 0, 0, out var actual, out var actualMaterial));
            Assert.Equal(distance, actual);
            Assert.Equal(material, actualMaterial);
        }
        Assert.True(previous.TryCornerDistance(0, 0, 0, out var held, out _));
        Assert.True(held < FixedQ4816.Zero);
    }
}
