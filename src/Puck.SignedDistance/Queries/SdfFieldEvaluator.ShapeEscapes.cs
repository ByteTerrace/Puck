using Puck.Maths;
using Puck.Text;

namespace Puck.SignedDistance.Queries;

public sealed partial class SdfFieldEvaluator {
    private static GlyphFixed CompileGlyph(SdfInstruction instruction, float glyphCell, float glyphStroke) {
        var distanceScale = FixedQ4816.FromDouble(value: instruction.Data0.Z);
        var halfDepth = FixedQ4816.FromDouble(value: Math.Max(instruction.Data0.W, glyphCell));
        var halfSize = new FixedVector2(X: FixedQ4816.FromDouble(value: instruction.Data1.Y), Y: FixedQ4816.FromDouble(value: instruction.Data1.Z));
        var band = (Half * distanceScale);
        var widen = FixedQ4816.FromDouble(value: Math.Clamp(0.5f * ((SdfProgramBuilder.GlyphThickenCells * glyphCell) - (glyphStroke * instruction.Data0.Z)), 0f,
            (SdfProgramBuilder.GlyphWidenShare * instruction.Data0.Z * 0.5f)));
        // A stroke the cell cannot hold leaves the letter out of the tier (sdfGlyph): the field stands at least a cell clear.
        var blank = (glyphCell > 0f) && (((glyphStroke * instruction.Data0.Z) + (2f * (float)(double)widen)) < (SdfProgramBuilder.GlyphHoldCells * glyphCell));

        return new(Low: GlyphUv(instruction.Data0.X), High: GlyphUv(instruction.Data0.Y),
            HalfSize: halfSize, HalfDepth: halfDepth, Band: band, DistanceScale: distanceScale, Widen: widen,
            Correction: FixedQ4816.FromDouble(value: instruction.Data1.W), Blank: (blank ? FixedQ4816.FromDouble(value: glyphCell) : FixedQ4816.Zero));
    }

    private static FixedVector2 GlyphUv(float packed) {
        var bits = BitConverter.SingleToUInt32Bits(value: packed);
        return new(X: FixedQ4816.FromDouble(value: ((bits & 0xffff) / 65535d)), Y: FixedQ4816.FromDouble(value: ((bits >> 16) / 65535d)));
    }

    private FixedQ4816 SdfGlyph(in CompiledInstruction instruction, FixedVector3 p) {
        if (instruction.Glyph != 0) { return m_glyphs![instruction.Glyph - 1].Distance(p, m_glyphAtlas!); }

        var quad = SdfBoxDistance2(new FixedVector2(X: (FixedQ4816.Abs(value: p.X) - instruction.Data1Y), Y: (FixedQ4816.Abs(value: p.Y) - instruction.Data1Z)));
        return SdfExtrudeChamfer2D(d: quad, pz: p.Z, h: instruction.Data0W, c: FixedQ4816.Zero);
    }

    // The bound-atlas branch of sdfGlyph uses the same clamped four alpha texels at pixel centres. Blank is the cell a letter
    // left out of its tier stands clear by (zero for one drawn).
    private readonly record struct GlyphFixed(FixedVector2 Low, FixedVector2 High, FixedVector2 HalfSize,
        FixedQ4816 HalfDepth, FixedQ4816 Band, FixedQ4816 DistanceScale, FixedQ4816 Widen, FixedQ4816 Correction, FixedQ4816 Blank) {
        public FixedQ4816 Distance(FixedVector3 point, FontAtlasImageData Atlas) {
            var quad = SdfBoxDistance2(new FixedVector2(X: (FixedQ4816.Abs(value: point.X) - HalfSize.X), Y: (FixedQ4816.Abs(value: point.Y) - HalfSize.Y)));

            if (Blank > FixedQ4816.Zero) { return FixedQ4816.Max(x: SdfExtrudeChamfer2D(d: quad, pz: point.Z, h: HalfDepth, c: FixedQ4816.Zero), y: Blank); }

            var distance = (quad - Widen);

            if (quad < Band) {
                static FixedQ4816 UvAmount(FixedQ4816 coordinate, FixedQ4816 size) => FixedQ4816.Clamp(
                    value: ((coordinate / FixedQ4816.Max(x: size, y: FixedQ4816.Epsilon)) * Half + Half), minimum: FixedQ4816.Zero, maximum: FixedQ4816.One);

                var x = ((FixedQ4816.Lerp(from: Low.X, to: High.X, amount: UvAmount(point.X, HalfSize.X)) * FixedQ4816.FromInteger(Atlas.Width)) - Half);
                var y = ((FixedQ4816.Lerp(from: Low.Y, to: High.Y, amount: UvAmount(point.Y, HalfSize.Y)) * FixedQ4816.FromInteger(Atlas.Height)) - Half);
                var ix = (int)(x.Value >> FixedQ4816.FractionBitCount);
                var iy = (int)(y.Value >> FixedQ4816.FractionBitCount);
                var fx = (x - FixedQ4816.FromInteger(ix));
                var fy = (y - FixedQ4816.FromInteger(iy));

                FixedQ4816 Alpha(int column, int row) => FixedQ4816.FromDouble(value: (Atlas.RgbaPixels[
                    (4 * (Math.Clamp(column, 0, Atlas.Width - 1) + Atlas.Width * Math.Clamp(row, 0, Atlas.Height - 1))) + 3] / 255d));

                var first = FixedQ4816.Lerp(from: Alpha(ix, iy), to: Alpha(ix + 1, iy), amount: fx);
                var second = FixedQ4816.Lerp(from: Alpha(ix, iy + 1), to: Alpha(ix + 1, iy + 1), amount: fx);
                var encoded = FixedQ4816.Lerp(from: first, to: second, amount: fy);
                distance = FixedQ4816.Max(x: ((((Half - encoded) * DistanceScale) - Widen) * Correction), y: distance);
            }

            return SdfExtrudeChamfer2D(d: distance, pz: point.Z, h: HalfDepth, c: FixedQ4816.Zero);
        }
    }

    private SampledRegionFixed? CompileSampledRegion(ISdfFieldSource source, SdfInstruction instruction) {
        var handle = ((int)BitConverter.SingleToUInt32Bits(value: instruction.Data1.Z));
        if (!source.TrySampledRegion(dimX: out var dimX, dimY: out var dimY, dimZ: out var dimZ, handle: handle, snapshot: out var snapshot)) { return null; }
        var cell = FixedQ4816.FromDouble(value: instruction.Data0.W);
        if (cell <= FixedQ4816.Zero) { return null; }

        var low = float.PositiveInfinity;
        var high = float.NegativeInfinity;
        foreach (var value in snapshot.Values) {
            low = MathF.Min(low, value);
            high = MathF.Max(high, value);
        }
        (m_snapshots ??= []).Add(snapshot);
        return new(Low: FixedVector3.FromVector3(new(instruction.Data0.X, instruction.Data0.Y, instruction.Data0.Z)),
            Cell: cell, Floor: FixedQ4816.FromDouble(value: instruction.Data1.W),
            X: dimX, Y: dimY, Z: dimZ, Snapshot: m_snapshots.Count - 1,
            Range: new(lower: FixedInterval.Enclosing(low).Lower, upper: FixedInterval.Enclosing(high).Upper));
    }

    // The centres of sdfSampledRegion's voxels start half a cell into the box.
    private readonly record struct SampledRegionFixed(FixedVector3 Low, FixedQ4816 Cell, FixedQ4816 Floor, int X, int Y, int Z, int Snapshot, FixedInterval Range) {
        private FixedVector3 Extent { get; } = new FixedVector3(X: FixedQ4816.FromInteger(X), Y: FixedQ4816.FromInteger(Y), Z: FixedQ4816.FromInteger(Z)) * Cell;

        public FixedInterval Bounds(IntervalVector3 point, in CompiledInstruction instruction) {
            var low = instruction.BoundsVector;
            var cell = instruction.Bounds0W;
            var high = new IntervalVector3(X: (low.X + (cell * Point(FixedQ4816.FromInteger(X)))),
                Y: (low.Y + (cell * Point(FixedQ4816.FromInteger(Y)))), Z: (low.Z + (cell * Point(FixedQ4816.FromInteger(Z)))));
            var zero = Point(FixedQ4816.Zero);
            static FixedInterval Outside(FixedInterval position, FixedInterval low, FixedInterval high, FixedInterval zero) =>
                FixedInterval.Max(zero, FixedInterval.Max(low - position, position - high));
            var outside = FixedInterval.Magnitude(x: Outside(point.X, low.X, high.X, zero),
                y: Outside(point.Y, low.Y, high.Y, zero), z: Outside(point.Z, low.Z, high.Z, zero)) + instruction.Bounds1W;

            if (outside.IsUnbounded || Range.IsUnbounded) { return FixedInterval.Entire; }
            return new(lower: FixedQ4816.Min(outside.Lower, Range.Lower), upper: FixedQ4816.Max(outside.Upper, Range.Upper));
        }

        public FixedQ4816 Distance(FixedVector3 point, List<SdfSampledSnapshot> snapshots) {
            var offset = (point - Low);
            var outside = new FixedVector3(
                X: FixedQ4816.Max(x: -offset.X, y: (offset.X - Extent.X)),
                Y: FixedQ4816.Max(x: -offset.Y, y: (offset.Y - Extent.Y)),
                Z: FixedQ4816.Max(x: -offset.Z, y: (offset.Z - Extent.Z)));
            if (outside.X > FixedQ4816.Zero || outside.Y > FixedQ4816.Zero || outside.Z > FixedQ4816.Zero) {
                return (new FixedVector3(X: FixedQ4816.Max(x: outside.X, y: FixedQ4816.Zero),
                    Y: FixedQ4816.Max(x: outside.Y, y: FixedQ4816.Zero), Z: FixedQ4816.Max(x: outside.Z, y: FixedQ4816.Zero)).Length + Floor);
            }

            var sample = ((offset / Cell) - new FixedVector3(X: Half, Y: Half, Z: Half));
            var x = (int)(sample.X.Value >> FixedQ4816.FractionBitCount);
            var y = (int)(sample.Y.Value >> FixedQ4816.FractionBitCount);
            var z = (int)(sample.Z.Value >> FixedQ4816.FractionBitCount);
            var fx = (sample.X - FixedQ4816.FromInteger(x));
            var fy = (sample.Y - FixedQ4816.FromInteger(y));
            var fz = (sample.Z - FixedQ4816.FromInteger(z));

            var values = snapshots[Snapshot];
            var (width, height, depth) = (X, Y, Z);
            FixedQ4816 Voxel(int a, int b, int c) => FixedQ4816.FromDouble(value: values.Values[Math.Clamp(a, 0, width - 1) +
                width * (Math.Clamp(b, 0, height - 1) + height * Math.Clamp(c, 0, depth - 1))]);
            FixedQ4816 Row(int b, int c) => FixedQ4816.Lerp(from: Voxel(x, b, c), to: Voxel(x + 1, b, c), amount: fx);
            FixedQ4816 Plane(int c) => FixedQ4816.Lerp(from: Row(y, c), to: Row(y + 1, c), amount: fy);

            return FixedQ4816.Lerp(from: Plane(z), to: Plane(z + 1), amount: fz);
        }
    }
}
