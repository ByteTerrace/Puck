using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;
using Xunit;

namespace Puck.Vulkan.Tests;

/// <summary>
/// Laws over a device's submission batch (<c>VulkanSubmissionBatch</c>) on a CPU recording driver: an open batch
/// defers submissions and flushes them in one <c>vkQueueSubmit</c>, a submit info each, its last fenced submission's fence
/// signaling them all; a wait on a deferred fence, any other operation on the queue (read through
/// <see cref="VulkanLogicalDevice.GraphicsQueue"/>) and the device's wait for idle hand it to the queue first and keep it
/// open.
/// </summary>
public sealed unsafe class VulkanSubmissionBatchLawTests {
    // The fences the law creates take these handles, in creation order: first, last, third.
    private const nint First = 100;
    private const nint Last = 101;

    [ThreadStatic] private static List<string>? Calls;
    [ThreadStatic] private static List<string>? SparseCalls;
    [ThreadStatic] private static bool FailSparse;
    // The semaphores the driver creates take distinct handles from 55 on, and the last binary join a bind signaled.
    [ThreadStatic] private static int Semaphores;
    [ThreadStatic] private static nint Joined;

    [InlineData(31)]
    [InlineData(32)]
    [Theory]
    public void SparseBindingsJoinTheDeviceTimelineBeforeFurtherGraphicsWork(int bindingQueue) {
        Calls = [];
        SparseCalls = [];
        FailSparse = false;
        var device = new VulkanDeviceCommands(17, Procedures(), deviceFaultEnabled: false);
        using var logical = new VulkanLogicalDevice(device, default, new VkQueue(familyIndex: 0, handle: 31), default, new LogicalApi(), new VkQueue(familyIndex: 1, handle: bindingQueue));
        var queue = new VulkanGpuQueueSubmitter(new Context(logical: logical), new VulkanQueueSubmitter(), new SynchronizationApi());
        ulong? mapped = null;

        // A binding queued from another thread puts nothing on the queue there: the native calls would land on that
        // thread, whose call log is null.
        queue.BeginBatch();
        queue.Submit(commandBufferHandles: [42]);
        var other = new Thread(start: () => logical.QueueSparse(77, [new VkSparseMemoryBind { Memory = 88, MemoryOffset = 131072, ResourceOffset = 65536, Size = 65536 }], settled: value => mapped = value));

        other.Start();
        other.Join();
        queue.Submit(commandBufferHandles: [43]);
        Assert.Empty(collection: SparseCalls);
        Assert.Null(mapped);

        // The hand-over the door makes issues it first, so every deferred submission reaches the queue behind the bind.
        _ = logical.GraphicsQueue;
        Assert.Equal(actual: mapped, expected: 2UL);
        Assert.Equal(3UL, queue.Timeline.Checkpoint());
        Assert.Equal(actual: SparseCalls, expected: [
            "submit 31 commands=0 wait=0 signal=1",
            $"bind {bindingQueue} wait=1 signal=2+join buffer=77 range=65536+65536 memory=88+131072",
            "submit 31 commands=0 wait=join signal=0", "submit 31 commands=1 wait=0 signal=0", "submit 31 commands=1 wait=0 signal=0",
            "submit 31 commands=0 wait=0 signal=3",
        ]);
        SparseCalls.Clear();

        // Operations issue in the order queued, each binding waiting the one before it, and a checkpoint hears the last.
        ulong? unmapped = null;
        ulong? rebound = null;
        ulong? checkpointed = null;

        logical.QueueSparse(77, [new VkSparseMemoryBind { ResourceOffset = 65536, Size = 65536 }], settled: value => unmapped = value);
        logical.QueueSparse(0, null, settled: value => checkpointed = value);
        logical.QueueSparse(77, [new VkSparseMemoryBind { Memory = 89, ResourceOffset = 65536, Size = 65536 }], settled: value => rebound = value);
        _ = logical.GraphicsQueue;
        Assert.Equal(actual: SparseCalls, expected: [
            "submit 31 commands=0 wait=0 signal=4",
            $"bind {bindingQueue} wait=4 signal=5 buffer=77 range=65536+65536 memory=0+0",
            $"bind {bindingQueue} wait=5 signal=6+join buffer=77 range=65536+65536 memory=89+0",
            "submit 31 commands=0 wait=join signal=0",
        ]);
        Assert.Equal(actual: (unmapped, checkpointed, rebound), expected: (6UL, 6UL, 6UL));

        // A binding whose issue throws is settled with no value, and the timeline certifies nothing after it.
        var heard = false;
        ulong? failed = 0;

        FailSparse = true;
        logical.QueueSparse(77, [new VkSparseMemoryBind { Size = 65536 }], settled: value => failed = value);
        Assert.Throws<VulkanException>(testCode: () => logical.GraphicsQueue);
        Assert.Null(failed);
        Assert.Throws<InvalidOperationException>(testCode: () => queue.Timeline.Checkpoint());
        Assert.Throws<InvalidOperationException>(testCode: () => queue.Timeline.Completed);
        logical.QueueSparse(77, [new VkSparseMemoryBind { Size = 65536 }], settled: value => heard = (value is null));
        _ = logical.GraphicsQueue;
        Assert.True(condition: heard);
        FailSparse = false;
        SparseCalls = null;
    }
    [Fact]
    public void AnEmptySubmitAndWaitDrainsEarlierDeferredWorkAndKeepsTheBatchOpen() {
        Calls = [];
        var device = new VulkanDeviceCommands(17, Procedures(), deviceFaultEnabled: false);
        using var logical = new VulkanLogicalDevice(device, default, new VkQueue(familyIndex: 0, handle: 31), default, new LogicalApi());
        var queue = new VulkanGpuQueueSubmitter(new Context(logical: logical), new VulkanQueueSubmitter(), new SynchronizationApi());

        queue.BeginBatch();
        queue.Submit(commandBufferHandles: [1]);
        queue.SubmitAndWait(commandBufferHandles: []);
        Assert.Equal(actual: Calls, expected: ["submit fence=0 infos=1:1", "queue idle"]);
        queue.Submit(commandBufferHandles: [2]);
        Assert.Equal(2, Calls.Count);
        queue.FlushBatch();
        Assert.Equal("submit fence=0 infos=1:2", Calls[^1]);
    }
    [Fact]
    public void AnOpenBatchReachesTheQueueInOneSubmitWhoseLastFenceSignalsEveryFenceInIt() {
        Calls = [];
        var device = new VulkanDeviceCommands(17, Procedures(), deviceFaultEnabled: false);
        using var logical = new VulkanLogicalDevice(device, default, new VkQueue(familyIndex: 0, handle: 31), default, new LogicalApi());
        var sync = new SynchronizationApi();
        var low = new VulkanQueueSubmitter();
        var queue = new VulkanGpuQueueSubmitter(new Context(logical: logical), low, sync);
        using var first = queue.CreateSubmissionFence();
        using var last = queue.CreateSubmissionFence();
        using var third = queue.CreateSubmissionFence();

        // Nothing reaches the queue while the batch is open, and a deferred fence is not signaled.
        queue.BeginBatch();
        queue.Submit(commandBufferHandles: [1], fence: first);
        queue.Submit(commandBufferHandles: [2, 3]);
        queue.Submit(commandBufferHandles: [4], fence: last);
        queue.Submit(commandBufferHandles: []);
        Assert.Empty(collection: Calls);
        Assert.False(condition: first.IsSignaled);
        Assert.Throws<InvalidOperationException>(testCode: () => queue.Submit(commandBufferHandles: [5], fence: first));

        // One submit, three submit infos in order, armed with the last fenced submission's fence.
        queue.FlushBatch();
        queue.FlushBatch();
        Assert.Equal(actual: Calls, expected: [$"submit fence={Last} infos=1:1,2:2,1:4"]);

        // The earlier fence answers from the last one's VkFence and waits on it without resetting it.
        Calls.Clear();
        Assert.False(condition: first.IsSignaled);
        sync.Signal(handle: Last);
        Assert.True(condition: first.IsSignaled);
        first.Wait();
        Assert.Equal(actual: Calls, expected: [$"wait {Last}"]);
        last.Wait();
        Assert.Equal(actual: Calls, expected: [$"wait {Last}", $"wait {Last}", $"reset {Last}"]);

        // Once the owner has drained and reset its fence, a fence answering from it is signaled without asking the driver.
        Calls.Clear();
        queue.BeginBatch();
        queue.Submit(commandBufferHandles: [6], fence: third);
        queue.Submit(commandBufferHandles: [7], fence: last);
        queue.FlushBatch();
        sync.Signal(handle: Last);
        last.Wait();
        Calls.Clear();
        Assert.True(condition: third.IsSignaled);
        third.Wait();
        Assert.Empty(collection: Calls);

        // A wait on a deferred fence hands the batch to the queue first and keeps it open.
        queue.BeginBatch();
        queue.Submit(commandBufferHandles: [8], fence: first);
        sync.Signal(handle: First);
        first.Wait();
        Assert.Equal(actual: Calls, expected: [$"submit fence={First} infos=1:8", $"wait {First}", $"reset {First}"]);
        queue.Submit(commandBufferHandles: [15]);
        Assert.Equal(expected: 3, actual: Calls.Count);
        queue.FlushBatch();
        Assert.Equal(expected: "submit fence=0 infos=1:15", actual: Calls[^1]);

        // Any other operation on the queue, and the device's wait for idle, reach the queue behind the deferred work, and
        // the batch stays open for the submissions after them.
        Calls.Clear();
        queue.BeginBatch();
        queue.Submit(commandBufferHandles: [9]);
        low.Submit(commandBufferHandles: [10], device: device, graphicsQueue: logical.GraphicsQueue);
        queue.Submit(commandBufferHandles: [11]);
        Assert.Equal(expected: 2, actual: Calls.Count);
        queue.SubmitAndWait(commandBufferHandles: [12]);
        queue.Submit(commandBufferHandles: [13]);
        logical.WaitIdle();
        queue.Submit(commandBufferHandles: [14]);
        low.Signal(commandBufferHandles: [], device: device, graphicsQueue: logical.GraphicsQueue, semaphore: 55, value: 1UL);
        queue.FlushBatch();
        Assert.Equal(actual: Calls, expected: ["submit fence=0 infos=1:9", "submit fence=0 infos=1:10", "submit fence=0 infos=1:11", "submit fence=0 infos=1:12", "queue idle", "submit fence=0 infos=1:13", "device idle", "submit fence=0 infos=1:14", "submit fence=0 infos=0:0"]);

        // A queue family read hands nothing over; an empty fenced submission splits the batch and still arms its fence.
        Calls.Clear();
        queue.BeginBatch();
        queue.Submit(commandBufferHandles: [16]);
        _ = logical.GraphicsQueueFamilyIndex;
        Assert.Empty(collection: Calls);
        queue.Submit(commandBufferHandles: [], fence: first);
        Assert.Equal(actual: Calls, expected: ["submit fence=0 infos=1:16", $"submit fence={First} infos=0:0"]);
        Assert.False(condition: first.IsSignaled);
        sync.Signal(handle: First);
        first.Wait();
        queue.FlushBatch();
    }

    private static VulkanProcResolver Procedures() => new(getDeviceProcAddr: &Resolve, getInstanceProcAddr: &Resolve);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint Resolve(nint handle, byte* name) => (Marshal.PtrToStringUTF8(ptr: ((nint)name)) switch {
        "vkQueueSubmit" => ((nint)((delegate* unmanaged[Cdecl]<nint, uint, VkSubmitInfo*, nint, VkResult>)&Submit)),
        "vkQueueBindSparse" => ((nint)((delegate* unmanaged[Cdecl]<nint, uint, VkBindSparseInfo*, nint, VkResult>)&BindSparse)),
        "vkCreateSemaphore" => ((nint)((delegate* unmanaged[Cdecl]<nint, nint, nint, nint*, VkResult>)&CreateSemaphore)),
        "vkDestroySemaphore" => ((nint)((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&DestroySemaphore)),
        "vkQueueWaitIdle" => ((nint)((delegate* unmanaged[Cdecl]<nint, VkResult>)&QueueIdle)),
        _ => ((nint)((delegate* unmanaged[Cdecl]<void>)&Trap)),
    });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Trap() => Environment.FailFast(message: "The batch law reached an unwired native entry point.");
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static VkResult Submit(nint queue, uint count, VkSubmitInfo* submits, nint fence) {
        var infos = new List<string>();

        for (var index = 0; (index < count); index++) {
            var info = submits[index];
            var timeline = ((VkTimelineSemaphoreSubmitInfo*)info.PNext);

            var wait = ((info.WaitSemaphoreCount == 0) ? "0"
                : ((((nint*)info.PWaitSemaphores)[0] == Joined) ? "join" : $"{*((ulong*)timeline->PWaitSemaphoreValues)}"));

            SparseCalls?.Add(item: $"submit {queue} commands={info.CommandBufferCount} wait={wait} signal={((info.SignalSemaphoreCount == 0) ? 0 : *((ulong*)timeline->PSignalSemaphoreValues))}");
            infos.Add(item: $"{submits[index].CommandBufferCount}:{((submits[index].CommandBufferCount == 0) ? 0 : ((nint*)submits[index].PCommandBuffers)[0])}");
        }
        Calls!.Add(item: $"submit fence={fence} infos={string.Join(separator: ",", values: infos)}");

        return VkResult.Success;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static VkResult CreateSemaphore(nint device, nint info, nint allocator, nint* semaphore) { *semaphore = (55 + Semaphores++); return VkResult.Success; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DestroySemaphore(nint device, nint semaphore, nint allocator) { }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static VkResult BindSparse(nint queue, uint count, VkBindSparseInfo* info, nint fence) {
        var timeline = ((VkTimelineSemaphoreSubmitInfo*)info->PNext);
        var buffers = ((VkSparseBufferMemoryBindInfo*)info->PBufferBinds);
        var range = ((VkSparseMemoryBind*)buffers->PBinds);

        // A second signal is the binary semaphore the graphics queue's join waits on.
        if (info->SignalSemaphoreCount == 2) { Joined = ((nint*)info->PSignalSemaphores)[1]; }
        SparseCalls!.Add(item: $"bind {queue} wait={*((ulong*)timeline->PWaitSemaphoreValues)} signal={*((ulong*)timeline->PSignalSemaphoreValues)}{((info->SignalSemaphoreCount == 2) ? "+join" : "")} buffer={buffers->Buffer} range={range->ResourceOffset}+{range->Size} memory={range->Memory}+{range->MemoryOffset}");
        return (FailSparse ? VkResult.ErrorOutOfDeviceMemory : VkResult.Success);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static VkResult QueueIdle(nint queue) {
        Calls!.Add(item: "queue idle");

        return VkResult.Success;
    }

    private sealed class Context(VulkanLogicalDevice logical) : IVulkanDeviceContext {
        public VulkanInstance Instance => throw new NotSupportedException();
        public VulkanLogicalDevice LogicalDevice => logical;
        public VkPhysicalDevice PhysicalDevice => throw new NotSupportedException();
        public VulkanSurface Surface => throw new NotSupportedException();
    }
    private sealed class LogicalApi : IVulkanLogicalDeviceApi {
        public VkResult CreateLogicalDevice(VulkanLogicalDeviceCreateRequest request, out VulkanDeviceCommands? device) => throw new NotSupportedException();
        public void DestroyDevice(VulkanDeviceCommands device) { }
        public nint GetDeviceQueue(VulkanDeviceCommands device, uint queueFamilyIndex, uint queueIndex) => throw new NotSupportedException();
        public VkResult WaitIdle(VulkanDeviceCommands device) {
            Calls!.Add(item: "device idle");

            return VkResult.Success;
        }
    }
    // Fences numbered in creation order, signaled only when the law says so, and unsignaled again by a reset.
    private sealed class SynchronizationApi : IVulkanFrameSynchronizationApi {
        private readonly HashSet<nint> m_signaled = [];
        private nint m_next = First;

        public void Signal(nint handle) => m_signaled.Add(item: handle);
        public VkResult CreateFence(VulkanFrameSynchronizationCreateRequest request, out nint fenceHandle) {
            fenceHandle = m_next++;

            return VkResult.Success;
        }
        public VkResult CreateSemaphore(VulkanFrameSynchronizationCreateRequest request, out nint semaphoreHandle) => throw new NotSupportedException();
        public void DestroyFence(VulkanDeviceCommands device, nint fenceHandle) { }
        public void DestroySemaphore(VulkanDeviceCommands device, nint semaphoreHandle) => throw new NotSupportedException();
        public VkResult GetFenceStatus(VulkanDeviceCommands device, nint fenceHandle) => (m_signaled.Contains(item: fenceHandle) ? VkResult.Success : VkResult.NotReady);
        public VkResult ResetFence(VulkanDeviceCommands device, nint fenceHandle) {
            Calls!.Add(item: $"reset {fenceHandle}");
            _ = m_signaled.Remove(item: fenceHandle);

            return VkResult.Success;
        }
        public VkResult WaitForFence(VulkanDeviceCommands device, nint fenceHandle, ulong timeout) {
            Calls!.Add(item: $"wait {fenceHandle}");

            return VkResult.Success;
        }
    }
}
