using Puck.Maths;

namespace Puck.SignedDistance.Queries;

// THE ESCAPES' DUALS: the forward-mode reading of each hand-written shape the point walk reads through EvaluateShapeEscape
// (a convex polygon, a path's fill or stroke, a glyph and a sampled region), so the gradient walk
// (SdfFieldEvaluator.Gradient.cs) takes such a shape's slope as it takes a formula's: one walk carrying the point's world
// Jacobian, where a tetrahedral stencil read the shape's distance at four more points. Each rule mirrors its point
// reading step for step (ShapeEscapes.cs, Path.cs, SdfConvexPolygonSolid) and decides every branch (the nearest edge,
// a clamp, an atlas texel or a voxel) by the values as that reading does, so at a crease it answers the face the point
// reads. The value the walk keeps is the point reading's own; these answer the slope. The star and regular polygon are a
// shared formula (SdfFieldFormulas.PolygonStar) whose dual the generator lowers with the rest. Every operation is integer
// arithmetic on raws, deterministic on every machine.
public sealed partial class SdfFieldEvaluator {
    // An escape's slope at a dual point (its gradient along the world axes), or false for a shape with no dual rule here.
    private bool TryEscapeSlope(in CompiledInstruction instruction, FixedGradient3 p, out FixedVector3 slope) {
        var dual = instruction.ShapePointAction switch {
            SdfShapePointAction.ConvexPolygon => DualConvexPolygonSolid(instruction: in instruction, p: p),
            SdfShapePointAction.Path => DualPathSolid(instruction: in instruction, p: p),
            SdfShapePointAction.SampledRegion => (instruction.SampledRegion != 0 ? DualSampledRegion(p, m_samples![instruction.SampledRegion - 1]) : FarDistance),
            SdfShapePointAction.Glyph => DualGlyph(instruction: in instruction, p: p),
            _ => (FixedGradient?)null,
        };

        slope = (dual?.Gradient ?? FixedVector3.Zero);
        return dual.HasValue;
    }

    // sdfBoxDistance2 over a dual q = |p| - halfSize.
    private static FixedGradient DualBoxDistance2(FixedGradient2 q) => FixedGradients.Add(
        a: FixedGradients.Length(a: FixedGradients.Vec2(x: FixedGradients.Max(a: q.X, b: FixedQ4816.Zero), y: FixedGradients.Max(a: q.Y, b: FixedQ4816.Zero))),
        b: FixedGradients.Min(a: FixedGradients.Max(a: q.X, b: q.Y), b: FixedQ4816.Zero)
    );
    // sdfExtrudeChamfer2D over a dual profile distance and height: the box of the two, met by the bevel arm.
    private static FixedGradient DualExtrudeChamfer2D(FixedGradient d, FixedGradient pz, FixedQ4816 h, FixedQ4816 c) {
        var w = FixedGradients.Vec2(x: d, y: FixedGradients.Subtract(a: FixedGradients.Abs(a: pz), b: h));

        return FixedGradients.Max(
            a: DualBoxDistance2(q: w),
            b: FixedGradients.Multiply(a: FixedGradients.Add(a: FixedGradients.Add(a: w.X, b: w.Y), b: c), b: SqrtHalf)
        );
    }
    // sdfRevolve2D over a dual point: the meridian point (|p.xz| - o, p.y).
    private static FixedGradient2 DualRevolve2D(FixedGradient3 p, FixedQ4816 o) => FixedGradients.Vec2(
        x: FixedGradients.Subtract(a: FixedGradients.Length(a: FixedGradients.Vec2(x: p.X, y: p.Z)), b: o),
        y: p.Y
    );

    // SdfPolygon2D over a dual point: the least distance to an edge, by the envelope of the nearest edge's projection,
    // negated by the crossing parity the point reading counts.
    private FixedGradient DualPolygon2D<TEdges>(FixedGradient2 p, TEdges edges) where TEdges : struct, IEdges, allows ref struct {
        var d = (FixedGradient)FarDistance;
        var normal = FixedVector2.Zero;
        var negate = false;
        var point = p.Value;

        for (var index = 0; (index < edges.Count); index++) {
            var (a, b) = edges[index];
            var e = (b - a);
            var w = FixedGradients.Subtract(a: p, b: a);
            var t = FixedGradients.SegmentParameter(p: w, s: e);

            var candidate = FixedGradients.Length(a: FixedGradients.Subtract(a: w, b: FixedGradients.Multiply(a: e, b: t)));

            var offset = w.Value;
            var c1 = (point.Y >= a.Y);
            var c2 = (point.Y < b.Y);
            var c3 = (((((Int128)e.X.Value) * offset.Y.Value) - (((Int128)e.Y.Value) * offset.X.Value)) > Int128.Zero);

            if (candidate.Value < d.Value) {
                d = candidate;
                // At a render hit the rounded projection residual can be exactly
                // zero. On an open segment the distance still slopes across the
                // edge. On the line, parity takes the non-positive side of the
                // cross product, or the upper side of a horizontal edge.
                normal = m_reading != SdfFieldReading.Render || t.Value <= FixedQ4816.Zero || t.Value >= FixedQ4816.One
                    ? FixedVector2.Zero
                    : e.Y == FixedQ4816.Zero && offset.Y == FixedQ4816.Zero ? new(FixedQ4816.Zero, FixedQ4816.One)
                    : c3 ? new(-e.Y, e.X) : new(e.Y, -e.X);
            }

            if ((c1 && c2 && c3) || (!c1 && !c2 && !c3)) {
                negate = !negate;
            }
        }

        if (normal != FixedVector2.Zero) {
            // Length contracts the point Jacobian with the unit edge normal.
            // Keep the point reader's distance and the contact reading intact.
            var slope = FixedGradients.Length(new FixedGradient2(new(normal.X, p.X.Gradient), new(normal.Y, p.Y.Gradient)));
            d = new(d.Value, slope.Gradient);
        }
        return (negate ? FixedGradients.Negate(a: d) : d);
    }
    // SdfPathStrokeEdge over a dual point: the hull of the two end disks, the larger alone when it holds the other.
    private static FixedGradient DualPathStrokeEdge(FixedGradient2 p, FixedVector2 a, FixedVector2 b, FixedQ4816 ra, FixedQ4816 rb) {
        var ab = (b - a);
        var length = ab.Length;

        if (FixedQ4816.Abs(value: (ra - rb)) >= length) {
            return ((ra >= rb)
                ? FixedGradients.Subtract(a: FixedGradients.Length(a: FixedGradients.Subtract(a: p, b: a)), b: ra)
                : FixedGradients.Subtract(a: FixedGradients.Length(a: FixedGradients.Subtract(a: p, b: b)), b: rb));
        }

        var u = (ab / length);
        var v = FixedGradients.Subtract(a: p, b: a);
        var x = FixedGradients.Dot(a: v, b: u);
        var y = FixedGradients.Abs(a: FixedGradients.Subtract(a: FixedGradients.Multiply(a: v.X, b: u.Y), b: FixedGradients.Multiply(a: v.Y, b: u.X)));
        var k = ((ra - rb) / length);
        var c = FixedQ4816.Sqrt(value: FixedQ4816.Max(x: FixedQ4816.Zero, y: (FixedQ4816.One - (k * k))));
        var along = ((x.Value * c) - (y.Value * k));

        if (along < FixedQ4816.Zero) {
            return FixedGradients.Subtract(a: FixedGradients.Length(a: v), b: ra);
        }
        if (along > (length * c)) {
            return FixedGradients.Subtract(a: FixedGradients.Length(a: FixedGradients.Subtract(a: p, b: b)), b: rb);
        }

        return FixedGradients.Subtract(a: FixedGradients.Add(a: FixedGradients.Multiply(a: x, b: k), b: FixedGradients.Multiply(a: y, b: c)), b: ra);
    }
    // SdfPathSolid over a dual point: the fill or the stroke, extruded to the half-depth through the plain join.
    private FixedGradient DualPathSolid(in CompiledInstruction instruction, FixedGradient3 p) {
        var edges = instruction.PathEdges.In(m_edges);
        var q = FixedGradients.Vec2(x: p.X, y: p.Y);
        FixedGradient distance2D;

        if (instruction.Data1Y > Half) {
            distance2D = FarDistance;
            foreach (var edge in edges) {
                distance2D = FixedGradients.Min(a: distance2D, b: DualPathStrokeEdge(a: edge.A, b: edge.B, p: q, ra: edge.RadiusA, rb: edge.RadiusB));
            }
        } else {
            distance2D = DualPolygon2D(edges: new PathEdges(edges: edges), p: q);
        }

        return DualExtrudeChamfer2D(c: FixedQ4816.Zero, d: distance2D, h: instruction.Data0W, pz: p.Z);
    }
    // SdfConvexPolygonSolid over a dual point, less its rounding: the profile extruded or revolved.
    private FixedGradient DualConvexPolygonSolid(in CompiledInstruction instruction, FixedGradient3 p) {
        var edges = new PolygonEdges(vertices: instruction.ConvexPolygonVertices.In(m_vertices));
        var solid = ((instruction.Data1Y > Half)
            ? DualExtrudeChamfer2D(c: instruction.Data1Z, d: DualPolygon2D(edges: edges, p: FixedGradients.Vec2(x: p.X, y: p.Y)), h: instruction.Data0W, pz: p.Z)
            : DualPolygon2D(edges: edges, p: DualRevolve2D(o: instruction.Data0W, p: p)));

        return FixedGradients.Subtract(a: solid, b: instruction.Data1W);
    }
    // SdfGlyph over a dual point: the atlas letter's bilinear field inside its band, met with its quad, extruded; the
    // quad alone for a glyph read without an atlas.
    private FixedGradient DualGlyph(in CompiledInstruction instruction, FixedGradient3 p) {
        if (instruction.Glyph == 0) {
            var plain = DualBoxDistance2(q: FixedGradients.Vec2(
                x: FixedGradients.Subtract(a: FixedGradients.Abs(a: p.X), b: instruction.Data1Y),
                y: FixedGradients.Subtract(a: FixedGradients.Abs(a: p.Y), b: instruction.Data1Z)));

            return DualExtrudeChamfer2D(c: FixedQ4816.Zero, d: plain, h: instruction.Data0W, pz: p.Z);
        }

        var glyph = m_glyphs![instruction.Glyph - 1];
        var quad = DualBoxDistance2(q: FixedGradients.Vec2(
            x: FixedGradients.Subtract(a: FixedGradients.Abs(a: p.X), b: glyph.HalfSize.X),
            y: FixedGradients.Subtract(a: FixedGradients.Abs(a: p.Y), b: glyph.HalfSize.Y)));

        if (glyph.Blank > FixedQ4816.Zero) {
            return FixedGradients.Max(a: DualExtrudeChamfer2D(c: FixedQ4816.Zero, d: quad, h: glyph.HalfDepth, pz: p.Z), b: glyph.Blank);
        }

        var distance = FixedGradients.Subtract(a: quad, b: glyph.Widen);

        if (quad.Value < glyph.Band) {
            var atlas = m_glyphAtlas!;
            var x = FixedGradients.Subtract(
                a: FixedGradients.Multiply(a: FixedGradients.Lerp(a: glyph.Low.X, b: glyph.High.X, t: DualUvAmount(coordinate: p.X, size: glyph.HalfSize.X)), b: FixedQ4816.FromInteger(value: atlas.Width)),
                b: Half);
            var y = FixedGradients.Subtract(
                a: FixedGradients.Multiply(a: FixedGradients.Lerp(a: glyph.Low.Y, b: glyph.High.Y, t: DualUvAmount(coordinate: p.Y, size: glyph.HalfSize.Y)), b: FixedQ4816.FromInteger(value: atlas.Height)),
                b: Half);
            var ix = (int)(x.Value.Value >> FixedQ4816.FractionBitCount);
            var iy = (int)(y.Value.Value >> FixedQ4816.FractionBitCount);
            var fx = FixedGradients.Subtract(a: x, b: FixedQ4816.FromInteger(value: ix));
            var fy = FixedGradients.Subtract(a: y, b: FixedQ4816.FromInteger(value: iy));

            FixedQ4816 Alpha(int column, int row) => FixedQ4816.FromDouble(value: (atlas.RgbaPixels[
                (4 * (Math.Clamp(column, 0, atlas.Width - 1) + atlas.Width * Math.Clamp(row, 0, atlas.Height - 1))) + 3] / 255d));

            var first = FixedGradients.Lerp(a: Alpha(column: ix, row: iy), b: Alpha(column: (ix + 1), row: iy), t: fx);
            var second = FixedGradients.Lerp(a: Alpha(column: ix, row: (iy + 1)), b: Alpha(column: (ix + 1), row: (iy + 1)), t: fx);
            var encoded = FixedGradients.Lerp(a: first, b: second, t: fy);
            var lettered = FixedGradients.Multiply(
                a: FixedGradients.Subtract(a: FixedGradients.Multiply(a: FixedGradients.Subtract(a: Half, b: encoded), b: glyph.DistanceScale), b: glyph.Widen),
                b: glyph.Correction);

            distance = FixedGradients.Max(a: lettered, b: distance);
        }

        return DualExtrudeChamfer2D(c: FixedQ4816.Zero, d: distance, h: glyph.HalfDepth, pz: p.Z);
    }
    // GlyphFixed's UV amount over a dual coordinate: its place across the letter's half-size, clamped to [0, 1].
    private static FixedGradient DualUvAmount(FixedGradient coordinate, FixedQ4816 size) => FixedGradients.Clamp(
        a: FixedGradients.Add(a: FixedGradients.Multiply(a: FixedGradients.Divide(a: coordinate, b: FixedQ4816.Max(x: size, y: FixedQ4816.Epsilon)), b: Half), b: Half),
        high: FixedQ4816.One,
        low: FixedQ4816.Zero
    );
    // SampledRegionFixed.Distance over a dual point: the distance to the box outside it plus its floor, else the
    // trilinear blend of the voxels about the point.
    private FixedGradient DualSampledRegion(FixedGradient3 p, SampledRegionFixed region) {
        var offset = FixedGradients.Subtract(a: p, b: region.Low);
        var extent = (new FixedVector3(X: FixedQ4816.FromInteger(value: region.X), Y: FixedQ4816.FromInteger(value: region.Y), Z: FixedQ4816.FromInteger(value: region.Z)) * region.Cell);
        var outside = FixedGradients.Vec3(
            x: FixedGradients.Max(a: FixedGradients.Negate(a: offset.X), b: FixedGradients.Subtract(a: offset.X, b: extent.X)),
            y: FixedGradients.Max(a: FixedGradients.Negate(a: offset.Y), b: FixedGradients.Subtract(a: offset.Y, b: extent.Y)),
            z: FixedGradients.Max(a: FixedGradients.Negate(a: offset.Z), b: FixedGradients.Subtract(a: offset.Z, b: extent.Z)));
        var reach = outside.Value;

        if ((reach.X > FixedQ4816.Zero) || (reach.Y > FixedQ4816.Zero) || (reach.Z > FixedQ4816.Zero)) {
            return FixedGradients.Add(
                a: FixedGradients.Length(a: FixedGradients.Vec3(
                    x: FixedGradients.Max(a: outside.X, b: FixedQ4816.Zero),
                    y: FixedGradients.Max(a: outside.Y, b: FixedQ4816.Zero),
                    z: FixedGradients.Max(a: outside.Z, b: FixedQ4816.Zero))),
                b: region.Floor);
        }

        var sample = FixedGradients.Subtract(a: FixedGradients.Divide(a: offset, b: region.Cell), b: new FixedVector3(X: Half, Y: Half, Z: Half));
        var x = (int)(sample.X.Value.Value >> FixedQ4816.FractionBitCount);
        var y = (int)(sample.Y.Value.Value >> FixedQ4816.FractionBitCount);
        var z = (int)(sample.Z.Value.Value >> FixedQ4816.FractionBitCount);
        var fx = FixedGradients.Subtract(a: sample.X, b: FixedQ4816.FromInteger(value: x));
        var fy = FixedGradients.Subtract(a: sample.Y, b: FixedQ4816.FromInteger(value: y));
        var fz = FixedGradients.Subtract(a: sample.Z, b: FixedQ4816.FromInteger(value: z));

        FixedQ4816 Voxel(int a, int b, int c) => FixedQ4816.FromDouble(value: m_snapshots![region.Snapshot].Values[Math.Clamp(a, 0, region.X - 1) +
            region.X * (Math.Clamp(b, 0, region.Y - 1) + region.Y * Math.Clamp(c, 0, region.Z - 1))]);
        FixedGradient Row(int b, int c) => FixedGradients.Lerp(a: Voxel(a: x, b: b, c: c), b: Voxel(a: (x + 1), b: b, c: c), t: fx);
        FixedGradient Plane(int c) => FixedGradients.Lerp(a: Row(b: y, c: c), b: Row(b: (y + 1), c: c), t: fy);

        return FixedGradients.Lerp(a: Plane(c: z), b: Plane(c: (z + 1)), t: fz);
    }
}
