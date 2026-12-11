using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldGrants {
    // The live unembodied sessions this world admitted, by ordinal, and the epoch each ordinal last carried. The epochs
    // outlive the sessions, so a reused ordinal's next session carries a later epoch and a principal naming a retired
    // one never matches a live session again. A checkpoint carries each session as it stands (CaptureSessions); the
    // screen observing through it is not state of this world, so a restore brings the session back unobserved and a
    // rebuild ends every one (EndSessions). Each session keeps the identity of the admission row that admitted it, so an
    // admission change re-decides each against that row alone (SessionAdmissionChanges).
    private readonly Dictionary<int, SessionEntry> m_sessions = new();
    private readonly Dictionary<int, int> m_sessionEpochs = new();
    // Each admission dispatched but not yet applied, by ordinal: a blocked tick queues the admission, so its ordinal is
    // held until it applies. Only a pending session's admission applies live (DecidePendingSession); an end, a reset or a
    // restore before then drops the reservation and retires its epoch (DropPendingSession), so the queued admission
    // applies nothing and no later session is minted under its principal.
    private readonly Dictionary<int, Principal> m_pendingSessions = new();

    // One past the highest ordinal a session ever took here: the bound a read over every live session walks.
    private int m_sessionOrdinalBound;

    /// <summary>Allocates a local input producer's session identity without minting capabilities. Its input owner
    /// records the actual actor, whose current grants are checked at every submission.</summary>
    internal Principal AdmitInputControllerSession() {
        var session = NextSession();

        // Derived from an already recorded producer/command, so replay derives this admission again as well.
        ApplySessionAdmitted(admitted: new(MintedGrants: [], Session: session, Templates: []));
        return session;
    }
    // The principal the next admission takes: the lowest ordinal no session holds or awaits, at its next epoch.
    private Principal NextSession() {
        var ordinal = 0;

        while (m_sessions.ContainsKey(key: ordinal) || m_pendingSessions.ContainsKey(key: ordinal)) { ordinal++; }
        return Principal.Session(epoch: checked((m_sessionEpochs.GetValueOrDefault(key: ordinal) + 1)), ordinal: ordinal);
    }
    // Whether a principal names a session whose admission was dispatched but has not applied.
    private bool IsPendingSession(Principal principal) =>
        ((principal.Kind == PrincipalKind.Session) && m_pendingSessions.TryGetValue(key: principal.Index, value: out var pending) && (pending == principal));

    // Every admitted session as it stands, in ordinal order: what Restore re-admits.
    private WorldSessionCheckpoint[] CaptureSessions() {
        var sessions = new List<WorldSessionCheckpoint>(capacity: m_sessions.Count);

        foreach (var entry in m_sessions.OrderBy(keySelector: static pair => pair.Key).Select(selector: static pair => pair.Value)) {
            sessions.Add(item: new WorldSessionCheckpoint(
                BodyGeneration: entry.BodyGeneration,
                BodyIndex: entry.BodyIndex,
                Input: entry.Input,
                ObserverEnded: entry.ObserverEnded,
                Session: entry.Principal,
                Tier: entry.Tier,
                Templates: entry.Templates,
                Admission: entry.Admission
            ));
        }

        return [.. sessions];
    }
    // Replaces the session table with a checkpoint's: each session under its own principal, with the body it was
    // embodied in and the input its viewer last forwarded. Its rows were restored with every other grantee's.
    private void RestoreSessions(IReadOnlyList<WorldSessionCheckpoint> sessions) {
        // An admission still queued belongs to the world the restore replaces: it ends with it.
        DropPendingSessions(reason: "world.session.restored");
        m_sessions.Clear();
        NoteInputFactsMoved();

        foreach (var session in sessions) {
            if (session.Session.Kind != PrincipalKind.Session) {
                throw new InvalidOperationException(message: $"the checkpoint's session table names {session.Session.Describe()}, which is not a session principal");
            }
            if (!m_sessions.TryAdd(
                key: session.Session.Index,
                value: new SessionEntry(
                    principal: session.Session,
                    templates: session.Templates
                ) {
                    Admission = session.Admission,
                    Tier = session.Tier,
                    BodyGeneration = session.BodyGeneration,
                    BodyIndex = session.BodyIndex,
                    Input = session.Input,
                    ObserverEnded = session.ObserverEnded,
                }
            )) {
                throw new InvalidOperationException(message: $"the checkpoint's session table holds ordinal {session.Session.Index} twice");
            }

            m_sessionEpochs[session.Session.Index] = Math.Max(
                val1: session.Session.Generation,
                val2: m_sessionEpochs.GetValueOrDefault(key: session.Session.Index)
            );
            m_sessionOrdinalBound = Math.Max(
                val1: m_sessionOrdinalBound,
                val2: (session.Session.Index + 1)
            );
        }
    }

    /// <summary>Determines whether a live session holds <c>observe all</c>, its whole-world view: what its observation
    /// is delivered while it does.</summary>
    /// <param name="session">The session principal.</param>
    /// <returns><see langword="true"/> when the session observes.</returns>
    public bool ObservesAsSession(Principal session) => (
        IsLiveSession(principal: session) &&
        Allows(
            capability: WorldCapability.Observe,
            principal: session,
            subject: GrantSubject.All
        ).IsAllowed
    );
    /// <summary>Determines whether a principal names a live session of this world: its ordinal is admitted and carries
    /// this epoch.</summary>
    /// <param name="principal">The principal.</param>
    /// <returns><see langword="true"/> when the principal is a live session.</returns>
    public bool IsLiveSession(Principal principal) => (
        IsAdmittedSession(principal: principal) &&
        !m_sessions[principal.Index].ObserverEnded
    );

    // Whether a principal names an admitted session, its observer ended or not: the one an end still applies to.
    private bool IsAdmittedSession(Principal principal) => (
        (principal.Kind == PrincipalKind.Session) &&
        m_sessions.TryGetValue(
            key: principal.Index,
            value: out var entry
        ) &&
        (entry.Principal == principal)
    );
    // Whether a principal is a session that no longer acts: never admitted, ended, or its observer ended.
    private bool IsStaleSession(Principal principal) => (
        (principal.Kind == PrincipalKind.Session) &&
        !IsLiveSession(principal: principal)
    );

    /// <summary>Marks a session whose observer faulted or detached itself: from this moment it is not live, so the grant
    /// table holds nothing for it and every submission naming it is refused as stale, until its end applies at the next
    /// step.</summary>
    /// <param name="session">The session principal.</param>
    internal void MarkObserverEnded(Principal session) {
        if (IsAdmittedSession(principal: session)) {
            m_sessions[session.Index].ObserverEnded = true;
            NoteInputFactsMoved();
        }
    }
    /// <summary>Admits an unembodied session: the world's own <c>admission</c> policy decides, through the arrival
    /// verdict an in-process authority receives (<see cref="WorldAdmissionDoor.TryAdmitArrival"/>), what a viewer
    /// observing from <paramref name="sourceAuthority"/> is granted. It takes no population entry and no body: only the
    /// verdict's rows that name a subject are minted, onto a fresh session principal; its body-relative rows wait for
    /// <see cref="TryEmbodySession"/>. Called on the thread that steps this world.</summary>
    /// <param name="sourceAuthority">The authority the viewer observes from.</param>
    /// <param name="session">The admitted session principal, on success.</param>
    /// <param name="tier">What the verdict discloses of this world to the session's observation.</param>
    /// <param name="refusal">The named refusal, on failure.</param>
    /// <returns><see langword="true"/> when the session was admitted.</returns>
    internal bool TryAdmitSession(string sourceAuthority, out Principal session, out WorldDisclosureTier tier, out string refusal) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: sourceAuthority);

        if (WorldAdmissionDoor.TryAdmitArrival(
            entries: Host.Definition.Admission,
            sourceAuthority: sourceAuthority,
            verdict: out var verdict,
            kind: WorldAdmissionArrival.Session
        ) is { } refused) {
            session = default;
            tier = WorldDisclosureTier.Frames;
            refusal = $"a session observing from '{sourceAuthority}' is refused: {refused}";

            return false;
        }

        tier = verdict!.Tier;
        session = NextSession();
        m_pendingSessions[session.Index] = session;
        Host.DispatchServerEvent(
            ordered: false,
            input: true,
            serverEvent: new WorldServerEvent.SessionAdmitted(
                MintedGrants: MintGrants(
                    bodyIndex: 0,
                    grantee: session,
                    named: true,
                    templates: verdict!.Templates
                ),
                Session: session,
                Tier: verdict.Tier,
                Templates: verdict.Templates,
                Admission: verdict.TrustIdentity
            )
        );
        refusal = string.Empty;

        return true;
    }
    /// <summary>Embodies a live session: mints its verdict's body-relative rows (a <c>Drive</c> row over the body, say)
    /// onto the same principal, beside what it already holds. Allocating the body is the population's; this adds only
    /// the authority, so the body is one no remote peer occupies. Called on the thread that steps this world.</summary>
    /// <param name="session">The session principal.</param>
    /// <param name="bodyIndex">The population body the session now drives.</param>
    /// <param name="refusal">The named refusal, on failure.</param>
    /// <returns><see langword="true"/> when the session was embodied.</returns>
    internal bool TryEmbodySession(Principal session, int bodyIndex, out string refusal) {
        if (!IsLiveSession(principal: session)) {
            refusal = $"{session.Describe()} is not a live session on this world";

            return false;
        }

        var entry = m_sessions[session.Index];

        if (entry.BodyIndex is { } embodied) {
            refusal = $"{session.Describe()} is already embodied in body {embodied}";

            return false;
        }

        if (
            (((uint)bodyIndex) >= ((uint)m_population)) ||
            !Host.Population.IsActive(index: bodyIndex)
        ) {
            refusal = $"body {bodyIndex} is not an active body of this world";

            return false;
        }

        // The same rule the grant door holds for any co-driver: a remote-admitted body is its own peer's alone.
        if (Host.Population.IsAdmittedPeer(bodyIndex: bodyIndex)) {
            refusal = $"body {bodyIndex} is {Host.Population.PeerPrincipal(index: bodyIndex).Describe()}'s own; nothing else drives a remote-admitted body";

            return false;
        }

        Host.DispatchServerEvent(
            ordered: false,
            input: true,
            serverEvent: new WorldServerEvent.SessionEmbodied(
                BodyGeneration: Host.Population.Generation(index: bodyIndex),
                BodyIndex: bodyIndex,
                MintedGrants: MintGrants(
                    bodyIndex: bodyIndex,
                    grantee: session,
                    named: false,
                    templates: entry.Templates
                ),
                Session: session
            )
        );
        refusal = string.Empty;

        return true;
    }
    /// <summary>Ends an admitted session, one whose observer ended included: revokes every row it holds and retires its
    /// epoch, so a submission still carrying the principal is refused as stale. Called on the thread that steps this world.</summary>
    /// <param name="session">The session principal.</param>
    /// <param name="refusal">The named refusal, on failure.</param>
    /// <returns><see langword="true"/> when the session ended.</returns>
    internal bool EndSession(Principal session, out string refusal) {
        refusal = string.Empty;
        // A session whose admission is still queued ends here: its admission, when it drains, finds no reservation and
        // applies nothing, so neither is taped.
        if (IsPendingSession(principal: session)) {
            DropPendingSession(reason: "world.session.ended", session: session);
            return true;
        }
        if (!IsAdmittedSession(principal: session)) {
            refusal = $"{session.Describe()} is not a live session on this world";

            return false;
        }

        Host.DispatchServerEvent(
            ordered: false,
            input: true,
            serverEvent: new WorldServerEvent.SessionEnded(Session: session)
        );

        return true;
    }
    /// <summary>Decides a live session admission as it applies: only a session whose reservation still stands is
    /// admitted, against its admitting row as the admission section stands now, so an admission queued across an
    /// admission change is re-decided as an admitted session is (<see cref="SessionAdmissionChanges"/>). A row gone or
    /// at another tier drops the reservation; a row whose grants changed admits the session under its current
    /// grants.</summary>
    /// <param name="admitted">The dispatched admission.</param>
    /// <returns>The admission to apply and tape, or <see langword="null"/> when none applies.</returns>
    internal WorldServerEvent.SessionAdmitted? DecidePendingSession(WorldServerEvent.SessionAdmitted admitted) {
        var session = admitted.Session;

        if (!IsPendingSession(principal: session)) { return null; }
        if (admitted.Admission is not { } admission) { return admitted; }
        if ((WorldAdmissionDoor.AdmittingArrivalRow(entries: Host.Definition.Admission, admission: admission, kind: WorldAdmissionArrival.Session) is not { } row) ||
            (row.Tier != admitted.Tier)) {
            DropPendingSession(reason: "world.session.unadmitted", session: session);
            return null;
        }
        return (row.Grants.SequenceEqual(second: admitted.Templates)
            ? admitted
            : (admitted with { Templates = row.Grants, MintedGrants = MintGrants(bodyIndex: 0, grantee: session, named: true, templates: row.Grants) }));
    }
    // Drops a session whose admission was dispatched but has not applied: its epoch retires, so no later session is
    // minted under its principal, and its observation detaches.
    private void DropPendingSession(Principal session, string reason) {
        _ = m_pendingSessions.Remove(key: session.Index);
        m_sessionEpochs[session.Index] = Math.Max(
            val1: session.Generation,
            val2: m_sessionEpochs.GetValueOrDefault(key: session.Index)
        );
        if (m_host is not null) { Host.DetachSessionSink(reason: reason, session: session); }
    }
    private void DropPendingSessions(string reason) {
        foreach (var pending in m_pendingSessions.Values.ToArray()) { DropPendingSession(reason: reason, session: pending); }
    }
    /// <summary>Applies an admitted session: registers it under its epoch and installs its rows through the ordinary
    /// grant door.</summary>
    /// <param name="admitted">The event.</param>
    internal void ApplySessionAdmitted(WorldServerEvent.SessionAdmitted admitted) {
        var session = admitted.Session;

        if (IsPendingSession(principal: session)) { _ = m_pendingSessions.Remove(key: session.Index); }
        // An epoch never moves backward, so a re-driven admission of an earlier epoch never reopens a later one.
        m_sessionEpochs[session.Index] = Math.Max(
            val1: session.Generation,
            val2: m_sessionEpochs.GetValueOrDefault(key: session.Index)
        );
        // A re-driven admission can land on an ordinal a newer session holds (a replay drive over a world a screen
        // observes): that session ends here, its rows revoked and its observation detached, so it never lingers
        // unobserved beneath the recorded one.
        if (
            m_sessions.TryGetValue(
            key: session.Index,
            value: out var displaced
        ) &&
            (displaced.Principal != session)
        ) {
            Host.Input.Reset(displaced.Principal);
            foreach (var row in Rows(principal: displaced.Principal)) {
                Host.Revoke(
                    actor: Principal.Console,
                    grant: row
                );
            }

            Host.DetachSessionSink(reason: "world.session.displaced", session: displaced.Principal);
        }

        m_sessionOrdinalBound = Math.Max(
            val1: m_sessionOrdinalBound,
            val2: (session.Index + 1)
        );
        m_sessions[session.Index] = new SessionEntry(
            principal: session,
            templates: admitted.Templates
        ) { Admission = admitted.Admission, Tier = admitted.Tier };
        NoteInputFactsMoved();

        foreach (var grant in admitted.MintedGrants.OrderByDescending(keySelector: static row => row.Capability == WorldCapability.Operate)) {
            _ = TryApplyGrant(grant: grant, actor: Principal.World);
        }
    }
    /// <summary>Applies an embodiment: records the body and installs the body-relative rows. An embodiment whose session
    /// ended, or whose body a later generation took, before it applied mints nothing.</summary>
    /// <param name="embodied">The event.</param>
    /// <returns><see langword="true"/> when the embodiment applied.</returns>
    internal bool ApplySessionEmbodied(WorldServerEvent.SessionEmbodied embodied) {
        if (
            !IsAdmittedSession(principal: embodied.Session) ||
            !Host.Population.IsActive(index: embodied.BodyIndex) ||
            (Host.Population.Generation(index: embodied.BodyIndex) != embodied.BodyGeneration)
        ) {
            return false;
        }

        var entry = m_sessions[embodied.Session.Index];

        if ((entry.BodyIndex != embodied.BodyIndex) || (entry.BodyGeneration != embodied.BodyGeneration)) { Host.Input.Reset(embodied.Session); }

        entry.BodyIndex = embodied.BodyIndex;
        entry.BodyGeneration = embodied.BodyGeneration;

        foreach (var grant in embodied.MintedGrants) {
            _ = TryApplyGrant(
                actor: Principal.Console,
                grant: grant
            );
        }
        return true;
    }
    /// <summary>Applies an ended session: revokes its rows and forgets it, keeping its epoch retired.</summary>
    /// <param name="ended">The event.</param>
    /// <remarks>The rows are read as the end applies, never when it was dispatched, so every row the session was minted
    /// before its end (an admission or embodiment queued ahead of it included) is revoked: this apply and a reset
    /// (<see cref="EndSessions"/>) are the only places a session's rows end, and a session's rows live exactly as long
    /// as the session.</remarks>
    internal void ApplySessionEnded(WorldServerEvent.SessionEnded ended) {
        foreach (var grant in Rows(principal: ended.Session)) {
            Host.Revoke(
                actor: Principal.Console,
                grant: grant
            );
        }

        ForgetSession(reason: "world.session.ended", session: ended.Session);
    }
    // Forgets a session whose rows are already gone, keeping its epoch retired, and detaches its observation. A later
    // session holding the ordinal is not this one, and stays.
    private void ForgetSession(Principal session, string reason) {
        Host.Input.Reset(session);
        if (IsAdmittedSession(principal: session)) { _ = m_sessions.Remove(key: session.Index); }
        NoteInputFactsMoved();
        Host.DetachSessionSink(reason: reason, session: session);
    }
    /// <summary>Describes every live session as the events that would re-establish it as it stands: its admission,
    /// carrying every row it holds now, then its embodiment when it has one. A replay tape armed while sessions live
    /// opens with these, since the tape reproduces only the lifecycle events it saw.</summary>
    /// <returns>The events, in ordinal order.</returns>
    internal IReadOnlyList<WorldServerEvent> LiveSessionEvents() {
        var events = new List<WorldServerEvent>();

        foreach (var entry in m_sessions.OrderBy(keySelector: static pair => pair.Key).Select(selector: static pair => pair.Value)) {
            events.Add(item: new WorldServerEvent.SessionAdmitted(
                MintedGrants: [.. Rows(principal: entry.Principal)],
                Session: entry.Principal,
                Tier: entry.Tier,
                Templates: entry.Templates,
                Admission: entry.Admission
            ));

            if (entry.BodyIndex is { } body) {
                events.Add(item: new WorldServerEvent.SessionEmbodied(
                    BodyGeneration: entry.BodyGeneration,
                    BodyIndex: body,
                    MintedGrants: [],
                    Session: entry.Principal
                ));
            }
        }

        return events;
    }
    /// <summary>Lists the live sessions, in ordinal order.</summary>
    /// <returns>Each live session's principal.</returns>
    internal List<Principal> LiveSessionPrincipals() => [.. m_sessions.OrderBy(keySelector: static pair => pair.Key).Select(selector: static pair => pair.Value.Principal).Where(predicate: principal => IsLiveSession(principal: principal))];

    /// <summary>Gets one past the highest ordinal a session ever took on this world — the bound a read over every live
    /// session walks, in ordinal order.</summary>
    public int SessionOrdinalBound => m_sessionOrdinalBound;

    /// <summary>Latches one forwarded input for a live session: its pointer ray and channels become the session's
    /// current input, held until the next forward, and each channel's press is kept until the step's rules have read
    /// it (<see cref="SettleSessionPresses"/>), so a press and release that both arrive between two steps still reach
    /// one step's rules. A submission naming a session that is not live is refused.</summary>
    /// <param name="submission">The submission, whose principal is the session.</param>
    /// <returns><see langword="true"/> when the input latched.</returns>
    internal bool TryLatchSessionInput(in IntentSubmission submission) {
        if (!IsLiveSession(principal: submission.Principal)) {
            return false;
        }

        var entry = m_sessions[submission.Principal.Index];

        Host.Input.Answer(batch: submission.Input, bodyIndex: -1, principal: submission.Principal, wait: 0UL);
        if (!Host.Input.TryAdmit(submission.Principal, submission.Input, out var reason, -1)) {
            Host.Output.Narrate(channel: "input.refused", text: reason);
            return false;
        }
        _ = Host.Input.TryGet(submission.Principal, out var owner);
        var image = owner!.Image;

        entry.Input = image;

        var strengthened = false;

        for (var ordinal = 0; (ordinal < ChannelLimits.MaxChannels); ordinal++) {
            var value = image[ordinal];

            if (FixedQ4816.Abs(value: value) > FixedQ4816.Abs(value: entry.PressedSince[ordinal])) {
                entry.PressedSince[ordinal] = value;
                strengthened = true;
            }
        }

        if (strengthened) {
            entry.PressedRay = image.SourceRay;
        }

        {
            foreach (var inputEvent in submission.Input.Events.Span) {
                if (inputEvent.Kind != WorldInputEventKind.Press) { continue; }
                var address = owner.Mapping.Address(logicalId: inputEvent.Channel);

                if (address < 0) { continue; }
                entry.PressedSince[address] = FixedQ4816.One;
                entry.PressedRay = image.SourceRay;
            }
        }

        return true;
    }
    /// <summary>Installs an epoch barrier in the session pointer readers as well as its timed input owner.</summary>
    internal void InstallSessionInputBarrier(Principal principal, PlayerIntent image) {
        if (!IsLiveSession(principal: principal)) { return; }
        var entry = m_sessions[principal.Index];

        entry.Input = image;
        entry.PressedSince = default;
        entry.PressedRay = null;
    }
    /// <summary>Clears every session's kept presses once a step's rules have read them; the current input stays.</summary>
    internal void SettleSessionPresses() {
        foreach (var entry in m_sessions.Values) {
            entry.PressedSince = default;
            entry.PressedRay = null;
        }
    }

    /// <summary>Reads the input of the live session at an ordinal: its pointer ray this step, which is the ray a press it
    /// still keeps was made along while its current input no longer carries that press, and its current ray otherwise.</summary>
    /// <param name="ordinal">The session ordinal.</param>
    /// <param name="session">The live session principal, on success.</param>
    /// <param name="ray">The session's pointer ray, or <see langword="null"/> for none.</param>
    /// <returns><see langword="true"/> when a live session holds the ordinal.</returns>
    public bool TryReadSessionPointer(int ordinal, out Principal session, out SourceRay? ray) {
        if (m_sessions.TryGetValue(
            key: ordinal,
            value: out var entry
        )) {
            session = entry.Principal;
            ray = (KeepsPress(entry: entry)
                ? entry.PressedRay
                : entry.Input.SourceRay);

            return true;
        }

        session = default;
        ray = null;

        return false;
    }
    /// <summary>Reads a live session's channel this step: its current value, or the stronger press it made since the
    /// last step, whichever has the larger magnitude.</summary>
    /// <param name="ordinal">The session ordinal.</param>
    /// <param name="channel">The logical channel id.</param>
    /// <returns>The channel's value, or zero when no live session holds the ordinal.</returns>
    public FixedQ4816 ReadSessionChannel(int ordinal, int channel) {
        if (!m_sessions.TryGetValue(
            key: ordinal,
            value: out var entry
        )) {
            return FixedQ4816.Zero;
        }

        var mapping = (Host.Input.TryGet(entry.Principal, out var input)
            ? input!.Mapping : Host.Population.InputCatalog.DefaultMapping);
        var address = mapping.Address(logicalId: channel);

        if (address < 0) { return FixedQ4816.Zero; }
        Host.Input.ObserveHeld(entry.Principal, ((ushort)channel));
        var current = ((input is null) ? entry.Input[address] : input.Image[address]);
        var pressed = entry.PressedSince[address];

        return ((FixedQ4816.Abs(value: pressed) > FixedQ4816.Abs(value: current))
            ? pressed
            : current);
    }

    /// <summary>Ends every live session, detaching each observation, once a reset took their rows. Their epochs stay
    /// retired, so a screen observing through one admits a new session under the installed policy.</summary>
    /// <remarks>A session whose admission is still queued is dropped with them, so its admission applies nothing when it
    /// drains.</remarks>
    internal void EndSessions() {
        foreach (var session in m_sessions.Values) { Host.Input.Reset(session.Principal); }
        m_sessions.Clear();
        DropPendingSessions(reason: "world.session.rebuilt");
        NoteInputFactsMoved();
        Host.DetachSessionSinks(reason: "world.session.rebuilt");
    }
    /// <summary>Re-decides every session an admission row admitted against a candidate's admission section, as
    /// <see cref="PeerAdmissionRemovals"/> re-decides peers: a session whose row the candidate no longer holds (under the
    /// same key and mode, still admitting sessions), or holds at another disclosure tier, loses every row it holds and
    /// ends; a session whose row changed its grants loses each row that row no longer mints with the same terms
    /// (<see cref="AdmissionRowsTaken"/>). A session no row admitted is never re-decided. Reads only; the rows it takes
    /// join <paramref name="removes"/>, so the change's own authority transition validates and takes them.</summary>
    /// <param name="candidate">The definition whose admission section the sessions are re-decided against.</param>
    /// <param name="removes">The transition's removals, which the taken rows join.</param>
    /// <returns>Each re-decided session's outcome, for <see cref="ReauthorizeSessions"/> once the transition installs;
    /// empty when the change re-decides none.</returns>
    internal IReadOnlyList<SessionReadmission> SessionAdmissionChanges(WorldDefinition candidate, List<WorldGrant> removes) {
        var changes = new List<SessionReadmission>();

        foreach (var entry in m_sessions.OrderBy(keySelector: static pair => pair.Key).Select(selector: static pair => pair.Value)) {
            if (entry.Admission is not { } admission) { continue; }
            var held = Rows(principal: entry.Principal);

            if ((WorldAdmissionDoor.AdmittingArrivalRow(entries: candidate.Admission, admission: admission, kind: WorldAdmissionArrival.Session) is not { } row) ||
                (row.Tier != entry.Tier)) {
                removes.AddRange(collection: held);
                changes.Add(item: new SessionReadmission(Session: entry.Principal, Row: null, Mints: []));
                continue;
            }
            if (row.Grants.SequenceEqual(second: entry.Templates)) { continue; }

            var prior = Minted(entry: entry, templates: entry.Templates);
            var priorKeys = prior.Select(selector: static grant => (grant.Capability, grant.Subject)).ToHashSet();
            var next = Minted(entry: entry, templates: row.Grants);
            var taken = AdmissionRowsTaken(held: held, priorKeys: priorKeys, next: next.ToHashSet()).ToArray();
            var takenKeys = taken.Select(selector: static grant => (grant.Capability, grant.Subject)).ToHashSet();

            removes.AddRange(collection: taken);
            // What the row mints now that the session does not hold: a key the prior row never minted, or one whose
            // terms changed and was taken above. A key the prior row minted that the session no longer holds was revoked
            // live, and stays revoked.
            changes.Add(item: new SessionReadmission(Session: entry.Principal, Row: row, Mints: [.. next.Where(predicate: grant =>
                (!held.Contains(value: grant) && (!priorKeys.Contains(item: (grant.Capability, grant.Subject)) || takenKeys.Contains(item: (grant.Capability, grant.Subject)))))]));
        }
        return changes;

        // What an admission row's templates mint for a session as it stands: the named rows, and the body-relative rest
        // over its body once embodied.
        static List<WorldGrant> Minted(SessionEntry entry, IReadOnlyList<WorldAdmissionGrant> templates) =>
            MintGrants(bodyIndex: (entry.BodyIndex ?? 0), grantee: entry.Principal, named: ((entry.BodyIndex is null) ? true : null), templates: templates);
    }
    /// <summary>Applies what <see cref="SessionAdmissionChanges"/> decided, once the admission change's authority
    /// transition took the rows it named: an ended session is forgotten and its observation detached, its epoch staying
    /// retired, so its screen admits again under the installed policy; a kept session takes its row's current templates
    /// and is minted what that row grants it now, each through the ordinary grant door.</summary>
    /// <param name="changes">The decided outcomes.</param>
    internal void ReauthorizeSessions(IReadOnlyList<SessionReadmission> changes) {
        foreach (var change in changes) {
            if (!IsAdmittedSession(principal: change.Session)) { continue; }
            if (change.Row is not { } row) {
                ForgetSession(reason: "world.session.unadmitted", session: change.Session);
                continue;
            }
            m_sessions[change.Session.Index].Templates = row.Grants;
            foreach (var grant in change.Mints) {
                if (!TryGrant(actor: Principal.World, grant: grant, reason: out var reason)) {
                    Host.Document.DenyGrantTable(("admission grant refused: " + reason), SubmissionEnvelope.LocalConnectionId, 0);
                }
            }
        }
    }
    /// <summary>Revokes the rows any session holds over a body a later generation now occupies, and forgets that
    /// embodiment: the incarnation it drove has left, so it never drives the next occupant. Every door that activates
    /// a body under a new generation calls this once the body is live: a peer admission's server event (beside the
    /// stale peer generations <see cref="StalePeerGenerations"/> names for the same body) and a seat join. A resumed
    /// body keeps its generation, and with it the session's rows.</summary>
    /// <param name="index">The body index a generation took.</param>
    internal void RevokeStaleEmbodiments(int index) {
        var generation = Host.Population.Generation(index: index);
        var body = GrantSubject.Body(index: index);

        foreach (var entry in m_sessions.Values) {
            if (
                (entry.BodyIndex != index) ||
                (entry.BodyGeneration == generation)
            ) {
                continue;
            }

            foreach (var row in Rows(principal: entry.Principal).Where(predicate: row => (row.Subject == body)).ToList()) {
                Host.Revoke(
                    actor: Principal.Console,
                    grant: row
                );
            }

            entry.BodyIndex = null;
        }
    }

    // Whether a session keeps a press its current input has since released: a channel pressed harder since the last
    // settled step than it is held now.
    private static bool KeepsPress(SessionEntry entry) {
        for (var ordinal = 0; (ordinal < ChannelLimits.MaxChannels); ordinal++) {
            if (FixedQ4816.Abs(value: entry.PressedSince[ordinal]) > FixedQ4816.Abs(value: entry.Input[ordinal])) {
                return true;
            }
        }

        return false;
    }

    /// <summary>What an admission change decided for one session: ended, when <paramref name="Row"/> is
    /// <see langword="null"/>; otherwise kept under <paramref name="Row"/> and minted <paramref name="Mints"/>.</summary>
    /// <param name="Session">The session principal.</param>
    /// <param name="Row">The admission row that still admits the session, or <see langword="null"/> when none does.</param>
    /// <param name="Mints">The rows the row grants the session now that it does not hold.</param>
    internal sealed record SessionReadmission(Principal Session, WorldAdmissionEntry? Row, IReadOnlyList<WorldGrant> Mints);

    // One live session: the principal it acts as, the admitting row's identity and templates, the body (and that body's
    // generation) an embodiment assigned it, and the input its viewer forwards.
    private sealed class SessionEntry(Principal principal, IReadOnlyList<WorldAdmissionGrant> templates) {
        // The largest-magnitude value each channel reached since the last settled step (SettleSessionPresses).
        public ChannelValues PressedSince;

        public int BodyGeneration { get; set; }
        public int? BodyIndex { get; set; }
        // Set the moment the session's observer faulted or detached itself: it acts no more, though its end applies at
        // the next step.
        public bool ObserverEnded { get; set; }
        // The input the session's viewer last forwarded: its pointer ray in this world and its channels, held until the
        // next forward replaces it (a release forward clears it).
        public PlayerIntent Input { get; set; }
        // The pointer ray the strongest press since the last settled step was made along.
        public SourceRay? PressedRay { get; set; }

        public WorldDisclosureTier Tier { get; init; }
        // The identity of the admission row that admitted the session, or null for one no row admitted (a local input
        // producer's): what an admission change re-decides it against.
        public WorldAdmissionTrustIdentity? Admission { get; init; }
        public Principal Principal { get; } = principal;
        // The admitting row's templates as last decided: an embodiment mints their body-relative rows.
        public IReadOnlyList<WorldAdmissionGrant> Templates { get; set; } = templates;
    }
}
