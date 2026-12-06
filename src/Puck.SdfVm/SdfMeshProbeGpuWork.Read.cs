using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

internal sealed partial class SdfMeshProbeGpuWork {
    // An exclusive query copies at most ReadRecordLimit records under the same scene and publication admission as a relight.
    // CopyToReadback orders both device sources and the slot scratch; completion owns and releases the readback.
    // Every copy reads one generation: the read runs alone, after the last publish step recorded (m_feedbackGeneration) and
    // before the next, and a step is the only writer of either source's words a read copies (RecordPublish).
    private void RecordRead(Job query, in SdfGpuWorkRecording recording) {
        var slots = query.RecordSlots!;

        query.Generation = m_feedbackGeneration;
        var bytes = (ulong)(slots.Length * ReadRecordWords + 1) * sizeof(uint);
        var result = recording.DeviceBuffer("records", bytes, GpuBufferUsage.Storage, GpuBufferSizing.Exact);
        recording.ReserveReadback(bytes);
        var recorder = recording.Recorder;
        var command = recording.CommandBuffer;
        var feedback = m_feedback!.Buffer(0);
        var cache = m_hitCache.Buffer!;
        var listPlane = SdfMeshIrradianceProbe.ListPlaneWord(slots: (query.VolumeWords / SdfMeshIrradianceProbe.ProbeWords));
        recorder.TransitionBuffer(command, result.BufferHandle, GpuAccess.None, GpuAccess.CopyWrite, GpuStage.TopOfPipe, GpuStage.Transfer);
        recorder.ClearStorageBuffer(command, result.BufferHandle, bytes);
        // The copies below write the words the clear wrote: on Vulkan the fill's own barrier hands its writes only to
        // compute, and on Direct3D 12 a buffer clear is ordered by the transition after it, so the clear and the copies
        // are ordered here.
        recorder.TransitionBuffer(command, result.BufferHandle, GpuAccess.TransferWrite, GpuAccess.CopyWrite, GpuStage.Transfer, GpuStage.Transfer);
        recorder.TransitionBuffer(command, feedback.BufferHandle, GpuAccess.ShaderRead, GpuAccess.TransferRead, SdfWorldTables.TableReaders, GpuStage.Transfer);
        recorder.TransitionBuffer(command, cache.BufferHandle, GpuAccess.ShaderRead, GpuAccess.TransferRead, GpuStage.ComputeShader, GpuStage.Transfer);
        for (var i = 0; i < slots.Length; i++) {
            if (slots[i] < 0) { continue; }
            var destination = (ulong)i * ReadRecordWords * sizeof(uint);
            recorder.CopyBuffer(command, feedback.BufferHandle, result.BufferHandle, (ulong)SdfMeshIrradianceProbe.ProbeWords * sizeof(uint),
                (ulong)slots[i] * SdfMeshIrradianceProbe.ProbeWords * sizeof(uint), destination + SdfMeshProbeRelight.OutputWords * sizeof(uint));
            recorder.CopyBuffer(command, feedback.BufferHandle, result.BufferHandle, (ulong)SdfMeshIrradianceProbe.LightWords * sizeof(uint),
                ((ulong)listPlane + ((ulong)slots[i] * SdfMeshIrradianceProbe.LightWords)) * sizeof(uint), destination + ReadListWord * sizeof(uint));
            if (query.CacheSlots.Span[i] == uint.MaxValue) { continue; }
            recorder.CopyBuffer(command, cache.BufferHandle, result.BufferHandle, (ulong)SdfMeshProbeRelight.OutputWords * sizeof(uint),
                ((ulong)query.CacheSlots.Span[i] * SdfMeshProbeRelight.CacheWords + SdfMeshProbeRelight.CacheResultWord) * sizeof(uint), destination);
        }
        recorder.TransitionBuffer(command, feedback.BufferHandle, GpuAccess.TransferRead, GpuAccess.ShaderRead, GpuStage.Transfer, SdfWorldTables.TableReaders);
        recorder.TransitionBuffer(command, cache.BufferHandle, GpuAccess.TransferRead, GpuAccess.ShaderRead, GpuStage.Transfer, GpuStage.ComputeShader);
        recording.CopyToReadback(result, bytes);
    }
}
