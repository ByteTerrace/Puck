using Puck.Maths;

namespace Puck.World.Server;

/// <summary>
/// Resolves a placement's ATTACH facet (<see cref="WorldPlacementAttach"/>) against the live population — the
/// AUTHORITATIVE answer, and the <c>world.attachments</c> read-back's door. Fixed point throughout: the body's
/// authoritative <see cref="WorldBody.FixedPosition"/>/<see cref="WorldBody.FixedYaw"/> compose with the facet's
/// authored local offset (quantized to fixed point here, the same boundary <see cref="WorldPlacementRegion"/>'s
/// sensing already crosses through) — never a float on the sim side.
/// </summary>
/// <remarks>The RENDERED pose is a separate derivation, deliberately: <c>Client.WorldCreationInstances</c> composes the same
/// offset over the client's INTERPOLATED body pose in presentation float, every frame, so an attached row is as smooth
/// as the body it rides — reading this authoritative resolve there would judder at the tick rate and would reach across
/// the client/server seam. The two agree on the RULE (rotate the offset into the body's frame, then add) and on the
/// inactive-body verdict (the row contributes nothing); they differ only where every avatar pose already differs, in
/// the interpolation between ticks.</remarks>
public static class WorldPlacementAttachment {
    private sealed record LocalFrame(FixedVector3? LiteralOffset, FixedQ4816 Yaw);

    private static readonly Puck.Abstractions.CodeDerivedTable<WorldPlacementAttach, LocalFrame> LocalFrames = new();

    /// <summary>Attempts to resolve an attached placement's world transform for the CURRENT tick.</summary>
    /// <param name="attach">The placement's attach facet.</param>
    /// <param name="population">The live entity table.</param>
    /// <param name="position">The resolved world position — the body's position plus <see cref="WorldPlacementAttach.LocalOffset"/>
    /// rotated by the body's orientation (the <c>OrientedFollowRig</c> local-frame convention). Set only on success.</param>
    /// <param name="yawRadians">The resolved world yaw — the body's yaw plus <see cref="WorldPlacementAttach.LocalYawDegrees"/>,
    /// fixed-point radians. Set only on success.</param>
    /// <param name="reason">A human-readable reason the row contributes nothing this tick. Set only on failure.</param>
    /// <returns><see langword="true"/> when the facet's carrier (<see cref="WorldPlacementAttach.TryCarrier"/>) is an
    /// ACTIVE population entry this tick; <see langword="false"/> for an out-of-range index (author-time refuses this — reachable only
    /// if the caller bypassed validation) or an inactive/despawned body (an ordinary RUNTIME condition, not a
    /// refusal) — either way the placement contributes nothing rather than rendering a stale pose.</returns>
    public static bool TryResolve(WorldPlacementAttach attach, WorldPopulation population, out FixedVector3 position, out FixedQ4816 yawRadians, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: attach);
        ArgumentNullException.ThrowIfNull(argument: population);

        position = default;
        yawRadians = default;

        if (!attach.TryCarrier(carriers: population, index: out var carrier)) {
            reason = $"{attach.DescribeCarrier()} names no body";

            return false;
        }
        if (((uint)carrier) >= ((uint)population.Capacity)) {
            reason = $"body:{carrier} is outside the {population.Capacity}-slot entity table";

            return false;
        }

        if (
            !population.IsActive(index: carrier) ||
            (population.EntryBody(index: carrier) is not { } body)
        ) {
            reason = $"body:{carrier} is not an active population entry";

            return false;
        }

        // A bound document vector keeps its identity across writes and arena replacements.
        var local = LocalFrames.GetValue(attach, static value => new LocalFrame(
            LiteralOffset: ((value.LocalOffset.Reference is null) ? FixedVector3.FromVector3(value: value.LocalOffset) : null),
            Yaw: FixedQ4816.FromDegrees(degrees: value.LocalYawDegrees)));
        var offset = (local.LiteralOffset ?? FixedVector3.FromVector3(value: attach.LocalOffset));

        position = (body.FixedPosition + body.FixedOrientation.Rotate(vector: offset));
        yawRadians = (body.FixedYaw + local.Yaw);
        reason = string.Empty;

        return true;
    }
}
