using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Maths;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

internal sealed partial class SdfMeshBakeGpuWork {
    // Geometry reads the same point buffer and writes the same output slot as the samplers.
    // These kernels do not walk a program. Fit their row costs independently of the field's instruction rate.
    private readonly SdfGpuWorkRate[] m_geometryRates = [
        new(priorSecondsPerUnit: 1e-9),
        new(priorSecondsPerUnit: 4e-9),
    ];

    private void RecordGeometry(SdfGeometryPackets.Packet packet, in SdfGpuWorkRecording recording) {
        var slot = m_slots[recording.Slot];
        var bytes = (ulong)packet.Output.Length * sizeof(uint);
        var points = recording.HostBuffer(bytes: (ulong)packet.Input.Length.CeilingDivide(4) * PointRowBytes, part: PointsPart, usage: GpuBufferUsage.Storage);
        var samples = recording.DeviceBuffer(bytes: bytes, part: SamplesPart, usage: GpuBufferUsage.Storage);
        points.Write<uint>(packet.Input.Span);
        SdfMeshBakeBlock.WriteGeometry(m_block, packet.Rows);
        slot.Block.Write<byte>(m_block);
        var dummy = m_tables.DummyBuffer;
        if (!ReferenceEquals(slot.PassMasks, dummy) || !ReferenceEquals(slot.PassSamples, samples)) {
            WritePassSets(slot, dummy, samples);
            slot.PassMasks = dummy;
            slot.PassSamples = samples;
        }
        slot.MaskOwner = null;
        slot.MaskProgram = null;
        var world = m_tables.BackgroundWorldSet(slot.Worlds, points, dummy);
        recording.Recorder.TransitionBuffer(commandBufferHandle: recording.CommandBuffer, bufferHandle: samples.BufferHandle,
            sourceAccessMask: GpuAccess.TransferRead, sourceStageMask: GpuStage.Transfer,
            destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
        var kernel = packet.Kind == SdfGeometryKind.Crossings ? SdfKernel.MeshBakeCrossings : SdfKernel.MeshBakeContour;
        Dispatch(in recording, kernel, slot.BakeSet, world, (uint)packet.Rows.CeilingDivide(64));
        recording.CopyToReadback(bytes: bytes, source: samples);
    }

    /// <inheritdoc/>
    public void Defer(object job) {
        if (job is SdfMeshPathBake.GeometryWork work) { m_bake.OfferGeometry(work, retry: true); }
        else { Abandon(job); }
    }

    private void CompleteGeometry(SdfMeshPathBake.GeometryWork work, SdfGpuWorkReadback readback) {
        var packet = work.Packet;
        if (readback.Measured && readback.GpuSeconds is { } seconds) {
            m_geometryRates[(int)packet.Kind].Observe(packet.Rows, seconds);
            m_bake.NoteGpu(seconds);
            m_bake.NoteGeometry(packet.Kind, packet.Rows, seconds);
        }
        // The service revokes the lease and abandons a failed completion once.
        readback.Read(MemoryMarshal.AsBytes(packet.Output.Span));
        readback.Release();
        if (m_captureArm?.Armed == true && CaptureGeometry(work)) { return; }
        packet.Answer();
        work.Resume();
    }
}
