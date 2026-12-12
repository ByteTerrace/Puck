using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Puck.Abstractions.Memory;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Hosting.Jobs;

namespace Puck.Shaders;

// A frame's passes decided in order and emitted side by side. The recording (RecordPendingFrame) walks the passes once, in
// order, on one thread: it decides every pass (skip, stand, cadence, the barrier tracker, the work ledger's pass, a
// package's decision), records every pass that cannot be emitted apart into the frame's current serial list, and queues
// each package pass whose recorder is an IRenderGraphPackageEmitter as an emission. Consecutive emissions form a run;
// once the walk ends each run is cut into lanes by the weight its passes' emissions took last frame, and each lane emits
// its passes into a command list of its own (EmitLane), on whichever thread the runtime's fork runs it. The frame's lists
// are submitted in the order the walk made them, so the queue sees every pass in pass order whichever thread recorded it.
// A frame with one run in a runtime leaves it to a joint instead (ShaderPipelineRenderNode.Joint.cs), whose lanes emit
// several instances' runs stage by stage (EmitStages).
//
// The invariant the lanes rest on: an emission writes nothing another emission or the decision reads. One door enforces
// the node's side: everything a pass changes in the node (the tracker's overrides, history cursors, aliases, cadence,
// the ledger's pass states, the timing flags, the readback arming) is changed in DecidePackage, before any lane runs, and
// a lane reads only the emission's captured values (the resolved barrier targets, a copy of the pass block, the resolved
// arguments) and the pass's resolved ports, which no decision of the frame rewrites after its own. The ledger counts a
// lane's calls under its pass through GpuWorkLedger.EnterLane. A recorder's side is its own contract
// (IRenderGraphPackageEmitter.Emit), held by review.
//
// GPU lifetimes: each further list of a frame takes the slot's next command pool (FrameSlot.Lists), so every list in flight
// has an allocator of its own, and a slot's pools are reset only by the slot's next recording, after WaitSlot waited the
// slot's previous submission.
public sealed partial class ShaderPipelineRenderNode {
    // A lane is worth cutting off a run only when it holds at least a fork's paying share of last frame's emission time:
    // below it, the fork's hand-off and the extra list cost more than the side-by-side recording saves.
    private static readonly long MinLaneTicks = PartitionRuns.PayingTicks;

    // How many lanes one frame's runs may be cut into: the job pool's threads when a runtime records the node, one
    // otherwise, which emits each emitter's pass in order into the frame's serial list as it is decided.
    internal int EmitLaneLimit { get; set; } = 1;

    private readonly List<PassEmission> m_emissions = [];
    private readonly List<EmitOp> m_emitOps = [];
    // Each emission's indirect arguments, by its place in m_emissions: the one reference an emission carries, kept apart
    // so the emissions and their commands hold no reference and queue as plain bytes.
    private IGpuBuffer?[] m_emitArguments = [];
    private byte[] m_emitBlocks = [];
    private int m_emitBlockBytes;
    private readonly List<FrameSegment> m_segments = [];
    private readonly List<EmissionLane> m_lanes = [];
    private int m_laneCount;
    // The frame's current serial list: where a pass that is not emitted apart records, or zero while a run is open.
    private nint m_serialList;
    // Whether the frame being recorded queues its emitters' passes for lanes.
    private bool m_lanesEnabled;
    // Each pass's latest emission time, by its index in the installed graph, which the next frame cuts its runs by.
    private long[] m_passEmitTicks = [];
    // The passes the recording recorded into its serial lists, as against those it queued for lanes.
    private int m_passesRecordedSerially;

    // One emitter pass's decided frame: where its barriers and readback copies lie in m_emitOps, its pass block's copy in
    // m_emitBlocks, and the values its recording carries. It and EmitOp hold no reference: a decision queues one of each a
    // pass and a barrier, and a struct holding a reference is copied into its list through the collector's write barrier.
    private struct PassEmission {
        public int Pass;
        public int PreStart;
        public int PreCount;
        public int PostStart;
        public int PostCount;
        public int BlockStart;
        public int BlockLength;
        // Whether the emission records into a list of its own, outside every run (QueueApart).
        public bool Apart;
        // Whether the decision drew, so the recorder emits; otherwise only the pass's reads' barriers are recorded.
        public bool Emits;
        // Whether the frame's kernel counters are cleared ahead of this pass, the first the frame records.
        public bool ClearsCounters;
        public bool MayStandIn;
    }
    // One command an emission records apart from its recorder: a planned barrier of Target, or a readback copy from Source
    // into Target, resolved to the native objects at the decision. The package that asked for a copy holds its
    // destination until the submission completes, so the handle alone names it.
    private struct EmitOp {
        public ShaderPipelineBarrier Barrier;
        public nint Target;
        public bool Copies;
        public nint Source;
        public ulong SizeBytes;
        public ulong SourceOffsetBytes;
        public ulong DestinationOffsetBytes;
    }
    // A stretch of the frame's lists: a serial list or an emission's own list (RunCount zero), or a run of emissions whose
    // first lane continues the serial list before it.
    private readonly record struct FrameSegment(nint List, int Extra, int RunStart, int RunCount);
    // One lane's stages and the list it records them into and ends. A lane of the node's own run emits its emissions
    // First to First + Count - 1; a joint lane (ShaderPipelineRenderNode.Joint.cs) emits those stages of every member's
    // joined run, Members holding the joint's nodes, this node first.
    private sealed class EmissionLane {
        public int First;
        public int Count;
        public ShaderPipelineRenderNode[]? Members;
        public int MemberCount;
        // The passes it emits and their emission time last frame, which the runtime orders its fork by.
        public int Passes;
        public long Weight;
        public nint List;
        // The list's place among the frame's further lists, or -1 for the slot's first list.
        public int Extra;
        // Whether the lane begins its list: a further list the walk took but did not begin, rather than the serial list
        // before the run, which the lane continues.
        public bool Begins;
        public bool Emitted;
        public long Ticks;
        public ExceptionDispatchInfo? Error;
    }

    // Records the planned barrier of a pass's access, or a readback copy, wherever the pass's commands go: into a command
    // list now, or into the pass's emission for its lane.
    private interface IRecordSink {
        void Barrier(ShaderPipelineBarrier barrier, RuntimeResource resource, int instance);
        void Copy(in RenderGraphBufferReadback readback, IGpuBuffer source);
    }
    private readonly struct CommandSink(ShaderPipelineRenderNode node, nint command, IGpuRecorder recorder) : IRecordSink {
        public void Barrier(ShaderPipelineBarrier barrier, RuntimeResource resource, int instance) =>
            EmitBarrier(barrier: barrier, command: command, recorder: recorder, target: node.BarrierTarget(barrier: barrier, instance: instance, resource: resource));
        public void Copy(in RenderGraphBufferReadback readback, IGpuBuffer source) => EmitCopy(command: command, op: CopyOf(readback: in readback, source: source), recorder: recorder);
    }
    private readonly struct CaptureSink(ShaderPipelineRenderNode node) : IRecordSink {
        public void Barrier(ShaderPipelineBarrier barrier, RuntimeResource resource, int instance) {
            if (barrier.Kind != ShaderPipelineBarrierKind.None) {
                node.m_emitOps.Add(item: new EmitOp { Barrier = barrier, Target = node.BarrierTarget(barrier: barrier, instance: instance, resource: resource) });
            }
        }
        public void Copy(in RenderGraphBufferReadback readback, IGpuBuffer source) =>
            node.m_emitOps.Add(item: CopyOf(readback: in readback, source: source));
    }
    // A readback's copy as a command: its buffers' handles and its range.
    private static EmitOp CopyOf(in RenderGraphBufferReadback readback, IGpuBuffer source) => new() {
        Copies = true,
        DestinationOffsetBytes = readback.DestinationOffsetBytes,
        SizeBytes = readback.SizeBytes,
        Source = source.BufferHandle,
        SourceOffsetBytes = readback.SourceOffsetBytes,
        Target = readback.Destination.BufferHandle,
    };

    // The image or buffer a barrier names, resolved now: a history cursor a later pass's decision moves must not move the
    // barrier with it.
    private nint BarrierTarget(ShaderPipelineBarrier barrier, RuntimeResource resource, int instance) => barrier.Kind switch {
        ShaderPipelineBarrierKind.Image => ResolveImage(resource, resource.Spec.Name, instance).ImageHandle,
        ShaderPipelineBarrierKind.Buffer => ResolveBuffer(resource, resource.Spec.Name, instance).BufferHandle,
        _ => 0,
    };
    private static void EmitBarrier(ShaderPipelineBarrier barrier, nint target, nint command, IGpuRecorder recorder) {
        switch (barrier.Kind) {
            case ShaderPipelineBarrierKind.Image:
                recorder.TransitionImageLayout(command, target, barrier.OldLayout, barrier.NewLayout, barrier.SourceAccess, barrier.DestinationAccess,
                    barrier.SourceStage, barrier.DestinationStage);
                break;
            case ShaderPipelineBarrierKind.Buffer:
                recorder.TransitionBuffer(command, target, barrier.SourceAccess, barrier.DestinationAccess, barrier.SourceStage, barrier.DestinationStage);
                break;
        }
    }
    private static void EmitCopy(in EmitOp op, nint command, IGpuRecorder recorder) {
        recorder.CopyBuffer(commandBufferHandle: command, destinationBufferHandle: op.Target,
            sourceBufferHandle: op.Source, sizeBytes: op.SizeBytes, sourceOffsetBytes: op.SourceOffsetBytes,
            destinationOffsetBytes: op.DestinationOffsetBytes);
        GpuReadbackCopy.MakeHostVisible(recorder: recorder, commandBuffer: command, destinationBufferHandle: op.Target);
    }

    // Starts a frame's walk over its passes: the slot's first list is the first serial list, and lanes are cut only when
    // the runtime offers more than one and nothing the walk records must precede every pass (an initialization's clears).
    private void BeginEmissions(nint command) {
        // The last frame's arguments are let go, so no emission holds a buffer its graph has since retired.
        Array.Clear(array: m_emitArguments, index: 0, length: Math.Min(val1: m_emissions.Count, val2: m_emitArguments.Length));
        m_emissions.Clear();
        m_emitOps.Clear();
        m_segments.Clear();
        m_emitBlockBytes = 0;
        EmitsApart = false;
        m_laneCount = 0;
        m_passesRecordedSerially = 0;
        m_serialList = command;
        m_segments.Add(item: new FrameSegment(Extra: -1, List: command, RunCount: 0, RunStart: 0));
        ForgetJoint();
        // A run the runtime may join with other instances' is queued whatever the threads, since the joint's gain is
        // on the queue, not in the recording.
        m_lanesEnabled = (((EmitLaneLimit > 1) || JoinsRun) && !m_initializationPending);
        ArrayCapacity.EnsureLength(array: ref m_passEmitTicks, required: m_passes.Length);
    }
    // The list a pass that is not emitted apart records into: the current serial list, or a new one after a run.
    private nint SerialList(int slot) {
        if (m_serialList != 0) {
            return m_serialList;
        }

        var (list, extra) = BeginExtraList(slot: slot);

        m_segments.Add(item: new FrameSegment(Extra: extra, List: list, RunCount: 0, RunStart: 0));
        m_serialList = list;
        return list;
    }
    // Takes the slot's next further command pool and begins its list, for the walk's own serial list.
    private (nint List, int Extra) BeginExtraList(int slot) {
        var (list, extra) = TakeExtraList(slot: slot);

        m_device.Services.Recorder.BeginCommandBuffer(commandBufferHandle: list);
        m_recording.MarkOpen(extra: extra);
        return (list, extra);
    }
    // Takes the slot's next further command pool, creating it the first time a frame needs this many lists, leaving its
    // list unbegun: a lane that records into it begins it on its own thread (EmitLane), so the walk spends no reset on
    // it. The further lists are begun uncounted: how many a frame takes follows the lanes' measured weights, which the
    // ledger's deterministic counts must not, so render.record.lists counts them instead.
    private (nint List, int Extra) TakeExtraList(int slot) {
        var lists = m_slots[slot].Lists;
        var extra = m_recording.ExtraCount;

        if (extra == lists.Count) {
            lists.Add(item: CommandsOf(gpu: m_gpu, list: (extra + 1), owner: m_name, slot: slot));
        }

        var list = lists[extra].CommandBufferHandle;

        m_recording.TakeExtra(list: list);
        return (list, extra);
    }
    // Queues an emitter pass, decided by DecidePackage, into the run the walk is in, opening one after a serial list.
    private void QueueEmission(in PassEmission emission, IGpuBuffer? arguments) {
        if (emission.Apart) {
            QueueApart(arguments: arguments, emission: in emission);
            return;
        }
        // A run opens after a serial list, which an emission's own list is not.
        if ((m_serialList == 0) && (m_segments[^1].RunCount == 0)) {
            _ = SerialList(slot: m_open.Job.Slot);
        }
        if (m_serialList != 0) {
            var serial = m_segments[^1];

            m_segments[^1] = serial with { RunStart = m_emissions.Count };
            m_serialList = 0;
        }
        ArrayCapacity.EnsureLength(array: ref m_emitArguments, required: (m_emissions.Count + 1));
        m_emitArguments[m_emissions.Count] = arguments;
        m_emissions.Add(item: emission);
        m_segments[^1] = m_segments[^1] with { RunCount = (m_segments[^1].RunCount + 1) };
    }
    /// <summary>Gets whether the open frame's recording queued an emission into a list of its own
    /// (<see cref="IRenderGraphPackageEmitter.EmitsApart"/>), so no joint holds the node's emissions.</summary>
    internal bool EmitsApart { get; private set; }

    // Queues an emission apart: one stage in a list of its own, which its lane begins, records and ends beside the
    // node's other lanes. The serial list before it ends here, and whatever the walk records next opens another. A node
    // with such a lane leaves no run to a joint (LeaveRunToJoint), which is what lets the runtime cut a wave at it
    // (RenderGraphRuntime.EmissionCut).
    private void QueueApart(in PassEmission emission, IGpuBuffer? arguments) {
        var slot = m_open.Job.Slot;
        var stage = m_emissions.Count;

        EmitsApart = true;
        if (m_serialList != 0) {
            EndRecordedList(command: m_serialList);
            m_serialList = 0;
        }
        ArrayCapacity.EnsureLength(array: ref m_emitArguments, required: (stage + 1));
        m_emitArguments[stage] = arguments;
        m_emissions.Add(item: emission);

        var (list, extra) = TakeExtraList(slot: slot);

        m_segments.Add(item: new FrameSegment(Extra: extra, List: list, RunCount: 0, RunStart: 0));
        AddLane(begins: true, count: 1, extra: extra, first: stage, list: list, members: null, memberCount: 1);
    }
    // Reserves a pass block's copy for an emission. It holds whatever an earlier frame's block left: FillPassBlock
    // writes every byte of it before anything reads one.
    private Span<byte> ReserveEmitBlock(int bytes, out int start) {
        start = m_emitBlockBytes;
        ArrayCapacity.EnsureLength(array: ref m_emitBlocks, required: (start + bytes));
        m_emitBlockBytes += bytes;

        return m_emitBlocks.AsSpan(start: start, length: bytes);
    }
    // Decides an emitter pass in the walk: everything RecordPackage does but record, which its emission does on its lane.
    private void DecidePackage(RuntimePass pass, int index, int slot, bool clearsCounters) {
        var emitter = ((IRenderGraphPackageEmitter)pass.Package!);
        var region = pass.PassRegion!;
        var passBlock = ReserveEmitBlock(bytes: checked((int)region.ByteCount), start: out var blockStart);
        var sink = new CaptureSink(node: this);
        var preStart = m_emitOps.Count;

        ResolvePackagePorts(pass: pass, slot: slot);
        FillPassBlock(block: passBlock, pass: pass);

        var mayStandIn = MayStandIn(pass: pass, slot: slot);
        var emission = new PassEmission {
            BlockLength = passBlock.Length,
            BlockStart = blockStart,
            ClearsCounters = clearsCounters,
            MayStandIn = mayStandIn,
            Pass = index,
            PreStart = preStart,
        };

        if (mayStandIn && (pass.Package is not IRenderGraphPackageReadback) && emitter.DrawsNothing(passBlock: passBlock)) {
            RecordAccessBarriers(pass: pass, readsOnly: true, sink: ref sink, slot: slot);
            _ = region.Write(bytes: passBlock, offset: 0);
            region.Flush(slot: slot);
            ApplyOutcome(outcome: RenderGraphPackageOutcome.DrewNothing, pass: pass, slot: slot);
            QueueEmission(arguments: null, emission: emission with { PreCount = (m_emitOps.Count - preStart), PostStart = m_emitOps.Count });
            return;
        }
        RecordAccessBarriers(pass: pass, readsOnly: false, sink: ref sink, slot: slot);

        // Resolved now, as the access's barrier was: a later pass's decision may turn the history the arguments are in.
        var arguments = PackageArgumentsOf(pass: pass, slot: slot);
        var preEnd = m_emitOps.Count;
        var outcome = emitter.Decide(recording: RecordingOf(arguments: arguments, command: 0, emission: in emission, passBlock: passBlock, reads: Reads, slot: slot));

        RecordPackageReadback(pass: pass, sink: ref sink, slot: slot);
        _ = region.Write(bytes: passBlock, offset: 0);
        region.Flush(slot: slot);
        ApplyOutcome(outcome: outcome, pass: pass, slot: slot);
        pass.Drew = (outcome == RenderGraphPackageOutcome.Drew);
        QueueEmission(arguments: arguments, emission: emission with {
            Apart = (pass.Drew && emitter.EmitsApart),
            Emits = pass.Drew,
            PostCount = (m_emitOps.Count - preEnd),
            PostStart = preEnd,
            PreCount = (preEnd - preStart),
        });
    }
    // The recording a package pass's recorder decides or emits with. An emission's carries the pass block's copy, no
    // external reads (its decision took what it samples) and the frame's leases only for the decision. Where the pass's
    // kernels count is the same for the decision and the emission: a frame fixes it before its first pass
    // (WorkCountersOf).
    private RenderGraphPackageRecording RecordingOf(nint command, in PassEmission emission, IGpuBuffer? arguments, Span<byte> passBlock, RenderGraphExternalReads? reads, int slot, IGpuRecorder? recorder = null) {
        var pass = m_passes[emission.Pass];

        return new RenderGraphPackageRecording(
            Arguments: arguments,
            CommandBuffer: command,
            Context: m_open.Context,
            FrameHeight: m_height,
            FrameWidth: m_width,
            Height: pass.Height,
            Inputs: pass.PackageInputs![m_portTurn],
            Leases: m_frameLeases,
            MayStandIn: emission.MayStandIn,
            Outputs: pass.PackageOutputs![m_portTurn],
            PassBlock: passBlock,
            Reads: reads,
            Recorder: recorder ?? m_gpu.Recorder,
            RenderHeight: m_renderHeight,
            RenderWidth: m_renderWidth,
            Slot: slot,
            UnreadFrames: UnreadFrames,
            Width: pass.Width,
            WorkCounters: WorkCountersOf(pass: pass, slot: slot),
            WorkDetailRow: pass.WorkDetailRow
        );
    }
    // Ends the walk: cuts each run into lanes and lays the frame's lists out in submission order, then returns the list
    // the frame's tail (region copies aside, the preview, the outputs and the timings) records into: the last serial list,
    // or a new one after a closing run.
    private nint PlanEmissions(int slot, List<nint> commands) {
        var tail = SerialList(slot: slot);

        if (LeaveRunToJoint(commands: commands)) {
            return tail;
        }

        var lanes = 0;

        foreach (var segment in m_segments) {
            if (segment.RunCount > 0) { lanes++; }
        }

        var budget = Math.Max(val1: EmitLaneLimit, val2: lanes);
        var total = 0L;

        foreach (var emission in m_emissions) {
            if (!emission.Apart) { total += m_passEmitTicks[emission.Pass]; }
        }

        var target = Math.Max(val1: (total / budget), val2: MinLaneTicks);

        foreach (var segment in m_segments) {
            if (segment.RunCount == 0) {
                commands.Add(item: segment.List);
                continue;
            }
            CutRun(segment: segment, slot: slot, target: target, commands: commands);
        }
        return tail;
    }
    // Cuts one run into lanes of about `target` weight each, its first lane continuing the serial list before it.
    private void CutRun(FrameSegment segment, int slot, long target, List<nint> commands) {
        var weights = CutWeights(count: segment.RunCount);

        for (var at = 0; (at < segment.RunCount); at++) {
            weights[at] = m_passEmitTicks[m_emissions[(segment.RunStart + at)].Pass];
        }

        var count = PartitionRuns.CutByWeight(ends: m_cutEnds, limit: EmitLaneLimit, target: target, weights: weights);
        var first = 0;

        for (var lane = 0; (lane < count); lane++) {
            var (list, extra) = ((lane == 0) ? (segment.List, segment.Extra) : TakeExtraList(slot: slot));

            commands.Add(item: list);
            AddLane(begins: (lane != 0), count: (m_cutEnds[lane] - first), extra: extra, first: (segment.RunStart + first), list: list, members: null, memberCount: 1);
            first = m_cutEnds[lane];
        }
    }
    // The cut's scratch for `count` items: their weights, to fill, and room for the runs' ends.
    private Span<long> CutWeights(int count) {
        ArrayCapacity.EnsureScratch(array: ref m_cutWeights, required: count);
        ArrayCapacity.EnsureScratch(array: ref m_cutEnds, required: count);
        return m_cutWeights.AsSpan(start: 0, length: count);
    }
    private long[] m_cutWeights = [];
    private int[] m_cutEnds = [];
    // Adds a lane over stages `first` to `first + count - 1`: of this node's emissions, or of every member's joined run.
    private void AddLane(int first, int count, nint list, int extra, bool begins, ShaderPipelineRenderNode[]? members, int memberCount) {
        if (m_laneCount == m_lanes.Count) { m_lanes.Add(item: new EmissionLane()); }

        var lane = m_lanes[m_laneCount++];

        lane.First = first;
        lane.Count = count;
        lane.Members = members;
        lane.MemberCount = memberCount;
        lane.List = list;
        lane.Extra = extra;
        lane.Begins = begins;
        lane.Emitted = false;
        lane.Ticks = 0L;
        lane.Error = null;
        lane.Passes = 0;
        lane.Weight = 0L;

        var self = this;

        foreach (var member in LaneMembers(lane: lane, self: ref self)) {
            for (var stage = first; (stage < Math.Min(val1: (first + count), val2: member.m_emissions.Count)); stage++) {
                lane.Passes++;
                lane.Weight += member.m_passEmitTicks[member.m_emissions[stage].Pass];
            }
        }
    }
    // The nodes whose emissions a lane holds: its joint's members, or this node alone.
    private static ReadOnlySpan<ShaderPipelineRenderNode> LaneMembers(EmissionLane lane, ref ShaderPipelineRenderNode self) =>
        ((lane.Members is { } members) ? members.AsSpan(start: 0, length: lane.MemberCount) : new ReadOnlySpan<ShaderPipelineRenderNode>(reference: ref self));

    // The lanes the open frame's recording left to emit, each a partition the runtime's fork runs.
    internal int EmitLanes => ((m_open.Pending && (m_open.Error is null)) ? m_laneCount : 0);
    // The passes one lane holds, and its weight by last frame's emissions, which the runtime orders its fork by.
    internal int LanePasses(int lane) => m_lanes[lane].Passes;
    internal long LaneWeight(int lane) => Math.Max(val1: m_lanes[lane].Weight, val2: 1L);
    // Emits one lane's stages into its list and ends the list, on any thread, beside the node's other lanes. It never
    // throws: what it throws is kept for EndFrame, which handles it as a failed recording.
    internal void EmitLane(int lane) {
        var held = m_lanes[lane];

        if (held.Emitted) { return; }
        held.Emitted = true;

        var started = Stopwatch.GetTimestamp();

        if (held.Begins) {
            // A list the lane never began is not open, so neither an end below nor an abandonment touches it.
            try {
                m_device.Services.Recorder.BeginCommandBuffer(commandBufferHandle: held.List);
                m_recording.MarkOpen(extra: held.Extra);
            } catch (Exception error) {
                held.Error = ExceptionDispatchInfo.Capture(source: error);
                held.Ticks = (Stopwatch.GetTimestamp() - started);
                return;
            }
        }
        try {
            var self = this;

            EmitStages(end: (held.First + held.Count), first: held.First, list: held.List, members: LaneMembers(lane: held, self: ref self));
        } catch (Exception error) {
            held.Error = ExceptionDispatchInfo.Capture(source: error);
        }
        try {
            m_device.Services.Recorder.EndCommandBuffer(commandBufferHandle: held.List);
            m_recording.CloseList(list: held.List, extra: held.Extra);
        } catch (Exception error) {
            held.Error ??= ExceptionDispatchInfo.Capture(source: error);
        }
        held.Ticks = (Stopwatch.GetTimestamp() - started);
    }
    // Emits stages `first` to `end - 1` of every member into one list, a stage at a time: each member's counter clear when
    // the stage is its frame's first recorded pass, then every member's planned barriers as one barrier run, every
    // member's opening timestamp, each member's emission inside its debug group with its closing timestamp, and every
    // member's readback copies. A member takes part in the stages its emissions reach. Each member's own commands keep
    // RecordPasses' order (barriers, emission, readbacks, then the next pass's barriers), so one member alone emits its
    // passes as they were decided; members together share each stage's barrier run, so no member's barrier separates
    // another member's emissions of the stage and the queue runs those emissions side by side. That is sound only for
    // members that write nothing another member reads or writes, which the runtime's joint holds
    // (RenderGraphRuntime.Joints.cs). The opening timestamps all precede the stage's emissions, so a member's timed span
    // starts where the stage's work starts rather than where the member before it ended.
    private static void EmitStages(ReadOnlySpan<ShaderPipelineRenderNode> members, int first, int end, nint list) {
        // A barrier run is the backend's, keyed by the list, so every member's barriers join the one the leader opens.
        var barriers = members[0].m_gpu.Recorder;

        for (var stage = first; (stage < end); stage++) {
            var barred = false;

            foreach (var member in members) {
                if (stage < member.m_emissions.Count) {
                    member.EmitClear(list: list, stage: stage);
                    barred |= (member.m_emissions[stage].PreCount > 0);
                }
            }
            if (barred) {
                barriers.BeginBarriers(commandBufferHandle: list);
                try {
                    foreach (var member in members) {
                        if (stage < member.m_emissions.Count) { member.EmitOps(after: false, list: list, stage: stage); }
                    }
                } finally {
                    barriers.EndBarriers(commandBufferHandle: list);
                }
            }
            foreach (var member in members) {
                if (stage < member.m_emissions.Count) { member.EmitOpening(list: list, stage: stage); }
            }
            foreach (var member in members) {
                if (stage < member.m_emissions.Count) { member.EmitBody(list: list, stage: stage); }
            }
            foreach (var member in members) {
                if (stage < member.m_emissions.Count) { member.EmitOps(after: true, list: list, stage: stage); }
            }
        }
    }
    // The frame's kernel counters' clear, ahead of the frame's first recorded pass.
    private void EmitClear(nint list, int stage) {
        if (m_emissions[stage].ClearsCounters) {
            m_passes[0].KernelCounters!.RecordClear(commandBuffer: list, recorder: m_gpu.Recorder, slot: m_open.Job.Slot);
        }
    }
    // A decided pass's planned barriers (before its emission) or its readback copies and their barriers (after), counted
    // under its pass.
    private void EmitOps(nint list, int stage, bool after) {
        var emission = m_emissions[stage];
        var (start, count) = (after ? (emission.PostStart, emission.PostCount) : (emission.PreStart, emission.PreCount));

        if (count == 0) { return; }

        m_work.EnterLane(pass: emission.Pass);
        try { WriteOps(list, start, count); }
        finally { m_work.LeaveLane(); }
    }

    private void WriteOps(nint list, int start, int count) {
        var recorder = m_gpu.Recorder;
        var ops = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_emitOps).Slice(start: start, length: count);
        foreach (ref readonly var op in ops) {
            if (op.Copies) {
                EmitCopy(command: list, op: in op, recorder: recorder);
            } else {
                EmitBarrier(barrier: op.Barrier, command: list, recorder: recorder, target: op.Target);
            }
        }
    }
    // A decided pass's opening timestamp.
    private void EmitOpening(nint list, int stage) {
        var pass = m_emissions[stage].Pass;

        m_work.EnterLane(pass: pass);
        try {
            BeginTiming(command: list, pass: pass, slot: m_open.Job.Slot);
        } finally {
            m_work.LeaveLane();
        }
    }
    // A decided pass's emission, inside its debug group, and its closing timestamp; times the emission for the next
    // frame's cut.
    private void EmitBody(nint list, int stage) {
        var begun = Stopwatch.GetTimestamp();
        var emission = m_emissions[stage];
        var pass = m_passes[emission.Pass];
        var recorder = m_gpu.Recorder;
        var slot = m_open.Job.Slot;

        m_work.EnterLane(pass: emission.Pass);
        try {
            recorder.BeginDebugGroup(commandBufferHandle: list, label: pass.Label);
            if (emission.Emits) {
                ((IRenderGraphPackageEmitter)pass.Package!).Emit(recording: RecordingOf(
                    arguments: m_emitArguments[stage],
                    command: list,
                    emission: in emission,
                    passBlock: m_emitBlocks.AsSpan(start: emission.BlockStart, length: emission.BlockLength),
                    reads: null,
                    slot: slot
                ));
            }
            EndTiming(command: list, mark: false, pass: emission.Pass, slot: slot);
            recorder.EndDebugGroup(commandBufferHandle: list);
        } finally {
            m_work.LeaveLane();
        }
        m_passEmitTicks[emission.Pass] = (Stopwatch.GetTimestamp() - begun);
    }
    // Emits every lane the runtime did not, inline, so a frame ended outside a runtime's wave commits whole.
    private void EmitOwedLanes() {
        for (var lane = 0; (lane < m_laneCount); lane++) {
            EmitLane(lane: lane);
        }
    }
    // The first failure a lane kept, by lane order, or null.
    private ExceptionDispatchInfo? LaneError() {
        for (var lane = 0; (lane < m_laneCount); lane++) {
            if (m_lanes[lane].Error is { } error) { return error; }
        }
        return null;
    }
    // The open frame's lanes' summed emission time and its longest lane, once they have all run.
    private (long Sum, long Longest) LaneTicks() {
        var (sum, longest) = (0L, 0L);

        for (var lane = 0; (lane < m_laneCount); lane++) {
            sum += m_lanes[lane].Ticks;
            longest = Math.Max(val1: longest, val2: m_lanes[lane].Ticks);
        }
        return (sum, longest);
    }
}
