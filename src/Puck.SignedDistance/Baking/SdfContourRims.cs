using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.SignedDistance.Queries;
using System.Numerics;

namespace Puck.SignedDistance.Baking;

// The two sides of a crease can end in one cell. A triangle across the end can face out
// along its lattice edge but lie on the other branch of the field. Check such triangles
// with the same analytic field that placed the crossings. Use the welded fan before its
// crease copies are made, so a placement changes every incident triangle together.
internal static class SdfContourRims {
    public static IEnumerable<bool> Settle(SdfContour contour, Memory<int> quads, Memory<sbyte> axes,
        OwnedBuffer<int> starts, OwnedBuffer<int> around, SdfFieldEvaluator field, float cell) {
        if (!(cell > 0f)) { yield break; }
        var spacing = FixedQ4816.FromDouble(Math.Clamp(0.125f * cell, 8f / 65536f, 0.001f));
        var fan = new Fan(contour, quads, axes, starts, around, field, spacing, cell);
        for (var quad = 0; quad < quads.Length / 4; quad++) {
            if ((quad & 31) == 31) { yield return false; }
            var corners = quads.Span.Slice(4 * quad, 4);
            var first = new Triangle(corners[0], corners[1], corners[2]);
            var second = new Triangle(corners[0], corners[2], corners[3]);
            if (fan.Reversed(first, out var normal)) {
                foreach (var _ in fan.Place(first, normal)) { yield return false; }
            }
            if (second.B != second.C && fan.Reversed(second, out normal)) {
                foreach (var _ in fan.Place(second, normal)) { yield return false; }
            }
        }
    }

    private readonly record struct Triangle(int A, int B, int C);

    private sealed class Fan(SdfContour contour, Memory<int> quads, Memory<sbyte> axes, OwnedBuffer<int> starts,
        OwnedBuffer<int> around, SdfFieldEvaluator field, FixedQ4816 spacing, float cell) {
        private static FixedPosition Fixed(Vector3 point) => FixedPosition.FromLocal(FixedVector3.FromVector3(point));

        private Vector3 Slope(Vector3 point) => field.TryGradient(Fixed(point), out var slope, spacing)
            ? slope.ToVector3() : Vector3.Zero;

        // At a crease the three measured normals can belong to different faces.
        // Elsewhere omit a probe if their mean is within the shading crease
        // tolerance of the face, including the loss of length from disagreement.
        private static readonly float Agreement = (float)(1.0 + 2.0 * SdfContour.CreaseCosine);

        public bool Reversed(Triangle t, out Vector3 normal) {
            normal = default;
            var a = contour.PositionOf(t.A);
            var b = contour.PositionOf(t.B);
            var c = contour.PositionOf(t.C);
            var area = Vector3.Cross(b - a, c - a);
            var mean = contour.NormalOf(t.A) + contour.NormalOf(t.B) + contour.NormalOf(t.C);
            var dot = Vector3.Dot(mean, area);
            if (dot > 0f && dot * dot >= Agreement * Agreement * area.LengthSquared() &&
                (!contour.HasFeatures || !(contour.Features.Span[t.A] || contour.Features.Span[t.B] || contour.Features.Span[t.C]))) { return false; }
            var slope = Slope((a + b + c) / 3f);
            if (!(Vector3.Dot(area, slope) < 0f)) { return false; }
            normal = Vector3.Normalize(slope);
            return true;
        }

        public IEnumerable<bool> Place(Triangle t, Vector3 normal) {
            var a = contour.PositionOf(t.A);
            var b = contour.PositionOf(t.B);
            var c = contour.PositionOf(t.C);
            var area = Vector3.Cross(b - a, c - a);
            yield return false;

            // Reorient a corner in the surface's tangent plane. Its area along the
            // field normal is affine in that corner, with derivative (b - c) x n.
            var limit = MathF.Max(0.45f * cell, 0.4f * MathF.Max(Vector3.Distance(a, b),
                MathF.Max(Vector3.Distance(b, c), Vector3.Distance(c, a))));
            var best = limit * limit;
            var chosen = -1;
            var move = Vector3.Zero;
            var current = t;
            for (var i = 0; i < 3; i++) {
                var vertex = current.A;
                var start = contour.PositionOf(vertex);
                var across = contour.PositionOf(current.B) - contour.PositionOf(current.C);
                var direction = Vector3.Cross(across, normal);
                var magnitude = direction.LengthSquared();
                // A surface branch can curve back over the tangent intersection.
                // Try its own nearest point before moving the corner along the rim.
                var local = Slope(start);
                if (local.LengthSquared() > 0f && field.TryDistance(Fixed(start), out var value, out _)) {
                    var foot = -local * ((float)(double)value / local.LengthSquared());
                    Try(foot);
                    Try(0.5f * foot);
                }
                if (magnitude > 0f) {
                    var amount = (0.1f * area.Length() - Vector3.Dot(normal, area)) / magnitude;
                    Try(direction * amount);
                }
                // At the meeting line, moving towards one face can put the whole
                // triangle on that face with a smaller shift than turning the face.
                var unit = Vector3.Normalize(area);
                var tangent = Vector3.Normalize(Vector3.Cross(across, unit));
                var edge = Vector3.Normalize(across);
                for (var step = 1; step <= 7; step++) {
                    var distance = limit * (step * step / 64f);
                    if (distance * distance >= best) { break; }
                    Try(distance * unit);
                    Try(-distance * unit);
                    Try(distance * normal);
                    Try(-distance * normal);
                    Try(distance * tangent);
                    Try(-distance * tangent);
                    Try(distance * edge);
                    Try(-distance * edge);
                    Try(distance * (tangent + unit) * 0.70710678f);
                    Try(distance * (tangent - unit) * 0.70710678f);
                    Try(distance * (-tangent + unit) * 0.70710678f);
                    Try(distance * (-tangent - unit) * 0.70710678f);
                    yield return false;
                }
                current = new(current.B, current.C, current.A);

                void Try(Vector3 delta) {
                    var cost = delta.LengthSquared();
                    if (!(cost > 0f && cost < best)) { return; }
                    var p = start + delta;
                    if (!Outward(current, vertex, p, 0) || !Fits(vertex, p)) { return; }
                    (chosen, move, best) = (vertex, p, cost);
                }
            }
            if (chosen >= 0) {
                var positions = contour.Positions.Span.Slice(3 * chosen, 3);
                (positions[0], positions[1], positions[2]) = (move.X, move.Y, move.Z);
            }
        }

        private bool Fits(int vertex, Vector3 point) {
            if (!field.TryDistance(Fixed(point), out var value, out _)) { return false; }
            if (Math.Abs((double)value) > 0.15 * cell &&
                (!field.TryDistance(Fixed(contour.PositionOf(vertex)), out var before, out _) ||
                Math.Abs((double)value) >= Math.Abs((double)before))) { return false; }
            for (var at = starts[vertex]; at < starts[vertex + 1]; at++) {
                var quad = around[at];
                var corners = quads.Span.Slice(4 * quad, 4);
                var axis = quad < axes.Length ? axes.Span[quad] : (sbyte)0;
                if (!Outward(new(corners[0], corners[1], corners[2]), vertex, point, axis, neighbour: true) ||
                    (corners[2] != corners[3] && !Outward(new(corners[0], corners[2], corners[3]), vertex, point, axis, neighbour: true))) { return false; }
            }
            return true;
        }

        private bool Outward(Triangle t, int vertex, Vector3 point, sbyte axis, bool neighbour = false) {
            if (t.A != vertex && t.B != vertex && t.C != vertex) { return true; }
            var a = t.A == vertex ? point : contour.PositionOf(t.A);
            var b = t.B == vertex ? point : contour.PositionOf(t.B);
            var c = t.C == vertex ? point : contour.PositionOf(t.C);
            var area = Vector3.Cross(b - a, c - a);
            var length = area.Length();
            if (!(length > 0f)) { return false; }
            if (axis != 0) {
                var patches = contour.HasPatches
                    ? SdfContour.At(contour.Patches.Span, t.A) + SdfContour.At(contour.Patches.Span, t.B) + SdfContour.At(contour.Patches.Span, t.C)
                    : Vector3.Zero;
                if (!SdfContourFacing.FacesOut(axis, (a.X, a.Y, a.Z), (b.X, b.Y, b.Z), (c.X, c.Y, c.Z),
                    (patches.X, patches.Y, patches.Z))) { return false; }
            }
            var along = Vector3.Dot(area, Slope((a + b + c) / 3f));
            if (along > 0f) { return true; }
            if (!neighbour) { return false; }
            // Two adjacent triangles can straddle the same crease. A move can
            // leave an already reversed neighbour for its own turn to correct,
            // provided its alignment improves and no sound neighbour turns.
            a = contour.PositionOf(t.A);
            b = contour.PositionOf(t.B);
            c = contour.PositionOf(t.C);
            var before = Vector3.Cross(b - a, c - a);
            return along * before.Length() > Vector3.Dot(before, Slope((a + b + c) / 3f)) * length;
        }
    }
}
