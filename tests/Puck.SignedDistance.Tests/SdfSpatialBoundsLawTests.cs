using Puck.Maths;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfSpatialBoundsLawTests {
    [Fact]
    public void SaturatedUnknownFieldAndUnitMixBoundDensityAndScale() {
        var field = new SdfShadeExpression("field", [new("input", Name: "sample.position")], Name: "height");
        var mix = new SdfShadeExpression("mix", [new("saturate", [field]), Constant(0.25f), new("input", Name: "sample.rank")]);
        var program = SdfSpatialProgram.Of(new SdfSpatialDefinition("scatter-bounds", [new("scale", mix), new("density", new("*", [mix, Constant(0.5f)]))]));
        var region = new SdfSpatialRegion(Rank: new(lower: FixedQ4816.Zero, upper: FixedQ4816.One), Box: FixedAabb.Everywhere,
            LocalBox: FixedAabb.Everywhere, Altitude: FixedInterval.Entire, Slope: FixedInterval.Entire, Seed: 0);
        var fields = SdfSpatialProgram.UnknownFields;
        Span<FixedInterval> scale = stackalloc FixedInterval[1];

        Assert.True(program.OutputBounds(kind: SdfSpatialOutputKind.Scale, region: in region, lanes: scale, fields: fields));
        Assert.Equal(new FixedInterval(lower: FixedQ4816.Zero, upper: FixedQ4816.One), scale[0]);
        Assert.Equal(new FixedInterval(lower: FixedQ4816.Zero, upper: FixedQ4816.FromDouble(value: 0.5)), program.DensityBounds(region: in region, fields: fields));
    }

    [Theory]
    [InlineData(1L, 4L, 3L, false)]
    [InlineData(4L, 1L, 2L, false)]
    [InlineData(-4_000_000_000_000_000_000L, 6_000_000_000_000_000_000L, -8_223_372_036_854_775_808L, true)]
    public void ScaleMixBoundsContainRoundedAndWrappedResults(long from, long to, long expected, bool wraps) {
        var program = SdfSpatialProgram.Of(new SdfSpatialDefinition("scale-mix", [new("scale", new("mix", [
            new("input", Name: "surface.slope"), new("input", Name: "surface.altitude"), Constant(0.5f)
        ]))]));
        var context = default(SdfSpatialContext) with { Slope = FixedQ4816.FromRawBits(value: from), Altitude = FixedQ4816.FromRawBits(value: to) };
        var region = default(SdfSpatialRegion) with { Slope = FixedInterval.FromPoint(value: context.Slope), Altitude = FixedInterval.FromPoint(value: context.Altitude) };
        Span<FixedInterval> scale = stackalloc FixedInterval[1];

        var result = program.Evaluate(context: in context).Scale;

        Assert.Equal(expected, result.Value);
        Assert.True(program.OutputBounds(kind: SdfSpatialOutputKind.Scale, region: in region, lanes: scale));
        Assert.Equal(wraps, scale[0].IsUnbounded);
        Assert.True(scale[0].Contains(value: result));
    }

    private static SdfShadeExpression Constant(float value) => new("constant", Type: SdfShadeType.Float, Bits: [BitConverter.SingleToUInt32Bits(value: value)]);
}
