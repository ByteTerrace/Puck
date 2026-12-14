using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance.Queries;

namespace Puck.World.Client;

/// <summary>
/// The presentation query field: the static scene a camera's clearance sweep, a limb probe, a pick or an editor
/// pointer asks, as a union of a fixed part and an optional responding part. The fixed part holds what changes only with a
/// definition delivery (the solid placements that do not respond, the screens, the neighbours' strips); the responding
/// part holds the solid placements whose shown creation follows a response sweep, so a response rebuilds that small part
/// alone (<c>WorldFramePresenter.RebuildStaticField</c>). Each query asks every part with that part's own march and
/// answers the union: the nearer hit, any overlap, and the normal of the part nearer the point.
/// </summary>
public sealed class WorldQueryField : Puck.Abstractions.Memory.EpochRetired<WorldQueryField> {
    private WorldFieldSlot? m_slot;

    internal void Attach(WorldFieldSlot slot) {
        if (Interlocked.CompareExchange(ref m_slot, slot, null) is not null) {
            throw new InvalidOperationException("A query field belongs to a single publication.");
        }
    }

    // A cached identity is not a borrow. Re-enter before touching its native tables and check that
    // the publication is still current. Fields constructed for a synchronous query have no publisher.
    internal WorldFieldRead ReadCurrent() => Volatile.Read(ref m_slot)?.Read() ?? new(null, default, this);

    /// <summary>Compiles one part's regional contact evaluator from a builder's emission. The program is built into native
    /// storage and released once the evaluator has compiled it, since the evaluator keeps none of the program's storage, so
    /// a rebuild of the field leaves no program on the managed heap.</summary>
    /// <param name="builder">The builder holding the part's emission, free for another emission once this returns.</param>
    /// <returns>The evaluator.</returns>
    /// <exception cref="ArgumentException">The emission holds an instruction the contact evaluator does not interpret.</exception>
    public static SdfFieldEvaluator PartOf(Puck.SignedDistance.SdfProgramBuilder builder) {
        ArgumentNullException.ThrowIfNull(argument: builder);
        var program = builder.Build(storage: Puck.SdfVm.SdfCompositionFrameSource.ProcessStorage);

        try {
            // It keeps its parts, so a reader of the world from above derives each place from the part of the field that
            // reaches it (WorldGroundHeights).
            return new SdfFieldEvaluator(keepsParts: true, program: program, reading: SdfFieldReading.Contact, regional: true);
        } finally {
            program.Release();
        }
    }

    /// <summary>Initializes a new instance of the <see cref="WorldQueryField"/> class.</summary>
    /// <param name="fixedPart">The part that changes only with a definition delivery.</param>
    /// <param name="responding">The part a response sweep moves, or <see langword="null"/> when no responding solid row
    /// stands in the field.</param>
    /// <param name="fixedOwners">The placement each keyed instance of the fixed part stands for, by the instance's part key
    /// (<see cref="Puck.SignedDistance.SdfInstanceRange.Part"/>), or <see langword="null"/> when its instances are keyed
    /// to none.</param>
    /// <param name="respondingOwners">The same for the responding part.</param>
    /// <exception cref="ArgumentNullException"><paramref name="fixedPart"/> is <see langword="null"/>.</exception>
    public WorldQueryField(SdfFieldEvaluator fixedPart, SdfFieldEvaluator? responding = null, IReadOnlyDictionary<ulong, string>? fixedOwners = null, IReadOnlyDictionary<ulong, string>? respondingOwners = null) {
        ArgumentNullException.ThrowIfNull(argument: fixedPart);
        Fixed = fixedPart;
        Responding = responding;
        FixedOwners = fixedOwners;
        RespondingOwners = respondingOwners;
    }

    /// <summary>Converts one evaluator into a field with no responding part.</summary>
    /// <param name="field">The evaluator, or <see langword="null"/>.</param>
    /// <returns>The field, or <see langword="null"/> for no evaluator.</returns>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(parameterName: nameof(field))]
    public static implicit operator WorldQueryField?(SdfFieldEvaluator? field) => ((field is null) ? null : new(fixedPart: field));

    /// <summary>Gets the part that changes only with a definition delivery.</summary>
    public SdfFieldEvaluator Fixed { get; }
    /// <summary>Gets the part a response sweep moves, or <see langword="null"/>.</summary>
    public SdfFieldEvaluator? Responding { get; }
    /// <summary>Gets the placement each keyed instance of <see cref="Fixed"/> stands for, by the instance's part key, or
    /// <see langword="null"/>.</summary>
    public IReadOnlyDictionary<ulong, string>? FixedOwners { get; }
    /// <summary>Gets the placement each keyed instance of <see cref="Responding"/> stands for, by the instance's part
    /// key, or <see langword="null"/>.</summary>
    public IReadOnlyDictionary<ulong, string>? RespondingOwners { get; }

    // How far above the union's own distance an instance's may stand and the surface there still be that instance's,
    // in metres: the rounding of two walks of one hard union.
    private static readonly FixedQ4816 OwnerTolerance = FixedQ4816.FromDouble(value: 0.001);

    /// <summary>Names the placement whose solid holds, or lies nearest, a point of the field: the instance whose own
    /// distance there is least (<see cref="SdfFieldEvaluator.TryNearestInstance"/>), when that distance is the union's
    /// own, so the surface a query met at the point is that instance's and not a screen's, a neighbour's strip's or an
    /// unbounded creation's.</summary>
    /// <param name="position">The point.</param>
    /// <returns>The placement's id, or <see langword="null"/> when no instance reaches the point, the nearest stands
    /// for no placement, or something outside every instance is nearer.</returns>
    public string? PlacementAt(FixedPosition position) {
        var owners = FixedOwners;
        var found = Fixed.TryNearestInstance(distance: out var nearest, instance: out var instance, position: position);

        if ((Responding is { } responding) && responding.TryNearestInstance(distance: out var other, instance: out var moved, position: position) && (!found || (other < nearest))) {
            (found, nearest, instance, owners) = (true, other, moved, RespondingOwners);
        }

        return ((found && (owners is not null) && TryDistance(distance: out var union, position: position) && (nearest <= (union + OwnerTolerance)) &&
            owners.TryGetValue(key: instance.Part, value: out var placement))
                ? placement
                : null);
    }

    /// <summary>Casts a ray against the union (<see cref="IWorldQuery.Raycast"/>): the nearer of the parts' hits.</summary>
    /// <param name="origin">The ray's origin.</param>
    /// <param name="dir">The ray's direction.</param>
    /// <param name="maxDist">The farthest distance tested.</param>
    /// <param name="hit">The nearer hit, or default.</param>
    /// <returns>Whether any part was hit.</returns>
    public bool Raycast(FixedPosition origin, FixedVector3 dir, FixedQ4816 maxDist, out RayHit hit) => Cast(dir: dir, hit: out hit, maxDist: maxDist, origin: origin, radius: null);
    /// <summary>Sweeps a sphere against the union (<see cref="IWorldQuery.SphereCast"/>): the nearer of the parts' hits.</summary>
    /// <param name="origin">The sweep's origin.</param>
    /// <param name="dir">The sweep's direction.</param>
    /// <param name="radius">The sphere's radius.</param>
    /// <param name="maxDist">The farthest distance swept.</param>
    /// <param name="hit">The nearer hit, or default.</param>
    /// <returns>Whether any part was hit.</returns>
    public bool SphereCast(FixedPosition origin, FixedVector3 dir, FixedQ4816 radius, FixedQ4816 maxDist, out RayHit hit) => Cast(dir: dir, hit: out hit, maxDist: maxDist, origin: origin, radius: radius);

    // The nearer of the parts' hits, each part cast with its own march out to the nearest hit so far: a ray when no radius
    // is given, else a sphere sweep.
    private bool Cast(FixedPosition origin, FixedVector3 dir, FixedQ4816? radius, FixedQ4816 maxDist, out RayHit hit) {
        var found = CastPart(dir: dir, hit: out hit, maxDist: maxDist, origin: origin, part: Fixed, radius: radius);

        if ((Responding is { } responding) && CastPart(dir: dir, hit: out var other, maxDist: (found ? hit.Distance : maxDist), origin: origin, part: responding, radius: radius) && (!found || (other.Distance < hit.Distance))) {
            hit = other;
            found = true;
        }
        return found;
    }
    private static bool CastPart(SdfFieldEvaluator part, FixedPosition origin, FixedVector3 dir, FixedQ4816? radius, FixedQ4816 maxDist, out RayHit hit) => ((radius is { } sphere)
        ? part.SphereCast(dir: dir, hit: out hit, maxDist: maxDist, origin: origin, radius: sphere)
        : part.Raycast(dir: dir, hit: out hit, maxDist: maxDist, origin: origin));

    /// <summary>Walks a point ray through the union and records each solid stretch it passes through, nearest first
    /// (<see cref="SdfFieldEvaluator.Crossings"/>): the far side of the <c>k</c>-th is the <c>k</c>-th surface the ray
    /// sees through.</summary>
    /// <param name="origin">The ray's origin.</param>
    /// <param name="dir">The ray's direction.</param>
    /// <param name="maxDist">The farthest distance walked.</param>
    /// <param name="crossings">The buffer the crossings are written to.</param>
    /// <returns>How many crossings were written.</returns>
    public int Crossings(FixedPosition origin, FixedVector3 dir, FixedQ4816 maxDist, Span<SdfRayCrossing> crossings) =>
        SdfFieldEvaluator.Crossings(crossings: crossings, direction: dir, first: Fixed, maxDistance: maxDist, origin: origin, second: Responding);
    /// <summary>Tests whether a sphere overlaps any part (<see cref="IWorldQuery.Overlap"/>).</summary>
    /// <param name="center">The sphere's center.</param>
    /// <param name="radius">The sphere's radius.</param>
    /// <returns>Whether any part reports the sphere occupied.</returns>
    public bool Overlap(FixedPosition center, FixedQ4816 radius) =>
        (Fixed.Overlap(center: center, radius: radius) || ((Responding is { } responding) && responding.Overlap(center: center, radius: radius)));
    /// <summary>Reads the union's signed distance at a point: the lesser of the parts' distances.</summary>
    /// <param name="position">The point.</param>
    /// <param name="distance">The distance, metres, or default where no part answered.</param>
    /// <returns>Whether any part answered: a part with no shape, or a point outside its frame, answers nothing.</returns>
    public bool TryDistance(FixedPosition position, out FixedQ4816 distance) =>
        SdfFieldEvaluator.TryUnionDistance(distance: out distance, first: Fixed, material: out _, position: position, second: Responding);
    /// <summary>Reads the surface normal at a point from the part whose surface is nearer it.</summary>
    /// <param name="position">The point.</param>
    /// <param name="normal">The unit normal, or default.</param>
    /// <returns>Whether the nearer part answered a normal.</returns>
    public bool TrySurfaceNormal(FixedPosition position, out Vector3 normal) {
        if ((Responding is { } responding) && responding.TryDistance(distance: out var near, material: out _, position: position) &&
            (!Fixed.TryDistance(distance: out var far, material: out _, position: position) || (FixedQ4816.Abs(value: near) < FixedQ4816.Abs(value: far)))) {
            return responding.TrySurfaceNormal(normal: out normal, position: position);
        }
        return Fixed.TrySurfaceNormal(normal: out normal, position: position);
    }
}
