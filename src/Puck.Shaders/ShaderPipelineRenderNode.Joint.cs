using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Hosting;
using Puck.Hosting.Jobs;

namespace Puck.Shaders;

// A frame's run of emissions left to a joint: several instances' runs emitted stage by stage into shared lists, so their
// passes share each stage's barriers and run side by side on the queue (EmitStages). The runtime forms the joints
// (RenderGraphRuntime.Joints.cs); a node only leaves its run to one and, as a joint's leader, emits and carries it.
//
// A node joins when the runtime asks (JoinsRun) and its walk queued exactly one run, which then sits in its first list:
// the walk ends that list after the run's serial prefix (the head) and cuts no lane, so the frame's lists are the head
// lists (the region copies, then the head) and the tail lists, with the run to go between. The joint's leader, its first
// member, takes the joint's lists from its own slot (TakeExtraList) and emits them as lanes of its own; once they emitted
// cleanly it carries the joint (SpliceJoint): its submission becomes every member's head lists in member order, the
// joint's lists, then its own tail, and every other member's submission is its tail alone. Each member still submits
// with its own fence, after the leader's submission, so its fence proves its head and its stages; the leader's slot
// fence proves the joint's lists, which its next recording of that slot resets only after waiting it. The leader's
// submission carries every member's lease waits (SubmitCounted), since its lists sample their leased images first.
//
// Invariant: a joined run reaches the queue only inside its leader's submission, after every member's head and before
// any member's tail. One door holds it, SpliceJoint, which runs only once every joint lane emitted without error; a lane
// that failed fails every member instead (SettleJoint), so nothing of the joint is submitted, and a joined run no joint
// claimed is emitted by its own node as a joint of one before it commits (EndFrame), never dropped.
public sealed partial class ShaderPipelineRenderNode {
    /// <summary>Gets or sets whether a runtime may emit the frame's run of emitted passes beside other instances' runs
    /// (a joint). The runtime sets it before each frame it prepares; a node used outside a runtime leaves it off and
    /// emits its own lanes.</summary>
    internal bool JoinsRun { get; set; }

    // Whether the open frame left its one run to a joint, and how many of its lists follow the head lists.
    private bool m_joined;
    private int m_joinedTail;
    // The leader whose joint emits the run, once one claimed it.
    private ShaderPipelineRenderNode? m_joinedBy;
    // Whether this leader's submission carries its joint (SpliceJoint ran).
    private bool m_carriesJoint;
    // The joint this node leads: its members, this node first.
    private ShaderPipelineRenderNode[] m_jointMembers = [];
    private int m_jointCount;
    private readonly List<nint> m_spliced = [];
    // The fence of the leader's submission that carried this member's head and stages, once it was made.
    private IGpuSubmissionFence? m_carriedBy;

    /// <summary>Gets the stages the open frame left to a joint: its one run's emissions, or zero when it left none, its
    /// recording failed or no record job is pending.</summary>
    internal int JoinedStages => ((m_open.Pending && (m_open.Error is null) && m_joined) ? m_emissions.Count : 0);

    // On frame failure, finish the tail only when the leader's submission actually reached the queue. Leave an
    // abandoned fence for its owning node to settle, since waiting it here would erase that node's rollback proof.
    internal bool HandOffCarrier() {
        if (m_carriedBy is not { } fence) { return false; }
        try {
            fence.HandOff();
        } catch (Exception) when (!fence.ReachedQueue) {
            return false;
        }
        return fence.ReachedQueue;
    }

    // Owned graph allocations cannot alias another node. The exceptions are borrowed outputs and external buffers,
    // whose physical bindings are known after the wave is recorded. A transfer read can change the buffer state even
    // without writing its bytes, so order it against any other access as well.
    internal void CollectJointBuffers(List<(nint Handle, bool Writes)> buffers) {
        var facts = m_pipeline!.Plan.Derived;

        foreach (var resource in m_resources) {
            if ((resource.Spec.Kind != ShaderPipelineResourceKind.Buffer) ||
                (!resource.Borrowed && !resource.Spec.IsExternal)) { continue; }

            var storage = resource.Storage.Index;
            var buffer = ResolveBuffer(resource: resource, name: resource.Spec.Name, index: 0);

            buffers.Add(item: (buffer.BufferHandle, facts.Writes(storage: storage) || facts.TransferReads(storage: storage)));
        }
    }

    // Forgets the previous frame's joint as a walk begins.
    private void ForgetJoint() {
        m_joined = false;
        m_joinedTail = 0;
        m_joinedBy = null;
        m_carriesJoint = false;
        m_carriedBy = null;
        Array.Clear(array: m_jointMembers, index: 0, length: m_jointCount);
        m_jointCount = 0;
    }
    // Leaves the walk's run to a joint when the runtime asks and the walk queued exactly one: ends the head, lays out the
    // head and tail lists in `commands`, and cuts no lane. Returns whether it did.
    private bool LeaveRunToJoint(List<nint> commands) {
        // An exported frame must begin its native write before anything touches the export. Keep its work in one
        // submission so a failed BeginWrite can still abandon its entire recording.
        if (!JoinsRun || (m_laneCount != 0) || (m_open.Exported is not null) || (m_emissions.Count == 0) || (m_segments[0].RunCount == 0)) { return false; }
        for (var segment = 1; (segment < m_segments.Count); segment++) {
            if (m_segments[segment].RunCount > 0) { return false; }
        }

        var head = m_segments[0].List;

        EndRecordedList(command: head);
        foreach (var segment in m_segments) {
            commands.Add(item: segment.List);
        }
        m_joined = true;
        m_joinedTail = (commands.Count - 1);
        return true;
    }
    // Plans the joint this node leads over `members` (this node first, each having left its run): cuts their stages into
    // lanes of this node, each a list of this node's slot, by last frame's emission times. Called on the frame thread.
    internal void PlanJoint(ReadOnlySpan<ShaderPipelineRenderNode> members) {
        if ((members.Length == 0) || !ReferenceEquals(objA: members[0], objB: this)) {
            throw new InvalidOperationException(message: $"Instance '{m_name}' planned a joint it does not lead.");
        }
        ArrayCapacity.EnsureLength(array: ref m_jointMembers, required: members.Length);
        members.CopyTo(destination: m_jointMembers);
        m_jointCount = members.Length;

        var stages = 0;

        foreach (var member in members) {
            if (member.JoinedStages == 0) {
                throw new InvalidOperationException(message: $"Instance '{member.m_name}' left no run to the joint '{m_name}' leads.");
            }
            stages = Math.Max(val1: stages, val2: member.m_emissions.Count);
            member.m_joinedBy = this;
        }

        var weights = CutWeights(count: stages);
        var total = 0L;

        weights.Clear();
        foreach (var member in members) {
            for (var stage = 0; (stage < member.m_emissions.Count); stage++) {
                weights[stage] += member.m_passEmitTicks[member.m_emissions[stage].Pass];
            }
        }
        foreach (var weight in weights) { total += weight; }

        var count = PartitionRuns.CutByWeight(ends: m_cutEnds, limit: EmitLaneLimit, target: Math.Max(val1: (total / EmitLaneLimit), val2: MinLaneTicks), weights: weights);
        var first = 0;

        for (var lane = 0; (lane < count); lane++) {
            var (list, extra) = TakeExtraList(slot: m_open.Job.Slot);

            AddLane(begins: true, count: (m_cutEnds[lane] - first), extra: extra, first: first, list: list, members: m_jointMembers, memberCount: m_jointCount);
            first = m_cutEnds[lane];
        }
    }
    // Settles the joint this node leads once its lanes emitted: a lane that failed fails every member's recording, so none
    // of them submits; otherwise this node's submission carries the joint (SpliceJoint).
    internal void SettleJoint() {
        if (LaneError() is { } error) {
            for (var member = 0; (member < m_jointCount); member++) {
                m_jointMembers[member].m_open.Error ??= error;
            }
            return;
        }
        SpliceJoint();
    }
    // The one door a joint reaches the queue through: this leader's lists become every member's head lists in member
    // order, the joint's lanes' lists in stage order, then its own tail lists; every other member keeps its tail alone.
    private void SpliceJoint() {
        m_spliced.Clear();
        for (var member = 0; (member < m_jointCount); member++) {
            m_jointMembers[member].MoveJoinedHead(into: m_spliced);
        }
        for (var lane = 0; (lane < m_laneCount); lane++) {
            m_spliced.Add(item: m_lanes[lane].List);
        }
        m_spliced.AddRange(collection: m_commands);
        m_commands.Clear();
        m_commands.AddRange(collection: m_spliced);
        m_spliced.Clear();
        m_carriesJoint = true;
    }
    // Moves the head lists (everything before the joined run) out of the frame's lists, leaving its tail.
    private void MoveJoinedHead(List<nint> into) {
        var head = (m_commands.Count - m_joinedTail);

        for (var at = 0; (at < head); at++) {
            into.Add(item: m_commands[at]);
        }
        m_commands.RemoveRange(index: 0, count: head);
    }
    // Emits a joined run no joint claimed as a joint of one, inline, so the frame commits whole: the safety net for a
    // frame ended outside a runtime's commit of its joint.
    private void EmitUnclaimedJoint() {
        if (!m_joined || (m_joinedBy is not null)) { return; }

        var self = this;

        PlanJoint(members: new ReadOnlySpan<ShaderPipelineRenderNode>(reference: ref self));
        EmitOwedLanes();
        SettleJoint();
    }
    // Adds the frame's lease waits to the submission about to be made: this node's own, unless another node's joint
    // carried them in its earlier submission, and those of every member this node's joint carries, whose lists in it
    // sample their leased images first.
    private void AddFrameWaits() {
        if ((m_joinedBy is null) || ReferenceEquals(objA: m_joinedBy, objB: this)) {
            m_frameLeases.AddWaits(submitter: m_gpu.QueueSubmitter);
        }
        if (!m_carriesJoint) { return; }
        for (var member = 1; (member < m_jointCount); member++) {
            m_jointMembers[member].m_frameLeases.AddWaits(submitter: m_gpu.QueueSubmitter);
        }
    }
    // Tells every member this leader's submission carried which fence proves its head and stages.
    private void NoteCarried(IGpuSubmissionFence fence) {
        if (!m_carriesJoint) { return; }
        for (var member = 1; (member < m_jointCount); member++) {
            m_jointMembers[member].m_carriedBy = fence;
        }
    }
    // A member abandoned after its leader's submission carried its head and stages never submits the fence its slot's
    // next recording waits, so that recording would reset lists the queue may still run: the leader's fence is waited
    // first. Only an abandonment after the joint's commit reaches this (another instance's commit throwing), and the
    // leader's submission is already queued, so the wait ends.
    private void AwaitCarrier() {
        var fence = m_carriedBy;
        var reached = HandOffCarrier();
        m_carriedBy = null;
        if (reached) { fence!.Wait(); }
    }
}
