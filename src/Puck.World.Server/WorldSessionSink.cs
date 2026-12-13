using Puck.Commands;
using Puck.World.Client;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>A session's observation sink: delivers the observer only what the session's admission tier discloses, only
/// while the session holds <c>observe all</c>, and each snapshot redacted under the world's live observer disclosure.
/// A withheld span ends with the current disclosed definition before the next delivery, so the observer never renders
/// a definition it missed an update to. Below the replica tier the observer is a presentation-tier recipient fed by its
/// own <see cref="WorldProjectionFeed"/>: its whole projection first, then only the members that change, and its state
/// clocks' anchors at the ticks its predictions miss; a withheld span or the end of the observation releases what the
/// feed holds. The answers, compositions and levers this world's hub fans out belong to its own clients and never
/// reach a session. An observer that throws, or that ends its own subscription as an
/// <see cref="IWorldDetachableSink"/>, ends its observation; the hub detaches it.
/// <para>A replica stream whose observer shares (<see cref="WorldImageClasses"/>) is judged at every delivery before it
/// records anything: while another stream of this world is disclosed alike, its observer presents that stream's mirror
/// and this stream composes and delivers nothing, so a snapshot is applied once for every observer disclosed
/// alike.</para></summary>
internal sealed class WorldSessionSink : IWorldDetachableSink, IWorldInterestSink {
    private readonly WorldServer m_server;
    private readonly WorldSessionObservation m_observation;
    // The observer is reached only through its route: an observer that copies into a wire queue receives inline, and
    // any other (a colocated mirror) receives when the server's outbox collects.
    private readonly WorldSinkRoute m_inner;
    private readonly WorldProjectionFeed m_feed;

    private WorldDefinition? m_hydrated;
    private bool m_withheld;
    private bool m_deliveringSnapshot;
    private bool m_streamEnded;

    private readonly WorldDeliveryCursor m_cursor = new();
    private readonly WorldDeliveryRows m_rows = new();
    private readonly WorldSolidScaleDisclosure m_scales = new();
    private readonly WorldDeclaredRoster m_roster = new();
    private readonly WorldRecipientView m_view;
    // The stream's place among this world's disclosure classes, or null for an observer that never shares; and whether
    // its last snapshot carried a record addressed to its recipient alone, which no shared image may carry.
    private readonly WorldImageMember? m_member;
    private bool m_owns;

    /// <summary>Initializes a new instance of the <see cref="WorldSessionSink"/> class.</summary>
    /// <param name="server">The observed world.</param>
    /// <param name="observation">The session's observation.</param>
    /// <param name="observer">The sink the observer is delivered through.</param>
    public WorldSessionSink(WorldServer server, WorldSessionObservation observation, IClientSink observer) {
        m_server = server;
        m_observation = observation;
        m_inner = server.Output.RouteTo(sink: observer, fault: EndAfterDeferredFault);
        m_feed = new(recipient: observation.Session, seeds: server.ClockSeeds);
        m_view = observation.View;
        m_member = server.ImageClasses.Admit(observer: observer);
    }

    private WorldDocumentVersion Version => m_server.DocumentVersion with { Sequence = m_cursor.Sequence };

    /// <summary>Gets the reason the observer ended its own subscription with, or <see langword="null"/> while it still
    /// takes deliveries; the session ends with it.</summary>
    public string? DetachReason { get; private set; }
    /// <summary>Gets what the observer threw, once it has.</summary>
    public Exception? Fault { get; private set; }

    private bool CanObserve => m_observation.CanObserve;
    private WorldDisclosureTier Tier => m_observation.Tier;

    // Queries are read doors into the same disclosed view as deliveries. Only state observations have their own
    // recipient-filtered projection; the remaining readbacks describe authoritative state that a Presentation or
    // redacted Replica mirror does not carry, so they require the whole replica.
    // The stream's identity and current generation (WorldDeliveryCursor), which a scene proof is issued under and stands
    // only while they hold.
    internal (ulong Stream, long Generation) Span => (m_cursor.Stream, m_cursor.Generation);
    // The stream, its generation and the last record it was handed, from which a scene proof settled now holds.
    internal WorldStreamStamp Position => m_cursor.Position;

    internal bool AllowsQuery(WorldQuery query) => (
        CanObserve &&
        ((query is WorldQuery.StateObservations) || DisclosesFullReplica)
    );

    private bool DisclosesFullReplica => ((Tier == WorldDisclosureTier.Replica) && WorldSessionObservation.RedactsNoBody(server: m_server));

    // Nothing reaches an observer once it has ended its own subscription.
    private bool Discloses() {
        if (DetachReason is not null) {
            return false;
        }

        if (CanObserve) {
            return true;
        }

        if (!m_withheld) {
            // The stream stops observing: everything it was delivered is lost to it, which its reader is told at once.
            Release();
            try {
                _ = AnnounceCut();
            } catch (Exception exception) {
                EndAfterFault(exception: exception);
            }
        }

        m_withheld = true;

        return false;
    }
    // Ends the observation once its observer takes no more deliveries, by a fault or by its own detach reason: from
    // this moment the session acts no more, and the next step ends it.
    private void EndObservation() {
        m_observation.MarkEnded(reason: (DetachReason ?? $"world.session.observer-faulted: {Fault?.Message}"));
        m_server.GrantTable.MarkObserverEnded(session: m_observation.Session);
        m_server.NoteObserverEnded(session: m_observation.Session);
    }
    // Records a delivery fault before it reaches the hub's detach handler. Delivery uses direct calls so a steady
    // snapshot or value-only update does not allocate a capturing delegate.
    private void EndAfterFault(Exception exception) {
        Fault = exception;
        EndObservation();
    }
    // An observer the outbox deferred threw on the collect's replay of a delivery: the session ends as if it had thrown
    // inline, and the hub detaches this sink by its reason at its next delivery.
    private void EndAfterDeferredFault(Exception exception) {
        if (m_server.AuthorityRetiring) { return; }
        m_server.ExecuteAuthorityOperation(operation: () => {
            if ((Fault is not null) || (DetachReason is not null)) { return; }
            Fault = exception;
            DetachReason = $"world.session.observer-faulted: {exception.Message}";
            EndObservation();
        });
    }
    // Adopts the reason an observer ended its own subscription with during the delivery just made, so the hub detaches
    // this sink after the same delivery.
    private void FollowObserverDetach() {
        if (
            (DetachReason is null) &&
            (m_inner.DetachReason is { } reason)
        ) {
            DetachReason = reason;
            EndObservation();
        }
    }
    // Hands a presentation-tier observer what its feed owes: a whole projection as a definition, a delta of values as
    // a state delivery, and any other delta as a definition, each hydrated from the projection the observer now holds.
    private void Present(WorldProjectionDelivery delivery, WorldDocumentVersion version, ulong tick, ulong engineTick) {
        if (delivery.Kind == WorldProjectionDeliveryKind.None) {
            return;
        }

        var projection = delivery.Projection!;

        if (delivery.Appearance is { } rows && m_hydrated is { } previous && rows.TryApply(previous, out var appearance)) {
            m_hydrated = appearance;
            m_inner.DeliverPresentation(rows, version, m_cursor.Stamp());
            return;
        }

        if (
            (delivery.Kind == WorldProjectionDeliveryKind.Delta) &&
            delivery.TimelineOnly &&
            (m_hydrated is { } held)
        ) {
            m_hydrated = (held with { TimelineRaw = projection.Timeline });
            m_inner.DeliverState(
                definition: m_hydrated,
                stamp: new WorldStateStamp(
                    EngineTick: engineTick,
                    Everything: false,
                    MovedRows: default,
                    Tick: tick
                ),
                stream: m_cursor.Stamp(),
                version: version
            );

            return;
        }

        if (!WorldProjection.TryToDefinition(
            definition: out var hydrated,
            projection: projection,
            reason: out var reason
        )) {
            throw new InvalidOperationException(message: $"the projection composed for {m_observation.Session.Describe()} does not hydrate: {reason}");
        }

        m_hydrated = hydrated;

        if ((delivery.Kind == WorldProjectionDeliveryKind.Delta) && delivery.ValuesOnly) {
            // A projection renumbers the rows it keeps, so the authority's moved ordinals name nothing here.
            m_inner.DeliverState(
                definition: hydrated,
                stamp: new WorldStateStamp(
                    EngineTick: engineTick,
                    Everything: true,
                    MovedRows: default,
                    Tick: tick
                ),
                stream: m_cursor.Stamp(),
                version: version
            );

            return;
        }

        m_inner.DeliverDefinition(
            definition: hydrated,
            stream: m_cursor.Stamp(),
            version: version
        );
    }
    // Composes the observer's projection of a delivered document at the tick the world stands at, and presents what it
    // is owed.
    private void Project(WorldDefinition definition, WorldDocumentVersion version) {
        var time = m_server.DeliveryTime;

        Present(
            delivery: ComposeProjection(cut: out var cut),
            engineTick: time.EngineTick,
            tick: time.Tick,
            version: Version
        );
        if (cut) { PrimeSnapshot(); }
    }
    // Composes what the observer's projection owes; after a cut, its whole projection under the new generation, which
    // the primer snapshot completes once it is presented (cut).
    private WorldProjectionDelivery ComposeProjection(out bool cut, WorldPresentationRows? rows = null) {
        var delivery = rows is null ? m_feed.Compose(m_view, m_cursor) : m_feed.ComposeAppearance(m_view, m_cursor, rows);

        cut = AnnounceCut();
        if (!cut) {
            return delivery;
        }
        m_feed.Release();
        m_hydrated = null;

        return m_feed.Compose(cursor: m_cursor, view: m_view);
    }
    // Observes the live body policy outside a snapshot: an install can turn it redacting while no snapshot follows (a
    // paused world), and the cut is owed with the document that carries it.
    private WorldSinkDisclosure ObserveBodies() {
        var bodies = m_view.Bodies;

        m_cursor.ObserveBodies(bodies.Policy);
        return bodies;
    }
    // Judges the stream for the delivery in hand, before it records anything (WorldImageClasses.Judge): true when it
    // follows the leader of its disclosure class, whose mirror its observer presents, so it composes and delivers
    // nothing. A judgement that leaves the observer presenting its own mirror again owes that mirror a cut and the whole
    // disclosed document, which the delivery's own cut path announces.
    private bool Follows() {
        if (m_member is not { } member) {
            return false;
        }

        var judged = m_server.ImageClasses.Judge(member: member, view: m_view,
            eligible: ((DetachReason is null) && !m_streamEnded && !m_withheld && !m_owns && !m_cursor.CutOwed));

        if (judged.Reprime) {
            m_cursor.Release();
            m_roster.Forget();
            if (!m_cursor.CutOwed) { m_server.ImageClasses.Cut(member: member); }
        }
        return judged.Follows;
    }
    // What a follower's delivery settles in place of delivering: the scene its observer presents is its class's.
    private void Followed(ulong tick, in WorldStreamStamp own) {
        m_observation.SettleSceneProof(own: in own, tick: tick);
        FollowObserverDetach();
    }
    // The one door a cut record leaves the stream through: the observer drops what it held and refills from this stream.
    private void RecordCut(bool terminal) {
        m_inner.DeliverCut(stream: m_cursor.Stamp(), terminal: terminal);
        if (m_member is { } member) { m_server.ImageClasses.Cut(member: member); }
    }
    // Sends the record a cut the cursor decided owes, once: the new generation, with no content. True when one was sent,
    // after which the stream owes its whole disclosed document and a primer before anything newer.
    private bool AnnounceCut() {
        if (!m_cursor.TakeCut()) {
            return false;
        }
        RecordCut(terminal: false);

        return true;
    }
    // Primes the observer alone after a cut its snapshot path decided: the whole disclosed document under the new
    // generation, before the snapshot in hand, which completes it as the primer. True when a cut was primed.
    private bool PrimeAfterCut() {
        if (!AnnounceCut()) {
            return false;
        }
        if (Tier != WorldDisclosureTier.Replica) {
            var time = m_server.DeliveryTime;

            m_feed.Release();
            m_hydrated = null;
            Present(
                delivery: m_feed.Compose(cursor: m_cursor, view: m_view),
                engineTick: time.EngineTick,
                tick: time.Tick,
                version: Version
            );

            return true;
        }
        m_cursor.ForgetDocument();
        if (m_cursor.DeliverDefinition(view: m_view) is { } whole) {
            m_inner.DeliverDefinition(definition: whole, stream: m_cursor.Stamp(), version: Version);
        }
        return true;
    }
    /// <summary>Ends the stream: releases what it holds, cuts, and tells the observer the stream ends, so a reader
    /// bound to it lets go of what it showed. Called once the observation has ended; nothing is delivered after
    /// it.</summary>
    public void End() {
        if (m_streamEnded) {
            return;
        }
        m_streamEnded = true;
        Release();
        _ = m_cursor.TakeCut();

        try {
            RecordCut(terminal: true);
        } catch (Exception exception) {
            Fault ??= exception;
        }
        if (m_member is { } member) { m_server.ImageClasses.Leave(member: member); }
    }
    // Ends a withheld span: the observer takes the current disclosed definition before anything newer.
    private void Resume() {
        if (!m_withheld) {
            return;
        }

        m_withheld = false;

        DeliverDefinition(definition: m_server.Definition, stream: m_server.Output.OwnStamp, version: m_server.DocumentVersion);

        FollowObserverDetach();
    }

    /// <summary>Releases what the observer's feed holds, its anchor rows included: the observation ended, or its
    /// disclosure is withheld.</summary>
    public void Release() {
        m_observation.CloseSceneProof(end: m_server.DeliveryTime.Tick);
        m_feed.Release();
        m_hydrated = null;
        m_cursor.Release();
        m_roster.Forget();
        m_server.DetachCursor(m_observation.Session, m_cursor);
    }

    private WorldDefinition? DiscloseToReplica(WorldDefinition definition) => m_cursor.DeliverDefinition(view: m_view);
    // Delivers the replica document a definition owes the observer, after the record of any cut composing it decided;
    // a cut that composed no document primes the observer alone all the same.
    private void DeliverReplicaDocument(WorldDefinition? delivered) {
        if (delivered is not null) {
            var cut = AnnounceCut();
            m_inner.DeliverDefinition(definition: delivered, stream: m_cursor.Stamp(), version: Version);
            CompleteReplica(cut: cut, replaced: true);
        } else if (m_cursor.TakeCut()) {
            Reprime();
        }
    }
    // Sends a cut the cursor already took, then the whole disclosed document and a primer under its generation.
    private void Reprime() {
        RecordCut(terminal: false);
        m_cursor.ForgetDocument();
        if (m_cursor.DeliverDefinition(view: m_view) is { } whole) {
            m_inner.DeliverDefinition(definition: whole, stream: m_cursor.Stamp(), version: Version);
            CompleteReplica(cut: true, replaced: true);
        }
    }
    // Completes a replica document just handed to the observer with what the cursor decides it owes now
    // (WorldDeliveryCursor.Completion), rather than leaving policy-dependent work for a later quiet tick.
    private void CompleteReplica(bool cut, bool replaced) {
        var completion = m_cursor.Completion(cut: cut, replaced: replaced, snapshotFollows: m_server.SnapshotFollows);
        if (completion != WorldReplicaCompletion.None) { PrimeSnapshot(cells: (completion == WorldReplicaCompletion.Whole)); }
    }
    // Completes a document with the primer snapshot it owes: a generation a cut opened is primed alone, whatever the
    // cadence and whether or not a tick follows. Without cells it carries the body table alone, whose rows carry the
    // observation headers the document could not; a body table is never omitted, since a snapshot without it erases
    // every body.
    private void PrimeSnapshot(bool cells = true) {
        // Inside this sink's own DeliverSnapshot (Resume, a cut), the snapshot in hand completes the document instead,
        // and a primer delivered here would re-enter DeliverSnapshot.
        if (m_deliveringSnapshot) { return; }
        FollowObserverDetach();
        if (DetachReason is null) {
            var primer = m_server.Document.BuildPrimerSnapshot(cells: cells);
            if (cells) {
                WorldBootWork.Count(WorldBootWork.SessionPrimers);
                WorldBootWork.Count(WorldBootWork.SessionPrimerCells, (primer.Fields.CellCount + primer.DocumentCells.Length));
            }
            DeliverSnapshot(snapshot: primer, stream: m_server.Output.OwnStamp);
        }
    }

    /// <summary>Discloses a definition as a tier shows it: verbatim at <see cref="WorldDisclosureTier.Replica"/>, a
    /// projection composed for <paramref name="recipient"/> from <paramref name="arena"/> at
    /// <see cref="WorldDisclosureTier.Presentation"/>, and nothing at <see cref="WorldDisclosureTier.Frames"/>. A
    /// one-off composition for a read or a measurement: it holds no anchor and feeds no observer.</summary>
    /// <param name="definition">The definition.</param>
    /// <param name="tier">The tier.</param>
    /// <param name="arena">The store the definition's disclosed values and audiences are read from: the live store
    /// for the live definition, the definition's own for a candidate.</param>
    /// <param name="recipient">The recipient the projection is composed for, or <see langword="null"/> for the
    /// public observer.</param>
    /// <param name="unrestricted">Whether to compose as a reader every restriction admits, ignoring
    /// <paramref name="recipient"/>: the most any session could be handed.</param>
    /// <returns>The disclosed definition, or <see langword="null"/> at the frames tier.</returns>
    /// <exception cref="InvalidOperationException">The projection cannot be composed or does not hydrate.</exception>
    public WorldDefinition? Disclose(WorldDefinition definition, WorldDisclosureTier tier, StateArena arena, Principal? recipient, bool unrestricted) {
        if (tier == WorldDisclosureTier.Frames) {
            return null;
        }

        if (tier == WorldDisclosureTier.Replica) {
            return WorldStateDisclosure.Disclose(arena: arena, definition: definition, recipient: recipient, unrestricted: unrestricted).Definition;
        }

        var time = m_server.DeliveryTime;
        var projection = WorldProjection.Compose(
            arena: arena,
            authority: m_server.AuthorityIdentity,
            definition: definition,
            recipient: recipient,
            revision: m_server.Population.Revision,
            tier: tier,
            time: in time,
            unrestricted: unrestricted
        )!;

        return (WorldProjection.TryToDefinition(
            definition: out var disclosed,
            projection: projection,
            reason: out var reason
        )
            ? disclosed
            : throw new InvalidOperationException(message: $"the projection composed for {m_observation.Session.Describe()} does not hydrate: {reason}"));
    }
    public void DeliverAnswer(in QueryAnswer answer) {
    }
    public void DeliverComposition(WorldComposition composition) {
    }
    public void DeliverCut(in WorldStreamStamp stream, bool terminal) {
        // No cut ends the hub's fan-out; this stream decides its own cuts.
    }
    public void CloseSpan(ulong stream) { }
    public void DeliverDefinition(WorldDefinition definition, WorldDocumentVersion version, in WorldStreamStamp stream) {
        if (!Discloses()) {
            return;
        }

        try {
            m_withheld = false;
            m_server.AttachCursor(m_observation.Session, m_cursor);
            _ = ObserveBodies();

            if (Follows()) {
                Followed(own: in stream, tick: m_server.DeliveryTime.Tick);
                return;
            }
            if (Tier == WorldDisclosureTier.Replica) {
                DeliverReplicaDocument(delivered: DiscloseToReplica(definition: definition));
                m_observation.SettleSceneProof(own: in stream, tick: m_server.DeliveryTime.Tick);
            } else {
                Project(
                    definition: definition,
                    version: version
                );
            }

            FollowObserverDetach();
        } catch (Exception exception) {
            EndAfterFault(exception: exception);

            throw;
        }
    }
    public void DeliverSessionLever(WorldSessionLever lever) {
    }

    public void DeliverPresentation(WorldPresentationRows rows, WorldDocumentVersion version, in WorldStreamStamp stream) {
        if (!Discloses()) { return; }
        // A fallback delivers the document as it stands when the fallback reads it, under the version it stands at:
        // the rows may be replayed after later installs.
        if (m_withheld) {
            DeliverDefinition(m_server.Definition, m_server.DocumentVersion, in stream);
            return;
        }
        try {
            // The rows travel through the same cursor and body policy as a whole document: a policy that moved with
            // the edit owes a cut, which the row path refuses so the document door primes it.
            m_server.AttachCursor(m_observation.Session, m_cursor);
            _ = ObserveBodies();
            if (Follows()) {
                Followed(own: in stream, tick: m_server.DeliveryTime.Tick);
                return;
            }
            if (Tier != WorldDisclosureTier.Replica) {
                var time = m_server.DeliveryTime;
                Present(ComposeProjection(out var cut, rows), Version, time.Tick, time.EngineTick);
                if (cut) { PrimeSnapshot(); }
                FollowObserverDetach();
            } else if (!m_cursor.TryDeliverPresentation(m_view, rows, out var moved)) {
                DeliverDefinition(m_server.Definition, m_server.DocumentVersion, in stream);
            } else if (moved) {
                m_inner.DeliverPresentation(rows, Version, m_cursor.Stamp());
                WorldOutputHub.CountPresentationRows(rows);
                m_observation.SettleSceneProof(own: in stream, tick: m_server.DeliveryTime.Tick);
                FollowObserverDetach();
            }
        } catch (Exception exception) {
            EndAfterFault(exception);
            throw;
        }
    }

    private WorldInputPublication[] m_inputDisclosure = [];
    private WorldInputAnswer[] m_answerDisclosure = [];

    // A snapshot the outbox replays, or a primer, shares the interest frame of every sink its hub replays the same
    // entries to (WorldOutputHub.InterestFor), taken only once the stream is judged to deliver.
    public void DeliverSnapshot(in WorldSnapshot snapshot, in WorldStreamStamp stream) => Deliver(frame: null, snapshot: in snapshot, stream: in stream);
    public void DeliverSnapshot(in WorldSnapshot snapshot, WorldInterestFrame frame, in WorldStreamStamp stream) => Deliver(frame: frame, snapshot: in snapshot, stream: in stream);
    private void Deliver(in WorldSnapshot snapshot, WorldInterestFrame? frame, in WorldStreamStamp stream) {
        if (!Discloses()) {
            return;
        }

        var bodies = ObserveBodies();
        var tick = snapshot.Tick;
        var engineTick = snapshot.EngineTick;

        try {
            m_deliveringSnapshot = true;
            Resume();

            if (DetachReason is not null) {
                return;
            }

            // Records addressed to the recipient alone keep the stream its own (WorldImageClasses).
            var inputs = WorldOwnedRecords.ForOwner(snapshot.Inputs, m_observation.Session, ref m_inputDisclosure);
            var answers = WorldOwnedRecords.ForOwner(snapshot.InputAnswers, m_observation.Session, ref m_answerDisclosure);

            m_owns = (!inputs.IsEmpty || !answers.IsEmpty);
            if (Follows()) {
                WorldBootWork.Count(WorldBootWork.SessionSnapshotsFollowed);
                Followed(own: in stream, tick: tick);
                return;
            }

            // A state clock's anchor reaches the observer ahead of the tick whose phase it holds.
            if (Tier == WorldDisclosureTier.Presentation) {
                Present(
                    delivery: m_feed.Step(cursor: m_cursor, engineTick: engineTick, tick: tick, view: m_view),
                    engineTick: engineTick,
                    tick: tick,
                    version: Version
                );
                FollowObserverDetach();

                if (DetachReason is not null) {
                    return;
                }
            }

            frame ??= m_server.Output.InterestFor(snapshot: in snapshot);
            var redacted = snapshot with { Entries = frame.Project(bodies) };
            var cells = redacted.DocumentCells;
            var replica = (Tier == WorldDisclosureTier.Replica);

            redacted = redacted with {
                DocumentCells = m_rows.Advance(m_view, m_cursor, cells, replica),
                Fields = m_rows.AdvanceFields(m_view, redacted.Fields),
                SolidScales = m_scales.Filter(m_view, redacted.SolidScales),
                Inputs = inputs,
                InputAnswers = answers,
                OwnBodies = default,
            };
            // A cut the rows or the body policy decided primes the observer alone, and this snapshot completes it: its
            // rows are advanced again against the generation's whole document, so every observation the document owes
            // the observer rides it.
            if (PrimeAfterCut()) {
                redacted = redacted with { DocumentCells = m_rows.Advance(m_view, m_cursor, cells, replica) };
            }
            // The authority's declared-set revision moves for bodies the stream may never be shown, so the stream carries
            // its own, moved only by the roster it is delivered.
            redacted = redacted with { Revision = m_roster.Observe(frame.Roster(bodies, redacted.Entries.Span)) };
            redacted = m_server.PresentCues(redacted, m_view,
                fullBodies: bodies.IsFull);
            WorldBootWork.Count(WorldBootWork.SessionCellsDelivered, (redacted.Fields.CellCount + redacted.DocumentCells.Length));
            WorldBootWork.Count(WorldBootWork.SessionEntriesDelivered, redacted.Entries.Length);
            m_inner.DeliverSnapshot(snapshot: in redacted, stream: m_cursor.Stamp());
            // The cells the rows lent the snapshot were handed on with it.
            m_rows.Settle();
            m_observation.SettleSceneProof(own: in stream, tick: tick);
            FollowObserverDetach();
        } catch (Exception exception) {
            EndAfterFault(exception: exception);

            throw;
        } finally {
            m_deliveringSnapshot = false;
        }
    }
    // Below Replica the observer's feed decides what the values owe it: nothing, a delta of the members they moved, or
    // a whole projection after a withheld span. Body redaction does not renumber a Replica's state rows and must not
    // turn value-only updates into structural rebuilds.
    public void DeliverState(WorldDefinition definition, WorldDocumentVersion version, in WorldStateStamp stamp, in WorldStreamStamp stream) {
        if (!Discloses()) {
            return;
        }

        try {
            m_server.AttachCursor(m_observation.Session, m_cursor);
            _ = ObserveBodies();
            if (!m_withheld && Follows()) {
                Followed(own: in stream, tick: stamp.Tick);
                return;
            }
            if (Tier != WorldDisclosureTier.Replica) {
                m_withheld = false;
                Present(
                    delivery: ComposeProjection(cut: out var cut),
                    engineTick: stamp.EngineTick,
                    tick: stamp.Tick,
                    version: Version
                );
                if (cut) { PrimeSnapshot(); }
                FollowObserverDetach();

                return;
            }

            if (m_withheld) {
                m_withheld = false;
                DeliverReplicaDocument(delivered: DiscloseToReplica(definition: definition));
                FollowObserverDetach();

                return;
            }

            // Values travel in the snapshots' cell channel. The document is owed again only when what this
            // recipient's frame reads moved (its placements as it may read them, which a readable dealt cell or a
            // zone move can change without a placement install) or its operator authority did, never because a
            // hidden-only install happened; the
            // observer's state stands, so it is handed the same section again, never a state exported and loaded
            // whole. Both checks below follow what changed: the rows the store names as moved since the audience was last
            // checked (a run of holdings moves and value installs adopted into its definition row by row, its placements
            // digested over the rows they replaced), and the placement ordinals the holding edits since this stream's
            // last rows replaced.
            if (stamp.ArenaValues && !m_cursor.FrameMoved(view: m_view)) { return; }
            // A frame that values moved in its placements alone owes the placement rows that moved, never the document.
            if (stamp.ArenaValues && m_cursor.TryDeliverPlacements(view: m_view, rows: out var placements)) {
                if (placements.Count != 0) {
                    m_inner.DeliverPresentation(placements, Version, m_cursor.Stamp());
                    WorldOutputHub.CountPresentationRows(placements);
                }
            } else if (DiscloseToReplica(definition: definition) is { } delivered) {
                var cut = AnnounceCut();
                m_inner.DeliverState(delivered, Version, stamp with { Everything = true, MovedRows = default, ArenaValues = false }, m_cursor.Stamp());
                CompleteReplica(cut: cut, replaced: false);
            } else if (m_cursor.TakeCut()) {
                Reprime();
            }
            m_observation.SettleSceneProof(own: in stream, tick: stamp.Tick);
            FollowObserverDetach();
        } catch (Exception exception) {
            EndAfterFault(exception: exception);

            throw;
        }
    }
}
