using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.SignedDistance.Queries;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Puck.SignedDistance.Baking;

// The two sides of a crease can end in one cell. A triangle across the end can face out
// along its lattice edge but lie on the other branch of the field. Check such triangles
// with the same analytic field that placed the crossings. Use the welded fan before its
// crease copies are made, so a placement changes every incident triangle together.
public sealed partial record SdfContour {
    /// <summary>Checks triangles across material seams and sharp rims against the original field. A cut welds
    /// crease copies by position so the incident triangles on both sides follow any correction.</summary>
    /// <param name="vertices">All original and cut positions in vertex order.</param>
    /// <param name="indices">The material triangles.</param>
    /// <param name="sites">The first vertex at each welded position.</param>
    /// <param name="field">The group's projected field.</param>
    /// <param name="cell">The finest spacing in metres.</param>
    /// <param name="allocator">The group's allocator.</param>
    /// <param name="workspace">The group's native charge.</param>
    /// <returns>Work resumed between fan and triangle checks.</returns>
    public SdfLatticeSteps BeginSettleCut(Memory<Vector3> vertices, ReadOnlyMemory<uint> indices, ReadOnlyMemory<int> sites,
        SdfFieldEvaluator field, float cell,
        IAllocator? allocator, IAllocationObserver? workspace) =>
        new(SdfContourRims.SettleCut(this, vertices, indices, sites, field, cell, allocator, workspace));

    /// <summary>Checks every face on an indexed field, and opposed faces on a direct field, after welding. Includes
    /// triangles and sites added after the material cut, irrespective of the contour's original size.</summary>
    /// <param name="vertices">The mesh positions, including all shading copies.</param>
    /// <param name="indices">Three vertex indices per triangle.</param>
    /// <param name="sites">The first vertex at each welded position.</param>
    /// <param name="field">The group's projected field.</param>
    /// <param name="cell">The finest spacing in metres.</param>
    /// <param name="allocator">The group's allocator.</param>
    /// <param name="workspace">The group's native charge.</param>
    /// <param name="moved">Set to true if a welded position changes.</param>
    /// <param name="probes">The indexed field's completed centre checks, or null for the full CPU walk.</param>
    /// <returns>Work resumed between fan and triangle checks.</returns>
    public SdfLatticeSteps BeginSettleFans(Memory<Vector3> vertices, ReadOnlyMemory<uint> indices,
        ReadOnlyMemory<int> sites, SdfFieldEvaluator field, float cell,
        IAllocator? allocator, IAllocationObserver? workspace, StrongBox<bool>? moved = null, SdfFanProbes? probes = null) =>
        new(SdfContourRims.SettleFans(this, vertices, indices, sites, field, cell, allocator, workspace, moved, probes));
}

internal static class SdfContourRims {
    internal static FixedQ4816 Spacing(float cell) =>
        FixedQ4816.FromDouble(Math.Clamp(0.125f * cell, 8f / 65536f, 0.001f));
    public static IEnumerable<bool> Settle(SdfContour contour, Memory<int> quads, Memory<sbyte> axes,
        OwnedBuffer<int> starts, OwnedBuffer<int> around, SdfFieldEvaluator field, float cell) {
        if (!(cell > 0f)) { yield break; }
        var spacing = Spacing(cell);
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

    public static IEnumerable<bool> SettleCut(SdfContour contour, Memory<Vector3> vertices, ReadOnlyMemory<uint> indices,
        ReadOnlyMemory<int> sites, SdfFieldEvaluator field, float cell, IAllocator? allocator, IAllocationObserver? workspace) {
        if (!(cell > 0f) || contour.VertexCount >= vertices.Length) { yield break; }
        var spacing = Spacing(cell);
        using var starts = new OwnedBuffer<int>(allocator, workspace);
        using var around = new OwnedBuffer<int>(allocator, workspace);
        var fan = new Fan(contour, default, default, starts, around, field, spacing, cell, vertices, indices, sites);
        using var turns = new OwnedBuffer<int>(allocator, workspace);
        for (var i = 0; i < indices.Length; i += 3) {
            if ((i & 31) == 0) { yield return false; }
            if (indices.Span[i] < contour.VertexCount && indices.Span[i + 1] < contour.VertexCount &&
                indices.Span[i + 2] < contour.VertexCount) { continue; }
            if (fan.Reversed(fan.Cut(i / 3), out _)) { turns.Add(i / 3); }
        }
        if (turns.Length == 0) { yield break; }

        foreach (var _ in Index(starts, around, vertices.Length, indices, sites)) { yield return false; }
        foreach (var _ in Correct(fan, turns, vertices, sites)) { yield return false; }
    }

    public static IEnumerable<bool> SettleFans(SdfContour contour, Memory<Vector3> vertices, ReadOnlyMemory<uint> indices,
        ReadOnlyMemory<int> sites, SdfFieldEvaluator field, float cell,
        IAllocator? allocator, IAllocationObserver? workspace, StrongBox<bool>? moved, SdfFanProbes? probes) {
        if (!(cell > 0f) || indices.IsEmpty) { yield break; }
        var spacing = Spacing(cell);
        using var starts = new OwnedBuffer<int>(allocator, workspace);
        using var around = new OwnedBuffer<int>(allocator, workspace);
        var fan = new Fan(contour, default, default, starts, around, field, spacing, cell, vertices, indices, sites);
        var indexed = field.IndexesRegions;
        if (!indexed && probes is not null) { throw new ArgumentException("Direct fields use the opposed fan pass.", nameof(probes)); }
        using var turns = probes?.Take(vertices, indices, sites, cell) ??
            OwnedBuffer<int>.OfLength(allocator, indices.Length / 3, clear: !indexed, workspace);
        if (!indexed) {
            foreach (var _ in Index(starts, around, vertices.Length, indices, sites)) { yield return false; }
            foreach (var _ in Opposed(fan, starts, around, turns)) { yield return false; }
        }

        // Indexed fields skipped the field walk at the weld. A complete fan, including all
        // its shading copies, can point the same way on the wrong side of a narrow sheet.
        // Every centre is probed. The device returns uncertain faces in mesh order.
        // Confirm them before moving any site, building adjacency only for a repair.
        var kept = 0;
        for (var i = 0; i < turns.Length; i++) {
            if ((i & 31) == 0) { yield return false; }
            var face = probes is null ? i : turns[i];
            if ((indexed || turns[i] != 0) && fan.Reversed(fan.Cut(face), out _)) { turns[kept++] = face; }
        }
        if (kept == 0) { yield break; }
        turns.Resize(kept);
        if (indexed) {
            foreach (var _ in Index(starts, around, vertices.Length, indices, sites)) { yield return false; }
        }
        foreach (var _ in Correct(fan, turns, vertices, sites)) { yield return false; }
        if (moved is not null && fan.Moves != 0) { moved.Value = true; }
    }

    private static IEnumerable<bool> Opposed(Fan fan, OwnedBuffer<int> starts, OwnedBuffer<int> around, OwnedBuffer<int> turns) {
        // Shading copies and material boundaries can each hide a closing wall. Compare the
        // actual faces meeting at a welded position, then visit marked triangles once in order.
        for (var vertex = 0; vertex + 1 < starts.Length; vertex++) {
            if ((vertex & 127) == 127) { yield return false; }
            var start = starts[vertex];
            var count = starts[vertex + 1] - start;
            if (count < 2) { continue; }
            if (count <= LocalFan) {
                fan.MarkOpposed(around.AsSpan(start, count), turns.GetSpan());
            } else {
                // At a large transition fan it costs fewer tests to check the faces
                // themselves. Keep that walk bounded even for a merged planar region.
                for (var i = 0; i < count; i++) {
                    if ((i & 2047) == 2047) { yield return false; }
                    turns[around[start + i]] = 1;
                }
            }
        }
    }

    private const int LocalFan = 32;

    // Fill backwards, leaving the prefix table at the first entry of each welded site.
    private static IEnumerable<bool> Index(OwnedBuffer<int> starts, OwnedBuffer<int> around, int vertexCount,
        ReadOnlyMemory<uint> indices, ReadOnlyMemory<int> sites) {
        starts.Resize(vertexCount + 1);
        around.Resize(indices.Length, clear: false, preserve: false);
        for (var i = 0; i < indices.Length; i++) {
            if ((i & 2047) == 0) { yield return false; }
            starts[sites.Span[(int)indices.Span[i]]]++;
        }
        for (var i = 1; i < starts.Length; i++) {
            if ((i & 2047) == 0) { yield return false; }
            starts[i] += starts[i - 1];
        }
        for (var i = indices.Length - 1; i >= 0; i--) {
            if ((i & 2047) == 0) { yield return false; }
            around[--starts[sites.Span[(int)indices.Span[i]]]] = i / 3;
        }
    }

    private static IEnumerable<bool> Correct(Fan fan, OwnedBuffer<int> turns, Memory<Vector3> vertices, ReadOnlyMemory<int> sites) {
        // A later move can release an earlier blocked corner. Revisit only blocked
        // faces once, without recomputing the candidate set or walking the entire mesh.
        for (var pass = 0; pass < 2 && turns.Length > 0; pass++) {
            var blocked = 0;
            var before = fan.Moves;
            for (var i = 0; i < turns.Length; i++) {
                if ((i & 31) == 31) { yield return false; }
                var t = fan.Cut(turns[i]);
                if (pass != 0 && !fan.Affected(t)) { continue; }
                if (!fan.Reversed(t, out var normal)) { continue; }
                var moves = fan.Moves;
                foreach (var _ in fan.Place(t, normal)) { yield return false; }
                if (fan.Moves == moves) { turns[blocked++] = turns[i]; }
            }
            if (fan.Moves == before) { break; }
            turns.Resize(blocked);
        }
        if (fan.Moves == 0) { yield break; }
        for (var i = 0; i < vertices.Length; i++) {
            if ((i & 2047) == 0) { yield return false; }
            vertices.Span[i] = vertices.Span[sites.Span[i]];
        }
    }

    // At a crease the three measured normals can belong to different faces.
    // Elsewhere omit a probe if their mean is within the shading crease
    // tolerance of the face, including the loss of length from disagreement.
    private static readonly float Agreement = (float)(1.0 + 2.0 * SdfContour.CreaseCosine);

    private static bool Agrees(Vector3 a, Vector3 b, Vector3 c, Vector3 mean) {
        var area = Vector3.Cross(b - a, c - a);
        var dot = Vector3.Dot(mean, area);
        return dot > 0f && dot * dot >= Agreement * Agreement * area.LengthSquared();
    }

    private readonly record struct Triangle(int A, int B, int C) {
        public bool Contains(int vertex) => A == vertex || B == vertex || C == vertex;
    }

    private sealed class Fan(SdfContour contour, Memory<int> quads, Memory<sbyte> axes, OwnedBuffer<int> starts,
        OwnedBuffer<int> around, SdfFieldEvaluator field, FixedQ4816 spacing, float cell, Memory<Vector3> vertices = default,
        ReadOnlyMemory<uint> indices = default, ReadOnlyMemory<int> sites = default) {
        public Triangle Cut(int triangle) {
            var corners = indices.Span.Slice(3 * triangle, 3);
            return new(sites.Span[(int)corners[0]], sites.Span[(int)corners[1]], sites.Span[(int)corners[2]]);
        }

        private Vector3 Point(int vertex) => vertices.IsEmpty ? contour.PositionOf(vertex) : vertices.Span[vertex];

        // A fan has one field and spacing. Corner trials, their incident faces and later
        // corrections often ask for the same fixed point, even when the float positions
        // differ. Keep the field readings only: area, axis and orientation still use
        // each trial's actual vertices. No table is needed until a face needs repair.
        private const int ProbeBits = 7;
        private Probe[]? m_probes;
        private SdfFieldEvaluator.RegionCursor m_region;

        private struct Probe {
            public FixedVector3 Point;
            public FixedQ4816 Distance;
            public Vector3 Slope;
            public bool HasDistance;
            public bool HasSlope;
        }

        private ref Probe ProbeAt(FixedVector3 point) {
            // Spread the grid's aligned coordinates across the table. A collision
            // evicts a reading but can never reuse one at another point.
            var hash = unchecked((uint)point.GetHashCode() * 0x9e3779b9u);
            ref var probe = ref m_probes![hash >> (32 - ProbeBits)];
            if (probe.Point != point) { probe = new Probe { Point = point }; }
            return ref probe;
        }

        private bool TryDistance(Vector3 point, out FixedQ4816 value) {
            var at = FixedVector3.FromVector3(point);
            ref var probe = ref ProbeAt(at);
            if (!probe.HasDistance) {
                probe.HasDistance = field.TryDistance(FixedPosition.FromLocal(at), ref m_region, out probe.Distance, out _);
            }
            value = probe.Distance;
            return probe.HasDistance;
        }

        public int Moves { get; private set; }

        public void MarkOpposed(ReadOnlySpan<int> incident, Span<int> turns) {
            Span<Vector3> areas = stackalloc Vector3[LocalFan];
            for (var i = 0; i < incident.Length; i++) {
                var t = Cut(incident[i]);
                var a = Point(t.A);
                var area = Vector3.Cross(Point(t.B) - a, Point(t.C) - a);
                areas[i] = area;
                for (var j = 0; j < i; j++) {
                    if (Vector3.Dot(area, areas[j]) < 0f) {
                        turns[incident[i]] = 1;
                        turns[incident[j]] = 1;
                    }
                }
            }
        }

        private Vector3 Slope(Vector3 point) {
            var at = FixedVector3.FromVector3(point);
            if (m_probes is null) {
                return field.TryGradient(FixedPosition.FromLocal(at), out var first, spacing) ? first.ToVector3() : Vector3.Zero;
            }
            ref var probe = ref ProbeAt(at);
            if (!probe.HasSlope && field.TryGradient(FixedPosition.FromLocal(at), out var slope, spacing)) {
                probe.Slope = slope.ToVector3();
                probe.HasSlope = true;
            }
            return probe.Slope;
        }

        // At a closing edge the three probes can all see the same wall even though
        // the corners include both walls. Opposite sign changes along one lattice
        // axis reveal that turn without a field walk over every smooth triangle.
        private bool Turns(Triangle t) {
            if (!contour.HasPatches) { return false; }
            var patches = contour.Patches.Span;
            var a = SdfContour.At(patches, t.A);
            var b = SdfContour.At(patches, t.B);
            var c = SdfContour.At(patches, t.C);
            var extremes = Vector3.Min(a, Vector3.Min(b, c)) * Vector3.Max(a, Vector3.Max(b, c));
            return extremes.X < 0f || extremes.Y < 0f || extremes.Z < 0f;
        }

        public bool Reversed(Triangle t, out Vector3 normal) {
            normal = default;
            var a = Point(t.A);
            var b = Point(t.B);
            var c = Point(t.C);
            if (vertices.IsEmpty) {
                var mean = contour.NormalOf(t.A) + contour.NormalOf(t.B) + contour.NormalOf(t.C);
                if (Agrees(a, b, c, mean) &&
                    (!contour.HasFeatures || !(contour.Features.Span[t.A] || contour.Features.Span[t.B] || contour.Features.Span[t.C])) &&
                    !Turns(t)) { return false; }
            }
            var area = Vector3.Cross(b - a, c - a);
            var slope = Slope((a + b + c) / 3f);
            if (!(Vector3.Dot(area, slope) < 0f)) { return false; }
            normal = Vector3.Normalize(slope);
            return true;
        }

        private const float TurnMargin = 0.1f;
        private const double SurfaceCells = 0.15;

        public IEnumerable<bool> Place(Triangle t, Vector3 normal) {
            m_probes ??= new Probe[1 << ProbeBits];
            var a = Point(t.A);
            var b = Point(t.B);
            var c = Point(t.C);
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
                var start = Point(vertex);
                var across = Point(current.B) - Point(current.C);
                var direction = Vector3.Cross(across, normal);
                var magnitude = direction.LengthSquared();
                // A surface branch can curve back over the tangent intersection.
                // Try its own nearest point before moving the corner along the rim.
                var local = Slope(start);
                if (local.LengthSquared() > 0f && TryDistance(start, out var value)) {
                    var foot = -local * ((float)(double)value / local.LengthSquared());
                    Try(foot);
                    Try(0.5f * foot);
                }
                if (magnitude > 0f) {
                    var target = TurnMargin * area.Length() - Vector3.Dot(normal, area);
                    Try(direction * (target / magnitude));
                    // The shortest turn can leave the other wall at a crease.
                    // Penalise motion along the corner's normal equally with
                    // travel, then scale back to the same signed area.
                    var gain = local.LengthSquared();
                    if (gain > 0f) {
                        var balanced = direction - local * (0.5f * Vector3.Dot(direction, local) / gain);
                        Try(balanced * (target / Vector3.Dot(direction, balanced)));
                    }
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
                Put(chosen, move);
                yield break;
            }

            // At a taper the whole face can be on the wrong wall. Its neighbours can
            // block every turn of a single corner while allowing the face to slide
            // intact across the meeting line. Check the translated fan as one move.
            var together = false;
            for (var step = 1; step < 16; step++) {
                var distance = limit * step / 16f;
                for (var axis = 0; axis < 3; axis++) {
                    var direction = axis switch { 0 => Vector3.UnitX, 1 => Vector3.UnitY, _ => Vector3.UnitZ };
                    TrySlide(distance * direction);
                    TrySlide(-distance * direction);
                    yield return false;
                }
                if (chosen >= 0 || together) { break; }
            }
            // At a pinch the preferred turn can overshoot an adjacent face. Back off
            // once to half the signed-area margin. A move along this face's normal
            // leaves that projected area unchanged, so we can also trim a corner
            // back to its surface band without undoing the turn. Every incident
            // face is still checked with its new centre and actual field branch.
            if (chosen < 0 && !together && !vertices.IsEmpty) {
                current = t;
                for (var i = 0; i < 3; i++, current = new(current.B, current.C, current.A)) {
                    yield return false;
                    var start = Point(current.A);
                    var direction = Vector3.Cross(Point(current.B) - Point(current.C), normal);
                    var magnitude = direction.LengthSquared();
                    if (!(magnitude > 0f)) { continue; }
                    var target = (0.5f * TurnMargin) * area.Length() - Vector3.Dot(normal, area);
                    var turn = direction * (target / magnitude);
                    if (!(turn.LengthSquared() < best)) { continue; }
                    var corner = start + turn;
                    if (SlideCorner(current.A, corner)) { break; }
                    var bound = SurfaceCells * cell;
                    if (!TryDistance(corner, out var value) || Math.Abs((double)value) <= bound) { continue; }
                    var rate = Vector3.Dot(Slope(corner), normal);
                    if (rate == 0f) { continue; }
                    // Leave two fixed-point steps for rounding the new position and distance.
                    var goal = Math.CopySign(Math.Max(0.0, bound - 2.0 / 65536.0), (double)value);
                    var adjusted = turn + normal * (float)((goal - (double)value) / rate);
                    if (adjusted.LengthSquared() < best && SlideCorner(current.A, start + adjusted)) { break; }
                }
            }
            if (together) {
                Put(t.A, a + move);
                Put(t.B, b + move);
                Put(t.C, c + move);
            } else if (chosen >= 0) {
                Put(chosen, move);
            }

            void TrySlide(Vector3 delta) {
                if (chosen >= 0) { return; }
                if (SlideCorner(t.A, a + delta) || SlideCorner(t.B, b + delta) || SlideCorner(t.C, c + delta)) { return; }
                if (together || !Outward(t, t.A, a + delta, 0, shifted: t, delta: delta)) { return; }
                if (Fits(t.A, a + delta, t, delta) && Fits(t.B, b + delta, t, delta) && Fits(t.C, c + delta, t, delta)) {
                    (together, move) = (true, delta);
                }
            }
            bool SlideCorner(int vertex, Vector3 p) {
                if (!Outward(t, vertex, p, 0) || !Fits(vertex, p)) { return false; }
                (chosen, move, together) = (vertex, p, false);
                return true;
            }
        }

        // Every candidate for a cut face reads just its three corners and the triangles incident
        // to them. A blocked face with none of those positions changed cannot succeed on retry.
        // The first incident entry at each welded site has a spare sign bit (all triangle indices
        // are nonnegative). Mark all corners of a changed face, including on the second pass, so
        // an earlier retry can release a later one. The uncut quad walk never uses these marks.
        public bool Affected(Triangle t) =>
            around[starts[t.A]] < 0 || around[starts[t.B]] < 0 || around[starts[t.C]] < 0;

        private int Incident(int at) => around[at] & int.MaxValue;

        private void Put(int vertex, Vector3 point) {
            if (point == Point(vertex)) { return; }
            Moves++;
            if (!vertices.IsEmpty) {
                vertices.Span[vertex] = point;
                for (var at = starts[vertex]; at < starts[vertex + 1]; at++) {
                    var t = Cut(Incident(at));
                    around[starts[t.A]] |= int.MinValue;
                    around[starts[t.B]] |= int.MinValue;
                    around[starts[t.C]] |= int.MinValue;
                }
                return;
            }
            var position = contour.Positions.Span.Slice(3 * vertex, 3);
            (position[0], position[1], position[2]) = (point.X, point.Y, point.Z);
        }

        private bool Fits(int vertex, Vector3 point, Triangle? shifted = null, Vector3 delta = default) {
            if (!TryDistance(point, out var value)) { return false; }
            if (Math.Abs((double)value) > SurfaceCells * cell &&
                (!TryDistance(Point(vertex), out var before) ||
                Math.Abs((double)value) >= Math.Abs((double)before))) { return false; }
            for (var at = starts[vertex]; at < starts[vertex + 1]; at++) {
                var quad = Incident(at);
                if (!vertices.IsEmpty) {
                    if (!Outward(Cut(quad), vertex, point, 0, neighbour: true, shifted, delta)) { return false; }
                    continue;
                }
                var corners = quads.Span.Slice(4 * quad, 4);
                var axis = quad < axes.Length ? axes.Span[quad] : (sbyte)0;
                if (!Outward(new(corners[0], corners[1], corners[2]), vertex, point, axis, neighbour: true, shifted, delta) ||
                    (corners[2] != corners[3] && !Outward(new(corners[0], corners[2], corners[3]), vertex, point, axis, neighbour: true, shifted, delta))) { return false; }
            }
            return true;
        }

        private bool Outward(Triangle t, int vertex, Vector3 point, sbyte axis, bool neighbour = false, Triangle? shifted = null, Vector3 delta = default) {
            if (!t.Contains(vertex)) { return true; }
            Vector3 At(int corner) => corner == vertex ? point :
                shifted is { } face && face.Contains(corner) ? Point(corner) + delta : Point(corner);
            var a = At(t.A);
            var b = At(t.B);
            var c = At(t.C);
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
            a = Point(t.A);
            b = Point(t.B);
            c = Point(t.C);
            var before = Vector3.Cross(b - a, c - a);
            return along * before.Length() > Vector3.Dot(before, Slope((a + b + c) / 3f)) * length;
        }
    }
}
