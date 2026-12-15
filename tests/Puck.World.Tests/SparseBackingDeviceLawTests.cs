using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.DependencyInjection;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.DirectX;
using Puck.Hosting.Jobs;
using Puck.Testing;
using Puck.Vulkan;
using Puck.Vulkan.Factories;
using Puck.Vulkan.Interfaces;
using Xunit;

namespace Puck.World.Tests;

/// <summary>Pressure at the native allocation boundary. Each device has a private
/// account so lowering a real grant limit cannot affect other tests or owners.</summary>
[SupportedOSPlatform("windows10.0.15063")]
[Trait("Category", "Gpu")]
public sealed class SparseBackingDeviceLawTests {
    private const int Page = 1 << 20;
    private const int Block = 4 * Page;
    private const GpuBufferUsage Usage = GpuBufferUsage.Storage | GpuBufferUsage.AccelerationStructureInput;
    private const GpuStage Readers = GpuStage.ComputeShader | GpuStage.VertexInput | GpuStage.VertexShader | GpuStage.FragmentShader;
    private static readonly GpuObjectName Region = new("sparse-law", "mesh-region");

    [Fact]
    public void DirectXBackingSurvivesAFullPoolBudgetDrop() {
        var account = new MemoryAccount();
        var ledger = new GpuDeviceMemoryWork("directx", account.DeviceOwners("directx"));
        var output = new StringWriter();
        using (var device = DirectXTestDevices.Debug(output, ledger)) {
            Exercise(device, account, ledger, () => {
                device.RefreshMemoryReading(force: true);
                return device.MemoryReading.Segments;
            });
            device.DrainDebugMessages();
        }
        Console.Error.Write(output.ToString());
        Assert.DoesNotContain("[d3d12-debug]", output.ToString());
        Assert.Equal(0, ledger.Held);
    }

    [Fact]
    public void VulkanBackingSurvivesAFullPoolBudgetDrop() {
        var account = new MemoryAccount();
        var ledger = new GpuDeviceMemoryWork("vulkan", account.DeviceOwners("vulkan"));
        IVulkanPhysicalDeviceApi? api = null;
        using (var device = HeadlessVulkanDevice.Create(nameof(SparseBackingDeviceLawTests), true, services => {
            services.AddKeyedSingleton("vulkan", ledger);
            services.AddSingleton<IVulkanLogicalDeviceFactory>(provider => new VulkanLogicalDeviceFactory(
                provider.GetRequiredService<IVulkanLogicalDeviceApi>(),
                api = provider.GetRequiredService<IVulkanPhysicalDeviceApi>(),
                new GpuPipelineCacheWork("vulkan"), pipelineCacheStore: null
            ) { PreferSeparateSparseQueue = true });
        })) {
            var logical = device.LogicalDevice;
            Assert.Same(ledger, logical.Commands.Memory);
            if (!logical.MemoryBudgetEnabled) { Assert.Skip("No VK_EXT_memory_budget usage reading."); }
            var segments = logical.MemorySegments!;
            var readings = new GpuSegmentReading[segments.Segments.Count];
            var separate = logical.SparseQueueFamilyIndex != logical.GraphicsQueueFamilyIndex;
            Console.Error.WriteLine($"[sparse] graphics={logical.GraphicsQueueFamilyIndex} binding={logical.SparseQueueFamilyIndex} separate={separate}");
            Exercise(device, account, ledger, () => {
                api!.ReadMemoryBudget(device.Instance.Commands, device.PhysicalDevice.Handle, segments,
                    logical.MemoryBudgetEnabled, readings, out var estimated);
                Assert.False(estimated);
                return readings;
            });
        }
        Assert.Equal(0, ledger.Held);
    }

    private static void Exercise(IGpuDeviceContext device, MemoryAccount account, GpuDeviceMemoryWork ledger,
        Func<IReadOnlyList<GpuSegmentReading>> read) {
        Console.Error.WriteLine($"[sparse] backend={ledger.Backend} adapter={device.Identity?.AdapterName} driver={device.Identity?.DriverVersion}");
        if (device.MemoryProfile.UnifiedMemory || device.Capabilities?.Has(GpuOptionalCapabilities.MappedBuffers | GpuOptionalCapabilities.RayQuery) != true) {
            Assert.Skip("This check needs discrete sparse backing and ray queries.");
        }
        var gpu = device.Services;
        Assert.Equal((ulong)Page, gpu.BufferFactory.MappedChunkBytes);
        // Prime the timeline before taking the baseline for empty virtual regions.
        Drain(device);
        Measure(device, account, ledger, read);
        try {
            Pressure(device, account, ledger);
        } finally {
            account.SetBudget(PhysicalMemory.Device, null);
            Drain(device);
            account.TrimCaches();
        }
    }

    private static void Drain(IGpuDeviceContext device) {
        // The first queue door hands off pending bindings and retirement signals.
        // The next polls their completed prefix and returns the native ranges.
        var clock = device.Services.QueueSubmitter.Timeline;
        _ = clock.Checkpoint();
        device.WaitIdle();
        _ = clock.Checkpoint();
        device.WaitIdle();
    }

    private static IGpuMappedBuffer RegionOf(GpuDeviceServices gpu, int bytes) =>
        gpu.BufferFactory.TryCreateMapped((ulong)bytes, Usage | GpuBufferUsage.Index, Region) ??
            throw new InvalidOperationException($"No sparse backing for {bytes} bytes on a mapped-buffer device.");

    private static void Measure(IGpuDeviceContext device, MemoryAccount account, GpuDeviceMemoryWork ledger,
        Func<IReadOnlyList<GpuSegmentReading>> read) {
        long UsageBytes() {
            var local = read().Where(static row => row.Segment.Pool == PhysicalMemory.Device).ToArray();
            Assert.NotEmpty(local);
            return local.Sum(static row => checked((long)(row.Usage ?? throw new InvalidOperationException("No API usage."))));
        }

        // Above half the 64 MiB ordinary block the allocator makes a dedicated
        // allocation. Sweep the tail to find the smallest usage increment the
        // API reports, independently of the sparse block size.
        long? first = null;
        var unit = long.MaxValue;
        foreach (var tail in new[] { 0, 256, 4096, 65536 }) {
            account.TrimCaches();
            var baseline = UsageBytes();
            var held = ledger.Held;
            using (var contiguous = device.Services.BufferFactory.CreateDeviceLocal((ulong)(33 * Page + tail), GpuBufferUsage.Storage, Region)) {
                Drain(device);
                var delta = UsageBytes() - baseline;
                Console.Error.WriteLine($"[sparse.calibration] tail={tail} tracked={ledger.Held - held} api-delta={delta}");
                first ??= delta;
                if (delta > first.Value) { unit = Math.Min(unit, delta - first.Value); }
            }
            Drain(device);
            account.TrimCaches();
            Assert.Equal(held, ledger.Held);
        }
        Assert.NotEqual(long.MaxValue, unit);
        var max = 0L;
        foreach (var extent in new[] { 64, 256 }) {
            foreach (var count in new[] { 1, 3 }) {
                account.TrimCaches();
                var baseline = UsageBytes();
                var held = ledger.Held;
                var buffers = new List<IGpuMappedBuffer>();
                try {
                    for (var i = 0; i < count; i++) { buffers.Add(RegionOf(device.Services, extent * Page)); }
                    Drain(device);
                    var empty = UsageBytes() - baseline - (ledger.Held - held);
                    foreach (var buffer in buffers) { buffer.Map(0, buffer.SizeBytes); }
                    Drain(device);
                    var tracked = ledger.Held - held;
                    var usage = UsageBytes() - baseline;
                    Assert.Equal((long)count * extent * Page, tracked);
                    var extra = Math.Max(0L, Math.Max(empty, usage - tracked));
                    var perPage = (extra + count * extent - 1) / (count * extent);
                    max = Math.Max(max, perPage);
                    Console.Error.WriteLine($"[sparse.l2] n={count} extent-mib={extent} empty-extra={empty} api-delta={usage} tracked={tracked} full-extra={usage - tracked} bytes-per-mib={perPage}");
                } finally {
                    foreach (var buffer in buffers) { buffer.Dispose(); }
                    Drain(device);
                    account.TrimCaches();
                }
                Assert.Equal(held, ledger.Held);
            }
        }
        Console.Error.WriteLine($"[sparse.l2] observed-bytes-per-mib={max} minimum-observed-step={unit} reserved={GpuDeviceMemoryWork.SparseWorkspacePerMiB}");
        Assert.True(max <= GpuDeviceMemoryWork.SparseWorkspacePerMiB, $"Observed {max} additional bytes per MiB on {device.Identity?.AdapterName}.");
    }

    private static void Pressure(IGpuDeviceContext device, MemoryAccount account, GpuDeviceMemoryWork ledger) {
        var gpu = device.Services;
        var queue = gpu.QueueSubmitter;
        var recorder = gpu.Recorder;
        var factory = gpu.BufferFactory;
        using var buffer = RegionOf(gpu, 2 * Block);
        var nativePage = buffer switch {
            VulkanGpuMappedBuffer vk => vk.PageBytes,
            DirectXGpuMappedBuffer => DirectXGpuMappedBuffer.TileBytes,
            _ => throw new InvalidOperationException("No native tiling reading."),
        };
        Assert.Equal(0UL, buffer.ChunkBytes % nativePage);
        Console.Error.WriteLine($"[sparse] native-page={nativePage} mapping={buffer.ChunkBytes}");
        using var workspace = new GpuPageWorkspace(gpu, Page, "sparse-law");
        using var commands = gpu.CommandPoolFactory.Create(new GpuObjectName("sparse-law", "verify"));
        var command = commands.CommandBufferHandle;
        var expected = new byte[2 * Block];
        for (var i = 0; i < expected.Length; i++) { expected[i] = (byte)(17 + i * 31 + i / Page); }
        // A real indexed triangle and identity 3x4 transform on each potential victim.
        ReadOnlySpan<float> triangle = [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0, 1,0,0, 0,1,0];
        ReadOnlySpan<uint> indices = [0,1,2];
        foreach (var offset in new[] { 0, Block }) {
            MemoryMarshal.AsBytes(triangle).CopyTo(expected.AsSpan(offset));
            MemoryMarshal.AsBytes(indices).CopyTo(expected.AsSpan(offset + 84));
        }
        using var upload = factory.CreateHostVisible(expected, GpuBufferUsage.Storage, Region);
        using var readback = factory.CreateReadback(Block, new GpuObjectName("sparse-law", "pages"));
        using var sizeResult = factory.CreateReadback(sizeof(ulong), new GpuObjectName("sparse-law", "size-result"));
        var inputs = GpuAccelerationStructureInputs.Triangles(buffer, 48, 12, 3, 84, 1, 0);
        var structures = gpu.AccelerationStructures!;
        var sizes = structures.Size(inputs);
        using var scratch = factory.CreateDeviceLocal(sizes.ScratchBytes, Usage, Region);
        using var bottom = structures.Create(GpuAccelerationStructureLevel.Bottom, sizes.StructureBytes, Region);
        using var compacted = factory.CreateDeviceLocal(sizeof(ulong), GpuBufferUsage.Storage, new GpuObjectName("sparse-law", "postbuild"));

        var baseline = ledger.Held;
        buffer.Map(0, 2 * Block);
        Drain(device);
        Assert.Equal(0UL, buffer.SpareBytes);
        Assert.Equal(2 * Block, ledger.Held - baseline);
        var access = GpuRegion.ReaderAccess(Readers);
        var handle = buffer.BufferHandle;
        recorder.BeginCommandBuffer(command);
        recorder.TransitionBuffer(command, handle, GpuAccess.None, GpuAccess.CopyWrite, GpuStage.TopOfPipe, GpuStage.Transfer);
        recorder.CopyBuffer(command, upload.BufferHandle, handle, 2 * Block);
        recorder.TransitionBuffer(command, handle, GpuAccess.CopyWrite, access, GpuStage.Transfer, Readers);
        recorder.EndCommandBuffer(command);
        queue.SubmitAndWait([command]);
        var lease = buffer.Pages.TryLease(0, 2 * Page)!.Value;

        ulong CheckReaders() {
            recorder.BeginCommandBuffer(command);
            recorder.BuildAccelerationStructure(command, inputs, bottom, scratch);
            recorder.WriteCompactedSize(command, bottom, compacted, 0);
            recorder.TransitionBuffer(command, handle, access, GpuAccess.TransferRead, Readers, GpuStage.Transfer);
            recorder.CopyBuffer(command, handle, readback.BufferHandle, 2 * Page);
            recorder.CopyBuffer(command, handle, readback.BufferHandle, 2 * Page, Block, 2 * Page);
            recorder.TransitionBuffer(command, handle, GpuAccess.TransferRead, access, GpuStage.Transfer, Readers);
            GpuReadbackCopy.MakeHostVisible(recorder, command, readback.BufferHandle);
            // Match the probe build's post-build readback, including the
            // resource barrier that orders the size write before its copy.
            GpuReadbackCopy.Record(recorder, command, compacted, GpuAccess.ShaderWrite | GpuAccess.CopyWrite,
                GpuStage.ComputeShader | GpuStage.Transfer, sizeResult, sizeof(ulong));
            recorder.EndCommandBuffer(command);
            queue.SubmitAndWait([command]);
            var bytes = new byte[Block];
            readback.Read(bytes);
            Assert.True(expected.AsSpan(0, 2 * Page).SequenceEqual(bytes.AsSpan(0, 2 * Page)));
            Assert.True(expected.AsSpan(Block, 2 * Page).SequenceEqual(bytes.AsSpan(2 * Page, 2 * Page)));
            Assert.True(lease.IsCurrent);
            Assert.Equal(handle, buffer.BufferHandle);
            Span<byte> compactedSize = stackalloc byte[sizeof(ulong)];
            sizeResult.Read(compactedSize);
            return BinaryPrimitives.ReadUInt64LittleEndian(compactedSize);
        }

        var size = CheckReaders();
        Assert.True(size > 0);
        var full = ledger.Held;
        var allowance = 8 * GpuDeviceMemoryWork.SparseWorkspacePerMiB;
        account.SetBudget(PhysicalMemory.Device, full + allowance);
        Assert.True(account.TryReadTotals(PhysicalMemory.Device, out var limit, out var held, out var promised));
        Assert.Equal(allowance, promised);
        Assert.Equal(full, held);
        Assert.Equal(limit, held + promised);
        var allocations = ledger.Read(GpuDeviceMemoryWork.Allocations);
        account.SetBudget(PhysicalMemory.Device, limit - Block);
        Assert.Null(factory.TryCreateMapped(Page, Usage, Region));
        // Hold a release until a reader of the old pages has actually completed.
        recorder.BeginCommandBuffer(command);
        recorder.TransitionBuffer(command, handle, access, GpuAccess.TransferRead, Readers, GpuStage.Transfer);
        recorder.CopyBuffer(command, handle, readback.BufferHandle, Page, 3 * Page);
        recorder.TransitionBuffer(command, handle, GpuAccess.TransferRead, access, GpuStage.Transfer, Readers);
        recorder.EndCommandBuffer(command);
        queue.Submit([command]);
        using (var lastReader = buffer.Unmap(3 * Page, Page)) {
            buffer.Unmap(7 * Page, Page).Dispose();
            Assert.Equal(full, ledger.Held);
            Drain(device);
            Assert.Equal(GpuPagePacking.Waiting, buffer.Compact(workspace));
        }
        Drain(device);
        Assert.Equal(GpuPagePacking.LiveTails, buffer.Compact(workspace));
        Assert.Equal(full, ledger.Held);
        Assert.Equal(6UL * Page, buffer.MappedBytes);
        Assert.Equal(2UL * Page, buffer.SpareBytes);
        Assert.Equal((ulong)(ledger.Held - baseline), buffer.MappedBytes + buffer.SpareBytes);
        Assert.Equal(allocations, ledger.Read(GpuDeviceMemoryWork.Allocations));
        Console.Error.WriteLine($"[sparse.obstructed] budget={limit - Block} held={full} active={buffer.MappedBytes} stranded={buffer.SpareBytes} other={baseline} workspace-promise={allowance} allocations=0");

        buffer.Unmap(2 * Page, Page).Dispose();
        buffer.Unmap(6 * Page, Page).Dispose();
        Drain(device);
        for (var page = 0; page < 2; page++) {
            Assert.Equal(GpuPagePacking.Submitted, buffer.Compact(workspace));
            Assert.Equal(full, ledger.Held);
            Drain(device);
        }
        Assert.Equal(GpuPagePacking.Packed, buffer.Compact(workspace));
        Assert.Equal(full - Block, ledger.Held);
        Assert.Equal(0UL, buffer.SpareBytes);
        Assert.Equal((ulong)Block, buffer.MappedBytes);
        Assert.Equal(size, CheckReaders());
        Assert.Equal(allocations, ledger.Read(GpuDeviceMemoryWork.Allocations));
        Assert.True(account.TryReadTotals(PhysicalMemory.Device, out limit, out held, out promised));
        Assert.Equal(limit, held + promised);
        Console.Error.WriteLine($"[sparse.released] before={full} after={ledger.Held} released={full - ledger.Held} mapped={buffer.MappedBytes} moved={2 * Page} readback={Block} blas={size} allocations=0 empty-blocks=0");
    }
}
