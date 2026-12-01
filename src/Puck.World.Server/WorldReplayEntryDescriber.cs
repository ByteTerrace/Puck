using System.Globalization;
using System.Text;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World;

/// <summary>Names each <see cref="WorldReplayEntry"/> kind and its salient payload in one compact fragment for
/// <c>replay.inspect</c>'s per-tick line — the kind first, then the target and the values an operator would need to
/// recognize the line they typed (<c>press p1 forward=1 hold=2s by console</c>), never the whole leaf.</summary>
public static class WorldReplayEntryDescriber {
    // The nonzero lanes of a tape segment's driven intent by bank address: a raw bank belongs to the mapping of the
    // tick that consumes it, so it is never labelled with a fixed or later table.
    private static string DescribeIntent(PlayerIntent intent) {
        var text = new StringBuilder();

        for (var ordinal = 0; (ordinal < ChannelLimits.MaxChannels); ordinal++) {
            var value = intent[ordinal];

            if (value == FixedQ4816.Zero) {
                continue;
            }

            if (text.Length > 0) {
                text.Append(value: ' ');
            }

            text.Append(value: '@').Append(value: ordinal).Append(value: '=').Append(value: WorldReplayInspector.DescribeValue(value: value));
        }

        return ((text.Length > 0) ? text.ToString() : "idle");
    }
    private static string DescribeCommand(WorldCommand command) {
        var entity = WorldReplayInspector.DescribeEntity(index: command.EntityIndex);
        var body = command switch {
            WorldCommand.SnapPose pose => string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"pose {entity} pos=({pose.Position.X:0.##}, {pose.Position.Y:0.##}, {pose.Position.Z:0.##}) yaw={pose.YawRadians:0.###} pitch={pose.PitchRadians:0.###} roll={pose.RollRadians:0.###}"
        ),
            WorldCommand.PoseSpawn spawnPose => $"pose {entity} spawn='{spawnPose.SpawnId}'",
            WorldCommand.EnqueueSegment segment => string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"segment {entity} {segment.Seconds:0.##}s [{DescribeIntent(intent: segment.Intent)}]"
        ),
            WorldCommand.PressChannel press => string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"press {entity} {press.Channel}={WorldReplayInspector.DescribeValue(value: press.Value)}{((press.HoldSeconds is { } hold)
            ? $" hold={hold:0.##}s"
            : "")}"
        ),
            WorldCommand.SetBodyMotion motion => $"motion {entity} '{motion.BodyMotionProgram}'",
            WorldCommand.ClaimAvatar claim => $"avatar {entity} '{(claim.Avatar ?? "none")}'",
            WorldCommand.SetControl control => $"control {entity} {control.Source.ToString().ToLowerInvariant()}",
            WorldCommand.Reconcile reconcile => string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"reconcile {entity} pos=({reconcile.X:0.##}, {reconcile.Z:0.##}) yaw={reconcile.YawRadians:0.###} over {reconcile.Seconds:0.##}s"
        ),
            WorldCommand.Stop => $"stop {entity}",
            WorldCommand.ComposeControl compose => $"engage {entity} -> {compose.Target.Describe()}{(compose.Exclusive
            ? " exclusive"
            : "")} as {compose.TargetPrincipal.Describe()}",
            WorldCommand.DissolveControl dissolve => $"disengage {entity} as {dissolve.TargetPrincipal.Describe()}",
            WorldCommand.StageRegisters registers => $"{(registers.Operator ? "registers" : "durable")} {entity} tick={registers.Tick} values={registers.Values.Count}",
            _ => $"{command.GetType().Name} {entity}",
        };

        return $"{body} by {command.Principal.Describe()}";
    }
    private static string DescribeComposition(WorldComposition composition) => composition switch {
        WorldComposition.SetActiveLayout layout => $"composition layout={(layout.Name ?? "auto")}",
        WorldComposition.SelectCamera camera => $"composition camera={(camera.Name ?? "auto")}",
        WorldComposition.SetOperatorCamera operatorCamera => $"composition operator-camera={(operatorCamera.Pose?.ToString() ?? "auto")}",
        _ => $"composition {composition.GetType().Name}",
    };
    private static string DescribeGrant(WorldGrant grant) => $"{grant.Capability.ToString().ToLowerInvariant()} {grant.Subject.Describe()} -> {grant.Grantee.Describe()}{(grant.Exclusive
        ? " exclusive"
        : "")}";
    private static string DescribePeers(IReadOnlyList<WorldPeerEventEntry> entries) {
        var text = new StringBuilder();

        text.Append(value: '[');

        for (var index = 0; (index < entries.Count); index++) {
            if (index > 0) {
                text.Append(value: ',');
            }

            text.Append(value: entries[index].Identity.Describe());
        }

        text.Append(value: ']');

        return text.ToString();
    }
    private static string DescribeRebuild(WorldReplayEntry.Rebuild rebuild) => $"rebuild {rebuild.Kind.ToString().ToLowerInvariant()}{((rebuild.Origin is { } origin)
        ? $" '{origin}'"
        : "")} {rebuild.ContentHash}{(rebuild.Force
        ? " force"
        : "")} by {rebuild.Actor.Describe()}";
    private static string DescribeScreenOp(WorldReplayEntry.ScreenOp screenOp) {
        var body = screenOp.Value switch {
            WorldScreenOp.Select select => $"screen.select {select.Index} entry={select.Entry}",
            WorldScreenOp.Link link => $"screen.link '{link.Name}' [{string.Join(
            separator: ",",
            values: link.Members
        )}]",
            WorldScreenOp.Unlink unlink => $"screen.unlink '{unlink.Name}'",
            _ => $"screen.{screenOp.Value.GetType().Name.ToLowerInvariant()}",
        };

        return $"{body} by {screenOp.Actor.Describe()}";
    }
    private static string DescribeSession(SessionRequest request) => request switch {
        SessionRequest.Join join => $"session join slot={join.Slot} identity={(join.IdentityName ?? "pending")}",
        SessionRequest.Leave leave => $"session leave slot={leave.Slot}",
        SessionRequest.SetIdentity identity => $"session identity slot={identity.Slot} '{identity.IdentityName}'",
        SessionRequest.SetPopulation population => $"session population {population.Count}",
        SessionRequest.SetPeerSource source => $"session peerSource {source.Source.ToString().ToLowerInvariant()}",
        SessionRequest.RememberPreferredController remember => $"session remember device={remember.Device} identity='{remember.IdentityName}'",
        _ => $"session {request.GetType().Name}",
    };

    /// <summary>Describes one authority/server-event entry.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>The fragment.</returns>
    public static string Describe(WorldReplayEntry entry) {
        ArgumentNullException.ThrowIfNull(argument: entry);

        return entry switch {
            WorldReplayEntry.Command command => DescribeCommand(
            command: command.Value
        ),
            WorldReplayEntry.Grant grant => $"grant {DescribeGrant(grant: grant.Value)} by {grant.Actor.Describe()}",
            WorldReplayEntry.Revoke revoke => $"revoke {DescribeGrant(grant: revoke.Value)} by {revoke.Actor.Describe()}",
            WorldReplayEntry.Session session => $"{DescribeSession(request: session.Value)} by {session.Value.Principal.Describe()}",
            WorldReplayEntry.Designation designation => $"designate {WorldReplayInspector.DescribeEntity(index: designation.Value.EntityIndex)} {designation.Value.Register}={designation.Value.Subject.Describe()} by {designation.Actor.Describe()}",
            WorldReplayEntry.Mutation mutation => $"mutation {mutation.Value.GetType().Name} by {mutation.Actor.Describe()} {(mutation.Outcome
            ? "accepted"
            : "refused")}",
            WorldReplayEntry.Undo undo => $"{(undo.Redo ? "redo" : "undo")} {undo.Count} by {undo.Actor.Describe()}",
            WorldReplayEntry.Composition composition => $"{DescribeComposition(composition: composition.Value)} by {composition.Actor.Describe()}",
            WorldReplayEntry.Query query => $"query {query.Value.GetType().Name} by {query.Actor.Describe()}",
            WorldReplayEntry.PeerAdmitted admitted => $"peerAdmitted {DescribePeers(entries: admitted.Value.Entries)} grants={admitted.Value.MintedGrants.Count}",
            WorldReplayEntry.PeerDisconnected disconnected => $"peerDisconnected {DescribePeers(entries: disconnected.Value.Entries)} revoked={disconnected.Value.RevokedGrants.Count}",
            WorldReplayEntry.SessionEvent { Value: WorldServerEvent.SessionAdmitted admitted } => $"sessionAdmitted {admitted.Session.Describe()} grants={admitted.MintedGrants.Count}",
            WorldReplayEntry.SessionEvent { Value: WorldServerEvent.SessionEmbodied embodied } => $"sessionEmbodied {embodied.Session.Describe()} body={embodied.BodyIndex} grants={embodied.MintedGrants.Count}",
            WorldReplayEntry.SessionEvent { Value: WorldServerEvent.SessionEnded ended } => $"sessionEnded {ended.Session.Describe()} revoked={ended.RevokedGrants.Count}",
            WorldReplayEntry.Rebuild rebuild => DescribeRebuild(rebuild: rebuild),
            WorldReplayEntry.ScreenOp screenOp => DescribeScreenOp(screenOp: screenOp),
            WorldReplayEntry.PrivateWord => "private draw",
            WorldReplayEntry.RateLever lever => (lever.Paused
            ? "rate paused"
            : "rate resumed"),
            WorldReplayEntry.Lapse lapse => $"lapse {lapse.Ticks.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)} tick(s)",
            WorldReplayEntry.Transfer transfer => $"transfer #{transfer.TransferId} -> '{transfer.Target}'{(transfer.TargetRemote
            ? " (remote)"
            : string.Empty)} '{transfer.DestinationName}' scope={transfer.ScopeKey} generation={transfer.GenerationId} {transfer.Outcome} departed=[{string.Join(
            separator: ",",
            values: transfer.DepartedSlots
        )}]",
            WorldReplayEntry.Arrival arrival => DescribeArrival(arrival: arrival),
            WorldReplayEntry.Departure departure => $"{(departure.Restored ? "restore" : "departure")} #{departure.TransferId} body:{departure.Slot}",
            WorldReplayEntry.Crossing crossing => $"in-place crossing body:{crossing.Value.Slot}",
            WorldReplayEntry.FederatedIntents federated => $"federated [{string.Join(
            separator: ",",
            values: federated.Held.Select(selector: static held => $"body:{held.Index}")
        )}]",
            WorldReplayEntry.LinkDelivery link => $"link '{link.Adjacency}' delivered",
            WorldReplayEntry.SeatIdentity seatIdentity => $"seat body:{seatIdentity.Slot} continues as '{seatIdentity.Profile.Id}'",
            _ => entry.GetType().Name,
        };
    }

    private static string DescribeArrival(WorldReplayEntry.Arrival arrival) =>
        (Server.WorldAuthorityCheckpointCodec.TryDecodeCrossingArrival(
            arrival: out var decoded,
            bytes: arrival.Encoded,
            reason: out _
        )
            ? $"arrival #{arrival.TransferId} from '{arrival.SourceAuthority}' body:[{string.Join(
                separator: ",",
                values: decoded!.Slots
            )}]{Outcome(arrival: arrival)}"
            : $"arrival #{arrival.TransferId} from '{arrival.SourceAuthority}'{Outcome(arrival: arrival)}");
    private static string Outcome(WorldReplayEntry.Arrival arrival) => (arrival.Outcome.RolledBack
        ? $" rolled back after {arrival.Outcome.Generations.Count} landing(s)"
        : string.Empty);
}
