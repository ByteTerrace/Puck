using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>The copies a collect makes of authority state for the frame (<see cref="WorldPresentationFeed"/>), each a pure
/// read of what it is handed. Call on the pump inside the boundary window.</summary>
public static class WorldPresentationCopy {
    /// <summary>Copies an in-session history's window as a frame reads it.</summary>
    /// <param name="history">The history.</param>
    /// <returns>The window, or <see langword="null"/> while the history holds none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="history"/> is <see langword="null"/>.</exception>
    public static WorldHistoryWindow? HistoryWindow(WorldHistory history) {
        ArgumentNullException.ThrowIfNull(argument: history);

        return (((history.OldestTick is { } oldest) && (history.HeadTick is { } head) && (history.CursorTick is { } cursor))
            ? new WorldHistoryWindow(Cursor: cursor, Head: head, Oldest: oldest, WindowTicks: history.WindowTicks)
            : null);
    }
    /// <summary>The lists a copy of the observation table reuses from one collect to the next.</summary>
    public sealed class ObservationScratch {
        internal List<(WorldAuthorityEndpoint Endpoint, WorldRelayedSessionTable Sessions)> Relays { get; } = [];
        internal List<KeyValuePair<(string Owner, int Screen), WorldObservedSession>> Relayed { get; } = [];
    }

    // The identity of one screen session another authority relayed: the endpoint presenting its world, the relayed row
    // and the stamp of the table it came in, kept while all stand in one span of the stream, so a feed keeps its session
    // across deliveries and a new span of the stream is a new session; and the delivered world its source was last found
    // in.
    private sealed class RelayedSessionToken(WorldAuthorityEndpoint endpoint, WorldRelayedSession relayed, WorldStreamStamp table) {
        public WorldAuthorityEndpoint Endpoint { get; } = endpoint;
        public WorldRelayedSession Relayed { get; } = relayed;
        public WorldStreamStamp Table { get; } = table;
        public WorldDefinition? FoundIn { get; set; }

        // Whether the token names a row of the table a span of the same stream relayed.
        public bool Names(WorldAuthorityEndpoint endpoint, in WorldRelayedSession relayed, in WorldStreamStamp table) =>
            ReferenceEquals(objA: Endpoint, objB: endpoint) && (Relayed == relayed) && (Table.Stream == table.Stream) && (Table.Generation == table.Generation);
    }

    /// <summary>Copies the sessions every running world's screens and infinity layers observe, and those another
    /// authority relayed for the screens of a world this process presents from its delivery
    /// (<see cref="WorldInstanceHost.RemoteSessions"/>), each running instance's render envelope and the boot endpoint.
    /// Call on the pump inside the boundary window, after the host settled its sessions.</summary>
    /// <param name="instances">The running world instances.</param>
    /// <param name="held">The table the last copy made, returned again when nothing it holds moved; each session whose
    /// values did not move keeps its record.</param>
    /// <param name="scratch">The lists the copy reuses, or <see langword="null"/> to allocate them.</param>
    /// <returns>The table.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static WorldObservationTable Observations(WorldInstanceHost instances, WorldObservationTable held, ObservationScratch? scratch = null) {
        ArgumentNullException.ThrowIfNull(argument: instances);
        ArgumentNullException.ThrowIfNull(argument: held);

        scratch ??= new ObservationScratch();
        scratch.Relays.Clear();
        scratch.Relayed.Clear();
        instances.RemoteSessions(into: scratch.Relays);
        foreach (var (presented, table) in scratch.Relays) {
            // A table relayed in another span than the one the endpoint's mirror holds says nothing of what it shows.
            if (!table.Holds(span: presented.Mirror.Span)) { continue; }
            foreach (var session in table.Sessions) {
                if (Relayed(endpoint: presented, held: held, session: session, table: table.Stamp) is { } relayed) {
                    scratch.Relayed.Add(item: new(key: (presented.Identity, session.Screen), value: relayed));
                }
            }
        }

        var changed = false;
        var running = held.Running;
        var names = instances.Names;

        if (running.Count != names.Count) {
            changed = true;
        } else {
            foreach (var name in names) {
                if (!running.TryGetValue(key: name, value: out var envelope) || !instances.TryGet(instance: out var instance, name: name) ||
                    (instance is null) || !ReferenceEquals(objA: envelope, objB: instance.Server.Envelope)) {
                    changed = true;
                    break;
                }
            }
        }
        if (changed) {
            var fresh = new Dictionary<string, WorldRenderEnvelope>(comparer: StringComparer.Ordinal);

            foreach (var name in names) {
                if (instances.TryGet(instance: out var instance, name: name) && (instance is not null)) {
                    fresh[name] = instance.Server.Envelope;
                }
            }
            running = fresh;
        }

        var boot = (instances.TryEndpoint(endpoint: out var endpoint, name: WorldDefinitionLoader.BootInstanceName) ? endpoint : null);

        changed |= !ReferenceEquals(objA: boot, objB: held.BootEndpoint);

        var screens = CopySessions(changed: ref changed, held: held.Screens, instances: instances, published: instances.ScreenSessions, relayed: scratch.Relayed);
        var layers = CopySessions(changed: ref changed, held: held.Layers, instances: instances, published: instances.InfinitySessions, relayed: []);

        return (changed ? new WorldObservationTable(bootEndpoint: boot, layers: layers, running: running, screens: screens) : held);
    }
    // Copies one index of published sessions and the relayed ones beside them, keeping each record whose values did not
    // move and the held index itself when no record moved and no key came or went.
    private static IReadOnlyDictionary<TKey, WorldObservedSession> CopySessions<TKey>(WorldInstanceHost instances,
        IReadOnlyDictionary<TKey, WorldObservationSession> published, List<KeyValuePair<TKey, WorldObservedSession>> relayed,
        IReadOnlyDictionary<TKey, WorldObservedSession> held, ref bool changed)
        where TKey : notnull {
        // The host publishes its indexes as dictionaries, whose enumerator a steady collect walks without allocating.
        var sessions = ((published as Dictionary<TKey, WorldObservationSession>) ?? new Dictionary<TKey, WorldObservationSession>(collection: published));
        var moved = ((sessions.Count + relayed.Count) != held.Count);

        foreach (var (key, session) in sessions) {
            if (moved) { break; }
            moved = (!held.TryGetValue(key: key, value: out var was) || !ReferenceEquals(objA: Session(held: was, instances: instances, session: session), objB: was));
        }
        foreach (var (key, session) in relayed) {
            if (moved) { break; }
            moved = (!held.TryGetValue(key: key, value: out var was) || !ReferenceEquals(objA: session, objB: was));
        }
        if (!moved) {
            return held;
        }

        changed = true;

        var copied = new Dictionary<TKey, WorldObservedSession>(capacity: (sessions.Count + relayed.Count));

        foreach (var (key, session) in sessions) {
            copied[key] = Session(held: held.GetValueOrDefault(key: key), instances: instances, session: session);
        }
        // A world this process both runs and presents from another authority's delivery keeps its own sessions.
        foreach (var (key, session) in relayed) {
            _ = copied.TryAdd(key: key, value: session);
        }
        return copied;
    }
    // One relayed screen session's record: the held one while its endpoint, its relayed row and the source the delivered
    // world names for it stand; none when the delivered world carries no session screen at its index. A screen whose
    // picture is the stream's own observes through an admission whose window is the endpoint the world is presented
    // through, so a presentation draws it from the scene it already renders that world with.
    private static WorldObservedSession? Relayed(WorldAuthorityEndpoint endpoint, WorldRelayedSession session, WorldStreamStamp table, WorldObservationTable held) {
        var definition = endpoint.Definition;
        var was = held.Screen(owner: endpoint.Identity, screen: session.Screen);
        var token = (((was?.Token is RelayedSessionToken kept) && kept.Names(endpoint: endpoint, relayed: in session, table: in table)) ? kept : null);

        if ((token is not null) && ReferenceEquals(objA: token.FoundIn, objB: definition)) {
            return was;
        }
        if (WorldSessionRelay.SourceOf(definition: definition, session: in session) is not { } source) {
            return null;
        }
        if ((token is not null) && (was!.Source == source)) {
            token.FoundIn = definition;
            return was;
        }
        token ??= new RelayedSessionToken(endpoint: endpoint, relayed: session, table: table);
        token.FoundIn = definition;

        return new WorldObservedSession(
            GenerationId: 0UL,
            InstanceName: endpoint.Identity,
            Mirror: endpoint.Mirror,
            Observation: ((session.Withheld is null)
                ? new WorldObservationAdmission(
                    CanObserve: true,
                    // Nothing measures a remote world's envelope here: its authority sizes it.
                    Disclose: static _ => null,
                    Ended: false,
                    // The authority proved the session disclosed what the stream is from the relayed run's first tick on,
                    // so the scene the stream feeds is the session's for the deliveries of the span the table was relayed
                    // in from that tick, and no other: the stream's authority cuts it at a restored checkpoint, so the
                    // span carries the timeline too. The run stays open while the tables go on showing the session; the
                    // table that withholds it reaches this process ahead of every record of the tick that ended it and
                    // takes the proof away. The frame is the endpoint mirror's, of that stream (WorldSceneShare.Names),
                    // so no frame of this process's own fan-out or of another stream is judged by it.
                    Proof: new WorldSceneShare(ContentFirst: session.Since, End: null, First: session.Since, Generation: table.Generation, Scene: default, SharesAuthority: true,
                        SharesContent: true, Stream: table.Stream, Timeline: -1L),
                    Session: default,
                    Tier: session.Tier,
                    Token: token,
                    Window: endpoint
                )
                : null),
            Refusal: session.Withheld,
            Source: source,
            Token: token
        );
    }
    // One session's record: the held one while every value it copies is the same.
    private static WorldObservedSession Session(WorldObservationSession session, WorldObservedSession? held, WorldInstanceHost instances) {
        if ((held is not null) && !ReferenceEquals(objA: held.Token, objB: session)) {
            held = null;
        }

        var admission = Admission(held: held?.Observation, instanceName: session.InstanceName, instances: instances, observation: session.Observation);
        // The mirror the session presents: its own, or the image of the class it follows (WorldImageClasses).
        var mirror = session.Mirror.Presented;

        if ((held is not null) && ReferenceEquals(objA: admission, objB: held.Observation) && ReferenceEquals(objA: held.Mirror, objB: mirror) && Equals(objA: held.Source, objB: session.Source) &&
            string.Equals(a: held.InstanceName, b: session.InstanceName, comparisonType: StringComparison.Ordinal) &&
            (held.GenerationId == session.GenerationId) && string.Equals(a: held.Refusal, b: session.Refusal, comparisonType: StringComparison.Ordinal)) {
            return held;
        }

        return new WorldObservedSession(
            GenerationId: session.GenerationId,
            InstanceName: session.InstanceName,
            Mirror: mirror,
            Observation: admission,
            Refusal: session.Refusal,
            Source: session.Source,
            Token: session
        );
    }
    // One admission's record: the held one while every value it copies is the same.
    private static WorldObservationAdmission? Admission(WorldSessionObservation? observation, WorldObservationAdmission? held, string? instanceName, WorldInstanceHost instances) {
        if (observation is null) {
            return null;
        }
        if ((held is not null) && !ReferenceEquals(objA: held.Token, objB: observation)) {
            held = null;
        }

        WorldAuthorityEndpoint? window = null;
        var share = ((instanceName is not null) ? instances.ShareOf(name: instanceName, observation: observation, window: out window) : null);

        if ((held is not null) && (held.Ended == observation.Ended) && (held.CanObserve == observation.CanObserve) && (held.Tier == observation.Tier) &&
            (held.Session == observation.Session) && (held.Proof == share) && ReferenceEquals(objA: held.Window, objB: window)) {
            return held;
        }

        return new WorldObservationAdmission(
            CanObserve: observation.CanObserve,
            Disclose: (held?.Disclose ?? observation.Disclose),
            Ended: observation.Ended,
            Proof: share,
            Session: observation.Session,
            Tier: observation.Tier,
            Token: observation,
            Window: window
        );
    }
    /// <summary>Captures every running world instance's machine presentation, by instance name, and each remote world's
    /// whose machines this process runs a copy of, by its authority's identity
    /// (<see cref="WorldInstanceHost.RemoteMachines"/>). Call on the pump inside the boundary window.</summary>
    /// <param name="instances">The running world instances.</param>
    /// <param name="held">The table the last capture made, returned again when no world's presentation moved.</param>
    /// <param name="scratch">A list the capture reuses for the worlds it reads; it holds them after the call.</param>
    /// <returns>The table.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static WorldMachineTable Machines(WorldInstanceHost instances, WorldMachineTable held, List<KeyValuePair<string, WorldMachinePresentation>> scratch) {
        ArgumentNullException.ThrowIfNull(argument: instances);
        ArgumentNullException.ThrowIfNull(argument: held);
        ArgumentNullException.ThrowIfNull(argument: scratch);

        scratch.Clear();
        foreach (var name in instances.Names) {
            scratch.Add(item: new(key: name, value: ((instances.TryGet(instance: out var instance, name: name) && (instance is not null))
                ? instance.Server.Machines.CapturePresentation()
                : WorldMachinePresentation.None)));
        }
        instances.RemoteMachines(into: scratch);

        var moved = (held.Count != scratch.Count);

        for (var index = 0; (!moved && (index < scratch.Count)); index++) {
            moved = (!string.Equals(a: held.At(index: index).Key, b: scratch[index].Key, comparisonType: StringComparison.Ordinal) || !ReferenceEquals(objA: held.At(index: index).Value, objB: scratch[index].Value));
        }

        return (moved ? new WorldMachineTable(worlds: [.. scratch]) : held);
    }
}
