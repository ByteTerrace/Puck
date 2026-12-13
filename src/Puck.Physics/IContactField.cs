using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.Physics;

/// <summary>A stamp of the colliders a contact field's kept answers come from (its holdable answers,
/// <see cref="IContactField.TryHoldableStamp"/>, or its support distances, <see cref="IContactField.TrySupportStamp"/>):
/// equal stamps of one kind from one field mean equal answers to equal queries.</summary>
/// <param name="Revision">The field's count of changes to the colliders the stamped query can meet.</param>
/// <param name="Mask">The pass bits of the body whose queries are in progress, whose rows a query leaves out.</param>
/// <param name="Sides">Names the rows met from one side that the body whose queries are in progress passes, which a
/// query leaves out too: zero while it passes none, and otherwise a value no other set of them shares.</param>
public readonly record struct ContactStamp(ulong Revision, ulong Mask, ulong Sides = 0UL);

/// <summary>
/// The seam a grounded body solves its swept position against. An analytic provider derives convex colliders; a field
/// provider evaluates a scalar field. Neither changes the integrator.
/// </summary>
/// <remarks><para><see cref="TryUp"/> is the load-bearing member: a body needs an up axis while falling, not only while in
/// contact, so a walker on curved ground reads its up here. A provider over flat ground returns constant <c>+Y</c>,
/// which for that ground <em>is</em> the up axis, so one grounded integrator covers both with no branch.</para>
/// <para>Every query takes the scratch it borrows its working lists from (a candidate list, a composition of the
/// colliders near the query) from its caller: the context of the partition that runs the query, or of the one thread
/// that steps the world on a serial path. A provider keeps no list of its own and none indexed by the thread, so the
/// partitions of a parallel tick share none, and a query answers alike from any context.</para></remarks>
public interface IContactField {
    /// <summary>Resolves a body's swept position and velocity to a legal, depenetrated state and reports whether the
    /// body is now standing (a contact normal whose up-alignment clears the compiled walkable-slope threshold) and the
    /// last resolved non-walkable contact's surface normal — a vertical wall pushes and reports its normal without
    /// ever setting <see cref="ContactResolution.Grounded"/>. Walkable pushes (the ground, a ramp) never write the
    /// obstruction normal: a standing body re-resolves its ground contact on every solver iteration, so tracking the
    /// unconditional last push would let a later ground re-resolve silently erase an earlier wall push from the same
    /// call.</summary>
    /// <param name="position">The body's foot point (in/out): the swept position on entry, the depenetrated position
    /// on return.</param>
    /// <param name="velocity">The body's velocity (in/out): the component driving into any resolved surface is
    /// removed.</param>
    /// <param name="orientation">The body's local-to-world orientation.</param>
    /// <param name="volumes">The body's compiled convex volumes.</param>
    /// <param name="up">The body's up axis — the direction a contact normal's alignment is tested against to decide
    /// whether the body is standing. A world with a constant field passes <c>+Y</c>; one with a solved field passes the
    /// direction its gravity opposes.</param>
    /// <param name="scratch">The scratch the query borrows from: its caller's (see the remarks).</param>
    /// <returns>The grounded verdict, the surface normal it grounded on, and the last resolved non-walkable contact
    /// normal (zero when nothing obstructed the body).</returns>
    ContactResolution Resolve(ref FixedVector3 position, ref FixedVector3 velocity, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, ScratchContext scratch);
    /// <summary>Resolves one integrated step from <paramref name="previousPosition"/> to
    /// <paramref name="position"/>. Providers whose endpoint solve is already sufficient inherit that behavior;
    /// fields may use the start point to recover the approached surface when the endpoint lies inside geometry.</summary>
    /// <param name="previousPosition">The body's foot point before the step.</param>
    /// <param name="position">The body's foot point (in/out).</param>
    /// <param name="velocity">The body's velocity (in/out).</param>
    /// <param name="orientation">The body's local-to-world orientation.</param>
    /// <param name="volumes">The body's compiled convex volumes.</param>
    /// <param name="up">The body's up axis.</param>
    /// <param name="scratch">The scratch the query borrows from: its caller's.</param>
    /// <returns>The grounded verdict, the surface normal it grounded on, and the last resolved non-walkable contact normal.</returns>
    ContactResolution ResolveSweep(in FixedVector3 previousPosition, ref FixedVector3 position, ref FixedVector3 velocity,
        in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, ScratchContext scratch) =>
        Resolve(
            orientation: in orientation,
            position: ref position,
            scratch: scratch,
            up: in up,
            velocity: ref velocity,
            volumes: volumes
        );
    /// <summary>Collects every static surface a body volume lies within a margin of, at a fixed pose, one exact query
    /// per surface (<see cref="FixedStaticContactSolver.CollectContacts"/>). A provider that cannot answer per surface (the
    /// world-wide signed-distance field, a cross-authority merge, a field collider whose solve proves nothing there)
    /// declines with a negative count, and the caller probes by sweep.</summary>
    /// <param name="position">The body's world position.</param>
    /// <param name="orientation">The body's world orientation.</param>
    /// <param name="volume">The body-local convex volume.</param>
    /// <param name="margin">The non-negative distance a surface may lie from the volume and still count.</param>
    /// <param name="destination">The destination for the surfaces.</param>
    /// <param name="scratch">The scratch the query borrows from: its caller's.</param>
    /// <returns>The number of surfaces written, or -1 when the provider declines.</returns>
    int CollectContacts(in FixedVector3 position, in FixedQuaternion orientation, in FixedBodyColliderVolume volume, FixedQ4816 margin,
        Span<FixedSurfaceContact> destination, ScratchContext scratch) => -1;
    /// <summary>Names the surface one of <see cref="CollectContacts"/>'s contacts was found on by an identity that stands
    /// while the surface does: what a contact manifold's persistent slot keys the surface by, so a warm start survives a
    /// rebuild of the field that keeps the surface. A provider whose colliders keep no identity of their own names a
    /// static collider by its index (non-negative) and a dynamic one by the complement of its index (negative).</summary>
    /// <param name="contact">A contact <see cref="CollectContacts"/> reported, at the field's current image.</param>
    /// <returns>The surface's identity.</returns>
    int SurfaceIdentity(in FixedSurfaceContact contact) =>
        ((contact.Source == FixedSurfaceColliderSource.Static) ? contact.ColliderIndex : ~contact.ColliderIndex);
    /// <summary>Builds the diagnostic support witness of the deepest walkable surface among those
    /// <see cref="CollectContacts"/> reported at the same pose: the read-back a sweep's
    /// <see cref="ContactResolution.Support"/> carries, for a body whose surfaces came from the per-surface query. It
    /// queries nothing and never feeds a simulation decision.</summary>
    /// <param name="contacts">The surfaces <see cref="CollectContacts"/> wrote.</param>
    /// <param name="position">The body's world position the surfaces were collected at.</param>
    /// <param name="orientation">The body's world orientation.</param>
    /// <param name="volume">The body-local convex volume.</param>
    /// <param name="up">The body's unit up axis, which walkability is measured against.</param>
    /// <param name="scratch">The scratch the query borrows from: its caller's.</param>
    /// <returns>The witness, or <see langword="null"/> when no surface is walkable or the provider publishes none.</returns>
    ContactSupportWitness? SupportWitness(ReadOnlySpan<FixedSurfaceContact> contacts, in FixedVector3 position, in FixedQuaternion orientation,
        in FixedBodyColliderVolume volume, in FixedVector3 up, ScratchContext scratch) => null;
    /// <summary>Finds the support distance below a body: the least descent along the opposite of
    /// <paramref name="up"/>, within <paramref name="reach"/>, at which anything this field resolves against first comes
    /// within its contact skin of the body. A ground snap lowers by it and lands with one sweep
    /// (<see cref="FixedStepUp.TrySnap{TStep}"/>); it moves nothing and proves no support, which only that landing
    /// sweep does.</summary>
    /// <param name="position">The body's foot point before the descent.</param>
    /// <param name="orientation">The body's local-to-world orientation.</param>
    /// <param name="volumes">The body's compiled convex volumes.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="reach">The greatest descent searched, in metres, positive.</param>
    /// <param name="descent">The least descent, in metres, at which the body first comes within the skin of a surface:
    /// zero when it already is.</param>
    /// <param name="scratch">The scratch the query borrows from: its caller's.</param>
    /// <returns><see langword="true"/> when a surface is met within the reach.</returns>
    bool TrySupportDistance(in FixedVector3 position, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes,
        in FixedVector3 up, FixedQ4816 reach, out FixedQ4816 descent, ScratchContext scratch);
    /// <summary>Returns this provider's ambient up candidate at a position. The consuming integrator decides whether
    /// that geometric fact may orient a body; contact providers do not own body-frame policy.</summary>
    /// <param name="position">The body's foot point.</param>
    /// <param name="up">The unit up axis on return.</param>
    /// <returns><see langword="true"/> when an up axis is available.</returns>
    bool TryUp(in FixedVector3 position, out FixedVector3 up);
    /// <summary>Finds the nearest HOLDABLE surface along a direction — the directed surface probe a hold both
    /// enters and keeps itself by. An undirected nearest-surface query is not a question with a useful answer on a
    /// world whose floor, walls, ramps and overhangs are one holdable placement: a body at a wall's foot is nearer
    /// the floor, and a body under a ledge is nearer its underside. Asking along a direction — the commanded drive,
    /// or the face's own inward normal — names the surface the body means. The default declines: only a provider
    /// that holds a holdability vocabulary overrides this, so a field-quality world's bodies simply find no
    /// candidate rather than approximate one.</summary>
    /// <param name="origin">The world-space probe origin (a body's own mid-height).</param>
    /// <param name="direction">The probe direction; need not be pre-normalized.</param>
    /// <param name="maxDistance">The non-negative maximum distance a result may sit from <paramref name="origin"/>.</param>
    /// <param name="girth">The asking body's girth, in metres: a holdable surface with openings wider than it (a net's
    /// mesh) is no surface for that body, which passes through, and the probe answers what stands beyond.</param>
    /// <param name="candidate">The nearest holdable surface along the direction, or <see langword="default"/> when
    /// none qualifies.</param>
    /// <param name="grantedByOverride">Whether a per-surface override (rather than the provider's own default grip
    /// policy) is what made <paramref name="candidate"/> holdable. Meaningless when this returns
    /// <see langword="false"/>.</param>
    /// <param name="scratch">The scratch the query borrows from: its caller's.</param>
    /// <returns><see langword="true"/> when a qualifying holdable surface lies along the direction.</returns>
    bool TryHoldableSurfaceAlongDirection(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 maxDistance, FixedQ4816 girth, out FixedSurfaceAttachCandidate candidate, out bool grantedByOverride, ScratchContext scratch) {
        candidate = default;
        grantedByOverride = false;

        return false;
    }
    /// <summary>Reports a stamp of everything <see cref="TryHoldableSurfaceAlongDirection"/> answers from: while two
    /// reads of this field return equal stamps, the same probe gets the same answer, so a caller may keep an answer and
    /// give it again. The default declines, and a caller asks every probe afresh.</summary>
    /// <param name="stamp">The stamp, when the method returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the field can stamp its holdable answers now.</returns>
    bool TryHoldableStamp(out ContactStamp stamp) {
        stamp = default;

        return false;
    }
    /// <summary>Reports a stamp of everything <see cref="TrySupportDistance"/> answers from that a caller cannot see
    /// itself: while two reads of this field return equal stamps, the same query (pose, volumes, up and reach) gets the
    /// same descent, so a body at rest may keep its answer from step to step. A caller still keys a kept answer on the
    /// query and on its population's contact-field version. The default declines, and a caller keeps an answer only
    /// within the step that asked.</summary>
    /// <param name="stamp">The stamp, when the method returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the field can stamp its support answers now.</returns>
    bool TrySupportStamp(out ContactStamp stamp) {
        stamp = default;

        return false;
    }
    /// <summary>Finds the best tether anchor candidate along an aim direction — the directed attach query
    /// (<see cref="FixedSurfaceQuery.TryNearestDirected"/>), independent of any holdability policy: a tether
    /// anchors to any surface within the cone, holdable or not. The default declines, matching
    /// <see cref="TryHoldableSurfaceAlongDirection"/>.</summary>
    /// <param name="origin">The world-space aim origin (a body's own position).</param>
    /// <param name="direction">The aim direction; need not be pre-normalized.</param>
    /// <param name="maxDistance">The non-negative maximum distance a candidate's surface point may sit from
    /// <paramref name="origin"/> — also the tether's rope length at attach.</param>
    /// <param name="assistHalfAngle">The non-negative aim-assist cone half-angle, radians.</param>
    /// <param name="candidate">The best anchor candidate, or <see langword="default"/> when none qualifies.</param>
    /// <param name="scratch">The scratch the query borrows from: its caller's.</param>
    /// <returns><see langword="true"/> when a qualifying candidate exists.</returns>
    bool TryNearestSurfaceAlongDirection(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 maxDistance, FixedQ4816 assistHalfAngle, out FixedSurfaceAttachCandidate candidate, ScratchContext scratch) {
        candidate = default;

        return false;
    }
}
/// <summary>Why a contact field refused a step rather than resolve it. A refused step changes nothing: the body keeps
/// the position it started the step from, and its velocity is returned as it came.</summary>
public enum ContactRefusal {
    /// <summary>The step was resolved.</summary>
    None = 0,
    /// <summary>The step's displacement, or the start of a core sphere the certified sweep would move along it, lies
    /// outside the Q48.16 carrier, where its arithmetic would wrap to a point the sweep never proved.</summary>
    UnrepresentableSweep = 1,
    /// <summary>A capsule's core needs more sweep pieces than
    /// <see cref="FixedFieldContactSolver.MaximumCapsuleSweepPieces"/>: its length in radii is past what one body's
    /// certified sweep covers. Collider validation refuses such a capsule as authored, so only a body's runtime scale
    /// reaches it.</summary>
    OversizedCapsuleCore = 2,
}
/// <summary>The outcome of one <see cref="IContactField.Resolve"/> call — the grounded verdict every integrator
/// consults, plus measured walkable and non-walkable contact normals. The obstruction normal is read-back only;
/// an integrator may adopt the ground normal according to its own body-frame policy.</summary>
/// <param name="Grounded"><see langword="true"/> when the body is standing on a walkable surface after resolution.</param>
/// <param name="ObstructionNormal">The last resolved obstruction's unit surface normal this call, or
/// <see cref="FixedVector3.Zero"/> when nothing obstructed the body. Ground and ramp support never write this.
/// An approached analytic edge is an obstruction even when its normal lies in the walkable cone.</param>
/// <param name="GroundNormal">The unit surface normal of the last WALKABLE push, or <see cref="FixedVector3.Zero"/>
/// when the body did not ground. This is a measured contact fact, not an instruction to rotate the body; the
/// consuming integrator's frame policy decides whether to adopt it.</param>
/// <param name="Refusal">Why the step was refused, or <see cref="ContactRefusal.None"/> when it was resolved; a refused
/// step reports no contact.</param>
/// <param name="Uncertainty">Which volume and collider pairs the solve proved neither contact nor clearance for where it
/// mattered: a field the body neither clears nor touches, a volume embedded where the field measures no way out
/// (<see cref="FixedFieldContact.Stuck"/>), or a sweep that ran out of its bounds-query budget, which names none. The
/// body keeps only the ground it proved, and nothing may treat the result as a contact's correction or as clear.</param>
/// <param name="RequiredStepHeight">The lift needed to clear the local approached edge, including its fillet and
/// skin, measured from the pre-move body's bottom. A step must buy this whole clearance.</param>
/// <param name="Residual">The deepest displacing push, in metres past the skin's resting band, that the solve's last
/// relaxation pass at the endpoint the body keeps still applied: zero when that pass found the pose clear of every
/// push, so the body ends within the skin of every surface; above zero when the solve ran out of passes still pushing,
/// the depth it last measured. A provider that measures none reports zero.</param>
public readonly record struct ContactResolution(bool Grounded, FixedVector3 ObstructionNormal, FixedVector3 GroundNormal = default, ContactRefusal Refusal = ContactRefusal.None, ContactUncertainty Uncertainty = default, FixedQ4816 RequiredStepHeight = default, FixedQ4816 Residual = default) {
    /// <summary>Gets whether the solve left any pair uncertain (<see cref="Uncertainty"/>).</summary>
    public bool Unproved => !Uncertainty.IsEmpty;
    /// <summary>The walkable analytic solve the body stands on or, where it met no walkable surface, an edge under it
    /// that it was not walking into (<see cref="ContactSupportWitness.Walkable"/> false), which only a flat foot stands
    /// on (<see cref="FixedStepUp.TryFoot{TStep}"/>); absent for providers that do not publish it.</summary>
    public ContactSupportWitness? Support { get; init; }
}

/// <summary>Probes whether a contact field clears a pose or a segment without moving a live body.</summary>
public static class FixedContactProbe {
    /// <summary>Returns whether the field resolves the requested position without a correction, refusal or uncertainty.
    /// Equal endpoints check occupancy. Distinct endpoints check the swept segment.</summary>
    /// <param name="field">The contact field to query.</param>
    /// <param name="start">The initial foot point.</param>
    /// <param name="end">The requested foot point.</param>
    /// <param name="orientation">The probe body's orientation.</param>
    /// <param name="up">The probe body's up axis.</param>
    /// <param name="volumes">The probe body's local volumes.</param>
    /// <param name="scratch">The scratch the field's queries borrow from: the caller's.</param>
    public static bool IsClear(IContactField field, in FixedVector3 start, in FixedVector3 end, in FixedQuaternion orientation, in FixedVector3 up, ReadOnlySpan<FixedBodyColliderVolume> volumes, ScratchContext scratch) {
        var resolved = end;
        var velocity = FixedVector3.Zero;
        var contact = ((start == end)
            ? field.Resolve(orientation: in orientation, position: ref resolved, scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes)
            : field.ResolveSweep(orientation: in orientation, position: ref resolved, previousPosition: in start, scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes));

        return ((resolved == end) && !contact.Unproved && (contact.Refusal == ContactRefusal.None));
    }

    /// <summary>Says whether a body set down at a foot point would stand there, with the body's own checks and none of its
    /// motion: the pose lifted <paramref name="rise"/> along <paramref name="up"/> (which clears the ground and a kerb the
    /// body steps onto, so only a wall, a pier or a ceiling it stands inside remains) resolves clear
    /// (<see cref="IsClear"/>); ground lies below it within <paramref name="reach"/> (<see cref="IContactField.TrySupportDistance"/>,
    /// the query a ground snap lowers by) and no deeper than <paramref name="fall"/> under the foot point; and the body
    /// lowered onto that ground rests grounded on a walkable surface the field proves. It moves nothing, allocates
    /// nothing and is fixed point, so an authority may decide admission with it.</summary>
    /// <param name="field">The contact field the body would stand in.</param>
    /// <param name="position">The foot point the body is set down at.</param>
    /// <param name="orientation">The body's local-to-world orientation.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="volumes">The body's local volumes.</param>
    /// <param name="rise">How far the body is lifted for the clearance check, in metres: its step height.</param>
    /// <param name="fall">The deepest ground below the foot point that still counts as standing, in metres: what a snap
    /// or a step settles the body onto.</param>
    /// <param name="reach">How far below the foot point to look for ground, in metres, at least <paramref name="fall"/>;
    /// a caller that only decides standing passes <paramref name="fall"/>, one that reports how deep the ground lies
    /// passes more.</param>
    /// <param name="drop">How far the ground lies below the foot point, in metres (negative where the ground lies above
    /// it); zero when no ground was found.</param>
    /// <param name="landed">Where the body rests once set down: the foot point lowered onto the ground and resolved
    /// clear of it (so at most a contact skin above the ground), when it stands; otherwise
    /// <paramref name="position"/>.</param>
    /// <param name="scratch">The scratch the field's queries borrow from: the caller's.</param>
    /// <returns><see cref="FixedStanding.Stands"/>, or the check that refused it.</returns>
    public static FixedStanding Stand(IContactField field, in FixedVector3 position, in FixedQuaternion orientation, in FixedVector3 up, ReadOnlySpan<FixedBodyColliderVolume> volumes, FixedQ4816 rise, FixedQ4816 fall, FixedQ4816 reach, out FixedQ4816 drop, out FixedVector3 landed, ScratchContext scratch) {
        drop = FixedQ4816.Zero;
        landed = position;

        var lifted = (position + (up * rise));

        if (!IsClear(end: in lifted, field: field, orientation: in orientation, scratch: scratch, start: in lifted, up: in up, volumes: volumes)) {
            return FixedStanding.Embedded;
        }
        if (!field.TrySupportDistance(descent: out var descent, orientation: in orientation, position: in lifted,
                reach: (rise + FixedQ4816.Max(x: fall, y: reach)), scratch: scratch, up: in up, volumes: volumes)) {
            return FixedStanding.NoGround;
        }

        drop = (descent - rise);
        if (drop > fall) {
            return FixedStanding.Drop;
        }

        var rest = (lifted - (up * descent));
        var velocity = FixedVector3.Zero;
        var contact = field.Resolve(orientation: in orientation, position: ref rest, scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes);

        if (!contact.Grounded || contact.Unproved || (contact.Refusal != ContactRefusal.None)) {
            return FixedStanding.Unwalkable;
        }
        landed = rest;

        return FixedStanding.Stands;
    }
}

/// <summary>What <see cref="FixedContactProbe.Stand"/> found of a foot point.</summary>
public enum FixedStanding : byte {
    /// <summary>A body set down there stands: clear of every solid, on walkable ground within its fall.</summary>
    Stands,
    /// <summary>A solid overlaps the body even lifted by its rise: a wall, a pier or a ceiling it stands inside.</summary>
    Embedded,
    /// <summary>No ground lies within the search reach below the foot point.</summary>
    NoGround,
    /// <summary>The ground lies deeper below the foot point than the body's fall.</summary>
    Drop,
    /// <summary>The ground within the fall is no surface the body rests on: too steep, or the field could not prove
    /// it.</summary>
    Unwalkable,
}
/// <summary>The input and outcome of the last walkable analytic push. Read-back only; never part of simulation decisions.</summary>
/// <param name="Collider">The effective collider used by the solve.</param>
/// <param name="Volume">The body's volume used by the solve.</param>
/// <param name="Position">The body position immediately after this push.</param>
/// <param name="Orientation">The body orientation used by the solve.</param>
/// <param name="Push">The actual normal and penetration.</param>
/// <param name="Source">Static or attached collider span.</param>
/// <param name="ColliderIndex">The index in that span.</param>
public readonly record struct ContactSupportWitness(FixedStaticCollider Collider, FixedBodyColliderVolume Volume,
    FixedVector3 Position, FixedQuaternion Orientation, FixedContactPush Push, FixedSurfaceColliderSource Source, int ColliderIndex) {
    /// <summary>The body's support point for this push, or the loaded rigid-manifold anchor when that solve refines it.</summary>
    public FixedVector3 BodyPoint { get; init; }
    /// <summary>The solve's up axis, before any subsequent body-frame adjustment.</summary>
    public FixedVector3 Up { get; init; }
    /// <summary>The solve's exact walkability cosine.</summary>
    public FixedQ4816 WalkableThreshold { get; init; }
    /// <summary>The contact skin, in metres, the solve keeps between the body's volume and every surface, which the
    /// push's penetration is measured against.</summary>
    public FixedQ4816 Skin { get; init; }
    /// <summary>Gets the point of the surface the push met: the body point less the separation the skin leaves along the
    /// push's normal; an edge's own point where the push met an edge.</summary>
    public FixedVector3 SurfacePoint => (BodyPoint - (Push.Normal * (Skin - Push.Penetration)));
    /// <summary>Gets where a body's foot point stands level on the surface the push met, as it rests on a level face: the
    /// surface point raised by the skin along up, whatever the angle the round of its volume meets an edge at.</summary>
    public FixedVector3 StandPoint => (SurfacePoint + (Up * Skin));
    /// <summary>Gets whether the push's normal is walkable against the solve's up (<see cref="WalkableThreshold"/>);
    /// otherwise the witness is an edge under the body that only a flat foot stands on.</summary>
    public bool Walkable => (FixedVector3.Dot(left: Push.Normal, right: Up) is var alignment && (alignment > FixedQ4816.Zero) &&
        (alignment >= WalkableThreshold));
}
