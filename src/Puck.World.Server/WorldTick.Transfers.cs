using Puck.Abstractions.Collections;
using Puck.Commands;
using Puck.Maths;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldTick {
    // How many federated images the tape was last handed: the tape hears the held set every step while it is
    // non-empty, and once more as it empties.
    private int m_tapedFederatedIntents;
    private WireWriter? m_federatedHashWriter;

    internal void AppendFederatedInputHash(ref ProbeHash hash) {
        var writer = m_federatedHashWriter ??= new();

        writer.Reset();
        var count = 0;

        foreach (var state in m_federatedIntents) { if (state.Active) { count++; } }
        writer.WriteArrayCount(count: count);
        for (var index = 0; (index < m_federatedIntents.Length); index++) {
            var state = m_federatedIntents[index];

            if (state.Active) { WorldFederatedIntentCheckpoint.Write(writer: writer, value: new(index, state.Principal, state.Submission, state.Pending)); }
        }
        hash.Add(values: writer.WrittenSpan);
    }
    /// <summary>Installs a closed rewind group's boundary before admission: the authorities restored together with
    /// this world, and the issuer whose players it admits as guests. Every crossing operation is then decided at the
    /// escrow's door (<see cref="WorldTransferEscrow.Admit"/>). It cannot be replaced during an activation.</summary>
    /// <param name="boundary">The boundary.</param>
    /// <exception cref="ArgumentNullException"><paramref name="boundary"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A boundary is already installed.</exception>
    internal void ConstrainTransferAuthorities(WorldTransferBoundary boundary) =>
        Host.ExecuteAuthorityOperation(operation: () => Host.TransferEscrow.Constrain(boundary: boundary));

    // Admits every queued packet exactly once, in order, then republishes only the accepted held image. A row is
    // accepted only while the same peer principal still occupies its slot; an onward transfer leaves the old row
    // inert, and slot reuse can never inherit it. ApplyIntentSubmission remains the one Drive/grant/input-hold door.
    // Every event of the owner's current epoch is applied or the owner's input is restarted, which the authority
    // publishes: a packet is never skipped while later ones are applied over it, since each rests on the one before.
    // A link that delays and then bunches its delivery hands one tick the packets of many: a packet whose events the
    // owner has no room for this tick (WorldInputOwner.Room) waits, with every packet behind it, for a later tick, so a
    // burst is spread over the ticks after it rather than refused whole. Only a packet no tick could take (more events
    // than StepCapacity) goes to the admission that refuses it.
    // The invariant: the authority's state is a function of the admitted inputs at their admitted ticks. A seat stamps
    // each batch for the tick its own prediction shows it at (WorldInputBatch.Tick); a batch stamped for a later tick
    // than this one waits here, with every packet behind it, and is admitted on its stamped tick, so its presses keep
    // the offsets they claim in that tick. One stamped for a tick already past is admitted now and its claims moved by
    // the door's retime rule (WorldInputOwner.TryAdmit), counted in world.tick.federated-retimed. No packet waits for
    // its stamp longer than the hold window (WorldInputInterval.MaximumLeadTicks) from the tick it arrived for: one
    // stamped further ahead is admitted when its hold runs out, its claims retimed, and counted in
    // world.tick.federated-ahead, so no sender grows the queue or claims a time further ahead, and a stamp of another
    // authority's ticks (a forwarded traveller's batch stamped before its seat saw the crossing) costs a held moment, not
    // a restart. A capture loss carries no time to wait for and cancels on the tick it arrives for. This is the one door
    // a remote batch enters by, and the tape records each tick's queue with every packet's stamp and arrival tick
    // (TapFederatedIntents), so a replay decides the same.
    private void ApplyFederatedIntents() {
        for (var index = 0; (index < m_federatedIntents.Length); index++) {
            ref var state = ref m_federatedIntents[index];

            if (!state.Active) { continue; }
            if (Host.Body(index: index) is not { } body) {
                NoteFederatedDrop(bodyIndex: index, reason: "its slot holds no body");
                continue;
            }
            if (!Host.Population.IsAdmittedPeer(bodyIndex: index)) {
                NoteFederatedDrop(bodyIndex: index, reason: "its body is not an admitted peer's");
                continue;
            }
            if (Host.Population.PeerPrincipal(index: index) != state.Principal) {
                NoteFederatedDrop(bodyIndex: index, reason: $"its slot belongs to {Host.Population.PeerPrincipal(index: index).Describe()}, not {state.Principal.Describe()}");
                continue;
            }

            var admitted = false;
            var restarted = false;
            var pending = state.Pending;
            var waiting = ReadOnlyMemory<IntentSubmission>.Empty;
            var interval = Host.Input.Interval;

            for (var position = 0; (position < pending.Length); position++) {
                var packet = pending.Span[position];
                var left = LeftEpoch(principal: state.Principal, batch: packet.Input, held: out var owner);
                var stamp = packet.Input.Tick;
                // Only a stamp its seat counted in this authority's ticks is waited for: PublishFederatedIntent queued no
                // packet naming another tick space, and one naming none was stamped by no seat.
                var timed = (!packet.Input.CaptureLost && (packet.TickSpace != 0UL));

                if (!left && timed && (stamp > interval.Tick) && ((interval.Tick - Math.Min(val1: packet.Tick, val2: interval.Tick)) < interval.MaximumLeadTicks)) {
                    waiting = pending[position..];
                    break;
                }
                if (!left && (owner is not null) && (packet.Input.Events.Length > owner.Room(tick: interval.Tick)) &&
                    (packet.Input.Events.Length <= owner.StepCapacity)) {
                    WorldTickWork.Process.Add(WorldTickWork.FederatedCarried, (pending.Length - position));
                    waiting = pending[position..];
                    break;
                }
                WorldTickWork.Process.Add(WorldTickWork.FederatedBatches, 1);
                if (left) {
                    // The ordinary state of a stream for a moment after any epoch change: its sender has not yet taken
                    // the epoch this authority published. Restarting for it would restart again for every packet in
                    // flight.
                    WorldTickWork.Process.Add(WorldTickWork.FederatedStale, 1);
                    NoteFederatedDrop(bodyIndex: index, reason: $"its batches name input epoch {packet.Input.Epoch} of revision {packet.Input.Revision}; this authority holds epoch {owner!.Epoch} of revision {owner.Revision}");
                    continue;
                }
                if (timed && (packet.Tick < stamp) && (packet.Tick < interval.Tick)) { WorldTickWork.Process.Add(WorldTickWork.FederatedHeld, 1); }
                if (timed && (stamp > interval.Tick)) { WorldTickWork.Process.Add(WorldTickWork.FederatedAhead, 1); }

                var submission = WorldAcceptedInput.Admitted(entityIndex: index, packet: in packet, principal: state.Principal, tick: interval.Tick);
                var epoch = (owner?.Epoch ?? 0UL);
                var retimed = (owner?.RetimedEvents ?? 0L);
                var admission = ApplyIntentSubmission(body: body, remote: true, submission: submission, wait: ((interval.Tick > packet.Tick) ? (interval.Tick - packet.Tick) : 0UL));

                if (owner is not null) { WorldTickWork.Process.Add(WorldTickWork.FederatedRetimed, (owner.RetimedEvents - retimed)); }
                if (!admission.IsAccepted) {
                    var refusal = (admission.InputRefusal ?? admission.Permission.DescribeRefusal(
                        actor: state.Principal,
                        subject: $"body:{index}",
                        verb: "drive"
                    ));

                    if (!admission.Permission.IsAllowed || refusal.StartsWith(value: "input.permission", comparisonType: StringComparison.Ordinal) || refusal.StartsWith(value: "input.owner", comparisonType: StringComparison.Ordinal)) {
                        // Authority, not input: the same packet is taken again once the grant returns.
                        NoteFederatedDrop(bodyIndex: index, reason: refusal);
                        continue;
                    }
                    // A refused packet of the current epoch leaves every later one resting on input this authority
                    // never took, so the owner's input starts again; an admission that reset the owner itself (a lost
                    // capture, an overflow) has already moved the epoch.
                    if ((owner is not null) && (owner.Epoch == epoch)) { Host.Input.Reset(state.Principal); }
                    WorldTickWork.Process.Add(WorldTickWork.FederatedRestarts, 1);
                    NoteFederatedDrop(bodyIndex: index, reason: $"its input was restarted: {refusal}");
                    restarted = true;
                    break;
                }
                NoteFederatedDrop(bodyIndex: index, reason: null);
                admitted = true;
                state = state with { Submission = WorldAcceptedInput.HeldRepeat(admitted: in submission, catalog: Host.Population.InputCatalog) };
            }
            state = state with { Pending = waiting };
            if (restarted) {
                state = state with { Submission = null };
                continue;
            }
            if (admitted) { continue; }
            if (state.Submission is not { } current) { continue; }
            if (LeftEpoch(principal: state.Principal, batch: current.Input, held: out _)) {
                // The held image belongs to an epoch this authority left; its sender republishes it in the new one.
                state = state with { Submission = null };
                continue;
            }
            var repeated = WorldAcceptedInput.Admitted(entityIndex: index, packet: in current, principal: state.Principal, tick: Host.Input.Interval.Tick);

            _ = ApplyIntentSubmission(body: body, remote: true, submission: repeated);
        }
    }
    // Whether a batch names an input epoch its owner has left; an owner this authority has not admitted leaves none.
    private bool LeftEpoch(Principal principal, in WorldInputBatch batch, out WorldInputOwner? held) =>
        (Host.Input.TryGet(input: out held, principal: principal) && ((batch.Revision != held!.Revision) || (batch.Epoch != held.Epoch)));
    /// <summary>Names a federated input this authority did not apply, once when the reason starts or changes, so a
    /// remote seat whose body stands still says why. A <see langword="null"/> reason marks the body as taking input
    /// again.</summary>
    /// <param name="bodyIndex">The body the input names; an input that names none shares one key.</param>
    /// <param name="reason">Why the input was dropped, or <see langword="null"/>.</param>
    internal void NoteFederatedDrop(int bodyIndex, string? reason) {
        var key = ((((uint)bodyIndex) < ((uint)m_federatedIntents.Length)) ? bodyIndex : -1);

        if (reason is null) {
            _ = m_federatedDrops.Clear(key: key);

            return;
        }
        if (m_federatedDrops.Set(key: key, reason: reason) && Host.Output.HasNarrationSink) {
            Host.Output.Narrate(
                channel: "world.input.federated",
                text: $"[world.input.federated: body:{bodyIndex} input dropped: {reason}]"
            );
        }
    }
    // Hands the tape the federated device images this step is about to apply — a forwarded or federated traveler's
    // input, which reaches this authority through no loopback — so a replay holds exactly the images this step held.
    private void TapFederatedIntents() {
        if (Host.FederatedIntentTap is not { } tap) {
            m_tapedFederatedIntents = 0;
            return;
        }

        var held = CaptureFederatedIntents();

        var count = held.Count;

        if (
            (count == 0) &&
            (m_tapedFederatedIntents == 0)
        ) {
            return;
        }
        tap(obj: held);
        m_tapedFederatedIntents = count;
    }

    /// <summary>Replaces every held federated device image with a taped set — the replay's door for the images a
    /// recorded step held. A replayed image belongs to no stream, so no stream can release it.</summary>
    internal void ReplaceFederatedIntents(IReadOnlyList<WorldFederatedIntentCheckpoint> held, bool resetRemoved = true) {
        lock (Host.AuthorityGate) {
            for (var index = 0; (resetRemoved && (index < m_federatedIntents.Length)); index++) {
                var prior = m_federatedIntents[index];

                if (prior.Active && !held.Any(predicate: item => ((item.Index == index) && (item.Principal == prior.Principal)))) { Host.Input.Reset(prior.Principal); }
            }
            Array.Clear(array: m_federatedIntents);
            foreach (var item in held) {
                var index = item.Index;

                if (((uint)index) < ((uint)m_federatedIntents.Length)) {
                    m_federatedIntents[index] = new WorldFederatedIntentState(
                        Active: true,
                        LeaseId: 0,
                        Principal: item.Principal,
                        Submission: item.Submission,
                        Pending: item.Pending
                    );
                }
            }
        }
    }
    internal static void ValidateFederatedInputs(IReadOnlyList<WorldFederatedIntentCheckpoint> inputs, int capacity) {
        var indices = new HashSet<int>();

        foreach (var input in inputs) {
            if ((((uint)input.Index) >= ((uint)capacity)) || !indices.Add(item: input.Index) || (input.Principal.Kind != PrincipalKind.Peer) ||
                (input.Principal.Index != input.Index) || !input.Principal.IsStamped || (input.Pending.Length > WorldFederatedIntentState.MaximumPending)) {
                throw new ArgumentException(message: "federated input checkpoint has an invalid owner, target or queue");
            }
            if (input.Submission is { } held) { Validate(submission: held); }
            foreach (var pending in input.Pending.Span) { Validate(submission: pending); }
            void Validate(IntentSubmission submission) {
                if ((submission.Principal != input.Principal) || (submission.EntityIndex != input.Index) || (submission.InputOwner is not null)) {
                    throw new ArgumentException(message: "federated input checkpoint has a foreign actor or local controller");
                }
            }
        }
    }
    internal IReadOnlyList<WorldFederatedIntentCheckpoint> CaptureFederatedIntents() {
        var held = new List<WorldFederatedIntentCheckpoint>();

        for (var index = 0; (index < m_federatedIntents.Length); index++) {
            ref readonly var state = ref m_federatedIntents[index];

            if (state.Active) { held.Add(item: new(index, state.Principal, state.Submission, state.Pending)); }
        }
        return held;
    }
    /// <summary>Releases a reservation before commit. A destination that already committed ignores the abort.</summary>
    /// <param name="sourceAuthority">The authenticated namespace that minted the transfer id.</param>
    /// <param name="transferId">The source-minted transfer id.</param>
    /// <param name="caller">Who made the call (<see cref="WorldTransferEscrow.Admit"/>).</param>
    internal void AbortTransfer(string sourceAuthority, ulong transferId, WorldTransferCaller? caller = null) =>
        Host.ExecuteAuthorityOperation(operation: () => Host.TransferEscrow.Abort(
            caller: caller,
            sourceAuthority: sourceAuthority,
            transferId: transferId
        ));
    /// <summary>Retires the acknowledged transaction while preserving stable mobility replay protection.</summary>
    /// <param name="sourceAuthority">The authenticated namespace that minted the transfer id.</param>
    /// <param name="transferId">The source-minted transfer id.</param>
    /// <param name="caller">Who made the call (<see cref="WorldTransferEscrow.Admit"/>).</param>
    internal void AcknowledgeTransfer(string sourceAuthority, ulong transferId, WorldTransferCaller? caller = null) =>
        Host.ExecuteAuthorityOperation(operation: () => Host.TransferEscrow.Acknowledge(
            caller: caller,
            sourceAuthority: sourceAuthority,
            transferId: transferId
        ));
    /// <summary>Clears one exact authenticated arrival-border latch after reciprocal hysteresis is satisfied.
    /// Callers already execute under the authority operation gate.</summary>
    internal bool ClearTransferArrivalBorder(int bodyIndex, string expectedBorder) =>
        Host.TransferEscrow.ClearArrivalBorder(
            bodyIndex: bodyIndex,
            expectedBorder: expectedBorder
        );
    /// <summary>Commits detached bodies into a live reservation. A repeated committed id is idempotently accepted;
    /// an expired or absent reservation is refused; an arrival whose record the crossing log answered uncertain lands
    /// nothing and is narrated on <c>world.transfer</c>.</summary>
    /// <param name="sourceAuthority">The authenticated namespace that minted the transfer id.</param>
    /// <param name="transferId">The source-minted transfer id.</param>
    /// <param name="members">The travelers in reservation order.</param>
    /// <param name="reason">The named refusal or uncertainty, or empty on success.</param>
    /// <param name="confirmed">Home's answers to this destination's question for this commit, keyed by hop key and
    /// incarnation.</param>
    /// <returns><see cref="WorldTransferStatus.Committed"/> when the commit is authoritative here,
    /// <see cref="WorldTransferStatus.Uncertain"/> while only this authority's recovery can decide, and
    /// <see cref="WorldTransferStatus.Missing"/> for a refusal.</returns>
    /// <param name="caller">Who made the call (<see cref="WorldTransferEscrow.Admit"/>).</param>
    internal WorldTransferStatus CommitTransfer(string sourceAuthority, ulong transferId, IReadOnlyList<WorldTransferCommitMember> members, out string reason, IReadOnlyDictionary<(WorldTransferKey Key, WorldEntityAddress Incarnation), ulong>? confirmed = null, WorldTransferCaller? caller = null) {
        var resolvedReason = string.Empty;
        // A commit waiting on a crossing record in flight is decided again when it settles: it is not uncertain.
        var (status, waiting) = Host.ExecuteAuthorityOperation(operation: () => (Host.TransferEscrow.Commit(
            caller: caller,
            confirmed: confirmed,
            members: members,
            reason: out resolvedReason,
            sourceAuthority: sourceAuthority,
            transferId: transferId
        ), Host.CrossingInFlight));

        reason = resolvedReason;
        if (
            (status == WorldTransferStatus.Uncertain) &&
            !waiting &&
            Host.Output.HasNarrationSink
        ) {
            Host.Output.Narrate(
                channel: "world.transfer",
                text: $"[world.transfer: transfer={transferId} from '{sourceAuthority}' UNCERTAIN in '{Host.AuthorityIdentity}' — {resolvedReason}]"
            );
        }
        return status;
    }
    /// <summary>Publishes one authenticated federation stream's latest device image. The image is held as replicated
    /// input state and reapplied once per destination tick; it is not consumed merely because this socket update was
    /// sparse relative to the destination clock. The packet is queued with its <see cref="IntentSubmission.Tick"/> set to
    /// the tick it arrives for, the next this authority steps, whatever its sender wrote there; its batch keeps the tick
    /// its sender stamped it for (<see cref="WorldInputBatch.Tick"/>), which decides when it is admitted.</summary>
    /// <remarks>A batch whose <see cref="IntentSubmission.TickSpace"/> names another tick numbering than this authority
    /// delivers in (<see cref="WorldServer.InputTickSpace"/>) is dropped here, before it reaches the queue: its seat
    /// stamped it against another authority's deliveries (a traveller's batch sent before its seat saw the crossing) or
    /// this one's before a restore, so it belongs to another owner's input stream, whose sequences would refuse every
    /// fresh batch behind it. It is decided where the packet arrives, so the queue, the tape and a replay never read a
    /// tick space. A capture loss carries no input and is never dropped for it; it supersedes the packets still queued,
    /// so it cancels on the tick it arrives for whatever stamp waits ahead of it.</remarks>
    internal void PublishFederatedIntent(long leaseId, in IntentSubmission submission) {
        if (
            (leaseId <= 0) ||
            (((uint)submission.EntityIndex) >= ((uint)m_federatedIntents.Length))
        ) {
            NoteFederatedDrop(bodyIndex: submission.EntityIndex, reason: $"lease {leaseId} or body index {submission.EntityIndex} names no held-input row");
            return;
        }

        var published = submission;

        Host.ExecuteAuthorityOperation(operation: () => {
            ref var state = ref m_federatedIntents[published.EntityIndex];

            if (!published.Input.CaptureLost && (published.TickSpace != 0UL) && (published.TickSpace != Host.InputTickSpace)) {
                WorldTickWork.Process.Add(WorldTickWork.FederatedStale, 1);
                NoteFederatedDrop(bodyIndex: published.EntityIndex, reason: "its batch was stamped against another authority's ticks, or this one's before a restore");
                return;
            }
            published = published with { Tick = (m_lastCompletedTick + 1UL) };

            if (!state.Active || (state.LeaseId != leaseId) || (state.Principal != published.Principal)) {
                if (state.Active) { Host.Input.Reset(state.Principal); }
                state = new(leaseId, published.Principal, default, true);
            }
            if (published.Input.CaptureLost || (state.Pending.Length >= WorldFederatedIntentState.MaximumPending)) {
                // A capture loss, or an overflow, which cancels the episode the same way, ends the episode on the tick it
                // arrives for: it supersedes every packet still queued, held for a stamp or for room, and waits for no
                // stamp itself. It never silently drops an unobserved edge.
                published = published with {
                    Intent = default,
                    Input = published.Input with { Image = default, Contributions = default, Events = default, CaptureLost = true },
                };
                state = state with { Pending = new[] { published } };
            } else {
                // Checkpoints and the tape keep the windows they captured, so an append writes only past them.
                ref var storage = ref m_federatedPending[published.EntityIndex];

                state = state with {
                    Pending = AppendOnlyWindows.Append(end: ref storage.End, item: published, storage: ref storage.Storage, window: state.Pending),
                };
            }
        });
    }
    /// <summary>Releases every device image still owned by one closing federation stream. Lease comparison makes
    /// reconnect replacement atomic: a superseded stream cannot release the newer writer. A retired destination
    /// needs no stream cleanup and keeps its frozen checkpoint unchanged.</summary>
    internal void ReleaseFederatedIntents(long leaseId) {
        if (leaseId <= 0) {
            return;
        }

        lock (Host.AuthorityGate) {
            if (Host.AuthorityRetiring) { return; }
            for (var index = 0; (index < m_federatedIntents.Length); index++) {
                if (
                    m_federatedIntents[index].Active &&
                    (m_federatedIntents[index].LeaseId == leaseId)
                ) {
                    Host.Input.Reset(m_federatedIntents[index].Principal);
                    m_federatedIntents[index] = default;
                    NoteFederatedDrop(bodyIndex: index, reason: "its intent stream ended, so what it held is released until the stream reopens");
                }
            }
        }
    }
    // Clears any held federated input image for a transferred peer departing its slot under the authority gate, so
    // neither replay hashes nor per-tick federated admission keep scanning an onward-departed slot.
    internal void ClearDepartedFederatedIntent(int index, Principal principal) {
        System.Diagnostics.Debug.Assert(Host.AuthorityGate.IsHeldByCurrentThread);
        NoteFederatedDrop(bodyIndex: index, reason: null);
        if ((((uint)index) < ((uint)m_federatedIntents.Length)) && m_federatedIntents[index].Active && (m_federatedIntents[index].Principal == principal)) {
            Host.Input.Reset(principal: principal);
            m_federatedIntents[index] = default;
        }
    }
    /// <summary>Reserves destination body indices under a binding transfer lease. The same method backs loopback
    /// colocation and the QUIC authority door; callers never reserve population capacity by inspecting it directly.</summary>
    /// <param name="request">The source-tick deadline, border policy, and prospective travelers.</param>
    /// <param name="confirmed">Home's answers to this destination's question for this reservation, keyed by hop key
    /// and incarnation.</param>
    /// <param name="caller">Who made the call (<see cref="WorldTransferEscrow.Admit"/>).</param>
    /// <returns>The destination's verdict and assigned body indices.</returns>
    internal WorldTransferReservationReply ReserveTransfer(WorldTransferReservationRequest request, IReadOnlyDictionary<(WorldTransferKey Key, WorldEntityAddress Incarnation), ulong>? confirmed = null, WorldTransferCaller? caller = null) =>
        Host.ExecuteAuthorityOperation(operation: () => Host.TransferEscrow.Reserve(
            caller: caller,
            confirmed: confirmed,
            request: request
        ));
    /// <summary>Terminally retires a traveler incarnation after its accepted leave has propagated through this hop.</summary>
    internal void RetireTransferredMobility(in WorldMobilityIdentity mobility) => RetireTransferredIncarnation(incarnation: mobility.Incarnation);
    /// <summary>Terminally retires a traveler incarnation here: the lease that holds it, the commit that landed it and
    /// every credential that names it go (<see cref="WorldTransferEscrow.RetireIncarnation"/>).</summary>
    /// <param name="incarnation">The traveler's incarnation.</param>
    internal void RetireTransferredIncarnation(WorldEntityAddress incarnation) =>
        Host.ExecuteAuthorityOperation(operation: () => Host.TransferEscrow.RetireIncarnation(incarnation: incarnation));
    /// <summary>Retires a traveler here on the word of the authority that handed it on, which says the traveler is gone
    /// for good: every credential this authority keeps for it goes, and its host is told so the authority's own
    /// onward routes go too (<see cref="IWorldTransferForwarder.RetireTraveler"/>). A traveler whose body stands at
    /// this authority, live or parked, is left as it is: the word retires what a forwarding authority keeps of a
    /// traveler, never a body, whose own disconnect and reconnect grace end it.</summary>
    /// <param name="sourceAuthority">The authenticated namespace of the authority that handed the traveler on.</param>
    /// <param name="mobility">The traveler's credential.</param>
    /// <returns><see langword="true"/> when the traveler was retired here; <see langword="false"/> when its body
    /// stands here.</returns>
    internal bool TryRetireHandedOnTraveler(string sourceAuthority, in WorldMobilityIdentity mobility) {
        var credential = mobility;

        return Host.ExecuteAuthorityOperation(operation: () => {
            if (
                Host.TransferEscrow.TryMobilityPrincipal(mobility: in credential, principal: out var principal, sourceAuthority: sourceAuthority) &&
                ((principal.Kind != PrincipalKind.Peer) || Host.Population.HoldsPeer(principal: principal))
            ) {
                return false;
            }
            Host.TransferEscrow.RetireIncarnation(incarnation: credential.Incarnation);
            Host.TransferForwarder?.RetireTraveler(incarnation: credential.Incarnation);
            return true;
        });
    }
    /// <summary>Returns whether this authority keeps a credential for a traveler under a source namespace, at any
    /// ownership epoch.</summary>
    /// <param name="sourceAuthority">The source namespace.</param>
    /// <param name="incarnation">The traveler's incarnation.</param>
    /// <returns><see langword="true"/> when a credential stands.</returns>
    internal bool HoldsTransferredTraveler(string sourceAuthority, WorldEntityAddress incarnation) =>
        Host.ExecuteAuthorityOperation(operation: () => Host.TransferEscrow.HoldsTraveler(incarnation: incarnation, sourceAuthority: sourceAuthority));
    /// <summary>Returns the destination's view of a source-scoped transfer. A <see cref="WorldTransferStatus.Missing"/>
    /// answer is final: the key is tombstoned before it is given (<see cref="WorldTransferEscrow.Status"/>).</summary>
    /// <param name="sourceAuthority">The authenticated namespace that minted the transfer id.</param>
    /// <param name="transferId">The source-minted transfer id.</param>
    /// <param name="caller">Who made the call (<see cref="WorldTransferEscrow.Admit"/>).</param>
    internal WorldTransferStatus TransferStatus(string sourceAuthority, ulong transferId, WorldTransferCaller? caller = null) =>
        Host.ExecuteAuthorityOperation(operation: () => Host.TransferEscrow.Status(
            caller: caller,
            sourceAuthority: sourceAuthority,
            transferId: transferId
        ));
    /// <summary>Reads the authenticated source-border identity for an active escrow-arrived body. Callers already
    /// under the authority operation gate use this to apply reciprocal adjacency hysteresis.</summary>
    internal bool TryTransferArrivalBorder(int bodyIndex, out string border) =>
        Host.TransferEscrow.TryArrivalBorder(
            bodyIndex: bodyIndex,
            border: out border
        );
    /// <summary>Resolves the ordinary peer principal a committed federated transfer assigned.</summary>
    internal bool TryTransferredPrincipal(string sourceAuthority, ulong transferId, int ordinal, out Principal principal) {
        var resolved = default(Principal);
        var found = Host.ExecuteAuthorityOperation(operation: () => Host.TransferEscrow.TryCommittedPrincipal(
            ordinal: ordinal,
            principal: out resolved,
            sourceAuthority: sourceAuthority,
            transferId: transferId
        ));

        principal = resolved;
        return found;
    }
    /// <summary>Resolves a stable incarnation/epoch credential without retaining its disposable transfer id.</summary>
    internal bool TryTransferredPrincipal(string sourceAuthority, in WorldMobilityIdentity mobility, out Principal principal) {
        var resolved = default(Principal);
        var credential = mobility;
        var found = Host.ExecuteAuthorityOperation(operation: () => Host.TransferEscrow.TryMobilityPrincipal(
            mobility: in credential,
            principal: out resolved,
            sourceAuthority: sourceAuthority
        ));

        principal = resolved;
        return found;
    }
}
