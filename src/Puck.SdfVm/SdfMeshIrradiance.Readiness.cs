using System.Globalization;
using Puck.Abstractions;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SdfVm;

// The volume's one readiness verdict, read live rather than taken at a listing.
//
// The relight's half: every probe a reader can read that owes a relight has a deadline, the time its light leaves its
// level's age bound (SdfMeshProbeRelight.AgeBoundOf of the budget's age): its staleness, from the capture after the one it
// was relit under, plus the bound. A listing records each entry's deadline; the debt's deadline (m_debtDeadline) is the
// earliest among the entries not yet landed (a suffix minimum over each segment of the list, read at the worker's cursors,
// and the batches waiting on the device), the probes the listing deferred by phase, and, for a capture newer than the
// listing, that capture's time plus the finest measured bound. The verdict turns at that deadline, and moves as soon as
// the probe holding it lands.
//
// A listing whose traces were accepted certifies the geometry events it listed under through the accepted trace
// generation. The events stay owed until that generation is shown and the refill finishes. The age is the oldest
// unpaid event, including when later events keep producing work.
//
// Invariant: readiness never pays accepted rows ahead of their publication. AcceptRows records their deadlines,
// ShowGeneration retires them, and ReadinessOf reads both the scheduler and the publication under the volume gate.
public sealed partial class SdfMeshIrradiance {
    // The most geometry events the list holds; past it the two oldest merge, keeping the older time under the later
    // serial, so the debt never reads younger than it is and the merged event is paid only with the later one.
    private const int GeometryEvents = 64;
    // The geometry events not yet paid, oldest first, and the serial the latest took. Under the gate. It holds its most
    // from the start, so recording an event allocates nothing.
    private readonly List<(int Serial, long At, long Through)> m_geometryDebt = new(capacity: (GeometryEvents + 1));
    private int m_geometryEvent;
    private long m_layoutGeneration;
    private long m_traceGeneration;
    private readonly Queue<(long Generation, long Deadline, float AgeTarget)> m_publishingDebt = new(capacity: SdfMeshProbeGpuWork.Stages);

    // The debt's deadline as a timestamp of Time (long.MaxValue for none), and the lighting version and capture of the list
    // it was read from. The worker's to write; read under the gate.
    private long m_debtDeadline = long.MaxValue;
    private int m_debtLighting;
    private float m_debtAgeTarget;
    private int m_debtPublication;
    // Whether the worker has listed under the current motion at all (a relight cycle stands to be judged).
    private bool m_debtListed;
    // The listing's suffix minima of its entries' deadlines, each segment (traces, relights) apart, the earliest
    // deadline of a probe it deferred by phase, and the earliest deadline of a row it listed that was not accepted
    // (Refused), which the worker's cursors have passed and the next listing lists again; the worker's alone.
    private long[] m_listDeadlines = [];
    private long m_listDeferredDeadline = long.MaxValue;
    private long m_listRefusedDeadline = long.MaxValue;
    // Whether the latest staged frame found the relight behind, for the behind count and line.
    private bool m_reportedBehind;
    private long m_behindAt;
    // The least wall time between two behind lines.
    private static readonly TimeSpan BehindInterval = TimeSpan.FromSeconds(value: 10d);

    /// <summary>Gets the volume's readiness: lit for the edit clock, settled for a reading, and whether owed work stands past
    /// its bound. One verdict, read live. Safe to read from any thread.</summary>
    public SdfLightingReadiness Readiness {
        get {
            lock (m_gate) { return ReadinessOf(); }
        }
    }

    // The deadline of a probe a reader can read that owes a relight (DeadlineOf), or long.MaxValue for one that owes none
    // or a budget with no age target.
    private long DeadlineOf(bool present, bool changed, int lighting, int level, in Snapshot snapshot) {
        if (!present || !changed || !(snapshot.AgeTarget > 0f)) { return long.MaxValue; }

        return StaleSince(lighting: lighting, snapshot: in snapshot).AddSaturating(right: TicksOf(seconds: SdfMeshProbeRelight.AgeBoundOf(level: level, target: snapshot.AgeTarget)));
    }
    private long TicksOf(double seconds) => (long)Math.Min(val1: (seconds * Time.TimestampFrequency), val2: (long.MaxValue / 2));

    // Records that a listing deferred a readable probe owing a relight by phase: its deadline still holds the verdict.
    private void NoteDeferred(long deadline) {
        if (deadline < m_listDeferredDeadline) { m_listDeferredDeadline = deadline; }
    }
    // Starts a listing's record of deadlines: the listing lists every row an earlier one left refused.
    private void BeginDebt() {
        m_listDeferredDeadline = long.MaxValue;
        m_listRefusedDeadline = long.MaxValue;
    }
    // Takes a listing's deadlines once it is ordered and cut into its trace and relight segments.
    private void ListDebt(List<Candidate> candidates, int traces, in Snapshot snapshot) {
        if (m_listDeadlines.Length < candidates.Count) { m_listDeadlines = new long[ArrayCapacity.Grown(current: m_listDeadlines.Length, required: candidates.Count)]; }

        var earliest = long.MaxValue;

        for (var index = (candidates.Count - 1); (index >= 0); index--) {
            if (index == (traces - 1)) { earliest = long.MaxValue; }
            earliest = Math.Min(val1: earliest, val2: candidates[index].Deadline);
            m_listDeadlines[index] = earliest;
        }
        // The listed lighting and its deadline are published together, under the gate the verdict reads them under, so no
        // reader pairs the new lighting with the old deadline.
        lock (m_gate) {
            NameDebtListing(in snapshot);
            PublishDebt();
        }
    }
    // Publishes the debt's deadline from where the worker stands: its cursors over its listing (m_candidates), the batches
    // waiting on the device, the deferred probes and the rows the listing's batches did not land. Acceptance transfers
    // the debt of accepted rows to their publication, which ShowGeneration pays independently of this worker.
    private void PublishDebt() {
        var deadline = Math.Min(val1: m_listDeferredDeadline, val2: m_listRefusedDeadline);

        if (m_listed) {
            if (m_listTraceCursor < m_listTraces) { deadline = Math.Min(val1: deadline, val2: m_listDeadlines[m_listTraceCursor]); }
            if (m_listRelightCursor < m_candidates.Count) { deadline = Math.Min(val1: deadline, val2: m_listDeadlines[m_listRelightCursor]); }
        }
        foreach (var batch in m_ahead) { deadline = Math.Min(val1: deadline, val2: batch.Deadline); }
        Volatile.Write(location: ref m_debtDeadline, value: deadline);
    }
    // Clears the debt: a drain or a finished list leaves every readable probe current but the deferred ones and the rows
    // it did not land.
    private void ClearDebt(in Snapshot snapshot) {
        lock (m_gate) {
            NameDebtListing(in snapshot);
            Volatile.Write(ref m_debtDeadline, Math.Min(m_listDeferredDeadline, m_listRefusedDeadline));
        }
    }
    private void NameDebtListing(in Snapshot snapshot) {
        m_debtListed = true;
        m_debtLighting = snapshot.Lighting.Version;
        m_debtAgeTarget = snapshot.AgeTarget;
        m_debtPublication = snapshot.Publication;
    }
    private bool HasDebtListing => m_debtListed && m_debtAgeTarget == m_budget.Age && m_debtPublication == m_publication;
    // The earliest deadline the relight owes: the debt's, or a capture newer than the listing's, from its time plus the
    // finest measured level's bound. Under the gate.
    private long RelightDeadline() {
        if (!Bounded) { return long.MaxValue; }
        var deadline = HasDebtListing ? Volatile.Read(ref m_debtDeadline) : long.MaxValue;
        foreach (var step in m_publishingDebt) {
            if (step.AgeTarget == m_budget.Age) { deadline = Math.Min(deadline, step.Deadline); }
        }
        if (HasDebtListing && (m_lighting is { } lighting) && (lighting.Version > m_debtLighting) && (m_layout.Levels is not null)) {
            var since = StaleSince(lighting: m_debtLighting, versionBase: m_versionBase, versionTimes: m_versionTimes);

            deadline = Math.Min(val1: deadline, val2: since.AddSaturating(right: TicksOf(seconds: SdfMeshProbeRelight.AgeBoundOf(level: m_layout.Finest, target: m_budget.Age))));
        }
        return deadline;
    }
    // Whether the relight owes a probe at or past its deadline: the one test the lit verdict, the pending term and the
    // behind report read. Under the gate.
    private static bool IsDue(long deadline, long now) => deadline != long.MaxValue && now >= deadline;

    // Host writes and device publication completions move the same shown generation. A later generation proves the
    // earlier writes ran too, even when the completion callbacks are delivered out of order.
    private void ShowGeneration(long generation) {
        m_shown = Math.Max(m_shown, generation);
        while (m_publishingDebt.TryPeek(out var step) && step.Generation <= m_shown) { _ = m_publishingDebt.Dequeue(); }
        SettleGeometryPayments();
    }

    // Records a geometry event, which owes the trace and refill it causes until a listing pays it. Under the gate.
    private void NoteGeometryEvent() {
        m_geometryEvent++;
        m_geometryDebt.Add(item: (m_geometryEvent, Time.GetTimestamp(), long.MaxValue));
        if (m_geometryDebt.Count > GeometryEvents) {
            var later = m_geometryDebt[1];
            m_geometryDebt[1] = (later.Serial, m_geometryDebt[0].At, Math.Max(m_geometryDebt[0].Through, later.Through));
            m_geometryDebt.RemoveAt(index: 0);
        }
    }
    // Remembers the trace generation that certified each event, even while it or a refill still waits. Under the gate.
    private void PayGeometry(int serial) {
        for (var i = 0; i < m_geometryDebt.Count && m_geometryDebt[i].Serial <= serial; i++) {
            var (eventSerial, at, through) = m_geometryDebt[i];
            m_geometryDebt[i] = (eventSerial, at, Math.Min(through, m_traceGeneration));
        }
        SettleGeometryPayments();
    }
    private void SettleGeometryPayments() {
        if (m_refillOwed) { return; }

        var paid = 0;

        while (paid < m_geometryDebt.Count && m_geometryDebt[paid].Through <= m_shown) { paid++; }
        m_geometryDebt.RemoveRange(index: 0, count: paid);
    }
    private void ForgetPublicationDebt() {
        m_publishingDebt.Clear();
        m_traceGeneration = 0;
        for (var i = 0; i < m_geometryDebt.Count; i++) {
            var (serial, at, _) = m_geometryDebt[i];
            m_geometryDebt[i] = (serial, at, long.MaxValue);
        }
    }
    // Whether the geometry work owed is older than the finest level's age bound: the oldest unpaid event is. Under the gate.
    private bool GeometryBehind =>
        (Bounded && GeometrySettling && (m_geometryDebt.Count > 0) &&
            (Time.GetElapsedTime(startingTimestamp: m_geometryDebt[0].At).TotalSeconds > SdfMeshProbeRelight.AgeBoundOf(level: m_layout.Finest, target: m_budget.Age)));
    // A staged frame's settling of the geometry: one that finds it settled pays every event. Under the gate.
    private void SettleGeometry() {
        if (!GeometrySettling) { m_geometryDebt.Clear(); }
    }

    // The one verdict: lit (AtRestUnder), what keeps it from settled, and whether that is owed work past its bound.
    // Under the gate.
    private SdfLightingReadiness ReadinessOf() {
        var movingWindows = MovingWindows;
        var movingLighting = MovingLighting;
        var moving = (movingLighting || movingWindows);
        var names = new List<string>();
        // One read of the terms and of the deadline: a task that completes, or a deadline that passes, between two reads
        // would give a verdict whose lit and pending disagree.
        var terms = SettlingTerms(names: names, verdict: true);
        var deadline = RelightDeadline();
        var relightBehind = IsDue(deadline, Time.GetTimestamp());
        var lit = AtRestUnder(movingLighting: movingLighting, movingWindows: movingWindows, terms: terms, relightBehind: relightBehind);
        var behind = false;

        if (terms != SdfMeshSettling.None) {
            if (lit) { return Result(pending: null); }
            // With no bound (Bounded), owed work under motion is neither within nor past one: the terms name it, as work
            // still settling.
            if (moving && Bounded && !RecoveringFromFault) {
                var geometry = new List<string>();
                var settling = GeometryTerms(names: geometry);

                if (settling && movingWindows && GeometryBehind) {
                    behind = true;
                    names.Add(item: $"moving-geometry-behind:{string.Join(separator: '+', values: geometry)}");
                } else if (settling && (!movingWindows || (m_worker is { IsFaulted: true }))) {
                    names.Add(item: $"moving-geometry-settling:{string.Join(separator: '+', values: geometry)}");
                } else {
                    behind = relightBehind;
                    names.Add(item: (behind ? "moving-relight-behind" : "moving-no-relight-cycle"));
                }
            }
        } else if (!moving && m_filling && (m_worker is { IsCompleted: false })) {
            names.Add(item: "history-fill");
        } else if (!moving && m_historyOwed) {
            names.Add(item: "history-fill-owed");
        } else if (relightBehind) {
            // A readable probe's deadline has passed with no term holding: a probe the listing deferred by phase, whose wake
            // only a later staging turns into work. The deadline holds the verdict, lit included (AtRestUnder), not the
            // empty terms.
            behind = moving;
            names.Add(item: "relight-due");
        } else if (moving && !Bounded) {
            names.Add(item: "moving-unbounded");
        }
        return Result(pending: names.Count > 0 ? string.Join(',', names) : null);

        SdfLightingReadiness Result(string? pending) => new(Ticket: new(m_layoutGeneration, m_era), Lit: lit, Behind: behind,
            Pending: pending, OldestReadableDebtDeadline: deadline == long.MaxValue ? null : deadline, CameraRevision: m_demand.CameraRevision);
    }
    // Counts and reports the relight falling behind, once a staged frame: a count each time it falls behind, and a line at
    // most once a BehindInterval. Under the gate.
    private void ReportBehind() {
        var now = Time.GetTimestamp();
        var deadline = RelightDeadline();
        var behind = (MovingLighting || MovingWindows) && IsDue(deadline, now);

        if (behind && !m_reportedBehind) { Counters.Count(kind: Behind); }
        m_reportedBehind = behind;
        if (!behind) { return; }

        if ((m_behindAt != 0L) && (Time.GetElapsedTime(endingTimestamp: now, startingTimestamp: m_behindAt) < BehindInterval)) { return; }
        m_behindAt = now;
        EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture,
            handler: $"[sdf.mesh-gi] behind overdue={Time.GetElapsedTime(startingTimestamp: deadline, endingTimestamp: now).TotalSeconds:0.##}s finest-bound={SdfMeshProbeRelight.AgeBoundOf(level: m_layout.Finest, target: m_budget.Age):0.##} budget-relight-per-frame={m_budget.RelightPerFrame}"));
    }
    // The debt's deadline as Describe prints it: seconds until the earliest owed relight leaves its bound, negative past
    // it, or none.
    private string DescribeDebt() {
        var deadline = RelightDeadline();
        var due = deadline == long.MaxValue ? "none" : Time.GetElapsedTime(Time.GetTimestamp(), deadline).TotalSeconds.ToString("0.##", CultureInfo.InvariantCulture) + "s";
        return $"debt-due={due} geometry-events-owed={m_geometryDebt.Count}";
    }
}
