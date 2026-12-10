using System.Numerics;
using Puck.SdfVm.Views;

namespace Puck.World.Client;

/// <summary>
/// Resolves every <see cref="WorldAnchor.Group"/> once per frame into its smoothed centroid and its members' bounding
/// spheres — the establishing-shot anchor's live pose and the extent a <see cref="WorldCameraProgramOp.FitGroup"/> fits the
/// view to. The centroid is exponentially smoothed at the anchor's <c>SmoothRate</c> against the presentation delta and
/// seeded un-smoothed on first resolve (so a camera does not fly in from the origin); the spheres are the raw presented
/// bodies, since a fit that lagged them could leave a member outside the view. One walk of the members serves both.
/// Presentation-only, client-side, no simulation feedback.
/// </summary>
public sealed class WorldGroupAnchors {
    private Vector3 m_centroid;
    private bool m_seeded;
    private int m_count;
    private Vector3 m_total;
    private Vector4[] m_spheres = [];
    // A body's live scale reads, by body index, for a world whose population names a scale register.
    private WorldStateLease?[] m_scaleReads = [];
    private string? m_scaleRegister;
    private string? m_scaleRow;

    private interface IMemberVisitor {
        void Visit(int index, Vector3 position);
    }
    private struct CentroidSum : IMemberVisitor {
        public int Count;
        public Vector3 Total;

        public void Visit(int index, Vector3 position) {
            Total += position;
            Count++;
        }
    }
    private readonly struct SphereCollector(WorldGroupAnchors owner, WorldClient client) : IMemberVisitor {
        public void Visit(int index, Vector3 position) => owner.Add(client: client, index: index, position: position);
    }

    // Visits every active member in the order the group names them, or the client's live bodies in ascending order for a
    // group that names none.
    private static void Walk<TVisitor>(WorldAnchor.Group group, WorldClient client, int maxPopulation, ref TVisitor visitor) where TVisitor : struct, IMemberVisitor {
        if (group.Indices is { } indices) {
            foreach (var index in indices) {
                if (
                    (((uint)index) < ((uint)maxPopulation)) &&
                    client.IsActive(index: index)
                ) {
                    visitor.Visit(index: index, position: client.Position(index: index));
                }
            }
        } else {
            foreach (var index in client.LiveBodies) {
                if ((index < maxPopulation) && client.IsActive(index: index)) {
                    visitor.Visit(index: index, position: client.Position(index: index));
                }
            }
        }
    }

    /// <summary>Gets the bounding spheres of the active members the last <see cref="Resolve"/> found, each centre in
    /// <c>XYZ</c> and radius in <c>W</c>: the body's collision girth at its live scale, standing on its position.</summary>
    public ReadOnlySpan<Vector4> Spheres => new(array: m_spheres, start: 0, length: m_count);

    /// <summary>Returns the un-smoothed centroid of a group's active members (an empty set is the origin).</summary>
    /// <param name="group">The group anchor.</param>
    /// <param name="client">The pose source.</param>
    /// <param name="maxPopulation">The entity-table ceiling.</param>
    /// <returns>The raw centroid.</returns>
    public static Vector3 ComputeRaw(WorldAnchor.Group group, WorldClient client, int maxPopulation) {
        var sum = new CentroidSum();

        Walk(group: group, client: client, maxPopulation: maxPopulation, visitor: ref sum);

        return ((sum.Count == 0) ? Vector3.Zero : (sum.Total / sum.Count));
    }
    /// <summary>Resolves one camera's group anchor with smoothing and collects its members' bounding spheres
    /// (<see cref="Spheres"/>). Its first resolve seeds from the raw centroid.</summary>
    /// <param name="group">The group anchor.</param>
    /// <param name="client">The pose source (entity positions, active mask, kit colliders and live scales).</param>
    /// <param name="maxPopulation">The entity-table ceiling.</param>
    /// <param name="deltaSeconds">The presentation delta since the last resolve.</param>
    /// <returns>The smoothed centroid.</returns>
    public Vector3 Resolve(WorldAnchor.Group group, WorldClient client, int maxPopulation, float deltaSeconds) {
        var definition = client.Definition;

        if (!string.Equals(a: definition.Population.Scale, b: m_scaleRegister, comparisonType: StringComparison.Ordinal)) {
            m_scaleRegister = definition.Population.Scale;
            m_scaleRow = ((m_scaleRegister is null) ? null : WorldBodyStateReads.BindingRow(slot: m_scaleRegister));
        }

        var collector = new SphereCollector(owner: this, client: client);

        m_count = 0;
        m_total = Vector3.Zero;
        Walk(group: group, client: client, maxPopulation: maxPopulation, visitor: ref collector);

        var rawCentroid = ((m_count == 0) ? Vector3.Zero : (m_total / m_count));
        var alpha = (!m_seeded ? 1f : FirstOrderLag.Alpha(
            rate: group.SmoothRate,
            deltaSeconds: deltaSeconds
        ));

        m_centroid = Vector3.Lerp(
            amount: alpha,
            value1: m_centroid,
            value2: rawCentroid
        );
        m_seeded = true;

        return m_centroid;
    }

    private void Add(WorldClient client, int index, Vector3 position) {
        var centre = position;

        m_total += position;
        var radius = 0f;

        if (client.Collider(index: index) is { } collider) {
            var (lift, girth) = collider.Cylinder(scale: Scale(client: client, index: index));

            centre.Y += lift;
            radius = MathF.Sqrt(x: ((lift * lift) + (girth * girth)));
        }

        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_spheres, required: (m_count + 1));
        m_spheres[m_count++] = new Vector4(value: centre, w: radius);
    }
    private float Scale(WorldClient client, int index) {
        if (m_scaleRow is null) {
            return 1f;
        }

        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_scaleReads, required: (index + 1));

        var reads = (m_scaleReads[index] ??= new WorldStateLease());

        reads.Bind(bodyIndex: index, mirror: client.StateMirror);
        reads.Arrive(first: client.Definition, second: null);

        return WorldGaitDrivers.LiveBodyScale(reads: reads, scaleRow: m_scaleRow);
    }
}
