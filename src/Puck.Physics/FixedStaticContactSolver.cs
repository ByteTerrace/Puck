using Puck.Maths;

namespace Puck.Physics;

/// <summary>The static colliders a sweep may reach from one region: every collider whose padded bounds come within
/// the contact skin of the region, in ascending index order. A body whose bounds stay inside the region needs no other
/// collider's exact query; once its bounds leave the region the sweep queries every remaining collider.</summary>
/// <param name="indices">The candidate collider indices, ascending and distinct.</param>
/// <param name="region">The region's world box.</param>
public readonly ref struct FixedColliderCandidates(ReadOnlySpan<int> indices, FixedAabb region) {
    /// <summary>Gets the candidate collider indices, ascending and distinct.</summary>
    public ReadOnlySpan<int> Indices { get; } = indices;
    /// <summary>Gets the region's world box.</summary>
    public FixedAabb Region { get; } = region;
    /// <summary>Gets whether a region was supplied; <see langword="false"/> for the default value, which queries
    /// every collider.</summary>
    public bool IsActive { get; } = true;

    /// <summary>Returns whether a world-axis box lies inside the region.</summary>
    /// <param name="box">The box, not empty.</param>
    /// <returns><see langword="true"/> when the box lies inside the region on every axis.</returns>
    public bool Contains(in FixedAabb box) => Region.Contains(inner: in box);
}
/// <summary>One static surface a body volume lies within a margin of: the collider it belongs to and its exact gap.</summary>
/// <param name="Source">The collider span: static or per-tick.</param>
/// <param name="ColliderIndex">The collider's index in that span.</param>
/// <param name="Normal">The unit surface normal, pointing from the surface toward the body.</param>
/// <param name="Separation">The signed gap between the volume and the surface; negative overlaps.</param>
public readonly record struct FixedSurfaceContact(FixedSurfaceColliderSource Source, int ColliderIndex, FixedVector3 Normal, FixedQ4816 Separation);
/// <summary>
/// Relaxes a body's compiled volumes out of a set of static colliders — the analytic half of
/// <see cref="IContactField"/>, written once over <see cref="FixedStaticCollider.TryGetPush"/>.
/// </summary>
/// <remarks>
/// <para>Single-pass-per-iteration relaxation: two adjacent colliders can push a body back and forth within one call.
/// Push order is collider order, so the caller's array order is part of the result.</para>
/// <para>The solve takes two collider spans and walks both inside each iteration rather than resolving one and then
/// the other, so a caller may hold a set it rebuilds per tick beside one it compiled once without changing how the
/// two interleave.</para>
/// </remarks>
/// <param name="ContactSkin">The signed skin kept between a body and every surface.</param>
/// <param name="GroundedThreshold">The <c>cos(maxSlope)</c> a contact normal's <c>+Y</c> alignment must clear to
/// ground the body.</param>
/// <param name="MaxIterations">The relaxation iteration count; values below one resolve one pass.</param>
public readonly record struct FixedStaticContactSolver(FixedQ4816 ContactSkin, FixedQ4816 GroundedThreshold, int MaxIterations) {
    // The touched edge's local clearance, not the apex of an entire tilted ramp. For rounded boxes, remove
    // the fillet offset before clamping to the inner edge and charge its full radius above that edge. This
    // still prevents repeated partial landings from climbing a kerb taller than the permitted step.
    private static FixedQ4816 EdgeTop(in FixedStaticCollider collider, in FixedVector3 up,
        in FixedVector3 witness, in FixedVector3 normal) {
        if (collider.Kind is FixedStaticColliderKind.AxisAlignedBox or FixedStaticColliderKind.OrientedBox or FixedStaticColliderKind.RoundedBox) {
            var point = (witness - (normal * collider.Radius));
            var local = ((collider.Kind == FixedStaticColliderKind.AxisAlignedBox) ? (point - collider.Center) : collider.Rotation.RotateInverse(vector: (point - collider.Center)));

            local = FixedVector3.Clamp(value: local, minimum: -collider.Extent, maximum: collider.Extent);
            point = (collider.Center + ((collider.Kind == FixedStaticColliderKind.AxisAlignedBox) ? local : collider.Rotation.Rotate(vector: local)));
            return (FixedVector3.Dot(left: point, right: up) + collider.Radius);
        }
        return FixedVector3.Dot(left: witness, right: up);
    }
    private void ApplyPush(
        ref FixedVector3 position,
        ref FixedVector3 velocity,
        in FixedContactPush push,
        bool blockClimb,
        in FixedVector3 up,
        ref bool grounded,
        ref FixedVector3 lastNormal,
        ref FixedVector3 groundNormal
    ) {
        // The obstruction witness (lastNormal) tracks only a NON-walkable push (a wall, not the ground or a ramp) —
        // a standing body re-resolves its ground contact every solver iteration, so an unconditional "last push"
        // would have the ground overwrite a genuine wall push from an earlier iteration in the SAME call.
        FixedContactPushMath.Commit(
            grounded: ref grounded,
            groundNormal: ref groundNormal,
            lastNormal: ref lastNormal,
            position: ref position,
            trial: FixedContactPushMath.ComputeOrdinary(
                // The capsule's Minkowski edge tilts even when the obstacle is a stair. Lateral approach
                // cannot buy elevation through that normal: only the raised step-up may clear the edge.
                blockClimb: blockClimb,
                groundedThreshold: GroundedThreshold,
                normal: push.Normal,
                penetration: push.Penetration,
                up: up,
                velocity: in velocity
            ),
            velocity: ref velocity
        );
    }

    /// <summary>Collects every static surface one body volume lies within a margin of, at a fixed pose: one exact query
    /// per collider whose bounds and frame come within the margin of the contact skin, so a surface the volume does not
    /// yet touch reports its positive gap. Each gap is measured to the skin's shell rather than the surface, so a body
    /// the solve rests on its surfaces keeps the same skin a swept body keeps. Nothing moves; this is the contact
    /// generation a rigid step solves from, the margin covering the step's travel.</summary>
    /// <param name="colliders">The static colliders.</param>
    /// <param name="dynamicColliders">The per-tick colliders.</param>
    /// <param name="position">The body's world position.</param>
    /// <param name="orientation">The body's world orientation.</param>
    /// <param name="volume">The body-local convex volume.</param>
    /// <param name="margin">The non-negative distance a surface's skin shell may lie from the volume and still count.</param>
    /// <param name="candidates">The colliders of <paramref name="colliders"/> reachable from a region covering the
    /// volume grown by the margin, or the default value to visit every collider.</param>
    /// <param name="destination">The destination for the surfaces, in collider order, static before attached.</param>
    /// <param name="dynamicCandidates">The colliders of <paramref name="dynamicColliders"/> reachable from the same
    /// region, or the default value to visit every one.</param>
    /// <returns>The number of surfaces written, surfaces past the destination's length unreported; or -1 when a field
    /// collider within the margin leaves its certified solve unproved (<see cref="FixedFieldContact.Uncertain"/>), which
    /// answers nothing a surface could be stated from. A field collider whose partition narrows the region to one exact
    /// analytic collider (<see cref="FixedFieldPartition"/>) is asked as that collider.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="colliders"/> or <paramref name="dynamicColliders"/> is
    /// <see langword="null"/>.</exception>
    public int CollectContacts(FixedStaticColliderSet colliders, FixedStaticColliderSet dynamicColliders, FixedVector3 position,
        in FixedQuaternion orientation, in FixedBodyColliderVolume volume, FixedQ4816 margin, in FixedColliderCandidates candidates,
        Span<FixedSurfaceContact> destination, in FixedColliderCandidates dynamicCandidates = default) =>
        CollectContacts(candidates: in candidates, colliders: colliders, destination: destination, dynamicCandidates: in dynamicCandidates,
            dynamicColliders: dynamicColliders, dynamicFilter: default(KeepsEveryGroup), margin: margin, orientation: in orientation,
            position: position, volume: in volume);
    /// <summary>Collects every surface of <paramref name="colliders"/> and the kept groups of <paramref name="dynamicColliders"/>
    /// that a body volume lies within <paramref name="margin"/> + <see cref="ContactSkin"/> of.</summary>
    public int CollectContacts<TDynamicFilter>(FixedStaticColliderSet colliders, FixedStaticColliderSet dynamicColliders, FixedVector3 position,
        in FixedQuaternion orientation, in FixedBodyColliderVolume volume, FixedQ4816 margin, in FixedColliderCandidates candidates,
        Span<FixedSurfaceContact> destination, in FixedColliderCandidates dynamicCandidates, TDynamicFilter dynamicFilter)
        where TDynamicFilter : struct, IColliderGroupFilter {
        ArgumentNullException.ThrowIfNull(argument: colliders);
        ArgumentNullException.ThrowIfNull(argument: dynamicColliders);

        var bounds = FixedColliderBounds.WorldBounds(orientation: in orientation, position: position, volume: in volume);
        var reach = (margin + ContactSkin);
        var grown = bounds.Grow(margin: reach);
        var written = Collect(colliderSet: colliders, candidates: in candidates, destination: destination,
            filter: default(KeepsEveryGroup), grown: in grown, reach: reach, orientation: in orientation, position: position,
            source: FixedSurfaceColliderSource.Static, volume: in volume, written: 0);

        return (written < 0) ? written : Collect(colliderSet: dynamicColliders, candidates: in dynamicCandidates, destination: destination,
            filter: dynamicFilter, grown: in grown, reach: reach, orientation: in orientation, position: position,
            source: FixedSurfaceColliderSource.Dynamic, volume: in volume, written: written);
    }
    /// <summary>Builds the diagnostic support witness of the deepest walkable surface among those
    /// <see cref="CollectContacts"/> wrote: its collider, its normal and its depth into the skin. Nothing is queried.</summary>
    /// <param name="colliders">The static colliders the surfaces were collected from.</param>
    /// <param name="dynamicColliders">The per-tick colliders the surfaces were collected from.</param>
    /// <param name="contacts">The collected surfaces.</param>
    /// <param name="position">The body's world position at collection.</param>
    /// <param name="orientation">The body's world orientation.</param>
    /// <param name="volume">The body-local convex volume.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <returns>The witness, or <see langword="null"/> when no surface lies within <see cref="GroundedThreshold"/> of
    /// <paramref name="up"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="colliders"/> or <paramref name="dynamicColliders"/> is
    /// <see langword="null"/>.</exception>
    public ContactSupportWitness? SupportWitness(FixedStaticColliderSet colliders, FixedStaticColliderSet dynamicColliders,
        ReadOnlySpan<FixedSurfaceContact> contacts, FixedVector3 position, in FixedQuaternion orientation, in FixedBodyColliderVolume volume,
        in FixedVector3 up) {
        ArgumentNullException.ThrowIfNull(argument: colliders);
        ArgumentNullException.ThrowIfNull(argument: dynamicColliders);

        var deepest = -1;

        for (var index = 0; (index < contacts.Length); index++) {
            var alignment = FixedVector3.Dot(left: contacts[index].Normal, right: up);

            if (
                (alignment > FixedQ4816.Zero) &&
                (alignment >= GroundedThreshold) &&
                ((deepest < 0) || (contacts[index].Separation < contacts[deepest].Separation))
            ) {
                deepest = index;
            }
        }

        if (deepest < 0) {
            return null;
        }

        var contact = contacts[deepest];
        var set = ((contact.Source == FixedSurfaceColliderSource.Static) ? colliders : dynamicColliders);
        var collider = set.ColliderAt(index: contact.ColliderIndex);

        // A field collider's surface here may be one exact piece's (CollectContacts measured it there): the surface lies
        // within the separation past the skin of the volume, the region the witness narrows, so it names that piece.
        if (collider.Kind == FixedStaticColliderKind.Field) {
            var bounds = FixedColliderBounds.WorldBounds(orientation: in orientation, position: position, volume: in volume);

            if (collider.Narrow(collider: out var piece, reach: (contact.Separation + ContactSkin), region: in bounds) == FixedFieldRegion.Base) {
                collider = piece;
            }
        }

        return new ContactSupportWitness(Collider: collider, ColliderIndex: contact.ColliderIndex,
            Orientation: orientation, Position: position, Push: new FixedContactPush(Normal: contact.Normal, Penetration: -contact.Separation),
            Source: contact.Source, Volume: volume) {
            BodyPoint = (position + FixedRigidWitness.Anchor(volume, FixedVector3.Zero, orientation, -contact.Normal)),
            Skin = ContactSkin,
            Up = up,
            WalkableThreshold = GroundedThreshold,
        };
    }
    private int Collect<TFilter>(FixedStaticColliderSet colliderSet, in FixedColliderCandidates candidates,
        TFilter filter, FixedSurfaceColliderSource source, FixedVector3 position, in FixedQuaternion orientation,
        in FixedBodyColliderVolume volume, in FixedAabb grown, FixedQ4816 reach, Span<FixedSurfaceContact> destination, int written)
        where TFilter : struct, IColliderGroupFilter {
        var count = colliderSet.Count;
        var hasOverrides = colliderSet.HasOverrides;
        var colliders = (hasOverrides ? default : colliderSet.Colliders);
        var boxes = (hasOverrides ? default : colliderSet.Boxes);
        var frames = (hasOverrides ? default : colliderSet.Frames);
        var indexed = (candidates.IsActive && candidates.Contains(box: in grown));
        var next = 0;
        var center = grown.Center;
        var extent = grown.Extent;

        if (indexed || (typeof(TFilter) == typeof(KeepsEveryGroup))) {
            for (var index = 0; ((index < count) && (written < destination.Length)); index++) {
                if (indexed) {
                    while ((next < candidates.Indices.Length) && (candidates.Indices[next] < index)) { next++; }
                    if (next == candidates.Indices.Length) { break; }
                    index = candidates.Indices[next];
                }
                ref readonly var box = ref (hasOverrides ? ref colliderSet.BoxAt(index: index) : ref boxes[index]);
                ref readonly var frame = ref (hasOverrides ? ref colliderSet.FrameAt(index: index) : ref frames[index]);
                ref readonly var collider = ref (hasOverrides ? ref colliderSet.ColliderAt(index: index) : ref colliders[index]);
                if (!CollectCollider(box: in box, colliderEntry: in collider, destination: destination, frame: in frame,
                    grown: in grown, index: index, center: in center, extent: in extent, orientation: in orientation,
                    position: position, reach: reach, source: source, volume: in volume, written: ref written)) {
                    return -1;
                }
            }
            return written;
        }

        for (var group = 0; ((group < colliderSet.GroupCount) && (written < destination.Length)); group++) {
            if (!filter.Keeps(key: colliderSet.GroupKey(group: group))) { continue; }
            var end = colliderSet.GroupEnd(group: group);

            for (var index = colliderSet.GroupStart(group: group); ((index < end) && (written < destination.Length)); index++) {
                ref readonly var box = ref (hasOverrides ? ref colliderSet.BoxAt(index: index) : ref boxes[index]);
                ref readonly var frame = ref (hasOverrides ? ref colliderSet.FrameAt(index: index) : ref frames[index]);
                ref readonly var collider = ref (hasOverrides ? ref colliderSet.ColliderAt(index: index) : ref colliders[index]);
                if (!CollectCollider(box: in box, colliderEntry: in collider, destination: destination, frame: in frame,
                    grown: in grown, index: index, center: in center, extent: in extent, orientation: in orientation,
                    position: position, reach: reach, source: source, volume: in volume, written: ref written)) {
                    return -1;
                }
            }
        }
        return written;
    }

    private bool CollectCollider(in FixedStaticCollider colliderEntry, in FixedAabb box,
        in FixedColliderFrame frame, int index, in FixedAabb grown, in FixedVector3 center, in FixedVector3 extent,
        FixedSurfaceColliderSource source, FixedVector3 position, in FixedQuaternion orientation, in FixedBodyColliderVolume volume,
        FixedQ4816 reach, Span<FixedSurfaceContact> destination, ref int written) {
        if (!box.Intersects(other: in grown)) {
            return true;
        }
        if (frame.IsOriented && frame.Separates(bodyExtent: in extent, offset: (center - box.Center), skin: FixedQ4816.Zero)) {
            return true;
        }
        var collider = colliderEntry;

        if (collider.Kind == FixedStaticColliderKind.Field) {
            switch (collider.NarrowQuery(collider: out var narrowed, reach: FixedQ4816.Zero, region: in grown)) {
                case FixedFieldRegion.Empty: {
                        return true;
                    }
                case FixedFieldRegion.Base: {
                        collider = narrowed;
                        break;
                    }
            }
        }

        // A field collider the region still meets answers by its certified solve, at the same reach an analytic one
        // is asked at; one the solve leaves unproved answers nothing per surface, so the whole query declines.
        var pushes = collider.TryGetPush(
            orientation: in orientation,
            position: position,
            push: out var push,
            skin: reach,
            uncertain: out var uncertain,
            volume: in volume
        );

        if (uncertain) {
            return false;
        }

        FixedStaticContactWork.Process.CountQuery(pushed: pushes);
        if (pushes) {
            destination[written++] = new FixedSurfaceContact(
                ColliderIndex: index,
                Normal: push.Normal,
                Separation: ((reach - push.Penetration) - ContactSkin),
                Source: source
            );
        }
        return true;
    }
    /// <summary>Gets how far past a body's bounds the solve asks a surface: the contact skin plus the resting band
    /// (<see cref="FixedContactPushMath.RestingBand"/>), so ground a body rests on at its skin still holds it. A cull
    /// ahead of the solve keeps every collider within this reach.</summary>
    public FixedQ4816 ContactReach => (ContactSkin + FixedContactPushMath.RestingBand);

    private bool Sweep<TFilter>(
        FixedStaticColliderSet colliderSet,
        in FixedColliderCandidates candidates,
        TFilter filter,
        FixedSurfaceColliderSource source,
        ref ContactSupportWitness? support,
        ref FixedVector3 position,
        ref FixedVector3 velocity,
        in FixedQuaternion orientation,
        in FixedBodyColliderVolume volume,
        in FixedVector3 movement,
        in FixedVector3 previousPosition,
        in FixedVector3 up,
        ref bool grounded,
        ref FixedVector3 lastNormal,
        ref FixedVector3 groundNormal,
        ref FixedQ4816 requiredStepHeight,
        ref ContactUncertainty uncertain,
        ref FixedQ4816 deepest,
        int volumeIndex
    ) where TFilter : struct, IColliderGroupFilter {
        var count = colliderSet.Count;
        var hasOverrides = colliderSet.HasOverrides;
        var colliders = (hasOverrides ? default : colliderSet.Colliders);
        var boxes = (hasOverrides ? default : colliderSet.Boxes);
        var frames = (hasOverrides ? default : colliderSet.Frames);
        var pushed = false;
        var culls = (hasOverrides || (boxes.Length == count));
        var bounds = (culls ? FixedColliderBounds.WorldBounds(orientation: in orientation, position: position, volume: in volume) : default);
        // Every surface is asked at the skin plus the resting band, so ground the body rests on at its skin still holds it
        // (FixedContactPushMath.Classify).
        var skin = ContactReach;
        var reach = bounds.Grow(margin: skin);

        var indexed = (culls && candidates.IsActive && candidates.Contains(box: in bounds));
        var next = 0;

        if (indexed || (typeof(TFilter) == typeof(KeepsEveryGroup))) {
            var resumeAfter = -1;

            for (var index = 0; (index < count); index++) {
                if (indexed) {
                    while ((next < candidates.Indices.Length) && (candidates.Indices[next] < index)) { next++; }
                    if (next == candidates.Indices.Length) { break; }
                    index = candidates.Indices[next];
                }
                ref readonly var box = ref (hasOverrides ? ref colliderSet.BoxAt(index: index) : ref (culls ? ref boxes[index] : ref UnsafeNullBox()));
                ref readonly var frame = ref (hasOverrides ? ref colliderSet.FrameAt(index: index) : ref (culls ? ref frames[index] : ref UnsafeNullFrame()));
                ref readonly var collider = ref (hasOverrides ? ref colliderSet.ColliderAt(index: index) : ref colliders[index]);
                if (SweepCollider(index: index, colliderEntry: in collider, box: in box, frame: in frame, candidates: in candidates,
                    culls: culls, skin: skin, source: source, support: ref support, position: ref position, velocity: ref velocity,
                    orientation: in orientation, volume: in volume, movement: in movement, previousPosition: in previousPosition,
                    up: in up, grounded: ref grounded, lastNormal: ref lastNormal, groundNormal: ref groundNormal,
                    requiredStepHeight: ref requiredStepHeight, uncertain: ref uncertain, deepest: ref deepest,
                    volumeIndex: volumeIndex, bounds: ref bounds, reach: ref reach, indexed: ref indexed)) {
                    pushed = true;
                }
                if ((typeof(TFilter) != typeof(KeepsEveryGroup)) && !indexed) {
                    resumeAfter = index;
                    break;
                }
            }
            if ((typeof(TFilter) == typeof(KeepsEveryGroup)) || (resumeAfter < 0)) {
                return pushed;
            }
            for (var group = 0; (group < colliderSet.GroupCount); group++) {
                if (!filter.Keeps(key: colliderSet.GroupKey(group: group))) { continue; }
                var end = colliderSet.GroupEnd(group: group);

                for (var index = Math.Max(val1: colliderSet.GroupStart(group: group), val2: (resumeAfter + 1)); (index < end); index++) {
                    ref readonly var box = ref (hasOverrides ? ref colliderSet.BoxAt(index: index) : ref (culls ? ref boxes[index] : ref UnsafeNullBox()));
                    ref readonly var frame = ref (hasOverrides ? ref colliderSet.FrameAt(index: index) : ref (culls ? ref frames[index] : ref UnsafeNullFrame()));
                    ref readonly var collider = ref (hasOverrides ? ref colliderSet.ColliderAt(index: index) : ref colliders[index]);
                    if (SweepCollider(index: index, colliderEntry: in collider, box: in box, frame: in frame, candidates: in candidates,
                        culls: culls, skin: skin, source: source, support: ref support, position: ref position, velocity: ref velocity,
                        orientation: in orientation, volume: in volume, movement: in movement, previousPosition: in previousPosition,
                        up: in up, grounded: ref grounded, lastNormal: ref lastNormal, groundNormal: ref groundNormal,
                        requiredStepHeight: ref requiredStepHeight, uncertain: ref uncertain, deepest: ref deepest,
                        volumeIndex: volumeIndex, bounds: ref bounds, reach: ref reach, indexed: ref indexed)) {
                        pushed = true;
                    }
                }
            }
            return pushed;
        }

        for (var group = 0; (group < colliderSet.GroupCount); group++) {
            if (!filter.Keeps(key: colliderSet.GroupKey(group: group))) { continue; }
            var end = colliderSet.GroupEnd(group: group);

            for (var index = colliderSet.GroupStart(group: group); (index < end); index++) {
                ref readonly var box = ref (hasOverrides ? ref colliderSet.BoxAt(index: index) : ref (culls ? ref boxes[index] : ref UnsafeNullBox()));
                ref readonly var frame = ref (hasOverrides ? ref colliderSet.FrameAt(index: index) : ref (culls ? ref frames[index] : ref UnsafeNullFrame()));
                ref readonly var collider = ref (hasOverrides ? ref colliderSet.ColliderAt(index: index) : ref colliders[index]);
                if (SweepCollider(index: index, colliderEntry: in collider, box: in box, frame: in frame, candidates: in candidates,
                    culls: culls, skin: skin, source: source, support: ref support, position: ref position, velocity: ref velocity,
                    orientation: in orientation, volume: in volume, movement: in movement, previousPosition: in previousPosition,
                    up: in up, grounded: ref grounded, lastNormal: ref lastNormal, groundNormal: ref groundNormal,
                    requiredStepHeight: ref requiredStepHeight, uncertain: ref uncertain, deepest: ref deepest,
                    volumeIndex: volumeIndex, bounds: ref bounds, reach: ref reach, indexed: ref indexed)) {
                    pushed = true;
                }
            }
        }
        return pushed;
    }

    private static ref readonly FixedAabb UnsafeNullBox() => ref System.Runtime.CompilerServices.Unsafe.NullRef<FixedAabb>();
    private static ref readonly FixedColliderFrame UnsafeNullFrame() => ref System.Runtime.CompilerServices.Unsafe.NullRef<FixedColliderFrame>();

    private bool SweepCollider(
        int index,
        in FixedStaticCollider colliderEntry,
        in FixedAabb box,
        in FixedColliderFrame frame,
        in FixedColliderCandidates candidates,
        bool culls,
        FixedQ4816 skin,
        FixedSurfaceColliderSource source,
        ref ContactSupportWitness? support,
        ref FixedVector3 position,
        ref FixedVector3 velocity,
        in FixedQuaternion orientation,
        in FixedBodyColliderVolume volume,
        in FixedVector3 movement,
        in FixedVector3 previousPosition,
        in FixedVector3 up,
        ref bool grounded,
        ref FixedVector3 lastNormal,
        ref FixedVector3 groundNormal,
        ref FixedQ4816 requiredStepHeight,
        ref ContactUncertainty uncertain,
        ref FixedQ4816 deepest,
        int volumeIndex,
        ref FixedAabb bounds,
        ref FixedAabb reach,
        ref bool indexed
    ) {
        if (culls && !box.Intersects(other: in reach)) {
            return false;
        }
        if (culls && frame.IsOriented && frame.Separates(bodyExtent: bounds.Extent, offset: (bounds.Center - box.Center), skin: skin)) {
            return false;
        }
        // The collider that answered: a field collider's exact piece where it narrowed, whose surface the edge witness
        // and the support witness below then read, as the push did.
        var met = colliderEntry.TryGetAnsweredPush(
            answered: out var collider,
            orientation: in orientation,
            position: position,
            push: out var push,
            skin: skin,
            uncertain: out var unsure,
            volume: in volume
        );

        if (unsure) {
            uncertain = uncertain.With(pair: new ContactUncertainPair(Collider: index, Volume: volumeIndex,
                Span: ((source == FixedSurfaceColliderSource.Static) ? ContactUncertaintySpan.Static : ContactUncertaintySpan.Dynamic)));
        }

        var pushed = false;
        var depth = FixedQ4816.Zero;
        var kind = (met
            ? FixedContactPushMath.Classify(banded: push.Penetration, depth: out depth, groundedThreshold: GroundedThreshold, normal: push.Normal, up: in up)
            : FixedContactPushMath.ContactKind.None);
        var blockClimb = ((kind != FixedContactPushMath.ContactKind.None) && push.IsEdge &&
            (FixedVector3.Dot(left: push.Normal, right: up) > FixedQ4816.Zero) &&
            (FixedVector3.Dot(left: movement.RejectFrom(unitAxis: up), right: push.Normal) < FixedQ4816.Zero));

        // An edge the body approaches laterally is never resting support: only a push past the skin meets it.
        if ((kind == FixedContactPushMath.ContactKind.Rest) && blockClimb) {
            kind = FixedContactPushMath.ContactKind.None;
        }
        FixedStaticContactWork.Process.CountQuery(pushed: (kind == FixedContactPushMath.ContactKind.Push));
        if (kind != FixedContactPushMath.ContactKind.None) {
            var displaces = (kind == FixedContactPushMath.ContactKind.Push);

            push = push with { Penetration = depth };

            if (displaces && blockClimb) {
                var bottom = FixedColliderBounds.MinimumProjection(normal: up, orientation: in orientation,
                    position: previousPosition, volume: in volume);
                var probe = ((position + FixedRigidWitness.Anchor(volume, FixedVector3.Zero, orientation, -push.Normal)) +
                    (push.Normal * (push.Penetration - ContactSkin)));

                // An edge that rises no more than the contact skin above the ground the body walks is support, not
                // a new riser: a fillet at the pre-move foot, or a crease where a slope eases off, whose edge lies on
                // the plane the body is climbing (GroundRise), though it stands above the foot. A surface that offers
                // no witness keeps the climb blocked and asks no step height.
                var witnessed = FixedSurfaceQuery.TryNearestOnCollider(collider: in collider, normal: out var normal, point: out var witness, probe: probe);

                if (witnessed) {
                    blockClimb = (((FixedVector3.Dot(left: witness, right: up) - bottom) -
                        GroundRise(movement: in movement, offset: (witness - previousPosition), up: in up)) > ContactSkin);
                }
                if (blockClimb && witnessed) {
                    requiredStepHeight = FixedQ4816.Max(x: requiredStepHeight, y: ((EdgeTop(collider: in collider, normal: in normal,
                        up: in up, witness: in witness) + ContactSkin) - bottom));
                }
            }
            // Ground the body rests on grounds it and clamps its approach, and moves nothing.
            ApplyPush(
                blockClimb: (displaces && blockClimb),
                groundNormal: ref groundNormal,
                grounded: ref grounded,
                lastNormal: ref lastNormal,
                position: ref position,
                push: (displaces ? push : (push with { Penetration = FixedQ4816.Zero })),
                up: in up,
                velocity: ref velocity
            );
            if (displaces) {
                pushed = true;
                deepest = FixedQ4816.Max(x: deepest, y: push.Penetration);
                if (culls) {
                    bounds = FixedColliderBounds.WorldBounds(orientation: in orientation, position: position, volume: in volume);
                    reach = bounds.Grow(margin: skin);
                    indexed &= candidates.Contains(box: in bounds);
                }
            }
        }

        // Walkable ground the body met is its support, by the verdict its push took: an edge the body climbs into is
        // an obstruction a step-up clears, never support. Where it met none, an edge under the body that it is not
        // walking into is, however steeply the round of its collider meets it and though the solve neither grounds
        // nor pushes the body on it: a flat foot stands on it (FixedStepUp.TryFoot).
        if (met) {
            var alignment = FixedVector3.Dot(left: push.Normal, right: up);
            var walkable = ((kind != FixedContactPushMath.ContactKind.None) && !blockClimb && (alignment > FixedQ4816.Zero) && (alignment >= GroundedThreshold));
            var under = (!walkable && push.IsEdge && (alignment > FixedQ4816.Zero) && !blockClimb &&
                (FixedVector3.Dot(left: movement.RejectFrom(unitAxis: up), right: push.Normal) >= FixedQ4816.Zero) &&
                (support is not { Walkable: true }));

            if (walkable || under) {
                support = new ContactSupportWitness(Collider: collider, ColliderIndex: index, Orientation: orientation,
                    Position: position, Push: (push with { Penetration = depth }), Source: source, Volume: volume) {
                    BodyPoint = (position + FixedRigidWitness.Anchor(volume, FixedVector3.Zero, orientation, -push.Normal)),
                    Skin = ContactSkin,
                    Up = up,
                    WalkableThreshold = GroundedThreshold,
                };
            }
        }

        return pushed;
    }

    /// <summary>Resolves a body's position and velocity out of the static set and the per-tick colliders.</summary>
    /// <param name="colliders">The colliders compiled once, with the bounds the solve culls by.</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick, with the bounds the solve culls by.</param>
    /// <param name="position">The body's foot point (in/out).</param>
    /// <param name="velocity">The body's velocity (in/out): the component driving into any resolved surface is removed.</param>
    /// <param name="orientation">The body's local-to-world orientation.</param>
    /// <param name="volumes">The body's compiled convex volumes.</param>
    /// <param name="up">The body's up axis, which the grounded test measures a contact normal's alignment against.</param>
    /// <param name="candidates">The colliders of <paramref name="colliders"/> reachable from a region around the body,
    /// or the default value to visit every collider.</param>
    /// <param name="dynamicCandidates">The colliders of <paramref name="dynamicColliders"/> reachable from the same
    /// region, or the default value to visit every one.</param>
    /// <returns>The grounded verdict, the surface it grounded on, and the last resolved non-walkable contact normal.</returns>
    public ContactResolution Resolve(
        FixedStaticColliderSet colliders,
        FixedStaticColliderSet dynamicColliders,
        ref FixedVector3 position,
        ref FixedVector3 velocity,
        in FixedQuaternion orientation,
        ReadOnlySpan<FixedBodyColliderVolume> volumes,
        in FixedVector3 up,
        FixedColliderCandidates candidates = default,
        FixedColliderCandidates dynamicCandidates = default
    ) => ResolveSweep(candidates: candidates, dynamicCandidates: dynamicCandidates, colliders: colliders,
        dynamicColliders: dynamicColliders, dynamicFilter: default(KeepsEveryGroup), orientation: in orientation,
        position: ref position, previousPosition: position, up: in up, velocity: ref velocity, volumes: volumes);
    /// <summary>Resolves a body's position and velocity out of the static set and the kept groups of the per-tick colliders.</summary>
    public ContactResolution Resolve<TDynamicFilter>(
        FixedStaticColliderSet colliders,
        FixedStaticColliderSet dynamicColliders,
        ref FixedVector3 position,
        ref FixedVector3 velocity,
        in FixedQuaternion orientation,
        ReadOnlySpan<FixedBodyColliderVolume> volumes,
        in FixedVector3 up,
        FixedColliderCandidates candidates,
        FixedColliderCandidates dynamicCandidates,
        TDynamicFilter dynamicFilter
    ) where TDynamicFilter : struct, IColliderGroupFilter =>
        ResolveSweep(candidates: candidates, dynamicCandidates: dynamicCandidates, colliders: colliders,
            dynamicColliders: dynamicColliders, dynamicFilter: dynamicFilter, orientation: in orientation,
            position: ref position, previousPosition: position, up: in up, velocity: ref velocity, volumes: volumes);
    /// <summary>Sweeps a move in slices bounded by the moving volumes' support radii, then resolves each endpoint.
    /// Keeps lateral edge approach separate from vertical support. An edge above the
    /// pre-move foot met laterally is a wall; a vertical landing still uses its measured surface normal.</summary>
    /// <param name="colliders">The static colliders, with the bounds the solve culls by; skipping a collider those
    /// bounds rule out never changes the result.</param>
    /// <param name="dynamicColliders">The per-tick colliders, with the bounds the solve culls by.</param>
    /// <param name="previousPosition">The foot point before the move.</param>
    /// <param name="position">The target and resolved foot point.</param>
    /// <param name="velocity">The velocity to resolve.</param>
    /// <param name="orientation">The body orientation.</param>
    /// <param name="volumes">The body volumes.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="candidates">The colliders of <paramref name="colliders"/> reachable from a region around the move,
    /// or the default value to visit every collider.</param>
    /// <param name="dynamicCandidates">The colliders of <paramref name="dynamicColliders"/> reachable from the same
    /// region, or the default value to visit every one.</param>
    /// <returns>The support and obstruction witnesses.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="colliders"/> or <paramref name="dynamicColliders"/> is
    /// <see langword="null"/>.</exception>
    public ContactResolution ResolveSweep(FixedStaticColliderSet colliders, FixedStaticColliderSet dynamicColliders,
        in FixedVector3 previousPosition, ref FixedVector3 position, ref FixedVector3 velocity, in FixedQuaternion orientation,
        ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, FixedColliderCandidates candidates = default,
        FixedColliderCandidates dynamicCandidates = default) =>
        ResolveSweep(candidates: candidates, colliders: colliders, dynamicCandidates: dynamicCandidates, dynamicColliders: dynamicColliders,
            dynamicFilter: default(KeepsEveryGroup), orientation: in orientation, position: ref position, previousPosition: in previousPosition,
            up: in up, velocity: ref velocity, volumes: volumes);
    /// <summary>Sweeps a move against <paramref name="colliders"/> and the kept groups of <paramref name="dynamicColliders"/>.</summary>
    public ContactResolution ResolveSweep<TDynamicFilter>(FixedStaticColliderSet colliders, FixedStaticColliderSet dynamicColliders,
        in FixedVector3 previousPosition, ref FixedVector3 position, ref FixedVector3 velocity, in FixedQuaternion orientation,
        ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, FixedColliderCandidates candidates,
        FixedColliderCandidates dynamicCandidates, TDynamicFilter dynamicFilter)
        where TDynamicFilter : struct, IColliderGroupFilter {
        ArgumentNullException.ThrowIfNull(argument: colliders);
        ArgumentNullException.ThrowIfNull(argument: dynamicColliders);
        FixedStaticContactWork.Process.CountResolve();
        if (!FixedVector3.TrySubtract(difference: out var movement, left: position, right: previousPosition)) {
            position = previousPosition;
            return new ContactResolution(Grounded: false, ObstructionNormal: default, Refusal: ContactRefusal.UnrepresentableSweep);
        }
        if ((volumes.IsEmpty) || ((colliders.Count == 0) && (dynamicColliders.Count == 0))) {
            return ResolveEndpoint(candidates: candidates, dynamicCandidates: dynamicCandidates, colliders: colliders, dynamicColliders: dynamicColliders, dynamicFilter: dynamicFilter, orientation: orientation, position: ref position, previousPosition: previousPosition, sliceStart: previousPosition, up: up, velocity: ref velocity, volumes: volumes);
        }
        var radius = FixedQ4816.MaxValue;

        foreach (ref readonly var volume in volumes) {
            radius = FixedQ4816.Min(x: radius, y: FixedColliderBounds.MinimumSupportRadius(volume: in volume));
        }
        // Half a body's least support radius is also the field sweep's core radius. L1 bounds the slice's
        // length without a rounded square root. The rate carrier splits all raw displacement exactly.
        var slice = Math.Max(val1: 1L, val2: (radius.Value / 2L));
        var travel = ((Int128.Abs(value: movement.X.Value) + Int128.Abs(value: movement.Y.Value)) + Int128.Abs(value: movement.Z.Value));
        var parts = travel.CeilingDivide(divisor: ((Int128)slice));

        if ((parts <= 1) || !SweptBoundsMeetCollider(candidates: in candidates, dynamicCandidates: in dynamicCandidates, colliders: colliders,
            dynamicColliders: dynamicColliders, dynamicFilter: dynamicFilter, orientation: in orientation, position: in position, previousPosition: in previousPosition, volumes: volumes)) {
            return ResolveEndpoint(candidates: candidates, dynamicCandidates: dynamicCandidates, colliders: colliders, dynamicColliders: dynamicColliders, dynamicFilter: dynamicFilter, orientation: orientation, position: ref position, previousPosition: previousPosition, sliceStart: previousPosition, up: up, velocity: ref velocity, volumes: volumes);
        }
        if (parts > long.MaxValue) {
            position = previousPosition;
            return new ContactResolution(Grounded: false, ObstructionNormal: default, Uncertainty: ContactUncertainty.Unknown);
        }
        var split = new FixedVector3RateAccumulator(ticksPerSecond: ((long)parts));
        var total = ((long)parts);
        var budget = FixedFieldContactSolver.DefaultSweepBoundsQueryBudget;
        var resolved = previousPosition;
        var originalVelocity = velocity;
        var result = default(ContactResolution);
        var obstruction = FixedVector3.Zero;
        var stepHeight = FixedQ4816.Zero;
        var uncertain = default(ContactUncertainty);
        var done = 0L;
        var solved = 0;
        // The colliders every proof below reads are the ones the whole move can reach.
        var wholeMove = SweptBounds(orientation: in orientation, position: in position, previousPosition: in previousPosition, volumes: volumes);
        var indexed = (candidates.IsActive && candidates.Contains(box: in wholeMove));
        var dynamicIndexed = (dynamicCandidates.IsActive && dynamicCandidates.Contains(box: in wholeMove));

        // Conservative advancement by the boxes' own closing speed: a run of slices no collider can reach is crossed
        // in one step, and only the slices that can meet a collider are solved, within the solve budget.
        while ((done < total) && (solved < budget)) {
            var clear = ClearSlices(candidates: in candidates, colliders: colliders, dynamicColliders: dynamicColliders, indexed: indexed,
                dynamicCandidates: in dynamicCandidates, dynamicFilter: dynamicFilter, dynamicIndexed: dynamicIndexed,
                movement: in movement, orientation: in orientation, remaining: (total - done), start: in resolved, total: total, volumes: volumes);
            var advance = ((clear > 0L) ? clear : 1L);
            var increment = split.Integrate(elapsedTicks: ((ulong)advance), ratePerSecond: movement);

            if (!FixedVector3.TryAdd(left: resolved, right: increment, sum: out position)) {
                position = previousPosition;
                velocity = originalVelocity;
                return new ContactResolution(Grounded: false, ObstructionNormal: default, Refusal: ContactRefusal.UnrepresentableSweep);
            }

            done += advance;

            if (clear > 0L) {
                FixedStaticContactWork.Process.CountLeap();
                resolved = position;
                continue;
            }

            result = ResolveEndpoint(candidates: candidates, dynamicCandidates: dynamicCandidates, colliders: colliders, dynamicColliders: dynamicColliders, dynamicFilter: dynamicFilter, orientation: orientation, position: ref position, previousPosition: previousPosition, sliceStart: resolved, up: up, velocity: ref velocity, volumes: volumes);
            resolved = position;
            ++solved;
            if (result.ObstructionNormal != FixedVector3.Zero) { obstruction = result.ObstructionNormal; }
            stepHeight = FixedQ4816.Max(x: stepHeight, y: result.RequiredStepHeight);
            uncertain = uncertain.Union(other: result.Uncertainty);
        }
        // Match field-sweep budget exhaustion: keep only the proved prefix and report it as unproved,
        // without turning a work limit into a physical obstruction or integrating the unvisited suffix.
        return result with { ObstructionNormal = obstruction, RequiredStepHeight = stepHeight,
            Uncertainty = ((done < total) ? uncertain.Union(other: ContactUncertainty.Unknown) : uncertain) };
    }

    // The fraction of the move a body stays beyond margin from one collider: the boxes' closing-speed bound
    // (FixedAabb.ClearFraction) for a finite collider, and the exact plane distance and closing speed for a half-space,
    // whose bounds are everywhere. Any other collider without bounds (an unbounded field) proves nothing.
    private static FixedQ4816 ClearFractionOf(in FixedAabb body, in FixedAabb box, in FixedStaticCollider collider, FixedQ4816 margin, in FixedVector3 movement,
        in FixedQuaternion orientation, in FixedVector3 start, ReadOnlySpan<FixedBodyColliderVolume> volumes) {
        if (!box.IsEverywhere) {
            return FixedAabb.ClearFraction(displacement: movement, margin: margin, moving: in body, target: in box);
        }

        if (collider.Kind != FixedStaticColliderKind.HalfSpace) {
            return FixedQ4816.Zero;
        }

        // Every volume's lowest point along the normal, over the plane: the least is the body's clearance. Each
        // quantity rounds to a raw, so the proof lowers the clearance by one raw and raises the closing speed by four.
        var clearance = long.MaxValue;

        foreach (ref readonly var volume in volumes) {
            clearance = Math.Min(
                val1: clearance,
                val2: (FixedColliderBounds.MinimumProjection(position: start, orientation: in orientation, volume: in volume, normal: collider.Extent) -
                    FixedVector3.Dot(left: collider.Center, right: collider.Extent)).Value
            );
        }

        var room = (((Int128)clearance) - margin.Value - 1L);

        if (room <= Int128.Zero) {
            return FixedQ4816.Zero;
        }

        var closing = (-((Int128)FixedVector3.Dot(left: movement, right: collider.Extent).Value));

        if (closing <= Int128.Zero) {
            return FixedQ4816.One;
        }

        return FixedQ4816.FromRawBits(value: ((long)Int128.Min(x: ((room << FixedQ4816.FractionBitCount) / (closing + 4L)), y: FixedQ4816.One.Value)));
    }

    // The most slices, at most remaining, that a body standing at start crosses with no collider within contact reach of
    // it: the least over every collider of the fraction ClearFractionOf proves, taken over the whole move and floored to
    // whole slices. Zero when any collider is within reach already or cannot be bounded, or a set carries no bounds.
    private long ClearSlices<TDynamicFilter>(FixedStaticColliderSet colliders, FixedStaticColliderSet dynamicColliders, in FixedColliderCandidates candidates, bool indexed,
        in FixedColliderCandidates dynamicCandidates, TDynamicFilter dynamicFilter, bool dynamicIndexed, in FixedVector3 start, in FixedVector3 movement, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, long remaining, long total)
        where TDynamicFilter : struct, IColliderGroupFilter {
        var staticHasOverrides = colliders.HasOverrides;
        var dynamicHasOverrides = dynamicColliders.HasOverrides;
        if ((!staticHasOverrides && (colliders.Boxes.Length != colliders.Colliders.Length)) ||
            (!dynamicHasOverrides && (dynamicColliders.Boxes.Length != dynamicColliders.Colliders.Length))) {
            return 0L;
        }

        var body = FixedAabb.Empty;

        foreach (ref readonly var volume in volumes) {
            body = body.Enclose(other: FixedColliderBounds.WorldBounds(orientation: in orientation, position: start, volume: in volume));
        }

        var margin = ContactReach;
        var least = FixedQ4816.One;

        if (indexed) {
            foreach (var index in candidates.Indices) {
                least = FixedQ4816.Min(x: least, y: ClearFractionOf(body: in body, box: in colliders.BoxAt(index: index), collider: in colliders.ColliderAt(index: index), margin: margin,
                    movement: in movement, orientation: in orientation, start: in start, volumes: volumes));

                if (least.Value <= 0L) {
                    return 0L;
                }
            }
        } else if (!staticHasOverrides) {
            var staticBoxes = colliders.Boxes;
            var staticColliders = colliders.Colliders;
            for (var index = 0; (index < staticColliders.Length); index++) {
                least = FixedQ4816.Min(x: least, y: ClearFractionOf(body: in body, box: in staticBoxes[index], collider: in staticColliders[index], margin: margin,
                    movement: in movement, orientation: in orientation, start: in start, volumes: volumes));

                if (least.Value <= 0L) {
                    return 0L;
                }
            }
        } else {
            for (var index = 0; (index < colliders.Count); index++) {
                least = FixedQ4816.Min(x: least, y: ClearFractionOf(body: in body, box: in colliders.BoxAt(index: index), collider: in colliders.ColliderAt(index: index), margin: margin,
                    movement: in movement, orientation: in orientation, start: in start, volumes: volumes));

                if (least.Value <= 0L) {
                    return 0L;
                }
            }
        }

        if (dynamicIndexed) {
            foreach (var index in dynamicCandidates.Indices) {
                least = FixedQ4816.Min(x: least, y: ClearFractionOf(body: in body, box: in dynamicColliders.BoxAt(index: index), collider: in dynamicColliders.ColliderAt(index: index), margin: margin,
                    movement: in movement, orientation: in orientation, start: in start, volumes: volumes));

                if (least.Value <= 0L) {
                    return 0L;
                }
            }
        } else if (typeof(TDynamicFilter) == typeof(KeepsEveryGroup)) {
            if (!dynamicHasOverrides) {
                var dynBoxes = dynamicColliders.Boxes;
                var dynColliders = dynamicColliders.Colliders;
                for (var index = 0; (index < dynColliders.Length); index++) {
                    least = FixedQ4816.Min(x: least, y: ClearFractionOf(body: in body, box: in dynBoxes[index], collider: in dynColliders[index], margin: margin,
                        movement: in movement, orientation: in orientation, start: in start, volumes: volumes));

                    if (least.Value <= 0L) {
                        return 0L;
                    }
                }
            } else {
                for (var index = 0; (index < dynamicColliders.Count); index++) {
                    least = FixedQ4816.Min(x: least, y: ClearFractionOf(body: in body, box: in dynamicColliders.BoxAt(index: index), collider: in dynamicColliders.ColliderAt(index: index), margin: margin,
                        movement: in movement, orientation: in orientation, start: in start, volumes: volumes));

                    if (least.Value <= 0L) {
                        return 0L;
                    }
                }
            }
        } else {
            for (var group = 0; (group < dynamicColliders.GroupCount); group++) {
                if (!dynamicFilter.Keeps(key: dynamicColliders.GroupKey(group: group))) { continue; }
                var end = dynamicColliders.GroupEnd(group: group);

                for (var index = dynamicColliders.GroupStart(group: group); (index < end); index++) {
                    least = FixedQ4816.Min(x: least, y: ClearFractionOf(body: in body, box: in dynamicColliders.BoxAt(index: index), collider: in dynamicColliders.ColliderAt(index: index), margin: margin,
                        movement: in movement, orientation: in orientation, start: in start, volumes: volumes));

                    if (least.Value <= 0L) {
                        return 0L;
                    }
                }
            }
        }

        // floor(least · total) in Int128: the fraction is a Q16 raw and the slice count may be large.
        var slices = ((((Int128)least.Value) * total) >> FixedQ4816.FractionBitCount);

        return ((long)Int128.Min(x: slices, y: remaining));
    }

    /// <summary>Finds the support distance below a body (<see cref="IContactField.TrySupportDistance"/>) over the static
    /// set and the per-tick colliders: the least of each collider's own support distance
    /// (<see cref="FixedSupportDistance.TryDescend"/>), visiting only the colliders whose bounds come within the skin of
    /// the box every pose of the descent lies in.</summary>
    /// <param name="colliders">The static colliders, with the bounds the query culls by.</param>
    /// <param name="dynamicColliders">The per-tick colliders, with the bounds the query culls by.</param>
    /// <param name="position">The foot point the descent starts from.</param>
    /// <param name="orientation">The body orientation.</param>
    /// <param name="volumes">The body volumes.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="reach">The greatest descent searched, in metres.</param>
    /// <param name="descent">The least descent, in metres, at which the body first comes within the skin of a collider.</param>
    /// <param name="candidates">The colliders of <paramref name="colliders"/> reachable from a region around the descent,
    /// or the default value to visit every collider.</param>
    /// <param name="dynamicCandidates">The colliders of <paramref name="dynamicColliders"/> reachable from the same
    /// region, or the default value to visit every one.</param>
    /// <returns><see langword="true"/> when a collider is met within the reach; <see langword="false"/> as well for a
    /// non-positive reach or a descent outside the Q48.16 carrier.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="colliders"/> or <paramref name="dynamicColliders"/> is
    /// <see langword="null"/>.</exception>
    public bool TrySupportDistance(FixedStaticColliderSet colliders, FixedStaticColliderSet dynamicColliders, in FixedVector3 position,
        in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, FixedQ4816 reach,
        out FixedQ4816 descent, FixedColliderCandidates candidates = default, FixedColliderCandidates dynamicCandidates = default) =>
        TrySupportDistance(candidates: candidates, colliders: colliders, descent: out descent, dynamicCandidates: dynamicCandidates,
            dynamicColliders: dynamicColliders, dynamicFilter: default(KeepsEveryGroup), orientation: in orientation,
            position: in position, reach: reach, up: in up, volumes: volumes);
    /// <summary>Finds the support distance below a body over <paramref name="colliders"/> and the kept groups of
    /// <paramref name="dynamicColliders"/>.</summary>
    public bool TrySupportDistance<TDynamicFilter>(FixedStaticColliderSet colliders, FixedStaticColliderSet dynamicColliders, in FixedVector3 position,
        in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, FixedQ4816 reach,
        out FixedQ4816 descent, FixedColliderCandidates candidates, FixedColliderCandidates dynamicCandidates, TDynamicFilter dynamicFilter)
        where TDynamicFilter : struct, IColliderGroupFilter {
        ArgumentNullException.ThrowIfNull(argument: colliders);
        ArgumentNullException.ThrowIfNull(argument: dynamicColliders);
        FixedStaticContactWork.Process.CountSupportDistance();
        descent = FixedQ4816.Zero;
        if ((reach <= FixedQ4816.Zero) || !FixedVector3.TrySubtract(difference: out var lowest, left: position, right: (up * reach))) {
            return false;
        }
        var met = false;
        var nearest = reach;
        var swept = SweptBounds(orientation: in orientation, position: in lowest, previousPosition: in position, volumes: volumes);
        // The field work the descent spends, read off this thread's own shard, which no other thread writes.
        var shard = FixedStaticContactWork.Process.ThreadShard;
        var (queries, samples, bounds) = (shard.Read(kind: FixedStaticContactWork.FieldQueries), shard.Read(kind: FixedStaticContactWork.FieldSamples),
            shard.Read(kind: FixedStaticContactWork.FieldBounds));

        foreach (ref readonly var volume in volumes) {
            Descend(colliderSet: colliders, candidates: in candidates, filter: default(KeepsEveryGroup), swept: in swept,
                met: ref met, nearest: ref nearest, orientation: in orientation, position: in position, up: in up, volume: in volume);
            Descend(colliderSet: dynamicColliders, candidates: in dynamicCandidates, filter: dynamicFilter, swept: in swept,
                met: ref met, nearest: ref nearest, orientation: in orientation, position: in position, up: in up, volume: in volume);
        }
        FixedStaticContactWork.Process.CountSupportField(queries: (shard.Read(kind: FixedStaticContactWork.FieldQueries) - queries),
            samples: (shard.Read(kind: FixedStaticContactWork.FieldSamples) - samples), bounds: (shard.Read(kind: FixedStaticContactWork.FieldBounds) - bounds));
        descent = (met ? nearest : FixedQ4816.Zero);
        return met;
    }
    // Lowers the nearest support distance found by every collider of one span the descent's box can reach. Each collider
    // searches only as far as the nearest found so far, since a support met past it cannot lower it.
    private void Descend<TFilter>(FixedStaticColliderSet colliderSet, in FixedColliderCandidates candidates, TFilter filter,
        in FixedAabb swept, in FixedVector3 position, in FixedQuaternion orientation, in FixedBodyColliderVolume volume,
        in FixedVector3 up, ref FixedQ4816 nearest, ref bool met) where TFilter : struct, IColliderGroupFilter {
        var count = colliderSet.Count;
        var hasOverrides = colliderSet.HasOverrides;
        var colliders = (hasOverrides ? default : colliderSet.Colliders);
        var boxes = (hasOverrides ? default : colliderSet.Boxes);
        var frames = (hasOverrides ? default : colliderSet.Frames);
        var culls = (hasOverrides || (boxes.Length == count));
        var indexed = (culls && candidates.IsActive && candidates.Contains(box: in swept));
        var next = 0;
        var reach = swept.Grow(margin: ContactSkin);
        var center = swept.Center;
        var extent = swept.Extent;

        if (indexed || (typeof(TFilter) == typeof(KeepsEveryGroup))) {
            for (var index = 0; (index < count); index++) {
                if (indexed) {
                    while ((next < candidates.Indices.Length) && (candidates.Indices[next] < index)) { next++; }
                    if (next == candidates.Indices.Length) { break; }
                    index = candidates.Indices[next];
                }
                ref readonly var box = ref (hasOverrides ? ref colliderSet.BoxAt(index: index) : ref (culls ? ref boxes[index] : ref UnsafeNullBox()));
                ref readonly var frame = ref (hasOverrides ? ref colliderSet.FrameAt(index: index) : ref (culls ? ref frames[index] : ref UnsafeNullFrame()));
                ref readonly var collider = ref (hasOverrides ? ref colliderSet.ColliderAt(index: index) : ref colliders[index]);
                DescendCollider(colliderEntry: in collider, box: in box, frame: in frame, culls: culls, reach: in reach,
                    center: in center, extent: in extent, position: in position, orientation: in orientation, volume: in volume,
                    up: in up, nearest: ref nearest, met: ref met);
            }
            return;
        }

        for (var group = 0; (group < colliderSet.GroupCount); group++) {
            if (!filter.Keeps(key: colliderSet.GroupKey(group: group))) { continue; }
            var end = colliderSet.GroupEnd(group: group);

            for (var index = colliderSet.GroupStart(group: group); (index < end); index++) {
                ref readonly var box = ref (hasOverrides ? ref colliderSet.BoxAt(index: index) : ref (culls ? ref boxes[index] : ref UnsafeNullBox()));
                ref readonly var frame = ref (hasOverrides ? ref colliderSet.FrameAt(index: index) : ref (culls ? ref frames[index] : ref UnsafeNullFrame()));
                ref readonly var collider = ref (hasOverrides ? ref colliderSet.ColliderAt(index: index) : ref colliders[index]);
                DescendCollider(colliderEntry: in collider, box: in box, frame: in frame, culls: culls, reach: in reach,
                    center: in center, extent: in extent, position: in position, orientation: in orientation, volume: in volume,
                    up: in up, nearest: ref nearest, met: ref met);
            }
        }
    }

    private void DescendCollider(in FixedStaticCollider colliderEntry, in FixedAabb box,
        in FixedColliderFrame frame, bool culls, in FixedAabb reach, in FixedVector3 center, in FixedVector3 extent,
        in FixedVector3 position, in FixedQuaternion orientation, in FixedBodyColliderVolume volume, in FixedVector3 up,
        ref FixedQ4816 nearest, ref bool met) {
        if (culls && (!box.Intersects(other: in reach) ||
            (frame.IsOriented && frame.Separates(bodyExtent: in extent, offset: (center - box.Center), skin: ContactSkin)))) {
            return;
        }
        if (FixedSupportDistance.TryDescend(collider: in colliderEntry, descent: out var descent, orientation: in orientation,
            position: position, reach: nearest, skin: ContactSkin, up: in up, volume: in volume) && (!met || (descent < nearest))) {
            nearest = descent;
            met = true;
        }
    }

    // Every intermediate pose of a straight move lies inside the box spanning its start and end bounds. A collider
    // whose bounds miss that box, grown by the skin, pushes no slice, so slicing is spent only where a push can happen.
    // A collider without bounds (a half-space) may meet any move.
    private bool SweptBoundsMeetCollider<TDynamicFilter>(FixedStaticColliderSet colliders, FixedStaticColliderSet dynamicColliders,
        TDynamicFilter dynamicFilter, in FixedVector3 previousPosition, in FixedVector3 position, in FixedQuaternion orientation,
        ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedColliderCandidates candidates, in FixedColliderCandidates dynamicCandidates)
        where TDynamicFilter : struct, IColliderGroupFilter {
        var swept = SweptBounds(orientation: in orientation, position: in position, previousPosition: in previousPosition, volumes: volumes);
        var reach = swept.Grow(margin: ContactReach);
        var staticHasOverrides = colliders.HasOverrides;

        if (candidates.IsActive && candidates.Contains(box: in swept)) {
            if (!staticHasOverrides) {
                var boxes = colliders.Boxes;
                foreach (var index in candidates.Indices) {
                    if (boxes[index].Intersects(other: in reach)) { return true; }
                }
            } else {
                foreach (var index in candidates.Indices) {
                    if (colliders.BoxAt(index: index).Intersects(other: in reach)) { return true; }
                }
            }
        } else if (!staticHasOverrides) {
            foreach (ref readonly var box in colliders.Boxes) {
                if (box.Intersects(other: in reach)) { return true; }
            }
        } else {
            for (var index = 0; (index < colliders.Count); index++) {
                if (colliders.BoxAt(index: index).Intersects(other: in reach)) { return true; }
            }
        }
        var dynamicHasOverrides = dynamicColliders.HasOverrides;
        if (dynamicCandidates.IsActive && dynamicCandidates.Contains(box: in swept)) {
            if (!dynamicHasOverrides) {
                var dynBoxes = dynamicColliders.Boxes;
                foreach (var index in dynamicCandidates.Indices) {
                    if (dynBoxes[index].Intersects(other: in reach)) { return true; }
                }
            } else {
                foreach (var index in dynamicCandidates.Indices) {
                    if (dynamicColliders.BoxAt(index: index).Intersects(other: in reach)) { return true; }
                }
            }
            return false;
        }
        if (typeof(TDynamicFilter) == typeof(KeepsEveryGroup)) {
            if (!dynamicHasOverrides) {
                foreach (ref readonly var box in dynamicColliders.Boxes) {
                    if (box.Intersects(other: in reach)) { return true; }
                }
            } else {
                for (var index = 0; (index < dynamicColliders.Count); index++) {
                    if (dynamicColliders.BoxAt(index: index).Intersects(other: in reach)) { return true; }
                }
            }
            return false;
        }
        for (var group = 0; (group < dynamicColliders.GroupCount); group++) {
            if (!dynamicFilter.Keeps(key: dynamicColliders.GroupKey(group: group))) { continue; }
            var end = dynamicColliders.GroupEnd(group: group);

            for (var index = dynamicColliders.GroupStart(group: group); (index < end); index++) {
                if (dynamicColliders.BoxAt(index: index).Intersects(other: in reach)) { return true; }
            }
        }
        return false;
    }
    // The world box every volume's bounds lie in at every pose of a straight move: the orientation is fixed, so each
    // volume's bounds only translate, and the box enclosing them at both ends holds every pose between.
    private static FixedAabb SweptBounds(in FixedVector3 previousPosition, in FixedVector3 position,
        in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes) {
        var swept = FixedAabb.Empty;

        foreach (ref readonly var volume in volumes) {
            foreach (var at in (ReadOnlySpan<FixedVector3>)[previousPosition, position]) {
                swept = swept.Enclose(other: FixedColliderBounds.WorldBounds(orientation: in orientation, position: at, volume: in volume));
            }
        }
        return swept;
    }

    // How far the ground a body walks rises along up over an offset from its pre-move foot: the slice's movement follows
    // its ground (a walking step is projected onto its support), so the ground rises at the movement's slope along the
    // movement's heading. Zero for a level or descending move, or one with no planar part.
    private static FixedQ4816 GroundRise(in FixedVector3 movement, in FixedVector3 offset, in FixedVector3 up) {
        var planar = movement.RejectFrom(unitAxis: up);
        var climb = FixedVector3.Dot(left: movement, right: up);

        if ((climb <= FixedQ4816.Zero) || !planar.TryLength(length: out var run) || (run <= FixedQ4816.Zero)) {
            return FixedQ4816.Zero;
        }

        var along = (FixedVector3.Dot(left: offset.RejectFrom(unitAxis: up), right: planar) / run);

        return ((along <= FixedQ4816.Zero) ? FixedQ4816.Zero : ((along * climb) / run));
    }
    // previousPosition is the whole move's start, the pre-move foot every slice's edge test measures from, as
    // FixedStepUp raises from that start; sliceStart begins this slice, whose displacement is the approach direction.
    private ContactResolution ResolveEndpoint<TDynamicFilter>(FixedStaticColliderSet colliders, FixedStaticColliderSet dynamicColliders,
        TDynamicFilter dynamicFilter, in FixedVector3 previousPosition, in FixedVector3 sliceStart, ref FixedVector3 position,
        ref FixedVector3 velocity, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up,
        FixedColliderCandidates candidates, FixedColliderCandidates dynamicCandidates)
        where TDynamicFilter : struct, IColliderGroupFilter {
        var movement = (position - sliceStart);
        var requiredStepHeight = FixedQ4816.Zero;
        var grounded = false;
        ContactSupportWitness? support = null;
        var groundNormal = FixedVector3.Zero;
        var lastNormal = FixedVector3.Zero;
        var iterations = Math.Max(
            val1: 1,
            val2: MaxIterations
        );

        var uncertain = default(ContactUncertainty);
        var residual = FixedQ4816.Zero;

        for (var iteration = 0; (iteration < iterations); iteration++) {
            var pushed = false;

            // Only the last pass, at the pose the body keeps, says whether that pose is proved and how deep it still
            // pushed.
            uncertain = default;
            residual = FixedQ4816.Zero;

            for (var volumeIndex = 0; (volumeIndex < volumes.Length); volumeIndex++) {
                ref readonly var volume = ref volumes[volumeIndex];

                pushed |= Sweep(
                    candidates: in candidates,
                    colliderSet: colliders,
                    filter: default(KeepsEveryGroup),
                    groundNormal: ref groundNormal,
                    grounded: ref grounded,
                    lastNormal: ref lastNormal,
                    movement: in movement,
                    orientation: in orientation,
                    position: ref position,
                    previousPosition: in previousPosition,
                    requiredStepHeight: ref requiredStepHeight,
                    source: FixedSurfaceColliderSource.Static,
                    support: ref support,
                    up: in up,
                    velocity: ref velocity,
                    uncertain: ref uncertain,
                    deepest: ref residual,
                    volume: in volume,
                    volumeIndex: volumeIndex
                );
                pushed |= Sweep(
                    candidates: in dynamicCandidates,
                    colliderSet: dynamicColliders,
                    filter: dynamicFilter,
                    groundNormal: ref groundNormal,
                    grounded: ref grounded,
                    lastNormal: ref lastNormal,
                    movement: in movement,
                    orientation: in orientation,
                    position: ref position,
                    previousPosition: in previousPosition,
                    requiredStepHeight: ref requiredStepHeight,
                    source: FixedSurfaceColliderSource.Dynamic,
                    support: ref support,
                    up: in up,
                    velocity: ref velocity,
                    uncertain: ref uncertain,
                    deepest: ref residual,
                    volume: in volume,
                    volumeIndex: volumeIndex
                );
            }

            if (!pushed) {
                break;
            }
        }

        return new ContactResolution(
            RequiredStepHeight: requiredStepHeight,
            GroundNormal: groundNormal,
            Grounded: grounded,
            ObstructionNormal: lastNormal,
            Uncertainty: uncertain,
            Residual: residual
        ) { Support = support };
    }
}
