using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// The capture of one batch's gradient dispatch (SdfMeshBakeCapture, armed through SdfMeshBakeCaptureArm): at record, the
// batch's host inputs are kept and the device buffers the gradient kernel reads are copied into readbacks of the
// capture's own; at completion those and the samples are read, every gradient lattice is answered on the CPU, and the
// file is written. One capture is in flight at a time.
internal sealed partial class SdfMeshBakeGpuWork {
    private sealed class Capture : IDisposable {
        public required SdfMeshBakeBatch Batch { get; init; }
        public required string Path { get; init; }
        public required string Note { get; init; }
        public required SdfProgram Program { get; init; }
        public required byte[] Block { get; init; }
        public required byte[] Points { get; init; }
        public required byte[] Sampled { get; init; }
        public required uint Groups { get; init; }
        public required List<(IGpuReadbackBuffer Buffer, ulong Bytes, string Section)> Copies { get; init; }

        public void Dispose() {
            foreach (var (buffer, _, _) in Copies) { buffer.Dispose(); }
        }
    }

    // The capture taken for the batch it names, recorded on the recording thread and taken on the reader that completes
    // that batch.
    private Capture? m_capture;

    // Takes an armed capture for a batch that asks for gradients, after the batch's dispatches: keeps the batch's host
    // inputs and records copies of the device buffers the gradient kernel read, each returned to the shader reads its
    // next user expects.
    private void RecordCapture(SdfMeshBakeBatch batch, SdfProgram program, IGpuBuffer masks, uint groups, in SdfGpuWorkRecording recording) {
        if ((m_captureArm is null) || (Volatile.Read(location: ref m_capture) is not null) || !m_captureArm.Armed) { return; }
        if ((m_captureArm.Selector is { } selector) && !batch.Lattices.Any(predicate: lattice => (lattice.Selector == selector))) { return; }
        if (m_captureArm.Take() is not { } armed) { return; }

        var (words, transforms) = m_tables.BackgroundReadBuffers;
        var copies = new List<(IGpuReadbackBuffer Buffer, ulong Bytes, string Section)>(capacity: 3);
        var points = new Vector4[Math.Max(val1: 1, val2: batch.InputRows)];
        var directory = new uint[batch.SampledHandles];
        var sampled = new uint[batch.SampledWords];

        _ = batch.WritePoints(table: points);
        batch.WriteSampledDirectory(directory: directory);
        directory.CopyTo(array: sampled, index: 0);
        foreach (var (handle, snapshot) in batch.Sampled) {
            MemoryMarshal.Cast<float, uint>(span: snapshot.Values).CopyTo(destination: sampled.AsSpan(start: (int)directory[handle]));
        }
        try {
            using var step = recording.Step(label: "sdf-mesh-bake capture copies");

            foreach (var (source, section) in ((ReadOnlySpan<(IGpuBuffer, string)>)[(words, SdfMeshBakeCapture.ProgramWords), (transforms, SdfMeshBakeCapture.DynamicTransforms), (masks, SdfMeshBakeCapture.InstanceMasks)])) {
                var readback = m_gpu.BufferFactory.CreateReadback(sizeBytes: source.SizeBytes, name: Name(part: $"capture {section}"));

                copies.Add(item: (readback, source.SizeBytes, section));
                GpuReadbackCopy.Record(recorder: recording.Recorder, commandBuffer: recording.CommandBuffer, source: source,
                    sourceAccess: GpuAccess.ShaderRead, sourceStage: GpuStage.ComputeShader, destination: readback, sizeBytes: source.SizeBytes);
                recording.Recorder.TransitionBuffer(commandBufferHandle: recording.CommandBuffer, bufferHandle: source.BufferHandle,
                    sourceAccessMask: GpuAccess.TransferRead, sourceStageMask: GpuStage.Transfer,
                    destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
            }
        } catch {
            foreach (var (buffer, _, _) in copies) { buffer.Dispose(); }
            m_captureArm.Finish(outcome: $"capture to '{armed.Path}' failed: its readbacks could not be made");
            throw;
        }
        Volatile.Write(location: ref m_capture, value: new Capture {
            Batch = batch,
            Path = armed.Path,
            Note = armed.Note,
            Program = program,
            Block = m_block.ToArray(),
            Points = MemoryMarshal.AsBytes(span: points.AsSpan()).ToArray(),
            Sampled = MemoryMarshal.AsBytes(span: sampled.AsSpan()).ToArray(),
            Groups = groups,
            Copies = copies,
        });
        m_captureArm.Finish(outcome: $"capture to '{armed.Path}' recorded; waiting for its batch's samples");
    }
    // Takes the capture of a batch whose samples are back, if it is the captured one.
    private Capture? TakeCapture(SdfMeshBakeBatch batch) {
        if ((Volatile.Read(location: ref m_capture) is not { } taken) || !ReferenceEquals(objA: taken.Batch, objB: batch)) { return null; }
        return (ReferenceEquals(objA: Interlocked.CompareExchange(location1: ref m_capture, value: null, comparand: taken), objB: taken) ? taken : null);
    }
    // Drops a captured batch that will not complete.
    private void AbandonCapture(SdfMeshBakeBatch batch) {
        if (TakeCapture(batch: batch) is { } capture) {
            capture.Dispose();
            m_captureArm?.Finish(outcome: $"capture to '{capture.Path}' abandoned with its batch");
        }
    }
    // Writes a captured batch's file from the device's samples: its inputs, the device buffers read back, and the CPU's
    // answer to every lattice with gradients whose group's field it can rebuild (SdfMeshAudit.Field).
    private void FinishCapture(Capture capture, SdfMeshBakeBatch batch, byte[] samples) {
        try {
            var file = new SdfMeshBakeCapture();
            var oracle = new byte[samples.Length];
            var taps = new byte[batch.Samples];
            var lattices = new byte[batch.Lattices.Length * 5 * sizeof(int)];
            var offset = 0;
            var first = 0;
            var answered = 0;

            file.Set(name: SdfMeshBakeCapture.PassBlock, bytes: capture.Block);
            file.Set(name: SdfMeshBakeCapture.Points, bytes: capture.Points);
            file.Set(name: SdfMeshBakeCapture.SampledValues, bytes: capture.Sampled);
            foreach (var (buffer, bytes, section) in capture.Copies) {
                var read = new byte[bytes];

                buffer.Read(destination: read);
                file.Set(name: section, bytes: read);
            }
            file.Set(name: SdfMeshBakeCapture.DeviceSamples, bytes: samples);
            for (var index = 0; (index < batch.Lattices.Length); index++) {
                var lattice = batch.Lattices[index];
                var answers = false;

                // A group whose field the CPU evaluator cannot interpret (a glyph) is left unanswered.
                if (lattice.WithGradient && (batch.Tickets[index] is SdfMeshBakeGroup group)) {
                    try {
                        var sampler = new SdfMeshCpuField(SdfMeshAudit.Field(program: capture.Program, group: group));
                        _ = sampler.Answer(lattice: lattice, output: oracle, offset: offset, tapped: taps.AsMemory(start: first, length: lattice.Samples));
                        answers = true;
                        answered++;
                    } catch (Exception exception) when ((exception is ArgumentException) || (exception is AggregateException { InnerException: ArgumentException })) {
                        oracle.AsSpan(start: offset, length: lattice.OutputBytes).Clear();
                        taps.AsSpan(start: first, length: lattice.Samples).Clear();
                    }
                }

                var row = lattices.AsSpan(start: (index * 5 * sizeof(int)));

                BinaryPrimitives.WriteInt32LittleEndian(destination: row, value: offset);
                BinaryPrimitives.WriteInt32LittleEndian(destination: row[4..], value: lattice.Samples);
                // The output mode, and four where the lattice searches its rows' edges (SdfMeshBakeReplay.Compare).
                BinaryPrimitives.WriteInt32LittleEndian(destination: row[8..], value: ((int)lattice.OutputMode | (lattice.Searches ? 4 : 0)));
                BinaryPrimitives.WriteInt32LittleEndian(destination: row[12..], value: (answers ? 1 : 0));
                BinaryPrimitives.WriteInt32LittleEndian(destination: row[16..], value: lattice.Selector);
                offset += lattice.OutputBytes;
                first += lattice.Samples;
            }
            if (answered == 0) {
                // Nothing to compare: the next batch with gradients is taken instead.
                m_captureArm?.Rearm(note: capture.Note, path: capture.Path);
                m_captureArm?.Finish(outcome: $"capture to '{capture.Path}' skipped a batch the CPU could answer no lattice of; armed again");
                return;
            }
            file.Set(name: SdfMeshBakeCapture.OracleSamples, bytes: oracle);
            file.Set(name: SdfMeshBakeCapture.OracleTaps, bytes: taps);
            file.Set(name: SdfMeshBakeCapture.Lattices, bytes: lattices);
            if (m_captureArm?.UntilMiss == true) {
                var comparison = SdfMeshBakeReplay.Compare(capture: file, samples: samples);

                if ((comparison.DistanceMisses == 0) && (comparison.ErrorSamples == 0)) {
                    m_captureArm.Rearm(note: capture.Note, path: capture.Path);
                    m_captureArm.Finish(outcome: string.Create(provider: CultureInfo.InvariantCulture,
                        handler: $"capture to '{capture.Path}' passed over a matching batch ({comparison.Compared} samples, skipped {m_captureArm.Skipped}); armed again"));
                    return;
                }
            }

            var groups = new byte[sizeof(uint)];

            BinaryPrimitives.WriteUInt32LittleEndian(destination: groups, value: capture.Groups);
            file.Set(name: SdfMeshBakeCapture.Groups, bytes: groups);
            file.Set(name: SdfMeshBakeCapture.Note, bytes: System.Text.Encoding.UTF8.GetBytes(s: string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"{capture.Note}; glyph-atlas={(m_tables.GlyphAtlasBound ? "bound" : "filler")}")));
            file.Write(path: capture.Path);
            m_captureArm?.Finish(outcome: string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"captured '{capture.Path}': lattices={batch.Lattices.Length} answered={answered} samples={batch.Samples} groups={capture.Groups} bytes={new FileInfo(fileName: capture.Path).Length}"));
        } catch (Exception exception) {
            m_captureArm?.Finish(outcome: $"capture to '{capture.Path}' failed: {exception.GetType().Name}: {exception.Message}");
        }
    }
}
