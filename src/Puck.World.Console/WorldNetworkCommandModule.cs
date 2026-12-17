using Puck.Commands;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// The admission door's runtime read-back — server-safe (headless or windowed): <c>world.peers</c> echoes every body
/// the door admitted, whether it crossed as a QUIC connection (<see cref="WorldPeerHost"/>'s connection table) or as a
/// traveller an authenticated federation authority handed over. <c>world.admission</c> echoes the document half.
/// </summary>
public sealed class WorldNetworkCommandModule(IWorldConsoleAuthority authority, WorldInstanceHost? instances = null) : ICommandModule {
    private static string Describe(WorldServer server, WorldPeerHost? peerHost, bool host, string? withheld) {
        var arrivals = DescribeArrivals(server: server, host: host);

        if (peerHost is not { IsListening: true }) {
            return $"[world.peers: not listening — no one allowed an endpoint{arrivals}]{((host && (withheld is not null)) ? (Environment.NewLine + withheld) : string.Empty)}";
        }

        var connections = peerHost.Connections;
        var refusals = peerHost.FederationRefusals;
        var refusalEcho = ((refusals.Count == 0)
            ? " | federation-refusals none"
            : $" | federation-refusals {string.Join(
                separator: ",",
                values: refusals.Select(selector: static row => $"{row.Refusal}={row.Count}")
            )}"
        );

        if (connections.Count == 0) {
            return $"[world.peers: listening{(host ? $" on {peerHost.ListenEndpoint}" : string.Empty)}, 0 connections{arrivals}{refusalEcho}]";
        }

        var rows = string.Join(
            separator: " | ",
            values: connections.Select(selector: c => $"conn:{c.ConnectionId} peer:{c.PeerIndex}:{c.Generation} tier:{c.Tier}" +
                (host ? $" identity:{c.IdentityDomain}/{c.IdentitySubject} @ {c.RemoteEndpoint}" : string.Empty))
        );

        return $"[world.peers: listening{(host ? $" on {peerHost.ListenEndpoint}" : string.Empty)}, {connections.Count} connections | {rows}{arrivals}{refusalEcho}]";
    }
    private static string DescribeArrivals(WorldServer server, bool host) {
        var population = server.Population;
        var rows = new List<string>();

        for (var slot = population.LocalSeatCount; (slot < population.Capacity); slot++) {
            if (
                !population.IsActive(index: slot) ||
                population.IsParked(index: slot) ||
                !population.IsAdmittedPeer(bodyIndex: slot)
            ) {
                continue;
            }

            var admission = population.Admission(bodyIndex: slot);

            rows.Add(item: $"body:{slot} {population.PeerPrincipal(index: slot).Describe()}" +
                (admission.AuthorityTransferred ? " transferred" : " admitted") +
                (host ? $" identity:{admission.IdentityDomain}/{admission.IdentitySubject}" : string.Empty));
        }

        return ((rows.Count == 0)
            ? string.Empty
            : $" | population: {string.Join(
                separator: " | ",
                values: rows
            )}"
        );
    }
    // One line per authored adjacency row. Everything left of 'lane=' is tick-derived simulation state — the same
    // staleness the $link: rule channel reads and the link event family thresholds against, so a read-back and a rule
    // can never disagree. 'lane=' is the transport's own wall-clock backoff view (PersistentRequestLane.IsAvailable),
    // marked presentation-only because it must never re-enter the sim: it bounds transport lifecycle, never
    // simulation state.
    private static string DescribeLinks(WorldServer server, WorldInstanceHost? instances, WorldRecipientView view) {
        var definition = view.Definition;
        var rows = (definition.Adjacencies ?? []);
        using var adjacencies = server.Adjacencies?.Visuals();
        var lines = new List<string>();

        foreach (var row in rows) {
            if (row is null) {
                continue;
            }

            var name = row.Name.Value;
            var grace = definition.AdjacencyLivenessGraceTicks(adjacency: row);
            var stale = server.Events.LinkStalenessTicks(adjacencyName: name);
            var neighbour = adjacencies?.Find(name);
            var destination = WorldDefinitionRows.FindDestination(
                destinations: definition.Destinations,
                name: row.Destination
            );
            var reference = ((destination is null)
                ? null
                : WorldDefinitionRows.FindReference(
                    references: definition.References,
                    name: destination.Reference
                )
            );
            // The delivered identity when the seam resolves and has been stamped; the reference's own neighbour key
            // otherwise — a resolved-but-unstamped mirror is not yet naming anyone.
            var authority = ((neighbour?.Authority is { Length: > 0 } delivered)
                ? delivered
                : (reference?.NeighbourKey ?? "unresolved")
            );
            var graceEcho = (grace.IsNever
                ? "never"
                : (grace.IsZero
                    ? "off"
                    : $"{grace.Ticks}t"
            ));
            var state = (grace.IsZero
                ? "unsensed"
                : ((!grace.IsNever && (stale >= grace.Ticks))
                    ? "dropped"
                    : "live"
            ));
            var endpoint = string.Empty;
            var laneAvailable = false;
            // The remote table is keyed by whatever name the dial resolved under — the destinations row for a
            // transfer route, the delivered authority identity for an observation. Try both rather than reporting a
            // live lane as absent.
            var dialled = ((instances is not null) && (instances.TryDescribeRemoteAuthority(
                name: row.Destination,
                endpoint: out endpoint,
                laneAvailable: out laneAvailable
            ) || instances.TryDescribeRemoteAuthority(
                endpoint: out endpoint,
                laneAvailable: out laneAvailable,
                name: authority
            )));
            var lane = (dialled
                ? (laneAvailable
                    ? "available"
                    : "backoff")
                : "none"
            );

            lines.Add(item: $"{name} -> destination:{row.Destination} authority:{authority} endpoint:{(dialled
                ? endpoint
                : "unknown")} stale={stale}t grace={graceEcho} {state} | lane={lane} (presentation-only)");
        }

        return ((lines.Count == 0)
            ? "[world.links: this world authors no adjacencies]"
            : $"[world.links: {string.Join(
                separator: " | ",
                values: lines
            )}]"
        );
    }
    private static readonly CommandForms WorldProjectionForms = CommandForms.Of(verb: "world.projection", "[frames|presentation|replica]", "peer <authority-namespace>");

    private static CommandResult DescribeProjection(WorldRecipientView view, in WireArgs arguments) {
        var first = ((arguments.Count > 0)
            ? arguments[0].ToString()
            : string.Empty
        );

        if (string.Equals(
            a: first,
            b: "peer",
            comparisonType: StringComparison.Ordinal
        )) {
            var authority = ((arguments.Count > 1)
                ? arguments[1].ToString()
                : string.Empty
            );

            if (string.IsNullOrWhiteSpace(value: authority)) {
                return WorldProjectionForms.Refuse(args: in arguments);
            }

            var refusal = WorldAdmissionDoor.TryAdmitArrival(
                entries: view.Definition.Admission,
                sourceAuthority: authority,
                verdict: out var verdict,
                kind: WorldAdmissionArrival.Visitor
            );
            if (refusal is not null) {
                refusal = WorldAdmissionDoor.TryAdmitArrival(
                    entries: view.Definition.Admission,
                    sourceAuthority: authority,
                    verdict: out verdict,
                    kind: WorldAdmissionArrival.Session
                );
            }

            return new CommandResult(Output: ((refusal is { } named)
                ? $"[world.projection: peer '{authority}' {named} — no admission row names it; the wire default {WorldDisclosureTier.Presentation} applies]"
                : $"[world.projection: peer '{authority}' tier={verdict!.Tier} | {DescribeTier(
                    view: view,
                    tier: verdict.Tier
                )}]"
            ));
        }

        if (string.IsNullOrWhiteSpace(value: first)) {
            return new CommandResult(Output: $"[world.projection: {string.Join(
                separator: " | ",
                values: Enum.GetValues<WorldDisclosureTier>().Select(selector: tier => DescribeTier(
                    view: view,
                    tier: tier
                ))
            )}]");
        }

        return ((Enum.TryParse<WorldDisclosureTier>(
            ignoreCase: true,
            result: out var requested,
            value: first
        ) && Enum.IsDefined(value: requested))
            ? new CommandResult(Output: $"[world.projection: {DescribeTier(
                view: view,
                tier: requested
            )}]")
            : WorldProjectionForms.Refuse(args: in arguments, got: first)
        );
    }
    private static string DescribeTier(WorldRecipientView view, WorldDisclosureTier tier) {
        var definition = view.Definition;

        if (tier == WorldDisclosureTier.Frames) {
            return "frames: 0 bytes, no document";
        }

        if (tier > view.Ceiling || !view.Observes) { return $"{tier.ToString().ToLowerInvariant()}: not disclosed"; }
        if (tier == WorldDisclosureTier.Replica) {
            return $"replica: {WorldDefinitionSerialization.SerializeCompact(definition: definition).Length} bytes, the whole {WorldDefinition.SchemaVersion} document";
        }

        var projection = view.Project()!;
        var bytes = WorldProjection.SerializeCompact(projection: projection);

        return $"presentation: {bytes.Length} bytes, {WorldProjectionDocument.SchemaVersion} carrying {string.Join(
            separator: ",",
            values: ProjectionSections(projection: projection)
        )}; observes {(projection.Observations?.Count ?? 0)} state rows: {string.Join(
            separator: ",",
            values: (projection.Observations ?? []).Select(selector: static row => row.Name)
        )}";
    }
    // The section inventory a reader compares against the world document's own to see what the tier withheld.
    private static IEnumerable<string> ProjectionSections(WorldProjectionDocument projection) {
        using var document = System.Text.Json.JsonDocument.Parse(utf8Json: WorldProjection.Serialize(projection: projection));

        foreach (var member in document.RootElement.EnumerateObject()) {
            yield return member.Name;
        }
    }

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Operator,
            bindability: CommandBindability.Unbindable,
            name: "world.peer.disconnect",
            forms: CommandForms.Of("world.peer.disconnect", "<peer>"),
            description: "world.peer.disconnect <peer> disconnects a peer generation, closes its transports and refuses further commands from that connection.",
            valueKind: CommandValueKind.Digital,
            handler: (context, args) => {
                if (!authority.TryResolve(context, out var instance, out var refusal)) { return CommandResult.Error($"[world.peer.disconnect: {refusal}]"); }
                if (!PrincipalTokens.TryParse(args[0], out var peer) || peer.Kind != PrincipalKind.Peer ||
                    !instance.Server.DisconnectPeer(peer, context.Principal)) { return CommandResult.Error("[world.peer.disconnect: expected a live peer principal]"); }
                return new CommandResult(Output: $"[world.peer.disconnect: {peer.Describe()}]");
            }
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Operator,
            bindability: CommandBindability.Unbindable,
            name: "world.peers",
            description: "Lists live admitted peer bodies, transferred travellers, connection ids, peer principals, disclosure tiers and federation refusal counts. The host console also sees listen and remote endpoints and verified admission identities. Population rows include control sessions even when no QUIC listener runs. Identity fields come only from verified admission. A placement's inhabitants hold peer principals but no grant rows and are no door's admission, so they are not listed here; world.population counts them.",
            valueKind: CommandValueKind.Digital,
            handler: context => {
                if (!authority.TryResolve(
                    context: context,
                    instance: out var instance,
                    refusal: out var refusal
                )) {
                    return CommandResult.Error(output: $"[world.peers: refused ({refusal})]");
                }

                return new CommandResult(Output: Describe(
                    server: instance.Server,
                    peerHost: instance.Door,
                    host: context.Principal.Kind == PrincipalKind.Console,
                    withheld: instance.ListenWithheld
                ));
            }
        );

        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.links",
            description: "Lists every authored adjacency row's federation link: the row name, the destinations row it names, the neighbour authority identity (the delivered one when the seam currently resolves, else the reference's own neighbour key), the reference endpoint, the tick-derived staleness (stale=<n>t — simulation ticks since the last delivered neighbour refresh, the same number the '$link:<name>' rule channel reads), the compiled grace (grace=<n>t, 'off' for an unauthored livenessGraceSeconds, 'never' at simulation rate 0), and the derived live/dropped/unsensed state. The trailing 'lane=' column is the transport's own wall-clock backoff view and is PRESENTATION-ONLY — it never enters the simulation; 'none' means no remote lane has been opened for that destination (a same-process neighbour never has one). This is the read-back for the linkEstablished/linkDropped world event family. Unrelated to screen.links, which lists screen cable links.",
            valueKind: CommandValueKind.Digital,
            handler: context => {
                if (!authority.TryResolveServer(
                    context: context,
                    error: out var error,
                    server: out var server,
                    verb: "world.links"
                )) {
                    return error;
                }

                return new CommandResult(Output: DescribeLinks(
                    instances: instances,
                    server: server, view: server.ReadView(context)
                ));
            }
        );

        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.projection",
            forms: WorldProjectionForms,
            description: $"Echoes what this authority would hand a peer at a named disclosure tier: {WorldProjectionForms.Spelling}. With no argument it answers for every tier, a tier name answers for that one, and peer answers for the tier an authenticated federation authority resolves to through the admission section. Each line names the tier, the byte size of the document that tier serves, and the section inventory it carries — the redacted set is what is absent from that list. The document half is world.admission; the runtime half is world.peers' tier column.",
            handler: (context, args) => {
                if (!authority.TryResolveServer(
                    context: context,
                    error: out var error,
                    server: out var server,
                    verb: "world.projection"
                )) {
                    return error;
                }

                return DescribeProjection(
                    arguments: in args,
                    view: server.ReadView(context)
                );
            }
        );
    }
}
