using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Hosting;
using Puck.Hosting.Jobs;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// The demand watch: which groups' demanded tiers a frame must measure again. A group's demanded tier is a function of
// its demand pixel (MeasurePixel) under the bias, and the pixel moves only when a demand point moves or changes, or the
// group's box moves. So a frame measures:
//   - the groups set into a place since the last frame (GroupList.TakeFresh), which the watch has never measured;
//   - the groups whose box moved: a dynamic group whose slot's transform moved, and a group one of whose copies moved
//     (a fixed copy through the copy journal, a moving one through its root slot in the moved transforms, since its pose
//     moves no revision), each found through the list's owner index (GroupList.FirstOf). A moved slot's group is
//     measured only when its world box moved, with the clocks since its measure, by as much as its bands leave (Moved);
//   - the groups a clock made due. SdfMeshDemand keeps two clocks no observation turns back, the points' travel and
//     scale, which bound how far any pixel moves. A measure leaves its group due on each at half its tier band's slack
//     (DemandWatch.Dues);
//   - the groups a frustum could have turned to hold or let go. Each group measures its closest frustum plane and
//     farthest reach. The sum of each frame's largest camera shift and turn bounds every camera's movement since
//     that measurement. The same bound covers a moving group's box. This uses fixed storage per group.
//   - the groups a new or removed demand point could reach, from the bounded history of changes;
//   - and every group once, spread over SdfMeshTier.MeasureFrames frames, only when the points' changes overflowed their
//     list, before the first observation, or when an adopted program's solid cores moved (SdfMeshDemand.Hide), which a
//     box's read against every point takes. A change of the bias recomputes every band from the pixels it holds, a lost
//     transform window reads every dynamic group's drift, and a lost copy window or a new copy layout measures the
//     shared geometries; none measures the rest.
// Invariant: a listed group's DemandPixel names the tier it stands at under the bias as of the frame's demand, except
// for a group a reset sweep has not reached yet, which is at most SdfMeshTier.MeasureFrames frames behind. Enforced by
// these routes being the only ones that can move a pixel: the clocks and changes are SdfMeshDemand's, the box routes
// read the frame's own journals, and every group enters the list through GroupList.Set. A change to what a pixel reads
// (a new input to MeasurePixel) must add its route here, or a group keeps a stale tier. The demanded tier also reads the
// group's finest at its slot's scale rungs (FinestTierNow); a moved slot whose scale crossed a whole rung is measured
// (Moved) and read by the next decision (KeepReading), whatever its pixel did.
//
// The tier decisions read only the groups whose demanded tier a measure moved or the list set since they last stood
// (the attention list, Attend): a group whose demanded tier is the one it draws, with no first detail owed and no
// replacement in flight, has nothing a decision can do until its demanded or its drawn tier moves, and both pass
// through a measure, a rebias or a Set. The decision that would settle the detail measures every group off the list
// afresh first (AuditUnattended), so a route this header lacks shows as a named miss and holds the settle, rather than
// settling over a group drawn coarser than its demand.
public sealed partial class SdfMeshPathBake {
    // The clocks a group falls due by, in SdfMeshDemand's order: Travel, Scale.
    private const int DemandClocks = 2;

    // What a group's latest measure stood on: the prepared frame it was taken at (zero for never), each clock as it read
    // then, the pixel its bounds are taken about and the band that pixel leaves, in the group's own units, and the units
    // it was read in (the fewest of a shared geometry's copies), the one world box it read (none for copies), the band's
    // top and how its boxes stood toward the points that could move its pixel past it (SdfMeshDemand.Bounds; the
    // frustums' part is the group's frustum watch), and the clock reading each clock makes it due at, with the epoch of
    // the queue that holds that due. The pixel
    // is the group's own (DemandPixel) where any point demands it; where none does, it is the least pixel a frustum-bound
    // point's distance puts it at, and its band the way down to the pixel that would move its tier
    // (SdfMeshTier.CoarsestEdge): only such a point turning to hold it could.
    private struct DemandWatch {
        public long Stamp;
        public DemandReadings At;
        public float Pixel;
        public float Slack;
        public float Units;
        public bool Boxed;
        public Vector3 Center;
        public Vector3 Half;
        public float Top;
        public float Focal;
        public float Clearance;
        public float PlaneSlack;
        public long DeferredAt;
        public DemandReadings Dues;
        public DemandEpochs Epochs;

        public readonly bool Measured => (Stamp != 0L);
    }
    [InlineArray(DemandClocks)]
    private struct DemandReadings { private double m_element; }
    [InlineArray(DemandClocks)]
    private struct DemandEpochs { private long m_element; }

    // The groups due on each clock, each at the reading it falls due at; an entry whose group was measured since (its
    // due moved) or left the list is passed over. Each clearing starts an epoch of that queue, and a group's due counts as
    // queued only when it was queued in the current one.
    private readonly PriorityQueue<Group, double>[] m_demandDue = [new(), new()];
    private readonly long[] m_demandEpochs = new long[DemandClocks];
    // The bias the watch measured under.
    private int m_demandBias = -1;
    // Whether a copy index rebuilt whole asks every shared geometry to be measured again (IndexCopiesWhole), and the keys
    // whose copies a narrow change moved (TouchCopyKey), whose groups are measured where their copies now stand. Written
    // under the gate on the frame's thread before the measure is posted, read and emptied by the measure.
    private bool m_demandCopyLayout;
    private readonly HashSet<(bool Dynamic, int Key)> m_demandCopyKeys = [];
    // How many groups the reset sweep still owes, where it stands, and the prepared frame the latest reset began at,
    // since which a group another route measured needs no measure from the sweep.
    private int m_demandSweepLeft;
    private GroupSweep m_demandSweep;
    private long m_demandResetAt;
    // The moved transforms the frame last copied in (CopyFrameInputs), the slots they named, and whether those are every
    // slot because the journal could not prove the window.
    private readonly GpuRowCursor m_demandSlotCursor = new();
    private readonly GpuUploadRuns m_demandSlots = new(GpuRegion.MaxCopyRuns);
    private bool m_demandSlotsWhole;
    // What the measure and the bake's other demand reads take of the frame, in storage of the bake's own, since the
    // source rewrites the frame's at its next capture while the measure may still run: every dynamic slot's transform,
    // each copy's root matrix and frame slot (beside its layout, m_copyLayout), and the copy each root slot holds.
    private DynamicTransform[] m_slotPoses = [];
    private CopyPose[] m_copyPoses = [];
    // The copy whose root slot each table slot is, plus one (zero for none), by slot: the inverse of m_copyPoses'
    // FrameSlot, which a moved slot finds its copy through. The composition seats roots in chunks the seat space places
    // anywhere (SdfCompositionFrameSource.RootOf), so no arithmetic on slots names a copy.
    //
    // Invariant: an entry is set exactly while the copy it names holds that slot in m_copyPoses. Enforced by SetCopyPose,
    // the one writer of both, which every pose copy goes through, and by DropCopyPoses for the copies past a smaller count.
    // Complete because a copy's root slot changes only where the copy journal names the copy (ReadCopy owes a copy whose
    // FrameSlot is not its root), so every copy whose slot moved is copied again before a moved slot is looked up.
    private int[] m_copyAtSlot = [];

    private readonly record struct CopyPose(Matrix4x4 Matrix, int FrameSlot);

    // The measure's offload, which runs one measure beside the rest of the frame on a worker of the bake's pool, at the
    // frame's class (DemandMeasure.Post), whether a measure is posted and not yet joined, and the gate both of those move
    // under, which any thread may take to join.
    //
    // Invariant: while a measure is posted, nothing but the measure reads or writes the demand watch's state (the groups'
    // DemandPixel, Watch and demand marks, the attention list and the queues, and the
    // priority share's sweep and hole counts, Prioritize) or changes what it reads (the group list, the copy index, the
    // frame inputs copied above, the demand points). Enforced by the doors that change them: PrepareFrame joins the
    // measure or stands without changing anything (StandsWhileMeasuring), the demand points' own doors join it or hold
    // their observation until it is collected (SdfMeshDemand.BeforeChange, MayChange), and the reports that read the
    // watch and Retire join it; the group list throws on a change while frozen (GroupList.Frozen), and DemandPixel throws
    // when read or written off the measure while one is posted (ThrowIfMeasuring). The measure takes no gate, so the
    // frame's later entries (Pending, the take, ServeAhead, the dress) never wait on it, and neither does a frame prepared
    // or observed while it runs. Workers write none of the watch's state; the one group flag they move that the measure reads, Retired, only ever turns on, and a
    // measure that reads it late measures a retired group, which the next decision drops.
    private readonly DemandMeasure m_measure;

    /// <summary>Initializes a bake and its demand measure.</summary>
    public SdfMeshPathBake() => m_measure = new(owner: this, bind: BindDemandMeasure, freeze: frozen => m_groups.Frozen = frozen);

    private void BindDemandMeasure(DemandMeasure measure) {
        if (Demand.BeforeChange is null) {
            Demand.BeforeChange = measure.JoinMeasure;
            Demand.MayChange = measure.MeasureCollected;
        } else if (!ReferenceEquals(objA: Demand.BeforeChange.Target, objB: measure)) {
            throw new InvalidOperationException(message: "Another bake measures by these demand points.");
        }
    }

    [Puck.Abstractions.CodeIdentityBoundary]
    private sealed class DemandMeasure(SdfMeshPathBake owner, Action<DemandMeasure> bind, Action<bool> freeze) : Puck.Abstractions.Jobs.IJobPartitions {
        private readonly Lock m_gate = new();
        // The pool the posted measure runs on, and its offload: a fork of one partition at the frame's class, which a
        // worker takes before any background unit and the join takes itself when no worker has (JobPool.Open).
        private JobPool? m_pool;
        private JobPool.ForkOperation m_fork;
        private bool m_posted;
        private bool m_retired;
        [ThreadStatic] private static bool ThreadMeasuring;

        public void Run(int partition) {
            ThreadMeasuring = true;
            try {
                owner.MeasureDemands();
            } finally { ThreadMeasuring = false; }
        }

        // Whether a measure is posted and not yet run, waiting for nothing: a thread joining the measure holds the gate
        // until it has run (JoinMeasure), so a gate held elsewhere answers that the measure is not collected yet rather
        // than waiting out another thread's join.
        public bool Running {
            get {
                if (!m_gate.TryEnter()) { return true; }
                try {
                    return m_posted && !m_pool!.HasRun(fork: in m_fork);
                } finally {
                    m_gate.Exit();
                }
            }
        }

        // Hands the frame's demand measure to the bake's pool once the frame's tier decision has read the one before: an
        // offload at the frame's class, which runs while the frame is dressed, packed and recorded, and which the next
        // PrepareFrame joins. A serial pool, or one whose frame forks hold every slot, measures here. A retired bake
        // measures on the caller's thread. Under the gate, on the frame's thread.
        public void Post() {
            lock (m_gate) {
                if (m_posted) { throw new InvalidOperationException(message: "A demand measure is posted already; PrepareFrame joins it before posting the next."); }
                bind(this);
                if (m_retired) {
                    owner.MeasureDemands();
                    return;
                }
                m_pool = owner.Jobs;
                m_posted = true;
                freeze(true);
                try {
                    m_pool.Open(body: this, fork: ref m_fork, jobClass: JobClass.Frame, partitions: 1);
                } catch {
                    // A measure run here that threw is joined at once: the throw reaches the caller.
                    m_posted = false;
                    m_fork = default;
                    freeze(false);
                    throw;
                }
            }
        }
        // Joins the posted demand measure, if any, and takes it: what it read may change and what it wrote may be read
        // once this returns. A measure no worker has started runs here. Rethrows what the measure threw. Any thread.
        public void JoinMeasure() {
            lock (m_gate) {
                if (!m_posted) { return; }

                var pool = m_pool!;
                var waits = !pool.HasRun(fork: in m_fork);

                if (waits) { SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.DemandJoinWaits); }
                try {
                    // A wait on the frame thread is its own part of host.frames, apart from the capture it holds up.
                    using var work = (waits ? HostFrameWork.Measure(HostFrameWorkPart.DemandWait) : default);

                    // The measure reads the frozen groups, so the door returns only once it has finished.
                    pool.Join(fork: ref m_fork);
                } finally {
                    // A measure that threw is joined too: the throw reaches the caller.
                    m_posted = false;
                    m_fork = default;
                    freeze(false);
                }
            }
        }
        // Whether no measure is posted, collecting a posted one that has finished; false, waiting for nothing, while one still
        // runs, no worker has taken it, or another thread is joining it (holding the gate). Any thread.
        public bool MeasureCollected() {
            if (!m_gate.TryEnter()) { return false; }
            try {
                if (!m_posted) { return true; }
                if (!m_pool!.HasRun(fork: in m_fork)) { return false; }
            } finally {
                m_gate.Exit();
            }
            JoinMeasure();
            return true;
        }
        // Joins the measure for a bake retired: a frame prepared after measures on its own thread, under the measure gate
        // (Post), so the watch's native storage is freed under that gate too and a later measure takes it afresh.
        public void Retire() {
            JoinMeasure();
            lock (m_gate) {
                m_retired = true;
                m_pool = null;
                owner.m_readings.Free();
                owner.m_frustums.Clear();
                owner.m_spareWatches.Clear();
            }
        }
        // Throws when the demand watch's state is touched off the measure while a measure is posted (the invariant above).
        public void ThrowIfMeasuring() {
            if (owner.m_groups.Frozen && !ThreadMeasuring) { throw new InvalidOperationException(message: "The demand watch is read and written only by the posted measure until PrepareFrame joins it."); }
        }
    }

    // Copies what the demand reads of the frame into the bake's own (m_slotPoses, m_copyPoses), in proportion to what
    // moved: the slots the moved-transform journal names since the last prepared frame, and the copies the copy journal
    // names or whose root slot moved; every slot or copy when a journal cannot prove its window or the layout is new.
    // Under the gate, on the frame's thread, after the copy layout is compared (SameCopyLayout) and indexed.
    private void CopyFrameInputs(SdfFrame frame, bool reindexed) {
        var transforms = frame.DynamicTransforms;
        var slots = transforms.Count;
        var slotsWhole = m_demandSlotCursor.Collect(frame.MovedTransforms?.Changes, frame.MovedTransformsSerial, transforms, slots, 0, m_demandSlots);

        m_demandSlotCursor.Commit();
        m_demandSlotsWhole = slotsWhole;
        if (m_slotPoses.Length != slots) {
            m_slotPoses = ((slots == 0) ? [] : new DynamicTransform[slots]);
            slotsWhole = true;
        }
        if (slotsWhole) {
            CopySlots(start: 0, end: slots);
        } else {
            for (var run = 0; (run < m_demandSlots.Count); run++) {
                CopySlots(start: m_demandSlots.Start(index: run), end: Math.Min(val1: slots, val2: (m_demandSlots.Start(index: run) + m_demandSlots.Length(index: run))));
            }
        }

        var copies = frame.MeshInstances;
        var count = copies.Count;
        // The journal's rows are stable across a change of the count (SdfFrame.MeshCopyChanges): a position it names
        // nothing at keeps its pose, the positions the list grew into are named, and those past it are dropped.
        var copiesWhole = (reindexed || m_copiesWhole);

        if (copiesWhole) {
            // Every pose is written again, so the inverse starts empty and a held pose's slot unmaps nothing.
            Array.Clear(array: m_copyAtSlot);
            if (m_copyPoses.Length != count) { m_copyPoses = ((count == 0) ? [] : new CopyPose[count]); }
            CopyCopies(start: 0, end: count);
            return;
        }
        if (count < m_copyPoses.Length) { DropCopyPoses(count: count); }
        // The positions the list grew into hold no pose until the journal's runs, which name them, copy theirs; a default
        // pose names no slot of the inverse (SetCopyPose unmaps only a slot that names its copy).
        if (m_copyPoses.Length != count) { Array.Resize(array: ref m_copyPoses, newSize: count); }
        if (count == 0) { return; }
        for (var run = 0; (run < m_copyRuns.Count); run++) {
            CopyCopies(start: m_copyRuns.Start(index: run), end: Math.Min(val1: count, val2: (m_copyRuns.Start(index: run) + m_copyRuns.Length(index: run))));
        }
        // A moving copy's pose moves its root slot and no revision, so the copy journal never names it: a moved slot finds
        // the copy rooted there through the inverse, which the runs above brought to every copy whose slot changed.
        if (slotsWhole) {
            CopyCopies(start: 0, end: count);
            return;
        }
        for (var run = 0; (run < m_demandSlots.Count); run++) {
            var end = Math.Min(val1: (m_demandSlots.Start(index: run) + m_demandSlots.Length(index: run)), val2: m_copyAtSlot.Length);

            for (var slot = m_demandSlots.Start(index: run); (slot < end); slot++) {
                var copy = (m_copyAtSlot[slot] - 1);

                if ((copy >= 0) && (copy < count)) { CopyCopies(start: copy, end: (copy + 1)); }
            }
        }

        void CopySlots(int start, int end) {
            if (end <= start) { return; }
            if (transforms is DynamicTransform[] array) {
                array.AsSpan(start: start, length: (end - start)).CopyTo(destination: m_slotPoses.AsSpan(start: start));
                return;
            }
            for (var slot = start; (slot < end); slot++) { m_slotPoses[slot] = transforms[slot]; }
        }
        void CopyCopies(int start, int end) {
            for (var copy = start; (copy < end); copy++) {
                var instance = copies[copy];

                SetCopyPose(copy: copy, pose: new CopyPose(FrameSlot: instance.FrameSlot, Matrix: instance.Matrix));
            }
        }
    }
    // Writes a copy's pose and moves its entry in the slot inverse (m_copyAtSlot) to the slot the pose names. The old slot
    // is let go only where it still names this copy: another copy the same frame rooted there keeps it, whichever of the
    // two is copied first.
    private void SetCopyPose(int copy, CopyPose pose) {
        var old = m_copyPoses[copy].FrameSlot;

        if ((old >= 0) && (old < m_copyAtSlot.Length) && (m_copyAtSlot[old] == (copy + 1))) { m_copyAtSlot[old] = 0; }
        m_copyPoses[copy] = pose;
        if (pose.FrameSlot < 0) { return; }
        if (pose.FrameSlot >= m_copyAtSlot.Length) { Array.Resize(array: ref m_copyAtSlot, newSize: ArrayCapacity.Grown(m_copyAtSlot.Length, (pose.FrameSlot + 1))); }
        m_copyAtSlot[pose.FrameSlot] = (copy + 1);
    }
    // Lets go of the slots the copies from `count` on held in the inverse, before the poses are cut to `count`.
    private void DropCopyPoses(int count) {
        for (var copy = count; (copy < m_copyPoses.Length); copy++) {
            var slot = m_copyPoses[copy].FrameSlot;

            if ((slot >= 0) && (slot < m_copyAtSlot.Length) && (m_copyAtSlot[slot] == (copy + 1))) { m_copyAtSlot[slot] = 0; }
        }
    }
    // The copy rooted at a table slot, or -1 for none.
    private int CopyAtSlot(int slot) => (((slot >= 0) && (slot < m_copyAtSlot.Length)) ? (m_copyAtSlot[slot] - 1) : -1);
    // One more each time a measure moves a group's tier one half rung finer than the bias asks, which the bytes that
    // tier would name (Retier's finer figure) are cached against.
    private long m_finerDemandRevision;
    // This bake's measures since it began, by route, for its residency's report: every group measured, and those a moved
    // slot, a clock or a frustum, a frustum alone, a change of the points and a moved copy made.
    private (long Groups, long Moved, long Due, long Framed, long Changed, long Copied) m_demandMeasured;
    // The groups a change of the points could only coarsen, measured a share a frame (MeasureDemands).
    private readonly MarkedGroups m_demandDeferred = new(mark: GroupMarks.Deferred);
    // How a change of the points reaches a group (Reaches): not at all, only through points that left its reach (its
    // pixel can only rise), or through a point that came within it (its pixel may fall).
    private enum ChangeReach : byte { None, Coarser, Finer }
    // The groups the tier decisions read (Attend).
    private readonly MarkedGroups m_attention = new(mark: GroupMarks.Attended);
    // The groups the frame's routes chose to measure, each once (MeasureDemands' Measure), with each one's readings and
    // frustum watch as MeasureChosen takes them before it keeps them, native and reused from measure to measure; the bias
    // and watch length they are taken under.
    private readonly List<Group> m_chosen = [];
    private readonly OwnedBuffer<DemandReading> m_readings = new(allocator: null);
    private int m_chosenBias;
    private readonly Dictionary<SdfMeshDemand.FrustumMotion, CameraWatches> m_frustums = [];
    private SdfMeshDemand.FrustumBound[] m_frustumBounds = [];
    private readonly List<SdfMeshDemand.FrustumMotion> m_retiredFrustums = [];
    // Replacing a view changes its motion identity but the same bake will watch another
    // view. Retain at most the recent active set and clear every reference to a group.
    private readonly Stack<CameraWatches> m_spareWatches = new();
    // The live entries a frustum watch's queue keeps when it drops its stale ones (MeasureDemands' Drain), reused.
    private readonly List<((Group Group, long Stamp) Element, double Priority)> m_frustumLive = [];

    private sealed class CameraWatches {
        public PriorityQueue<(Group Group, long Stamp), double> Shift = new();
        public PriorityQueue<(Group Group, long Stamp), double> Turn = new();
        public long Seen;
    }


    // What one measure read of a group (MeasureDemands' Measure): its pixel, its band's slack and the pixel that band is
    // taken about, the units and boxes read, the one world box it read, its band's top and how its boxes stood toward the
    // points (its frustums' part in the frustum watch beside it).
    private struct DemandReading {
        public float Pixel;
        public float Slack;
        public float Anchor;
        public float Units;
        public float Top;
        public int Boxes;
        public bool Boxed;
        public Vector3 Center;
        public Vector3 Half;
        public SdfMeshDemand.Bounds Bounds;
    }

    // Measures again the groups whose demand may have moved since the frame before, as the header says, from the inputs
    // the frame copied into the bake's own (CopyFrameInputs). On the measure's offload, outside the gate (DemandMeasure.Post).
    private void MeasureDemands() {
        var clocks = Clocks();
        var bias = Volatile.Read(location: ref m_bias);
        var changes = Demand.TakeChanges(overflowed: out var overflowed);
        var slotsWhole = m_demandSlotsWhole;

        if (overflowed) {
            m_demandSweepLeft = m_groups.Count;
            m_demandResetAt = m_preparedFrames;
            for (var clock = 0; (clock < DemandClocks); clock++) { ClearQueue(clock: clock); }
            SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.DemandResets);
        }

        var stamp = m_preparedFrames;
        Span<int> dueBy = stackalloc int[DemandClocks];
        var groups = 0;
        var boxes = 0L;
        var due = 0;
        var watched = 0;
        var framed = 0;
        var slots = 0L;
        var stood = 0;
        var moved = 0;
        var copied = 0;
        var reached = 0;
        var changed = 0;

        if (bias != m_demandBias) {
            m_demandBias = bias;
            Rebias(bias: bias);
        }
        foreach (var group in m_groups.TakeFresh()) { _ = Measure(group: group); }
        // A moved slot names the copy rooted there through the slot inverse (m_copyAtSlot, CopyAtSlot).
        var copyCount = m_copyPoses.Length;

        if (slotsWhole) {
            // The window was lost: every dynamic group reads its own drift, as a moved slot's would, and every moving copy's
            // shared geometry is measured where it now stands.
            foreach (var group in m_groups) {
                if (!group.Dynamic) { continue; }
                if (!Moved(group: group)) { stood++; continue; }
                if (Measure(group: group)) { moved++; }
            }
            for (var copy = 0; (copy < copyCount); copy++) {
                if (m_copyLayout[copy].IsDynamic) { MeasureCopy(copy: copy); }
            }
        } else {
            for (var run = 0; (run < m_demandSlots.Count); run++) {
                var end = (m_demandSlots.Start(index: run) + m_demandSlots.Length(index: run));

                slots += (end - m_demandSlots.Start(index: run));
                for (var slot = m_demandSlots.Start(index: run); (slot < end); slot++) {
                    for (var index = m_groups.FirstOf(dynamic: true, key: slot); (index >= 0); index = m_groups.NextOf(index: index)) {
                        var group = m_groups[index];

                        if (!Moved(group: group)) { stood++; continue; }
                        if (Measure(group: group)) { moved++; }
                    }
                    // A moving copy's pose moves its root slot and no revision, so the copy journal never names it: the
                    // shared geometry it carries is measured where it now stands.
                    var copy = CopyAtSlot(slot: slot);

                    if ((copy >= 0) && (copy < copyCount) && m_copyLayout[copy].IsDynamic) { MeasureCopy(copy: copy); }
                }
            }
        }
        if (m_copiesWhole || m_demandCopyLayout) {
            // Every copy may have moved, or another layout seats them: the shared geometries, and those that were, are
            // measured where their copies now stand.
            m_demandCopyLayout = false;
            m_demandCopyKeys.Clear();
            foreach (var group in m_groups) {
                if ((CopiesOf(group: group) is not null) || (group.Watch.Measured && !group.Watch.Boxed)) {
                    if (Measure(group: group)) { copied++; }
                }
            }
        } else {
            // The groups whose copies a narrow change of the index moved, those that lost copies included, which the
            // runs below (the copies' layouts now) do not reach.
            foreach (var key in m_demandCopyKeys) { MeasureOwners(dynamic: key.Dynamic, key: key.Key); }
            m_demandCopyKeys.Clear();
            for (var run = 0; (run < m_copyRuns.Count); run++) {
                var end = Math.Min(val1: (m_copyRuns.Start(index: run) + m_copyRuns.Length(index: run)), val2: copyCount);

                for (var index = m_copyRuns.Start(index: run); (index < end); index++) { MeasureCopy(copy: index); }
            }
        }
        if (!overflowed && (changes.Count > 0)) {
            SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandChanges, amount: changes.Count);
            foreach (var group in m_groups) {
                if (!group.Listed || group.Retired || !group.HasDemandBox || !group.Watch.Measured || (group.Watch.Stamp == stamp)) { continue; }
                reached++;

                var reach = Reaches(group: group);

                if (reach == ChangeReach.Finer) {
                    if (Measure(group: group)) { changed++; }
                } else if ((reach == ChangeReach.Coarser) && m_demandDeferred.Add(group: group)) {
                    group.Watch.DeferredAt = stamp;
                }
            }
        }
        for (var clock = 0; (clock < DemandClocks); clock++) {
            var queue = m_demandDue[clock];

            while (queue.TryPeek(element: out var group, priority: out var at) && (at < clocks[clock])) {
                _ = queue.Dequeue();
                if ((group.Watch.Dues[clock] != at) || (group.Watch.Epochs[clock] != m_demandEpochs[clock])) { continue; }
                if (Measure(group: group)) { due++; dueBy[clock]++; }
            }
        }
        for (var index = 0; index < Demand.Count; index++) {
            if (Demand.MotionOf(index) is not { } motion || !m_frustums.TryGetValue(motion, out var queues)) { continue; }
            queues.Seen = stamp;
            Drain(ref queues.Shift, motion.Shift);
            Drain(ref queues.Turn, motion.Turn);
        }
        foreach (var (camera, queues) in m_frustums) {
            if (queues.Seen != stamp) { m_retiredFrustums.Add(camera); }
        }
        var capacity = m_frustums.Count;
        foreach (var camera in m_retiredFrustums) {
            if (!m_frustums.Remove(camera, out var retired) || m_spareWatches.Count >= capacity) { continue; }
            retired.Shift.Clear();
            retired.Turn.Clear();
            retired.Seen = 0;
            m_spareWatches.Push(retired);
        }
        m_retiredFrustums.Clear();

        void Drain(ref PriorityQueue<(Group Group, long Stamp), double> queue, double clock) {
            while (queue.TryPeek(out var entry, out var at) && at < clock) {
                queue.Dequeue();
                watched++;
                if (entry.Stamp == entry.Group.Watch.Stamp && Measure(group: entry.Group)) { due++; framed++; }
            }
            // Stale entries (a group measured again, retired or delisted since it was queued) are dropped in place, so the
            // queue keeps its storage rather than growing a new one back to its size.
            if (queue.Count > 2 * m_groups.Count + 64) {
                var live = m_frustumLive;

                live.Clear();
                foreach (var entry in queue.UnorderedItems) {
                    if (entry.Element.Group.Listed && !entry.Element.Group.Retired && (entry.Element.Stamp == entry.Element.Group.Watch.Stamp)) { live.Add(item: entry); }
                }
                queue.Clear();
                queue.EnqueueRange(items: live);
                live.Clear();
            }
        }
        // The groups a change could only coarsen, a share a frame: a pixel that only rises asks a coarser tier, which the
        // decisions act on only past their hold, so a measure a few frames late moves no tier later than a reset's sweep
        // would have.
        if (m_demandDeferred.Count > 0) {
            var share = m_demandSweep.Share;
            var spent = 0L;
            var taken = 0;

            while ((taken < m_demandDeferred.Count) && (spent < share)) {
                var group = m_demandDeferred[taken++];

                spent += (((group.Watch.Stamp <= group.Watch.DeferredAt) && Measure(group: group)) ? Math.Max(val1: 1, val2: (CopiesOf(group: group)?.Count ?? 1)) : 1);
            }
            m_demandDeferred.Shift(count: taken);
        }
        if (m_demandSweepLeft > 0) {
            var count = m_groups.Count;
            var share = m_demandSweep.Share;
            var at = m_demandSweep.Start(count: count);
            var spent = 0L;

            for (var visited = 0; ((visited < count) && (spent < share) && (m_demandSweepLeft > 0)); visited++) {
                var group = m_groups[at];
                // A group another route measured since the reset began stands on the points the reset asked for.
                var read = (((group.Watch.Stamp < m_demandResetAt) && Measure(group: group)) ? Math.Max(val1: 1, val2: (CopiesOf(group: group)?.Count ?? 1)) : 1);

                spent += read;
                m_demandSweepLeft--;
                at = m_demandSweep.Visited(at: at, boxes: read, count: count);
            }
            m_demandSweep.Stop(at: at);
        }
        // Entries the measures passed over pile up while groups move faster than a clock reaches them: a queue is made
        // again from the listed groups once it holds twice their number.
        for (var clock = 0; (clock < DemandClocks); clock++) {
            if (m_demandDue[clock].Count <= ((2 * m_groups.Count) + 64)) { continue; }
            ClearQueue(clock: clock);
            foreach (var group in m_groups) {
                if (!group.Retired) { Queue(clock: clock, group: group); }
            }
        }
        MeasureChosen(groups: ref groups, boxes: ref boxes, bias: bias, clocks: in clocks, stamp: stamp);
        m_demandMeasured.Groups += groups;
        m_demandMeasured.Moved += moved;
        m_demandMeasured.Due += due;
        m_demandMeasured.Framed += framed;
        m_demandMeasured.Changed += changed;
        m_demandMeasured.Copied += copied;
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandGroups, amount: groups);
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandBoxes, amount: boxes);
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandDue, amount: due);
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandDueTravel, amount: dueBy[0]);
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandDueScale, amount: dueBy[1]);
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandWatched, amount: watched);
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandFramed, amount: framed);
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandSlots, amount: slots);
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandViews, amount: (boxes * Demand.Count));
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandStood, amount: stood);
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandMoved, amount: moved);
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandCopied, amount: copied);
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandReached, amount: reached);
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.DemandChanged, amount: changed);
        Prioritize();

        // Measures the groups that carry a copy's geometry: its template range's and the one it stands in on (StandIns),
        // or its asset slots'.
        void MeasureCopy(int copy) {
            var layout = m_copyLayout[copy];

            if (layout.TemplateRange is { } range) {
                for (var instance = 0; (instance < range.InstanceCount); instance++) { MeasureOwners(dynamic: false, key: (range.FirstInstance + instance)); }
                if ((m_standIns.Count > 0) && m_standIns.TryGetValue(key: copy, value: out var held)) {
                    for (var instance = 0; (instance < held.InstanceCount); instance++) { MeasureOwners(dynamic: false, key: (held.FirstInstance + instance)); }
                }
                return;
            }
            MeasureOwners(dynamic: true, key: layout.AssetSlot);
            foreach (var slot in layout.OtherAssetSlots) { MeasureOwners(dynamic: true, key: slot); }
        }
        void MeasureOwners(bool dynamic, int key) {
            for (var index = m_groups.FirstOf(dynamic: dynamic, key: key); (index >= 0); index = m_groups.NextOf(index: index)) {
                if (Measure(group: m_groups[index])) { copied++; }
            }
        }
        // How a change of the points could move a measured group's tier: through a point it names whose distance from one
        // of the group's boxes, over its pixels a metre and in the group's units, puts it under the band's top (pixel plus
        // slack). The group's pixel is the least over the points, so a point whose pixel stays at or past that top was not
        // the least and does not become it; distance alone covers a frustum-bound point's every turn. A point that comes
        // under the top can make the pixel finer; one that only leaves can only make it coarser.
        ChangeReach Reaches(Group group) {
            var top = group.Watch.Top;
            var reach = ChangeReach.None;

            // A tier held at both of the group's rungs moves for no pixel.
            if (!float.IsFinite(f: top) && float.IsFinite(f: group.DemandPixel)) { return reach; }

            for (var index = 0; (index < changes.Count); index++) {
                var change = changes[index];

                if (change.HasAfter && (ReachOf(group: group, point: change.After) <= top)) { return ChangeReach.Finer; }
                if (change.HadBefore && (ReachOf(group: group, point: change.Before) <= top)) { reach = ChangeReach.Coarser; }
            }

            return reach;
        }
        // Whether a group whose slot moved may demand another tier: its box moved by no more than the distance between the
        // world box its latest measure read and the one it stands at now, so its pixel moved by no more than that over the
        // points' fewest pixels a metre, with the points' own travel and scale since; and under its watched frustums its
        // distance to their planes moved by no more than that with each one's shift and turn. A group not measured since the
        // latest reset says it may. A shared geometry is measured where its copies stand, which the copy journal and their
        // root slots move, so its own slot moving says nothing.
        bool Moved(Group group) {
            ref readonly var watch = ref group.Watch;

            if (!group.Listed || group.Retired || !group.HasDemandBox || (watch.Stamp == stamp) || !watch.Measured || (watch.Stamp < m_demandResetAt)) { return true; }
            if (!watch.Boxed) { return false; }

            var (center, half) = WorldBox(group: group);
            if (Demand.HasAreas && Demand.AreaOf(center, half) != Demand.AreaOf(watch.Center, watch.Half)) { return true; }
            var delta = Vector3.Abs(value: (half - watch.Half));
            var metres = (Vector3.Distance(value1: center, value2: watch.Center) + ((delta.X + delta.Y) + delta.Z));
            var units = UnitsOf(group: group);

            // A point that did not count could come to: the box moved as far as the nearest of them stood past the top.
            if (metres >= watch.Clearance) { return true; }
            if (metres > watch.PlaneSlack * FrustumSlackShare) { return true; }
            // A scale that moves the group's finest tier (FinestTierNow) moves what no slack measured at the old one bounds.
            if (FinestTierAt(group: group, units: units) != FinestTierAt(group: group, units: watch.Units)) { return true; }
            if (!float.IsFinite(f: watch.Slack)) { return false; }

            // In the group's own units: the world pixel moves by the travel and the box's drift over its new units, the
            // units' change moves the pixel it was measured at by their ratio (an animated slot's scale wavers), and the
            // points' scale multiplies the result.
            var pixel = watch.Pixel;
            var travel = (((((clocks[0] - watch.At[0]) + (metres / watch.Focal)) / units)) + (pixel * MathF.Abs(x: ((watch.Units / units) - 1f))));

            return ((((pixel + travel) * Math.Exp(d: (clocks[1] - watch.At[1]))) - pixel) >= watch.Slack);
        }
        // Chooses one listed group to measure this frame, once: its readings are taken with the rest of the frame's after
        // every route has chosen (MeasureChosen), and from now on the frame's routes read it as measured.
        bool Measure(Group group) {
            if (!group.Listed || group.Retired || !group.HasDemandBox || (group.Watch.Stamp == stamp)) { return false; }
            group.Watch.Stamp = stamp;
            m_chosen.Add(item: group);
            return true;
        }
    }
    // Reads each chosen group once, then publishes its tier and bounds in order.
    private void MeasureChosen(ref int groups, ref long boxes, int bias, in DemandReadings clocks, long stamp) {
        var count = m_chosen.Count;
        if (count == 0) { return; }
        if (m_readings.Length < count) {
            m_readings.Resize(clear: false, length: ArrayCapacity.Grown(current: m_readings.Length, required: count), preserve: false);
        }
        m_chosenBias = bias;
        for (var index = 0; index < count; index++) { ReadChosen(index: index); }
        for (var index = 0; index < count; index++) {
            KeepReading(clocks: in clocks, group: m_chosen[index], index: index, stamp: stamp);
            boxes += m_readings[index].Boxes;
        }
        groups += count;
        m_chosen.Clear();
    }

    // Translation, rotation and box drift each spend at most one third of the same plane slack. Rotation uses
    // the farthest corner plus the two other allowances as its lever arm.
    private const double FrustumSlackShare = 0.333;

    private void WatchFrustums(Group group, ReadOnlySpan<SdfMeshDemand.FrustumBound> bounds) {
        for (var index = 0; index < bounds.Length; index++) {
            var (slack, reach) = bounds[index];
            if (!float.IsFinite(slack) || Demand.MotionOf(index) is not { } motion) { continue; }
            if (!m_frustums.TryGetValue(motion, out var queues)) {
                if (!m_spareWatches.TryPop(out queues)) { queues = new CameraWatches(); }
                m_frustums.Add(motion, queues);
            }
            var allowance = Math.Max(0d, slack * FrustumSlackShare);
            var entry = (group, group.Watch.Stamp);
            queues.Shift.Enqueue(entry, motion.Shift + allowance);
            queues.Turn.Enqueue(entry, motion.Turn + allowance / Math.Max(0.001, reach + slack));
        }
    }

    // Takes one chosen group's readings: its pixel, the band it leaves under the bias, and how its boxes stand toward the
    // points that could move it past the band's top. Only the points whose distance alone could put the group under its
    // band's top (for a group no point demands, under the pixel that would move its tier) bound it; a tier held at one
    // rung moves for no point.
    private void ReadChosen(int index) {
        var group = m_chosen[index];
        var bias = m_chosenBias;
        ref var reading = ref m_readings[index];
        var copies = CopiesOf(group: group);
        (Vector3 Center, Vector3 Half)? box = null;
        float pixel;

        if (copies is null) {
            var (center, half) = WorldBox(group: group);

            box = (center, half);
            (reading.Boxes, reading.Units) = (1, UnitsOf(group: group));
            var displayPixel = Demand.PixelAt(center: center, half: half);
            pixel = displayPixel / reading.Units;
        } else {
            reading.Boxes = Math.Max(val1: 1, val2: copies.Count);
            pixel = CopiesPixel(center: group.DemandCenter, copies: copies, half: group.DemandHalf, point: out _, units: out reading.Units,
                priority: out _);
        }

        var slack = DemandSlack(bias: bias, group: group, pixel: pixel);
        var pinned = (float.IsFinite(f: pixel) && !float.IsFinite(f: slack));
        var top = (float.IsFinite(f: pixel) ? (pixel + slack) : CoarsestEdgeOf(bias: bias, group: group));
        var bounds = SdfMeshDemand.Bounds.None;
        ArrayCapacity.EnsureLength(ref m_frustumBounds, Demand.Count);
        var frustums = m_frustumBounds.AsSpan(0, Demand.Count);
        frustums.Fill(new(float.PositiveInfinity, 0f));

        if (!pinned && (box is { } one)) {
            bounds = Demand.BoundsOf(center: one.Center, half: one.Half, top: top, units: reading.Units, frustums: frustums);
        } else if (!pinned && (copies is not null)) {
            for (var at = 0; (at < copies.Count); at++) {
                var (center, half, units) = CopyBox(center: group.DemandCenter, copy: copies[at], half: group.DemandHalf);
                bounds = bounds.Join(other: Demand.BoundsOf(center: center, half: half, top: top, units: units, frustums: frustums));
            }
        }
        reading.Anchor = pixel;
        if (!float.IsFinite(f: pixel) && float.IsFinite(f: top) && float.IsFinite(f: bounds.Beyond)) { (reading.Anchor, slack) = (bounds.Beyond, (MathF.Max(x: 0f, y: (bounds.Beyond - top)) * 0.999f)); }
        reading.Pixel = pixel;
        reading.Slack = slack;
        reading.Top = top;
        reading.Boxed = (box is not null);
        (reading.Center, reading.Half) = (box ?? default);
        reading.Bounds = bounds;
        if (float.IsFinite(bounds.PlaneSlack)) { WatchFrustums(group, frustums); }
    }
    // Keeps one chosen group's readings, on the frame's thread: its watch stands on them, it falls due on each clock at
    // half what its band leaves there, its frustums are watched, and a group whose demanded tier stands is not read by
    // the next decision for it.
    private void KeepReading(Group group, int index, in DemandReadings clocks, long stamp) {
        ref readonly var reading = ref m_readings[index];
        ref var watch = ref group.Watch;
        var bias = m_chosenBias;
        var before = group.DemandPixel;
        var pixel = reading.Pixel;
        // A scale that moved the group's finest tier (FinestTierNow) since the last measure may have moved the tier a
        // standing pixel demands with it.
        var finestMoved = (FinestTierAt(group: group, units: watch.Units) != FinestTierAt(group: group, units: reading.Units));

        var previous = group.ViewTier;
        group.ViewTier = ViewTierOf(group, pixel, bias);
        group.DemandPixel = pixel;
        watch.Pixel = reading.Anchor;
        watch.Slack = reading.Slack;
        watch.Units = reading.Units;
        watch.Boxed = reading.Boxed;
        (watch.Center, watch.Half) = (reading.Center, reading.Half);
        for (var clock = 0; (clock < DemandClocks); clock++) { watch.At[clock] = clocks[clock]; }
        (watch.Top, watch.Focal, watch.Clearance) = (reading.Top, reading.Bounds.Focal, reading.Bounds.Clearance);
        watch.PlaneSlack = reading.Bounds.PlaneSlack;
        Schedule(group: group, clocks: in clocks);
        var changed = finestMoved || float.IsNaN(before) || previous != group.ViewTier || float.IsFinite(before) != float.IsFinite(pixel);
        if (bias > 0 && (changed || FinerTierOf(bias, group, before) != FinerTierOf(bias, group, pixel))) { m_finerDemandRevision++; }
        if (changed) { Attend(group); }
    }
    // Leaves a measured group due on each clock at half what its band leaves there, from the readings its measure took:
    // travel at half its tier band's slack in travel units, and scale where a pixel half that far past its band's top
    // would be scaled (with the travel's half, the two reach the slack together). An entry already
    // queued no later than the new due, in the current epoch and not yet passed, stays: popped, it measures again sooner
    // than needed.
    private void Schedule(Group group, in DemandReadings clocks) {
        ref var watch = ref group.Watch;
        var slack = watch.Slack;
        var pixel = watch.Pixel;
        Span<double> dues = [
            (float.IsFinite(f: slack) ? (watch.At[0] + (0.5 * slack * watch.Units)) : double.PositiveInfinity),
            ((float.IsFinite(f: slack) && float.IsFinite(f: pixel)) ? (watch.At[1] + Math.Log(d: (1.0 + (slack / ((2.0 * pixel) + slack))))) : double.PositiveInfinity),
        ];

        for (var clock = 0; (clock < DemandClocks); clock++) {
            var queued = watch.Dues[clock];

            if ((watch.Epochs[clock] == m_demandEpochs[clock]) && (queued <= dues[clock]) && (queued >= clocks[clock])) { continue; }
            watch.Dues[clock] = dues[clock];
            Queue(clock: clock, group: group);
        }
    }
    // Recomputes every measured group's bands under a new bias from the pixel it holds: no point moved, so no pixel did,
    // and only the tiers and slacks the pixels map to change. The queues start over from the new dues, and a group whose
    // demanded tier moved is read by the next decision.
    private void Rebias(int bias) {
        var clocks = Clocks();

        for (var clock = 0; (clock < DemandClocks); clock++) { ClearQueue(clock: clock); }
        foreach (var group in m_groups) {
            if (!group.Listed || group.Retired || !group.Watch.Measured) { continue; }
            // A group no point demands has its band from the bias's edge, which a measure this frame takes again.
            if (!float.IsFinite(f: group.DemandPixel)) {
                group.Watch.Dues[0] = (clocks[0] - 1.0);
                Queue(clock: 0, group: group);
                continue;
            }
            group.ViewTier = ViewTierOf(group, group.DemandPixel, bias);
            group.Watch.Slack = DemandSlack(bias: bias, group: group, pixel: group.DemandPixel);
            Schedule(group: group, clocks: in clocks);
            if (DemandedTierOf(group: group, pixel: group.DemandPixel) != group.DemandedTier) { Attend(group: group); }
        }
        m_finerDemandRevision++;
        SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.DemandRebiased);
    }
    // The pixel a point's distance alone puts a group's boxes at, in the group's units: its world box, or the nearest of a
    // shared geometry's copies.
    private float ReachOf(Group group, in SdfMeshDemand.Viewpoint point) {
        if (CopiesOf(group: group) is not { } copies) {
            var (center, half) = WorldBox(group: group);

            return (point.ReachAt(center: center, half: half) / UnitsOf(group: group));
        }

        var finest = float.PositiveInfinity;

        foreach (var index in copies) {
            var (center, half, scale) = CopyBox(center: group.DemandCenter, copy: index, half: group.DemandHalf);

            finest = MathF.Min(x: finest, y: (point.ReachAt(center: center, half: half) / scale));
        }

        return finest;
    }
    // A shared geometry's box, given in its own frame, where one of the frame's copies carries it: the world-axis box about
    // the carried one, and the copy's scale, the units its pixels are read in.
    private (Vector3 Center, Vector3 Half, float Units) CopyBox(Vector3 center, Vector3 half, int copy) {
        var matrix = m_copyPoses[copy].Matrix;
        var (boxCenter, boxHalf) = TransformBox(center: center, half: half, matrix: matrix);

        return (boxCenter, boxHalf, MathF.Max(x: 1.0e-6f, y: new Vector3(x: matrix.M11, y: matrix.M12, z: matrix.M13).Length()));
    }
    // Queues a group at its due on a clock, in that queue's epoch, when any reading can make it due.
    private void Queue(int clock, Group group) {
        var due = group.Watch.Dues[clock];

        if (!group.Watch.Measured || !double.IsFinite(d: due)) { return; }
        group.Watch.Epochs[clock] = m_demandEpochs[clock];
        m_demandDue[clock].Enqueue(element: group, priority: due);
    }
    // Empties a clock's queue and starts its next epoch, so no group takes its old due as still queued.
    private void ClearQueue(int clock) {
        m_demandDue[clock].Clear();
        m_demandEpochs[clock]++;
    }
    // The clocks as the demand points hold them now, in DemandWatch's order.
    private DemandReadings Clocks() {
        var clocks = new DemandReadings();

        clocks[0] = Demand.Travel;
        clocks[1] = Demand.Scale;
        return clocks;
    }
    // The least pixel that still demands a group's coarsest held tier under the bias, or the tier half a rung finer while
    // the bias holds any (SdfMeshTier.CoarsestEdge): the larger of the two, so a point that could move either counts.
    private float CoarsestEdgeOf(int bias, Group group) {
        var finest = FinestTierNow(group: group);
        var edge = SdfMeshTier.DemandedCoarsestEdge(coarsest: group.CoarsestTier, finest: finest, floor: group.FloorTier, halfRungs: bias);

        return ((bias > 0) ? MathF.Max(x: edge, y: SdfMeshTier.DemandedCoarsestEdge(coarsest: group.CoarsestTier, finest: finest, floor: group.FloorTier, halfRungs: (bias - 1))) : edge);
    }
    // The finest tier a group's demand may ask as its slot stands now: its sealed rungs' finest moved by the rungs its slot's
    // scale stands at (SdfMeshBakeGroup.FinestTierAt), so a body scaled up is asked, and planned at, a tier its own size's
    // finest holds back. Every demanded tier, slack and edge reads it; a plan seals at the same rungs (Seal), so a group
    // planned at a demanded tier holds that tier.
    private int FinestTierNow(SdfMeshBakeGroup group) => FinestTierAt(group: group, units: UnitsOf(group: group));
    // The finest tier a group's demand may ask at a slot scale of `units` (SdfMeshBakeGroup.FinestTierAt).
    private static int FinestTierAt(SdfMeshBakeGroup group, float units) => group.FinestTierAt(scaleSteps: SdfMeshTier.ScaleSteps(units: units));
    // The tier a group demands at a pixel under the bias, held to its rungs: the bias reaches its floor and no further
    // (SdfMeshTier.Demanded), a tier whose mesh a coarser rung equals asks that rung (CanonicalTier), and an owed far
    // product's far tier is demanded beside it (WithFarTier). The one rule every plan and decision asks.
    private int DemandedTierOf(SdfMeshBakeGroup group, float pixel, BakeGeneration? generation = null) => WithFarTier(group: group,
        demanded: CanonicalTier(generation: generation, group: group, tier: ViewTierOf(group, pixel, Volatile.Read(ref m_bias))));

    private int ViewTierOf(SdfMeshBakeGroup group, float pixel, int bias) =>
        Math.Min(((Group)group).DisplayLimit,
            SdfMeshTier.ViewTier(pixel, bias, FinestTierNow(group), group.FloorTier, group.CoarsestTier, ((Group)group).ViewTier));
    // The tier half a rung finer than the bias asks, held to the group's rungs: what the bias would demand one step back.
    private int FinerTierOf(int bias, Group group, float pixel) =>
        CanonicalTier(group, ViewTierOf(group, pixel, bias - 1));
    // How far a group's pixel may move, in its own units, before the tier it demands under the bias changes, or the tier
    // half a rung finer does while the bias holds any (Retier's finer figure); infinity where no move can change either.
    private float DemandSlack(int bias, Group group, float pixel) {
        if (!float.IsFinite(f: pixel)) { return float.PositiveInfinity; }

        var finest = FinestTierNow(group: group);
        var slack = SdfMeshTier.DemandedSlack(coarsest: group.CoarsestTier, finest: finest, floor: group.FloorTier, halfRungs: bias, pixel: pixel);

        return ((bias > 0) ? MathF.Min(x: slack, y: SdfMeshTier.DemandedSlack(coarsest: group.CoarsestTier, finest: finest, floor: group.FloorTier, halfRungs: (bias - 1), pixel: pixel)) : slack);
    }
    // Lists a group for the tier decisions to read, once.
    private void Attend(Group group) => _ = m_attention.Add(group: group);
}
