using System.Numerics;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradianceScene {
    /// <summary>Finds the closest point on the retained static opaque triangles inside a world-space search radius.
    /// The radius limits coverage, not acceptable error. A miss is unknown, never evidence of an empty neighbourhood.
    /// Unlike a normal ray this includes edges, vertices and zero-distance witnesses. All distances and triangle tests
    /// use world space, including nonuniformly scaled draws.</summary>
    /// <param name="point">World-space witness.</param>
    /// <param name="radius">Maximum correspondence search distance in metres.</param>
    /// <param name="surface">Certified nearest surface point inside the radius.</param>
    /// <param name="normal">The nearest triangle's wound world-space unit normal.</param>
    /// <param name="bakeHalfDiagonal">The nearest triangle's own contour precision.</param>
    /// <returns>Whether a finite, nondegenerate nearest triangle was found.</returns>
    public bool TryNearestSurface(Vector3 point, float radius, out Vector3 surface, out Vector3 normal, out float bakeHalfDiagonal) {
        if (!TryNearestSurface(accept: null, instance: out var instance, point: point, radius: radius, surface: out surface, triangle: out _, leaf: out var leaf)) {
            normal = default;
            bakeHalfDiagonal = 0;
            return false;
        }
        ref readonly var nearest = ref m_content.Instances[instance];
        normal = nearest.NormalOf(leaf);
        bakeHalfDiagonal = nearest.BakeHalfDiagonal;
        return true;
    }
    /// <summary>Finds the closest point inside a world-space search radius on the retained triangles a predicate
    /// accepts, as the overload without one does over them all, and names the draw and its mesh triangle that hold
    /// it.</summary>
    /// <param name="point">World-space witness.</param>
    /// <param name="radius">Maximum correspondence search distance in metres.</param>
    /// <param name="accept">Whether a triangle may answer, given its draw (in the order of the draws the scene kept), its
    /// mesh triangle and its closest point to the witness; asked only of a triangle nearer than the best so far.
    /// <see langword="null"/> accepts every triangle.</param>
    /// <param name="surface">Certified nearest accepted surface point inside the radius.</param>
    /// <param name="instance">The draw holding it.</param>
    /// <param name="triangle">The draw mesh's triangle holding it.</param>
    /// <returns>Whether a finite, nondegenerate accepted triangle was found.</returns>
    public bool TryNearestSurface(Vector3 point, float radius, Func<int, int, Vector3, bool>? accept, out Vector3 surface, out int instance, out int triangle) =>
        TryNearestSurface(accept: accept, instance: out instance, leaf: out _, point: point, radius: radius, surface: out surface, triangle: out triangle);

    private bool TryNearestSurface(Vector3 point, float radius, Func<int, int, Vector3, bool>? accept, out Vector3 surface, out int instance, out int triangle, out int leaf) {
        var content = m_content;
        var nearest = new NearestSurface { Squared = radius * radius, Instance = -1, Triangle = -1, Accept = accept, Skip = -1 };
        if (content.NodeCount > 0 && float.IsFinite(nearest.Squared) && radius >= 0 && float.IsFinite(point.LengthSquared())) {
            NearestNode(new FloatNodes(nodes: content.Nodes), 0, -1, point, ref nearest);
        }
        surface = nearest.Point;
        instance = nearest.Instance;
        leaf = nearest.Triangle;
        triangle = (instance < 0) ? -1 : content.Instances[instance].Geometry.Triangles[leaf];
        return (instance >= 0);
    }

    private struct NearestSurface {
        public float Squared;
        public Vector3 Point;
        public int Instance;
        public int Triangle;
        public Func<int, int, Vector3, bool>? Accept;
        // A draw whose triangles never answer (-1 for none), and, when Faces is set, the unit direction every answering
        // triangle's wound normal must lie within Cosine of.
        public int Skip;
        public bool Faces;
        public Vector3 Facing;
        public float Cosine;
        // When positive, an answering triangle lies under the point: the offset from its closest point to the point
        // leaves the triangle's plane by no more than this, in metres, sideways. A coplanar neighbour across a shared
        // edge is near only sideways, so it does not answer.
        public float Beside;
    }

    // Reuse both levels of the ray scene's hierarchy. Transform node boxes conservatively, then test triangles in world
    // space: an object-space closest point is not the world-space closest point under a nonuniform scale or shear.
    private void NearestNode<TNodes>(TNodes nodes, int index, int instanceIndex, Vector3 point, ref NearestSurface nearest) where TNodes : INodes, allows ref struct {
        if (NearestBox(nodes, index, instanceIndex, point) > nearest.Squared) { return; }
        var first = nodes.First(node: index);
        var count = nodes.Count(node: index);
        if (count == 0) {
            var left = first;
            var right = left + 1;
            if (NearestBox(nodes, left, instanceIndex, point) > NearestBox(nodes, right, instanceIndex, point)) {
                (left, right) = (right, left);
            }
            NearestNode(nodes, left, instanceIndex, point, ref nearest);
            NearestNode(nodes, right, instanceIndex, point, ref nearest);
            return;
        }
        if (instanceIndex < 0) {
            for (var i = first; i < first + count; i++) {
                var entry = m_content.Entries[i];
                if (entry.Instance == nearest.Skip) { continue; }
                var held = m_content.Instances[entry.Instance].Geometry;
                NearestNode(new PackedNodes(frame: held.Frames[entry.Braid], nodes: held.Nodes), entry.Node, entry.Instance, point, ref nearest);
            }
            return;
        }
        ref readonly var instance = ref m_content.Instances[instanceIndex];
        var geometry = instance.Geometry;
        using var mesh = geometry.Mesh.Hold();
        if (!mesh.Readable) { return; }
        var positions = mesh.Positions.Span;
        var indices = mesh.LevelIndices(geometry.Level).Span;
        for (var i = first; i < first + count; i++) {
            Geometry.Corner(e1: out var e1, e2: out var e2, indices: indices, positions: positions, triangle: geometry.Triangles[i], v0: out var v0);
            var a = Vector3.Transform(v0, instance.ObjectToWorld);
            var b = Vector3.Transform(v0 + e1, instance.ObjectToWorld);
            var c = Vector3.Transform(v0 + e2, instance.ObjectToWorld);
            var wound = Vector3.Cross(b - a, c - a);
            if (wound.LengthSquared() == 0) { continue; }
            var closest = SdfMeshTriangle.Closest(point, a, b, c);
            var squared = Vector3.DistanceSquared(point, closest);
            if (!float.IsFinite(squared) || squared > nearest.Squared) { continue; }
            // The world edges' cross carries the transform's determinant, so it faces as Instance.NormalOf does.
            if (nearest.Faces && (Vector3.Dot(Vector3.Normalize(wound), nearest.Facing) < nearest.Cosine)) { continue; }
            if (nearest.Beside > 0f) {
                var unit = Vector3.Normalize(wound);
                var offset = (point - closest);
                var sideways = (offset - (unit * Vector3.Dot(offset, unit)));

                if (sideways.LengthSquared() > (nearest.Beside * nearest.Beside)) { continue; }
            }
            if ((nearest.Accept is { } accept) && !accept(instanceIndex, geometry.Triangles[i], closest)) { continue; }
            nearest.Squared = squared;
            nearest.Point = closest;
            nearest.Instance = instanceIndex;
            nearest.Triangle = i;
        }
    }

    private float NearestBox<TNodes>(TNodes nodes, int index, int instanceIndex, Vector3 point) where TNodes : INodes, allows ref struct {
        nodes.Box(node: index, low: out var nodeLow, high: out var nodeHigh);
        var (low, high) = instanceIndex < 0 || m_content.Instances[instanceIndex].Identity
            ? (nodeLow, nodeHigh) : Bounds(m_content.Instances[instanceIndex].ObjectToWorld, nodeLow, nodeHigh);
        return Vector3.DistanceSquared(point, Vector3.Clamp(point, low, high));
    }
}
