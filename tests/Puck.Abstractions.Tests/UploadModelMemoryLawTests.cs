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
        const ulong Size = 4UL << 20;
        const ulong Tail = Size - 65540;

        void CopyTail() {
            using var source = factory.CreateHostVisible(Size, GpuBufferUsage.Storage, default);
            using var target = factory.CreateDeviceLocal(Size, GpuBufferUsage.Storage, default);
            using var result = factory.CreateReadback(Size, default);
            source.Write<int>([1, 2, 3], Tail);
            recorder.CopyBuffer(0, source.BufferHandle, target.BufferHandle, 12, Tail, Tail);
            recorder.CopyBuffer(0, target.BufferHandle, result.BufferHandle, 16, Tail, Tail);
            Span<byte> bytes = stackalloc byte[16];
            result.Read(bytes, Tail);
            Assert.True(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(bytes).SequenceEqual([1, 2, 3, 0]));
        }

        // Smaller than any one of the three buffers, including the pages on both sides of the boundary.
        CopyTail();
        Assert.InRange(AllocationWindow.Measure(CopyTail), 0L, 512L << 10);
    }

    [Fact]
    public void ClearRespectsTheOffsetAndTheArrayALawAlreadyBorrowed() {
        var gpu = new UploadModelGpu();
        using var buffer = gpu.Services.BufferFactory.CreateDeviceLocal(1UL << 20, GpuBufferUsage.Storage, default);
        var bytes = gpu.Memory(buffer.BufferHandle);
        bytes.AsSpan(0, 12).Fill(1);
        gpu.Services.Recorder.ClearStorageBuffer(0, buffer.BufferHandle, 4, 4);
        Assert.Equal(new byte[] { 1, 1, 1, 1, 0, 0, 0, 0, 1, 1, 1, 1 }, bytes[..12]);
    }
}
