using System.Runtime.InteropServices;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Hosting;

namespace Puck.Shaders;

// The node's work counters: the per-pass GPU work of its submissions, through IGpuWorkSource, and the GPU objects it
// created, through IWorkCounterSource.
//
// Every GPU service the node holds is wrapped once, in the constructor, by GpuWorkCounting over one ledger, so each
// call is counted where it is made and the node only says which pass it is in. Each pass is entered around its
// recording; the zero initialization recorded at the start of the first pass after an install or reset therefore
// counts in that pass. The preview and the output finalization are recorded outside every pass.
public sealed partial class ShaderPipelineRenderNode : IGpuWorkSource, IWorkCounterSource {
    private readonly GpuWorkLedger m_work;

    /// <summary>The submissions a <see cref="DemandKernelCounting"/> keeps the passes' kernels counting their own work
    /// for: long enough that a reader polling the counts every few seconds finds each sample counted, short enough that
    /// a frame outside a reading pays for none of it.</summary>
    public const int KernelCountingHold = 600;

    private long m_kernelCountingUntil;
    private long m_resetSubmission;
    private long m_revision;
    private long m_submissions;
    // Whether the frame being recorded has its counting passes add their work to their rows; set once per recording.
    private bool m_kernelCounting;

    /// <summary>Gets the identity of the last submission the node made before its most recent <see cref="Reset"/>, or
    /// zero when it was never reset. The nth submission since that reset has identity
    /// <c>ResetSubmission + n</c>, so a completed sample whose <see cref="GpuWorkSample.Submission"/> reaches it has
    /// counted at least n submissions since the reset.</summary>
    public long ResetSubmission => m_resetSubmission;
    /// <summary>Gets the revision the next submission's pass configuration is counted under: one after the first graph
    /// is installed, increasing by one per install, whether a reload or a resize; zero before any install.</summary>
    public long WorkRevision => m_revision;

    /// <summary>Asks the passes' kernels to count their own work (the steps, texels, shapes and rejected hits of each pass
    /// row) for the next <see cref="KernelCountingHold"/> submissions. A frame with no demand standing records every
    /// counting pass with <see cref="GpuKernelCounters.DisabledRow"/>, so its kernels skip counting uniformly and add
    /// nothing, and its sample reads <see cref="GpuWorkSample.KernelCountsIncluded"/> false; a reading that wants the
    /// counts demands them and reads again once a submission recorded under the demand completes. Named detail rows
    /// are not gated: a consumer that decides from them (the infinity views' demand) reads them every frame.</summary>
    public void DemandKernelCounting() =>
        Volatile.Write(location: ref m_kernelCountingUntil, value: (m_submissions + KernelCountingHold));

    /// <inheritdoc/>
    string IWorkCounterSource.Name =>
        m_work.Name;
    /// <inheritdoc/>
    ReadOnlySpan<WorkKind> IWorkCounterSource.WorkKinds =>
        GpuWork.LifetimeKinds;

    /// <inheritdoc/>
    bool IWorkCounterSource.TryRead(WorkKind kind, out long value) =>
        m_work.TryRead(
            kind: kind,
            value: out value
        );

    /// <inheritdoc/>
    /// <remarks>The passes are the installed graph's, labelled by pass name. A submission becomes available once the
    /// node finds its fence signaled through <see cref="PollReadbacks"/>, at the start of a produced frame, paused frames
    /// included, or waits on it. An install, a resize, a <see cref="Reset"/>, a device loss and disposal withdraw the
    /// sample until a later submission completes.</remarks>
    public bool TryReadCompleted(GpuWorkSample sample) =>
        m_work.TryReadCompleted(sample: sample);
    /// <inheritdoc/>
    public bool TryReadTransfers(out GpuTransferTotals totals) => m_work.TryReadTransfers(out totals);
    /// <summary>Reads completed work counters and timestamps without rendering or waiting, and folds the renders found
    /// complete into the summary <see cref="TakeCompletions"/> reads. The render runtime calls this on its frame thread
    /// for an instance whose latest image stands while it <see cref="OwesReadbacks"/>, so its last submission is read
    /// back after its fence signals even when it renders no further frames.</summary>
    public void PollReadbacks() {
        if (m_disposed) { return; }

        m_work.Poll();
        PollTimings();
        RetireSignaledReadbacks();
        FoldCompletions();
    }

    // A successful install, reload or resize withdraws old counters without draining in-flight submissions. Their
    // render completions remain pending independently, and the new passes count under a new revision.
    private void ConfigureWork() {
        m_work.Invalidate();
        m_revision++;
        m_work.Configure(
            passClasses: m_passClasses,
            passLabels: m_passLabels,
            revision: m_revision
        );
    }
    // Walks every pass in order inside its own ledger pass. A package pass whose recorder is an emitter is decided here and
    // emitted on a lane (ShaderPipelineRenderNode.Emission.cs); every other pass records here into the frame's current
    // serial list. A package pass that skips the frame (IRenderGraphPackageRecorder.Skips) records nothing and is counted as
    // skipped, never as a pass that ran and did no work. A pass that throws leaves its submission unsealed, so the partial
    // record is dropped rather than published under a pass that never finished. The kernel counters are cleared before the
    // first executed pass and copied behind the last, outside every pass. When all outputs stand or skip, no kernel could
    // count: the ledger's fresh zero rows need no GPU clear or readback. Returns the list the frame's tail records into,
    // having laid the frame's pass lists out in `commands` in submission order.
    private nint RecordPasses(nint command, in FrameContext context, int slot, List<nint> commands) {
        var passes = m_passes;
        var counters = ((passes.Length > 0)
            ? passes[0].KernelCounters
            : null);

        m_portTurn = ((int)(m_frame % ((ulong)PortTurns)));
        WriteFrameGroup(slot: slot);
        BeginEmissions(command: command);

        try {
            PrepareWorkDetails(context: in context, counters: counters, slot: slot);
            // A node with no counting pass has no kernel counts to miss. The rest count while a reading's demand stands,
            // and otherwise record only the named detail rows some consumer decides from; a frame with neither needs no
            // counter clear, copy or readback.
            m_kernelCounting = ((counters is null) || (m_submissions < Volatile.Read(location: ref m_kernelCountingUntil)));
            var countersNeeded = m_kernelCounting;

            // An indexed loop, not a predicate: every recording of every node asks, and a predicate's enumerator allocates.
            for (var index = 0; (!countersNeeded && (index < passes.Length)); index++) {
                countersNeeded = (passes[index].WorkDetailRow != 0u);
            }

            var countersWritten = false;
            var (recorded, stood, skipped) = (0, 0, 0);
            var (portsResolved, portsStood) = (m_portsResolved, m_portsStood);

            for (var index = 0; (index < passes.Length); index++) {
                var pass = passes[index];

                if (pass.Package?.Skips(context: in context) == true) {
                    SkipAccesses(
                        pass: pass,
                        slot: slot
                    );
                    SkippedCadence(pass: pass);
                    m_work.SkipPass(pass: index);
                    skipped++;

                    continue;
                }

                // Preparation sees the recording's acquired reads even when this pass's output cannot stand.
                var signature = pass.Package?.Signature(context: in context, reads: Reads);

                if (Stands(pass: pass, signature: signature)) {
                    NoteStoodOn(pass: pass);
                    SkipAccesses(pass: pass, slot: slot);
                    m_work.StandPass(pass: index);
                    pass.Package?.Stood();
                    stood++;
                    continue;
                }
                var clears = (!countersWritten && counters is not null && countersNeeded);

                countersWritten |= clears;
                if (m_lanesEnabled && (pass.Package is IRenderGraphPackageEmitter)) {
                    m_work.EnterPass(pass: index);
                    PrepareHistoryWrites(pass: pass);
                    DecidePackage(clearsCounters: clears, index: index, pass: pass, slot: slot);
                    MarkTimed(pass: index, slot: slot);
                } else {
                    var list = SerialList(slot: slot);

                    if (clears) {
                        counters!.RecordClear(commandBuffer: list, recorder: m_gpu.Recorder, slot: slot);
                    }
                    m_work.EnterPass(pass: index);
                    PrepareHistoryWrites(pass: pass);
                    m_gpu.Recorder.BeginDebugGroup(commandBufferHandle: list, label: pass.Label);
                    BeginTiming(command: list, pass: index, slot: slot);
                    Record(
                        command: list,
                        context: in context,
                        pass: pass,
                        slot: slot
                    );
                    EndTiming(command: list, pass: index, slot: slot);
                    m_gpu.Recorder.EndDebugGroup(commandBufferHandle: list);
                    m_passesRecordedSerially++;
                }
                m_work.LeavePass();
                RecordedCadence(pass: pass, signature: signature);
                pass.Recorded = true;
                recorded++;
            }
            RenderRecordWork.Process.Passes(recorded: recorded, skipped: skipped, stood: stood);
            RenderRecordWork.Process.Ports(resolved: (m_portsResolved - portsResolved), stood: (m_portsStood - portsStood));
            LastPassesRecorded = recorded;

            var tail = PlanEmissions(commands: commands, slot: slot);

            if (countersWritten && counters is not null) {
                counters.RecordCopy(
                    commandBuffer: tail,
                    recorder: m_gpu.Recorder,
                    slot: slot
                );
                m_work.ReadOnCompletion(
                    readback: counters,
                    slot: slot
                );
            }
            m_work.MarkKernelCounts(counted: m_kernelCounting);
            return tail;
        } catch {
            m_work.Invalidate();

            throw;
        }
    }
    private void ResetWork() {
        InvalidateCadence();
        m_work.Invalidate();
        m_resetSubmission = m_submissions;
    }
    // Every node submission goes through here, so m_submissions is the identity the counting submitter just sealed, and
    // a replaced graph retires against this count through the slot completion proof. The frame's leased images are
    // sampled by this submission, so the waits they carry are added to it here.
    // It hands the slot's lists over from the recording that began them (HandOverRecording).
    private void SubmitCounted(List<nint> commands, int slot) {
        var fence = m_slots[slot].Fence!;
        HandOverRecording();
        AddFrameWaits();
        m_gpu.QueueSubmitter.Submit(
            commandBufferHandles: CollectionsMarshal.AsSpan(list: commands),
            fence: fence
        );
        NoteCarried(fence: fence);
        RenderRecordWork.Process.Submitted(lists: commands.Count, commands: m_work.LastRecorded);
        m_submissions++;
        m_lastSubmissionFence = fence;
        NoteSubmitted(fence: fence);
        m_latestSlot = slot;
        m_slots[slot].Submission = m_submissions;
    }
}
