using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>One seat's own body as its client predicts it: the authority's exact continuation of the body after a
/// delivered tick, stepped on by the authority's own body step through the input the seat sent that the authority had
/// not yet taken, to the tick at which an input the seat sends now would land.</summary>
/// <param name="Endpoint">The authority the prediction is of.</param>
/// <param name="Index">The body's 0-based index at that authority.</param>
/// <param name="ContinuationTick">The authority tick of the continuation the prediction started from.</param>
/// <param name="Tick">The authority tick the prediction reaches.</param>
/// <param name="Position">The predicted foot point.</param>
/// <param name="Velocity">The predicted velocity over the last predicted step, in metres per second.</param>
/// <param name="Orientation">The predicted attitude.</param>
/// <param name="Error">The distance, in metres, by which the latest continuation missed what an earlier prediction
/// reached for its tick, or <see langword="null"/> until the authority has answered one.</param>
/// <param name="PreviousPosition">The predicted foot point one tick before <paramref name="Tick"/>, which a frame between
/// two ticks interpolates from.</param>
/// <param name="PreviousOrientation">The predicted attitude one tick before <paramref name="Tick"/>.</param>
/// <param name="Correction">The latest correction a presentation of the prediction shows: what the seat's path had
/// predicted for a tick, against what the path that replaced it predicts for the same tick.</param>
public readonly record struct WorldPredictedBody(WorldAuthorityEndpoint Endpoint, int Index, ulong ContinuationTick, ulong Tick, FixedVector3 Position, FixedVector3 Velocity, FixedQuaternion Orientation, FixedQ4816? Error, FixedVector3 PreviousPosition, FixedQuaternion PreviousOrientation, WorldPredictionCorrection Correction) {
    /// <summary>Gets the authority ticks the prediction runs ahead of its continuation.</summary>
    public ulong Steps => (Tick - ContinuationTick);
}

/// <summary>One correction of a seat's predicted path as its presentation sees it: the pose the replaced path held for a
/// tick, less the pose the path replacing it holds for that tick. A path the authority confirms is never replaced, so
/// its presentation takes no correction.</summary>
/// <param name="Serial">The correction's number among the seat's presented corrections, from 1; zero names none.</param>
/// <param name="Position">The replaced path's foot point less the new path's, in metres.</param>
/// <param name="Orientation">The world-space turn from the new path's attitude to the replaced path's
/// (<c>old · conj(new)</c>).</param>
/// <param name="Seconds">The window, in seconds, over which a presentation eases the correction out: the seat's lead, the
/// time the divergence took to be answered.</param>
/// <param name="Snaps">Whether the correction is wider than the world's <see cref="WorldMotionDefaults.MaxSmoothError"/>,
/// so a presentation shows the new pose at once rather than easing toward it.</param>
public readonly record struct WorldPredictionCorrection(long Serial, FixedVector3 Position, FixedQuaternion Orientation, float Seconds, bool Snaps);

/// <summary>Predicts a remote seat's own body. Implemented where the authority's body step is reachable (the
/// composition root), so a client predicts with the one step every authority runs and never a second.</summary>
public interface IWorldSeatPrediction {
    /// <summary>Predicts a seat's own body at the client's seat clock (<see cref="WorldClient.SeatClockSeconds"/>).</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <param name="body">The prediction, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the seat is routed to an authority in another process that delivered its
    /// body's continuation and answered an input it can time; otherwise the seat steers from what was delivered.</returns>
    bool TryPredict(int slot, out WorldPredictedBody body);
    /// <summary>Describes a seat's latest prediction: the ticks it stepped past its continuation, or why it predicted
    /// nothing.</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <returns>A one-line reading.</returns>
    string Describe(int slot);
}

/// <summary>The input one seat sent its authority, each batch stamped for the authority tick the seat's prediction showed
/// it at: what a prediction replays past the authority's continuation, and the one place a seat's stamps are made. Holds
/// the most recent <see cref="Capacity"/> batches, the lead measured from the authority's answers, and the seat clock's
/// mapping onto that authority's ticks (<see cref="Clock"/>), a reading only.</summary>
/// <remarks>
/// <para>A seat stamps each batch, and each event in it, for the authority tick its own prediction shows it at: the seat
/// clock plus the lead, with the offset each event was captured at inside that tick (<see cref="Stamp"/>). The authority
/// holds a batch stamped ahead until that tick and admits it there, its offsets intact, and moves one that arrives after
/// its tick to the tick it arrives on (<c>WorldTick.ApplyFederatedIntents</c>). The seat's own body answers a press at
/// once whatever the stamp, since it is predicted, so stamping ahead costs no felt delay.</para>
/// <para>The lead is sized from how long batches waited. Each answer names the tick it took a batch in and how long that
/// batch waited there (<see cref="WorldInputAnswer.Wait"/>), so the tick the batch arrived for, less the seat clock tick it
/// was sent at, is the batch's transit: the clocks' offset and the link's delay in one measured figure. The lead is the
/// greatest transit among the last <see cref="TransitWindow"/> answered batches, so it rises at once to cover a late
/// batch and settles only as the late ones leave the window.</para>
/// <para>The invariant: stamps never go back while the seat sends to one delivery span of one authority at one rate,
/// across its owner incarnations, and the lead raises none past <see cref="WorldInputInterval.MaximumLeadTicks"/> beyond
/// the tick after the latest one delivered. A lead that shrinks therefore holds the stamp while the clock catches up,
/// and events stamped for a held tick keep their order inside it. The held batches are those of that one span, in the
/// order they were stamped. What enforces it: <see cref="Stamp"/> is the one writer of a batch's stamp and of the last
/// one given, <see cref="NextStamp"/> answers no tick before the last one, and only <see cref="Restart"/> forgets it,
/// which <see cref="Follow"/>, the one guard of the span that every send and prediction passes, calls when the span
/// moves, and <see cref="Bind"/> calls when the rate changes; <see cref="Record"/> keeps no batch stamped on a span the
/// history has left.</para>
/// </remarks>
public sealed class WorldSeatSentInput {
    /// <summary>The batches held: two seconds at the highest simulation rate a delivery's round trip is predicted
    /// across.</summary>
    public const int Capacity = 256;
    /// <summary>The answered batches whose transits the lead is the greatest of: long enough to cover a link's jitter
    /// across a burst of presses, short enough that a lead raised by one stall settles within a few seconds of play.</summary>
    public const int TransitWindow = 32;

    /// <summary>One sent batch.</summary>
    /// <param name="Tick">The authority tick the batch was stamped for (<see cref="Stamp"/>): the tick its authority admits
    /// it on when it arrives in time. An authority that holds it the whole hold window admits it earlier.</param>
    /// <param name="Sequence">The highest event sequence the batch carries, or zero for a batch with none.</param>
    /// <param name="Submission">The batch as sent.</param>
    /// <param name="ClientTick">The seat clock, in ticks of the authority's rate, the batch was sent at: what its transit
    /// is measured from.</param>
    /// <param name="DeliveredTick">The authority's latest delivered tick as the batch was sent: every answer to the batch
    /// names a later tick, since the batch arrives for a tick the authority had not stepped.</param>
    public readonly record struct Sent(long Tick, uint Sequence, IntentSubmission Submission, ulong ClientTick, ulong DeliveredTick);

    private readonly Sent[] m_sent = new Sent[Capacity];
    private int m_count;
    private int m_next;
    // Every batch ever recorded is numbered in order, never reusing a number across a forgetting, so a batch keeps one
    // name while older ones are dropped: the batches recorded, and how many had been when the held ones were last forgotten.
    private long m_recorded;
    private long m_forgottenAt;
    // The transits of the last answered batches, and the answer last timed, so each answer is timed once.
    private readonly SlidingAggregate<MaxMonoid<long>, long, long> m_transits = new(capacity: TransitWindow);
    private (ulong Epoch, uint Sequence, ulong Tick) m_timed;
    // The delivery span of the bound authority the history counts the ticks of (Follow).
    private Puck.Abstractions.Presentation.DeliverySpan? m_span;
    // The last stamp given and the offset of the last event stamped for it; a stamp of zero names none.
    private ulong m_stamp;
    private FixedQ4816 m_stampOffset;

    /// <summary>Gets the batches held.</summary>
    public int Count => m_count;
    /// <summary>Gets the serial of the oldest held batch (<see cref="At"/> position 0): every batch recorded is numbered
    /// in order, and a number names one batch for good, while newer batches push older ones out of the history.</summary>
    public long FirstSerial => (m_recorded - m_count);
    /// <summary>Gets the serial the first batch recorded since the held batches were last forgotten took (<see cref="Clear"/>):
    /// one less names no batch at all, and a <see cref="FirstSerial"/> past it means batches recorded since have been
    /// dropped for newer ones.</summary>
    public long ForgottenSerial => m_forgottenAt;

    /// <summary>Gets the authority the held batches were sent to.</summary>
    public WorldAuthorityEndpoint? Endpoint { get; private set; }
    /// <summary>Gets the seat clock's mapping onto the ticks of the authority the batches were sent to.</summary>
    public WorldAuthorityClock Clock { get; } = new();
    /// <summary>Gets the owner incarnation (<see cref="WorldSeatInput.OwnerIncarnation"/>) the held batches were sent
    /// under: an answer is timed only against batches of the incarnation it answers, since every owner numbers its input
    /// epochs and event sequences afresh.</summary>
    public long Incarnation => m_incarnation;
    private long m_incarnation;

    /// <summary>Gets the lead: the greatest transit, in ticks, among the last <see cref="TransitWindow"/> answered
    /// batches (each the tick it arrived for at the authority less the seat clock tick it was sent at), or
    /// <see langword="null"/> before any answer has been timed. A batch sent at seat clock tick <c>c</c> and stamped for
    /// <c>c</c> plus the lead arrives in time for its tick whenever the link is no slower than it was across the
    /// window.</summary>
    public long? Lead => ((m_transits.Count == 0) ? null : m_transits.Aggregate);

    /// <summary>Binds the history to the authority and owner incarnation the seat sends to. Another authority than the
    /// held batches', or another delivery span of the same one (<see cref="Follow"/>), forgets them, the lead, the stamps
    /// and the clock's anchors, since every authority numbers its ticks itself and a restore or a cut renumbers them;
    /// another owner incarnation at the same authority forgets the batches, since every owner numbers its input epochs
    /// and event sequences itself.</summary>
    /// <param name="endpoint">The authority the seat sends to.</param>
    /// <param name="incarnation">The seat input's <see cref="WorldSeatInput.OwnerIncarnation"/>.</param>
    /// <param name="rateHz">The authority's simulation rate, in ticks per second: the unit of the seat clock ticks the
    /// history is timed in and of the hold window its stamps fit. Another rate than the history was timed at forgets
    /// everything (<see cref="Restart"/>): the batches, the lead and the clock count seat clock ticks of the old rate,
    /// and the last stamp may lie past the new rate's narrower window, where every batch stamped after it would wait
    /// that whole window and be admitted before its stamp.</param>
    /// <returns>The delivery span the history is bound to now, which <see cref="Record"/> is given back.</returns>
    public Puck.Abstractions.Presentation.DeliverySpan Bind(WorldAuthorityEndpoint endpoint, long incarnation, int rateHz) {
        ArgumentNullException.ThrowIfNull(argument: endpoint);
        if (!ReferenceEquals(objA: Endpoint, objB: endpoint)) {
            Restart();
            Endpoint = endpoint;
            m_span = endpoint.Mirror.DeliverySpan;
            m_incarnation = incarnation;
            RateHz = rateHz;
            return m_span;
        }
        Follow();
        if (RateHz != rateHz) {
            Restart();
            RateHz = rateHz;
        }
        if (m_incarnation != incarnation) {
            Clear();
            m_incarnation = incarnation;
        }
        return m_span!;
    }
    /// <summary>Gets the authority's simulation rate, in ticks per second, the held batches, the lead and the clock are
    /// timed at; zero before any authority is bound.</summary>
    public int RateHz { get; private set; }
    /// <summary>Forgets everything the history holds (<see cref="Restart"/>) once the delivery span of the authority it is
    /// bound to has moved, and binds it to the span that authority's mirror stands in now. Every stamp, transit and clock
    /// anchor counts the ticks of the span the seat read as it took them, and a restored checkpoint or a cut renumbers
    /// those ticks while the endpoint stands. Changes nothing while the span stands or before any authority is
    /// bound.</summary>
    /// <remarks>The one guard of the history's span: <see cref="Bind"/>, which every send passes, calls it, and so does a
    /// prediction before it reads the history, so neither reads or writes a stamp of a replaced span, whichever runs
    /// first.</remarks>
    public void Follow() {
        if ((Endpoint is { } endpoint) && !ReferenceEquals(objA: m_span, objB: endpoint.Mirror.DeliverySpan)) {
            Restart();
            m_span = endpoint.Mirror.DeliverySpan;
        }
    }
    /// <summary>Times an authority's answer against the batch it answers, once: the batch's transit, the tick it arrived
    /// for (<see cref="WorldInputAnswer.Tick"/> less <see cref="WorldInputAnswer.Wait"/>) less the seat clock tick it was
    /// sent at, joins those the lead is the greatest of. An answer to no held batch changes nothing.</summary>
    /// <param name="answer">The last input the authority answered for the seat's owner.</param>
    public void Observe(in WorldInputAnswer answer) {
        // An answer names one batch by its epoch, sequence and tick together: an earlier owner incarnation's standing
        // answer can share the epoch and sequence of a batch this one sends later, never its tick as well.
        if ((answer.Epoch, answer.Sequence, answer.Tick) == m_timed) {
            return;
        }
        m_timed = (answer.Epoch, answer.Sequence, answer.Tick);
        if (!TryFindSent(answeredAt: answer.Tick, epoch: answer.Epoch, position: out var position, sequence: answer.Sequence)) {
            return;
        }

        var arrived = (answer.Tick - Math.Min(val1: answer.Wait, val2: answer.Tick));

        m_transits.Push(value: ((long)arrived - (long)At(position: position).ClientTick));
    }
    /// <summary>Returns the authority tick a batch sent now is stamped for: never before the last stamp given nor at or
    /// before a tick the authority has delivered, raised to the seat clock plus the lead but no further by the lead than
    /// <see cref="WorldInputInterval.MaximumLeadTicks"/> past the tick after the latest one delivered. With no lead timed
    /// yet, or for an authority that is stopped, the tick after the latest one delivered or the last stamp, whichever is
    /// later. Writes nothing.</summary>
    /// <param name="clientTick">The seat clock, in ticks of the authority's rate.</param>
    /// <param name="deliveredTick">The authority's latest delivered tick.</param>
    /// <param name="stepTicks">The engine ticks of one of the authority's ticks, or zero for an authority whose rate is
    /// zero: it admits nothing until it runs again, so no lead is added.</param>
    /// <returns>The stamp.</returns>
    /// <remarks>The lead only raises a stamp and the window only caps that raise, so the answer never falls below the
    /// last stamp; a change of the authority's rate, which narrows or widens its window, starts the history afresh
    /// (<see cref="Bind"/>).</remarks>
    public ulong NextStamp(ulong clientTick, ulong deliveredTick, ulong stepTicks) {
        var floor = (deliveredTick + 1UL);
        var stamp = Math.Max(val1: m_stamp, val2: floor);

        if ((stepTicks != 0UL) && (Lead is { } lead) && (((long)clientTick + lead) > (long)stamp)) {
            var ceiling = (floor + new WorldInputInterval(floor, 0UL, stepTicks).MaximumLeadTicks);

            stamp = Math.Max(val1: stamp, val2: Math.Min(val1: (ulong)((long)clientTick + lead), val2: ceiling));
        }

        return stamp;
    }
    /// <summary>Stamps a batch before it is sent: the submission, its batch and every event it carries take the tick
    /// <see cref="NextStamp"/> answers, each event keeping the offset it was captured at inside its tick, no earlier than
    /// the event stamped before it for the same tick and clamped inside the tick. The one writer of a stamp.</summary>
    /// <param name="submission">The batch as its seat published it.</param>
    /// <param name="clientTick">The seat clock, in ticks of the authority's rate.</param>
    /// <param name="deliveredTick">The authority's latest delivered tick.</param>
    /// <param name="stepTicks">The engine ticks of one of the authority's ticks, or zero for a stopped authority, whose
    /// tick has no width to clamp an offset inside (the authority's door moves any offset it does not hold).</param>
    /// <returns>The stamped submission; its events are a copy, the published batch's own left as they were.</returns>
    public IntentSubmission Stamp(in IntentSubmission submission, ulong clientTick, ulong deliveredTick, ulong stepTicks) {
        var tick = NextStamp(clientTick: clientTick, deliveredTick: deliveredTick, stepTicks: stepTicks);
        var floor = ((tick == m_stamp) ? m_stampOffset : FixedQ4816.Zero);
        var input = submission.Input;

        if (!input.Events.IsEmpty) {
            var last = ((stepTicks != 0UL) ? new WorldInputInterval(tick, 0UL, stepTicks).LastOffset : FixedQ4816.MaxValue);
            var events = input.Events.ToArray();

            for (var index = 0; (index < events.Length); index++) {
                floor = FixedQ4816.Min(x: FixedQ4816.Max(x: events[index].Offset, y: floor), y: last);
                events[index] = events[index] with { CaptureTick = tick, Offset = floor };
            }
            input = input with { Events = events };
        }
        m_stamp = tick;
        m_stampOffset = floor;
        return submission with { Tick = tick, Input = input with { Tick = tick } };
    }
    /// <summary>Records a batch as it is sent, stamped (<see cref="Stamp"/>) on the span <see cref="Bind"/> answered, and
    /// notes the authority's latest delivered tick on the seat's clock. A batch whose span the authority's mirror has
    /// left since (its reader runs on another thread) is not recorded: the history restarts on the new span
    /// (<see cref="Follow"/>), and the batch, stamped on the old span's ticks, would stand first among the new span's
    /// batches out of order.</summary>
    /// <param name="clientTick">The seat clock, in ticks of the authority's rate, it is sent at.</param>
    /// <param name="deliveredTick">The authority's latest delivered tick the batch was stamped against.</param>
    /// <param name="submission">The stamped batch.</param>
    /// <param name="span">The delivery span <see cref="Bind"/> answered before the batch was stamped.</param>
    public void Record(ulong clientTick, ulong deliveredTick, in IntentSubmission submission, Puck.Abstractions.Presentation.DeliverySpan span) {
        var sequence = 0U;

        Follow();
        if (!ReferenceEquals(objA: m_span, objB: span)) {
            return;
        }
        Clock.Observe(clientTick: clientTick, deliveredTick: deliveredTick);
        foreach (ref readonly var input in submission.Input.Events.Span) {
            sequence = Math.Max(val1: sequence, val2: input.Sequence);
        }
        m_sent[m_next] = new Sent(ClientTick: clientTick, DeliveredTick: deliveredTick, Sequence: sequence, Submission: submission, Tick: (long)submission.Input.Tick);
        m_next = ((m_next + 1) % Capacity);
        m_count = Math.Min(val1: (m_count + 1), val2: Capacity);
        m_recorded++;
    }
    /// <summary>Forgets every batch and the answer last timed, as a new owner incarnation starts: its epochs and
    /// sequences count afresh. The lead and the last stamp stand, since the link and the authority's ticks do.</summary>
    public void Clear() {
        m_count = 0;
        m_next = 0;
        m_forgottenAt = m_recorded;
        m_timed = default;
    }
    /// <summary>Forgets every batch, the lead, the last stamp and the clock's anchors, as the seat starts timing another
    /// authority, or another delivery span of the same one (a restored checkpoint or a cut numbers its ticks on another
    /// timeline): a batch stamped on the replaced span's ticks and an answer of the new span's are never compared.</summary>
    public void Restart() {
        Clear();
        m_transits.Clear();
        m_stamp = 0UL;
        m_stampOffset = FixedQ4816.Zero;
        Clock.Reset();
    }
    /// <summary>Reads a held batch, oldest first.</summary>
    /// <param name="position">The 0-based position, below <see cref="Count"/>.</param>
    /// <returns>The batch.</returns>
    public ref readonly Sent At(int position) => ref m_sent[(((m_next - m_count) + position + Capacity) % Capacity)];
    /// <summary>Finds the held batch carrying an answered event, by its position (<see cref="At"/>). A batch arrives for a
    /// tick its authority had not delivered when it was sent, and is answered on that tick or later (on its stamp, or
    /// earlier when the authority's hold of it ran out), so a batch sent at or after the answer's tick was delivered is
    /// not the one answered: it carries the same epoch and sequence in another stream (a seat whose input restarted its
    /// numbering under the same owner).</summary>
    /// <param name="epoch">The answered input epoch.</param>
    /// <param name="sequence">The answered event sequence.</param>
    /// <param name="answeredAt">The authority tick the answer names.</param>
    /// <param name="position">The batch's 0-based position, oldest first, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when a held batch of that epoch, sent while the authority had delivered only ticks
    /// before the answer's, carries the sequence.</returns>
    public bool TryFindSent(ulong epoch, uint sequence, ulong answeredAt, out int position) {
        for (position = (m_count - 1); (position >= 0); position--) {
            ref readonly var sent = ref At(position: position);

            if ((sent.Submission.Input.Epoch == epoch) && (sent.Sequence == sequence) && (sequence != 0U) && (sent.DeliveredTick < answeredAt)) {
                return true;
            }
        }

        return false;
    }
}
