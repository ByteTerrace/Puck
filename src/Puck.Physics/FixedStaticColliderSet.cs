using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.Physics;

/// <summary>An oriented box about a turned static collider's centre: the collider's unit axes in world space and its
/// padded half-extent along each, outside which the collider's exact query never pushes a body. A collider whose
/// world-axis box is already as tight (a sphere, an axis-aligned box, a box turned onto the world axes), or that has no
/// finite frame (a half-space) or reports unproved contact (a field), has none.</summary>
/// <param name="AxisX">The collider's local X axis in world space.</param>
/// <param name="AxisY">The collider's local Y axis in world space.</param>
/// <param name="AxisZ">The collider's local Z axis in world space.</param>
/// <param name="Reach">The collider's padded half-extent along each of its own axes, or a negative value when the
/// collider has no frame.</param>
public readonly record struct FixedColliderFrame(FixedVector3 AxisX, FixedVector3 AxisY, FixedVector3 AxisZ, FixedVector3 Reach) {
    private static readonly FixedColliderFrame None = new(AxisX: default, AxisY: default, AxisZ: default,
        Reach: new FixedVector3(X: -FixedQ4816.One, Y: -FixedQ4816.One, Z: -FixedQ4816.One));
    // Covers the solid's own rounding in a contact query, beyond the padding already in Reach.
    private static readonly FixedQ4816 SeparationMargin = (FixedQ4816.One / FixedQ4816.FromInteger(value: 256));
    // The certificate projects onto rounded axes while the exact query rotates into its own rounded frame; each errs by
    // a few units of the axes' last place times the distance projected. One part in 1024 of the L1 distance and body
    // extent is more than ten times both together.
    private const int RelativeMarginShift = 10;

    /// <summary>Gets whether the collider has a frame; a collider without one is never separated by it.</summary>
    public bool IsOriented => (Reach.X >= FixedQ4816.Zero);

    /// <summary>Creates the frame of one collider.</summary>
    /// <param name="collider">The collider.</param>
    /// <returns>The collider's world axes and padded local half-extent, or a frame that separates nothing when the
    /// collider has none.</returns>
    public static FixedColliderFrame Of(in FixedStaticCollider collider) {
        if (collider.Kind is not (FixedStaticColliderKind.OrientedBox or FixedStaticColliderKind.RoundedBox or FixedStaticColliderKind.ChamferedBox
            or FixedStaticColliderKind.Superellipsoid or FixedStaticColliderKind.Cylinder)) {
            return None;
        }
        var axisX = collider.Rotation.Rotate(vector: FixedVector3.UnitX);
        var axisY = collider.Rotation.Rotate(vector: FixedVector3.UnitY);
        var axisZ = collider.Rotation.Rotate(vector: FixedVector3.UnitZ);

        if (FixedStaticCollider.IsWorldAxis(axis: axisX) && FixedStaticCollider.IsWorldAxis(axis: axisY) &&
            FixedStaticCollider.IsWorldAxis(axis: axisZ)) {
            return None;
        }
        var padding = FixedStaticCollider.BoundsPadding;

        return new FixedColliderFrame(AxisX: axisX, AxisY: axisY, AxisZ: axisZ,
            Reach: (collider.LocalHalfExtent() + new FixedVector3(X: padding, Y: padding, Z: padding)));
    }

    /// <summary>Returns whether a body's world-axis bounds lie further than the contact skin outside this box along one
    /// of its axes, so the collider's exact query would find no push; a collider without a frame separates nothing.</summary>
    /// <param name="offset">The body bounds' world center less the collider's center.</param>
    /// <param name="bodyExtent">The body bounds' world half-extent.</param>
    /// <param name="skin">The contact skin.</param>
    /// <returns><see langword="true"/> when the collider cannot push the body.</returns>
    public bool Separates(in FixedVector3 offset, in FixedVector3 bodyExtent, FixedQ4816 skin) {
        if (!IsOriented) { return false; }
        var spread = ((((Int128.Abs(value: offset.X.Value) + Int128.Abs(value: offset.Y.Value)) + Int128.Abs(value: offset.Z.Value)) +
            ((bodyExtent.X.Value + bodyExtent.Y.Value) + bodyExtent.Z.Value)) >> RelativeMarginShift);
        var slack = ((skin + SeparationMargin) + FixedQ4816.FromRawBits(value: ((long)Int128.Min(x: spread, y: (long.MaxValue >> 2)))));

        return (Gap(axis: AxisX, reach: Reach.X, offset: in offset, bodyExtent: in bodyExtent) > slack) ||
            (Gap(axis: AxisY, reach: Reach.Y, offset: in offset, bodyExtent: in bodyExtent) > slack) ||
            (Gap(axis: AxisZ, reach: Reach.Z, offset: in offset, bodyExtent: in bodyExtent) > slack);

        // How far the body's box lies beyond the collider's slab along one axis: the box's projected half-width is the
        // absolute axis against its half-extent.
        static FixedQ4816 Gap(FixedVector3 axis, FixedQ4816 reach, in FixedVector3 offset, in FixedVector3 bodyExtent) =>
            (FixedQ4816.Abs(value: FixedVector3.Dot(left: axis, right: offset)) - (reach + FixedVector3.Dot(left: FixedVector3.Abs(value: axis), right: bodyExtent)));
    }
}
/// <summary>Chooses which groups of a <see cref="FixedStaticColliderSet"/> a query visits, by each group's key.</summary>
public interface IColliderGroupFilter {
    /// <summary>Returns whether a query visits the group with this key.</summary>
    /// <param name="key">The group's key, as its owner refreshed the set with.</param>
    /// <returns><see langword="true"/> to visit the group.</returns>
    bool Keeps(int key);
}

/// <summary>A filter that keeps every group: a query that visits the whole set.</summary>
public readonly struct KeepsEveryGroup : IColliderGroupFilter {
    /// <inheritdoc/>
    public bool Keeps(int key) => true;
}

/// <summary>Colliders with their <see cref="FixedStaticCollider.WorldBox"/> bounds and <see cref="FixedColliderFrame"/> certificates,
/// computed from the colliders themselves: the only form in which <see cref="FixedStaticContactSolver"/> takes colliders,
/// so every bound it culls by is the collider's own and no caller supplies one. A set is either compiled once over an
/// array or refreshed by its owner with the colliders it recomputes each tick. Its colliders fall in groups, runs that
/// share an owner's key (a moving row's colliders), each with the box its members' bounds lie in, so a query lists its
/// candidates (<see cref="Candidates"/>) by passing over every group its region misses.</summary>
/// <remarks>Invariant: each slot below <c>m_compiled</c> holds the bounds and certificate computed from the collider in
/// that slot. <see cref="Compile"/> and <see cref="RefreshFrom"/> are their only writers, and both keep it: a refresh
/// computes a slot again unless the collider it receives there equals the one already compiled, and a copy takes the
/// bounds with their colliders.</remarks>
public sealed class FixedStaticColliderSet {
    private readonly bool m_refreshable;
    private FixedStaticCollider[] m_colliders;
    private FixedAabb[] m_boxes;
    private FixedColliderFrame[] m_frames;
    private int m_count;
    // Group g holds slots [m_groupStarts[g], m_groupStarts[g + 1]), keyed by m_groupKeys[g] and bounded by m_groupBoxes[g].
    private int[] m_groupStarts = [0];
    private int[] m_groupKeys = [];
    private FixedAabb[] m_groupBoxes = [];
    private int m_groupCount;

    /// <summary>Initializes a new instance of the <see cref="FixedStaticColliderSet"/> class over an array it keeps.</summary>
    /// <param name="colliders">The colliders, in the order every query visits them; the set reads the array and the
    /// caller must not change it afterwards.</param>
    /// <exception cref="ArgumentNullException"><paramref name="colliders"/> is <see langword="null"/>.</exception>
    public FixedStaticColliderSet(FixedStaticCollider[] colliders) {
        ArgumentNullException.ThrowIfNull(argument: colliders);
        m_colliders = colliders;
        m_boxes = new FixedAabb[colliders.Length];
        m_frames = new FixedColliderFrame[colliders.Length];
        ReserveGroups(groupCount: 1);
        Compile(colliders: colliders, groups: default);
    }
    /// <summary>Initializes a new, empty instance of the <see cref="FixedStaticColliderSet"/> class that owns its storage
    /// and that <see cref="Refresh"/> fills.</summary>
    public FixedStaticColliderSet() {
        m_colliders = [];
        m_boxes = [];
        m_frames = [];
        m_refreshable = true;
    }

    /// <summary>Gets the set of no colliders.</summary>
    public static FixedStaticColliderSet Empty { get; } = new(colliders: []);

    /// <summary>Gets the colliders, in query order.</summary>
    public ReadOnlySpan<FixedStaticCollider> Colliders => m_colliders.AsSpan(start: 0, length: m_count);
    /// <summary>Gets each collider's bounds, at the collider's index.</summary>
    public ReadOnlySpan<FixedAabb> Boxes => m_boxes.AsSpan(start: 0, length: m_count);
    /// <summary>Gets each collider's oriented frame, at the collider's index.</summary>
    public ReadOnlySpan<FixedColliderFrame> Frames => m_frames.AsSpan(start: 0, length: m_count);
    /// <summary>Gets the number of colliders.</summary>
    public int Count => m_count;

    /// <summary>Gets the number of collider groups.</summary>
    internal int GroupCount => m_groupCount;
    /// <summary>Gets the group key of <paramref name="group"/>.</summary>
    internal int GroupKey(int group) => m_groupKeys[group];
    /// <summary>Gets the inclusive start collider index of <paramref name="group"/>.</summary>
    internal int GroupStart(int group) => m_groupStarts[group];
    /// <summary>Gets the exclusive end collider index of <paramref name="group"/>.</summary>
    internal int GroupEnd(int group) => m_groupStarts[(group + 1)];

    /// <summary>Replaces the colliders of a set that owns its storage with copies of the given ones and compiles their
    /// bounds, computing them only for a slot whose collider changed; storage grows only past its largest earlier
    /// count.</summary>
    /// <param name="colliders">The colliders, in the order every query visits them.</param>
    /// <param name="groups">Each collider's group key, parallel to <paramref name="colliders"/>, a run of equal keys one
    /// group; empty to hold every collider in one group.</param>
    /// <exception cref="InvalidOperationException">The set was compiled over a caller's array.</exception>
    /// <exception cref="ArgumentException"><paramref name="groups"/> is neither empty nor as long as
    /// <paramref name="colliders"/>.</exception>
    public void Refresh(ReadOnlySpan<FixedStaticCollider> colliders, ReadOnlySpan<int> groups = default) {
        if (!m_refreshable) { throw new InvalidOperationException(message: "A collider set compiled over a caller's array is fixed."); }
        if (!groups.IsEmpty && (groups.Length != colliders.Length)) {
            throw new ArgumentException(message: "A collider set's group keys run parallel to its colliders.", paramName: nameof(groups));
        }
        ReserveColliders(count: colliders.Length);
        Compile(colliders: colliders, groups: groups);
    }
    /// <summary>Replaces the colliders of a set that owns its storage with another set's, less every group whose key a
    /// filter refuses, taking each kept collider's bounds and group as compiled there.</summary>
    /// <param name="source">The set to copy.</param>
    /// <param name="keeps">Returns whether a group key is kept.</param>
    /// <exception cref="InvalidOperationException">The set was compiled over a caller's array.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or <paramref name="keeps"/> is
    /// <see langword="null"/>.</exception>
    public void RefreshFrom(FixedStaticColliderSet source, Func<int, bool> keeps) {
        if (!m_refreshable) { throw new InvalidOperationException(message: "A collider set compiled over a caller's array is fixed."); }
        ArgumentNullException.ThrowIfNull(argument: source);
        ArgumentNullException.ThrowIfNull(argument: keeps);
        ReserveColliders(count: source.m_count);
        ReserveGroups(groupCount: source.m_groupCount);

        var count = 0;
        var groups = 0;

        for (var group = 0; (group < source.m_groupCount); group++) {
            if (!keeps(arg: source.m_groupKeys[group])) { continue; }
            var start = source.m_groupStarts[group];
            var length = (source.m_groupStarts[(group + 1)] - start);

            source.m_colliders.AsSpan(start: start, length: length).CopyTo(destination: m_colliders.AsSpan(start: count));
            source.m_boxes.AsSpan(start: start, length: length).CopyTo(destination: m_boxes.AsSpan(start: count));
            source.m_frames.AsSpan(start: start, length: length).CopyTo(destination: m_frames.AsSpan(start: count));
            m_groupStarts[groups] = count;
            m_groupKeys[groups] = source.m_groupKeys[group];
            m_groupBoxes[groups] = source.m_groupBoxes[group];
            groups++;
            count += length;
        }
        m_groupStarts[groups] = count;
        m_groupCount = groups;
        SetCount(count: count);
    }
    /// <summary>Replaces the colliders of a set that owns its storage with other sets' in order, taking each collider's
    /// bounds, certificate and group as compiled there, so composing computes no bound again.</summary>
    /// <param name="parts">The sets to concatenate; none may be this set.</param>
    /// <exception cref="InvalidOperationException">The set was compiled over a caller's array.</exception>
    /// <exception cref="ArgumentException">One of <paramref name="parts"/> is this set.</exception>
    public void Compose(ReadOnlySpan<FixedStaticColliderSet> parts) {
        if (!m_refreshable) { throw new InvalidOperationException(message: "A collider set compiled over a caller's array is fixed."); }
        var total = 0;
        var totalGroups = 0;

        foreach (var part in parts) {
            if (ReferenceEquals(objA: part, objB: this)) { throw new ArgumentException(message: "A collider set cannot compose itself.", paramName: nameof(parts)); }
            total += part.m_count;
            totalGroups += part.m_groupCount;
        }
        ReserveColliders(count: total);
        ReserveGroups(groupCount: totalGroups);

        var count = 0;
        var groups = 0;

        foreach (var part in parts) {
            part.m_colliders.AsSpan(start: 0, length: part.m_count).CopyTo(destination: m_colliders.AsSpan(start: count));
            part.m_boxes.AsSpan(start: 0, length: part.m_count).CopyTo(destination: m_boxes.AsSpan(start: count));
            part.m_frames.AsSpan(start: 0, length: part.m_count).CopyTo(destination: m_frames.AsSpan(start: count));
            for (var group = 0; (group < part.m_groupCount); group++) {
                m_groupStarts[groups] = (count + part.m_groupStarts[group]);
                m_groupKeys[groups] = part.m_groupKeys[group];
                m_groupBoxes[groups] = part.m_groupBoxes[group];
                groups++;
            }
            count += part.m_count;
        }
        m_groupStarts[groups] = count;
        m_groupCount = groups;
        SetCount(count: count);
    }
    /// <summary>Lists the colliders whose bounds meet a region grown by the contact skin, ascending and distinct, for a
    /// query whose body stays inside <paramref name="region"/>: a group whose box misses the region is passed over
    /// whole. The solver checks every collider once the body's bounds leave the region, so the region trades only
    /// speed, never the result.</summary>
    /// <param name="region">The region a query's body stays inside.</param>
    /// <param name="skin">The contact skin a collider acts across.</param>
    /// <param name="scratch">The caller's borrowed list the indices are written into, over what it held; the result
    /// reads it while the borrow is open and until the list is next written.</param>
    /// <returns>The candidates, or the default value (every collider) for an empty set.</returns>
    public FixedColliderCandidates Candidates(FixedAabb region, FixedQ4816 skin, ScratchList<int> scratch) =>
        Candidates(filter: default(KeepsEveryGroup), region: region, scratch: scratch, skin: skin);
    /// <summary>Lists the colliders whose bounds meet a region grown by the contact skin, as
    /// <see cref="Candidates(FixedAabb, FixedQ4816, ScratchList{int})"/> does, among the groups a filter keeps. A group the
    /// filter refuses is left out even where the query's body leaves the region, so the candidates are always active
    /// for a set that holds colliders.</summary>
    /// <typeparam name="TFilter">The filter's type.</typeparam>
    /// <param name="region">The region a query's body stays inside.</param>
    /// <param name="skin">The contact skin a collider acts across.</param>
    /// <param name="scratch">The caller's borrowed list the indices are written into, over what it held; the result
    /// reads it while the borrow is open and until the list is next written.</param>
    /// <param name="filter">The filter that chooses the groups visited.</param>
    /// <returns>The candidates, or the default value (every collider) for an empty set.</returns>
    public FixedColliderCandidates Candidates<TFilter>(FixedAabb region, FixedQ4816 skin, ScratchList<int> scratch, TFilter filter)
        where TFilter : struct, IColliderGroupFilter {
        if (m_count == 0) { return default; }

        var reach = region.Grow(margin: skin);

        scratch.Clear();
        for (var group = 0; (group < m_groupCount); group++) {
            if (!m_groupBoxes[group].Intersects(other: in reach) || !filter.Keeps(key: m_groupKeys[group])) { continue; }
            for (var index = m_groupStarts[group]; (index < m_groupStarts[(group + 1)]); index++) {
                if (m_boxes[index].Intersects(other: in reach)) { scratch.Add(item: index); }
            }
        }
        return new FixedColliderCandidates(indices: scratch.Span, region: region);
    }

    // Grows storage to hold a count; new collider storage holds no compiled slot.
    private void ReserveColliders(int count) {
        if (m_colliders.Length < count) {
            var capacity = (m_refreshable ? Math.Max(val1: count, val2: (m_colliders.Length + (m_colliders.Length >> 1))) : count);

            m_colliders = new FixedStaticCollider[capacity];
            m_boxes = new FixedAabb[capacity];
            m_frames = new FixedColliderFrame[capacity];
            m_count = 0;
        }
    }

    // Grows group table storage to hold groupCount entries instead of scaling with collider count.
    private void ReserveGroups(int groupCount) {
        var needed = Math.Max(val1: 1, val2: groupCount);

        if (m_groupStarts.Length <= needed) {
            var capacity = (m_refreshable ? Math.Max(val1: needed, val2: (m_groupKeys.Length + (m_groupKeys.Length >> 1))) : needed);

            m_groupStarts = new int[(capacity + 1)];
            m_groupKeys = new int[capacity];
            m_groupBoxes = new FixedAabb[capacity];
        }
    }
    // A fixed field has a single group. Its broad phase uses the exact per-row
    // grid. The group's envelope used for composition may conservatively grow.
    internal void Refit(int index, in FixedStaticCollider collider, FixedColliderGrid grid) {
        if (m_colliders[index] == collider) { return; }
        var box = collider.WorldBox();
        grid.Refit(index, m_boxes[index], box);
        m_colliders[index] = collider;
        m_boxes[index] = box;
        m_frames[index] = FixedColliderFrame.Of(in collider);
        m_groupBoxes[0] = m_groupBoxes[0].Enclose(box);
    }

    private void Compile(ReadOnlySpan<FixedStaticCollider> colliders, ReadOnlySpan<int> groups) {
        var count = colliders.Length;
        var groupCount = 1;

        if (!groups.IsEmpty && (count > 0)) {
            var prevKey = groups[0];

            for (var index = 1; (index < count); index++) {
                if (groups[index] != prevKey) {
                    prevKey = groups[index];
                    groupCount++;
                }
            }
        }
        ReserveGroups(groupCount: groupCount);

        var group = -1;

        for (var index = 0; (index < count); index++) {
            if ((index >= m_count) || (m_colliders[index] != colliders[index])) {
                m_colliders[index] = colliders[index];
                m_boxes[index] = colliders[index].WorldBox();
                m_frames[index] = FixedColliderFrame.Of(collider: in colliders[index]);
            }
            var key = (groups.IsEmpty ? 0 : groups[index]);

            if ((group < 0) || (key != m_groupKeys[group])) {
                group++;
                m_groupStarts[group] = index;
                m_groupKeys[group] = key;
                m_groupBoxes[group] = FixedAabb.Empty;
            }
            m_groupBoxes[group] = m_groupBoxes[group].Enclose(other: m_boxes[index]);
        }
        m_groupCount = (group + 1);
        m_groupStarts[m_groupCount] = count;
        SetCount(count: count);
    }
    private void SetCount(int count) {
        if (count < m_count) { m_colliders.AsSpan(start: count, length: (m_count - count)).Clear(); }
        m_count = count;
    }
}
