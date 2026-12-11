using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

using Puck.Abstractions.Gpu;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;
using Xunit;

namespace Puck.Vulkan.Tests;

/// <summary>Holds <see cref="VulkanGpuRecorder.BeginBarriers"/> to the run it records, with no driver: a command table
/// whose <c>vkCmdPipelineBarrier</c> records the command buffer and the barriers it is handed. A run's barriers reach the
/// command buffer as one call when the run ends, a barrier outside a run reaches it at once, and the runs two threads
/// hold open on two command buffers at the same time each record their own barriers alone.</summary>
public sealed unsafe class VulkanBarrierRunLawTests {
    private const nint DeviceHandle = 0x0D00;

    // Every vkCmdPipelineBarrier the stand-in was handed: its command buffer and its buffer barriers. Each law reads only
    // the calls made on its own command buffers, so laws running side by side share the queue.
    private static readonly ConcurrentQueue<(nint CommandBuffer, uint Buffers)> Calls = new();

    [Fact]
    public void ARunRecordsItsBarriersAsOneCallWhenItEndsAndABarrierOutsideARunRecordsAtOnce() {
        const nint CommandBuffer = 0x1C00;
        var recorder = Recorder();

        recorder.BeginBarriers(commandBufferHandle: CommandBuffer);
        for (var buffer = 0; (buffer < 3); buffer++) {
            Order(buffer: (0x1A00 + buffer), commandBuffer: CommandBuffer, recorder: recorder);
        }
        Assert.Empty(collection: CallsOn(commandBuffer: CommandBuffer));
        recorder.EndBarriers(commandBufferHandle: CommandBuffer);
        Assert.Equal(expected: [3u], actual: CallsOn(commandBuffer: CommandBuffer));

        // The run is closed: the next barrier is its own call, and a second run starts empty.
        Order(buffer: 0x1A10, commandBuffer: CommandBuffer, recorder: recorder);
        Assert.Equal(expected: [3u, 1u], actual: CallsOn(commandBuffer: CommandBuffer));
        recorder.BeginBarriers(commandBufferHandle: CommandBuffer);
        Order(buffer: 0x1A11, commandBuffer: CommandBuffer, recorder: recorder);
        recorder.EndBarriers(commandBufferHandle: CommandBuffer);
        Assert.Equal(expected: [3u, 1u, 1u], actual: CallsOn(commandBuffer: CommandBuffer));
    }

    [Fact]
    public void ANestedRunRecordsOnceWhenItsOutermostRunEnds() {
        const nint CommandBuffer = 0x2C00;
        var recorder = Recorder();

        recorder.BeginBarriers(commandBufferHandle: CommandBuffer);
        Order(buffer: 0x2A00, commandBuffer: CommandBuffer, recorder: recorder);
        recorder.BeginBarriers(commandBufferHandle: CommandBuffer);
        Order(buffer: 0x2A01, commandBuffer: CommandBuffer, recorder: recorder);
        recorder.EndBarriers(commandBufferHandle: CommandBuffer);
        Assert.Empty(collection: CallsOn(commandBuffer: CommandBuffer));
        recorder.EndBarriers(commandBufferHandle: CommandBuffer);
        Assert.Equal(expected: [2u], actual: CallsOn(commandBuffer: CommandBuffer));
    }

    [Fact]
    public void RunsOpenOnTwoThreadsAtOnceEachRecordTheirOwnBarriers() {
        const int Rounds = 200;
        var recorder = Recorder();
        using var together = new Barrier(participantCount: 2);

        // Each thread holds a run open on its own command buffer while the other does, a different count of barriers a
        // thread, so a barrier that reached the other thread's run would show in its count.
        void Record(nint commandBuffer, int barriers) {
            for (var round = 0; (round < Rounds); round++) {
                recorder.BeginBarriers(commandBufferHandle: commandBuffer);
                _ = together.SignalAndWait(timeout: TimeSpan.FromSeconds(value: 30));
                for (var buffer = 0; (buffer < barriers); buffer++) {
                    Order(buffer: (commandBuffer + 1 + buffer), commandBuffer: commandBuffer, recorder: recorder);
                }
                _ = together.SignalAndWait(timeout: TimeSpan.FromSeconds(value: 30));
                recorder.EndBarriers(commandBufferHandle: commandBuffer);
            }
        }

        var other = new Thread(start: () => Record(commandBuffer: 0x4C00, barriers: 5));

        other.Start();
        Record(commandBuffer: 0x3C00, barriers: 2);
        Assert.True(condition: other.Join(timeout: TimeSpan.FromSeconds(value: 30)));
        Assert.Equal(expected: Enumerable.Repeat(element: 2u, count: Rounds), actual: CallsOn(commandBuffer: 0x3C00));
        Assert.Equal(expected: Enumerable.Repeat(element: 5u, count: Rounds), actual: CallsOn(commandBuffer: 0x4C00));
    }

    private static uint[] CallsOn(nint commandBuffer) => [.. Calls.Where(predicate: call => (call.CommandBuffer == commandBuffer)).Select(selector: static call => call.Buffers)];
    private static void Order(VulkanGpuRecorder recorder, nint commandBuffer, nint buffer) =>
        recorder.TransitionBuffer(
            bufferHandle: buffer,
            commandBufferHandle: commandBuffer,
            destinationAccessMask: GpuAccess.ShaderRead,
            destinationStageMask: GpuStage.ComputeShader,
            sourceAccessMask: GpuAccess.ShaderWrite,
            sourceStageMask: GpuStage.ComputeShader
        );
    private static VulkanGpuRecorder Recorder() {
        var commands = new VulkanDeviceCommands(
            deviceHandle: DeviceHandle,
            drawIndirectCountEnabled: false,
            multiDrawIndirectEnabled: false,
            memory: null,
            procedures: new VulkanProcResolver(
                getDeviceProcAddr: &Resolve,
                getInstanceProcAddr: &Resolve
            )
        );
        var context = new DeviceContext(device: new VulkanLogicalDevice(
            device: commands,
            graphicsQueue: default,
            logicalDeviceApi: new NoLogicalDeviceApi(),
            physicalDevice: default,
            presentQueue: default
        ));

        return new VulkanGpuRecorder(
            deviceContext: context,
            recordingApi: new VulkanNativeCommandBufferRecordingApi(allocator: new Puck.Abstractions.Memory.SystemAllocator())
        );
    }
    // A vkGetDeviceProcAddr stand-in: vkCmdPipelineBarrier records, and every other entry point resolves to a trap nothing
    // here reaches.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint Resolve(nint handle, byte* name) =>
        Encoding.UTF8.GetString(bytes: MemoryMarshal.CreateReadOnlySpanFromNullTerminated(value: name)) switch {
            "vkCmdPipelineBarrier" => ((nint)((delegate* unmanaged[Cdecl]<nint, uint, uint, uint, uint, void*, uint, void*, uint, void*, void>)&PipelineBarrier)),
            _ => NativeTraps.Inert,
        };
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PipelineBarrier(nint commandBuffer, uint sourceStages, uint destinationStages, uint dependencies, uint memoryCount, void* memory,
        uint bufferCount, void* buffers, uint imageCount, void* images) =>
        Calls.Enqueue(item: (commandBuffer, bufferCount));

    private sealed class DeviceContext(VulkanLogicalDevice device) : IVulkanDeviceContext {
        public VulkanInstance Instance => throw new NotSupportedException();
        public VulkanLogicalDevice LogicalDevice => device;
        public VkPhysicalDevice PhysicalDevice => throw new NotSupportedException();
        public VulkanSurface Surface => throw new NotSupportedException();
    }
    private sealed class NoLogicalDeviceApi : IVulkanLogicalDeviceApi {
        public VkResult CreateLogicalDevice(VulkanLogicalDeviceCreateRequest request, out VulkanDeviceCommands? device) => throw new NotSupportedException();
        public void DestroyDevice(VulkanDeviceCommands device) { }
        public nint GetDeviceQueue(VulkanDeviceCommands device, uint queueFamilyIndex, uint queueIndex) => throw new NotSupportedException();
    }
}
