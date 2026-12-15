using Puck.Commands;
using Puck.Networking;
using System.Text;
using System.Threading.Channels;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>Samples borrowed authority snapshots at the live disclosure cadence, redacts only frames that are due,
/// and copies them into a bounded wire queue; no socket writes run on the authority tick. A presentation-tier peer is
/// fed by its own <see cref="WorldProjectionFeed"/> over the authority <paramref name="server"/> names: its whole
/// projection first, then projection deltas of the members that change, its state clocks' anchors among them, checked
/// at every authoritative tick whether or not the tick's frame is sampled; <see cref="Release"/> lets the feed go when
/// the stream ends.</summary>
/// <param name="tier">The tier the admission door decided for the peer.</param>

/// <param name="disclosure">Reads the live snapshot disclosure.</param>
/// <param name="isCurrent">Reads whether the projection's authority route still holds, or <see langword="null"/> for
/// one that always does.</param>
/// <param name="recipient">The authenticated recipient, or <see langword="null"/> for the public observer.</param>
/// <param name="server">The authority whose store, clock and document a presentation-tier feed reads; required at
/// <see cref="WorldDisclosureTier.Presentation"/>.</param>
/// <param name="view">An ingress-minted view with live admission, or null to mint it from the server and tier.</param>
/// <param name="lineage">The stream this sink serves a segment of, or <see langword="null"/> for a stream of its own.
/// A sink that takes up a stream another segment has stamped opens with its whole disclosed document, whose record
/// carries the cut, then its route and a primer.</param>
/// <param name="hasMoved">Reads, once <paramref name="isCurrent"/> has answered that the route no longer holds, whether
/// that is because the recipient's traveler moved to another authority, where its stream goes on; or
/// <see langword="null"/> for a projection that follows no traveler.</param>
/// <param name="presents">Whether the stream's recipient presents the world, so the stream relays what a presentation
/// of it draws beside the projection: the world's machines, which the recipient runs from their inputs
/// (<see cref="WorldMachineTape"/>, every authoritative tick's calls, sampled or not, behind an image), and what each of
/// its screens observes (<see cref="WorldSessionRelay"/>).</param>
public sealed class WorldFederationProjectionSink(WorldDisclosureTier tier,
    Func<WorldSinkDisclosure> disclosure, Func<bool>? isCurrent = null, Principal? recipient = null, WorldServer? server = null,
    WorldRecipientView? view = null, WorldStreamLineage? lineage = null, Func<bool>? hasMoved = null, bool presents = false) : IWorldDetachableSink, IWorldInterestSink, IWorldWatchingSink {
    private readonly IDisposable? m_machineHold = ((presents && (server is not null) && (tier != WorldDisclosureTier.Frames)) ? server.MachineTape.Watch() : null);
    private readonly List<byte[]> m_machineRecords = [];
    // The tape epoch the recipient's copy of the machines holds, zero for none, and the tick it was last relayed: a tick
    // the stream did not relay (it fell behind, or owed a cut) leaves a gap no record fills, so the copy starts again.
    private ulong m_machineEpoch;
    private ulong m_machineTick;
    // The session table last relayed and the one this tick composes, swapped when they differ; owed whole again after a
    // tick the stream did not relay, as the machines are.
    private List<WorldRelayedSession> m_sessionsSent = [];
    private List<WorldRelayedSession> m_sessionsNow = [];
    private bool m_sessionsOwed = true;
    // Whether a cut was taken since the table was last sent: the snapshot that completes the generation's opening sends it
    // ahead of itself (WriteSnapshot), not a tick later.
    private bool m_sessionsCut;
    private ulong m_sessionTick;
    // Whether a table that opened a shown run was sent with no snapshot after it: a reader's image reaches a revision
    // past the table only with a later record, so the stream's next snapshot is sent whatever the cadence.
    private bool m_sessionImageOwed;
    /// <summary>The maximum encoded records one projection subscriber retains while its wire consumer is behind.</summary>
    public const int PendingDeliveryLimit = 256;
    /// <summary>The retained records at or below which a subscriber that fell behind is caught up: half the queue, so
    /// the catch-up and what follows it have room.</summary>
    public const int ResumeDeliveryLimit = (PendingDeliveryLimit / 2);
    /// <summary>The deliveries a subscriber may miss while its wire consumer drains a full queue. One whose consumer
    /// has not drained to <see cref="ResumeDeliveryLimit"/> by then is not slow but stalled, and is detached.</summary>
    public const int StalledDeliveryLimit = (4 * PendingDeliveryLimit);
    /// <summary>How often a stream's snapshot is sealed with the digest of its whole image: the digest encodes the whole
    /// tick image once on each end, so it is taken on a record in this many, which still checks every body's rebuilt state
    /// a few times a second.</summary>
    public const long SnapshotCheckEvery = 8L;
    /// <summary>The named reason for detaching an observer whose wire queue filled and whose consumer then stalled.</summary>
    public const string BackpressureDetachReason = "world.observation.backpressure";
    /// <summary>The named reason for detaching a projection whose authority route is no longer current.</summary>
    public const string InvalidatedDetachReason = "world.observation.invalidated";
    /// <summary>The named reason for detaching a segment of a traveler's stream whose traveler moved to another
    /// authority. The stream is not over: its next segment goes on from the authority the traveler stands at.</summary>
    public const string MovedDetachReason = "world.observation.moved";
    /// <summary>The named reason for detaching a projection whose dependencies are no longer disclosed.</summary>
    public const string DisclosureDetachReason = "world.observation.disclosure";
    /// <summary>The named reason for detaching a projection that composed a record over the receiver's cap for its kind
    /// (<see cref="WorldFederationCodec.MaxResponseBytes"/>).</summary>
    public const string OversizeDetachReason = "world.observation.oversize";

    private readonly Channel<Record> m_frames = Channel.CreateBounded<Record>(options: new BoundedChannelOptions(capacity: PendingDeliveryLimit) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = true });
    // The current generation's sampling history; TakeCut replaces it, its one writer after construction.
    private WorldProjectionSampler m_sampler = new(updateSeconds: disclosure().Policy.UpdateSeconds);
    private readonly WorldProjectionFeed? m_feed = ((tier == WorldDisclosureTier.Presentation)
        ? new WorldProjectionFeed(
            recipient: recipient,
            seeds: (server ?? throw new ArgumentNullException(paramName: nameof(server), message: "A presentation-tier projection reads its authority's store, clock and document.")).ClockSeeds,
            jobs: server.Jobs
        )
        : null);
    private readonly WorldBodyHistory m_history = new();
    private readonly WorldOwnBodyStream m_ownBodies = new();
    // The field catalog the stream last wrote, which every run since names.
    private WorldFieldCatalog? m_catalogSent;

    private readonly record struct Record(WorldFederationResponse Kind, ReadOnlyMemory<byte> Head,
        ReadOnlyMemory<byte> Bodies = default, ReadOnlyMemory<byte> Tail = default) {
        public async Task WriteAsync(Stream output, CancellationToken ct) {
            var payloadLength = checked(Head.Length + Bodies.Length + Tail.Length);
            if (payloadLength <= 65536) {
                var packet = new byte[FrameCodec.PrefixBytes + payloadLength];
                FrameCodec.WritePrefix(packet, (byte)Kind, payloadLength);
                Head.CopyTo(packet.AsMemory(FrameCodec.PrefixBytes));
                if (!Bodies.IsEmpty) { Bodies.CopyTo(packet.AsMemory(FrameCodec.PrefixBytes + Head.Length)); }
                if (!Tail.IsEmpty) { Tail.CopyTo(packet.AsMemory(FrameCodec.PrefixBytes + Head.Length + Bodies.Length)); }
                await output.WriteAsync(packet, ct).ConfigureAwait(false);
            } else {
                var prefix = new byte[FrameCodec.PrefixBytes + Head.Length];
                FrameCodec.WritePrefix(prefix, (byte)Kind, payloadLength);
                Head.CopyTo(prefix.AsMemory(FrameCodec.PrefixBytes));
                await output.WriteAsync(prefix, ct).ConfigureAwait(false);
                if (!Bodies.IsEmpty) { await output.WriteAsync(Bodies, ct).ConfigureAwait(false); }
                if (!Tail.IsEmpty) { await output.WriteAsync(Tail, ct).ConfigureAwait(false); }
            }
            await output.FlushAsync(ct).ConfigureAwait(false);
        }
    }
    private readonly WorldDeliveryCursor m_cursor = new(lineage: lineage);
    private readonly WorldDeliveryRows m_rows = new();
    private readonly WorldSolidScaleDisclosure m_scales = new();
    private readonly WorldRecipientView? m_view = (view ?? server?.DeliveryView(recipient, tier));

    private WorldDocumentVersion Version => (server?.DocumentVersion ?? default) with { Sequence = m_cursor.Sequence };

    private bool m_invalidated;

    // A generation's first document while a pool thread composes it (WorldProjectionFeed.TryBeginWhole): its stamp and
    // version were taken at the tick it was asked at, and every record stamped after it waits behind it in m_heldBack, so
    // the peer reads the stream in stamp order. Invariant: no record stamped after the document reaches m_frames before
    // the document does; Write is the one door to m_frames and holds every record back while a document is pending.
    private (WorldProjectionPending Composition, WorldStreamStamp Stamp, WorldDocumentVersion Version)? m_document;
    private readonly List<Record> m_heldBack = [];
    // The document owns the first place in this bounded prefix. If later
    // deliveries overflow it, catch up only after the prefix reaches the wire.
    private bool m_documentOverflow;

    /// <summary>The number of encoded records currently retained for this subscriber.</summary>
    public int PendingDeliveries => m_frames.Reader.Count;
    /// <summary>Gets the generation's first document while a pool thread composes it, or <see langword="null"/> when
    /// none is pending. Once it <see cref="WorldProjectionPending.IsCompleted"/>, the next delivery on the stepping thread
    /// sends it and the records held behind it. Read on the stepping thread.</summary>
    public WorldProjectionPending? PendingDocument => m_document?.Composition;

    /// <summary>Sends the generation's first document once its off-tick composition has finished, then the records held
    /// behind it and a composition of what moved since its tick, as the next delivery would; does nothing while it is
    /// still composing or when none is pending. Called on the stepping thread under the authority gate.</summary>
    public void DeliverComposedDocument() => AdoptDocument();

    /// <inheritdoc/>
    public string? DetachReason { get; private set; }

    // Set from the record the full queue refused until the wire consumer has drained to ResumeDeliveryLimit. A
    // subscriber that is behind is sent nothing more, and nothing is composed for it: what it missed is not repaired
    // record by record. When its consumer has drained, the stream cuts to a new generation, which owes the whole
    // disclosed document and a primer snapshot before anything newer, so the peer catches up on its open stream at the
    // rate its link carries, and never holds content of the span it missed part of.
    private bool m_behind;
    private int m_missed;
    // The route this stream last primed, sent again with the catch-up when the queue refused it.
    private WorldAuthorityRouteDescription? m_route;
    private bool m_routeOwed;

    private bool Current() {
        if (m_invalidated) { return false; }
        if (isCurrent?.Invoke() == false) {
            End(reason: ((hasMoved?.Invoke() == true) ? MovedDetachReason : InvalidatedDetachReason));

            return false;
        }
        return !Behind();
    }
    // Whether this delivery is missed because the wire consumer is behind. The delivery that finds the queue drained
    // decides the cut the catch-up rides and goes ahead.
    private bool Behind() {
        // While the composer runs, an empty wire queue says nothing about
        // how far the reader has caught up. AdoptDocument moves the prefix.
        if (m_documentOverflow) { return true; }
        if (!m_behind) {
            return false;
        }
        if (m_frames.Reader.Count > ResumeDeliveryLimit) {
            if (++m_missed > StalledDeliveryLimit) {
                End(reason: BackpressureDetachReason);
            }
            return true;
        }
        m_behind = false;
        m_missed = 0;
        m_cursor.Lapse();
        return false;
    }
    private void End(string reason) {
        DetachReason = reason;
        m_invalidated = true;
        Release();
        m_frames.Writer.TryComplete();
    }
    /// <summary>Writes the sink's queued records to <paramref name="output"/> in order until the sink ends, and writes
    /// nothing after them: a caller that serves a segment of a longer stream decides from <see cref="DetachReason"/>
    /// what follows (<see cref="WriteEndAsync"/>, or the stream's next segment).</summary>
    /// <param name="output">The recipient's connection.</param>
    /// <param name="ct">The stream's lifetime.</param>
    /// <returns>A task that completes when the sink has ended and its last record is written.</returns>
    public async Task PumpAsync(Stream output, CancellationToken ct) {
        await foreach (var item in m_frames.Reader.ReadAllAsync(cancellationToken: ct).ConfigureAwait(continueOnCapturedContext: false)) {
            await item.WriteAsync(output, ct).ConfigureAwait(false);
        }
    }
    /// <summary>Writes the record that ends a projection stream by name
    /// (<see cref="WorldFederationResponse.ProjectionInvalidated"/>).</summary>
    /// <param name="output">The recipient's connection.</param>
    /// <param name="reason">The named reason the stream ended, or <see langword="null"/> for none.</param>
    /// <param name="ct">The stream's lifetime.</param>
    /// <returns>A task that completes when the record is written.</returns>
    public static Task WriteEndAsync(Stream output, string? reason, CancellationToken ct) =>
        WorldFederationCodec.WriteResponseAsync(
            body: ((reason is not null)
                ? Encoding.UTF8.GetBytes(s: reason)
                : ReadOnlyMemory<byte>.Empty),
            ct: ct,
            kind: WorldFederationResponse.ProjectionInvalidated,
            stream: output
        );
    /// <summary>Takes the recipient's acknowledgement of one snapshot record this sink stamped, which later snapshots
    /// are then sent as changes against. A stamp this sink did not issue is ignored.</summary>
    /// <param name="stamp">The acknowledged stamp.</param>
    public void Acknowledge(in WorldStreamStamp stamp) => m_history.Acknowledge(stamp: stamp);
    // Queues what the peer's feed owes it: a whole projection as a definition leaf, a delta as a projection delta leaf.
    private void Present(WorldProjectionDelivery delivery, WorldDocumentVersion version, ulong tick, ulong engineTick) {
        switch (delivery.Kind) {
            case WorldProjectionDeliveryKind.Document:
                WriteRecord(
                    WorldFederationResponse.Definition,
                    WorldFederationCodec.DocumentLeaf(
                        payload: delivery.Payload,
                        tier: tier,
                        version: version
                    )
                );
                break;
            case WorldProjectionDeliveryKind.Delta:
                WriteRecord(
                    WorldFederationResponse.ProjectionDelta,
                    WorldFederationCodec.EncodeProjectionDelta(
                        delta: delivery.Payload,
                        engineTick: engineTick,
                        tick: tick,
                        version: version
                    )
                );
                break;
        }
    }
    // Queues one observation record behind the stream stamp it takes, so the peer's ingress orders it. The record that
    // opens a generation is followed by the route the cut held back.
    private void WriteRecord(WorldFederationResponse kind, byte[] body) {
        if (m_invalidated) {
            return;
        }
        var opens = m_opening;

        Write(kind, WorldFederationCodec.Stamped(body: body, stream: StampRecord(kind: kind)));
        if (opens) { WriteOwedRoute(); }
    }
    // Reads the live body policy and records it on the cursor, which decides a cut when the policy turns redacting.
    private WorldSinkDisclosure ObserveBodies() {
        var bodies = disclosure();
        m_cursor.ObserveBodies(bodies.Policy);
        return bodies;
    }
    // Set from a cut being taken until the generation it opened has its first record.
    private bool m_opening;
    // Takes the cut the cursor decided, once. True when one was taken, after which the stream owes its whole disclosed
    // document and a primer before anything newer, and the generation's first record announces the cut (StampRecord).
    private bool TakeCut() {
        if (!m_cursor.TakeCut()) {
            return false;
        }
        m_manifestBasis = null;
        m_sampler = new WorldProjectionSampler(updateSeconds: disclosure().Policy.UpdateSeconds);
        m_history.Clear();
        m_ownBodies.Clear();
        m_opening = true;
        // The peer drops the session table with the ended span, so the new generation relays it again even unchanged, and
        // no shown run goes on across the cut: every run of the new generation opens at a table of that generation.
        m_sessionsOwed = true;
        m_sessionsCut = true;
        m_sessionsSent.Clear();

        return true;
    }
    // The one door every record's stamp is taken through. A generation a cut opened is announced by its first record:
    // its whole document carries the cut itself, so the peer replaces the document it held in one record and never
    // holds none between the cut and the new document, however its records are paced; any other first record finds a
    // cut record, with no content, written ahead of it.
    private WorldStreamStamp StampRecord(WorldFederationResponse kind) {
        if (kind != WorldFederationResponse.Definition) {
            AnnounceCut();
        }
        m_opening = false;

        return m_cursor.Stamp();
    }
    // Queues the cut record a taken cut still owes, once: a generation with no document to carry its cut (a stream
    // whose view withholds, or a frames-tier stream), or one whose delivery wrote nothing. Then the route the cut held
    // back.
    private void AnnounceCut() {
        if (!m_opening || m_invalidated) {
            return;
        }
        m_opening = false;
        Write(WorldFederationResponse.Cut, WorldFederationCodec.EncodeCut(stream: m_cursor.Stamp(), terminal: false));
        WriteOwedRoute();
    }
    // Queues the route a cut held back, behind the record that opened the cut's generation.
    private void WriteOwedRoute() {
        if (m_routeOwed && (m_route is { } route)) {
            m_routeOwed = false;
            PrimeRoute(route: in route);
        }
    }
    // After a cut, the whole disclosed document under the new generation; the next snapshot this stream sends
    // completes it as the primer.
    private void PrimeAfterCut() {
        if (m_view is null) {
            return;
        }
        if (m_feed is not null) {
            var time = server!.DeliveryTime;

            m_feed.Release();
            if (m_feed.TryBeginWhole(cursor: m_cursor, view: m_view) is { } pending) {
                HoldDocument(pending: pending);
                return;
            }
            Present(
                delivery: m_feed.Compose(cursor: m_cursor, view: m_view),
                engineTick: time.EngineTick,
                tick: time.Tick,
                version: Version
            );

            return;
        }
        m_cursor.ForgetDocument();
        if (m_cursor.DeliverDefinition(view: m_view) is { } whole) {
            WriteRecord(WorldFederationResponse.Definition, WorldFederationCodec.DocumentLeaf(
                payload: Manifest(definition: whole), tier: tier, version: Version));
        }
    }
    // A queued manifest names all members but sends no bytes the previous manifest already supplied.
    private WorldDefinition? m_manifestBasis;
    private byte[] Manifest(WorldDefinition definition) {
        var payload = WorldDocumentManifest.Encode(definition, server?.Document.Revision.Definition, m_manifestBasis);

        m_manifestBasis = definition;
        return payload;
    }
    private void Write(WorldFederationResponse kind, byte[] body) => Write(new Record(kind, body));

    private void Write(Record record) {
        if (m_invalidated) {
            return;
        }
        if (m_document is not null) {
            // Held behind a pending document, bounded as the wire queue is: past it the stream is behind and catches up
            // whole, as a full queue makes it.
            if (m_documentOverflow || m_heldBack.Count >= PendingDeliveryLimit - 1) {
                m_documentOverflow = true;
                m_routeOwed |= (record.Kind == WorldFederationResponse.Route);
            } else {
                m_heldBack.Add(item: record);
            }
            return;
        }
        if (!WorldFederationCodec.WithinResponseCap(kind: record.Kind, length: (((long)record.Head.Length) + record.Bodies.Length + record.Tail.Length))) {
            // The peer's reader refuses a record over its kind's cap and drops the stream without a reason; detach by
            // name here so it reopens knowing why, rather than receiving a record it must refuse.
            End(reason: OversizeDetachReason);

            return;
        }
        if (m_behind || !m_frames.Writer.TryWrite(record)) {
            // The stream's primer, definition revisions and authority route cannot be reconstructed from a lone latest
            // snapshot, so a refused record is not skipped over: everything after it is missed too, and the stream
            // catches up whole once its consumer has drained (Behind). The queued records keep their order ahead of
            // the cut that follows them.
            m_behind = true;
            m_routeOwed |= (record.Kind == WorldFederationResponse.Route);
        }
    }

    // Stamps a generation's first document now, at the tick its composition was asked at, and holds every later record
    // behind it until it is composed. The route a cut held back is the record after it, as WriteRecord sends it.
    private void HoldDocument(WorldProjectionPending pending) {
        var opens = m_opening;
        var version = Version;

        m_document = (pending, StampRecord(kind: WorldFederationResponse.Definition), version);
        if (opens) { WriteOwedRoute(); }
    }
    // Sends a pending first document once it is composed, then the records held behind it in their order, then what
    // moved since its tick as the composition that follows it. A disclosure refusal ends the stream by name, as a
    // composition on the tick does; any other failure is a fault the hub detaches the sink for.
    private void AdoptDocument() {
        if ((m_document is not { } held) || !held.Composition.IsCompleted || m_invalidated) {
            return;
        }
        m_document = null;
        WorldProjectionDelivery delivery;

        try {
            delivery = m_feed!.Adopt(pending: held.Composition);
        } catch (WorldDisclosureException) {
            m_heldBack.Clear();
            End(reason: DisclosureDetachReason);
            return;
        }
        Write(WorldFederationResponse.Definition, WorldFederationCodec.Stamped(
            body: WorldFederationCodec.DocumentLeaf(payload: delivery.Payload, tier: tier, version: held.Version), stream: held.Stamp));
        var heldBack = m_heldBack.ToArray();

        m_heldBack.Clear();
        foreach (var record in heldBack) { Write(record); }
        if (m_documentOverflow) {
            m_documentOverflow = false;
            m_behind = true;
        }
        DeliverDocument(replaced: false);
    }
    public void DeliverAnswer(in QueryAnswer answer) { }
    public void DeliverComposition(WorldComposition composition) { }
    public void DeliverCut(in WorldStreamStamp stream, bool terminal) {
        // No cut ends the hub's fan-out; this stream decides its own cuts.
    }
    public void CloseSpan(ulong stream) { }
    public void DeliverDefinition(WorldDefinition definition, WorldDocumentVersion version, in WorldStreamStamp stream) => DeliverDocument(replaced: true);
    // Queues what a document owes the peer: replaced is whether it came through the whole-document door (a shape change
    // or a jump) rather than a state delivery whose frame moved.
    private void DeliverDocument(bool replaced, WorldPresentationRows? rows = null) {
        AdoptDocument();
        if (!Current()) {
            return;
        }
        if (m_view is null) { throw new InvalidOperationException(message: "A document delivery requires its authority view."); }
        server!.AttachCursor(cursor: m_cursor, recipient: recipient);
        // An install can change the body policy while no snapshot follows (a paused world): it is observed here too, so
        // a policy that turns redacting cuts with the document that carries it.
        _ = ObserveBodies();
        // The session table goes ahead of the document, as it goes ahead of a tick's snapshot.
        RelaySessions(tick: server.Tick.DeliveryTick);

        if (m_feed is not null) {
            // A pending first document is followed, once adopted, by a composition of everything that moved since its
            // tick (AdoptDocument), so nothing is composed meanwhile.
            if (m_feed.Pending) { return; }
            var time = server!.DeliveryTime;
            var cut = false;

            // Only a disclosure refusal ends the stream by name; any other failure to compose is a fault, which the
            // hub detaches the sink for.
            try {
                // A generation's first document, the whole projection, is composed off the tick from this tick's image.
                if ((rows is null) && ((m_feed.Held is null) || m_cursor.CutOwed)) {
                    cut = TakeCut();
                    if (cut) { m_feed.Release(); }
                    if (m_feed.TryBeginWhole(cursor: m_cursor, view: m_view) is { } pending) {
                        HoldDocument(pending: pending);
                        if (cut) { PrimeSnapshot(); }
                        return;
                    }
                }
                var delivery = rows is null ? m_feed.Compose(m_view, m_cursor) : m_feed.ComposeAppearance(m_view, m_cursor, rows);

                if (TakeCut()) {
                    cut = true;
                    m_feed.Release();
                    delivery = m_feed.Compose(cursor: m_cursor, view: m_view);
                }
                Present(
                    delivery: delivery,
                    engineTick: time.EngineTick,
                    tick: time.Tick,
                    version: Version
                );
            } catch (WorldDisclosureException) {
                End(reason: DisclosureDetachReason);
            }
            if (cut) { PrimeSnapshot(); AnnounceCut(); }

            return;
        }

        if (m_cursor.DeliverDefinition(view: m_view) is { } delivered) {
            var cut = TakeCut();

            WriteRecord(WorldFederationResponse.Definition, WorldFederationCodec.DocumentLeaf(
                payload: Manifest(definition: delivered), tier: tier, version: Version));
            // The same decision a session sink completes its replica by. The running tick's snapshot reaches the peer
            // whatever its cadence while the cursor owes rows (DeliverSnapshot), so it counts as following.
            var completion = m_cursor.Completion(cut: cut, replaced: replaced, snapshotFollows: server!.SnapshotFollows);
            if (completion != WorldReplicaCompletion.None) { PrimeSnapshot(cells: (completion == WorldReplicaCompletion.Whole)); }
        } else if (TakeCut()) {
            PrimeAfterCut();
            PrimeSnapshot();
            AnnounceCut();
        }
    }
    // Completes a document delivery with the primer snapshot it owes, outside the cadence: the authority's current table
    // under the live body policy, so the peer is never left on a cut with no bodies to show, or on a replaced arena
    // without its restricted rows' headers, while no tick follows. Without cells it carries the body table alone, whose
    // rows carry those headers.
    private void PrimeSnapshot(bool cells = true) {
        if (m_invalidated || (server is null)) {
            return;
        }
        var primer = server.Document.BuildPrimerSnapshot(cells: cells);

        var frame = WorldInterestFrame.ForPrimer(primer);
        WriteSnapshot(primer with { Entries = frame.Project(disclosure()), Cues = default, MusicBoundary = 0, MusicSenses = 0 }, frame);
    }
    public void DeliverSessionLever(WorldSessionLever lever) { }

    public void DeliverPresentation(WorldPresentationRows rows, WorldDocumentVersion version, in WorldStreamStamp stream) {
        if (!Current()) { return; }
        // A body policy that moved with the edit owes a cut, which the row path refuses so the document door primes it.
        _ = ObserveBodies();
        // The wire carries creations, shades, metadata and reconnect grace (WorldPresentationRows.TryDeserialize refuses placement rows),
        // so rows that move placements travel as the whole document.
        if (rows.MovesPlacements || tier != WorldDisclosureTier.Replica || m_view is null || !m_cursor.TryDeliverPresentation(m_view, rows, out var moved)) {
            DeliverDocument(replaced: true, rows: rows);
        } else if (moved) {
            m_manifestBasis = null;
            var payload = rows.Payload;
            WriteRecord(WorldFederationResponse.PresentationRows, WorldFederationCodec.DocumentLeaf(payload.Span, tier, Version));
            WorldOutputHub.CountPresentationRows(rows);
            WorldBootWork.Count(WorldBootWork.PresentationBytesDelivered, payload.Length);
        }
    }

    private WorldInputPublication[] m_inputDisclosure = [];
    private WorldInputAnswer[] m_answerDisclosure = [];
    private WorldOwnBody[] m_ownBodyDisclosure = [];

    public void DeliverSnapshot(in WorldSnapshot snapshot, in WorldStreamStamp stream) {
        DeliverSnapshot(snapshot, WorldInterestFrame.ForPrimer(snapshot));
    }
    void IWorldInterestSink.DeliverSnapshot(in WorldSnapshot snapshot, WorldInterestFrame frame, in WorldStreamStamp stream) => DeliverSnapshot(snapshot, frame);

    private void DeliverSnapshot(in WorldSnapshot snapshot, WorldInterestFrame frame) {
        AdoptDocument();
        if (!Current()) {
            return;
        }
        // Every authoritative tick checks the peer's anchors, sampled or not: a prediction that misses is owed now. A
        // stream that owes a cut owes its whole projection, carrying the cut, instead, which this tick's snapshot sends
        // ahead of itself (WriteSnapshot), so no delta of the new generation goes ahead of it.
        // The session table goes ahead of every record of the tick, so a session that stopped being disclosed what the
        // stream is reaches the recipient withheld before any content of the tick that ended it. A tick that owes a cut
        // sends it behind the whole projection that carries the cut instead, as does a tick whose records took one.
        RelaySessions(tick: snapshot.Tick);
        if ((m_feed is not null) && !m_cursor.CutOwed) {
            Present(
                delivery: m_feed.Step(m_view!, m_cursor, snapshot.Tick, snapshot.EngineTick),
                engineTick: snapshot.EngineTick,
                tick: snapshot.Tick,
                version: Version
            );

            if (m_invalidated) {
                return;
            }
        }
        // The body policy is observed at every authoritative tick, sampled or not, so a policy that turns redacting cuts
        // at once rather than at the cadence's next sample. A tick is sampled whatever the cadence while a cut, the
        // restricted rows' headers a replaced document could not carry, or the image a session table's new run is
        // proved from, are owed.
        var currentDisclosure = ObserveBodies();
        var bodies = new WorldBodyView(frame, currentDisclosure);
        var atCadence = m_view is null ? snapshot : server!.PresentCues(snapshot, m_view, currentDisclosure.IsFull, bodies);
        m_sampler.SetUpdateSeconds(currentDisclosure.Policy.UpdateSeconds);
        if (m_sampler.TryProject(atCadence, out var projected, (m_cursor.CutOwed || m_cursor.OwesRows || m_sessionImageOwed), bodies)) {
            WriteSnapshot(projected, frame);
        }
        RelayMachines(tick: snapshot.Tick);
    }
    // Queues what each of the world's screens observes, when the table moved since the stream last sent it or the
    // stream missed a tick since.
    //
    // Invariant: a shown row's run (WorldRelayedSession.Since) is the ordinal of the table record, in the stream's current
    // generation, from which on the authority found the session disclosed what the stream is, so a reader covers only
    // images of records stamped after it. A run opens at the table that first shows it, which this stamps before it fills
    // the run in; it goes on only from the table sent at this tick or the tick before, in the same generation (a cut
    // forgets the table sent, TakeCut). This is the one writer of the table and of its stamp.
    private void RelaySessions(ulong tick) {
        if (!presents || (server is null) || (m_view is null) || (tier == WorldDisclosureTier.Frames) || m_invalidated || m_cursor.CutOwed || m_opening) {
            return;
        }
        // A shared session's run goes on only from the table composed at the tick before, or earlier in this one: a tick
        // the stream did not relay may have ended it unseen.
        var contiguous = ((tick == (m_sessionTick + 1UL)) || (tick == m_sessionTick));
        m_sessionsOwed |= !contiguous;
        m_sessionTick = tick;
        WorldSessionRelay.Compose(into: m_sessionsNow, previous: (contiguous ? m_sessionsSent : null), server: server, stream: m_view);
        if (!m_sessionsOwed && System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_sessionsNow).SequenceEqual(other: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_sessionsSent))) {
            return;
        }
        (m_sessionsSent, m_sessionsNow) = (m_sessionsNow, m_sessionsSent);
        m_sessionsOwed = false;
        m_sessionsCut = false;
        var stamp = StampRecord(kind: WorldFederationResponse.Sessions);
        for (var index = 0; (index < m_sessionsSent.Count); index++) {
            if (m_sessionsSent[index] is { Withheld: null, Since: 0L } opened) {
                m_sessionsSent[index] = (opened with { Since = stamp.Ordinal });
                m_sessionImageOwed = true;
            }
        }
        Write(WorldFederationResponse.Sessions, WorldFederationCodec.Stamped(body: WorldSessionRelay.Encode(sessions: m_sessionsSent), stream: stamp));
        WorldProjectionWork.Count(kind: WorldProjectionWork.SessionTables);
        foreach (var session in m_sessionsSent) {
            WorldProjectionWork.Count(kind: ((session.Withheld is null) ? WorldProjectionWork.SessionsShared : WorldProjectionWork.SessionsWithheld));
        }
        m_sessionsOwed = m_behind;
    }
    // Queues what the recipient's copy of the world's machines owes after this tick: the tick's calls, or an image and
    // the calls since it when the copy starts, starts again after a gap, or the machines were replaced.
    private void RelayMachines(ulong tick) {
        if ((m_machineHold is null) || m_invalidated || m_cursor.CutOwed) {
            return;
        }
        if (tick != (m_machineTick + 1UL)) {
            m_machineEpoch = 0UL;
        }
        m_machineTick = tick;
        m_machineRecords.Clear();
        server!.RelayMachines(epoch: ref m_machineEpoch, records: m_machineRecords, tick: tick);
        foreach (var record in m_machineRecords) {
            var body = ((WorldFederationCodec.WithinResponseCap(kind: WorldFederationResponse.Machines, length: (WorldFederationCodec.StreamStampBytes + record.Length)))
                ? record
                : WorldMachineRelay.EncodeUnavailable(epoch: m_machineEpoch, reason: $"the machines' image is {record.Length} bytes, past what one record carries", tick: tick));

            WriteRecord(WorldFederationResponse.Machines, body);
        }
        if (m_behind) {
            m_machineEpoch = 0UL;
        }
    }
    // Writes one sampled or primer snapshot as the peer may see it: redacted under the live body policy, its cells and
    // sizes as its view discloses them. A cut the rows or the body policy decided primes the peer alone first, and this
    // snapshot completes it, its rows advanced again against the generation's whole document so that every observation
    // the document owes the peer rides it.
    private void WriteSnapshot(WorldSnapshot projected, WorldInterestFrame frame) {
        var cells = projected.DocumentCells;
        var replica = (tier == WorldDisclosureTier.Replica);

        if (m_view is not null) {
            projected = projected with { DocumentCells = m_rows.Advance(m_view, m_cursor, cells, replica), Fields = m_rows.AdvanceFields(m_view, projected.Fields) };
        } else if (!cells.IsEmpty || !projected.Fields.IsEmpty) {
            throw new InvalidOperationException(message: "A state change delivery requires its authority view.");
        }
        projected = projected with { SolidScales = ((m_view is null) ? default : m_scales.Filter(m_view, projected.SolidScales)) };
        projected = projected with {
            Inputs = ((recipient is { } inputOwner) ? WorldOwnedRecords.ForOwner(projected.Inputs, inputOwner, ref m_inputDisclosure) : default),
            InputAnswers = ((recipient is { } answerOwner) ? WorldOwnedRecords.ForOwner(projected.InputAnswers, answerOwner, ref m_answerDisclosure) : default),
            OwnBodies = ((recipient is { } bodyOwner) ? WorldOwnedRecords.ForOwner(projected.OwnBodies, bodyOwner, ref m_ownBodyDisclosure) : default),
        };
        // A cut decided while a first document is pending is taken once it is sent: its generation is still opening.
        if ((m_document is null) && TakeCut()) {
            PrimeAfterCut();
            if (m_view is not null) { projected = projected with { DocumentCells = m_rows.Advance(m_view, m_cursor, cells, replica) }; }
        }
        // A generation's table goes behind the record that opened it and ahead of the snapshot that completes it, on
        // every path that opens one (a tick's delivery, a document's, a restored checkpoint's primer), so the generation's
        // first image is one the table's runs cover, and no generation waits on a later tick for its table.
        if (m_sessionsCut) {
            AnnounceCut();
            RelaySessions(tick: projected.Tick);
        }
        projected = projected with { Revision = checked((int)m_cursor.Sequence) };
        // The stream's field catalog travels when it first names fields, again whenever it changes, and with every full
        // image, which a reader holds exactly; between them a run names the catalog the reader holds.
        if (projected.Fields.Catalog is { } catalog) {
            var sends = (projected.Fields.Full || !ReferenceEquals(objA: catalog, objB: m_catalogSent));

            m_catalogSent = catalog;
            projected = projected with { Fields = projected.Fields with { Catalog = (sends ? catalog : null) } };
        }
        var stamp = StampRecord(kind: WorldFederationResponse.Snapshot);
        m_sessionImageOwed = false;
        // One snapshot in SnapshotCheckEvery is sealed with the digest of its whole image, which the receiver compares
        // with the image it rebuilt from the changes; the others carry no digest.
        if ((stamp.Ordinal % SnapshotCheckEvery) == 0L) { projected = projected with { Check = WorldFederationCodec.SnapshotDigest(snapshot: in projected) }; }
        // The owner's own body travels as its difference from the continuation the recipient holds, whose digest the
        // snapshot's own check above was taken over whole.
        projected = projected with { OwnBodies = m_ownBodies.Write(bodies: projected.OwnBodies, stamp: stamp) };
        var (ordinal, baseline) = m_history.Baseline(stamp);
        var image = frame.Capture(projected.Entries);
        var changes = frame.Changes(image, baseline);
        var head = new WireWriter();
        head.WriteBytes(WorldFederationCodec.Stamped(stamp, []));
        if (baseline is not null) {
            head.WriteInt64(ordinal);
            head.WriteInt32(changes.Removed.Length);
            foreach (var slot in changes.Removed) { head.WriteInt32(slot); }
        }
        WorldFederationCodec.WriteSnapshotHeader(head, projected, changes.Count);
        var tail = new WireWriter();
        WorldFederationCodec.WriteSnapshotTail(tail, projected);
        m_history.Remember(stamp, image);
        Write(new Record(baseline is null ? WorldFederationResponse.Snapshot : WorldFederationResponse.SnapshotDelta,
            head.WrittenMemory, changes.Bytes, tail.WrittenMemory));
        // The record holds what it carries of the cells the rows lent the snapshot.
        m_rows.Settle();
    }
    // The replica wire carries one definition-frame kind, so a value-only delivery rides the same encode; a
    // presentation-tier peer is owed only the members of its projection that the values moved.
    public void DeliverState(WorldDefinition definition, WorldDocumentVersion version, in WorldStateStamp stamp, in WorldStreamStamp stream) {
        if ((m_feed is not null) || !stamp.ArenaValues || ((m_view is not null) && m_cursor.FrameMoved(view: m_view))) { DeliverDocument(replaced: false); }
    }
    /// <summary>Queues the route the stream's records describe a traveler along. A sink that owes its reader a cut
    /// holds the route back and sends it behind the record that opens the cut's generation (its whole document, which
    /// carries the cut), so the route is read under the generation it belongs to.</summary>
    /// <param name="route">The traveler's route at this authority.</param>
    public void PrimeRoute(in WorldAuthorityRouteDescription route) {
        m_route = route;
        if (m_cursor.CutOwed || m_opening) {
            m_routeOwed = true;

            return;
        }
        WriteRecord(
            WorldFederationResponse.Route,
            WorldFederationCodec.EncodeRoute(route: in route, tier: tier)
        );
    }
    /// <summary>Releases what the peer's feed holds, its anchor rows included: the peer is gone. Called under the
    /// authority gate once the sink is detached, so no delivery follows it.</summary>
    public void Release() {
        m_document = null;
        m_heldBack.Clear();
        m_documentOverflow = false;
        m_machineHold?.Dispose();
        m_history.Clear();
        m_ownBodies.Clear();
        m_feed?.Release(); m_cursor.Release(); server?.DetachCursor(cursor: m_cursor, recipient: recipient);
    }
    /// <summary>Serves the sink as a whole stream of its own: writes its records, reads the recipient's
    /// acknowledgements, and ends the stream by name when the sink ends.</summary>
    /// <param name="output">The recipient's connection.</param>
    /// <param name="ct">The stream's lifetime.</param>
    /// <returns>A task that completes when either half of the connection closes.</returns>
    public Task StreamAsync(Stream output, CancellationToken ct) =>
        WorldProjectionStream.RunAsync(
            output,
            async token => {
                await PumpAsync(ct: token, output: output).ConfigureAwait(continueOnCapturedContext: false);
                if (m_invalidated) {
                    await WriteEndAsync(ct: token, output: output, reason: DetachReason).ConfigureAwait(continueOnCapturedContext: false);
                }
            },
            (stamp, _, _) => { m_history.Acknowledge(stamp); return ValueTask.CompletedTask; },
            ct
        );
}

/// <summary>Pumps projection records and receives their acknowledgements until either half closes.</summary>
internal static class WorldProjectionStream {
    public static async Task RunAsync(Stream output, Func<CancellationToken, Task> produce,
        Func<WorldStreamStamp, ReadOnlyMemory<byte>, CancellationToken, ValueTask> acknowledge, CancellationToken ct) {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: ct);
        var pump = produce(lifetime.Token);
        var closed = ReadAcknowledgements();
        async Task ReadAcknowledgements() {
            var bytes = new byte[WorldFederationCodec.StreamStampBytes];
            while (!lifetime.IsCancellationRequested) {
                try { await output.ReadExactlyAsync(bytes, lifetime.Token).ConfigureAwait(false); }
                catch (EndOfStreamException) { return; }
                if (!WorldFederationCodec.TryReadStamped(bytes, out var stamp, out _, out _)) { return; }
                await acknowledge(stamp, bytes, lifetime.Token).ConfigureAwait(false);
            }
        }

        await Task.WhenAny(
            task1: pump,
            task2: closed
        ).ConfigureAwait(continueOnCapturedContext: false);
        lifetime.Cancel();
        try {
            await Task.WhenAll(
            pump,
            closed
        ).ConfigureAwait(continueOnCapturedContext: false);
        } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
    }
}
