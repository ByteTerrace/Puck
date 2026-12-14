using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Maths;

namespace Puck.SdfVm;

/// <summary>Two draws whose surfaces lie on one another facing the same way: the depth test cannot order their
/// fragments, so where both are seen they fight. Surfaces that touch back to back face opposite ways and are not
/// coincident.</summary>
/// <param name="First">One draw.</param>
/// <param name="Second">The other draw.</param>
/// <param name="Area">The area, in square metres, over which they coincide, as the larger of the two draws' sampled
/// shares.</param>
/// <param name="Witness">A world-space point on the first draw's surface that the second draw's surface lies on.</param>
/// <param name="Normal">The first draw's unit world-space normal at <paramref name="Witness"/>.</param>
/// <param name="Witnesses">The samples, over both draws, that found the other draw's surface.</param>
/// <param name="Sampled">The world-space corners of the first draw's triangle that holds <paramref name="Witness"/>.</param>
/// <param name="Found">The world-space corners of the second draw's triangle found within the tolerance of <paramref name="Witness"/>.</param>
public readonly record struct SdfMeshCoincidence(SdfMeshDraw First, SdfMeshDraw Second, double Area, Vector3 Witness, Vector3 Normal, int Witnesses,
    (Vector3 A, Vector3 B, Vector3 C) Sampled, (Vector3 A, Vector3 B, Vector3 C) Found);

public sealed partial class SdfMeshIrradianceScene {
    // How far sideways, in metres, a surface may stand from a sample and still lie under it (NearestSurface.Beside): a
    // float's rounding at the scale of a world. A coplanar neighbour across a shared edge, in another piece of the same
    // mesh, stands sideways from every sample but those this close to the edge.
    private const float Beside = 1e-4f;
    /// <summary>Finds every pair of draws whose surfaces coincide: a point of one draw's triangle with a triangle of
    /// another draw lying under it, within <paramref name="tolerance"/> along its normal and not merely beside it across
    /// an edge, facing within <paramref name="cosine"/> of the same way, where no third surface faces back onto the point (a sealed pair, such as two footings on the ground, shows neither
    /// face).
    /// Each triangle is sampled by the plastic-number sequence (<see cref="LowDiscrepancy.R2"/>) folded onto it, at one
    /// sample per <paramref name="spacing"/> squared of its area and at least one, so a large merged polygon is covered as
    /// densely as a small one. A pair is reported once, its area the larger of the two draws' sampled shares.</summary>
    /// <param name="tolerance">The farthest, in metres, another draw's surface may stand from a sample and coincide.</param>
    /// <param name="cosine">The least cosine between the two surfaces' normals that counts as facing the same way.</param>
    /// <param name="spacing">The spacing, in metres, between samples on a triangle.</param>
    /// <param name="token">Cancels the scan.</param>
    /// <param name="jobs">The pool the scan forks its draws across, at <see cref="JobClass.Lighting"/>, or
    /// <see langword="null"/> to scan them in order on the calling thread.</param>
    /// <returns>The pairs, the largest area first.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tolerance"/> is negative or
    /// <paramref name="spacing"/> is not positive.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="token"/> was cancelled.</exception>
    public IReadOnlyList<SdfMeshCoincidence> Coincidences(float tolerance, float cosine, float spacing, CancellationToken token = default, Puck.Hosting.Jobs.JobPool? jobs = null) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: tolerance);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: spacing);
        token.ThrowIfCancellationRequested();

        using var top = m_content.Read();
        if (!top.Available) { return []; }
        var count = m_content.InstanceCount;
        // Per ordered pair (the sampled draw, the draw it found): the area found, the samples and the first witness.
        var found = new Dictionary<(int From, int To), (double Area, int Samples, Vector3 Witness, Vector3 Normal, (Vector3, Vector3, Vector3) Sampled, (Vector3, Vector3, Vector3) Found)>();
        var gate = new Lock();
        var perArea = (1f / (spacing * spacing));

        // Each draw is a partition's own; a cancelled scan's draws each stop at their next triangle, and the fork rethrows
        // the lowest draw's cancellation.
        new ForkTarget(Class: JobClass.Lighting, Pool: jobs).For(count: count, least: 1, body: from => {
            var local = new Dictionary<(int From, int To), (double Area, int Samples, Vector3 Witness, Vector3 Normal, (Vector3, Vector3, Vector3) Sampled, (Vector3, Vector3, Vector3) Found)>();
            ref readonly var instance = ref m_content.Instances[from];
            var geometry = instance.Geometry;
            using var mesh = geometry.Mesh.Hold();

            if (!mesh.Readable) { return; }

            var positions = mesh.Positions.Span;
            var indices = mesh.LevelIndices(geometry.Level).Span;
            var seen = new HashSet<int>();

            using var rows = geometry.Read();
            if (!rows.Available) { return; }
            foreach (var triangle in geometry.Triangles) {
                if (!seen.Add(item: triangle)) { continue; }
                token.ThrowIfCancellationRequested();
                Geometry.Corner(e1: out var e1, e2: out var e2, indices: indices, positions: positions, triangle: triangle, v0: out var v0);

                var a = Vector3.Transform(v0, instance.ObjectToWorld);
                var ab = (Vector3.Transform(v0 + e1, instance.ObjectToWorld) - a);
                var ac = (Vector3.Transform(v0 + e2, instance.ObjectToWorld) - a);
                var wound = Vector3.Cross(ab, ac);
                var doubled = wound.Length();

                if (!(doubled > 0f) || !float.IsFinite(doubled)) { continue; }

                var normal = (wound / doubled);
                var area = (0.5f * doubled);
                var samples = (int)Math.Clamp(value: MathF.Ceiling(area * perArea), min: 1f, max: 4096f);
                var share = (area / samples);

                for (var s = 0; (s < samples); s++) {
                    // The first sample is the centroid; the rest follow the plastic sequence, folded onto the triangle.
                    float u, v;

                    if (s == 0) {
                        u = v = (1f / 3f);
                    } else {
                        var (x, y) = LowDiscrepancy.R2(index: (ulong)s);

                        u = (x.Value * (1f / 4294967296f));
                        v = (y.Value * (1f / 4294967296f));
                        if ((u + v) > 1f) { (u, v) = ((1f - u), (1f - v)); }
                    }

                    var point = ((a + (ab * u)) + (ac * v));
                    var nearest = new NearestSurface {
                        Squared = (tolerance * tolerance), Instance = -1, Triangle = -1, Skip = from,
                        Faces = true, Facing = normal, Cosine = cosine, Beside = Beside,
                    };

                    NearestNode(new FloatNodes(nodes: m_content.Nodes), 0, -1, point, ref nearest);
                    if (nearest.Instance < 0) { continue; }

                    // A surface facing back onto the point seals both faces against its solid (a footing on the
                    // ground), so nothing sees them fight.
                    var sealing = new NearestSurface {
                        Squared = (tolerance * tolerance), Instance = -1, Triangle = -1, Skip = from,
                        Faces = true, Facing = -normal, Cosine = cosine, Beside = Beside,
                    };

                    NearestNode(new FloatNodes(nodes: m_content.Nodes), 0, -1, point, ref sealing);
                    if (sealing.Instance >= 0) { continue; }

                    var key = (from, nearest.Instance);

                    local[key] = (local.TryGetValue(key: key, value: out var held)
                        ? ((held.Area + share), (held.Samples + 1), held.Witness, held.Normal, held.Sampled, held.Found)
                        : (share, 1, point, normal, (a, (a + ab), (a + ac)), CornersOf(instance: nearest.Instance, slot: nearest.Triangle)));
                }
            }
            lock (gate) {
                foreach (var (key, value) in local) {
                    found[key] = (found.TryGetValue(key: key, value: out var held)
                        ? ((held.Area + value.Area), (held.Samples + value.Samples), held.Witness, held.Normal, held.Sampled, held.Found)
                        : value);
                }
            }
        });

        var pairs = new List<SdfMeshCoincidence>();

        foreach (var ((from, to), value) in found) {
            var reverse = found.GetValueOrDefault(key: (to, from));

            // Each unordered pair once: from the lower draw when both found the other, else from the one that did.
            if ((reverse.Samples > 0) && (from > to)) { continue; }
            pairs.Add(item: new SdfMeshCoincidence(
                First: m_content.Instances[from].Draw,
                Second: m_content.Instances[to].Draw,
                Area: Math.Max(val1: value.Area, val2: reverse.Area),
                Witness: value.Witness,
                Normal: value.Normal,
                Witnesses: (value.Samples + reverse.Samples),
                Sampled: value.Sampled,
                Found: value.Found));
        }
        pairs.Sort(comparison: static (x, y) => y.Area.CompareTo(value: x.Area));
        return pairs;
    }
    // The world-space corners of a draw's triangle, by its place in the draw's geometry (NearestSurface.Triangle).
    private (Vector3, Vector3, Vector3) CornersOf(int instance, int slot) {
        ref readonly var held = ref m_content.Instances[instance];
        var geometry = held.Geometry;
        using var mesh = geometry.Mesh.Hold();

        if (!mesh.Readable) { return default; }
        Geometry.Corner(e1: out var e1, e2: out var e2, indices: mesh.LevelIndices(geometry.Level).Span, positions: mesh.Positions.Span, triangle: slot, v0: out var v0);
        return (Vector3.Transform(v0, held.ObjectToWorld), Vector3.Transform((v0 + e1), held.ObjectToWorld), Vector3.Transform((v0 + e2), held.ObjectToWorld));
    }
}
