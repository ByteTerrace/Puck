using Puck.Abstractions.Collections;
using Puck.Abstractions.Memory;

namespace Puck.Shaders;

// Joints: the wave's independent instances emitted stage by stage into shared lists (ShaderPipelineRenderNode.Joint.cs),
// so their passes share each stage's barriers and run side by side on the queue. A small view's pass has a latency floor
// its few groups cannot fill; run beside other views' passes rather than behind them, those floors overlap the way a large
// view's many groups overlap each other.
//
// What orders two instances: a joint holds only consecutive record jobs of a wave (schedule order) none of which reads
// another's output at any frame, in either direction, by the set's declared edges (RenderGraphInstanceSet.Reads) and the
// reservations each one's frame bound (a standing output's chain adds the producers it passes through). The
// joint's lists reach the queue at its first member's commit, which is where the first member's lists went before, and
// every other member's tail follows in its own commit; no job outside the joint lies between its members, so its lists
// move past nothing but each other. A consumer of a member's this-frame output is in another joint or none, after it in
// the schedule, and submits after the joint; a member's producer submitted before it.
//
// What stops a write-after-read hazard between interleaved members: the same edge rule. A member that read another
// member's earlier frame while that member writes its next would race in a shared stage, so any edge, a previous-frame
// edge included, keeps the two out of one joint. The members' other GPU state is their own (their graphs' resources, their
// packages' history and scratch) or read-only in the frame (a residency's staged tables and shadows, written by its upload
// before any render); the one shared write is a residency's dummy binding, which holds no value anything reads. A package
// that writes GPU state two instances share without a declared edge between them breaks the rule, and only review catches
// it ([hazards](../../../docs/development/hazards.md#silent-invariants)).
//
// A joint is emitted at its first member's commit, once every producer of every member has committed: a member whose
// reservation broke (HoldsReservations) is left out and abandoned by the commit loop as before, so only members whose
// commits will submit are joined.
public sealed partial class RenderGraphRuntime {
    // Each joint of the wave, in commit order: its first job and how many consecutive jobs it holds.
    private readonly List<(int First, int Count)> m_joints = [];
    private int m_nextJoint;
    // The instances of the joint being formed, and every producer they read.
    private readonly MarkedIndexSet m_jointInstances = new();
    private readonly MarkedIndexSet m_jointReads = new();
    private readonly Dictionary<nint, bool> m_jointBuffers = [];
    private readonly List<(nint Handle, bool Writes)> m_jobBuffers = [];
    private ShaderPipelineRenderNode[] m_jointNodes = [];

    // Forms the wave's joints from its recorded jobs: each job whose node left its run joins the joint being formed
    // unless it shares an edge with one of its members, which closes that joint and starts the next; a job that left no
    // run closes the joint and joins none.
    private void PlanJoints() {
        var first = -1;

        m_joints.Clear();
        m_nextJoint = 0;
        for (var job = 0; (job < m_waveJobs.Count); job++) {
            var index = m_waveJobs[job].Index;

            if (m_waveJobs[job].Node.JoinedStages == 0) {
                CloseJoint(first: ref first, end: job);
                continue;
            }
            m_jobBuffers.Clear();
            m_waveJobs[job].Node.CollectJointBuffers(buffers: m_jobBuffers);
            if ((first >= 0) && (SharesEdge(index: index) || SharesWritableBuffer())) {
                CloseJoint(first: ref first, end: job);
            }
            if (first < 0) { first = job; }
            _ = m_jointInstances.Add(index: index);
            _ = ReadsAny(index: index, members: null);
            foreach (var (handle, writes) in m_jobBuffers) {
                m_jointBuffers[handle] = (writes || m_jointBuffers.GetValueOrDefault(key: handle));
            }
        }
        CloseJoint(first: ref first, end: m_waveJobs.Count);
    }
    private void CloseJoint(ref int first, int end) {
        if (first >= 0) { m_joints.Add(item: (first, (end - first))); }
        first = -1;
        m_jointInstances.Clear();
        m_jointReads.Clear();
        m_jointBuffers.Clear();
    }
    // Siblings can bind one allocation through different output names (or different producers). Its handle is the
    // dependency: every access may overlap a reader, but a writer must keep its barriers on its side of the joint.
    private bool SharesWritableBuffer() {
        foreach (var (handle, writes) in m_jobBuffers) {
            if (m_jointBuffers.TryGetValue(key: handle, value: out var otherWrites) && (writes || otherWrites)) { return true; }
        }
        return false;
    }
    // Whether an instance reads a member of the joint being formed, or a member reads it, at any frame.
    private bool SharesEdge(int index) => (m_jointReads.Contains(index: index) || ReadsAny(index: index, members: m_jointInstances));
    // Whether an instance reads any of `members`, by its declared edges and by the reservations its frame bound (which
    // add the producers a standing output's chain passes through); with no members, notes every producer it reads as
    // read by the joint being formed instead.
    private bool ReadsAny(int index, MarkedIndexSet? members) {
        var reads = m_set.Reads[index];

        for (var edge = 0; (edge < reads.Count); edge++) {
            if (Reads(producer: reads[edge].Producer)) { return true; }
        }
        if ((index < m_reservedReads.Length) && (m_reservedReads[index] is { } reserved)) {
            foreach (var read in reserved) {
                if (Reads(producer: read.Producer)) { return true; }
            }
        }
        return false;

        bool Reads(int producer) {
            if (members is null) {
                _ = m_jointReads.Add(index: producer);
                return false;
            }
            return members.Contains(index: producer);
        }
    }
    // Emits the joint that starts at a job, if one does, before that job commits: its members whose reservations held,
    // led by the first of them, as one fork of the leader's lanes.
    private void EmitJointAt(int job) {
        if ((m_nextJoint >= m_joints.Count) || (m_joints[m_nextJoint].First != job)) { return; }

        var (first, count) = m_joints[m_nextJoint++];
        var members = 0;

        ArrayCapacity.EnsureScratch(array: ref m_jointNodes, required: count);
        for (var at = first; (at < (first + count)); at++) {
            if (HoldsReservations(index: m_waveJobs[at].Index, broken: out _)) {
                m_jointNodes[members++] = m_waveJobs[at].Node;
            }
        }
        if (members == 0) { return; }

        var leader = m_jointNodes[0];

        try {
            leader.PlanJoint(members: m_jointNodes.AsSpan(start: 0, length: members));
            ForkEmission(lanes: m_waveEmission.Collect(node: leader));
            leader.SettleJoint();
            RenderRecordWork.Process.Joint(members: members);
        } finally {
            Array.Clear(array: m_jointNodes, index: 0, length: members);
        }
    }
}
