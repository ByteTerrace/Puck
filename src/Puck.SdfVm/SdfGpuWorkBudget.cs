using System.Globalization;
using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

/// <summary>
/// One presentation's budget of background GPU work, which every residency's service draws on
/// (<see cref="SdfGpuWork"/>) in place of a budget each: a share of the GPU's time that follows what the frame's own work
/// leaves free (<see cref="Share"/>), by each job's measured GPU time, and at most
/// <see cref="SdfGpuWork.UploadBytesPerSecond"/> of host payload staged, for the residencies together.
/// <para>
/// The share follows the frame (<see cref="Observe"/>). The frame's GPU time is everything the frame itself submits: the
/// presentation reports, each frame, the display's period and the GPU time the render graph's submissions took (every
/// view's, nested views among them, read back from their timestamps), and every residency reports its frame upload's
/// (<see cref="Uploaded"/>: its copies, still and pose kernels and the world's shadow layers), which the next reading adds
/// to the graph's. Every <see cref="FollowFrames"/> frames the budget sets its share to what the frames' mean leaves of
/// the period, short of <see cref="HeadroomShare"/> of it, between <see cref="LeastFrameSeconds"/> of each period and
/// <see cref="SdfGpuWork.GpuShare"/>, so the frame's own work and one frame allowance of background work together fit the
/// period short of the headroom whenever the frame leaves at least <see cref="LeastFrameSeconds"/>; past that the frame
/// is over its period (<see cref="FrameOver"/>) and background work keeps only that floor, the one exception, small and
/// named, that keeps lighting and the bake moving. A frame that needs more of the period lowers the share at once; a frame that
/// needs less raises it by at most <see cref="RiseShare"/> a step, and not on the step after a fall, so a share that
/// fell does not climb back into the frame that pushed it down. With no reading (no display period, or no timed
/// submission: a device without timestamps, or one not read back yet) the share stands at
/// <see cref="SdfGpuWork.GpuShare"/> of a reference 60 Hz period and the budget says why (<see cref="Describe"/>).
/// Background work never shows in the frame's reading (its jobs are timed apart), so it cannot push its own share down,
/// and dynamic resolution, which reads the same views, scales the render grid only once their passes alone overrun the
/// period: optional background work gives way first.
/// </para>
/// <para>
/// One job of background work runs whole before the frame submitted after it, so the allowance a client cuts each job to
/// is one frame's: <see cref="FrameAllowanceSeconds"/>, the share of the period. An average share cannot protect one
/// frame from a long job queued ahead of it; a job cut to the frame allowance can.
/// </para>
/// <para>
/// Invariant: the jobs queued ahead of one frame together fit one frame allowance. Every service on the presentation's
/// queue shares this budget, and each job is admitted (<see cref="AllowanceOf"/>) only when its priced length and the
/// priced length of every charged job entered since the latest frame's submissions (<see cref="FramePassed"/>) and still
/// in flight fit <see cref="FrameAllowanceSeconds"/>, so neither several slots of allowance-sized jobs nor credit banked
/// over a long gap (up to <see cref="MostBankSeconds"/> of the share) queue more than an allowance ahead of a frame. A job
/// entered before that frame's submissions runs ahead of it, and the next frame waits behind that frame whatever the job
/// holds, so it no longer counts against the next frame: counting every job in flight would hold the work to one
/// allowance per round trip through the queue (two or three frames) rather than one a frame. No job is admitted whole
/// because nothing is in flight: a client cuts its job to the allowance (<see cref="SdfGpuWorkAllowance.UnitsWithin"/>)
/// or waits. The one exception keeps work progressing, at the share's pace: the first service whose job does not fit
/// what is left holds the budget (<see cref="Hold"/>), every other budgeted job waits, so the queue drains, the credit
/// banks the held job's price at the share's rate, and with nothing in flight and the price banked the holder's take is
/// admitted whatever its price and runs alone. A job past the allowance is so admitted at most at the share's pace, and
/// never not at all: a unit costlier than the allowance (a bake lattice, which is never split) would otherwise wait for
/// good, and the bake behind it would never settle. The work the frame owes
/// (<see cref="OwedAllowance"/>) takes the same hold: an owed job past what is left of the owed allowance holds the
/// budget (<see cref="Hold"/> with <c>owed</c>), every other service's owed and budgeted job waits, and the holder's job
/// is admitted whole once nothing is queued and the owed credit, which accrues at the owed allowance's rate, has banked
/// its price: an owed unit that never splits (a bake lattice) costs frames at most at the owed allowance's pace, as an
/// optional one does at the share's. The queued length moves only through a charge
/// (<see cref="ChargeGpu"/>, which enters the job), that charge's leaving (<see cref="Leave"/>, once its job completed or
/// was abandoned) and a frame passing (<see cref="FramePassed"/>, which the presentation calls once a frame after the
/// frame submitted); the service leaves each charge at the one place a slot gives up its job.
/// </para>
/// <para>
/// The claim that background work never costs a frame is counted (<see cref="FramesMissedBehind"/>). The service hands
/// over each job's span on the queue's timestamp clock (<see cref="Ran"/>) and the presentation each frame's
/// (<see cref="Observe"/>), and every residency its upload's (<see cref="Uploaded"/>); a frame is behind background work
/// when background work ran on the queue directly before its first submission (no idle gap past
/// <see cref="QueueGapSeconds"/>, the frame's own uploads bridging, never counted) or between its submissions, and it may
/// have been missed for it when that work and the frame's own GPU time, its uploads included, together exceed the
/// display's period. The count is an upper bound:
/// the queue's clock does not show when the frame reached the queue, so the whole run of background work ahead of it is
/// charged as its wait.
/// </para>
/// <para>
/// Credit is a rate of wall time. It accrues by the time since the last accrual, whichever service made it, at the live
/// share, so the work a second does not fall with the frame rate: a service that found the budget empty marks it wanted
/// (<see cref="Want"/>). A busy service banks up to one period per queue slot or <see cref="MostBankSeconds"/>, whichever is
/// longer. The queue still admits only a single frame allowance. An idle service banks at most one allowance,
/// so the frame after an idle spell carries no more
/// background work than any other. A service that is serviced while its host waits asks when the budget next holds
/// (<see cref="UntilHolds"/>) and comes back then.
/// </para>
/// <para>
/// Invariant: the GPU credit lies between a bank's worth and <see cref="MostDebtSeconds"/> of debt, whatever a job
/// reports. Two things hold it, both here: a settled charge is at most the wall time its job was in flight
/// (<see cref="MeasuredWithin"/>), since no job ran longer than that, and the credit is floored at the debt
/// (<see cref="ChargeGpu"/>, <see cref="SettleGpu"/> are the only writes that lower it). So one faulty measurement
/// (a timestamp pair read end before start wraps to nearly the counter's whole range) holds the work for at most
/// <see cref="MostDebtSeconds"/> over the share's seconds, never for good. A settlement replaces what the job's charge
/// actually debited (<see cref="ChargeGpu"/> returns it), never the estimate: the part of an estimate the floor dropped
/// was never taken, so it is never given back, and no settlement raises the credit above where the job's charge found
/// it.
/// </para>
/// <para>
/// Work the frame owes (an arrival's bake lattices: a group that draws nothing yet, or the first detail over the floor
/// it landed first, <see cref="SdfMeshPathBake.OwedGroups"/>) is frame work, not optional
/// background work, and has its own allowance (<see cref="OwedAllowance"/>), set closed-loop on presentation rather than
/// from the frames' timestamps alone, since a GPU the work leaves lightly loaded lowers its clock and its frames then read
/// longer, which would hold the work back and keep the clock down. The control law, once a reading
/// (<see cref="Observe"/>): a reading whose wall interval since the previous one is at least <see cref="MissedShare"/>
/// periods is a missed refresh. A missed refresh while owed work entered the queue in the last
/// <see cref="OwedEpochsWatched"/> frames, unless the frames' own work is over the period (that miss is theirs), or a
/// frame newly judged missed behind background work (<see cref="FramesMissedBehind"/>), halves the allowance at once
/// (<see cref="OwedFallShare"/>) and holds it for <see cref="FollowFrames"/> readings; any other reading past the hold
/// raises it by <see cref="OwedRiseShare"/> of the period. The floor (<see cref="OwedFloorOf"/>) buys progress
/// even when the frame itself misses. The ceiling (<see cref="OwedCeilingOf"/>) also allows the time left after
/// headroom and the frames' own GPU work at the adapter's highest clock. Before the first window and while over
/// period, the ceiling stands at the floor. Owed jobs enter the queue ahead of
/// the next frame as every charged job does, so the jobs queued ahead of one frame fit the owed allowance and the
/// ordinary jobs still fit <see cref="FrameAllowanceSeconds"/>; they never draw on the credit, so the ordinary work
/// (landing, lighting) keeps its share beside them (<see cref="ChargeGpu"/>). The landing of a mesh a staged draw waits for
/// and the first light a shown view reads before its volume publishes (<see cref="SdfMeshIrradiance.OwesFirstLight"/>) are
/// an arrival's work too: one rule, the work a shown view displays missing, takes the GPU the frame leaves idle.
/// </para>
/// <para>
/// Ready consumer minimums share a clock at equal weight (<see cref="TakesMinimum"/>).
/// A minimum that cannot use a slot yields immediately. Optional work uses a
/// second clock (<see cref="Takes"/>) weighted by display pixels. The virtual
/// cost is the job's GPU time divided by that clock's weight. Both clocks
/// share the queue, take estimates and settle measured timestamps. Idle
/// time earns no credit. A held frame's drive takes no turn.
/// </para>
/// <para>Thread-safe.</para>
/// </summary>
/// <param name="time">The clock the credit accrues by (<see cref="IGpuDeviceContext.Time"/>); <see langword="null"/> reads
/// <see cref="TimeProvider.System"/>.</param>
public sealed class SdfGpuWorkBudget(TimeProvider? time = null) {
    // This budget spans all residencies on one device. Packed mesh jobs and a frame's
    // buffer copies use different command sequences, so each learns its own fixed cost.
    internal SdfGpuWorkRate MeshUploads { get; } = new(priorSecondsPerUnit: 1e-10, rise: SdfGpuWorkRate.Fall);
    internal SdfGpuWorkRate BufferUploads { get; } = new(priorSecondsPerUnit: 1e-10, rise: SdfGpuWorkRate.Fall);

    /// <summary>The minimum banking horizon of a busy service. At low refresh the horizon
    /// covers one display period per slot awaiting submission or timing.</summary>
    public const double MostBankSeconds = 0.1;
    /// <summary>The most GPU time, in seconds, the budget owes: half a second. Charges past it are dropped and
    /// counted.</summary>
    public const double MostDebtSeconds = 0.5;
    /// <summary>The least GPU time, in seconds, each display period grants optional background work however full the
    /// frame is: one millisecond, so the lighting's history fill and the bake never starve while the frame's own passes
    /// fill the period. Half of it left a view that stands over its period filling its lighting's histories for good,
    /// since they aged as fast as the fill reached them. Past it the frame keeps its time, and the lighting's age grows;
    /// a unit costlier than it runs through the hold at the share's pace (<see cref="Hold"/>).</summary>
    public const double LeastFrameSeconds = 0.001;
    /// <summary>The share of the display period the budget leaves the frame beyond the GPU time its submissions measured
    /// (the render graph's and the uploads'): a tenth, for the queue time no timestamp covers (the present, barriers and
    /// commands between timed spans, the queue's gaps) and for frame-to-frame variation the mean does not show.</summary>
    public const double HeadroomShare = 0.1;
    /// <summary>The period, in seconds, the allowance is read against while no display period is known: a 60 Hz
    /// frame.</summary>
    public const double ReferencePeriodSeconds = (1.0 / 60.0);
    /// <summary>The frames whose own GPU time one step of the share reads: eight, so the mean spans a view that renders
    /// on alternate frames and a step comes several times a second.</summary>
    public const int FollowFrames = 8;
    /// <summary>The most one step raises the share by: two hundredths, so the share climbs from the least to
    /// <see cref="SdfGpuWork.GpuShare"/> over about ten steps.</summary>
    public const double RiseShare = 0.02;
    /// <summary>The idle gap, in seconds of the queue's clock, past which a frame's first submission is taken to have
    /// waited for nothing that ran before it: a tenth of a millisecond, above the queue's own gap between two
    /// submissions.</summary>
    public const double QueueGapSeconds = 1e-4;
    /// <summary>The background jobs' and uploads' queue spans the budget keeps to judge frames by: the latest 128,
    /// several frames' worth of every slot of several services and of their residencies' uploads.</summary>
    public const int KeptSpans = 128;
    /// <summary>The frames' readings a frame's judgement waits for after its own: two, so the background jobs that ran
    /// before it on the queue, whose fences signaled before its timestamps were written, have been answered and their spans
    /// handed over.</summary>
    public const int JudgeAfter = 2;
    /// <summary>The least weight a turn takes (<see cref="Weigh"/>): a sixty-fourth, so a residency no view shows still
    /// brings the meshes and lighting it owes before its glass shows, at a sixty-fourth of the pace of a residency the
    /// display shows whole.</summary>
    public const double LeastWeight = (1.0 / 64.0);
    /// <summary>The wall time, in seconds, since a turn's last charge during which it holds the other turns to its pace
    /// (<see cref="Takes"/>) unless it found nothing to take since (<see cref="Idle"/>): a tenth of a second, several
    /// frames, so a service whose next job waits on a deadline or a fence keeps its place.</summary>
    public const double ActiveSeconds = 0.1;

    /// <summary>The share of the display period the owed allowance rises by on each reading whose frame presented on time
    /// (<see cref="OwedAllowance"/>): a twentieth, so it climbs from the floor to a light frame's ceiling in about a dozen
    /// frames.</summary>
    public const double OwedRiseShare = 0.05;
    /// <summary>The share of itself the owed allowance keeps when a frame misses a refresh behind owed work: a half.</summary>
    public const double OwedFallShare = 0.5;
    /// <summary>The periods a reading's wall interval since the previous one spans at least to be a missed refresh: one and
    /// a half, half way to the next refresh.</summary>
    public const double MissedShare = 1.5;
    /// <summary>The frames, the current one among them, in which owed work entering the queue makes a missed refresh the
    /// owed work's (<see cref="OwedAllowance"/>): three, the frame read and the two the queue may still hold ahead of
    /// it.</summary>
    public const int OwedEpochsWatched = 3;

    // The host payload bytes the budget banks at most: a full slot ring of the largest jobs.
    private const double MostUploadCreditBytes = (SdfGpuWork.SlotCount * ((double)SdfGpuWork.MostUploadJobBytes));
    // The frames awaiting judgement at most; an older one is judged early rather than dropped.
    private const int MostPendingFrames = 8;

    private readonly Lock m_gate = new();
    private readonly TimeProvider m_time = (time ?? TimeProvider.System);
    private double m_credit = (SdfGpuWork.GpuShare * ReferencePeriodSeconds);
    private double m_uploadCredit = MostUploadCreditBytes;

    private long m_at;
    private bool m_wanted;
    private long m_lastBackground;
    private double m_charged;
    private double m_granted;
    private double m_uploaded;
    private long m_wants;
    private long m_clamped;
    private long m_floored;

    // The live share and the period it is read against, why it stands where it does, and the steps that lowered and
    // raised it. The window of frames the next step reads, the mean the last step read and whether the step after a
    // fall is still held.
    private double m_share = SdfGpuWork.GpuShare;
    private double m_period = ReferencePeriodSeconds;
    private string m_follows = "unread";
    private long m_falls;
    private long m_rises;
    private int m_windowFrames;
    private double m_windowSeconds;
    private double m_frameSeconds;
    private bool m_over;
    // The uploads' GPU time the residencies reported since the latest reading (Uploaded), which the next reading adds to
    // the graph's; its sum over the window, and the window's mean the last step read, the part of m_frameSeconds that is
    // the uploads'.
    private double m_uploadPending;
    private double m_windowUploadSeconds;
    private double m_uploadSeconds;
    private bool m_holding;
    // The wall time between the frames' readings: when the latest came, the window's sum, and the mean the last step
    // read; and the owed allowance that step set (OwedFrameSecondsOf), with the owed jobs charged and their measured GPU
    // time.
    private long m_readingAt;
    private double m_windowWall;
    private int m_windowIntervals;
    private double m_interval;
    private double m_owedFrame = (SdfGpuWork.GpuShare * ReferencePeriodSeconds);
    // The owed work's credit, in GPU seconds: it accrues by wall time at the owed allowance's rate (m_owedFrame a period),
    // every owed charge debits it and its settlement replaces the debit with the measurement, floored at MostDebtSeconds
    // of debt. Only an owed unit past the owed allowance reads it: with nothing queued, the holder of an owed hold
    // (m_heldOwed) runs its unit whole once the credit covers the unit's price (OwedAllowance).
    private double m_owedCredit = (SdfGpuWork.GpuShare * ReferencePeriodSeconds);
    private long m_owedJobs;
    private double m_owedSeconds;
    // The owed allowance's control (StepOwed): its ceiling as last set, the clock share the frames ran at, whether a
    // window has measured the frames, the frames owed work entered the queue in (bit 0 the current one, shifted at each
    // FramePassed), the readings growth is held for after a fall, the judged misses already acted on, and the falls and
    // missed refreshes counted.
    private double m_owedCeiling = (SdfGpuWork.GpuShare * ReferencePeriodSeconds);
    private double m_clockShare = 1.0;
    private bool m_frameMeasured;
    private int m_owedEpochs;
    private int m_owedHold;
    private long m_missedActed;
    private long m_owedFalls;
    private long m_missedRefreshes;

    // The priced length of the charged jobs still in flight and how many they are. The length reads zero whenever the count
    // does, so rounding left by entries and leavings never holds work.
    private double m_queued;
    private int m_queuedJobs;
    // The priced length of the charged jobs entered since the latest frame passed (FramePassed) that have not left, and how
    // many they are: what is queued ahead of the next frame. A job entered before the latest frame's submission runs ahead
    // of that frame, which the next frame waits behind whatever it holds, so the epoch a charge was entered in decides
    // which frame it delays; a charge of an earlier epoch leaves the in-flight count alone.
    private double m_ahead;
    private int m_aheadJobs;
    private long m_epoch;
    // The service holding the budget while the frame is over its period (Hold), the held job's priced length, when the
    // holder last asked, and the holds begun.
    private SdfGpuWorkTurn? m_holder;
    private double m_heldSeconds;
    // Whether the held job is owed work, whose whole admission the owed credit pays for rather than the GPU credit.
    private bool m_heldOwed;
    private long m_heldAt;
    private long m_holds;
    // Every service's turn (Join), in the order they joined.
    private readonly List<SdfGpuWorkTurn> m_turns = [];

    // The latest background jobs' and uploads' spans on the queue's clock (a ring), an upload's marked Own (the frame's
    // own work, which bridges the run ahead of a frame but is never its wait), the frames awaiting judgement with the
    // reading they were taken at, and what the judgements counted.
    private readonly (double Start, double End, bool Own)[] m_spans = new (double Start, double End, bool Own)[KeptSpans];
    private int m_spanNext;
    private int m_spanCount;
    private readonly Queue<PendingFrame> m_pendingFrames = new();
    private long m_readings;
    private long m_framesJudged;
    private long m_framesBehind;
    private long m_framesMissed;
    private double m_behindSeconds;
    private double m_mostBehindSeconds;

    /// <summary>Gets whether the budget holds credit of both kinds, so a service may take its next job.</summary>
    public bool Holds {
        get {
            lock (m_gate) { return ((m_credit > 0.0) && (m_uploadCredit > 0.0)); }
        }
    }
    /// <summary>Gets how long from the last accrual until the budget holds credit of both kinds at its rates: zero when
    /// it holds now. A service its host services between frames runs again after it.</summary>
    public TimeSpan UntilHolds {
        get {
            lock (m_gate) {
                var gpu = ((m_credit > 0.0) ? 0.0 : (-m_credit / m_share));
                var upload = ((m_uploadCredit > 0.0) ? 0.0 : (-m_uploadCredit / SdfGpuWork.UploadBytesPerSecond));

                return TimeSpan.FromSeconds(value: Math.Max(val1: gpu, val2: upload));
            }
        }
    }
    /// <summary>Gets the most host payload bytes the next job may stage: what the upload budget holds, from
    /// <see cref="SdfGpuWork.UploadChunkBytes"/>, which the budget may overdraw once, to
    /// <see cref="SdfGpuWork.MostUploadJobBytes"/>.</summary>
    public int UploadAllowance {
        get {
            lock (m_gate) { return ((int)Math.Clamp(max: SdfGpuWork.MostUploadJobBytes, min: SdfGpuWork.UploadChunkBytes, value: m_uploadCredit)); }
        }
    }
    /// <summary>Gets the GPU credit the budget holds, in seconds; negative while it owes.</summary>
    public double GpuCredit {
        get {
            lock (m_gate) { return m_credit; }
        }
    }
    /// <summary>Gets the share of the GPU's time background work takes now: what the frame's own work leaves of the
    /// display's period, between <see cref="LeastFrameSeconds"/> a period and <see cref="SdfGpuWork.GpuShare"/>.</summary>
    public double Share {
        get {
            lock (m_gate) { return m_share; }
        }
    }
    /// <summary>Gets the frame's own GPU time, in seconds: the render graph's nodes and the residencies' uploads, as the
    /// mean of the latest <see cref="FollowFrames"/> readings (<see cref="Observe"/>), or zero while no frame is
    /// measured. Background work is not in it. Safe to read from any thread.</summary>
    public double FrameSeconds {
        get {
            lock (m_gate) { return (m_frameMeasured ? m_frameSeconds : 0.0); }
        }
    }
    /// <summary>Gets the GPU time, in seconds, one job of background work may take: the share of one display period. A
    /// job runs whole before the frame submitted after it, so every client cuts its jobs to this at its kind's measured
    /// rate (<see cref="SdfGpuWorkRate.UnitsWithin"/>). Safe to read from any thread.</summary>
    public double FrameAllowanceSeconds {
        get {
            lock (m_gate) { return (m_share * m_period); }
        }
    }
    /// <summary>Returns what a service's next budgeted job may take before the frame's deadline
    /// (<see cref="SdfGpuWorkAllowance"/>): the frame allowance less the priced length of the charged jobs entered ahead of
    /// the next frame, or the whole allowance with none, and the job must fit it, however little is in flight. The one
    /// exception is the holder's job (<see cref="Hold"/>): with nothing in flight and the credit banked to its held price,
    /// it is admitted whatever its price. While a hold stands every other service's job waits (no seconds), so the queue
    /// drains for the holder. Safe to call from any thread.</summary>
    /// <param name="turn">The asking service's turn (<see cref="Join"/>).</param>
    /// <returns>The allowance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="turn"/> is <see langword="null"/>.</exception>
    public SdfGpuWorkAllowance AllowanceOf(SdfGpuWorkTurn turn) {
        ArgumentNullException.ThrowIfNull(argument: turn);

        var now = m_time.GetTimestamp();

        lock (m_gate) {
            var allowance = (m_share * m_period);
            var holder = HolderAt(now: now);

            if (HeldFrom(holder, turn) || (holder is not null && m_heldOwed && DrainingOwed)) { return Drained; }
            if (m_aheadJobs > 0) { return new(Queued: true, Seconds: Math.Max(val1: 0.0, val2: (allowance - m_ahead))); }
            // A job still in flight ahead of an earlier frame leaves the next frame's allowance whole; with nothing in flight
            // the holder's job runs whole once the share has paid for it, and every other job fits the allowance.
            if ((m_queuedJobs == 0) && (holder is not null) && !m_heldOwed && (m_credit >= m_heldSeconds)) { return new(Queued: false, Seconds: allowance); }
            return new(Queued: true, Seconds: allowance);
        }
    }
    /// <summary>Holds the budget for a service whose next job, priced at <paramref name="seconds"/>, does not fit what is
    /// left of the allowance: every other service's budgeted job waits, so the jobs queued ahead drain, and with nothing
    /// queued the holder's take is admitted whatever its price once the credit, which banks the price at the share's rate,
    /// covers it (<see cref="AllowanceOf"/>). Without it, a job past the allowance waits for good, or while another service
    /// keeps the queue busy. The hold stands while the holder asks again within <see cref="ActiveSeconds"/>, and ends at
    /// the holder's next charge, or when it finds nothing to take (<see cref="Idle"/>) or parts (<see cref="Part"/>). A
    /// service that asks while another holds holds nothing. An owed job's hold (<paramref name="owed"/>) is paid for by
    /// the owed credit instead, which banks the price at the owed allowance's rate (<see cref="OwedAllowance"/>).</summary>
    /// <param name="turn">The service's turn.</param>
    /// <param name="seconds">The held job's priced GPU time, in seconds.</param>
    /// <param name="owed">Whether the held job is work the frame owes (<see cref="OwedAllowance"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="turn"/> is <see langword="null"/>.</exception>
    public void Hold(SdfGpuWorkTurn turn, double seconds, bool owed = false) {
        ArgumentNullException.ThrowIfNull(argument: turn);
        if (!double.IsFinite(d: seconds) || !(seconds > 0.0)) { return; }

        var now = m_time.GetTimestamp();

        lock (m_gate) {
            if (HeldFrom(holder: HolderAt(now: now), turn: turn)) { return; }
            if (m_holder is null) { m_holds++; }
            m_holder = turn;
            m_heldSeconds = seconds;
            m_heldOwed = owed;
            m_heldAt = now;
        }
    }
    // The hold standing at a time, under the gate: the holder while it asked again within ActiveSeconds; otherwise none,
    // and a lapsed hold is let go.
    private SdfGpuWorkTurn? HolderAt(long now) {
        if (m_holder is null) { return null; }
        if ((now - m_heldAt) <= ((long)(ActiveSeconds * m_time.TimestampFrequency))) { return m_holder; }
        LetGo();
        return null;
    }
    // Whether a standing hold is another turn's, so the asking turn queues nothing (Drained) while the queue drains for it.
    private static bool HeldFrom(SdfGpuWorkTurn? holder, SdfGpuWorkTurn turn) => ((holder is not null) && !ReferenceEquals(objA: holder, objB: turn));
    // The allowance of a turn another turn's hold keeps from queueing anything.
    private static SdfGpuWorkAllowance Drained => new(Queued: true, Seconds: 0.0);
    // Ends the hold, under the gate.
    private void LetGo() {
        m_holder = null;
        m_heldSeconds = 0.0;
        m_heldOwed = false;
    }
    /// <summary>Gets whether the frames' own GPU time (the render graph's and the uploads'), as the last step of the share
    /// read it, fills the display's period short of <see cref="HeadroomShare"/> (<see cref="FrameIsOver"/>).
    /// Optional work then gets <see cref="LeastFrameSeconds"/> and owed work its own floor.</summary>
    public bool FrameOver {
        get {
            lock (m_gate) { return m_over; }
        }
    }
    /// <summary>Gets how long a service whose next job the deadline holds waits before it offers the job again: the priced
    /// length of the charged jobs in flight, at most a period. When the queue has drained,
    /// wake at the held job's credit deadline. Poll at least once a period to renew the hold.</summary>
    public double DeadlineRetrySeconds {
        get {
            lock (m_gate) {
                if (m_queuedJobs > 0) { return m_over ? Math.Max(m_queued, m_period) : Math.Min(m_queued, m_period); }
                if (m_holder is null) { return m_period; }
                var delay = m_heldOwed
                    ? (m_heldSeconds - m_owedCredit) * m_period / m_owedFrame
                    : (m_heldSeconds - m_credit) / m_share;
                return Math.Clamp(delay, 0.0, Math.Min(m_period, ActiveSeconds / 2.0));
            }
        }
    }
    /// <summary>Returns whether a frame whose own submissions take <paramref name="frameSeconds"/> of GPU time each
    /// <paramref name="periodSeconds"/> leaves background work no room: it fills the period short of
    /// <see cref="HeadroomShare"/> of it, the point past which <see cref="ShareOf"/> falls to its least.</summary>
    /// <param name="periodSeconds">The display's period, in seconds; positive.</param>
    /// <param name="frameSeconds">The frame's own GPU time, in seconds.</param>
    /// <returns><see langword="true"/> when the frame is over its period.</returns>
    public static bool FrameIsOver(double periodSeconds, double frameSeconds) =>
        (double.IsFinite(d: frameSeconds) && (frameSeconds >= ((1.0 - HeadroomShare) * periodSeconds)));
    /// <summary>Returns what a service's next job the frame owes may take before the frame's deadline: the owed frame
    /// allowance (<see cref="OwedFrameSeconds"/>) less the priced length of the charged jobs queued ahead of the next frame,
    /// which the job must fit however little is in flight; no seconds while another service holds the budget
    /// (<see cref="Hold"/>), so the queue drains for the holder's job. The one exception is the holder's own owed job: with
    /// nothing in flight and the owed credit banked to its held price it is admitted whatever its price. Without the hold,
    /// an owed job priced past what is left (a bake lattice that never splits, or its next sample window after its first
    /// measured slow) waits for good while any other owed work keeps the queue busy; without the credit, it runs whole at
    /// every empty queue, and each such unit costs the frames queued behind it its whole length. So an owed unit past the
    /// owed allowance runs at most at that allowance's pace, a first detail landing later by the unit's price over the owed
    /// rate. Safe to call from any thread.</summary>
    /// <param name="turn">The asking service's turn (<see cref="Join"/>).</param>
    /// <param name="awaitedShare">The share of the frame's idle GPU time (what its own submissions at the adapter's highest
    /// clock leave of the period short of <see cref="HeadroomShare"/>; the period's, before any frame is measured) the
    /// owed allowance rises to while the asking service's owed work is work an author awaits
    /// (<see cref="SdfGpuWork.AwaitedShare"/>), so awaited work fills the frame's idle time and never stretches it past
    /// its period; zero, a frame with no idle time, or a share under the owed allowance leaves it as it is.</param>
    /// <returns>The allowance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="turn"/> is <see langword="null"/>.</exception>
    public SdfGpuWorkAllowance OwedAllowance(SdfGpuWorkTurn turn, double awaitedShare = 0.0) {
        ArgumentNullException.ThrowIfNull(argument: turn);

        var now = m_time.GetTimestamp();

        lock (m_gate) {
            var holder = HolderAt(now: now);

            if (HeldFrom(holder: holder, turn: turn)) { return Drained; }
            // The same service can have both kinds of work. Once a waiting background
            // job is paid for, let the queue drain for it. Otherwise a succession of
            // owed jobs on that turn can keep displacing it on every refill.
            if (holder is not null && !m_heldOwed && m_credit >= m_heldSeconds) { return Drained; }

            var owed = ((awaitedShare > 0.0) ? Math.Max(val1: m_owedFrame, val2: AwaitedSecondsOf(awaitedShare: awaitedShare)) : m_owedFrame);

            if (holder is not null && m_heldOwed) {
                // Smaller jobs on this very turn could otherwise spend the credit or keep the queue busy.
                if (DrainingOwed) {
                    m_heldAt = now;
                    return Drained;
                }
                return new(Queued: false, Seconds: owed);
            }
            return new(Queued: true, Seconds: Math.Max(0.0, owed - m_ahead));
        }
    }

    private bool DrainingOwed => m_queuedJobs != 0 || m_owedCredit < m_heldSeconds;
    /// <summary>Gets the GPU time, in seconds, the jobs the frame owes may queue ahead of one frame, as the latest reading
    /// set it (<see cref="OwedAllowance"/>'s control law). Safe to read from any thread.</summary>
    public double OwedFrameSeconds {
        get {
            lock (m_gate) { return m_owedFrame; }
        }
    }
    /// <summary>Returns the most GPU time, in seconds, the work the frame owes may queue ahead of one frame: the period
    /// short of <see cref="HeadroomShare"/> of it less the frames' own GPU time at the adapter's highest clock, never less
    /// than the floor (<see cref="OwedFloorOf"/>) and never more than one period, so a frame waits at most that long behind
    /// it.</summary>
    /// <param name="periodSeconds">The display's period, in seconds; positive.</param>
    /// <param name="frameSeconds">The frames' own GPU time at the adapter's highest clock, in seconds.</param>
    /// <returns>The owed allowance's ceiling, in seconds.</returns>
    public static double OwedCeilingOf(double periodSeconds, double frameSeconds) {
        var least = OwedFloorOf(periodSeconds);
        var idle = IdleSecondsOf(frameSeconds: frameSeconds, periodSeconds: periodSeconds);

        return (double.IsNaN(d: idle) ? least : Math.Clamp(max: periodSeconds, min: least, value: idle));
    }
    /// <summary>Returns the minimum owed seconds per period. With no other charges, a held price C and debt B
    /// need at most (C + B) / <see cref="SdfGpuWork.GpuShare"/> seconds of accrual after the queue drains.</summary>
    /// <param name="periodSeconds">Positive display period in seconds.</param>
    /// <returns>The minimum owed allowance in seconds.</returns>
    public static double OwedFloorOf(double periodSeconds) => SdfGpuWork.GpuShare * periodSeconds;
    // What a frame whose own submissions take `frameSeconds` leaves of its period short of HeadroomShare: the one
    // figure the share (ShareOf) and the owed ceiling (OwedCeilingOf) bound; NaN for a NaN input.
    private static double IdleSecondsOf(double periodSeconds, double frameSeconds) => (((1.0 - HeadroomShare) * periodSeconds) - Math.Max(val1: 0.0, val2: frameSeconds));
    // Under the gate: the share of the frame's idle time awaited work may take (OwedAllowance), from the frames' own time
    // at the adapter's highest clock, as the owed ceiling reads it.
    private double AwaitedSecondsOf(double awaitedShare) =>
        (awaitedShare * Math.Max(val1: 0.0, val2: (m_frameMeasured ? IdleSecondsOf(frameSeconds: (m_frameSeconds * m_clockShare), periodSeconds: m_period) : m_period)));
    // One reading's step of the owed allowance's control law (OwedAllowance), under the gate: falls at once on a missed
    // refresh behind owed work or a frame newly judged missed behind background work, holds after a fall, and otherwise
    // rises, between the floor and the ceiling; while the frames are over their period the ceiling is the floor
    // (OwedCeilingOf), so the allowance stands there.
    private void StepOwed(double periodSeconds, double intervalSeconds) {
        var least = OwedFloorOf(periodSeconds);

        m_owedCeiling = ((m_frameMeasured && !m_over) ? OwedCeilingOf(frameSeconds: (m_frameSeconds * m_clockShare), periodSeconds: periodSeconds) : least);

        // A frame whose own work already fills its period misses its refresh with or without the owed work beside it, so
        // that miss is the frame's and never lowers the allowance.
        var missed = ((intervalSeconds > 0.0) && (intervalSeconds >= (MissedShare * periodSeconds)));
        var ours = (missed && !m_over && ((m_owedEpochs & ((1 << OwedEpochsWatched) - 1)) != 0));
        var judged = (m_framesMissed > m_missedActed);

        if (missed) { m_missedRefreshes++; }
        m_missedActed = m_framesMissed;
        if (ours || judged) {
            m_owedFrame *= OwedFallShare;
            m_owedHold = FollowFrames;
            m_owedFalls++;
        } else if (m_owedHold > 0) {
            m_owedHold--;
        } else {
            m_owedFrame += (OwedRiseShare * periodSeconds);
        }
        m_owedFrame = Math.Clamp(max: Math.Max(val1: least, val2: m_owedCeiling), min: least, value: m_owedFrame);
    }
    /// <summary>Gets the priced length, in seconds, of the charged jobs entered since the latest frame passed
    /// (<see cref="FramePassed"/>) and still in flight: the background work queued ahead of the next frame.</summary>
    public double QueuedSeconds {
        get {
            lock (m_gate) { return m_ahead; }
        }
    }
    /// <summary>Marks that a frame's own submissions have reached the queue: every charged job entered before them runs
    /// ahead of that frame, which the next frame waits behind whatever it holds, so they no longer count against the next
    /// frame's allowance (<see cref="AllowanceOf"/>, <see cref="OwedAllowance"/>). They stay in flight until they leave
    /// (<see cref="Leave"/>), and while any is, a job past the allowance waits. Call on the frame thread once a frame,
    /// after the frame submitted.</summary>
    public void FramePassed() {
        lock (m_gate) {
            m_epoch++;
            m_ahead = 0.0;
            m_aheadJobs = 0;
            m_owedEpochs = ((m_owedEpochs << 1) & ((1 << OwedEpochsWatched) - 1));
        }
    }
    /// <summary>Gets the frames that have passed (<see cref="FramePassed"/>) since the budget was made: a clock of frames,
    /// which a client reads to count how many frames a job's round trip spans. Safe to read from any thread.</summary>
    public long FramesPassed {
        get {
            lock (m_gate) { return m_epoch; }
        }
    }
    /// <summary>Gets the frames judged so far that background work may have cost: those behind background work whose own
    /// GPU time and that work together exceeded the display's period. An upper bound; zero supports the claim that
    /// background work never costs a frame.</summary>
    public long FramesMissedBehind {
        get {
            lock (m_gate) { return m_framesMissed; }
        }
    }
    /// <summary>Gets the frames judged so far that background work ran directly ahead of, or between the submissions
    /// of, whether or not it cost them their period.</summary>
    public long FramesBehind {
        get {
            lock (m_gate) { return m_framesBehind; }
        }
    }

    /// <summary>Returns the GPU time, in seconds, a job is charged for a measurement: the measurement when it lies
    /// between zero and the wall time the job was in flight, and otherwise the job's estimate held to that time, since
    /// a job never ran longer than it was in flight.</summary>
    /// <param name="estimate">The seconds the job was estimated to take.</param>
    /// <param name="measured">The seconds its timestamps read.</param>
    /// <param name="inFlight">The wall time, in seconds, between the job's submission and its answer.</param>
    /// <param name="clamped">Whether the measurement was not one the job could have made.</param>
    /// <returns>The seconds to charge, never negative.</returns>
    public static double MeasuredWithin(double estimate, double measured, double inFlight, out bool clamped) {
        var most = Math.Max(val1: 0.0, val2: inFlight);

        clamped = !((measured >= 0.0) && (measured <= most));

        return (clamped ? Math.Clamp(max: most, min: 0.0, value: (double.IsNaN(d: estimate) ? 0.0 : estimate)) : measured);
    }
    /// <summary>Returns the share of the GPU's time background work may take beside a frame whose own submissions take
    /// <paramref name="frameSeconds"/> of GPU time each <paramref name="periodSeconds"/>: what they leave of the period
    /// short of <see cref="HeadroomShare"/>, between <see cref="LeastFrameSeconds"/> of the period and
    /// <see cref="SdfGpuWork.GpuShare"/>.</summary>
    /// <param name="periodSeconds">The display's period, in seconds; positive.</param>
    /// <param name="frameSeconds">The frame's own GPU time, in seconds.</param>
    /// <returns>The share.</returns>
    public static double ShareOf(double periodSeconds, double frameSeconds) {
        var least = Math.Min(val1: (LeastFrameSeconds / periodSeconds), val2: SdfGpuWork.GpuShare);
        var free = (IdleSecondsOf(frameSeconds: frameSeconds, periodSeconds: periodSeconds) / periodSeconds);

        return (double.IsNaN(d: free) ? least : Math.Clamp(max: SdfGpuWork.GpuShare, min: least, value: free));
    }
    /// <summary>Takes one presented frame's reading: the display's period and the GPU time the render graph's submissions
    /// took, read back since the previous frame (zero for a frame that rendered nothing new), to which it adds the
    /// uploads the residencies reported since the previous reading (<see cref="Uploaded"/>): the frame's own GPU time.
    /// Every <see cref="FollowFrames"/> readings it moves the share to <see cref="ShareOf"/> their mean: down at once, up
    /// by at most <see cref="RiseShare"/> and not on the step after a fall. Lockstep and held frames never read the share
    /// (their work is unbudgeted), so a drain's result does not depend on it. A reading that carries the frame's span on
    /// the queue's clock is judged against the background jobs' spans <see cref="JudgeAfter"/> readings later
    /// (<see cref="FramesMissedBehind"/>).</summary>
    /// <param name="periodSeconds">The display's period, in seconds; positive.</param>
    /// <param name="frameSeconds">The render graph's GPU time read back since the previous reading, in seconds.</param>
    /// <param name="queueStartSeconds">When the frame's first submission read back began, in seconds on the queue's
    /// timestamp clock (the clock <see cref="Ran"/> reads).</param>
    /// <param name="queueEndSeconds">When its last submission read back ended, on the same clock; no later than
    /// <paramref name="queueStartSeconds"/> for a reading with no span, which is not judged.</param>
    /// <param name="clockShare">The adapter's graphics clock over its highest while the frames ran, in (0, 1]; one when
    /// unknown. The owed allowance's ceiling scales the frames' GPU time by it (<see cref="OwedCeilingOf"/>), since a clock
    /// the light load let fall stretches every timestamp.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="periodSeconds"/> is not positive.</exception>
    public void Observe(double periodSeconds, double frameSeconds, double queueStartSeconds = 0.0, double queueEndSeconds = 0.0, double clockShare = 1.0) {
        if (!(periodSeconds > 0.0)) { throw new ArgumentOutOfRangeException(paramName: nameof(periodSeconds), actualValue: periodSeconds, message: "A display period is positive."); }

        var now = m_time.GetTimestamp();

        lock (m_gate) {
            var interval = 0.0;
            var upload = m_uploadPending;

            m_uploadPending = 0.0;
            frameSeconds = ((double.IsFinite(d: frameSeconds) ? Math.Max(val1: 0.0, val2: frameSeconds) : 0.0) + upload);
            if ((m_readingAt != 0) && (now > m_readingAt)) {
                interval = ((now - m_readingAt) / ((double)m_time.TimestampFrequency));
                m_windowWall += interval;
                m_windowIntervals++;
            }
            m_clockShare = ((double.IsFinite(d: clockShare) && (clockShare > 0.0)) ? Math.Min(val1: 1.0, val2: clockShare) : 1.0);
            m_readingAt = now;
            if (queueEndSeconds > queueStartSeconds) {
                if (m_pendingFrames.Count >= MostPendingFrames) { Judge(frame: m_pendingFrames.Dequeue()); }
                m_pendingFrames.Enqueue(item: new PendingFrame(End: queueEndSeconds, Own: frameSeconds, Period: periodSeconds, Reading: m_readings, Start: queueStartSeconds));
            }
            m_readings++;
            while ((m_pendingFrames.Count > 0) && ((m_readings - m_pendingFrames.Peek().Reading) > JudgeAfter)) { Judge(frame: m_pendingFrames.Dequeue()); }

            if (m_follows != "frame") {
                // A reading after none starts a window of its own.
                m_follows = "frame";
                m_windowFrames = 0;
                m_windowSeconds = 0.0;
                m_windowUploadSeconds = 0.0;
                m_windowWall = 0.0;
                m_windowIntervals = 0;
            }
            m_period = periodSeconds;
            StepOwed(intervalSeconds: interval, periodSeconds: periodSeconds);
            m_windowFrames++;
            m_windowSeconds += frameSeconds;
            m_windowUploadSeconds += upload;
            if (m_windowFrames < FollowFrames) { return; }
            m_frameSeconds = (m_windowSeconds / m_windowFrames);
            m_uploadSeconds = (m_windowUploadSeconds / m_windowFrames);
            m_frameMeasured = true;
            m_over = FrameIsOver(periodSeconds: periodSeconds, frameSeconds: m_frameSeconds);
            m_interval = ((m_windowIntervals > 0) ? (m_windowWall / m_windowIntervals) : 0.0);
            m_windowFrames = 0;
            m_windowSeconds = 0.0;
            m_windowUploadSeconds = 0.0;
            m_windowWall = 0.0;
            m_windowIntervals = 0;

            var target = ShareOf(frameSeconds: m_frameSeconds, periodSeconds: periodSeconds);

            if (target < m_share) {
                m_share = target;
                m_holding = true;
                m_falls++;
            } else if (m_holding) {
                m_holding = false;
            } else if (target > m_share) {
                m_share = Math.Min(val1: target, val2: (m_share + RiseShare));
                m_rises++;
            }
        }
    }
    /// <summary>Takes a frame with no reading: the share and the owed allowance stand at <see cref="SdfGpuWork.GpuShare"/>
    /// of the display's period, or of <see cref="ReferencePeriodSeconds"/> when none is known, and the budget names
    /// why.</summary>
    /// <param name="periodSeconds">The display's period, in seconds; zero or less when none is known.</param>
    /// <param name="reason">Why there is no reading, one word for <see cref="Describe"/>.</param>
    public void Unread(double periodSeconds, string reason) {
        ArgumentNullException.ThrowIfNull(argument: reason);

        lock (m_gate) {
            m_follows = reason;
            m_over = false;
            LetGo();
            m_period = ((periodSeconds > 0.0) ? periodSeconds : ReferencePeriodSeconds);
            m_share = SdfGpuWork.GpuShare;
            m_owedFrame = (SdfGpuWork.GpuShare * m_period);
            m_owedCeiling = m_owedFrame;
            m_frameMeasured = false;
            m_owedHold = 0;
            m_holding = false;
            m_windowFrames = 0;
            m_windowSeconds = 0.0;
            m_windowUploadSeconds = 0.0;
            m_uploadPending = 0.0;
            m_windowWall = 0.0;
            m_windowIntervals = 0;
            m_readingAt = 0;
        }
    }
    /// <summary>Banks the GPU time and the upload bytes their rates allow since the last accrual by any service.</summary>
    public void Accrue() {
        var now = m_time.GetTimestamp();

        lock (m_gate) {
            var seconds = ((m_at != 0) ? Math.Max(val1: 0.0, val2: ((now - m_at) / ((double)m_time.TimestampFrequency))) : 0.0);
            // The cap bounds what an accrual adds, never what the budget already holds: several services accrue in one
            // frame, and all but the first find no time has passed. A hold banks up to its job's price.
            // Waiting on a queue deadline or a timestamp is also demand. An intervening
            // service poll must not discard the time the first service waited for.
            var held = HolderAt(now) is not null;
            var horizon = Math.Max(MostBankSeconds, SdfGpuWork.SlotCount * m_period);
            var busy = m_wanted || (held && !m_heldOwed) ||
                (m_lastBackground != 0 && now - m_lastBackground <= horizon * m_time.TimestampFrequency);
            var cap = m_share * (busy ? horizon : m_period);

            if (held && !m_heldOwed) { cap = Math.Max(val1: cap, val2: m_heldSeconds); }
            var before = m_credit;

            m_credit = Math.Min(val1: (m_credit + (seconds * m_share)), val2: Math.Max(val1: m_credit, val2: cap));
            m_granted += (m_credit - before);
            // The owed credit banks one owed allowance, or an owed hold's price.
            var owedCap = ((held && m_heldOwed) ? Math.Max(val1: m_owedFrame, val2: m_heldSeconds) : m_owedFrame);

            m_owedCredit = Math.Min(val1: (m_owedCredit + (seconds * (m_owedFrame / m_period))), val2: Math.Max(val1: m_owedCredit, val2: owedCap));
            m_uploadCredit = Math.Min(val1: (m_uploadCredit + (seconds * SdfGpuWork.UploadBytesPerSecond)), val2: Math.Max(val1: m_uploadCredit, val2: MostUploadCreditBytes));
            m_at = now;
            if (seconds > 0.0) { m_wanted = false; }
        }
    }
    /// <summary>Marks that a service found the budget empty with a job to take, so the next accrual banks its whole
    /// gap.</summary>
    public void Want() {
        lock (m_gate) {
            m_wanted = true;
            m_wants++;
        }
    }
    /// <summary>Gives a service a turn on the budget, at full weight, until it parts (<see cref="Part"/>).</summary>
    /// <param name="name">The service's name, which <see cref="Describe"/> prints the turn under.</param>
    /// <returns>The turn.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public SdfGpuWorkTurn Join(string name) {
        ArgumentNullException.ThrowIfNull(argument: name);

        var turn = new SdfGpuWorkTurn(name: name);

        lock (m_gate) { m_turns.Add(item: turn); }
        return turn;
    }
    /// <summary>Takes a service's turn off the budget: it holds no other turn back from then on.</summary>
    /// <param name="turn">The turn <see cref="Join"/> gave.</param>
    public void Part(SdfGpuWorkTurn turn) {
        lock (m_gate) {
            _ = m_turns.Remove(item: turn);
            if (ReferenceEquals(objA: m_holder, objB: turn)) { LetGo(); }
        }
    }
    /// <summary>Returns the weight a turn takes for a residency's share of the display's pixels: the share, held between
    /// <see cref="LeastWeight"/> and one; one for a share that is not a number.</summary>
    /// <param name="share">The share, in [0, 1].</param>
    /// <returns>The weight.</returns>
    public static double WeightOf(double share) => (double.IsNaN(d: share) ? 1.0 : Math.Clamp(max: 1.0, min: LeastWeight, value: share));
    /// <summary>Weighs a turn by its residency's share of the display's pixels (<see cref="WeightOf"/>), which the jobs it
    /// charges from now on move its virtual time over.</summary>
    /// <param name="turn">The turn.</param>
    /// <param name="share">The share, in [0, 1]; zero for a residency no view shows.</param>
    public void Weigh(SdfGpuWorkTurn turn, double share) {
        ArgumentNullException.ThrowIfNull(argument: turn);

        lock (m_gate) { turn.Weight = WeightOf(share: share); }
    }
    /// <summary>Returns whether a service may take a budgeted job now: its turn's virtual time is within one frame
    /// allowance of the least among the other turns that took work within <see cref="ActiveSeconds"/> and have not found
    /// nothing to take since, or no other turn has. A turn that has not taken work in that span is first brought up to
    /// one frame allowance behind that least, so the time it left unused is never banked.</summary>
    /// <param name="turn">The service's turn.</param>
    /// <returns><see langword="true"/> when the service may take a job.</returns>
    public bool Takes(SdfGpuWorkTurn turn) => HasTurn(turn, minimum: false);

    /// <summary>Offers the next consumer minimum ahead of pixel-weighted detail.
    /// Ready minimums share the same allowance and advance at equal weight.</summary>
    public bool TakesMinimum(SdfGpuWorkTurn turn) => HasTurn(turn, minimum: true);

    private bool HasTurn(SdfGpuWorkTurn turn, bool minimum) {
        ArgumentNullException.ThrowIfNull(argument: turn);

        var now = m_time.GetTimestamp();
        var active = ((long)(ActiveSeconds * m_time.TimestampFrequency));

        lock (m_gate) {
            var least = double.PositiveInfinity;
            foreach (var other in m_turns) {
                if (ReferenceEquals(other, turn)) { continue; }
                if (Active(other.MinimumAt)) {
                    if (!minimum) { turn.Holds++; return false; }
                    least = Math.Min(least, other.MinimumVirtual);
                } else if (!minimum && Active(other.ActiveAt)) {
                    least = Math.Min(least, other.Virtual);
                }
            }
            if (double.IsPositiveInfinity(least)) { return true; }

            var slack = m_share * m_period;
            var service = minimum ? turn.MinimumVirtual : turn.Virtual;
            if (!Active(minimum ? turn.MinimumAt : turn.ActiveAt)) {
                // A returning minimum must not inherit a debt from when it
                // was the only consumer, or bank time while it was asleep.
                service = minimum ? least : Math.Max(service, least - slack);
                if (minimum) { turn.MinimumVirtual = service; }
                else { turn.Virtual = service; }
            }
            if (service <= least + slack) { return true; }
            turn.Holds++;
            return false;
        }

        bool Active(long at) => at != 0L && now - at <= active;
    }

    // A request blocked on its worker or readback cannot use the device.
    // Yield to quality as soon as the owed take found nothing to submit.
    internal void YieldMinimum(SdfGpuWorkTurn turn) {
        lock (m_gate) { turn.MinimumAt = 0L; }
    }

    /// <summary>Marks that a service found nothing to take: its turn holds no other turn to its pace until it next takes
    /// work.</summary>
    /// <param name="turn">The service's turn.</param>
    public void Idle(SdfGpuWorkTurn turn) {
        ArgumentNullException.ThrowIfNull(argument: turn);

        lock (m_gate) {
            turn.ActiveAt = 0L;
            turn.MinimumAt = 0L;
            if (ReferenceEquals(objA: m_holder, objB: turn)) { LetGo(); }
        }
    }
    /// <summary>Charges a submitted job's estimated GPU time and enters it among the jobs queued ahead of the next frame
    /// (<see cref="AllowanceOf"/>, <see cref="OwedAllowance"/>) until its charge leaves (<see cref="Leave"/>). A job the
    /// frame owes leaves the GPU credit alone: it is held to the owed allowance and debits the owed credit, which pays only
    /// for an owed unit past that allowance (<see cref="OwedAllowance"/>).</summary>
    /// <param name="seconds">The estimate, in seconds.</param>
    /// <param name="owed">Whether the job is work the frame owes, taken under <see cref="OwedAllowance"/>.</param>
    /// <param name="turn">The submitting service's turn (<see cref="Join"/>), whose virtual time the job moves by its
    /// estimate over the turn's weight, and which counts as having taken work now; <see langword="null"/> for none.</param>
    /// <returns>The charge: the seconds it debited from its credit, the GPU credit or the owed credit (the estimate, less
    /// what the debt's floor dropped), which the job's settlement (<see cref="SettleGpu"/>) replaces, and the seconds it entered the queue with,
    /// which its leaving takes out.</returns>
    public SdfGpuWorkCharge ChargeGpu(double seconds, bool owed = false, SdfGpuWorkTurn? turn = null) {
        var queued = ((double.IsFinite(d: seconds) && (seconds > 0.0)) ? seconds : 0.0);
        var now = m_time.GetTimestamp();

        lock (m_gate) {
            m_queued += queued;
            m_queuedJobs++;
            m_ahead += queued;
            m_aheadJobs++;

            var weight = 1.0;

            if (turn is not null) {
                if (owed) {
                    turn.MinimumVirtual += queued;
                    turn.MinimumAt = Math.Max(now, 1L);
                } else {
                    weight = turn.Weight;
                    turn.Virtual += queued / weight;
                    turn.ActiveAt = Math.Max(now, 1L);
                }
                turn.Charged += queued;
            }
            // Owed work may run while the optional job banks its price without
            // giving up the latter's place in the queue.
            if (turn is not null && ReferenceEquals(m_holder, turn) && owed == m_heldOwed) { LetGo(); }
            if (owed) {
                m_owedJobs++;
                m_owedEpochs |= 1;
                return new SdfGpuWorkCharge(Debited: ChargeOwed(seconds: seconds), Queued: queued) { Epoch = m_epoch, Owed = true, Turn = turn, Weight = weight };
            }
            m_lastBackground = Math.Max(1L, now);
            return new SdfGpuWorkCharge(Debited: Charge(seconds: seconds), Queued: queued) { Epoch = m_epoch, Turn = turn, Weight = weight };
        }
    }
    /// <summary>Takes a charged job out of the jobs in flight, and out of those queued ahead of the next frame when it was
    /// entered since the latest frame passed: its job completed or was abandoned. Each charge leaves once; a charge no job
    /// made (<see langword="default"/>) leaves nothing.</summary>
    /// <param name="charge">The job's charge (<see cref="ChargeGpu"/>'s answer).</param>
    public void Leave(in SdfGpuWorkCharge charge) {
        if (!charge.Entered) { return; }
        lock (m_gate) {
            m_queuedJobs = Math.Max(val1: 0, val2: (m_queuedJobs - 1));
            m_queued = ((m_queuedJobs == 0) ? 0.0 : Math.Max(val1: 0.0, val2: (m_queued - charge.Queued)));
            if (charge.Epoch == m_epoch) {
                m_aheadJobs = Math.Max(val1: 0, val2: (m_aheadJobs - 1));
                m_ahead = ((m_aheadJobs == 0) ? 0.0 : Math.Max(val1: 0.0, val2: (m_ahead - charge.Queued)));
            }
        }
    }
    /// <summary>Replaces what a charged job debited with its measured GPU time, held to what the job could have run
    /// (<see cref="MeasuredWithin"/>), and counts a measurement that was not one. It gives back at most what the charge
    /// debited. An owed job's time is counted apart and settles the owed credit, never the GPU credit.</summary>
    /// <param name="charge">The job's charge (<see cref="ChargeGpu"/>'s answer), whose debit the measurement
    /// replaces.</param>
    /// <param name="estimate">The seconds the job was estimated to take, which a measurement no job could have made
    /// falls back to.</param>
    /// <param name="measured">The seconds its timestamps read.</param>
    /// <param name="inFlight">The wall time, in seconds, between the job's submission and its answer.</param>
    /// <returns>The seconds the job is charged in the estimate's place.</returns>
    public double SettleGpu(in SdfGpuWorkCharge charge, double estimate, double measured, double inFlight) =>
        SettleGpuTimestamp(in charge, estimate, measured, inFlight, out _);

    internal double SettleGpuTimestamp(in SdfGpuWorkCharge charge, double estimate, double measured, double inFlight, out bool clamped) {
        var seconds = MeasuredWithin(clamped: out clamped, estimate: estimate, inFlight: inFlight, measured: measured);

        lock (m_gate) {
            if (clamped) { m_clamped++; }
            if (charge.Turn is { } turn) {
                if (charge.Owed) { turn.MinimumVirtual += seconds - charge.Queued; }
                else { turn.Virtual += (seconds - charge.Queued) / charge.Weight; }
                turn.Charged += (seconds - charge.Queued);
            }
            if (charge.Owed) {
                m_owedSeconds += seconds;
                _ = ChargeOwed(seconds: (seconds - charge.Debited));
            } else {
                _ = Charge(seconds: (seconds - charge.Debited));
            }
        }

        return seconds;
    }
    /// <summary>Takes a background job's span on the queue's timestamp clock, which frames are judged against
    /// (<see cref="FramesMissedBehind"/>). The budget keeps the latest <see cref="KeptSpans"/>.</summary>
    /// <param name="startSeconds">When the job began, in seconds on the queue's clock.</param>
    /// <param name="endSeconds">When it ended, on the same clock; a span that does not end after it begins is
    /// ignored.</param>
    public void Ran(double startSeconds, double endSeconds) {
        if (!(endSeconds > startSeconds) || !double.IsFinite(d: startSeconds) || !double.IsFinite(d: endSeconds)) { return; }
        lock (m_gate) { Keep(end: endSeconds, own: false, start: startSeconds); }
    }
    /// <summary>Takes a residency's frame upload as its timestamps measured it: the frame's own work, whose GPU time the
    /// next reading adds to the render graph's (<see cref="Observe"/>), and whose span on the queue's clock bridges the
    /// background work that ran ahead of a frame without counting as its wait (<see cref="FramesMissedBehind"/>).</summary>
    /// <param name="startSeconds">When the upload began, in seconds on the queue's clock.</param>
    /// <param name="endSeconds">When it ended, on the same clock; a span that does not end after it begins is
    /// ignored.</param>
    public void Uploaded(double startSeconds, double endSeconds) {
        if (!(endSeconds > startSeconds) || !double.IsFinite(d: startSeconds) || !double.IsFinite(d: endSeconds)) { return; }
        lock (m_gate) {
            m_uploadPending += (endSeconds - startSeconds);
            Keep(end: endSeconds, own: true, start: startSeconds);
        }
    }
    // Keeps a span in the ring, under the gate.
    private void Keep(double start, double end, bool own) {
        m_spans[m_spanNext] = (start, end, own);
        m_spanNext = ((m_spanNext + 1) % KeptSpans);
        m_spanCount = Math.Min(val1: KeptSpans, val2: (m_spanCount + 1));
    }
    /// <summary>Charges the host payload bytes a taken job stages.</summary>
    /// <param name="bytes">The bytes.</param>
    public void ChargeUpload(long bytes) {
        lock (m_gate) {
            m_uploadCredit -= bytes;
            m_uploaded += bytes;
        }
    }
    /// <summary>Describes the budget: the live share against its cap, one frame's allowance, the period and the frame's own
    /// GPU time it read (or why it read none) with the part of it the uploads took, the frames' mean interval, the owed allowance, its ceiling, the clock share
    /// the ceiling scaled the frames by, its falls and the missed refreshes the readings saw, and the owed jobs
    /// charged with their measured GPU time, the steps that lowered and raised the share, the credit it holds, what it
    /// granted and what its services charged since it was made (their ratio is how much of the allowance the work used),
    /// how often one found it empty, the measurements no job could have made and the charges dropped at the debt's
    /// floor; then the work queued ahead of the next frame and the charged jobs in flight (a held frame's own work is
    /// charged nothing, so a service's slots can hold more), and the holds begun while the frame was over its period with
    /// the one standing now (<see cref="Hold"/>), and the frames judged against the background jobs' spans:
    /// those behind background work, those it may have cost (<see cref="FramesMissedBehind"/>), and the background
    /// GPU time ahead of the frames behind it, in all and at most; then each service's turn: its weight, the GPU time its
    /// jobs were charged and the takes its turn held back.</summary>
    /// <returns>One space-led field.</returns>
    public string Describe() {
        var now = m_time.GetTimestamp();

        lock (m_gate) {
            var turns = new System.Text.StringBuilder();
            // The hold as it stands now: one its holder stopped asking for lapses here as it does for a take.
            var holder = HolderAt(now: now);

            foreach (var turn in m_turns) {
                _ = turns.Append(provider: CultureInfo.InvariantCulture, handler: $"{((turns.Length == 0) ? string.Empty : ",")}{turn.Name}:{turn.Weight:0.000}/{(turn.Charged * 1000.0):0}ms/{turn.Holds}");
            }
            return string.Create(provider: CultureInfo.InvariantCulture, handler: $" work-turns=[{turns}] work-budget=[gpu-share:{m_share:0.000},share-cap:{SdfGpuWork.GpuShare:0.00},frame-allowance:{(m_share * m_period * 1000.0):0.00}ms,period:{(m_period * 1000.0):0.00}ms,frame-gpu:{(m_frameSeconds * 1000.0):0.00}ms,frame-upload:{(m_uploadSeconds * 1000.0):0.00}ms,over-period:{(m_over ? "yes" : "no")},interval:{(m_interval * 1000.0):0.00}ms,owed-allowance:{(m_owedFrame * 1000.0):0.00}ms,owed-ceiling:{(m_owedCeiling * 1000.0):0.00}ms,clock-share:{m_clockShare:0.00},owed-falls:{m_owedFalls},missed-refreshes:{m_missedRefreshes},owed-jobs:{m_owedJobs},owed-gpu:{(m_owedSeconds * 1000.0):0}ms,owed-credit:{(m_owedCredit * 1000.0):0.00}ms,follows:{m_follows},falls:{m_falls},rises:{m_rises},gpu-credit:{(m_credit * 1000.0):0.00}ms,gpu-granted:{(m_granted * 1000.0):0}ms,gpu-charged:{(m_charged * 1000.0):0}ms,upload-rate:{SdfGpuWork.UploadBytesPerSecond:0}B/s,upload-credit:{m_uploadCredit:0}B,uploaded:{m_uploaded:0}B,wants:{m_wants},clamped:{m_clamped},floored:{m_floored},queued:{m_aheadJobs}/{(m_ahead * 1000.0):0.00}ms,charged-in-flight:{m_queuedJobs}/{(m_queued * 1000.0):0.00}ms,holds:{m_holds},holding:{(holder?.Name ?? "none")}/{(m_heldSeconds * 1000.0):0.00}ms] frames-behind=[judged:{m_framesJudged},behind:{m_framesBehind},missed:{m_framesMissed},behind-gpu:{(m_behindSeconds * 1000.0):0.0}ms,most-behind:{(m_mostBehindSeconds * 1000.0):0.00}ms]");
        }
    }

    // Judges one frame against the background jobs' spans, under the gate. The background work behind which it ran is
    // the run of spans ending at its first submission with no idle gap past QueueGapSeconds (uploads, the frame's own,
    // extend the run but are never counted), and every background span between its first submission's start and its
    // last's end; their union's length is the wait charged to it. The frame is behind when that wait is positive, and may
    // have been missed for it when the wait and its own GPU time exceed its period.
    private void Judge(PendingFrame frame) {
        Span<(double Start, double End)> spans = stackalloc (double Start, double End)[KeptSpans];
        var count = 0;
        var from = frame.Start;

        // The run ahead: each pass takes the run's start back past every span that reaches it.
        for (var extended = true; extended;) {
            extended = false;
            for (var index = 0; (index < m_spanCount); index++) {
                var (start, end, _) = m_spans[index];

                if ((start < from) && (end >= (from - QueueGapSeconds))) {
                    from = start;
                    extended = true;
                }
            }
        }
        for (var index = 0; (index < m_spanCount); index++) {
            var (start, end, own) = m_spans[index];

            if (own) { continue; }

            var clippedStart = Math.Max(val1: start, val2: from);
            var clippedEnd = Math.Min(val1: end, val2: frame.End);

            if (clippedEnd > clippedStart) { spans[count++] = (clippedStart, clippedEnd); }
        }
        spans[..count].Sort(comparison: static (a, b) => a.Start.CompareTo(value: b.Start));

        var wait = 0.0;
        var reach = double.NegativeInfinity;

        foreach (var (start, end) in spans[..count]) {
            var begin = Math.Max(val1: start, val2: reach);

            if (end > begin) { wait += (end - begin); }
            reach = Math.Max(val1: reach, val2: end);
        }
        m_framesJudged++;
        if (!(wait > 0.0)) { return; }
        m_framesBehind++;
        m_behindSeconds += wait;
        m_mostBehindSeconds = Math.Max(val1: m_mostBehindSeconds, val2: wait);
        if ((wait + frame.Own) > frame.Period) { m_framesMissed++; }
    }

    // The one write that moves the GPU credit by a charge: under the gate. A charge that is not a number changes
    // nothing, and the debt stops at its floor. Answers the seconds the credit actually fell by (negative for a refund).
    private double Charge(double seconds) {
        var debited = Debit(credit: ref m_credit, floored: out var floored, seconds: seconds);

        if (floored) { m_floored++; }
        m_charged += debited;
        return debited;
    }
    // The one write that moves the owed credit by a charge, under the gate, as Charge moves the GPU credit.
    private double ChargeOwed(double seconds) => Debit(credit: ref m_owedCredit, floored: out _, seconds: seconds);
    // Debits a credit by a charge, under the gate: a charge that is not a number changes nothing, and the debt stops at
    // MostDebtSeconds (`floored` for either). Answers the seconds the credit actually fell by (negative for a refund).
    private static double Debit(ref double credit, double seconds, out bool floored) {
        floored = double.IsNaN(d: seconds);
        if (floored) { return 0.0; }

        var before = credit;

        credit -= seconds;
        if (credit < -MostDebtSeconds) {
            credit = Math.Min(val1: before, val2: -MostDebtSeconds);
            floored = true;
        }
        return (before - credit);
    }

    // A frame's reading awaiting judgement: its span on the queue's clock, its own GPU time and period, all in seconds,
    // and the reading it was taken at.
    private readonly record struct PendingFrame(double Start, double End, double Own, double Period, long Reading);
}
/// <summary>One job's charge to a <see cref="SdfGpuWorkBudget"/> (<see cref="SdfGpuWorkBudget.ChargeGpu"/>): what it
/// debited from the GPU credit, which its settlement replaces, and the priced length it entered the queue ahead of the
/// next frame with, which its leaving (<see cref="SdfGpuWorkBudget.Leave"/>) takes out.</summary>
/// <param name="Debited">The seconds the charge debited.</param>
/// <param name="Queued">The seconds the job entered the queue with: its estimate, or zero for one that is not a positive
/// number.</param>
public readonly record struct SdfGpuWorkCharge(double Debited, double Queued) {
    // Only a charge the budget made has a job in the queue: the default charge (a slot with no charged job) has not.
    internal bool Entered { get; } = true;
    // Whether the job is work the frame owes, whose time the owed credit carries in the GPU credit's place
    // (SdfGpuWorkBudget.ChargeGpu).
    internal bool Owed { get; init; }
    // The budget's frame epoch when the job entered (SdfGpuWorkBudget.FramePassed): its leaving takes it out of the work
    // queued ahead of the next frame only while that epoch stands.
    internal long Epoch { get; init; }
    // The turn the job moved and the weight it moved it at, which its settlement moves it at again.
    internal SdfGpuWorkTurn? Turn { get; init; }
    internal double Weight { get; init; } = 1.0;
}
/// <summary>A service's turn on a <see cref="SdfGpuWorkBudget"/> (<see cref="SdfGpuWorkBudget.Join"/>): its weight, its
/// residency's share of the display's pixels, and the virtual time its charged jobs moved, by which the budget orders the
/// services' takes (<see cref="SdfGpuWorkBudget.Takes"/>). Its state is read and written only under the budget's
/// gate.</summary>
public sealed class SdfGpuWorkTurn {
    internal SdfGpuWorkTurn(string name) { Name = name; }

    /// <summary>Gets the name of the service that holds the turn.</summary>
    public string Name { get; }
    // The weight (SdfGpuWorkBudget.Weigh), the GPU seconds charged over the weight, the seconds charged, when the turn
    // last took work (a timestamp of the budget's clock, zero once it found nothing to take) and the takes it was held back from.
    internal double Weight { get; set; } = 1.0;
    internal double Virtual { get; set; }
    internal double MinimumVirtual { get; set; }
    internal long MinimumAt { get; set; }
    internal double Charged { get; set; }
    internal long ActiveAt { get; set; }
    internal long Holds { get; set; }
}
