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

/// <summary>The input one seat sent its authority, each batch stamped with the authority tick it was sent at: what a
/// prediction replays past the authority's continuation. Holds the most recent <see cref="Capacity"/> batches, and the
/// seat clock's mapping onto that authority's ticks (<see cref="Clock"/>).</summary>
public sealed class WorldSeatSentInput {
    /// <summary>The batches held: two seconds at the highest simulation rate a delivery's round trip is predicted
    /// across.</summary>
    public const int Capacity = 256;

    /// <summary>One sent batch.</summary>
    /// <param name="Tick">The authority tick the batch was sent at, as the seat's clock mapped it then
    /// (<see cref="WorldAuthorityClock.TickAt"/>).</param>
    /// <param name="Sequence">The highest event sequence the batch carries, or zero for a batch with none.</param>
    /// <param name="Submission">The batch as sent.</param>
    /// <param name="ClientTick">The seat clock, in ticks of the authority's rate, the batch was sent at: what a prediction
    /// times the batch by, since the tick an answer names less this is the link's lead whatever the mapping of the two
    /// clocks did meanwhile.</param>
    public readonly record struct Sent(long Tick, uint Sequence, IntentSubmission Submission, ulong ClientTick);

    private readonly Sent[] m_sent = new Sent[Capacity];
    private int m_count;
    private int m_next;
    // Every batch ever recorded is numbered in order, never reusing a number across a forgetting, so a batch keeps one
    // name while older ones are dropped: the batches recorded, and how many had been when the held ones were last forgotten.
    private long m_recorded;
    private long m_forgottenAt;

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

    /// <summary>Records a batch as it is sent, after noting the authority's latest delivered tick on the seat's clock. A
    /// batch sent to another authority than the held ones forgets them and the clock's anchors, since every authority
    /// numbers its ticks itself; one sent under another owner incarnation at the same authority forgets the batches,
    /// since every owner numbers its input epochs and event sequences itself.</summary>
    /// <param name="clientTick">The seat clock, in ticks of the authority's rate, it is sent at.</param>
    /// <param name="deliveredTick">The authority's latest delivered tick as the batch is sent.</param>
    /// <param name="submission">The batch.</param>
    /// <param name="endpoint">The authority it is sent to.</param>
    /// <param name="incarnation">The seat input's <see cref="WorldSeatInput.OwnerIncarnation"/> the batch was produced
    /// under.</param>
    public void Record(ulong clientTick, ulong deliveredTick, in IntentSubmission submission, WorldAuthorityEndpoint endpoint, long incarnation) {
        var sequence = 0U;

        if (!ReferenceEquals(objA: Endpoint, objB: endpoint)) {
            Restart();
        } else if (m_incarnation != incarnation) {
            Clear();
        }
        if (!ReferenceEquals(objA: Endpoint, objB: endpoint) || (m_incarnation != incarnation)) {
            Endpoint = endpoint;
            m_incarnation = incarnation;
        }

        Clock.Observe(clientTick: clientTick, deliveredTick: deliveredTick);
        foreach (ref readonly var input in submission.Input.Events.Span) {
            sequence = Math.Max(val1: sequence, val2: input.Sequence);
        }
        m_sent[m_next] = new Sent(ClientTick: clientTick, Sequence: sequence, Submission: submission, Tick: Clock.TickAt(clientTick: clientTick));
        m_next = ((m_next + 1) % Capacity);
        m_count = Math.Min(val1: (m_count + 1), val2: Capacity);
        m_recorded++;
    }
    /// <summary>Forgets every batch, as a new route or input epoch starts.</summary>
    public void Clear() {
        m_count = 0;
        m_next = 0;
        m_forgottenAt = m_recorded;
    }
    /// <summary>Forgets every batch and the clock's anchors, as the seat starts timing another authority, or another
    /// delivery span of the same one (a restored checkpoint or a cut numbers its ticks on another timeline): a batch
    /// stamped on the replaced span's ticks and an answer of the new span's are never compared. The next
    /// <see cref="Record"/> anchors the clock again.</summary>
    public void Restart() {
        Clear();
        Clock.Reset();
    }
    /// <summary>Reads a held batch, oldest first.</summary>
    /// <param name="position">The 0-based position, below <see cref="Count"/>.</param>
    /// <returns>The batch.</returns>
    public ref readonly Sent At(int position) => ref m_sent[(((m_next - m_count) + position + Capacity) % Capacity)];
    /// <summary>Finds the held batch carrying an answered event, by its position (<see cref="At"/>). A
    /// batch is answered after it is sent, and the seat clock maps a send onto the authority's ticks to within the drift
    /// of one <see cref="WorldAuthorityClock.Window"/>, so a batch the clock places more than that window after the
    /// answer's tick is not the one answered: it carries the same epoch and sequence in another stream (a seat whose
    /// input restarted its numbering under the same owner), and timing the answer against it gives a lead below zero.</summary>
    /// <param name="epoch">The answered input epoch.</param>
    /// <param name="sequence">The answered event sequence.</param>
    /// <param name="answeredAt">The authority tick the answer names.</param>
    /// <param name="position">The batch's 0-based position, oldest first, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when a held batch of that epoch that the answer can follow carries the
    /// sequence.</returns>
    public bool TryFindSent(ulong epoch, uint sequence, ulong answeredAt, out int position) {
        for (position = (m_count - 1); (position >= 0); position--) {
            ref readonly var sent = ref At(position: position);

            if ((sent.Submission.Input.Epoch == epoch) && (sent.Sequence == sequence) && (sequence != 0U) &&
                (sent.Tick <= ((long)answeredAt + WorldAuthorityClock.Window))) {
                return true;
            }
        }

        return false;
    }
}
