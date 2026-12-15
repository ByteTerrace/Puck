using Puck.Abstractions.Waiting;
using Puck.Commands;
using Puck.Abstractions;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Machines;
using Puck.Hosting;
using Puck.Maths;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// A host's running world instances, keyed by console-chosen name — the <i>host</i> of docs/architecture/worlds.md's
/// "Terms": the machine or process running instances. A boot-shaped host's own boot row (<see cref="Boot"/>) sits
/// beside every instance admitted later; a boot-free host (a silo) admits every row the identical way. Owns starting,
/// stepping, reading back and retiring them, and the transfer engine — adjacency/portal sweeps, transfer
/// minting/draining, escrow, forwarding, remote lanes — that lets several authorities share one process.
/// </summary>
/// <remarks><para><b>Boot-free.</b> Construction admits no row. <see cref="AdmitBoot"/> admits the one row every
/// boot-only member below (<see cref="ShouldStepBoot"/>, <see cref="PrepareBootSeatIntents"/>,
/// <see cref="ScanBootBoundaryTriggers"/>, <see cref="SubmitExternallyClockedSeatIntents"/>,
/// <see cref="FinishSeatIntents"/>) reads through <see cref="Boot"/> — a no-op on every one of them while
/// <see cref="Boot"/> is <see langword="null"/>. <see cref="Admit"/> is the general door every other row (a desktop's
/// own <see cref="TryStart"/> spawn arm, a hosted silo's activation mailbox) enters through — <see cref="AdmitBoot"/>
/// calls it too, then does the boot-only extra wiring (local-seat route seeding, the roster leave door).</para>
/// <para><b>Seats and embodiment.</b> Every row has its own local-seat table — the <c>player.*</c> verbs'
/// <c>instance:&lt;name&gt;</c> token enters, drives (warp/face/run/stop), and leaves a seat inside a named instance,
/// applying through that instance's own <see cref="Server.WorldServer.ApplySession"/>/<see cref="Server.WorldServer.ApplyCommand"/>
/// doors — the identical path the boot row's <c>player.*</c> verbs use, never a bypass. Seating carries the seated
/// identity's declared durable state in through the same cross-document durable channel
/// (<see cref="Server.WorldOwnedWorlds.TryReadDurableState"/>) the boot row's own session-join already stages with —
/// a snapshot taken once at entry; the instance then advances its own copy. <see cref="ReapIfEmpty"/> is the
/// lifetime rule over that occupancy: a caller that just vacated an instance's last active entry reaps it through
/// the same door <see cref="TryRetire"/> already exposes by name. A live QUIC peer entering a spawned instance
/// (composing the existing peer-admission door with this same seating seam) remains an unbuilt stretch — see
/// <c>WorldInstanceCommandModule</c>'s own remarks.</para>
/// <para>The 24 lines this engine used to call directly into a desktop's client/roster/seat-router/input-router now
/// go through <see cref="IWorldEmbodiedSeats"/> — the desktop implements it over those types
/// (<c>Puck.World.Client.WorldClientSeats</c>); a host with no local seats passes
/// <see cref="WorldEmbodiedSeats.None"/>, and every seat-facing member below is inert against it.</para>
/// <para><b>Per-instance scheduling (docs/architecture/worlds.md).</b> Each instance advances on its own
/// authored <c>simulation.rateHz</c>, never a shared build-wide rate: <see cref="StepInstances"/> holds a
/// per-instance accumulator (<see cref="WorldInstance.ScheduleAccumulatorTicks"/>) of engine ticks banked against
/// the host's master timeline — a desktop boot row's own rate-derived cadence the fixed-step pump already drives
/// (<c>Puck.Launcher.LauncherHostLoop</c>), never a second clock this type invents. An instance steps once each
/// time its own accumulator crosses its own step width (<c>50400 / rateHz</c> engine ticks); a rate faster than the
/// master cadence steps more than once per master tick, a rate slower steps less than once. A live pause
/// (<see cref="WorldInstance.IsPaused"/>, driven by the <c>world.rate pause</c>/<c>resume</c> console verb) holds the
/// accumulator exactly where it is — nothing is banked toward a step that will not happen — so resuming continues
/// on the identical schedule with no skew. An authored rate of 0 is the durable stop (never divided by; the instance
/// stays resident and readable, simply never steps) and is entirely independent of the live pause lever. Neither a
/// stopped nor a paused instance is left inert, though: <see cref="Server.WorldServer.DrainAdministrative"/> still
/// applies its buffered document mutations/rebuilds/undo ops every master tick — otherwise a
/// document mutation that would rate a stopped world back up could never itself apply, a permanent self-lock.
/// A desktop's boot row is governed by the identical rule, special-cased only where <see cref="WorldServerStepShell"/>'s
/// own tape/wait-gate/socket bookkeeping requires (see <see cref="ShouldStepBoot"/>): the master pump's own cadence
/// is already derived from boot's own rate, so boot's own crossing is trivial — a pause/rate-0 gate, never a second
/// accumulator.</para>
/// <para><b>One account.</b> Every row this host runs reads and writes identities through the boot row's catalog,
/// which <see cref="AdmitBoot"/> takes and each started row is handed, so no row opens a second store.</para>
/// <para>Stepping folds into the same <c>IFixedStepSimulation.Step</c> call both boot shapes already drive — never a
/// second pump, a second host loop, or a second <c>IFixedStepSimulation</c> registration. One thread owns the host:
/// the fixed-step thread is the only caller, and the verbs that mutate the registry route <c>Simulation</c> so they
/// apply on it at a tick boundary. The host's step thread (<see cref="WorldStepThread"/>) executes each authority tick
/// that thread hands it (<see cref="TryStepAuthority"/>) and touches none of the host's tables: the fixed-step thread
/// prepares the tick before the hand-off, waits for it, and collects it.</para></remarks>
public sealed partial class WorldInstanceHost : IDisposable, IWorldTransferForwarder {
    private readonly HostPacing m_pacing;

    // How many times one crossing is sent again after a reservation got no decided answer (a lost lane, a destination
    // or title authority that could not decide yet), and how often a full border is retried for a crossing no portal
    // authors retries for (a seam, a companion's return, a verb). A work ceiling: a portal's own full-border retries are
    // authored (WorldPortalDefaults.FullRetries).
    private const int TransferRetryCeiling = 8;

    /// <summary>The reserved name of a desktop host's boot row (<c>--world</c>, or the shipped default). A start
    /// request naming it is refused rather than shadowing it.</summary>
    public const string BootInstanceName = WorldDefinitionLoader.BootInstanceName;

    // Whether TryStart may mint a brand-new, file-backed row. True for a desktop (its console/resolver spawn arms are
    // the only mint doors); false for a hosted silo, where a row exists only through the grain activation door — a
    // `destinations` row can never mint a doorless, keyless row Orleans never placed.
    private readonly bool m_admitsSpawn;
    private readonly bool m_presents;
    private readonly bool m_scenario;
    private readonly WorldLinkBoundary m_linkBoundary;
    private readonly CancellationToken m_applicationStopping;
    // The host-selected machine metadata used by every live instance load, neighbour composition, and reload.
    private readonly string m_catalogFingerprint;
    private readonly IMachineValidationCatalog? m_machineCatalog;
    // The one door an observation or an adjacency reaches a document it starts through: read off the pump, refusals held.
    private readonly WorldDocumentAdmissions m_admissions;
    private readonly Puck.Hosting.Jobs.JobPool? m_jobs;
    // Every instance shares the host's own persisted id — it identifies the MACHINE/PROCESS, not a world, so minting
    // a fresh one per instance would both misreport the host and put a Guid.NewGuid() on an admission path.
    private readonly Guid m_machineId;
    // The one account every row this host runs reads and writes identities through: the boot row's, handed to each
    // row it starts, so a character's facts written in one world are the document another reads.
    private WorldOwnedWorlds? m_account;
    // The screen-machine host builder, supplied by the composition root: Puck.World.Server carries no reference to
    // Puck.World.Machines or the engines it hosts, so it cannot construct that project's
    // WorldMachineHost itself — the same "the server calls out, the composition root supplies the capability" shape
    // as m_addonHostFactory (WorldReplaySnapshot).
    private readonly Func<IReadOnlyList<WorldScreen>, IEnumerable<IMachineEngine>, WorldOutputHub?, IWorldMachineHost> m_machineHostFactory;
    private readonly Func<WorldDefinition, WorldServer, IWorldAddonHost>? m_addonHostFactory;
    // The transport-neutral local resolver ResolveAndEnqueueCoalescedTransfers consumes to turn a
    // destinations row plus a traveling cohort into a scoped generation/instance name — see
    // WorldSessionResolver. TryRetire notifies it so a reaped/stopped instance's cache entry does not
    // outlive the instance.
    private readonly WorldSessionResolver m_resolver;
    // The local seats this host embodies — the ONE seam into a desktop's client/roster/seat-router/input-router.
    // WorldEmbodiedSeats.None for a host with no local seats.
    private readonly IWorldEmbodiedSeats m_seats;
    private readonly WorldStateRoot m_stateRoot;
    // Fixed at composition and null in every production composition: told of each traveler route wrapper this host
    // newly creates, after the wrapper and its published endpoint exist and before the seat's claim is held and
    // published — see the constructor's travelerRouteStarted.
    private readonly Action<WorldRemoteAuthority>? m_travelerRouteStarted;

    private readonly Dictionary<string, WorldInstance> m_instances = new(comparer: StringComparer.Ordinal);
    // The avatar modules every row resolves a claim against: each admitted row's exports and every module a seat claims.
    private readonly WorldAvatarModuleTable m_avatarModules = new();
    // Every document path a crossing resolved, by the path it named (TryResolveDocument).
    private readonly Dictionary<string, string> m_resolvedDocuments = new(comparer: StringComparer.Ordinal);
    // Whether the instance's own document came from a composed image this process already held when the instance
    // started, rather than one that start merged itself. Read back per neighbour by world.adjacencies, through
    // TryDescribeDocumentSharing.
    private readonly Dictionary<string, bool> m_documentShared = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<string, WorldRemoteAuthority> m_remoteAuthorities = new(comparer: StringComparer.Ordinal);
    // The title authorities a hosted authority reaches by identity: every admitted row, and every remote authority this
    // host has opened. Read from any thread a reservation or commit arrives on, so it is concurrent.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IWorldCustodyPeer> m_custodyPeers = new(comparer: StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<WorldRemoteAuthority, byte> m_remoteCustodyPeers = new();
    private readonly Dictionary<(string Source, string Destination, string Endpoint), WorldRemoteAuthority> m_recoveredRemoteAuthorities = new();
    private readonly Dictionary<string, WorldAuthorityEndpoint> m_authorityEndpoints = new(comparer: StringComparer.Ordinal);
    // The tick's scratch list of the remote authorities seats are routed to; a process seats a handful.
    private readonly List<WorldAuthorityEndpoint> m_remoteSeatEndpoints = [];
    // The onward routes, keyed by the authority that forwards and the traveler it forwards. Socket ingress reads a
    // route by its whole key, without a lock, while the host publishes a just-committed handoff; a retirement reads
    // every route for one traveler and a row's removal every route from one authority, each from the table's own
    // index and never by walking it.
    private readonly PairKeyedTable<WorldServer, WorldEntityAddress, ForwardedBody> m_forwardedBodies = new();
    private readonly Queue<PendingTransfer> m_pendingTransfers = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<(WorldMobilityIdentity Mobility, WorldCommand.PoseSpawn Pose, Guid OperationId, Action<WorldSubmissionResult> Completion)> m_pendingPoseHomes = new();
    private readonly List<InDoubtTransfer> m_inDoubtTransfers = [];
    private readonly List<WorldInstance> m_unfrozenScratch = [];

    /// <summary>Replays every delivery and callback recorded off the pump while the boundary window was closed: each
    /// remote authority's stream and route updates, and each admitted server's outbox when no tick of that server
    /// executes. A copy of a remote world's machines replays on its own worker (<see cref="WorldMachineReplica"/>), not
    /// here. Call on the pump inside a settled boundary window.</summary>
    public void CollectDeliveries() {
        foreach (var instance in m_instances.Values) {
            instance.Server.Output.Collect();
        }
        foreach (var remote in m_remoteAuthorities.Values) {
            remote.CollectDeliveries();
        }
        foreach (var remote in m_recoveredRemoteAuthorities.Values) {
            remote.CollectDeliveries();
        }
    }
    /// <summary>Adds what a frame reads of each remote world's machines this process runs a copy of, keyed by the name
    /// this host holds that authority under, which is the identity of the endpoint a seat is presented through
    /// (<see cref="WorldAuthorityEndpoint.Identity"/>) and so the world a routed scene's screens resolve their machines
    /// in. Never the identity its deliveries are stamped with (<see cref="WorldRemoteAuthority.Authority"/>), which no
    /// screen is resolved under. Call on the pump.</summary>
    /// <param name="into">Receives each copy's presentation; a copy before its first image adds none.</param>
    public void RemoteMachines(List<KeyValuePair<string, WorldMachinePresentation>> into) {
        ArgumentNullException.ThrowIfNull(argument: into);
        foreach (var (name, remote) in m_remoteAuthorities) {
            if (remote.Machines?.Presentation is { } presentation) {
                into.Add(item: new(key: name, value: presentation));
            }
        }
    }
    /// <summary>Adds, for each authority another process runs that a local seat is routed to
    /// (<see cref="AddRemoteSeatEndpoints"/>), the endpoint this process presents its world through and what that
    /// authority last relayed of its screens' sessions (<see cref="WorldRemoteAuthority.Sessions"/>). Call on the
    /// pump.</summary>
    /// <param name="into">Receives each world whose authority has relayed a table.</param>
    /// <exception cref="ArgumentNullException"><paramref name="into"/> is <see langword="null"/>.</exception>
    public void RemoteSessions(List<(WorldAuthorityEndpoint Endpoint, WorldRelayedSessionTable Sessions)> into) {
        ArgumentNullException.ThrowIfNull(argument: into);
        m_remoteSessionEndpoints.Clear();
        AddRemoteSeatEndpoints(endpoints: m_remoteSessionEndpoints);
        foreach (var endpoint in m_remoteSessionEndpoints) {
            // A remote endpoint's identity is the name its authority is held under (EndpointFor), the one key
            // RemoteMachines publishes under too.
            if (m_remoteAuthorities.TryGetValue(key: endpoint.Identity, value: out var remote) && (remote.Sessions is { } sessions)) {
                into.Add(item: (endpoint, sessions));
            }
        }
    }
    // The endpoints RemoteSessions walks, reused so a steady collect allocates none.
    private readonly List<WorldAuthorityEndpoint> m_remoteSessionEndpoints = [];
    // The transfer id a seat's crossing hold has already been announced under, so the held-crossing line prints
    // once per traversal rather than once per suppressed scan.
    private readonly Dictionary<(string Instance, int Seat), ulong> m_announcedCrossingHolds = [];
    // The escrow border a seat's arrival occupancy was already seeded for, so one arrival seeds once.
    private readonly Dictionary<(string Instance, int Seat), string> m_seededArrivals = [];
    // How many lifetimes each name has started under through TryStart, and every authority identity a row admitted here
    // has held: a name started again names a new authority, so the incarnations its bodies mint never equal one an
    // earlier lifetime minted and a traveller still carries.
    private readonly Dictionary<string, int> m_startedLifetimes = new(comparer: StringComparer.Ordinal);
    private readonly HashSet<string> m_issuedAuthorities = new(comparer: StringComparer.Ordinal);

    /// <summary>Reports an authority after admission and before its first step.</summary>
    public event Action<WorldInstance>? Admitted;
    /// <summary>Gets the console's handle on a row by name, for a host whose console addresses the rows it spawns
    /// (<see cref="TryStart"/>): each such row submits its console lines through a link registered under that handle
    /// (<see cref="WorldInstance.ConsoleLink"/>), so their verdicts answer the lines. <see langword="null"/> for a host
    /// whose spawned rows keep no console table.</summary>
    public Func<string, WorldDeferredVerbRow>? ConsoleRows { get; init; }

    // Instances an emptying reap spared because a queued transfer was still bound for them; reaped once nothing queued
    // names them (DrainPendingTransfers).
    private readonly HashSet<string> m_deferredReaps = new(comparer: StringComparer.Ordinal);
    // Per-site fresh-instance draw counters. The seed ladder's instance rung is the running instance's own
    // name, so a fresh transfer mints a name no earlier draw at that site used. Advances by exactly one per
    // MintFreshInstanceName call, a pure function of call sequence — never wall-clock, RNG, or tick-of-entry.
    // Deterministic within one process run (DrainPendingTransfers processes the pending FIFO in the same
    // order every run), but not covered by replay.verify — the replay tape captures only the boot
    // instance's own command/intent stream.
    private readonly Dictionary<string, int> m_freshCounters = new(comparer: StringComparer.Ordinal);
    // Names a persistent-lifetime transfer has resolved at least once — retained through an occupancy dip to zero
    // (ReapIfEmpty refuses them by name) so a second traveler's transfer still finds the first traveler's instance
    // standing. Marked in TryResolveDestination whether that call started the instance or found it already running;
    // cleared by retirement, which always wins over retention.
    private readonly HashSet<string> m_retainedInstances = new(comparer: StringComparer.Ordinal);
    // Test-only substitution point (§2.4's "the ONE seam a test may decorate"): a row named here has its LOCAL peer
    // call wrapped by the given decorator instead of calling straight through to its own server — see
    // SetPeerCallFault. Empty in every production path; nothing here reads from it unless a caller sets an entry.
    private readonly Dictionary<string, IWorldPeerCall> m_peerCallFaults = new(comparer: StringComparer.Ordinal);
    // This host's own narration hub — for the lines a cross-instance operation (a transfer, an adjacency crossing,
    // a federation lane) writes on the host's own behalf, never on one instance's tick, plus the lines a lookup
    // failure writes before any instance is even resolved.
    private readonly WorldOutputHub m_narration = new();
    // The thread that executes every authority tick this host steps, the boot world's included. Its lane starts no
    // thread until the first tick is handed over.
    private readonly WorldStepThread m_stepThread;

    // The onward authority is transport-neutral: a colocated destination forwards through the same interface a
    // socket one does, so a traveler that leaves over an in-process adjacency keeps the control its client already
    // has. BodyIndex is the destination-local slot a forwarded payload is rebound to.
    private readonly record struct ForwardedBody(IWorldForwardedAuthority Authority, int BodyIndex);

    // Mirrors WorldDefinitionLoader.TryResolve's explicit-path handling: a rooted path, or one relative to the current
    // directory. A document-authored reference is resolved beside its document first (ResolveReferenceDocument).
    //
    // WorldSessionResolver's own cache-key document identity: the resolver stays I/O-free by construction,
    // so the host canonicalizes once, here, and threads the same canonical string into every resolver call
    // (TryResolve, TryGetActive, TryAdopt, DescribeActive) — never the raw WorldReference.Document string a
    // destination row spells, since two documents naming the identical underlying file through different
    // spellings ("dive.puck" beside it vs "../modules/dive.puck") would otherwise mint two separate
    // resolver cache entries even though they resolve to one file.
    // A path this probe cannot resolve to an existing file falls back to the raw string unchanged — the
    // resolver still needs some stable identity for its cache key, and an unresolvable document is about to
    // fail this transfer outright at TryStart regardless.
    private string CanonicalDocumentIdentity(string documentPath) =>
        (TryResolveDocument(
            path: documentPath,
            resolved: out var resolved
        )
            ? resolved
            : documentPath
        );
    // Resolves a document path a crossing names as WorldFileOrigin.TryResolveCanonicalPath does, probing the file system
    // once per path until an instance starts or stops (InstancesChanged), so the transfers of one crossing and the next
    // read no file for a document already resolved. A path that resolves to no document is probed again.
    private bool TryResolveDocument(string path, out string resolved) {
        if (m_resolvedDocuments.TryGetValue(
            key: path,
            value: out resolved!
        )) {
            return true;
        }
        var resolves = WorldFileOrigin.TryResolveCanonicalPath(
            path: path,
            resolved: out resolved
        );

        if (resolves) {
            m_resolvedDocuments[path] = resolved;
        }

        return resolves;
    }
    // Notes that an instance started or stopped: forgets every resolved document path and the sorted names, as the
    // documents the host's instances answer for change, and moves the revision a standing read waiting for a
    // destination nothing ran asks again at (m_runningRevision).
    private void InstancesChanged() {
        m_resolvedDocuments.Clear();
        m_names = null;
        m_runningRevision++;
    }
    // Moves whenever an instance starts or stops (InstancesChanged).
    private long m_runningRevision;

    // A references row's locator is relative to the document that AUTHORS it, never to the process's output
    // directory. This is the one host-side fold shared by observed previews and traveler entry; both must name the
    // same physical origin or the resolver can assign two generations to one seamless circuit.
    // A local key is a document name (WorldDocumentName) and resolves to its document file; an owner-form key names
    // no file and passes through as the resolver's identity.
    public string ResolveReferenceDocument(WorldInstance source, string neighbourKey) {
        ArgumentNullException.ThrowIfNull(argument: source);

        // The path is a function of these three strings alone, and an observed neighbour asks for it on every tick.
        var key = (source.SourcePath, source.Server.Configuration.DocumentId, neighbourKey);

        if (!m_referencePaths.TryGetValue(key: key, value: out var path)) {
            // A reference naming the source's own document id is the source itself, as presentation decides a
            // same-world door (WorldPortalStraddle).
            path = WorldReference.DocumentPath(neighbourKey: neighbourKey, sourceDocumentId: key.DocumentId, sourcePath: key.SourcePath);
            m_referencePaths.Add(key: key, value: path);
        }

        return CanonicalDocumentIdentity(documentPath: path);
    }

    // The document path each reference names before the file system is asked, by its source's path and document id
    // and the reference's key.
    private readonly Dictionary<(string? SourcePath, string? DocumentId, string NeighbourKey), string> m_referencePaths = [];

    // The source's active local seats (0..LocalSeatCount-1), in slot order — a non-resolver `party` transfer's
    // member set, read live (a resolver-driven transfer's own member set is its FROZEN cohort instead — see
    // ApplyTransfer's own remarks).
    private static int[] ActiveLocalSeats(WorldServer server) {
        var members = new List<int>(capacity: WorldBodiesLimits.LocalSeatCount);
        VisitActiveLocalSeats(server, members, static (seats, slot) => seats.Add(slot));
        return [.. members];
    }
    private static void VisitActiveLocalSeats<T>(WorldServer server, T state, Action<T, int> visit) =>
        server.ExecuteAuthorityAction((Server: server, State: state, Visit: visit), static work => {
            var population = work.Server.Population;

            for (var slot = 0; slot < population.LocalSeatCount; slot++) {
                if (population.IsActive(index: slot)) { work.Visit(work.State, slot); }
            }
        });
    // The one leave-standing predicate both the party pre-check and the detach itself ask. A World principal is
    // admitted structurally over a body it authors — it holds no grant row by construction — and refused by name
    // over any body a seat or an admitted peer drives.
    // Reaches a companion's title authority by identity: a hosted row, or a remote authority this host opened whose
    // authenticated peer namespace is that identity.
    private IWorldCustodyPeer? ResolveCustodyPeer(string authority) {
        if (m_custodyPeers.TryGetValue(key: authority, value: out var home)) {
            return ((home is WorldServer { IsRetiring: true }) ? null : home);
        }
        foreach (var remote in m_remoteCustodyPeers.Keys) {
            if (string.Equals(a: remote.PeerAuthority, b: authority, comparisonType: StringComparison.Ordinal)) {
                return remote;
            }
        }
        return null;
    }
    private void RegisterRemoteCustodyPeer(WorldRemoteAuthority remote) => _ = m_remoteCustodyPeers.TryAdd(key: remote, value: 0);
    private static bool AllowsLeave(WorldServer server, Principal principal, int slot, out string denial) {
        if (principal.Kind == PrincipalKind.World) {
            denial = "that body is driven by a seat or an admitted peer, and the world's own program never travels on their behalf";

            return IsWorldAuthoredBody(
                server: server,
                slot: slot
            );
        }

        var verdict = server.Grants.Allows(
            principal: principal,
            capability: WorldCapability.Drive,
            subject: GrantSubject.Body(index: slot)
        );

        denial = (verdict.IsAllowed
            ? string.Empty
            : verdict.DescribeDenial()
        );

        return verdict.IsAllowed;
    }
    // The ONE local-roster departure transaction. PlayerRoster routes both explicit leaves and device-orphan
    // dissolves here after its ordinary slot/occupancy guard. The authoritative body leaves the CURRENT routed
    // instance first; only an accepted reply clears held input, vacates the local participant, and resets the
    // presentation route. Reaping runs last, after the route no longer makes TryRetire's traveler guard fire.
    private bool LeaveRosterSeat(int rosterSlot, Principal actingPrincipal) {
        // Only ever wired through m_seats.ConfigureLeave, and only AdmitBoot ever calls that — a boot-free host
        // installs no leave callback, so this can only fire once a boot row is admitted.
        var boot = Boot!;
        var locationEndpoint = m_seats.RoutedEndpoint(slot: rosterSlot)!;
        var locationEntity = m_seats.RoutedEntity(slot: rosterSlot);

        var accepted = false;

        locationEndpoint.Submissions.SubmitSession(
            request: new SessionRequest.Leave(
                Principal: actingPrincipal,
                Slot: locationEntity.Index
            ),
            completion: reply => {
                if (!reply.Accepted) {
                    if (m_narration.HasNarrationSink) {
                        m_narration.Narrate(
                            channel: "player.leave denied",
                            text: $"[player.leave denied: '{locationEndpoint.Identity}' seat {(locationEntity.Index + 1)} — {reply.Reason}]"
                        );
                    }

                    return;
                }

                accepted = true;
            }
        );

        if (!accepted) {
            return false;
        }

        m_seats.ClearHeld(slot: rosterSlot);
        _ = m_seats.VacateSeat(slot: rosterSlot);
        m_seats.PublishRoute(
            slot: rosterSlot,
            endpoint: EndpointFor(instance: boot),
            entity: new WorldEntityAddress(
                Authority: boot.Server.AuthorityIdentity,
                Index: rosterSlot,
                Generation: boot.Server.Population.Generation(index: rosterSlot)
            )
        );
        RetireTravelerRoute(location: locationEndpoint);

        if (!string.Equals(
            a: locationEndpoint.Identity,
            b: BootInstanceName,
            comparisonType: StringComparison.Ordinal
        )) {
            _ = ReapIfEmpty(name: locationEndpoint.Identity);
        }

        return true;
    }

    // Disposes the route wrapper a followed local seat observed and drove its remote traveler through, once the seat
    // no longer follows it. An endpoint that is not such a route is left alone.
    private void RetireTravelerRoute(WorldAuthorityEndpoint location) {
        if (
            !location.Identity.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: "$traveler/"
        ) ||
            !m_remoteAuthorities.Remove(
            key: location.Identity,
            value: out var travelerRoute
        )
        ) {
            return;
        }
        _ = m_remoteCustodyPeers.TryRemove(key: travelerRoute, value: out _);
        travelerRoute.Dispose();
        travelerRoute.Machines?.Dispose();
        if (m_authorityEndpoints.Remove(
            key: location.Identity,
            value: out var travelerEndpoint
        )) {
            travelerEndpoint.Dispose();
        }
    }

    /// <summary>Attaches a sink that receives this host's own narration — a cross-instance transfer/adjacency/
    /// federation line, or a lookup failure ahead of any instance being resolved — until the process ends or the
    /// returned lease is disposed. Distinct from an individual instance's own <see cref="Server.WorldServer.AttachNarrationSink"/>,
    /// which carries only that one instance's tick-local narration.</summary>
    /// <param name="sink">The sink to add.</param>
    /// <returns>A lease that detaches <paramref name="sink"/> when disposed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sink"/> is <see langword="null"/>.</exception>
    public IDisposable AttachNarrationSink(IWorldNarrationSink sink) => m_narration.AttachNarrationSink(sink: sink);

    /// <summary>Gets this host's own narration hub — for a sibling component this host constructs (an adjacency
    /// field, an owned-world catalog) to narrate through, rather than each carrying its own.</summary>
    internal WorldOutputHub Narration => m_narration;

    /// <summary>Blocks until every document an observation or an adjacency is having admitted off the pump has been
    /// read, so the next resolution takes its answer (<see cref="WorldDocumentAdmissions.WaitForReads"/>).</summary>
    public void WaitForDocumentAdmissions() => m_admissions.WaitForReads();

    /// <summary>Disposes every instance this host owns. The boot instance's own graph belongs to the container and
    /// is untouched.</summary>
    public void Dispose() {
        // A tick still executing holds its server, tape and machines: nothing it uses is freed under it, and the
        // process's exit releases what this leaves.
        if (!m_stepThread.Stop(deadline: WaitDeadline.Synchronous())) {
            m_narration.Narrate("world.host", "[world.host: the step thread is still executing a tick; the host's worlds are left to the process's exit]");
            return;
        }
        foreach (var instance in m_instances.Values) {
            if (instance.Tape is { Mode: WorldReplayMode.Recording } tape) {
                _ = tape.CancelRecording();
            }
        }
        foreach (var owner in m_screenSessions.Keys.ToList()) { CloseScreenSessions(owner: owner); }
        m_admissions.Dispose();
        foreach (var forwarded in m_forwardedBodies.Clear()) { (forwarded.Authority as IDisposable)?.Dispose(); }
        foreach (var endpoint in m_authorityEndpoints.Values) {
            endpoint.Dispose();
        }

        foreach (var instance in m_instances.Values) {
            instance.Dispose();
        }

        foreach (var authority in m_remoteAuthorities.Values) {
            authority.Dispose();
            authority.Machines?.Dispose();
        }
        foreach (var authority in m_recoveredRemoteAuthorities.Values) { authority.Dispose(); }

        m_instances.Clear();
        m_custodyPeers.Clear();
        m_remoteCustodyPeers.Clear();
        m_remoteAuthorities.Clear();
        m_recoveredRemoteAuthorities.Clear();
        m_authorityEndpoints.Clear();
    }
    /// <summary>Closes the shared boot-input lifecycle after every host call. Raw analog samples are tick-local;
    /// carried device state is re-dispatched by the input router on the next tick. A no-op while <see cref="Boot"/>
    /// is <see langword="null"/>.</summary>
    public void FinishSeatIntents() {
        if (Boot is null) {
            return;
        }

        // A look step whose world took no tick after all (an earlier world's settle stopped it) is presented here.
        m_seats.PresentSeatLook(endpoint: null);
        m_seats.ClearAnalog();
    }
    /// <summary>Gets the directory of the one account every row this host runs shares — the boot row's catalog, which
    /// <c>world.instance.status</c> reports so the placement is read back rather than inferred — or
    /// <see langword="null"/> before a boot row is admitted.</summary>
    public string? AccountDirectory => ((m_account is { } account) ? Path.GetFullPath(path: account.FilePath) : null);
    /// <summary>Consumes the seats' tick-local look samples, then submits the seats currently claimed by the boot
    /// authority when that authority will consume a tick. This is the one boot-input lifecycle used by both the
    /// presented and headless executable shapes: camera-relative movement is simulation input, so a renderer may
    /// observe the view state but must not own its advancement. A no-op while <see cref="Boot"/> is
    /// <see langword="null"/>.</summary>
    public void PrepareBootSeatIntents(bool stepsBoot, ulong tick, ulong stepTicks) {
        if (Boot is not { } boot) {
            return;
        }

        m_lookStepsBoot = stepsBoot;
        m_lookStepTicks = stepTicks;
        m_seats.AdvanceSeatViews(
            carried: (m_carriesLookStep ??= CarriesLookStep),
            deltaSeconds: ((float)FixedTickConversion.ToSeconds(ticks: stepTicks))
        );

        if (!stepsBoot) {
            return;
        }

        m_seats.SubmitAuthorityIntents(
            endpoint: EndpointFor(instance: boot),
            tick: tick
        );
    }

    // Whether the host step being prepared hands the step thread a tick of the local world behind endpoint, which then
    // carries the seat look step integrated in this prepare: the boot world when it steps, and another world this
    // host clocks when a tick of it is due. A paused or stopped world, one not due, and one another process clocks
    // carry none, so a seat routed there presents its step at once.
    private bool CarriesLookStep(WorldAuthorityEndpoint endpoint) {
        if (!endpoint.ClockOwnedHere || !m_instances.TryGetValue(key: endpoint.Identity, value: out var instance)) {
            return false;
        }
        if (ReferenceEquals(objA: instance, objB: Boot)) {
            return m_lookStepsBoot;
        }

        var rateHz = instance.Server.Configuration.SimulationRateHz;

        return (
            !instance.AwaitingMirrors &&
            !instance.IsPaused &&
            !instance.Server.IsRetiring &&
            !instance.Server.Tick.ExecutionInterrupted &&
            (rateHz > 0) &&
            ((instance.ScheduleAccumulatorTicks + m_lookStepTicks) >= FixedTickConversion.PerRate(ratePerSecond: ((uint)rateHz)))
        );
    }

    private Func<WorldAuthorityEndpoint, bool>? m_carriesLookStep;
    private bool m_lookStepsBoot;
    private ulong m_lookStepTicks;

    /// <summary>Reaps a running instance whose seat occupancy just hit zero — a lifetime rule over the occupancy fact
    /// <see cref="Server.WorldPopulation.ActiveCount"/> already reports (see that member's own remarks on why it is
    /// already per-instance scoped, which is what makes reading it here honest), never bespoke teardown: any caller
    /// that just vacated an instance's last occupied slot calls this, and it retires through <see cref="TryRetire"/>,
    /// applied by rule instead of by name. A no-op — never a refusal — for the boot instance, a retained instance (see
    /// <see cref="m_retainedInstances"/> — a <c>persistent</c>-lifetime transfer destination stays up through an
    /// occupancy dip to zero, by design), an unknown name, an instance that still holds an active entry, an authority
    /// that still forwards departed travelers, one whose custody still holds (the guard <see cref="Stop"/> applies
    /// too), one an explicit stop is retiring (its stop finishes it, final image included) or that has frozen for
    /// retirement, or an instance a queued transfer is bound for. Forwarding authorities remain available until explicitly
    /// stopped; an instance spared for its custody or a queued arrival is reaped by the drain after which neither
    /// holds it, if it is still empty then.</summary>
    /// <param name="name">The instance name to reap if now empty.</param>
    /// <returns><see langword="true"/> when the instance was reaped.</returns>
    public bool ReapIfEmpty(string name) {
        if (string.Equals(
            a: name,
            b: BootInstanceName,
            comparisonType: StringComparison.Ordinal
        )) {
            return false;
        }

        if (m_retainedInstances.Contains(item: name) || m_stopping.Contains(item: name)) {
            return false;
        }

        if (
            !m_instances.TryGetValue(
            key: name,
            value: out var instance
        ) ||
            instance.Server.IsRetiring ||
            (instance.Server.Population.ActiveCount() > 0)
        ) {
            return false;
        }

        if (HasForwardingFrom(source: instance.Server)) { return false; }

        if (CustodyHeldBy(instance: instance).Holds) {
            _ = m_deferredReaps.Add(item: name);

            return false;
        }

        // A queued transfer bound for the instance would otherwise find no instance to land in, or a later start
        // under the same name. Reaped after the drain that leaves nothing queued for it.
        if (HasQueuedArrival(name: name)) {
            _ = m_deferredReaps.Add(item: name);

            return false;
        }

        return TryRetire(
            name: name,
            reason: out _
        );
    }

    // Whether a queued transfer lands in the instance running under this name.
    private bool HasQueuedArrival(string name) {
        foreach (var transfer in m_pendingTransfers) {
            if (
                (transfer.Destination.Authority is null) &&
                string.Equals(
                a: transfer.Destination.Name,
                b: name,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                return true;
            }
        }

        return false;
    }
    // Reaps every instance an emptying reap spared for a queued arrival that is no longer queued.
    private void ReapDeferred() {
        if (m_deferredReaps.Count == 0) {
            return;
        }

        foreach (var name in m_deferredReaps.Order(comparer: StringComparer.Ordinal).ToArray()) {
            if (HasQueuedArrival(name: name)) {
                continue;
            }

            _ = m_deferredReaps.Remove(item: name);
            _ = ReapIfEmpty(name: name);
        }
    }
    // The authority identity a row started under this name takes: the name for its first lifetime here, and for a later
    // one the name joined to the lifetime's ordinal, past any identity a row admitted here already held. Incarnations
    // are addressed under it (WorldPopulation.ResolveIncarnation), so a traveller one lifetime minted is never mistaken
    // for a body a later lifetime seats in the same slot at the same generation.
    // A document that declares host.authorityNamespace answers under that namespace for its first lifetime, and a second
    // instance of it (a portal back into its own world) takes the namespace joined to its lifetime like any other name.
    private string LifetimeAuthority(string name, string? declaredNamespace) {
        var lifetime = m_startedLifetimes.GetValueOrDefault(key: name);
        var root = ((declaredNamespace is { Length: > 0 }) ? declaredNamespace : name);
        var authority = root;

        while (m_issuedAuthorities.Contains(item: authority)) {
            lifetime++;
            authority = GeneratedName.AppendFile(
                name: root,
                part: lifetime.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)
            );
        }

        m_startedLifetimes[name] = lifetime;

        return authority;
    }

    /// <summary>Lists each authority another process runs that a local seat is routed to, once each, in seat
    /// order: the worlds this process presents from a delivery and does not simulate.</summary>
    /// <param name="endpoints">The list the endpoints are added to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="endpoints"/> is <see langword="null"/>.</exception>
    public void AddRemoteSeatEndpoints(List<WorldAuthorityEndpoint> endpoints) {
        ArgumentNullException.ThrowIfNull(argument: endpoints);

        for (var slot = 0; (slot < m_seats.SeatCount); slot++) {
            if ((m_seats.RoutedEndpoint(slot: slot) is { ClockOwnedHere: false } endpoint) && !endpoints.Contains(item: endpoint)) {
                endpoints.Add(item: endpoint);
            }
        }
    }
    /// <summary>Scans the boot instance's document for portal faces (a <see cref="WorldPlacementFace"/> carrying a
    /// <see cref="WorldPlacementPortal"/> facet) against its own active local seats, and enqueues a transfer for each
    /// edge — a seat whose body was outside the face's enterable volume last scan and is inside it now (see
    /// <see cref="WorldInstance.PortalOccupancy"/>). Called from <c>WorldSimulation</c>
    /// immediately after boot's own <c>Server.Step</c> this master call (only when boot actually stepped — a caller
    /// that skipped the step because boot is paused/rate-0 must skip this call too, exactly like every other
    /// non-stepped instance is simply never scanned inside <see cref="StepInstances"/>), so this reads
    /// boot's own just-settled post-step state — a pure function of that settled, replay-covered sim state — no
    /// wall-clock, RNG, or float ever reaches a decision (every comparison below runs in fixed point; the
    /// placement's authored float Position/YawDegrees are quantized to fixed point exactly once per portal per scan,
    /// the same boundary <c>Server.WorldEventFeed.CollectRegions</c> already crosses for region sensing). Every
    /// other instance's own portals are scanned per-step inside <see cref="StepInstances"/> instead — see
    /// that method's own remarks on why a single once-per-master-call scan
    /// under- and over-scans a faster or paused/stopped instance.</summary>
    public void ScanBootBoundaryTriggers() {
        if (m_instances.TryGetValue(
            key: BootInstanceName,
            value: out var boot
        )) {
            ScanInstanceBoundaries(instance: boot);
        }
    }
    /// <summary>Settles the boot world's screen sessions right after its own step (see
    /// <see cref="SettleScreenSessions"/>): every other instance settles inside <see cref="StepInstances"/>.</summary>
    /// <param name="stepped">Whether the boot world stepped: false for a paused or stopped boot world, whose sessions
    /// still follow its definition but forward nothing.</param>
    public void SettleBootScreenSessions(bool stepped) {
        if (Boot is { } boot) {
            SettleScreenSessions(
                instance: boot,
                stepped: stepped
            );
        }
    }
    /// <summary>Whether the boot instance is due to actually step this master tick — <see langword="false"/> when
    /// its own live <see cref="WorldInstance.IsPaused"/> lever holds it, its authored rate is the durable stop (0),
    /// or <paramref name="stepTicks"/> no longer matches the width its current rate demands;
    /// otherwise always <see langword="true"/>, because the fixed-step pump's own cadence is already derived from
    /// the boot world's own authored rate (falling back to <c>Puck.Launcher.LauncherHostLoop.DefaultUpdateRate</c>
    /// only while this returns <see langword="false"/>, so the window keeps rendering and the console keeps
    /// answering), so boot's own crossing is trivial by the time this is asked — the same pause/rate-0 rule as every
    /// other instance, expressed without a redundant accumulator field. The caller (<c>WorldHostStep</c>)
    /// calls <see cref="Server.WorldServer.DrainAdministrative"/> on
    /// the boot server when this returns <see langword="false"/>, mirroring every other stopped/paused instance's
    /// own administrative drain.</summary>
    /// <remarks><b>The width-match gate.</b> <c>Puck.Launcher.FixedStepPump.Advance</c>
    /// caches its <c>stepTicks</c> for its whole catch-up batch (computed once from <c>RatePerSecond</c> before the
    /// batch's first call), and that cached value is what every call in the batch hands this instance's shell as
    /// <c>FixedStepContext.StepTicks</c> — never re-read mid-batch. A <c>world.load</c>/<c>.reset</c>/<c>.reload</c>
    /// rebuild applies inside <see cref="Server.WorldServer.Step"/>, ahead of that same call's own population
    /// advance, so the call that carries the rebuild still steps at the batch's stale width — its own last honest
    /// step under the old world, the transition tick, which this method does not try to further correct (the swap
    /// already landed by the time this is next asked). What this gate stops is the next call: without it, a
    /// still-nonzero post-swap rate would read as "due" under the pause/rate-0 rule alone, and a batch call sharing
    /// the same stale <c>stepTicks</c> would advance the newly-swapped-in world at the old width (240→120 integrating
    /// the 120 Hz world once at 240). Refusing whenever the width no longer matches the current rate — exactly like a
    /// paused/stopped instance, administrative-drain only, Tick/ElapsedTicks frozen — means the next call whose
    /// <c>stepTicks</c> the pump recomputed fresh (its own next outer-loop iteration) is the one that actually steps,
    /// with tick numbering staying contiguous for free (the freeze mechanism already used for pause/stop). A swap to
    /// rate 0 needs no separate handling here: the ordinary rate&gt;0 check already refuses every call after the one
    /// that applied the swap, so "the world that just swapped does not step again" already holds — calling
    /// <see cref="FixedTickConversion.PerRate"/> for a rate of 0 would be the durable-stop's own forbidden division, which is
    /// exactly why the width check is short-circuited to run only once the ordinary rate check already passed.</remarks>
    /// <param name="stepTicks">This call's own pump-supplied step width (<see cref="FixedStepContext.StepTicks"/>) —
    /// compared against what the boot instance's current rate demands.</param>
    /// <returns><see langword="true"/> when boot should step this call.</returns>
    public bool ShouldStepBoot(ulong stepTicks) {
        if (Boot is not { } boot) {
            return false;
        }

        var rateHz = boot.Server.Configuration.SimulationRateHz;

        return (
            !boot.IsPaused &&
            !IsIdleClientBoot(boot: boot) &&
            (rateHz > 0) &&
            (stepTicks == FixedTickConversion.PerRate(ratePerSecond: ((uint)rateHz)))
        );
    }
    /// <summary>Advances every row except a desktop's own boot row on its own authored schedule — the boot row (when
    /// one is admitted) is handled by <see cref="WorldServerStepShell"/> separately by the caller (see
    /// <see cref="ShouldStepBoot"/>). Each row drains its mailbox at the step boundary and publishes its own
    /// completed tick through <see cref="WorldServerStepShell.Step"/>. Each row banks <paramref name="masterDeltaTicks"/> into its own
    /// <see cref="WorldInstance.ScheduleAccumulatorTicks"/> and steps once per whole crossing of its own step width
    /// (<c>50400 / rateHz</c> engine ticks) — a rate faster than the master cadence steps more than once per call, a
    /// rate slower steps less than once. A row whose authored rate is the durable stop (0), or whose live
    /// <see cref="WorldInstance.IsPaused"/> lever holds it, banks nothing (the accumulator holds exactly where it is,
    /// so a later resume continues on the identical schedule with no skew) but still receives an administrative
    /// drain (<see cref="Server.WorldServer.DrainAdministrative"/>) so a buffered document mutation can still apply —
    /// never a permanent self-lock.</summary>
    /// <remarks><b>Portal scan cadence, per step.</b> Every actual step below is followed immediately by
    /// <see cref="ScanInstancePortals"/> for that same row, reading its own just-settled post-step state —
    /// never a single scan of all rows once per master call: scanning per step keeps the trigger's own
    /// slab-depth argument intact (per-scan displacement equals per-step displacement, never per-master-call
    /// displacement) for a row that steps several times per call, and
    /// means a non-stepping row is never scanned — a pre-pause "inside" state stays latched in
    /// <see cref="WorldInstance.PortalOccupancy"/> exactly where the pause caught it, firing only once resume
    /// produces a genuine new edge. A transfer a step enqueues here still drains at this host's one fixed drain
    /// point (<see cref="DrainPendingTransfers"/>, called once per master call, before any row steps) — the
    /// next master call's drain, for a transfer enqueued by a step that happened during this one, which is the
    /// honest cross-world semantics: a transfer is a host act, not a step-local one.</remarks>
    /// <param name="masterDeltaTicks">The host's own master timeline advance for this call — the same quantum the
    /// fixed-step pump already produced (<see cref="FixedStepContext.StepTicks"/> from the call that invoked this),
    /// never a second clock this type samples on its own.</param>
    public void StepInstances(ulong masterDeltaTicks) {
        // A synchronous door: a row whose tick the synchronous slice leaves held freezes (WorldTick.ExecutionInterrupted)
        // and the step goes on past it, so no row is left pending with no one to resume it; only a wave the step thread
        // is still computing past the deadline throws here.
        HostWaits.ThrowIfPending(TryStepInstances(masterDeltaTicks, WaitDeadline.Synchronous()));
    }

    /// <summary>Gets whether a tick slice this host handed to its step thread has not been collected: the pump stopped
    /// waiting for it once the stall budget passed, and it is still executing. While it is, the pump reads no authority
    /// this host steps.</summary>
    public bool StepInFlight => m_stepThread.InFlight;

    /// <summary>Steps one authority this host owns through its step thread: the calling thread prepares each tick,
    /// the step thread executes it while the calling thread waits, and the calling thread collects it
    /// (<see cref="WorldServerStepShell.TryStep"/>). The boot world's step and every other instance's go through
    /// here, so one thread executes every tick of the host.</summary>
    /// <param name="server">The authority to step.</param>
    /// <param name="tape">Its replay tape, or <see langword="null"/>.</param>
    /// <param name="publishTick">Called on the calling thread after each completed tick.</param>
    /// <param name="context">Host pacing coordinates and step width.</param>
    /// <param name="pacing">The pacing of the host stepping the server.</param>
    /// <param name="deadline">How long the tick's own waits may block in this call.</param>
    /// <param name="pending">The dependency the current tick still waits for, or <see langword="null"/>.</param>
    /// <returns>The completed tick count.</returns>
    /// <param name="collectBy">How long the calling thread waits for the step thread before it leaves the tick in
    /// flight and answers <see cref="WorldStepThread.ExecuteWait"/>; <see langword="null"/> waits for the tick.</param>
    /// <param name="nextBarrier">The caller's query for the next tick a hook it publishes to must fire on, which cuts a
    /// fast-forwarding drive's burst (<see cref="WorldServerStepShell.TryStep"/>); <see langword="null"/> asks
    /// nothing.</param>
    public ulong TryStepAuthority(WorldServer server, WorldReplayTape? tape, Action<ulong> publishTick, in FixedStepContext context, HostPacing pacing,
        WaitDeadline deadline, out WaitReason? pending, WaitDeadline? collectBy = null, Func<ulong, ulong?>? nextBarrier = null) {
        // No authority holds a tick here, this one included, so it may read its neighbours. A non-listening client
        // launchpad withholds resolving boot neighbours while its local seats are crossing to or already on the remote
        // authority, so the temporary boot step never spawns unused local adjacency worlds.
        if (NoTickPending() && (!ReferenceEquals(objA: server, objB: Boot?.Server) || !SuppressesClientBootScreens(boot: Boot!))) {
            server.ResolveAdjacencyNeighbours();
        }
        var completed = WorldServerStepShell.TryStep(server, tape, publishTick, in context, pacing, deadline, out pending, m_stepThread, collectBy, nextBarrier);

        // The tick's poses are delivered: a seat routed to this world presents the look step the tick carried.
        if ((completed != context.Tick) && m_authorityEndpoints.TryGetValue(key: server.InstanceIdentity, value: out var endpoint)) {
            m_seats.PresentSeatLook(endpoint: endpoint);
        }

        return completed;
    }

    /// <summary>Gets the boundary window of this host: the span in which the thread that loops it touches the worlds
    /// it steps. A host loop registers its thread with it and opens it around its control phase and steps.</summary>
    public WorldLinkBoundary Boundary => m_linkBoundary;

    /// <summary>Sets what the step thread calls, on its own thread, each time a tick slice finishes: the wake of a
    /// host loop that went on without waiting for it, which then resumes the open host step.</summary>
    public Action? StepProgressed { set => m_stepThread.Progressed = value; }

    /// <summary>
    /// Submits each externally clocked authority once at the next tick announced by its observation stream. The
    /// client de-duplicates by route epoch and authority tick, so a stalled network snapshot cannot enqueue a
    /// growing copy of the same held input.
    /// </summary>
    public void SubmitExternallyClockedSeatIntents() {
        if (Boot is null) {
            return;
        }

        var remote = m_remoteSeatEndpoints;

        remote.Clear();
        AddRemoteSeatEndpoints(endpoints: remote);

        foreach (var endpoint in remote) {
            m_seats.SubmitAuthorityIntents(
                endpoint: endpoint,
                tick: endpoint.NextInputTick
            );
        }
        remote.Clear();
    }
    /// <summary>Looks up the endpoint a running local instance is observed and driven through: the one every seat routed to
    /// it and every view presented in it shares, whose mirror follows the instance's whole replica.</summary>
    /// <param name="name">The console-facing instance name.</param>
    /// <param name="endpoint">The endpoint, when found.</param>
    /// <returns>Whether a local instance runs under <paramref name="name"/>; a remote authority's endpoint is not one.</returns>
    public bool TryEndpoint(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldAuthorityEndpoint? endpoint) {
        if (m_instances.ContainsKey(key: name)) {
            return m_authorityEndpoints.TryGetValue(
                key: name,
                value: out endpoint
            );
        }

        endpoint = null;

        return false;
    }
    /// <summary>Looks up the authority's current proof about a session's stream (<see cref="WorldSessionObservation.SceneProof"/>)
    /// while the local instance running under a name issued it and the session observes that instance, and the endpoint
    /// a window of the session may render in place of its own stream while the proof says the session is handed a whole
    /// reader's scene, or all of it but the placements its disclosure varies, which the caller then draws from the
    /// session's own delivery (<see cref="WorldSceneShare.SharesAuthority"/> tells which). An instance running under the
    /// name that the session does not observe (a replacement started under a stopped instance's name) yields none, since
    /// the session was never admitted to it and its endpoint's mirror is that instance's whole replica. The proof says
    /// which deliveries it covers; a frame drawn from the endpoint is checked against it as it is bound
    /// (<see cref="WorldSceneShare.CoversWhole"/>).</summary>
    /// <param name="observation">The session.</param>
    /// <param name="name">The instance the session's screen resolved.</param>
    /// <param name="window">The endpoint a window of the session may render, or <see langword="null"/> when the proof
    /// shares less than a whole reader's content or none holds.</param>
    /// <returns>The proof as a viewer carries it, or <see langword="null"/> when none holds.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="observation"/> or <paramref name="name"/> is
    /// <see langword="null"/>.</exception>
    public WorldSceneShare? ShareOf(WorldSessionObservation observation, string name, out WorldAuthorityEndpoint? window) {
        ArgumentNullException.ThrowIfNull(argument: observation);
        ArgumentNullException.ThrowIfNull(argument: name);

        window = null;
        if (!m_instances.TryGetValue(key: name, value: out var instance) || !observation.Observes(server: instance.Server) ||
            (observation.SceneProof is not { } proof) || !proof.IssuedBy(server: instance.Server)) {
            return null;
        }
        var share = proof.Share;

        if (share.SharesContent && TryEndpoint(endpoint: out var endpoint, name: name)) { window = endpoint; }
        return share;
    }
    /// <summary>Looks up a running instance by name.</summary>
    /// <param name="name">The console-facing instance name.</param>
    /// <param name="instance">The instance, when found.</param>
    /// <returns>Whether an instance is running under <paramref name="name"/>.</returns>
    public bool TryGet(string name, out WorldInstance? instance) => m_instances.TryGetValue(
        key: name,
        value: out instance
    );
    /// <summary>Looks up the transport-side view of a REMOTE authority already opened under
    /// <paramref name="name"/> — its dialled endpoint and its wall-clock lane health
    /// (<see cref="WorldRemoteAuthority.LanesAvailable"/>). Read-back garnish only; neither value is ever a
    /// simulation input. A same-process neighbour, or one nothing has dialled yet, has no row here.</summary>
    /// <param name="name">The console-facing authority name the remote row was opened under.</param>
    /// <param name="endpoint">The dialled endpoint.</param>
    /// <param name="laneAvailable">Whether every opened lane is outside its backoff window.</param>
    /// <returns>Whether a remote authority row exists under <paramref name="name"/>.</returns>
    public bool TryDescribeRemoteAuthority(string name, out string endpoint, out bool laneAvailable) {
        if (!m_remoteAuthorities.TryGetValue(
            key: name,
            value: out var authority
        )) {
            // The table's key is whichever name the dial resolved under — a destinations row for a transfer route,
            // an instance name for an observation. A caller holding only the delivered identity still deserves the
            // true answer, so fall back to matching that against each row's own stamped authority/endpoint.
            foreach (var candidate in m_remoteAuthorities.Values) {
                if (
                    string.Equals(
                    a: candidate.Authority,
                    b: name,
                    comparisonType: StringComparison.Ordinal
                ) ||
                    string.Equals(
                    a: candidate.Endpoint,
                    b: name,
                    comparisonType: StringComparison.Ordinal
                )
                ) {
                    authority = candidate;

                    break;
                }
            }
        }
        if (authority is null) {
            endpoint = string.Empty;
            laneAvailable = false;

            return false;
        }

        endpoint = authority.Endpoint;
        laneAvailable = authority.LanesAvailable;

        return true;
    }
    /// <summary>Resolves the continuous projection channel for a local or remote authority already named by the
    /// session router. Definition and per-tick records cross the same observer contract.</summary>
    /// <remarks>A row's adjacency preparation resolves its neighbours here while the rows prepared before it in the same
    /// wave hold their prepared ticks, so a local neighbour's document is read through
    /// <see cref="WorldServer.Configuration"/>, the member that stays readable across a held tick, never through
    /// <see cref="WorldServer.Definition"/>, which refuses one.</remarks>
    public bool TryGetProjection(string name, out WorldDefinition? definition, out Func<IClientSink, IDisposable>? attach, out WorldRenderEnvelope? envelope, out IWorldAdjacencySource? adjacencies) {
        if (m_remoteAuthorities.TryGetValue(
            key: name,
            value: out var remote
        )) {
            definition = remote.Definition;
            attach = remote.ProjectionSink;
            envelope = null;
            adjacencies = null;
            return true;
        }

        if (m_instances.TryGetValue(
            key: name,
            value: out var instance
        )) {
            definition = instance.Server.Configuration;
            attach = instance.Server.ProjectionSink;
            envelope = instance.Server.Envelope;
            adjacencies = instance.Server.Adjacencies;
            return true;
        }

        definition = null;
        attach = null;
        envelope = null;
        adjacencies = null;
        return false;
    }
    /// <summary>Arms the live pause lever for a running instance (see <see cref="WorldInstance.IsPaused"/>) —
    /// <c>world.rate pause</c>'s door. Refuses an unknown name and a rate-0 world by name: a rate-0 world already
    /// never steps (the document's own durable stop), so the live lever would only duplicate that under a
    /// misleading name — the caller should read <c>world.rate</c> to see the distinction rather than pause a world
    /// that was already stopped. Pausing an already-paused instance is a no-op that still reports success (the
    /// caller asked for a state that already holds).</summary>
    /// <param name="name">The instance name — the boot instance included.</param>
    /// <param name="reason">The refusal reason, naming which rule fired, on failure.</param>
    /// <returns><see langword="true"/> when the lever is armed (or already was).</returns>
    public bool TryPause(string name, out string reason) {
        if (!m_instances.TryGetValue(
            key: name,
            value: out var instance
        )) {
            reason = $"no instance named '{name}'";

            return false;
        }

        return instance.TryPause(reason: out reason);
    }
    /// <summary>Releases the live pause lever, resuming a running instance's schedule exactly where its accumulator
    /// held it (see <see cref="WorldInstance.ScheduleAccumulatorTicks"/> — no skew) — <c>world.rate resume</c>'s
    /// door. Refuses only an unknown name; resuming an instance that was never paused (or is already resumed) is a
    /// no-op echo, never a refusal (see <paramref name="wasPaused"/>).</summary>
    /// <param name="name">The instance name — the boot instance included.</param>
    /// <param name="wasPaused">Whether the lever was actually holding this instance before this call — the caller
    /// uses this to distinguish an actual resume from a no-op echo in its own read-back.</param>
    /// <param name="reason">The refusal reason on failure (an unknown name only).</param>
    /// <returns><see langword="true"/> when the instance exists (paused or not).</returns>
    public bool TryResume(string name, out bool wasPaused, out string reason) {
        if (!m_instances.TryGetValue(
            key: name,
            value: out var instance
        )) {
            wasPaused = false;
            reason = $"no instance named '{name}'";

            return false;
        }

        wasPaused = instance.Resume();
        reason = string.Empty;

        return true;
    }
    /// <summary>Starts a new instance from a world document and admits it under <paramref name="name"/>. Constructs a
    /// fresh <see cref="WorldPopulation"/>, <see cref="WorldRenderEnvelope"/> and an empty <see cref="IWorldMachineHost"/>
    /// (via <c>m_machineHostFactory</c>), and hands it the host's one account (<see cref="WorldOwnedWorlds"/>), the only
    /// thing it shares with another instance.</summary>
    /// <param name="name">The console-facing name; refused if empty, reserved, not a safe name or already running.</param>
    /// <param name="path">The world document path, resolved like <c>--world</c>: rooted, or relative to the current
    /// directory.</param>
    /// <param name="instance">The started instance, when this returns <see langword="true"/>.</param>
    /// <param name="reason">The refusal reason, naming which rule fired — a running count belongs in neither this
    /// sentence nor the verb's description, since one of them always goes stale first.</param>
    /// <returns><see langword="true"/> when the instance started and was admitted.</returns>
    public bool TryStart(string name, string path, out WorldInstance? instance, out string reason) =>
        TryStartCore(name: name, path: path, instance: out instance, reason: out reason);
    /// <summary>Starts an instance under a name an operator wrote: refuses one carrying
    /// <see cref="GeneratedName.FileJoiner"/>, the character the engine joins the names of the instances it starts
    /// itself with (<see cref="WorldSessionResolver.FreshInstanceName"/>), and otherwise does what
    /// <see cref="TryStart"/> does.</summary>
    /// <param name="name">The operator's instance name.</param>
    /// <param name="path">The world document path, resolved as <see cref="TryStart"/> resolves it.</param>
    /// <param name="instance">The started instance, when this returns <see langword="true"/>.</param>
    /// <param name="reason">The refusal reason, naming which rule fired.</param>
    /// <returns><see langword="true"/> when the instance started and was admitted.</returns>
    public bool TryStartAuthored(string name, string path, out WorldInstance? instance, out string reason) {
        if (!GeneratedName.TryValidateAuthoredFile(
            name: name,
            reason: out reason
        )) {
            instance = null;

            return false;
        }

        return TryStart(
            instance: out instance,
            name: name,
            path: path,
            reason: out reason
        );
    }

    // A private, exclusively owned load from this observation call, already validated and drawn for this exact
    // instance name and origin. It has not been published to a server or a remote observer.
    private sealed record PreparedInstanceDocument(string Name, string Path, WorldDefinitionAdmission Admission, bool Shared);

    private bool TryStartCore(string name, string path, out WorldInstance? instance, out string reason, PreparedInstanceDocument? prepared = null) {
        instance = null;

        if (!m_admitsSpawn) {
            reason = "this host admits rows only through activation";

            return false;
        }

        // An instance name is spelled into narration, keys and the names the resolver mints, so it holds to the one
        // safe-name rule (no separator, reserved character or bare '.'/'..').
        if (!SafeName.TryParse(
            candidate: name,
            name: out _,
            reason: out var nameReason
        )) {
            reason = $"'{name}' is not a safe instance name: {nameReason}";

            return false;
        }

        if (string.Equals(
            a: name,
            b: BootInstanceName,
            comparisonType: StringComparison.Ordinal
        )) {
            reason = $"'{BootInstanceName}' names the world this process booted with and cannot be reused";

            return false;
        }

        if (m_instances.ContainsKey(key: name)) {
            reason = $"an instance named '{name}' is already running";

            return false;
        }

        if (m_account is not { } account) {
            reason = "this host has admitted no boot row, so it holds no account for an instance's identities";

            return false;
        }

        if (!WorldFileOrigin.TryResolveCanonicalPath(
            path: path,
            resolved: out var resolvedPath
        )) {
            reason = $"no file at '{path}'";

            return false;
        }

        // A file-backed neighbour resolver, beside the instance document itself. A quilt neighbour started
        // this way clears the same cross-document adjacency proof a top-level --world boot does (see
        // WorldDefinitionLoader.TryResolve). No cloud-backed half here; a neighbour reachable only through
        // the cloud refuses by name like any other unreachable resolver.
        var instanceNeighbours = new WorldFileNeighbourResolver(
            baseDirectory: () => WorldDocumentPaths.DirectoryOf(documentPath: resolvedPath),
            catalogFingerprint: m_catalogFingerprint,
            catalog: m_machineCatalog
        );

        // Asked before the load, which is when the answer is still a prediction of what the load will do rather
        // than a trace of what it did: a held image standing for this path is what the load is about to compose from.
        if ((prepared is not null) && (
            !string.Equals(a: prepared.Name, b: name, comparisonType: StringComparison.Ordinal) ||
            !string.Equals(a: prepared.Path, b: resolvedPath, comparisonType: PuckPaths.Comparison)
        )) {
            reason = "the prepared document belongs to a different instance or origin";
            return false;
        }

        var documentShared = (prepared?.Shared ?? WorldDefinitionFileSource.HoldsComposedDocument(
            catalogFingerprint: m_catalogFingerprint,
            resolvedPath: resolvedPath
        ));

        // A neighbour boot has no tape of its initial words. Refuse private sites instead of opening a live key.
        var keys = m_scenario ? WorldPrivateDrawKeys.Missing : WorldPrivateDrawKeys.Create();
        var admission = prepared?.Admission;
        if (admission?.Definition.AuthoredState.Any(r => r.Draw?.PrivateStream == true) == true) { admission = null; }

        if ((admission is null) && !WorldDefinitionLoader.TryLoadFileForAdmission(
            keys: keys,
            catalog: m_machineCatalog,
            catalogFingerprint: m_catalogFingerprint,
            admission: out admission,
            contentHash: out _,
            instanceIdentity: name,
            neighbours: instanceNeighbours,
            path: resolvedPath,
            reason: out reason
        )) {
            if (m_scenario && reason.Contains("PrivateDrawSeedMissing", StringComparison.Ordinal)) {
                reason = $"MissingPrivateDraw: scenario instance '{name}' has no recorded private draw words. {reason}";
            }
            return false;
        }
        var definition = admission!.Definition;

        m_documentShared[name] = documentShared;

        // A cabinet's content is authored relative to the document that declares it, and the file load gave the
        // definition that document's directory, so a neighbour started here reads its cartridges from beside its
        // document, as the booted world does.
        var machines = m_machineHostFactory(
            [],
            [],
            m_narration
        );
        WorldInstance started;
        IWorldAddonHost? addons = null;
        WorldAdjacencyFields? adjacencies = null;

        // Construction can touch the file system. This runs on the FIXED-STEP THREAD — world.instance.start routes
        // Simulation — where an escaping exception kills the pump and takes every world in the process down with it, the
        // boot world included. An IO failure here is a refusal like any other; nothing about it is worth the whole
        // session.
        try {
            var server = new WorldServer(
                definition: definition!,
                population: new WorldPopulation(definition: definition!, navigationJobs: m_jobs),
                profiles: account,
                envelope: new WorldRenderEnvelope(),
                machines: machines,
                instanceIdentity: name,
                authorityIdentity: LifetimeAuthority(name: name, declaredNamespace: definition!.Host.AuthorityNamespace),
                drawKeys: keys,
                // The receipt travels when it names this exact document and the catalog this host validates
                // against; a loader that deferred provider admission to a different catalog leaves construction
                // to prove it.
                admission: (admission!.AppliesTo(definition: definition!, machines: machines.ValidationCatalog)
                    ? admission
                    : null),
                jobs: m_jobs
            );

            adjacencies = new WorldAdjacencyFields(
                instances: this,
                sourceInstanceName: name
            );

            server.Neighbours = instanceNeighbours;
            server.Adjacencies = adjacencies;
            if (m_addonHostFactory is { } addonFactory) {
                addons = addonFactory(definition, server);
                server.AttachAddons(runtime: addons);
            } else if (definition.Addons.Any(predicate: row => row.Enabled)) {
                throw new InvalidOperationException(message: "Enabled addons require the host's addon factory.");
            }

            // The identical two-line pattern WorldBootComposition wires for the boot instance's own transport (a
            // WorldServer implements IWorldServerHost directly — see LoopbackTransport's own remarks) — one
            // transport per instance uniformly, never a special case reserved for boot. Federation is the SAME
            // process-wide authenticator/subject a desktop's boot row signs under — a desktop is one authenticated
            // namespace, never one key per spawned row (see WorldFederationIdentity's own remarks).
            var transport = new LoopbackTransport(server: server, boundary: m_linkBoundary);

            started = new WorldInstance(
                name: name,
                origin: () => resolvedPath,
                server: server,
                ownedMachines: machines,
                link: transport,
                federation: Boot!.Federation,
                documentOrigin: new WorldFileOrigin(
                    catalog: m_machineCatalog,
                    catalogFingerprint: m_catalogFingerprint,
                    resolvedPath: resolvedPath
                ),
                ownedAdjacencies: adjacencies,
                ownedAddons: addons
            ) {
                ConsoleLink = ((ConsoleRows is { } rows) ? transport.ForConsole(row: rows(arg: name)) : null),
            };
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or System.Security.SecurityException)) {
            addons?.Dispose();
            adjacencies?.Dispose();
            machines.Dispose();
            reason = $"'{name}' could not start — {exception.Message}";

            return false;
        }

        Admit(row: started);
        instance = started;
        reason = string.Empty;

        return true;
    }

    /// <summary>Retires a running instance now and disposes what it owned, whatever custody it holds: for a row whose
    /// durable image already carries everything it holds (a silo row after its final checkpoint), one that committed
    /// nothing (a failed activation), or a crashed authority's stale object that a restart replaces from its image and
    /// crossing log. An operator's stop is <see cref="Stop"/>, which never discards custody. The boot instance is
    /// refused: retiring it would leave the container's client, seats, tape and console verbs holding a server nothing
    /// steps.</summary>
    /// <param name="name">The console-facing instance name.</param>
    /// <param name="reason">The refusal reason on failure.</param>
    /// <returns><see langword="true"/> when the instance was retired.</returns>
    public bool TryRetire(string name, out string reason) {
        if (!TryRetirable(instance: out var instance, name: name, reason: out reason)) {
            return false;
        }
        Retire(instance: instance);
        return true;
    }

    // The refusals every retirement shares: the boot instance, an unknown name, and a row presenting a local seat.
    private bool TryRetirable(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldInstance? instance, out string reason) {
        if (string.Equals(
            a: name,
            b: BootInstanceName,
            comparisonType: StringComparison.Ordinal
        )) {
            instance = null;
            reason = $"'{BootInstanceName}' is the world this process booted with — close the process to stop it";

            return false;
        }

        if (!m_instances.TryGetValue(
            key: name,
            value: out instance
        )) {
            reason = $"no instance named '{name}'";

            return false;
        }

        // A followed local seat keeps its roster participant/device binding while its body lives in this instance.
        // Removing the instance first would leave the router pointing at a name nothing steps, so no input or portal
        // crossing could ever bring that participant home. Automatic reaping reaches this method only AFTER a
        // committed transfer has republished the router, so this guard affects the explicit operator stop alone.
        for (var slot = 0; (slot < m_seats.SeatCount); slot++) {
            if (
                m_seats.IsOccupied(slot: slot) &&
                (m_seats.RoutedEndpoint(slot: slot) is { } endpoint) &&
                string.Equals(
                a: endpoint.Identity,
                b: name,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                instance = null;
                reason = $"'{name}' is presenting local seat {(slot + 1)} — transfer that traveler out before stopping the instance";

                return false;
            }
        }
        reason = string.Empty;
        return true;
    }
    // The one door a custody peer enters m_custodyPeers by (Admit calls it for every row, boot, spawned or silo-activated).
    // An identity another live instance answers to is refused by name, so a peer is never silently replaced: custody and
    // entity addresses are keyed by this identity. Two instances of one document differ by LifetimeAuthority.
    private void AssignCustodyPeer(string identity, IWorldCustodyPeer peer) {
        if (!m_custodyPeers.TryAdd(key: identity, value: peer) && !ReferenceEquals(objA: m_custodyPeers[identity], objB: peer)) {
            throw new InvalidOperationException(message: $"custody identity '{identity}' is already answered to by another live world in this federation; two worlds cannot share an authority identity");
        }
    }
    // Removes a row from every host table and disposes it.
    private void Retire(WorldInstance instance) {
        var name = instance.Name;

        _ = m_custodyPeers.TryRemove(item: new KeyValuePair<string, IWorldCustodyPeer>(key: instance.Server.AuthorityIdentity, value: instance.Server));
        _ = m_instances.Remove(key: name);
        _ = m_deferredReaps.Remove(item: name);
        _ = m_stopping.Remove(item: name);
        _ = m_stopNarrated.Remove(key: name);
        InstancesChanged();
        _ = m_documentShared.Remove(key: name);
        // A stopped row answers for no transfer. An in-doubt transfer addressed to it waits, by authority, for the
        // row that next claims it: a destination recovered from its crossing log answers what that log holds.
        for (var index = 0; (index < m_inDoubtTransfers.Count); index++) {
            if (ReferenceEquals(
                objA: m_inDoubtTransfers[index].TargetAuthority?.Local,
                objB: instance
            )) {
                m_inDoubtTransfers[index] = m_inDoubtTransfers[index] with { TargetAuthority = null, RecoveryAuthority = instance.Server.AuthorityIdentity };
            }
        }
        RemoveSourceForwarding(source: instance.Server);
        foreach (var (_, forwarded) in m_forwardedBodies.Entries) {
            if (
                (forwarded.Authority is WorldDeferredForwardedAuthority deferred) &&
                (deferred.DescribeForCheckpoint().DestinationAuthority == instance.Server.AuthorityIdentity)
            ) {
                deferred.Invalidate();
            }
        }
        if (m_authorityEndpoints.Remove(
            key: name,
            value: out var retiredEndpoint
        )) {
            retiredEndpoint.Dispose();
        }

        // Retirement clears retention once TryRetirable's local-follow guard proves it cannot orphan presentation.
        // A later name reuse (a fresh world.instance.start under the same spelling) starts out with ordinary
        // reap-on-empty rather than inheriting a persistence flag from an instance that no longer exists.
        m_retainedInstances.Remove(item: name);
        // This is BOTH the explicit-stop AND the ReapIfEmpty apply path, so a resolver-minted name going away here —
        // by either route — is exactly the moment WorldSessionResolver needs to hear about: its cached generation
        // record for whatever (destination, scope key) minted this name is cleared, so the NEXT scoped resolution
        // mints a genuinely new generation rather than reusing a name nothing answers to any more. A no-op for a name
        // the resolver never minted.
        m_resolver.NotifyInstanceRetired(instanceName: name);
        CloseScreenSessions(owner: name);
        instance.Dispose();
    }

    /// <summary>The boot row this host currently steps, or <see langword="null"/> for a boot-free host (a hosted
    /// silo admits no boot row). Every boot-only member below is a no-op while this is
    /// <see langword="null"/>.</summary>
    public WorldInstance? Boot => m_instances.GetValueOrDefault(key: BootInstanceName);
    /// <summary>Every admitted row's name, ordinal-sorted.</summary>
    public IReadOnlyList<string> Names {
        get {
            if (m_names is not null) { return m_names; }
            var names = m_instances.Keys.ToArray();

            Array.Sort(array: names, comparer: StringComparer.Ordinal);
            return m_names = Array.AsReadOnly(array: names);
        }
    }

    private IReadOnlyList<string>? m_names;

    /// <summary>Gets the source path every admitted row answers for (<see cref="WorldInstance.SourcePath"/>), the boot
    /// row's first: one list instance while the rows and the boot row's origin stand, so a reader polling it each step
    /// compares a reference.</summary>
    public IReadOnlyList<string> SourcePaths {
        get {
            var names = Names;
            var boot = Boot?.SourcePath;

            if (ReferenceEquals(objA: names, objB: m_sourcePathsNames) && string.Equals(a: boot, b: m_sourcePathsBoot, comparisonType: StringComparison.Ordinal)) { return m_sourcePaths; }
            var paths = new List<string>(capacity: names.Count);

            if (boot is not null) { paths.Add(item: boot); }
            foreach (var name in names) {
                if (!string.Equals(a: name, b: BootInstanceName, comparisonType: StringComparison.Ordinal)) { paths.Add(item: m_instances[name].SourcePath); }
            }
            m_sourcePathsNames = names;
            m_sourcePathsBoot = boot;
            return m_sourcePaths = paths.AsReadOnly();
        }
    }

    private IReadOnlyList<string> m_sourcePaths = [];
    private IReadOnlyList<string>? m_sourcePathsNames;
    private string? m_sourcePathsBoot;

    /// <summary>Initializes an empty registry — no row is admitted by construction. <see cref="AdmitBoot"/> admits a
    /// desktop's one boot row; <see cref="Admit"/> is the general door every other row (a desktop's own spawn/resolve
    /// arms, a hosted silo's activation mailbox) enters through.</summary>
    /// <param name="seats">The local seats this host embodies — <see cref="WorldEmbodiedSeats.None"/> for a host
    /// with none.</param>
    /// <param name="resolver">The transport-neutral local session resolver <see cref="ResolveAndEnqueueCoalescedTransfers"/>
    /// consumes.</param>
    /// <param name="machineId">This host's own persisted id, stamped into every mint this host performs.</param>
    /// <param name="stateRoot">The host's state root.</param>
    /// <param name="applicationStopping">Cancelled on host shutdown — closes every persistent federation lane before a
    /// companion authority observes an ordinary shutdown as a live-path outage.</param>
    /// <param name="machineHostFactory">Builds a fresh <see cref="IWorldMachineHost"/> over a spawned instance's own
    /// declared screens and the composition root's registered engines — see <see cref="TryStart"/>.</param>
    /// <param name="admitsSpawn">Whether <see cref="TryStart"/> may mint a brand-new row from a document path — a
    /// desktop's own spawn/resolve arms need this; a hosted silo refuses it by name, since a row there exists only
    /// through the activation door.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <param name="catalogFingerprint">The stable fingerprint of the selected host machine catalog.</param>
    /// <param name="machineCatalog">The selected host machine catalog, or null for structural-only test hosts.</param>
    /// <param name="travelerRouteStarted">Told of each traveler route wrapper a committed federated transfer newly
    /// creates for a followed local seat, on the thread publishing the transfer, after the wrapper and its published
    /// endpoint exist and before the seat's commit turn is held and its claim published through
    /// <see cref="WorldRemoteAuthority.PublishClaim"/>. A later crossing by the same seat reuses the cached wrapper and
    /// publishes its claim without the route gate, and is not reported. A route observed on the wrapper inside the
    /// callback reaches no seat until the claim stands. Null in every production composition; a verification harness
    /// passes it to place an observed route before, during or after the claim.</param>
    /// <param name="pacing">The live host pacing policy shared by every instance's replay stepper. A non-launcher
    /// host defaults to inline wall-clock pacing.</param>
    /// <param name="addonHostFactory">The composition root's shared addon mount path for spawned rows.</param>
    /// <param name="presents">Whether a presentation reads the host's screen sessions; a headless host passes
    /// <see langword="false"/>, and its session mirrors drop the snapshots their destinations send.</param>
    /// <param name="jobs">The engine's job pool every spawned row's server forks its partitioned tick phases onto, or
    /// <see langword="null"/> for serial servers.</param>
    /// <param name="scenario">Whether neighbour starts run in a deterministic scenario with no live entropy.</param>
    /// <param name="waitsForAdmissions">Whether the pump waits for a document an observation or an adjacency starts to
    /// be admitted, so it resolves at the boundary that first asks: a host whose stepping must reproduce waits; a live
    /// World's, whose pump also produces frames, passes <see langword="false"/> and resolves at a later boundary
    /// (<see cref="WorldDocumentAdmissions"/>).</param>
    /// <param name="linkBoundary">The local pump window shared by links to the worlds it steps.</param>
    /// <param name="narrationSink">The sink the host's own narration reaches from construction on, or
    /// <see langword="null"/> for one attached later through <see cref="AttachNarrationSink"/>. A composition that
    /// admits its boot row as it builds the host passes it here: admitting that row settles its screen sessions, which
    /// start the worlds its paintings and screens show, and a refused start narrates its reason then, before any later
    /// attachment could hear it.</param>
    public WorldInstanceHost(IWorldEmbodiedSeats seats, WorldSessionResolver resolver, Guid machineId, WorldStateRoot stateRoot, CancellationToken applicationStopping, Func<IReadOnlyList<WorldScreen>, IEnumerable<IMachineEngine>, WorldOutputHub?, IWorldMachineHost> machineHostFactory, bool admitsSpawn = true, string catalogFingerprint = "", IMachineValidationCatalog? machineCatalog = null, Action<WorldRemoteAuthority>? travelerRouteStarted = null, HostPacing? pacing = null, Func<WorldDefinition, WorldServer, IWorldAddonHost>? addonHostFactory = null, bool presents = true, Puck.Hosting.Jobs.JobPool? jobs = null, bool scenario = false, WorldLinkBoundary? linkBoundary = null, IWorldNarrationSink? narrationSink = null, bool waitsForAdmissions = true) {
        if (narrationSink is not null) {
            _ = m_narration.AttachNarrationSink(sink: narrationSink);
        }

        m_presents = presents;
        m_scenario = scenario;
        m_linkBoundary = (linkBoundary ?? new WorldLinkBoundary());
        m_pacing = (pacing ?? HostPacing.WallClockInline);
        m_jobs = jobs;
        ArgumentNullException.ThrowIfNull(argument: seats);
        ArgumentNullException.ThrowIfNull(argument: resolver);
        ArgumentNullException.ThrowIfNull(argument: stateRoot);
        ArgumentNullException.ThrowIfNull(argument: machineHostFactory);

        m_seats = seats;
        m_resolver = resolver;
        m_machineId = machineId;
        m_stateRoot = stateRoot;
        m_applicationStopping = applicationStopping;
        m_catalogFingerprint = catalogFingerprint;
        m_machineCatalog = machineCatalog;
        m_admissions = new WorldDocumentAdmissions(catalog: machineCatalog, catalogFingerprint: catalogFingerprint, jobs: m_jobs, waits: waitsForAdmissions);
        m_machineHostFactory = machineHostFactory;
        m_addonHostFactory = addonHostFactory;
        m_admitsSpawn = admitsSpawn;
        m_travelerRouteStarted = travelerRouteStarted;
        m_stepThread = new WorldStepThread(boundary: m_linkBoundary, jobs: m_jobs, narration: m_narration);
    }

    /// <summary>Admits <paramref name="row"/> into the registry under its own name — the one place a row enters this
    /// host, whether that row is a desktop's boot instance, a desktop's spawned/resolved instance, or a hosted
    /// silo's activated grain.</summary>
    /// <param name="row">The fully constructed row (server wired, adjacencies attached, federation/origin set).</param>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A row of this name is already admitted.</exception>
    public void Admit(WorldInstance row) {
        ArgumentNullException.ThrowIfNull(argument: row);

        if (m_instances.ContainsKey(key: row.Name)) {
            throw new ArgumentException(
                message: $"an instance named '{row.Name}' is already admitted",
                paramName: nameof(row)
            );
        }

        AssignCustodyPeer(identity: row.Server.AuthorityIdentity, peer: row.Server);
        row.Server.Boundary = m_linkBoundary;
        row.Server.TransferForwarder = this;
        row.Server.AvatarModules = m_avatarModules;
        m_avatarModules.AddExports(definition: row.Server.Definition);
        row.Server.CustodyPeers = ResolveCustodyPeer;
        m_instances[row.Name] = row;
        // A resolved generation's instance comes to run here, so its generation is minted here.
        m_resolver.NoteRunning(instanceName: row.Name);
        _ = m_issuedAuthorities.Add(item: row.Server.AuthorityIdentity);
        if (
            row.Server.AuthorityIdentity.StartsWith(
                value: $"{row.Name}{GeneratedName.FileJoiner}",
                comparisonType: StringComparison.Ordinal
            ) &&
            int.TryParse(
                s: row.Server.AuthorityIdentity.AsSpan(start: (row.Name.Length + 1)),
                style: System.Globalization.NumberStyles.None,
                provider: System.Globalization.CultureInfo.InvariantCulture,
                result: out var lifetime
            ) &&
            (lifetime > 0)
        ) {
            _ = m_issuedAuthorities.Add(item: row.Name);
            m_startedLifetimes[row.Name] = Math.Max(
                val1: m_startedLifetimes.GetValueOrDefault(key: row.Name),
                val2: lifetime
            );
        }
        InstancesChanged();
        _ = EndpointFor(instance: row);
        ResolveForwardedRecoveries();
        SettleScreenSessions(
            instance: row,
            stepped: false
        );
        RecordAdmittedCompanion(row: row);
        Admitted?.Invoke(row);
    }
    /// <summary>Admits <paramref name="row"/> as this host's one boot row and seeds every embodied local seat's
    /// route to it — a desktop's one-time boot admission, never called by a boot-free host.</summary>
    /// <param name="row">The boot row, named <see cref="BootInstanceName"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="row"/> is not named <see cref="BootInstanceName"/>.</exception>
    public void AdmitBoot(WorldInstance row) {
        ArgumentNullException.ThrowIfNull(argument: row);

        if (!string.Equals(
            a: row.Name,
            b: BootInstanceName,
            comparisonType: StringComparison.Ordinal
        )) {
            throw new ArgumentException(
                message: $"a boot row must be named '{BootInstanceName}'",
                paramName: nameof(row)
            );
        }

        // The account is taken before the row is admitted: admission settles the boot row's screen sessions, which start
        // the worlds its paintings and screens show, and every row started there shares this account.
        m_account = row.Server.Account;
        Admit(row: row);
        var bootEndpoint = EndpointFor(instance: row);
        // A world declaring fewer local seats than the host's seat ceiling (m_seats.SeatCount) has no entity-table
        // row for the seats it did not declare — Population.Capacity is the entity table's real size.
        var routedSeats = Math.Min(
            val1: m_seats.SeatCount,
            val2: row.Server.Population.Capacity
        );

        for (var slot = 0; (slot < routedSeats); slot++) {
            m_seats.PublishRoute(
                slot: slot,
                endpoint: bootEndpoint,
                entity: new WorldEntityAddress(
                    Authority: row.Server.AuthorityIdentity,
                    Index: slot,
                    Generation: row.Server.Population.Generation(index: slot)
                )
            );
        }
        m_seats.ConfigureLeave(leave: LeaveRosterSeat);
    }
    /// <summary>Releases a row held under <see cref="WorldInstance.AwaitingMirrors"/> — clears the hold and starts
    /// this row's own door, if it has one (readiness is a promise to step, so a held row's door stays unstarted
    /// until this call). The caller decides WHEN every adjacency handle this row depends on is primed or
    /// Unavailable by name; this method only performs the state transition once that decision is made.</summary>
    /// <param name="row">The held row to release.</param>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> is <see langword="null"/>.</exception>
    public void ReleaseHold(WorldInstance row) {
        ArgumentNullException.ThrowIfNull(argument: row);

        row.AwaitingMirrors = false;

        if (
            (row.Door is { } door) &&
            (row.ListenEndpoint is { Length: > 0 } listen)
        ) {
            door.Start(listen: listen);
        }
    }
    /// <summary>Substitutes the <see cref="IWorldPeerCall"/> a transfer resolving <paramref name="instanceName"/> as
    /// a LOCAL destination reaches — the one seam a caller may decorate to reach a reserved-but-uncommitted or
    /// in-doubt transfer in-process, exercising the same recovery path a lost transport answer takes over a real
    /// socket. Never consulted for a remote destination, and never set outside verification: production resolution
    /// always calls straight through to the row's own server.</summary>
    /// <param name="instanceName">The destination row's registry name.</param>
    /// <param name="fault">The decorator to substitute, or <see langword="null"/> to clear a previously set one.</param>
    public void SetPeerCallFault(string instanceName, IWorldPeerCall? fault) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: instanceName);

        if (fault is null) {
            _ = m_peerCallFaults.Remove(key: instanceName);
        } else {
            m_peerCallFaults[instanceName] = fault;
        }
    }

    /// <summary>Builds the peer call for a row resolved as a LOCAL destination, substituting a fault decorator
    /// registered through <see cref="SetPeerCallFault"/> when one is set for <paramref name="local"/>'s own name.</summary>
    private WorldPeerCall LocalPeerCall(WorldInstance local) => new(
        Local: local,
        Remote: null,
        Fault: m_peerCallFaults.GetValueOrDefault(key: local.Name),
        Colocated: (m_colocatedCaller ??= ColocatedCaller)
    );
    private Func<string, WorldTransferCaller?>? m_colocatedCaller;
    // The caller a row of this host is to another row's crossing door: the row whose authority the call names, found by
    // authority identity as a recovery destination is, never by a registry name.
    private WorldTransferCaller? ColocatedCaller(string sourceAuthority) => ((FindRecoveryDestination(authority: sourceAuthority) is { } source)
        ? WorldTransferCaller.Colocated(source: source.Server)
        : null);

    /// <summary>Captures this row's own slice of the host engine's cross-instance tables — see
    /// <see cref="WorldAuthorityHostRowCheckpoint"/>. In-doubt transfers and forwarded bodies are captured as
    /// addresses (destination identity, mobility credential), never the live peer/forwarding arm — a restore
    /// re-materializes a fresh arm from the address on demand.</summary>
    /// <param name="row">The row to capture.</param>
    /// <returns>The row's checkpointed host-engine slice.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> is <see langword="null"/>.</exception>
    public WorldAuthorityHostRowCheckpoint CaptureRow(WorldInstance row) {
        ArgumentNullException.ThrowIfNull(argument: row);

        var inDoubt = new List<WorldInDoubtTransferCheckpoint>();

        foreach (var pending in m_inDoubtTransfers) {
            if (!string.Equals(
                a: pending.Transfer.SourceInstance,
                b: row.Name,
                comparisonType: StringComparison.Ordinal
            )) {
                continue;
            }

            inDoubt.Add(item: CaptureInDoubt(pending: pending));
        }

        // Unbound destinations remain in this table as data, so admission order cannot erase a durable route.
        var forwarded = new List<WorldForwardedBodyCheckpoint>();

        foreach (var incarnation in m_forwardedBodies.RightsOf(left: row.Server)) {
            if (m_forwardedBodies.TryGetValue(left: row.Server, right: incarnation, value: out var body)) {
                forwarded.Add(item: CaptureForwarded(
                    body: body,
                    incarnation: incarnation
                ));
            }
        }

        return new WorldAuthorityHostRowCheckpoint(
            AnnouncedCrossingHolds: [.. m_announcedCrossingHolds
                .Where(predicate: pair => string.Equals(
                    a: pair.Key.Instance,
                    b: row.Name,
                    comparisonType: StringComparison.Ordinal
                ))
                .OrderBy(keySelector: static pair => pair.Key.Seat)
                .Select(selector: pair => (pair.Key.Seat, pair.Value))],
            AppliedTransferHighWater: row.DrainedTransfers.HighWater,
            AppliedTransferIds: [.. row.DrainedTransfers.Above],
            ElapsedEngineTicks: row.ElapsedEngineTicks,
            Follows: row.Server.CaptureFollows(),
            ForwardedBodies: forwarded,
            FreshCounter: m_freshCounters.GetValueOrDefault(key: row.Name),
            Generations: m_resolver.DescribeRunning(instanceName: row.Name),
            InDoubtTransfers: inDoubt,
            IsPaused: row.IsPaused,
            NextGenerationId: m_resolver.NextGenerationId,
            NextTransferId: row.NextTransferId,
            PortalOccupancy: row.PortalOccupancy.Capture(),
            Retained: m_retainedInstances.Contains(item: row.Name),
            ScheduleAccumulatorTicks: row.ScheduleAccumulatorTicks,
            SeededArrivals: [.. m_seededArrivals
                .Where(predicate: pair => string.Equals(
                    a: pair.Key.Instance,
                    b: row.Name,
                    comparisonType: StringComparison.Ordinal
                ))
                .OrderBy(keySelector: static pair => pair.Key.Seat)
                .Select(selector: pair => (pair.Key.Seat, pair.Value))],
            Stopping: m_stopping.Contains(item: row.Name)
        );
    }
    /// <summary>Restores this row's own slice of the host engine's cross-instance tables from a previously captured
    /// checkpoint — the reciprocal of <see cref="CaptureRow"/>. In-doubt transfers retain their destination address,
    /// exact member pairs, and source boundary context even while the destination is unavailable. Reconciliation
    /// binds a later-admitted local destination by authority identity, never by registry name alone. Finalized
    /// forwarding routes retain their original source credential and remain capturable while a destination is
    /// unavailable. Remote destinations reconnect lazily through QUIC using their captured endpoint, definition,
    /// and expected authority identity; no network I/O is required to install this slice. The session resolver takes
    /// back the keys it gave the row and its generation counter (<see cref="WorldSessionResolver.Restore"/>), and each
    /// followed row where it stood against its leader, a delayed follow's lines in flight included.</summary>
    /// <param name="row">The row to restore onto — already admitted (<see cref="Admit"/>), not yet stepped.</param>
    /// <param name="slice">The captured host-engine slice to restore.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An in-doubt or forwarding record has mismatched ownership, duplicate
    /// identities, invalid slots or endpoints, or inconsistent member, definition, or continuation data; a session
    /// key the slice carries already resolves to another instance here; or a follow state names no followed row of
    /// the world. No host slice is installed.</exception>
    public void RestoreRow(WorldInstance row, WorldAuthorityHostRowCheckpoint slice) {
        ArgumentNullException.ThrowIfNull(argument: row);
        ArgumentNullException.ThrowIfNull(argument: slice);

        var restoredTransfers = PrepareInDoubtTransfers(
            row,
            slice.InDoubtTransfers
        );
        var restoredForwarding = PrepareForwardedBodies(
            row,
            slice.ForwardedBodies
        );
        var restoreFollows = row.Server.PrepareFollows(rows: (slice.Follows ?? []));

        // The last check of the slice: it installs only once every key it carries is consistent with this host.
        m_resolver.Restore(
            generations: (slice.Generations ?? []),
            instanceName: row.Name,
            nextGenerationId: slice.NextGenerationId
        );
        restoreFollows();
        row.ScheduleAccumulatorTicks = slice.ScheduleAccumulatorTicks;
        row.ElapsedEngineTicks = slice.ElapsedEngineTicks;
        row.IsPaused = slice.IsPaused;
        row.NextTransferId = slice.NextTransferId;
        row.PortalOccupancy.Restore(rows: slice.PortalOccupancy);

        m_freshCounters[row.Name] = slice.FreshCounter;

        if (slice.Stopping) {
            _ = m_stopping.Add(item: row.Name);
        }
        if (slice.Retained) {
            _ = m_retainedInstances.Add(item: row.Name);
        }

        row.DrainedTransfers.Restore(
            above: slice.AppliedTransferIds,
            highWater: slice.AppliedTransferHighWater
        );

        foreach (var row2 in slice.AnnouncedCrossingHolds) {
            m_announcedCrossingHolds[(row.Name, row2.Seat)] = row2.TransferId;
        }

        foreach (var row2 in slice.SeededArrivals) {
            m_seededArrivals[(row.Name, row2.Seat)] = row2.Border;
        }

        RemoveSourceForwarding(source: row.Server);
        foreach (var forwarded in restoredForwarding) { _ = m_forwardedBodies.Set(left: row.Server, right: forwarded.Incarnation, value: forwarded.Body, replaced: out _); }

        m_inDoubtTransfers.RemoveAll(match: pending => string.Equals(
            a: pending.Transfer.SourceInstance,
            b: row.Name,
            comparisonType: StringComparison.Ordinal
        ));
        m_inDoubtTransfers.AddRange(collection: restoredTransfers);
        ResolveForwardedRecoveries();
    }

    /// <summary><c>world.rate</c>'s read-back payload for one instance — see <see cref="TryDescribeRate"/>.</summary>
    /// <param name="RateHz">The declared <c>simulation.rateHz</c>, verbatim (never validated against a "known
    /// rates" notion here — the document is the source of truth, and a follow-on derived-floor pass owns any
    /// further constraint).</param>
    /// <param name="Stopped"><see langword="true"/> when <paramref name="RateHz"/> is the durable stop (0) — the
    /// instance never steps, by the document's own authoring, regardless of the live pause lever.</param>
    /// <param name="Paused">The live pause lever's own state (<see cref="WorldInstance.IsPaused"/>) — independent of
    /// <paramref name="Stopped"/>, though <see cref="TryPause"/> refuses arming it on an already-stopped instance.</param>
    /// <param name="StepWidthTicks">The engine-tick step width (<c>50400 / RateHz</c>), or <see langword="null"/>
    /// when <paramref name="Stopped"/> (a stopped world has no step period to report).</param>
    /// <param name="CompletedTicks">This instance's own completed-tick count — frozen while stopped or paused.</param>
    /// <param name="Attention">The attention the host last read for the instance.</param>
    /// <param name="StepsAt">The least attention the instance's document steps at.</param>
    /// <param name="LapsedTicks">The completed ticks the host passed over without stepping the instance
    /// (<see cref="WorldInstance.LapsedTicks"/>); the rest of <paramref name="CompletedTicks"/> it stepped.</param>
    /// <param name="BodyAdvances">The simulated body advances the instance's population has run
    /// (<see cref="Server.WorldPopulation.BodyAdvances"/>).</param>
    /// <param name="BodySteers">The producer runs the instance's population has run.</param>
    public readonly record struct WorldInstanceRateStatus(int RateHz, bool Stopped, bool Paused, ulong? StepWidthTicks, ulong CompletedTicks, WorldAttention Attention, WorldAttention StepsAt, ulong LapsedTicks, long BodyAdvances, long BodySteers);
}
