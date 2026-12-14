using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.Physics;

/// <summary>A contact field that hands out the part of itself a region can reach as a value, so a product derived from
/// that part (a navigation domain's bake) is identified by the geometry it read.</summary>
public interface IRegionalContactField : IContactField {
    /// <summary>Returns the part of this field a body inside <paramref name="region"/> can meet. Every query whose body
    /// and sweep stay inside the region answers as this field does. Two parts compare equal
    /// (<see cref="object.Equals(object)"/>) exactly when they hold the same geometry under the same tuning, so equal
    /// parts give equal answers to every query.</summary>
    /// <param name="region">The world box the queries stay inside.</param>
    /// <returns>The part, which never changes.</returns>
    IContactField Within(in FixedAabb region);
    /// <summary>Bounds where this field and another part of the same provider differ: every query whose body and sweep
    /// stay clear of the box answers alike in both.</summary>
    /// <param name="other">The other part.</param>
    /// <param name="changed">The box holding the geometry that changed, including changes to collider order; empty
    /// when the two parts are equal.</param>
    /// <returns><see langword="true"/> when the two can be compared (the same kind of field under the same tuning);
    /// otherwise the difference is unbounded.</returns>
    bool TryDifference(IContactField other, out FixedAabb changed);
}

/// <summary>The analytic contact provider over a fixed set of static colliders: the relaxation solver
/// (<see cref="FixedStaticContactSolver"/>) narrowed by the set's grid (<see cref="FixedColliderGrid"/>), with no
/// per-tick colliders. It never changes once built and may be queried from any number of threads at once.</summary>
public sealed class FixedStaticContactField : IRegionalContactField, IEquatable<FixedStaticContactField> {
    // A query's region beyond its body's swept bounds: the pushes a sweep meets on the way stay inside it.
    private static readonly FixedQ4816 RegionMargin = FixedQ4816.One;

    private readonly FixedColliderGrid m_grid;
    private readonly FixedStaticContactSolver m_solver;

    private FixedStaticContactField(FixedStaticColliderSet set, FixedColliderGrid grid, FixedStaticContactSolver solver) {
        Set = set;
        m_grid = grid;
        m_solver = solver;
    }

    /// <summary>Initializes a new instance of the <see cref="FixedStaticContactField"/> class over colliders it keeps.</summary>
    /// <param name="colliders">The colliders, in the order every query visits them; the field reads the array and the
    /// caller must not change it afterwards.</param>
    /// <param name="solver">The relaxation solver's tuning.</param>
    /// <exception cref="ArgumentNullException"><paramref name="colliders"/> is <see langword="null"/>.</exception>
    public FixedStaticContactField(FixedStaticCollider[] colliders, FixedStaticContactSolver solver) {
        ArgumentNullException.ThrowIfNull(argument: colliders);
        m_solver = solver;
        Set = new FixedStaticColliderSet(colliders: colliders);
        m_grid = new FixedColliderGrid(boxes: Set.Boxes);
    }

    private ulong m_revision;

    /// <summary>Returns an independent copy-on-write fork sharing unmodified base collider and grid storage until
    /// <see cref="Refit"/> updates individual ordinals.</summary>
    public FixedStaticContactField ForkForRefit() => new(set: Set.Fork(), grid: m_grid.Fork(), solver: m_solver);

    /// <summary>Updates an exclusively owned, unpublished field at fixed collider ordinals.
    /// Published snapshots (including geometry held by a navigation worker) must stay immutable.</summary>
    public void Refit(int first, ReadOnlySpan<FixedStaticCollider> colliders) {
        if ((((uint)first) > ((uint)Set.Count)) || (colliders.Length > (Set.Count - first))) {
            throw new ArgumentOutOfRangeException(paramName: nameof(first));
        }
        for (var index = 0; index < colliders.Length; index++) {
            Set.Refit(first + index, in colliders[index], m_grid);
        }
        m_revision++;
    }

    /// <summary>Gets the colliders with their compiled bounds.</summary>
    public FixedStaticColliderSet Set { get; }
    /// <summary>Gets the relaxation solver's tuning.</summary>
    public FixedStaticContactSolver Solver => m_solver;

    /// <summary>Lists the colliders a move can reach, of this field and of the per-tick colliders beside it: those near
    /// the volumes' bounds at both ends of the move, grown by a margin for the pushes met on the way. Each list reads the
    /// caller's borrow while it is open.</summary>
    /// <typeparam name="TDynamicFilter">The group filter type for <paramref name="dynamicColliders"/>.</typeparam>
    /// <param name="previousPosition">The foot point the move starts from.</param>
    /// <param name="position">The foot point the move ends at.</param>
    /// <param name="orientation">The body orientation.</param>
    /// <param name="volumes">The body volumes.</param>
    /// <param name="dynamicColliders">The per-tick colliders.</param>
    /// <param name="scratch">The borrowed list this field's candidates are written into.</param>
    /// <param name="dynamicScratch">The borrowed list the per-tick candidates are written into.</param>
    /// <param name="dynamicFilter">The filter choosing the kept groups of <paramref name="dynamicColliders"/>.</param>
    /// <param name="dynamicCandidates">The per-tick colliders the move can reach, or the default value (every one).</param>
    /// <returns>The candidates, or the default value (every collider) for no volumes or a region too large to grid.</returns>
    private FixedColliderCandidates Candidates<TDynamicFilter>(in FixedVector3 previousPosition, in FixedVector3 position, in FixedQuaternion orientation,
        ReadOnlySpan<FixedBodyColliderVolume> volumes, FixedStaticColliderSet dynamicColliders, ScratchList<int> scratch, ScratchList<int> dynamicScratch,
        TDynamicFilter dynamicFilter, out FixedColliderCandidates dynamicCandidates) where TDynamicFilter : struct, IColliderGroupFilter {
        dynamicCandidates = default;
        if (volumes.IsEmpty) { return default; }
        var swept = FixedAabb.Empty;

        foreach (ref readonly var volume in volumes) {
            swept = swept.Enclose(other: FixedColliderBounds.WorldBounds(orientation: in orientation, position: previousPosition, volume: in volume));
            swept = swept.Enclose(other: FixedColliderBounds.WorldBounds(orientation: in orientation, position: position, volume: in volume));
        }
        var region = swept.Grow(margin: RegionMargin);

        dynamicCandidates = dynamicColliders.Candidates(filter: dynamicFilter, region: region, scratch: dynamicScratch, skin: m_solver.ContactReach);
        return m_grid.CandidatesForSet(set: Set, region: region, scratch: scratch, skin: m_solver.ContactReach);
    }

    /// <inheritdoc/>
    public IContactField Within(in FixedAabb region) {
        var count = Set.Count;
        var kept = new List<FixedStaticCollider>();

        for (var index = 0; (index < count); index++) {
            if (Set.BoxAt(index: index).Intersects(other: in region)) {
                kept.Add(item: Set.ColliderAt(index: index));
            }
        }
        return ((kept.Count == count) ? this : new FixedStaticContactField(colliders: [.. kept], solver: m_solver));
    }
    /// <inheritdoc/>
    public ContactResolution Resolve(ref FixedVector3 position, ref FixedVector3 velocity, in FixedQuaternion orientation,
        ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, ScratchContext scratch) =>
        Resolve(dynamicColliders: FixedStaticColliderSet.Empty, orientation: in orientation, position: ref position, scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes);
    /// <summary>Resolves a body's position and velocity out of these colliders and per-tick ones (<see cref="IContactField.Resolve"/>).</summary>
    /// <param name="position">The body's foot point (in/out).</param>
    /// <param name="velocity">The body's velocity (in/out).</param>
    /// <param name="orientation">The body's local-to-world orientation.</param>
    /// <param name="volumes">The body's compiled convex volumes.</param>
    /// <param name="up">The body's up axis.</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick, solved beside these.</param>
    /// <param name="scratch">The scratch the candidate lists are borrowed from: the caller's.</param>
    /// <returns>The grounded verdict, the surface it grounded on, and the last resolved non-walkable contact normal.</returns>
    public ContactResolution Resolve(ref FixedVector3 position, ref FixedVector3 velocity, in FixedQuaternion orientation,
        ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, FixedStaticColliderSet dynamicColliders, ScratchContext scratch) =>
        Resolve(dynamicColliders: dynamicColliders, dynamicFilter: default(KeepsEveryGroup), orientation: in orientation,
            position: ref position, scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes);
    /// <summary>Resolves a body's position and velocity out of these colliders and the kept groups of per-tick ones.</summary>
    /// <typeparam name="TDynamicFilter">The group filter type for <paramref name="dynamicColliders"/>.</typeparam>
    /// <param name="position">The body's foot point (in/out).</param>
    /// <param name="velocity">The body's velocity (in/out).</param>
    /// <param name="orientation">The body's local-to-world orientation.</param>
    /// <param name="volumes">The body's compiled convex volumes.</param>
    /// <param name="up">The body's up axis.</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick, solved beside these.</param>
    /// <param name="dynamicFilter">The filter choosing the kept groups of <paramref name="dynamicColliders"/>.</param>
    /// <param name="scratch">The scratch the candidate lists are borrowed from: the caller's.</param>
    /// <returns>The grounded verdict, the surface it grounded on, and the last resolved non-walkable contact normal.</returns>
    public ContactResolution Resolve<TDynamicFilter>(ref FixedVector3 position, ref FixedVector3 velocity, in FixedQuaternion orientation,
        ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, FixedStaticColliderSet dynamicColliders, TDynamicFilter dynamicFilter,
        ScratchContext scratch) where TDynamicFilter : struct, IColliderGroupFilter {
        ArgumentNullException.ThrowIfNull(argument: scratch);
        using var held = scratch.List<int>();
        using var dynamicHeld = scratch.List<int>();
        var candidates = Candidates(dynamicCandidates: out var dynamicCandidates, dynamicColliders: dynamicColliders, dynamicFilter: dynamicFilter,
            dynamicScratch: dynamicHeld, orientation: in orientation, position: position, previousPosition: position, scratch: held, volumes: volumes);

        return m_solver.Resolve(candidates: candidates, colliders: Set, dynamicCandidates: dynamicCandidates, dynamicColliders: dynamicColliders,
            dynamicFilter: dynamicFilter, orientation: in orientation, position: ref position, up: in up, velocity: ref velocity, volumes: volumes);
    }
    /// <inheritdoc/>
    public ContactResolution ResolveSweep(in FixedVector3 previousPosition, ref FixedVector3 position, ref FixedVector3 velocity,
        in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, ScratchContext scratch) =>
        ResolveSweep(dynamicColliders: FixedStaticColliderSet.Empty, orientation: in orientation, position: ref position, previousPosition: in previousPosition,
            scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes);
    /// <summary>Resolves one integrated step against these colliders and per-tick ones (<see cref="IContactField.ResolveSweep"/>).</summary>
    /// <param name="previousPosition">The body's foot point before the step.</param>
    /// <param name="position">The body's foot point (in/out).</param>
    /// <param name="velocity">The body's velocity (in/out).</param>
    /// <param name="orientation">The body's local-to-world orientation.</param>
    /// <param name="volumes">The body's compiled convex volumes.</param>
    /// <param name="up">The body's up axis.</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick, solved beside these.</param>
    /// <param name="scratch">The scratch the candidate lists are borrowed from: the caller's.</param>
    /// <returns>The grounded verdict, the surface it grounded on, and the last resolved non-walkable contact normal.</returns>
    public ContactResolution ResolveSweep(in FixedVector3 previousPosition, ref FixedVector3 position, ref FixedVector3 velocity,
        in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, FixedStaticColliderSet dynamicColliders,
        ScratchContext scratch) =>
        ResolveSweep(dynamicColliders: dynamicColliders, dynamicFilter: default(KeepsEveryGroup), orientation: in orientation,
            position: ref position, previousPosition: in previousPosition, scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes);
    /// <summary>Resolves one integrated step against these colliders and the kept groups of per-tick ones.</summary>
    /// <typeparam name="TDynamicFilter">The group filter type for <paramref name="dynamicColliders"/>.</typeparam>
    /// <param name="previousPosition">The body's foot point before the step.</param>
    /// <param name="position">The body's foot point (in/out).</param>
    /// <param name="velocity">The body's velocity (in/out).</param>
    /// <param name="orientation">The body's local-to-world orientation.</param>
    /// <param name="volumes">The body's compiled convex volumes.</param>
    /// <param name="up">The body's up axis.</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick, solved beside these.</param>
    /// <param name="dynamicFilter">The filter choosing the kept groups of <paramref name="dynamicColliders"/>.</param>
    /// <param name="scratch">The scratch the candidate lists are borrowed from: the caller's.</param>
    /// <returns>The grounded verdict, the surface it grounded on, and the last resolved non-walkable contact normal.</returns>
    public ContactResolution ResolveSweep<TDynamicFilter>(in FixedVector3 previousPosition, ref FixedVector3 position, ref FixedVector3 velocity,
        in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, FixedStaticColliderSet dynamicColliders,
        TDynamicFilter dynamicFilter, ScratchContext scratch) where TDynamicFilter : struct, IColliderGroupFilter {
        ArgumentNullException.ThrowIfNull(argument: scratch);
        using var held = scratch.List<int>();
        using var dynamicHeld = scratch.List<int>();
        var candidates = Candidates(dynamicCandidates: out var dynamicCandidates, dynamicColliders: dynamicColliders, dynamicFilter: dynamicFilter,
            dynamicScratch: dynamicHeld, orientation: in orientation, position: position, previousPosition: in previousPosition, scratch: held, volumes: volumes);

        return m_solver.ResolveSweep(candidates: candidates, colliders: Set, dynamicCandidates: dynamicCandidates, dynamicColliders: dynamicColliders,
            dynamicFilter: dynamicFilter, orientation: in orientation, position: ref position, previousPosition: in previousPosition,
            up: in up, velocity: ref velocity, volumes: volumes);
    }
    /// <inheritdoc/>
    public int CollectContacts(in FixedVector3 position, in FixedQuaternion orientation, in FixedBodyColliderVolume volume, FixedQ4816 margin,
        Span<FixedSurfaceContact> destination, ScratchContext scratch) =>
        CollectContacts(destination: destination, dynamicColliders: FixedStaticColliderSet.Empty, margin: margin, orientation: in orientation, position: in position,
            scratch: scratch, volume: in volume);
    /// <summary>Collects every surface of these colliders and per-tick ones a body volume lies within a margin of
    /// (<see cref="IContactField.CollectContacts"/>).</summary>
    /// <param name="position">The body's world position.</param>
    /// <param name="orientation">The body's world orientation.</param>
    /// <param name="volume">The body-local convex volume.</param>
    /// <param name="margin">The non-negative distance a surface may lie from the volume and still count.</param>
    /// <param name="destination">The destination for the surfaces.</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick, collected after these.</param>
    /// <param name="scratch">The scratch the candidate lists are borrowed from: the caller's.</param>
    /// <returns>The number of surfaces written, or -1 when a field collider declines.</returns>
    public int CollectContacts(in FixedVector3 position, in FixedQuaternion orientation, in FixedBodyColliderVolume volume, FixedQ4816 margin,
        Span<FixedSurfaceContact> destination, FixedStaticColliderSet dynamicColliders, ScratchContext scratch) =>
        CollectContacts(destination: destination, dynamicColliders: dynamicColliders, dynamicFilter: default(KeepsEveryGroup), margin: margin,
            orientation: in orientation, position: in position, scratch: scratch, volume: in volume);
    /// <summary>Collects every surface of these colliders and the kept groups of per-tick ones a body volume lies within a margin of.</summary>
    /// <typeparam name="TDynamicFilter">The group filter type for <paramref name="dynamicColliders"/>.</typeparam>
    /// <param name="position">The body's world position.</param>
    /// <param name="orientation">The body's world orientation.</param>
    /// <param name="volume">The body-local convex volume.</param>
    /// <param name="margin">The non-negative distance a surface may lie from the volume and still count.</param>
    /// <param name="destination">The destination for the surfaces.</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick, collected after these.</param>
    /// <param name="dynamicFilter">The filter choosing the kept groups of <paramref name="dynamicColliders"/>.</param>
    /// <param name="scratch">The scratch the candidate lists are borrowed from: the caller's.</param>
    /// <returns>The number of surfaces written, or -1 when a field collider declines.</returns>
    public int CollectContacts<TDynamicFilter>(in FixedVector3 position, in FixedQuaternion orientation, in FixedBodyColliderVolume volume, FixedQ4816 margin,
        Span<FixedSurfaceContact> destination, FixedStaticColliderSet dynamicColliders, TDynamicFilter dynamicFilter, ScratchContext scratch)
        where TDynamicFilter : struct, IColliderGroupFilter {
        ArgumentNullException.ThrowIfNull(argument: scratch);
        using var held = scratch.List<int>();
        using var dynamicHeld = scratch.List<int>();
        var reach = new FixedVector3(X: margin, Y: margin, Z: margin);
        var candidates = Candidates(dynamicCandidates: out var dynamicCandidates, dynamicColliders: dynamicColliders, dynamicFilter: dynamicFilter,
            dynamicScratch: dynamicHeld, orientation: in orientation, position: (position + reach), previousPosition: (position - reach),
            scratch: held, volumes: [volume]);

        return m_solver.CollectContacts(candidates: in candidates, colliders: Set, destination: destination, dynamicCandidates: in dynamicCandidates,
            dynamicColliders: dynamicColliders, dynamicFilter: dynamicFilter, margin: margin, orientation: in orientation, position: position, volume: in volume);
    }
    /// <inheritdoc/>
    public ContactSupportWitness? SupportWitness(ReadOnlySpan<FixedSurfaceContact> contacts, in FixedVector3 position, in FixedQuaternion orientation,
        in FixedBodyColliderVolume volume, in FixedVector3 up, ScratchContext scratch) =>
        SupportWitness(contacts: contacts, dynamicColliders: FixedStaticColliderSet.Empty, orientation: in orientation, position: in position, up: in up, volume: in volume);
    /// <summary>Builds the support witness of the deepest walkable surface among those collected from these colliders
    /// and per-tick ones (<see cref="IContactField.SupportWitness"/>).</summary>
    /// <param name="contacts">The surfaces <see cref="CollectContacts(in FixedVector3, in FixedQuaternion, in FixedBodyColliderVolume, FixedQ4816, Span{FixedSurfaceContact}, FixedStaticColliderSet, ScratchContext)"/> wrote.</param>
    /// <param name="position">The body's world position the surfaces were collected at.</param>
    /// <param name="orientation">The body's world orientation.</param>
    /// <param name="volume">The body-local convex volume.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="dynamicColliders">The per-tick colliders the surfaces were collected from.</param>
    /// <returns>The witness, or <see langword="null"/> when no surface is walkable.</returns>
    public ContactSupportWitness? SupportWitness(ReadOnlySpan<FixedSurfaceContact> contacts, in FixedVector3 position, in FixedQuaternion orientation,
        in FixedBodyColliderVolume volume, in FixedVector3 up, FixedStaticColliderSet dynamicColliders) =>
        m_solver.SupportWitness(colliders: Set, contacts: contacts, dynamicColliders: dynamicColliders, orientation: in orientation,
            position: position, up: in up, volume: in volume);
    /// <inheritdoc/>
    public bool TrySupportDistance(in FixedVector3 position, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes,
        in FixedVector3 up, FixedQ4816 reach, out FixedQ4816 descent, ScratchContext scratch) =>
        TrySupportDistance(descent: out descent, dynamicColliders: FixedStaticColliderSet.Empty, orientation: in orientation, position: in position,
            reach: reach, scratch: scratch, up: in up, volumes: volumes);
    /// <summary>Finds the support distance below a body over these colliders and per-tick ones
    /// (<see cref="IContactField.TrySupportDistance"/>).</summary>
    /// <param name="position">The body's foot point before the descent.</param>
    /// <param name="orientation">The body's local-to-world orientation.</param>
    /// <param name="volumes">The body's compiled convex volumes.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="reach">The greatest descent searched, in metres, positive.</param>
    /// <param name="descent">The least descent, in metres, at which the body first comes within the skin of a surface.</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick, searched beside these.</param>
    /// <param name="scratch">The scratch the candidate lists are borrowed from: the caller's.</param>
    /// <returns><see langword="true"/> when a surface is met within the reach.</returns>
    public bool TrySupportDistance(in FixedVector3 position, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes,
        in FixedVector3 up, FixedQ4816 reach, out FixedQ4816 descent, FixedStaticColliderSet dynamicColliders, ScratchContext scratch) =>
        TrySupportDistance(descent: out descent, dynamicColliders: dynamicColliders, dynamicFilter: default(KeepsEveryGroup), orientation: in orientation,
            position: in position, reach: reach, scratch: scratch, up: in up, volumes: volumes);
    /// <summary>Finds the support distance below a body over these colliders and the kept groups of per-tick ones.</summary>
    /// <typeparam name="TDynamicFilter">The group filter type for <paramref name="dynamicColliders"/>.</typeparam>
    /// <param name="position">The body's foot point before the descent.</param>
    /// <param name="orientation">The body's local-to-world orientation.</param>
    /// <param name="volumes">The body's compiled convex volumes.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="reach">The greatest descent searched, in metres, positive.</param>
    /// <param name="descent">The least descent, in metres, at which the body first comes within the skin of a surface.</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick, searched beside these.</param>
    /// <param name="dynamicFilter">The filter choosing the kept groups of <paramref name="dynamicColliders"/>.</param>
    /// <param name="scratch">The scratch the candidate lists are borrowed from: the caller's.</param>
    /// <returns><see langword="true"/> when a surface is met within the reach.</returns>
    public bool TrySupportDistance<TDynamicFilter>(in FixedVector3 position, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes,
        in FixedVector3 up, FixedQ4816 reach, out FixedQ4816 descent, FixedStaticColliderSet dynamicColliders, TDynamicFilter dynamicFilter,
        ScratchContext scratch) where TDynamicFilter : struct, IColliderGroupFilter {
        ArgumentNullException.ThrowIfNull(argument: scratch);
        using var held = scratch.List<int>();
        using var dynamicHeld = scratch.List<int>();
        var candidates = Candidates(dynamicCandidates: out var dynamicCandidates, dynamicColliders: dynamicColliders, dynamicFilter: dynamicFilter,
            dynamicScratch: dynamicHeld, orientation: in orientation, position: (position - (up * reach)), previousPosition: in position,
            scratch: held, volumes: volumes);

        return m_solver.TrySupportDistance(candidates: candidates, colliders: Set, descent: out descent, dynamicCandidates: dynamicCandidates,
            dynamicColliders: dynamicColliders, dynamicFilter: dynamicFilter, orientation: in orientation, position: in position,
            reach: reach, up: in up, volumes: volumes);
    }
    /// <summary>Casts a ray to the first surface of these colliders and per-tick ones it meets
    /// (<see cref="FixedSurfaceQuery.TryCast"/>), tracing only the colliders the grid finds near the ray.</summary>
    /// <param name="origin">The world-space ray origin, in open space.</param>
    /// <param name="direction">The ray direction; need not be pre-normalized.</param>
    /// <param name="maxDistance">The non-negative length of the ray, in metres.</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick, cast against beside these.</param>
    /// <param name="candidate">The surface the ray meets, indexed into this field's colliders or
    /// <paramref name="dynamicColliders"/>, or <see langword="default"/> when it meets none.</param>
    /// <param name="scratch">The scratch the candidate lists are borrowed from: the caller's.</param>
    /// <returns><see langword="true"/> when the ray meets a surface facing it within <paramref name="maxDistance"/>.</returns>
    public bool TryCast(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 maxDistance, FixedStaticColliderSet dynamicColliders,
        out FixedSurfaceAttachCandidate candidate, ScratchContext scratch) =>
        TryCast(candidate: out candidate, direction: in direction, dynamicColliders: dynamicColliders, filter: default(KeepsEveryGroup),
            maxDistance: maxDistance, origin: in origin, scratch: scratch);
    /// <summary>Casts a ray to the first surface of these colliders and of the per-tick groups a filter keeps
    /// (<see cref="TryCast(in FixedVector3, in FixedVector3, FixedQ4816, FixedStaticColliderSet, out FixedSurfaceAttachCandidate, ScratchContext)"/>):
    /// a refused group's colliders are not there for this ray, so it meets what stands behind them.</summary>
    /// <typeparam name="TFilter">The filter's type.</typeparam>
    /// <param name="origin">The world-space ray origin, in open space.</param>
    /// <param name="direction">The ray direction; need not be pre-normalized.</param>
    /// <param name="maxDistance">The non-negative length of the ray, in metres.</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick, grouped by its keys.</param>
    /// <param name="filter">The filter choosing the per-tick groups the ray may meet.</param>
    /// <param name="candidate">The surface the ray meets, or <see langword="default"/> when it meets none.</param>
    /// <param name="scratch">The scratch the candidate lists are borrowed from: the caller's.</param>
    /// <returns><see langword="true"/> when the ray meets a surface facing it within <paramref name="maxDistance"/>.</returns>
    public bool TryCast<TFilter>(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 maxDistance, FixedStaticColliderSet dynamicColliders,
        TFilter filter, out FixedSurfaceAttachCandidate candidate, ScratchContext scratch) where TFilter : struct, IColliderGroupFilter {
        ArgumentNullException.ThrowIfNull(argument: dynamicColliders);
        ArgumentNullException.ThrowIfNull(argument: scratch);
        using var held = scratch.List<int>();
        using var dynamicHeld = scratch.List<int>();
        var region = FixedSurfaceQuery.CastReach(direction: in direction, maxDistance: maxDistance, origin: in origin);

        return FixedSurfaceQuery.TryCast(candidate: out candidate, colliders: Set, direction: in direction, dynamicColliders: dynamicColliders,
            maxDistance: maxDistance, origin: in origin,
            candidates: m_grid.CandidatesForSet(set: Set, region: region, scratch: held, skin: FixedQ4816.Zero),
            dynamicCandidates: dynamicColliders.Candidates(filter: filter, region: region, scratch: dynamicHeld, skin: FixedQ4816.Zero));
    }
    /// <inheritdoc/>
    public bool TryUp(in FixedVector3 position, out FixedVector3 up) {
        up = FixedVector3.UnitY;
        return true;
    }
    /// <inheritdoc/>
    /// <remarks>An owner refitting a private field moves its revision before the next query.</remarks>
    public bool TrySupportStamp(out ContactStamp stamp) {
        stamp = default(ContactStamp) with { Revision = m_revision };
        return true;
    }
    /// <inheritdoc/>
    public bool TryDifference(IContactField other, out FixedAabb changed) {
        changed = FixedAabb.Empty;
        if ((other is not FixedStaticContactField field) || (field.m_solver != m_solver)) {
            return false;
        }

        // Contact relaxation visits colliders in order. Keep the equal prefix and suffix; a reorder in the middle
        // can change the result even when both parts contain the same colliders.
        var first = 0;
        var end = Set.Count;
        var otherEnd = field.Set.Count;

        while ((first < end) && (first < otherEnd) && (Set.ColliderAt(index: first) == field.Set.ColliderAt(index: first))) {
            first++;
        }
        while ((first < end) && (first < otherEnd) && (Set.ColliderAt(index: (end - 1)) == field.Set.ColliderAt(index: (otherEnd - 1)))) {
            end--;
            otherEnd--;
        }

        for (var index = first; (index < end); index++) {
            changed = changed.Enclose(other: Set.BoxAt(index: index));
        }
        for (var index = first; (index < otherEnd); index++) {
            changed = changed.Enclose(other: field.Set.BoxAt(index: index));
        }

        return true;
    }
    /// <inheritdoc/>
    public bool Equals(FixedStaticContactField? other) {
        if (ReferenceEquals(objA: this, objB: other)) { return true; }
        if ((other is null) || (m_solver != other.m_solver) || (Set.Count != other.Set.Count)) { return false; }
        if (!other.Set.HasOverrides) { return Set.SequenceEquals(other: other.Set.Colliders); }
        for (var index = 0; (index < Set.Count); index++) {
            if (Set.ColliderAt(index: index) != other.Set.ColliderAt(index: index)) { return false; }
        }
        return true;
    }
    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(other: (obj as FixedStaticContactField));
    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(value1: m_solver, value2: Set.Count);
}
