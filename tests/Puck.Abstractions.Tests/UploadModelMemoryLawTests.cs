using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Testing;

namespace Puck.Abstractions.Tests;

public sealed class UploadModelMemoryLawTests {
    [Fact]
    public void CopyingATailDoesNotAllocateTheBuffersCapacities() {
        var gpu = new UploadModelGpu();
        var factory = gpu.Services.BufferFactory;
        var recorder = gpu.Services.Recorder;
        const ulong Size = (4UL << 20);
        const ulong Tail = (Size - 65540);

        void CopyTail() {
            using var source = factory.CreateHostVisible(name: default, sizeBytes: Size, usage: GpuBufferUsage.Storage);
            using var target = factory.CreateDeviceLocal(name: default, sizeBytes: Size, usage: GpuBufferUsage.Storage);
            using var result = factory.CreateReadback(name: default, sizeBytes: Size);

            source.Write<int>(data: [1, 2, 3], destinationOffsetBytes: Tail);
            recorder.CopyBuffer(commandBufferHandle: 0, sourceBufferHandle: source.BufferHandle, destinationBufferHandle: target.BufferHandle, sizeBytes: 12, sourceOffsetBytes: Tail, destinationOffsetBytes: Tail);
            recorder.CopyBuffer(commandBufferHandle: 0, sourceBufferHandle: target.BufferHandle, destinationBufferHandle: result.BufferHandle, sizeBytes: 16, sourceOffsetBytes: Tail, destinationOffsetBytes: Tail);
            Span<byte> bytes = stackalloc byte[16];

            result.Read(destination: bytes, sourceOffsetBytes: Tail);
            Assert.True(condition: System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(span: bytes).SequenceEqual(other: [1, 2, 3, 0]));
        }

        // Smaller than any one of the three buffers, including the pages on both sides of the boundary.
        CopyTail();
        Assert.InRange(actual: AllocationWindow.Measure(window: CopyTail), low: 0L, high: (512L << 10));
    }
    [Fact]
    public void ClearRespectsTheOffsetAndTheArrayALawAlreadyBorrowed() {
        var gpu = new UploadModelGpu();
        using var buffer = gpu.Services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: (1UL << 20), usage: GpuBufferUsage.Storage);
        var bytes = gpu.Memory(bufferHandle: buffer.BufferHandle);

        bytes.AsSpan(length: 12, start: 0).Fill(value: 1);
        gpu.Services.Recorder.ClearStorageBuffer(commandBufferHandle: 0, bufferHandle: buffer.BufferHandle, sizeBytes: 4, offsetBytes: 4);
        Assert.Equal(expected: new byte[] { 1, 1, 1, 1, 0, 0, 0, 0, 1, 1, 1, 1 }, actual: bytes[..12]);
    }
}
