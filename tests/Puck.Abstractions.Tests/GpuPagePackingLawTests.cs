using Puck.Abstractions.Gpu;
using Puck.Testing;

namespace Puck.Abstractions.Tests;

public sealed class GpuPagePackingLawTests {
    private const int Page = GpuBufferPages.MinimumPageBytes;
    private const int Bytes = 8 * Page;

    [Fact]
    public void ADeferredReaderAndTheCopyBackBothPrecedeVictimRelease() {
        using var rig = new Rig();
        var buffer = rig.Buffer;
        var queue = rig.Queue;
        rig.Fragment();
        var lease = buffer.Pages.TryLease(0, 2 * Page)!.Value;
        var revision = buffer.Pages.Revision;
        var expected = rig.BytesOfBuffer.ToArray();
        queue.BeginBatch();
        queue.Submit([700]);
        Assert.Empty(queue.Order);
        Assert.Equal(GpuPagePacking.NoWorkspace, buffer.Compact(null));
        Assert.Equal(GpuPagePacking.Submitted, buffer.Compact(rig.Workspace));
        Assert.Equal(GpuPagePacking.Waiting, buffer.Compact(rig.Workspace));
        queue.Submit([701]);
        queue.FlushBatch();
        Assert.Equal(["reader", "copy", "bind", "copy", "reader"], queue.Order);
        Assert.Equal(2, rig.Pool.Blocks);
        Assert.Equal(expected, rig.BytesOfBuffer);
        Assert.True(lease.IsCurrent);
        Assert.Equal(revision, buffer.Pages.Revision);
        queue.Clock.Complete();
        Assert.Equal(GpuPagePacking.Submitted, buffer.Compact(rig.Workspace));
        Assert.Equal(2, rig.Pool.Blocks);
        Assert.Equal(expected, rig.BytesOfBuffer);
        queue.Clock.Complete();
        Assert.Equal(GpuPagePacking.Packed, buffer.Compact(rig.Workspace));
        Assert.Equal(1, rig.Pool.Blocks);
        Assert.Equal(2, rig.Allocated);
        Assert.Equal(1, rig.Freed);
        Assert.Equal(4UL * Page, rig.Gpu.BufferCopyBytes);
        Assert.Equal(4UL * Page, buffer.MappedBytes + rig.Pool.FreeBytes(0));
        Assert.Equal(GpuAccess.CopyWrite, rig.Gpu.BufferBarriers[^1].SourceAccess);
        Assert.True(rig.Gpu.BufferBarriers[^1].DestinationAccess.HasFlag(GpuAccess.ShaderRead));
        Assert.True(rig.Gpu.BufferBarriers[^1].DestinationAccess.HasFlag(GpuAccess.IndexRead));
        Assert.True(lease.IsCurrent);
    }

    [Fact]
    public void APartialVictimWithNoCompleteSetOfHolesRetainsEveryPage() {
        using var rig = new Rig();
        rig.Fragment(oneHole: true);
        var expected = rig.BytesOfBuffer.ToArray();
        Assert.Equal(GpuPagePacking.LiveTails, rig.Buffer.Compact(rig.Workspace));
        Assert.Equal(2UL * Page, rig.Pool.FreeBytes(0));
        Assert.Equal(6UL * Page, rig.Buffer.MappedBytes);
        Assert.Equal(2, rig.Allocated);
        Assert.Equal(0, rig.Freed);
        Assert.Equal(expected, rig.BytesOfBuffer);
        Assert.Empty(rig.Queue.Order);
    }

    [Fact]
    public void AnUncertifiedRebindPinsBothTicketsAndScratchUntilTeardown() {
        using var rig = new Rig();
        rig.Fragment();
        rig.Queue.LoseBinding = true;
        Assert.Throws<DeviceLostException>(() => rig.Buffer.Compact(rig.Workspace));
        rig.Workspace.Dispose();
        rig.Buffer.Dispose();
        rig.Queue.Clock.Complete();
        rig.Gpu.Services.Retirement.Poll(rig.Queue.Clock);
        Assert.Equal(3, rig.Gpu.Services.Retirement.Count);
        Assert.Equal(0, rig.Freed);
        Assert.Equal(2, rig.Allocated);
        rig.Queue.Prepared.Close();
        rig.Gpu.Services.Retirement.Drain();
        Assert.Equal(0, rig.Gpu.Services.Retirement.Count);
        Assert.Equal(2, rig.Freed);
        Assert.Equal(0, rig.Pool.Blocks);
    }

    private sealed class Rig : IDisposable {
        public readonly UploadModelGpu Gpu = new();
        public readonly GpuPageWorkspace Workspace;
        public readonly GpuMemoryPool<int, int> Pool;
        public readonly Mapped Buffer;
        public readonly Submissions Queue;
        public readonly byte[] BytesOfBuffer;
        private readonly IGpuBuffer m_storage;
        public int Freed;
        public int Allocated;

        public Rig() {
            var services = Gpu.Services;
            m_storage = services.BufferFactory.CreateDeviceLocal(Bytes, GpuBufferUsage.Storage, default);
            BytesOfBuffer = Gpu.DeviceLocal(Bytes);
            Queue = new Submissions(BytesOfBuffer);
            Pool = new GpuMemoryPool<int, int>(4 * Page, static _ => null, (_, _) => ++Allocated, (_, _) => Freed++);
            Buffer = new Mapped(m_storage.BufferHandle, Pool, Queue.Prepared);
            Workspace = new GpuPageWorkspace(new GpuDeviceServices {
                BufferFactory = services.BufferFactory, CommandPoolFactory = services.CommandPoolFactory,
                QueueSubmitter = Queue, Recorder = services.Recorder, Retirement = services.Retirement,
                Bindings = services.Bindings, ImageFactory = services.ImageFactory,
                PipelineFactory = services.PipelineFactory, RenderPassFactory = services.RenderPassFactory,
                ShaderModuleFactory = services.ShaderModuleFactory, SurfaceTransferFactory = services.SurfaceTransferFactory,
            }, Page, "packing");
        }

        public void Fragment(bool oneHole = false) {
            Buffer.Map(0, Bytes);
            Queue.Split(GpuQueueCause.QueueDoor);
            for (var i = 0; i < Bytes; i++) { BytesOfBuffer[i] = (byte)(i % 251); }
            var holes = oneHole ? Page : 2 * Page;
            Buffer.Unmap(2 * Page, (ulong)holes).Dispose();
            Buffer.Unmap(6 * Page, (ulong)holes).Dispose();
            Queue.Split(GpuQueueCause.QueueDoor);
            Pool.Trim();
            Assert.Equal(GpuPagePacking.Waiting, Buffer.Compact(Workspace));
            Queue.Clock.Complete();
            Queue.Split(GpuQueueCause.QueueDoor);
            Queue.Order.Clear();
        }

        public void Dispose() {
            Buffer.Dispose();
            Workspace.Dispose();
            Queue.Prepared.Close();
            Gpu.Services.Retirement.Drain();
            Queue.Clock.Dispose();
            m_storage.Dispose();
            Pool.FreeAll();
        }
    }

    private sealed class Mapped(nint handle, GpuMemoryPool<int, int> pool, GpuBufferMappings<int> mappings)
        : GpuMappedBuffer<GpuMemoryPlacement<int>, int>(handle, Bytes, Page, mappings) {
        public override ulong SpareBytes => pool.FreeBytes(0);
        public override void EnsureRoom(ulong bytes) => pool.EnsureRoom(0, bytes);
        public override void Map(ulong offset, ulong bytes) => MapHeld(offset, bytes);
        protected override GpuMemoryPlacement<int> Place(ulong bytes) => pool.Place(0, bytes, Page, static range => range);
        protected override void Return(GpuMemoryPlacement<int> placement) => pool.Return(placement);
        protected override int[] Prepare(List<(int Chunk, GpuMemoryPlacement<int> Backing)> runs, bool unbind) =>
            [.. runs.Select(static run => run.Chunk)];
        protected override void Destroy(nint buffer) { }
        protected override GpuPagePacking ReserveHoles(ReadOnlySpan<GpuMemoryPlacement<int>?> pages,
            List<GpuPageMove<GpuMemoryPlacement<int>>> moves) =>
            pool.ReserveHoles(pages, Page, static range => range, static range => range, moves);
    }

    private sealed class Delayed(Submissions queue) : GpuQueueTimeline {
        private ulong m_last;
        private ulong m_completed;
        public void Complete() => m_completed = m_last;
        protected override void BeforeCheckpoint() => queue.Split(GpuQueueCause.QueueDoor);
        protected override void Signal(ulong value) => m_last = value;
        protected override ulong ReadCompleted() => m_completed;
        protected override void DisposeNative() { }
    }

    private sealed class Submissions : GpuSubmissionBatch<nint>, IGpuQueueSubmitter {
        public readonly List<string> Order = [];
        public readonly GpuBufferMappings<int> Prepared;
        public readonly Delayed Clock;
        public bool LoseBinding;
        public Submissions(byte[] bytes) {
            Clock = new Delayed(this);
            Prepared = new GpuBufferMappings<int>(() => Clock, (batches, stage) => {
                if (LoseBinding) { throw new DeviceLostException("lost during binding"); }
                if (stage == GpuStage.Transfer) {
                    Order.Add("bind");
                    // New physical memory starts with unrelated bytes.
                    foreach (var (_, bindings) in batches) {
                        foreach (var page in bindings) { bytes.AsSpan(page * Page, Page).Fill(0xcd); }
                    }
                }
                return null;
            });
        }

        protected override GpuBufferMappings Mappings => Prepared;
        public GpuQueueTimeline Timeline => Clock;
        public void BeginBatch() => Begin();
        public void FlushBatch() => Flush();
        public void Submit(ReadOnlySpan<nint> commandBufferHandles) {
            if (!TryDefer(commandBufferHandles, commandBufferHandles.Length, null)) { Submit(commandBufferHandles, owner: null); }
        }
        protected override void Submit(ReadOnlySpan<nint> entries, GpuBatchedSubmissionFence? owner) {
            foreach (var entry in entries) { Order.Add(entry is 700 or 701 ? "reader" : "copy"); }
        }
        public void AddExternalWait(GpuExternalWait wait) => throw new NotSupportedException();
        public IGpuSubmissionFence CreateSubmissionFence(GpuObjectName name = default) => throw new NotSupportedException();
        public void SubmitAndWait(ReadOnlySpan<nint> commandBufferHandles) => throw new NotSupportedException();
        public void Submit(ReadOnlySpan<nint> commandBufferHandles, IGpuSubmissionFence fence) => throw new NotSupportedException();
    }
}
