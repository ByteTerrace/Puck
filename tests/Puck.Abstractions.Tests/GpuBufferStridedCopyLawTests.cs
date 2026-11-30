using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Testing;

namespace Puck.Abstractions.Tests;

/// <summary>Laws for the shared strided copy's scatter (<see cref="GpuBufferStridedCopy.RecordScatter"/>): one dispatch of
/// the region-copy kernel places each source row at its own destination row, in any order, skips a row with no
/// destination, and grows its slot's request past the runs a strided copy holds.</summary>
public sealed class GpuBufferStridedCopyLawTests {
    [Fact]
    public void AScatterPlacesEachRowAtItsDestinationInOneDispatchAndSkipsRowsWithNone() {
        const int Rows = (GpuRegion.MaxCopyRuns + 344);
        const uint SourceStride = 3U;
        const uint DestinationStride = 4U;
        const uint RowWords = 2U;
        const uint DestinationBase = 1U;
        var gpu = new UploadModelGpu();
        using var pipeline = CopyPipeline(gpu: gpu);
        using var copy = new GpuBufferStridedCopy(bindings: gpu.Services.Bindings, buffers: gpu.Services.BufferFactory, frameSlotCount: 1,
            name: default, pipeline: pipeline, recorder: gpu.Services.Recorder, recordingCount: 1);
        var words = new uint[(Rows * SourceStride)];

        for (var row = 0; (row < Rows); row++) {
            words[(row * SourceStride)] = ((uint)row);
            words[((row * SourceStride) + 1)] = ((uint)(row + 1000));
            words[((row * SourceStride) + 2)] = uint.MaxValue;
        }
        using var source = gpu.Services.BufferFactory.CreateHostVisible(name: default, sizeBytes: (((ulong)words.Length) * sizeof(uint)), usage: GpuBufferUsage.Storage);

        source.Write<uint>(data: words);
        using var destination = gpu.Services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: ((DestinationBase + (Rows * DestinationStride)) * sizeof(uint)), usage: GpuBufferUsage.Storage);
        // Every third row has no destination; the rest land in reverse order.
        var destinations = new int[Rows];

        for (var row = 0; (row < Rows); row++) { destinations[row] = (((row % 3) == 0) ? -1 : ((Rows - 1) - row)); }
        gpu.Services.Recorder.BeginCommandBuffer(commandBufferHandle: 9);
        gpu.Services.Recorder.TransitionBuffer(commandBufferHandle: 9, bufferHandle: destination.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderRead, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);

        var work = copy.RecordScatter(commandBuffer: 9, destination: destination, destinationBaseWord: DestinationBase, destinationRows: destinations,
            destinationStrideWords: DestinationStride, recording: 0, rowWords: RowWords, slot: 0, source: source, sourceStrideWords: SourceStride);
        var copied = destinations.Count(predicate: static row => (row >= 0));
        var written = MemoryMarshal.Cast<byte, uint>(span: gpu.Memory(bufferHandle: destination.BufferHandle).AsSpan());

        Assert.Equal(expected: 1, actual: gpu.UploadCopies);
        Assert.Equal(expected: ((uint)copied), actual: work.Rows);
        Assert.Equal(expected: ((uint)copied * RowWords), actual: work.Words);
        for (var row = 0; (row < Rows); row++) {
            var at = (DestinationBase + (((Rows - 1) - row) * DestinationStride));

            Assert.Equal(expected: ((destinations[row] < 0) ? 0U : ((uint)row)), actual: written[((int)at)]);
            Assert.Equal(expected: ((destinations[row] < 0) ? 0U : ((uint)(row + 1000))), actual: written[((int)(at + 1))]);
            Assert.Equal(expected: 0U, actual: written[((int)(at + 2))]);
        }
    }

    private static IGpuComputePipeline CopyPipeline(UploadModelGpu gpu) {
        using var module = gpu.Services.ShaderModuleFactory.Create(bytecode: new byte[] { UploadModelGpu.RegionCopyBytecode }, stage: GpuShaderStage.Compute);

        return gpu.Services.PipelineFactory.Create(computeShaderModule: module, description: GpuRegion.CopyPipeline, name: default);
    }
}
