using Puck.Assets.Documents;
using System.Text.Json.Serialization;
using Puck.World.Authoring;
using Puck.Abstractions.Documents;
using Puck.Maths;
using Puck.Networking;
using Puck.Physics;
using Puck.SignedDistance;

namespace Puck.World;

/// <summary>A row's solidity facet — it participates in contact resolution using its own declared shape. Presence is
/// the whole switch; <see langword="null"/> means decoration — the row is drawn but bodies pass through it.</summary>
/// <param name="Margin">The signed skin added to the shape for contact purposes. Positive fattens the collider past the
/// drawn surface; negative lets a body sink in. Compensates the smooth-union blend.</param>
/// <param name="Passes">Body registers (<c>state.body</c> counters) that let a body through: a body holding any of them
/// nonzero meets none of the row's colliders, and every other body meets them all. The authority decides it from the
/// moving body's own registers at each of its sweeps, so a rule that writes the register (a carried key, a spell, a
/// puzzle's reward) is the predicate. <see langword="null"/> or empty: every body meets the row.</param>
/// <param name="From">The side the row is met from, a direction in the row's own frame, of any length: a body meets
/// the row's colliders only while it stands clear of them on that side, its lowest point along the direction no lower
/// than their highest, and passes through them otherwise. A platform a body jumps up through and lands on names
/// <c>[0, 1, 0]</c>; a gate a body walks through one way names the way it may not go back. The authority decides it
/// from the moving body's pose at the start of each of its steps. <see langword="null"/>: the row is met from every
/// side.</param>
/// <remarks>A creation's live <c>sizeBy</c> uniformly scales its complete contact shape, including this margin.
/// Numerical query padding and the world's body-contact skin remain in world units. A row some body may pass is kept
/// by row in the contact providers' live set (<see cref="WorldPlacementStamp.CollidesLive"/>), which is what lets one
/// body's sweep leave it out; rigid bodies, navigation and the presentation query field read neither passes nor a
/// side (the presentation field leaves a passable row out, so a camera never stops in front of a body that crossed
/// it).</remarks>
public sealed record WorldSolid(
    [property: DocumentUnit("m")] float Margin = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), DocumentText("a per-body slot name")] IReadOnlyList<string>? Passes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentVector3? From = null
) {
    /// <summary>The most distinct pass registers one document's solid rows may name together: contact holds a body's
    /// passes as one bit each of a 64-bit mask.</summary>
    public const int MaxPassRegisters = 64;

    /// <summary>Gets whether some body may pass the row: it names at least one pass register, or a side it is met
    /// from.</summary>
    [JsonIgnore]
    public bool Gated => ((Passes is { Count: > 0 }) || (From is not null));
}
/// <summary>A kit's closed body-volume vocabulary. A kit with no collider is not solved against the contact field.</summary>
[JsonDerivedType(typeof(WorldCollider.Sphere), typeDiscriminator: "sphere")]
[JsonDerivedType(typeof(WorldCollider.Capsule), typeDiscriminator: "capsule")]
[JsonDerivedType(typeof(WorldCollider.Box), typeDiscriminator: "box")]
[JsonDerivedType(typeof(WorldCollider.FromCreation), typeDiscriminator: "fromCreation")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
public abstract record WorldCollider {
    /// <summary>The largest number of convex volumes one body collider may compile into. This bounds the field
    /// provider's per-body sample cost, which scales linearly with the volume count.</summary>
    public const int MaxVolumes = 16;

    private WorldCollider() {
    }

    /// <summary>A sphere resting on the body root.</summary>
    /// <param name="Radius">The sphere radius.</param>
    public sealed record Sphere([property: DocumentUnit("m")] float Radius) : WorldCollider;
    /// <summary>A capsule whose lower sphere rests on the body root.</summary>
    /// <param name="Endpoint">The body-local vector from the lower sphere center to the upper sphere center.</param>
    /// <param name="Radius">The capsule radius.</param>
    public sealed record Capsule([property: DocumentUnit("m")] DocumentVector3 Endpoint, [property: DocumentUnit("m")] float Radius) : WorldCollider;
    /// <summary>An oriented box resting on the body root before its local rotation is applied.</summary>
    /// <param name="HalfExtents">The positive half-extents.</param>
    /// <param name="Rotation">The body-local orientation.</param>
    public sealed record Box([property: DocumentUnit("m")] DocumentVector3 HalfExtents, DocumentQuaternion Rotation) : WorldCollider;
    /// <summary>The finite primitives emitted by a creation, composed into one compound body collider. Spheres
    /// and ellipsoids retain their exact surfaces; other primitives currently use their local boxes.</summary>
    /// <param name="PrototypeId">The referenced <see cref="WorldPrototype.Id"/>.</param>
    public sealed record FromCreation([property: DocumentName(WorldNameKind.Prototype, WorldNameRole.Names)] string PrototypeId) : WorldCollider;
}
/// <summary>The contact solver's world-scale tuning.</summary>
/// <param name="Requirements">The contact qualities the world requires. An empty list permits analytic primitive
/// contact; any declared requirement selects the SDF field.</param>
/// <param name="ContactSkin">The non-negative skin the solver keeps between a body and every surface (world units).</param>
/// <param name="MaxIterations">The relaxation iteration count per tick, 0 to 8: the solver always runs at least one
/// pass, and above 8 is a solver pathology, not a choice.</param>
/// <param name="MaxSlopeDegrees">The steepest surface a body still counts as standing on, 0 to 90 degrees. A contact
/// whose normal leans further from the body's up axis than this pushes the body but never grounds it — the
/// walkable-slope limit. A vertical face never grounds.</param>
/// <param name="GradientProbe">The finite-difference step field contact samples the surface normal with, in world
/// units; 0 takes the evaluator's own default. Meaningful only when a requirement selects field contact.</param>
/// <param name="DefaultHold">Whether a body's surface hold may take any solid surface by default. A placement's own
/// <see cref="WorldPlacementGrip"/> overrides this for the colliders it compiles; the field lattice's own terrain,
/// which no placement row owns, has only this. <see langword="false"/> (the default) holds nothing.</param>
/// <param name="GridCellSize">The world-space cell edge of the distance grid the solid field bakes its program into,
/// so a query far from every surface reads a corner bound instead of marching the program; 0 (the default) bakes no
/// grid and every query reads the exact program. A smaller cell tightens the bound and enlarges the grid. Meaningful
/// only when a requirement selects field contact.</param>
/// <param name="EventsRaw">The bounded body-overlap event policy. ABSENT takes
/// <see cref="WorldCollisionEvents.Default"/>; author <c>maxPairsPerBody: 0</c> to disable body-pair events while
/// retaining ordinary world contact.</param>
/// <param name="BodyContactsRaw">The bounded dynamic-body depenetration policy. ABSENT takes
/// <see cref="WorldBodyContactPolicy.Default"/>. This is independent of overlap events.</param>
public sealed record WorldCollision(IReadOnlyList<WorldContactRequirement> Requirements, float ContactSkin,
    int MaxIterations, float MaxSlopeDegrees, float GradientProbe, bool DefaultHold = false,
    [property: JsonPropertyName("events"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldCollisionEvents? EventsRaw = null,
    [property: JsonPropertyName("bodyContacts"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldBodyContactPolicy? BodyContactsRaw = null,
    float GridCellSize = 0f) {
    /// <summary>The largest accepted <see cref="GridCellSize"/>, in world units.</summary>
    public const float MaxGridCellSize = 64f;
    /// <summary>The smallest accepted non-zero <see cref="GridCellSize"/>, in world units.</summary>
    public const float MinGridCellSize = 0.05f;

    /// <summary>Gets the neutral tuning every document authoring no <c>collision</c> reads, bodies or not: no
    /// requirements (analytic contact), no skin, the solver's single relaxation pass, and a zero walkable slope, so only
    /// level ground grounds a body. The engine holds no contact tuning of its own; a world that wants a walkable world's
    /// solver authors one (the standard's <c>bodyCollision</c>).</summary>
    public static WorldCollision Absent { get; } = new(
        ContactSkin: 0f,
        DefaultHold: false,
        EventsRaw: null,
        GradientProbe: 0f,
        GridCellSize: 0f,
        MaxIterations: 0,
        MaxSlopeDegrees: 0f,
        Requirements: []
    );
    /// <summary>Gets the effective bounded dynamic-body contact policy.</summary>
    [JsonIgnore]
    public WorldBodyContactPolicy BodyContacts => (BodyContactsRaw ?? WorldBodyContactPolicy.Default);
    /// <summary>Gets the effective bounded body-overlap event policy.</summary>
    [JsonIgnore]
    public WorldCollisionEvents Events => (EventsRaw ?? WorldCollisionEvents.Default);
}
/// <summary>Bounds body-pair overlap sensing independently of physical contact. The event feed retains established
/// overlaps first, then considers at most <see cref="CandidateBudget"/> broadphase candidates per body, starts at
/// most <see cref="BeginBudget"/> relationships per tick, and admits at most <see cref="MaxPairsPerBody"/>
/// simultaneous pairs incident to any body. All choices are deterministic; a
/// saturated crowd therefore degrades by omitting lower-priority new pairs rather than by missing its frame budget.</summary>
/// <param name="CandidateBudget">The most box-overlapping sweep candidates inspected for one body while discovering new
/// overlaps; a body whose bounding box misses the searching body's is never charged. Must be at least
/// <paramref name="MaxPairsPerBody"/>.</param>
/// <param name="MaxPairsPerBody">The maximum retained overlap-event degree of one body; zero disables collision
/// begin/end sensing.</param>
/// <param name="BeginBudget">The maximum collision-begin relationships admitted in one authority tick. Existing
/// relationships and their ends are not delayed.</param>
[WireRecord]
public sealed partial record WorldCollisionEvents([WireSent] int CandidateBudget = 0, [WireSent] int MaxPairsPerBody = 0, [WireSent] int BeginBudget = 0) {
    /// <summary>The largest accepted per-tick begin budget.</summary>
    public const int MaximumBeginBudget = 8192;
    /// <summary>The largest accepted per-body candidate budget.</summary>
    public const int MaximumCandidateBudget = 256;
    /// <summary>The largest accepted retained overlap degree per body.</summary>
    public const int MaximumPairsPerBody = 64;

    /// <summary>The policy used when <c>collision.events</c> is absent.</summary>
    public static WorldCollisionEvents Default { get; } = new();
}
/// <summary>Bounds body-to-body contact between kits that both author <see cref="WorldBodyContactMode.Solid"/>, and tunes the
/// rigid solver. The sweep inspects at most <see cref="CandidateBudget"/> box-overlapping candidates for each solid body and
/// admits at most <see cref="MaxPairsPerBody"/> contacts incident to one body in a tick. Choices are stable population
/// order; a saturated crowd omits lower-priority pairs instead of turning one authority tick into quadratic work. Every
/// rigid contact, against the static field or another body, is solved by one soft-step solver over
/// <see cref="RigidSubstepCeiling"/> substeps, from manifolds each rigid body carries from step to step.</summary>
/// <param name="CandidateBudget">The most sweep candidates inspected for one solid body. Must be at least
/// <paramref name="MaxPairsPerBody"/>.</param>
/// <param name="MaxPairsPerBody">The most body contacts incident to one body in a tick. It also sizes the rigid contact
/// registry: a rigid body carries at most this many body contacts plus its surface contact, so no admitted contact is
/// ever dropped for want of room.</param>
/// <param name="RigidSubstepCeiling">The rigid solver's substeps per tick: each runs a velocity integration, a biased
/// solve, a position integration and an unbiased relax over every contact, and the contact softness is formed at the
/// substep width.</param>
/// <param name="RigidRestSpeed">Below this speed (world units/second) of its fastest point, the centre's linear speed
/// plus its angular speed times its bounding radius, a supported rigid body counts toward the resting hold window
/// (<see cref="RigidRestHoldSeconds"/>). It scales with each body's live scale, so a long piece turning slowly about
/// its centre stays awake while its ends still move. Non-negative.</param>
/// <param name="RigidRestHoldSeconds">How long a rigid body must stay under the rest speed while supported
/// before the resting latch actually closes — long enough that crossing a contact skin's noise band for one tick
/// never freezes a body mid-roll. Non-negative.</param>
/// <param name="RigidSubstepTravelFraction">The fraction of a rigid body's own bounding radius its solved motion may
/// depart from the motion its contact probe certified before a guard sweep re-certifies it against the static field:
/// a smaller fraction guards more often. Strictly positive.</param>
/// <param name="RigidSubstepMinimumTravel">The floor (world units) under that departure bound, independent of
/// <see cref="RigidSubstepTravelFraction"/> — guards a body whose collider is small enough that the fraction alone
/// would derive a near-zero bound. It is also the travel of the support a sleeping body is woken within. Strictly
/// positive.</param>
/// <param name="RigidPairRestitutionSpeed">Below this closing speed (world units/second), a rigid contact restitutes at
/// zero rather than its pair's coefficient, so two bodies at rest never micro-bounce. Non-negative; small enough that a
/// real strike is unaffected.</param>
/// <param name="ContactHertz">The contact spring frequency in hertz, clamped by the solver to one eighth of the
/// substep rate. Non-negative; zero authors no soft push.</param>
/// <param name="ContactDampingRatio">The contact spring's damping ratio, dimensionless and non-negative.</param>
/// <param name="ContactSpeed">The maximum penetration push-out speed, in metres per second. Non-negative;
/// zero authors no push-out bias.</param>
public sealed record WorldBodyContactPolicy(int CandidateBudget = 32, int MaxPairsPerBody = 8, int RigidSubstepCeiling = 8,
    float RigidRestSpeed = 0f, float RigidRestHoldSeconds = 0f,
    float RigidSubstepTravelFraction = 0.5f, float RigidSubstepMinimumTravel = 0.001f, float RigidPairRestitutionSpeed = 0f,
    float ContactHertz = 0f, float ContactDampingRatio = 0f, float ContactSpeed = 0f) {
    /// <summary>The largest accepted candidate budget per solid body.</summary>
    public const int MaximumCandidateBudget = 256;
    /// <summary>The largest accepted contact degree per solid body.</summary>
    public const int MaximumPairsPerBody = 16;
    /// <summary>The largest accepted rigid solver substep count.</summary>
    public const int MaximumRigidSubstepCeiling = 32;

    /// <summary>The policy used when <c>collision.bodyContacts</c> is absent.</summary>
    public static WorldBodyContactPolicy Default { get; } = new();
}
/// <summary>A contact quality authored by the world, independent of the engine implementation that supplies it.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldContactRequirement>))]
public enum WorldContactRequirement : byte {
    /// <summary>Blended creation surfaces remain solid across their smooth-union seams.</summary>
    SmoothUnionContact,

    /// <summary>A body's up direction follows the contacted field gradient rather than world <c>+Y</c>.</summary>
    GradientDerivedUp,
}
/// <summary>Selects the contact implementation implied by authored requirements.</summary>
public static class WorldContactSelection {
    /// <summary>Returns whether any authored requirement needs the SDF contact field.</summary>
    /// <param name="collision">The authored contact requirements and solver tuning.</param>
    /// <returns><see langword="true"/> when field contact is required; otherwise <see langword="false"/>.</returns>
    public static bool RequiresField(WorldCollision collision) => (collision.Requirements is { Count: > 0 });
}
/// <summary>The immutable one-time fixed-point compilation of a kit's compound body volume.</summary>
/// <remarks>Two colliders are equal when they share one compilation's storage: a collider is compiled once and never
/// changed, so equal storage is equal geometry, and the comparison neither boxes nor walks the volumes.</remarks>
public readonly struct FixedWorldCollider : IEquatable<FixedWorldCollider> {
    // One compilation's storage: the volumes and what is derived from them once, which every copy of the collider shares.
    private sealed class Compiled(FixedBodyColliderVolume[] volumes) {
        public readonly FixedBodyColliderVolume[] Volumes = volumes;
        public readonly (FixedQ4816 Radius, FixedQ4816 Top) Girth = FixedColliderBounds.Girth(volumes: volumes);
    }

    private readonly Compiled? m_compiled;

    /// <inheritdoc/>
    public bool Equals(FixedWorldCollider other) => ReferenceEquals(objA: m_compiled, objB: other.m_compiled);
    /// <inheritdoc/>
    public override bool Equals(object? obj) => ((obj is FixedWorldCollider other) && Equals(other: other));
    /// <inheritdoc/>
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o: m_compiled);
    /// <summary>Returns whether two colliders share one compilation.</summary>
    /// <param name="left">The first collider.</param>
    /// <param name="right">The second collider.</param>
    /// <returns><see langword="true"/> when they are equal.</returns>
    public static bool operator ==(FixedWorldCollider left, FixedWorldCollider right) => left.Equals(other: right);
    /// <summary>Returns whether two colliders are different compilations.</summary>
    /// <param name="left">The first collider.</param>
    /// <param name="right">The second collider.</param>
    /// <returns><see langword="true"/> when they differ.</returns>
    public static bool operator !=(FixedWorldCollider left, FixedWorldCollider right) => !left.Equals(other: right);

    /// <summary>Copies the body-local volumes into collider-owned storage, so a caller retaining the input cannot
    /// change a body's geometry without replacing its collider and refreshing its derived broadphase radius.</summary>
    /// <param name="Volumes">The body-local primitive volumes.</param>
    public FixedWorldCollider(ReadOnlySpan<FixedBodyColliderVolume> Volumes) {
        m_compiled = new Compiled(volumes: Volumes.ToArray());
    }

    /// <summary>Gets the body-local primitive volumes, empty for a default collider.</summary>
    public ReadOnlySpan<FixedBodyColliderVolume> Volumes => m_compiled?.Volumes;
    /// <summary>Gets the standing body's girth at unit scale (<see cref="FixedColliderBounds.Girth"/>): the radius of the
    /// vertical cylinder about its foot that holds every volume and the height of their top above the foot, derived once
    /// when the collider is compiled; both zero for a default collider.</summary>
    public (FixedQ4816 Radius, FixedQ4816 Top) Girth => (m_compiled?.Girth ?? default);

    /// <summary>Returns the girth cylinder at a live scale as presentation floats: how high its midpoint stands above the
    /// foot and its radius. Presentation only; nothing here feeds simulation.</summary>
    /// <param name="scale">The body's live scale; a scale that is not a positive finite number reads as one.</param>
    /// <returns>The midpoint's height above the foot and the radius, both in metres.</returns>
    public (float Lift, float Radius) Cylinder(float scale) {
        var (radius, top) = Girth;
        var factor = ((float.IsFinite(f: scale) && (scale > 0f)) ? scale : 1f);

        return ((((float)top) * 0.5f * factor), (((float)radius) * factor));
    }

    /// <summary>Compiles every kit's collider, one entry a kit row.</summary>
    /// <param name="kits">The kit rows.</param>
    /// <param name="creations">The creation rows a <see cref="WorldCollider.FromCreation"/> collider names.</param>
    /// <returns>Each kit's compiled collider by kit row, <see langword="null"/> for a kit that authors none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="kits"/> or <paramref name="creations"/> is
    /// <see langword="null"/>.</exception>
    public static FixedWorldCollider?[] CompileEach(IReadOnlyList<WorldKit> kits, IReadOnlyList<WorldPrototype> creations) {
        ArgumentNullException.ThrowIfNull(argument: kits);
        ArgumentNullException.ThrowIfNull(argument: creations);

        var colliders = new FixedWorldCollider?[kits.Count];

        for (var index = 0; (index < colliders.Length); index++) {
            colliders[index] = Compile(collider: kits[index].Collider, creations: creations);
        }

        return colliders;
    }
    /// <summary>Compiles authored collider floats and creation primitive copies to fixed point.</summary>
    public static FixedWorldCollider? Compile(WorldCollider? collider, IReadOnlyList<WorldPrototype> creations) {
        if (collider is null) {
            return null;
        }

        var volumes = new List<FixedBodyColliderVolume>(capacity: WorldCollider.MaxVolumes);

        switch (collider) {
            case WorldCollider.Sphere sphere: {
                    var radius = FixedQ4816.FromDouble(value: sphere.Radius);

                    volumes.Add(item: FixedBodyColliderVolume.Sphere(
                        center: new FixedVector3(
                            X: FixedQ4816.Zero,
                            Y: radius,
                            Z: FixedQ4816.Zero
                        ),
                        radius: radius
                    ));
                    break;
                }
            case WorldCollider.Capsule capsule: {
                    var radius = FixedQ4816.FromDouble(value: capsule.Radius);
                    var lower = new FixedVector3(
                        X: FixedQ4816.Zero,
                        Y: radius,
                        Z: FixedQ4816.Zero
                    );

                    volumes.Add(item: FixedBodyColliderVolume.Capsule(
                        lower: lower,
                        upper: (lower + FixedVector3.FromVector3(value: capsule.Endpoint)),
                        radius: radius
                    ));
                    break;
                }
            case WorldCollider.Box box: {
                    var halfExtents = FixedVector3.FromVector3(value: box.HalfExtents);

                    volumes.Add(item: FixedBodyColliderVolume.Box(
                        center: new FixedVector3(
                            X: FixedQ4816.Zero,
                            Y: halfExtents.Y,
                            Z: FixedQ4816.Zero
                        ),
                        halfExtents: halfExtents,
                        rotation: FixedQuaternion.FromQuaternion(value: box.Rotation).Normalize()
                    ));
                    break;
                }
            case WorldCollider.FromCreation fromCreation: {
                    var creation = (WorldDefinitionRows.FindCreation(
                        creations: creations,
                        id: fromCreation.PrototypeId
                    )
                        ?? throw new InvalidOperationException(message: $"Body collider creation '{fromCreation.PrototypeId}' is not defined."));

                    // The fixed-point enumeration, not a single-precision one: every value below lands in a collider
                    // volume, and a body collider decides where a body stops.
                    CreationStampEmitter.VisitFixedPrimitiveCopies(
                        document: creation.EngineDocument,
                        transform: new FixedCreationStampTransform(
                            Origin: FixedVector3.Zero,
                            Rotation: FixedQuaternion.Identity,
                            Scale: FixedQ4816.One,
                            ReflectionNormal: null
                        ),
                        visitor: copy => {
                            if (copy.Shape.Type == SdfSolidPrimitive.Plane) {
                                throw new InvalidOperationException(message: $"Body collider creation '{fromCreation.PrototypeId}' contains an unbounded plane.");
                            }

                            if (
                                (copy.Shape.Type == SdfSolidPrimitive.Sphere) &&
                                (copy.UniformScale > FixedQ4816.Zero)
                            ) {
                                var sphere = SdfSolidGeometry.GetLocalBounds(type: SdfSolidPrimitive.Sphere);

                                volumes.Add(item: FixedBodyColliderVolume.Sphere(
                                    center: copy.Center,
                                    radius: (FixedQ4816.FromDouble(value: sphere.HalfExtents.X) * copy.UniformScale)
                                ));
                            } else if (
                                (copy.Shape.Type == SdfSolidPrimitive.Polyhedron) &&
                                (copy.UniformScale > FixedQ4816.Zero)
                            ) {
                                var radius = (FixedQ4816.FromDouble(value: SdfSolidGeometry.PolyhedronRadius) * copy.UniformScale);
                                var rounding = (FixedQ4816.FromDouble(value: (copy.Shape.Rounding ?? 0f)) * copy.StampScale);

                                volumes.Add(item: FixedBodyColliderVolume.Polyhedron(
                                    center: copy.Center,
                                    radius: radius,
                                    rotation: copy.Rotation,
                                    rounding: rounding,
                                    solid: ((byte)(copy.Shape.Polyhedron ?? SdfPolyhedron.Tetrahedron))
                                ));
                            } else if (copy.Shape.Type == SdfSolidPrimitive.Capsule) {
                                var radii = (FixedVector3.FromVector3(value: SdfSolidGeometry.CapsuleRadii(scale: copy.Shape.Scale)) * copy.StampScale);

                                if ((radii.X == radii.Z) && (radii.X > FixedQ4816.Zero)) {
                                    var halfSegment = (FixedQ4816.FromDouble(value: SdfSolidGeometry.CapsuleHalfSegment(scaleY: copy.Shape.Scale.Y)) * copy.StampScale);
                                    var axis = copy.Rotation.Rotate(vector: new FixedVector3(X: FixedQ4816.Zero, Y: halfSegment, Z: FixedQ4816.Zero));

                                    volumes.Add(item: FixedBodyColliderVolume.Capsule(
                                        lower: (copy.Center - axis),
                                        upper: (copy.Center + axis),
                                        radius: radii.X
                                    ));
                                } else {
                                    volumes.Add(item: FixedBodyColliderVolume.Box(
                                        center: copy.Center,
                                        halfExtents: copy.LocalHalfExtents,
                                        rotation: copy.Rotation
                                    ));
                                }
                            } else if ((copy.Shape.Type is SdfSolidPrimitive.Sphere or SdfSolidPrimitive.Ellipsoid) || ((copy.Shape.Type == SdfSolidPrimitive.Superellipsoid) &&
                                (ShapeDocument.EffectiveExponent(exponent: copy.Shape.Exponent) == SdfProgramBuilder.MinSuperellipsoidExponent))) {
                                volumes.Add(item: new FixedBodyColliderVolume(Kind: FixedBodyColliderKind.Ellipsoid,
                                    Center: copy.Center, Endpoint: FixedVector3.Zero, HalfExtents: copy.LocalHalfExtents,
                                    Rotation: copy.Rotation, Radius: FixedQ4816.Zero));
                            } else {
                                volumes.Add(item: FixedBodyColliderVolume.Box(
                                    center: copy.Center,
                                    halfExtents: copy.LocalHalfExtents,
                                    rotation: copy.Rotation
                                ));
                            }
                        }
                    );
                    break;
                }
            default:
                throw new ArgumentOutOfRangeException(
                    paramName: nameof(collider),
                    actualValue: collider,
                    message: "The body collider kind is not defined."
                );
        }

        return new FixedWorldCollider(Volumes: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: volumes));
    }
}
/// <summary>The one-time fixed-point compilation of the world's contact tuning — read by the analytic contact field
/// and the grounded integrator. <see cref="GroundedThreshold"/> is the compiled <c>cos(maxSlopeDegrees)</c> a contact
/// normal's up-alignment must clear to ground a body (the same test both providers use). <see cref="GradientUp"/> is
/// the compiled <see cref="WorldContactRequirement.GradientDerivedUp"/> requirement: it lets field gradients and
/// measured support normals supply surface-relative up; without it, the caller's ambient up owns the walkable
/// contact test. <see cref="GridCellSize"/> is the solid field's distance-grid cell edge; zero bakes no grid.</summary>
public readonly record struct FixedWorldCollision(
    FixedQ4816 ContactSkin,
    int MaxIterations,
    FixedQ4816 GroundedThreshold,
    FixedQ4816 GradientProbe,
    bool GradientUp,
    bool DefaultHold,
    FixedQ4816 GridCellSize
) {
    /// <summary>Compiles the authored contact tuning to fixed point.</summary>
    public static FixedWorldCollision Compile(WorldCollision collision) => new(
        ContactSkin: FixedQ4816.FromDouble(value: collision.ContactSkin),
        MaxIterations: collision.MaxIterations,
        GroundedThreshold: FixedQ4816.Cos(angle: FixedQ4816.FromDegrees(degrees: collision.MaxSlopeDegrees)),
        GradientProbe: FixedQ4816.FromDouble(value: collision.GradientProbe),
        GradientUp: ((collision.Requirements?.Contains(value: WorldContactRequirement.GradientDerivedUp)) ?? false),
        DefaultHold: collision.DefaultHold,
        GridCellSize: FixedQ4816.FromDouble(value: collision.GridCellSize)
    );

    /// <summary>Gets how far past a body's collider surface a contact still acts on the body, in metres: two contact
    /// skins (a carrier's support reaches that far) and one fixed-point step, beyond the single skin every other contact
    /// keeps. A change to the contact field farther than this from a body cannot reach it.</summary>
    public FixedQ4816 ContactReach => ((ContactSkin + ContactSkin) + FixedQ4816.Epsilon);
}
