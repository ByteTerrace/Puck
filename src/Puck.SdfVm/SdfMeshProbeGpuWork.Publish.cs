using System.Diagnostics;
using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>One accepted generation of an irradiance volume's publication: the rows of one relight batch the volume
/// accepted (<see cref="SdfMeshIrradiance"/>'s <c>Accept</c>), which the probe service makes visible on the device in one
/// step (<see cref="SdfMeshProbeGpuWork"/>'s <c>RecordPublish</c>). The volume fills it under its gate as it accepts and
/// never writes it again; the service reads it on the recording thread and hands it back as the step completes.</summary>
internal sealed class SdfMeshProbePublishStep {
    /// <summary>The publication the rows were accepted under (<see cref="SdfMeshIrradiance"/>'s <c>m_publication</c>).</summary>
    internal int Publication;
    // The withdrawal count captured with the relight, valid through completion.
    internal int Withdrawals;
    /// <summary>The generation the step makes the device show: one more than the step before it, from one in each
    /// publication.</summary>
    internal long Generation;
    /// <summary>The stage the batch's relights filled (<see cref="SdfMeshProbeGpuWork.Stages"/>).</summary>
    internal int Stage;
    /// <summary>The batch's rows.</summary>
    internal int Count;
    /// <summary>The volume's record words, which place its list plane.</summary>
    internal int VolumeWords;
    /// <summary>The hit slots the hit cache was sized for when the rows were relit.</summary>
    internal uint HitCapacity;
    /// <summary>Each row's volume slot, or a negative value for a row the volume did not accept, which publishes
    /// nothing; at least <see cref="Count"/> long.</summary>
    internal int[] Destinations = [];
    /// <summary>Each row's hit slot, whose cached result the row's relight output replaces; at least <see cref="Count"/>
    /// long.</summary>
    internal uint[] HitSlots = [];
    /// <summary>The tables the step keys its rows' occluded-light masks under.</summary>
    internal SdfMeshProbeLightTables? LightTables;
    /// <summary>The first slot of each level in the volume, and past the last level, the slots in all.</summary>
    internal readonly int[] LevelFirst = new int[SdfMeshIrradianceProbe.Levels + 1];
    /// <summary>Whether an accepted row moved past the convergence bound.</summary>
    internal bool Moved;
    /// <summary>Whether an accepted row was traced.</summary>
    internal bool Traced;
    /// <summary>Whether an accepted row is a retrace of a cell its slot already held.</summary>
    internal bool Retraced;
}

internal sealed partial class SdfMeshProbeGpuWork {
    // The origins of a publish step's job: a step reads none, and its call is one row of no words.
    private static readonly Vector4[] StepRow = new Vector4[1];
    // A publish step handed back before any of it reached the queue (Abandon), which the next take offers before every
    // pending query. Under the gate.
    private Job? m_retry;

    // Publishes one accepted generation: scatters the step's accepted rows from their stage into the feedback volume, its
    // list plane and the hit cache's results, and keys their occluded-light masks, in one submission.
    //
    // Invariant: the device shows, to every view, relight, camera sample and record read, exactly the generations the
    // volume accepted, whole and in order. This door and its job enforce it:
    // - nothing else writes what readers see: a relight writes its stage, a trace a fresh hit slot no cell owns, and
    //   RecordPublish alone the records, lists, masks and cached results;
    // - a step runs only as the generation after the one the table shows (TryTakeStep), so none is skipped or repeated;
    // - a step that will not run ends its publication (Lose): the volume keeps nothing it accepted under it, and the table
    //   is retired with it.
    // The step is a call of one part on the coordinator's ordered door (m_open, Fill), so it reaches the queue after every
    // part of every call begun before it and before every call begun after it. It answers no rows, so it takes no entry
    // of the window. TryFinish finishes it once it has run, and Answered throws where it was cancelled.
    internal Call Publish(SdfMeshIrradianceScene scene, SdfMeshProbePublishStep step, Answers answer) {
        var call = new Call(Count: 1, Next: _ => new Job(scene.Acquire(), StepRow) { Step = step, Publication = step.Publication, VolumeWords = step.VolumeWords },
            Parts: answer.Parts, RowWords: 0, Rows: answer.Rows) { Unwindowed = true };

        m_open.Enqueue(item: call);
        Fill();
        return call;
    }

    // Takes the head publish step, or cancels it, ending its publication, where it can no longer run: its publication
    // ended, its table, hit cache or stage is not the one its rows were relit for, or it is not the next generation.
    // It asks for no scene: it copies what its batch already computed. Under the gate.
    private bool TryTakeStep(Job pending, SdfMeshProbePublishStep step, SdfGpuWorkAllowance allowance, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out object? job, out double estimatedSeconds) {
        job = null;
        estimatedSeconds = 0;
        if (!m_volume.KeepsGpuPublication(publication: step.Publication, withdrawals: step.Withdrawals) || !Stands(step: step)) {
            Unqueue(pending: pending);
            m_waiting = null;
            m_feedbackRefusedAt = null;
            Cancel(job: pending);
            if (m_pending.Count > 0) { m_tables.GpuWork.Wake(); }
            return Refused(reason: "cancelled");
        }
        // A step scatters each of its rows, and one under tables the masks were not keyed under rebuilds the masks of each
        // level whose table changed (RecordLights): a unit a slot, as its completion measures them.
        pending.Rays = (step.Count + KeyedSlotsOf(tables: step.LightTables));

        var price = m_publishRate.SecondsOf(units: pending.Rays);

        if (!allowance.Admits(seconds: price)) {
            estimatedSeconds = price;
            m_refusedPrice += price;
            m_refusedRoom += allowance.Seconds;
            return Refused(reason: "allowance");
        }
        Unqueue(pending: pending);
        m_waiting = null;
        m_feedbackRefusedAt = null;
        m_takeRefusal = "taken";
        m_inFlight++;
        pending.TakenAt = Stopwatch.GetTimestamp();
        pending.Price = price;
        pending.TakenFrame = m_tables.GpuWork.FramesPassed;
        pending.Serial = Admit();
        job = pending;
        estimatedSeconds = price;
        return true;
    }
    private void Unqueue(Job pending) {
        if (ReferenceEquals(objA: m_retry, objB: pending)) { m_retry = null; } else { _ = m_pending.Dequeue(); }
    }
    // Whether everything a step copies between stands as its rows were relit for it: the feedback table of its size and
    // publication, cleared and showing the generation before the step's; the hit cache of its capacity; and its stage,
    // holding its rows. Under the gate.
    private bool Stands(SdfMeshProbePublishStep step) =>
        ((m_feedback is not null) && (m_feedbackWords == step.VolumeWords) && (m_feedbackPublication == step.Publication) && !m_feedbackClearOwed &&
            (step.Generation == (m_feedbackGeneration + 1L)) &&
            !m_hitCacheOwed && (m_hitCache.Buffer is not null) && !m_hitCache.NeedsFit(bytes: HitCacheBytes(capacity: step.HitCapacity)) &&
            (m_stages[step.Stage].Buffer is not null) && !m_stages[step.Stage].NeedsFit(bytes: BatchOutputBytes(probes: step.Count)));
    // Ends the publication a step that will not run was accepted under, so nothing the volume holds names a generation
    // the device never showed. Under the gate, which the volume's is taken under.
    private void Lose(SdfMeshProbePublishStep step) => m_volume.LosePublication(publication: step.Publication);

    // Records a publish step: its scatters (RecordScatters), then its masks (RecordLights). Every buffer the step holds is
    // asked for before anything is recorded, so a step the device has no room for is handed back whole, and offered again
    // before any other query (Abandon). The mask kernel runs over the slot's relight set, which a step fills with what the
    // kernel reads and, at the bindings it does not, buffers that stand.
    private void RecordPublish(Job query, in SdfGpuWorkRecording recording) {
        var step = query.Step!;
        var set = m_slots[recording.Slot].RelightSet;
        var layout = SdfWorldInterfaces.ProbeRelightLayout;
        var keys = !ReferenceEquals(objA: step.LightTables, objB: m_lightsKeyed);
        var slots = recording.HostBuffer(part: "light-slots", bytes: ((ulong)(step.Count + 1) * sizeof(uint)), usage: GpuBufferUsage.Storage, sizing: GpuBufferSizing.Fit);
        var keyed = (keys ? recording.HostBuffer(part: "light-tables", bytes: ((ulong)step.LightTables!.Words.Length * sizeof(uint)), usage: GpuBufferUsage.Storage, sizing: GpuBufferSizing.Fit) : null);
        var unread = recording.DeviceBuffer(part: "hits", bytes: 16UL, usage: GpuBufferUsage.Storage, sizing: GpuBufferSizing.Fit);

        recording.ReserveReadback(bytes: sizeof(uint));
        FitLights(bytes: ((ulong)(keys ? step.LightTables!.TotalWords : SdfMeshProbeLightMasks.HeaderWords) * sizeof(uint)));

        var feedback = m_feedback!.Buffer(0);
        var cache = m_hitCache.Buffer!;
        var lights = m_lights.Buffer!;

        Bind(name: SdfKernelInterfaces.ProbeScene, buffer: (m_sceneStore?.Buffer ?? m_tables.DummyBuffer), stride: 4);
        Bind(name: SdfWorldPackage.MeshRegion, buffer: m_tables.DummyBuffer, stride: 4);
        Bind(name: SdfKernelInterfaces.ProbeOrigins, buffer: m_directions, stride: 16);
        Bind(name: SdfKernelInterfaces.ProbeDirections, buffer: m_directions, stride: 16);
        Bind(name: SdfKernelInterfaces.ProbeHitsWritten, buffer: unread, stride: 4, written: true);
        Bind(name: SdfKernelInterfaces.ProbeInput, buffer: slots, stride: 4);
        Bind(name: SdfKernelInterfaces.ProbeLighting, buffer: m_directions, stride: 16);
        Bind(name: SdfWorldPackage.MeshIrradiance, buffer: feedback, stride: 4);
        Bind(name: SdfKernelInterfaces.ProbeWorkWritten, buffer: unread, stride: 4, written: true);
        Bind(name: SdfKernelInterfaces.ProbeWork, buffer: unread, stride: 4);
        Bind(name: SdfKernelInterfaces.ProbeCacheWritten, buffer: cache, stride: 4, written: true);
        Bind(name: SdfKernelInterfaces.ProbeCache, buffer: cache, stride: 4);
        Bind(name: SdfKernelInterfaces.ProbeLightsWritten, buffer: lights, stride: 4, written: true);
        Bind(name: SdfKernelInterfaces.ProbeTrailingLightsWritten, buffer: (TrailingLights ?? lights), stride: 4, written: true);
        Bind(name: SdfKernelInterfaces.ProbeDestinations, buffer: slots, stride: 4);
        RecordScatters(command: recording.CommandBuffer, recorder: recording.Recorder, slot: recording.Slot, step: step);
        RecordLights(command: recording.CommandBuffer, keyedWords: keyed, query: query, recorder: recording.Recorder, set: set, slots: slots, step: step);
        // A step copies nothing back; it completes through an empty readback.
        recording.CopyToReadback(source: unread, bytes: 0UL);
        // Every read recorded from here on follows the step on the one queue, and reads its generation.
        m_feedbackGeneration = step.Generation;
        query.Recorded = true;

        void Bind(string name, IGpuBuffer buffer, uint stride, bool written = false) =>
            m_gpu.Bindings.WriteBuffer(binding: SdfKernelInterfaces.ResourceOf(layout, name).Binding, bufferHandle: buffer.BufferHandle, bufferSize: buffer.SizeBytes,
                descriptorSetHandle: set, elementStride: stride, kind: (written ? GpuBindingKind.ReadWriteBuffer : GpuBindingKind.ReadOnlyBuffer));
    }
    // Answers a publish step the device completed: the volume shows its generation (SdfMeshIrradiance.NotePublished)
    // before the coordinator that waits on the step goes on.
    private void CompletePublish(Job query, SdfMeshProbePublishStep step, SdfGpuWorkReadback readback) {
        readback.Release();
        if ((readback.GpuSeconds is { } seconds) && (query.Rays > 0L)) {
            if (readback.Measured) { m_publishRate.Observe(seconds: seconds, units: query.Rays); }
            m_volume.Counters.Add(SdfMeshIrradiance.GpuRelightNanoseconds, (long)(seconds * 1e9));
        }
        m_volume.Counters.Add(SdfMeshIrradiance.PublishSteps, 1);
        lock (m_gate) { Land(query: query); }
        query.Scene.Dispose();
        m_volume.NotePublished(step: step);
        query.Answer.SetResult(query.Result);
        WakeCoordinator(job: query);
    }
}
