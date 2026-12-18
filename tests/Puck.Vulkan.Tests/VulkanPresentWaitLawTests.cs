using Puck.Abstractions;
using Puck.Abstractions.Presentation;
using Puck.Testing;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;
using Xunit;

namespace Puck.Vulkan.Tests;

/// <summary>
/// Laws over the presenter's closed-loop present timing (<see cref="VulkanFramePresenter"/>) on a CPU driver whose
/// presents display only when the law says so: the timing sample after each present only polls, the queue wait gives a
/// present a bounded time, and after a run of presents that never display the queue wait only polls too, so the pacer
/// paces the pump, until a poll sees a present displayed and the bounded wait resumes. A hard error stops present-wait
/// for the device: later presents carry no id and nothing waits.
/// </summary>
public sealed unsafe class VulkanPresentWaitLawTests {
    private const ulong Bound = 50_000_000UL;

    [Fact]
    public void ARefusedPresentCannotSendTheFrameSlotBackToTheDriverToWait() {
        var device = new VulkanDeviceCommands(17, Procedures(), deviceFaultEnabled: false);
        using var logical = new VulkanLogicalDevice(device, default, new VkQueue(familyIndex: 0, handle: 31), new VkQueue(familyIndex: 0, handle: 32), new LogicalApi());
        var presenter = new VulkanFramePresenter(framePresentationApi: new PresentationApi { SubmitResult = VkResult.ErrorOutOfDeviceMemory });
        var resources = new VulkanCommandResources(device, [41], 40, new CommandResourcesApi());
        using var frame = new VulkanFrameSynchronization(device, 50, 51, [52], new SignaledFences());
        var swapchain = new VulkanSwapchain(60, device, default(DisplayOutput), 8, 8, 2, new SwapchainApi(), 0UL);

        Assert.Throws<VulkanException>(testCode: () => presenter.Present(resources, frame, logical, 0, static (_, _) => { }, swapchain));
        Assert.Contains("ErrorOutOfDeviceMemory", Assert.Throws<InvalidOperationException>(testCode: () => frame.WaitForInFlightFence()).Message);
        Assert.Throws<InvalidOperationException>(testCode: () => frame.PollInFlightFence());
    }
    [Fact]
    public void APresentThatNeverDisplaysCostsTheQueueWaitABoundedRunAndThenOnlyPolls() {
        var diagnostics = new RecordingEngineDiagnostics(onlySource: "Puck.Vulkan");
        using var capture = EngineDiagnostics.Capture(sink: diagnostics);
        var device = new VulkanDeviceCommands(17, Procedures(), deviceFaultEnabled: false);
        using var logical = new VulkanLogicalDevice(device, default, new VkQueue(familyIndex: 0, handle: 31), new VkQueue(familyIndex: 0, handle: 32), new LogicalApi());
        var sync = new SignaledFences();
        var api = new PresentationApi();
        var presenter = new VulkanFramePresenter(framePresentationApi: api);
        var resources = new VulkanCommandResources(device, [41], 40, new CommandResourcesApi());
        var frame = new VulkanFrameSynchronization(device: device, frameSynchronizationApi: sync, imageAvailableSemaphoreHandle: 50, inFlightFenceHandle: 51, renderFinishedSemaphoreHandles: [52]);
        var swapchain = new VulkanSwapchain(60, device, default(DisplayOutput), 8, 8, 2, new SwapchainApi(), 0UL);

        void Frame() {
            api.Queue();
            _ = presenter.TryWaitForPresentQueue(logicalDevice: logical, serviceFor: TimeSpan.Zero, swapchain: swapchain);
            Assert.True(condition: (presenter.Present(resources, frame, logical, 0, static (_, _) => { }, swapchain).Result == VulkanFramePresentationResult.Presented));
        }

        // Presents 1 and 2 have nothing two back to wait for; from present 3 on the sample polls present N−2 and the queue
        // wait before each frame gives it the bound. Four bounded waits in a row that time out make the queue wait poll.
        for (var index = 0; (index < 8); index++) { Frame(); }

        Assert.Equal(expected: [1UL, 2UL, 3UL, 4UL, 5UL, 6UL, 7UL, 8UL], actual: api.Presented);
        Assert.Equal(
            expected: ["queue 1 50", "sample 1 0", "queue 2 50", "sample 2 0", "queue 3 50", "sample 3 0", "queue 4 50", "sample 4 0", "queue 5 0", "sample 5 0", "queue 6 0", "sample 6 0"],
            actual: api.Waits
        );
        Assert.False(condition: presenter.TryGetPresentTiming(presentCount: out _, presentTimestampTicks: out _));

        // Once a poll sees a present displayed the swapchain paces again, and the next queue wait gives the bound.
        api.Waits.Clear();
        api.Displayed = 7UL;
        api.Queue();
        Assert.True(condition: presenter.TryWaitForPresentQueue(logicalDevice: logical, serviceFor: TimeSpan.Zero, swapchain: swapchain));
        Assert.False(condition: presenter.TryWaitForPresentQueue(logicalDevice: logical, serviceFor: TimeSpan.Zero, swapchain: swapchain));
        Assert.True(condition: (presenter.Present(resources, frame, logical, 0, static (_, _) => { }, swapchain).Result == VulkanFramePresentationResult.Presented));
        api.Queue();
        Assert.False(condition: presenter.TryWaitForPresentQueue(logicalDevice: logical, serviceFor: TimeSpan.Zero, swapchain: swapchain));
        Assert.Equal(expected: ["queue 7 0", "sample 7 0", "queue 8 50"], actual: api.Waits);
        Assert.True(condition: presenter.TryGetPresentTiming(presentCount: out var count, presentTimestampTicks: out _));
        Assert.Equal(actual: count, expected: 1U);

        // A hard error stops present-wait for the device: the next present carries no id and nothing waits again.
        api.Waits.Clear();
        api.Hard = true;
        Assert.True(condition: (presenter.Present(resources, frame, logical, 0, static (_, _) => { }, swapchain).Result == VulkanFramePresentationResult.Presented));
        Frame();
        Assert.Equal(expected: ["sample 8 0"], actual: api.Waits);
        Assert.Equal(expected: 0UL, actual: api.Presented[^1]);
        Assert.Contains(collection: diagnostics.Entries, filter: static entry => entry.Line.Contains(comparisonType: StringComparison.Ordinal, value: "disabling closed-loop present timing"));
    }
    [Fact]
    public void RecordingTheAcquiredImagePassesEachFramesInputsWithoutAllocating() {
        var device = new VulkanDeviceCommands(17, Procedures(), deviceFaultEnabled: false);
        using var logical = new VulkanLogicalDevice(device, default, new VkQueue(familyIndex: 0, handle: 31), new VkQueue(familyIndex: 0, handle: 32), new LogicalApi());
        var api = new PresentationApi { Timed = false };
        var presenter = new VulkanFramePresenter(framePresentationApi: api);
        var resources = new VulkanCommandResources(device, [41], 40, new CommandResourcesApi());
        using var frame = new VulkanFrameSynchronization(device, 50, 51, [52], new SignaledFences());
        var swapchain = new VulkanSwapchain(60, device, default(DisplayOutput), 8, 8, 2, new SwapchainApi(), 0UL);
        var recorded = new int[256];

        _ = api.Presented.EnsureCapacity(capacity: recorded.Length);
        var bytes = Puck.Abstractions.Counting.AllocationWindow.Least(() => {
            api.Presented.Clear();
            Array.Clear(array: recorded);
            for (var index = 0; (index < recorded.Length); index++) {
                _ = presenter.Present(resources, frame, logical, (recorded, index),
                    static (state, image) => state.recorded[state.index] = ((1 + state.index) + ((int)image)), swapchain);
            }
        });

        Assert.Equal(actual: bytes, expected: 0L);
        Assert.Equal(recorded.Length, api.Presented.Count);
        Assert.Equal(Enumerable.Range(1, recorded.Length), recorded);
    }

    private static VulkanProcResolver Procedures() => NativeTraps.FatalProcedures();

    // Presents display up to Displayed; a wait on a later present times out, or fails hard once the law says so. A wait
    // after a present is the timing sample, and one after Queue is the queue wait.
    private sealed class PresentationApi : IVulkanFramePresentationApi {
        private bool m_presented;

        public void Queue() => m_presented = false;

        public ulong Displayed { get; set; }
        public bool Hard { get; set; }

        public List<ulong> Presented { get; } = [];
        public List<string> Waits { get; } = [];

        public VkResult AcquireNextImage(VulkanFrameAcquireRequest request, ulong timeoutNanoseconds, out uint imageIndex) {
            imageIndex = 0U;

            return VkResult.Success;
        }
        public VkResult Present(VulkanPresentRequest request) {
            Presented.Add(item: request.PresentId);
            m_presented = true;

            return VkResult.Success;
        }

        public VkResult SubmitResult { get; init; } = VkResult.Success;

        public VkResult Submit(VulkanFrameSubmitRequest request) => SubmitResult;
        public VkResult Submit(VulkanDeviceCommands device, nint graphicsQueueHandle, nint commandBufferHandle, nint fenceHandle) => throw new NotSupportedException();

        public bool Timed { get; init; } = true;

        public bool SupportsPresentWait(VulkanDeviceCommands device) => Timed;
        public VkResult WaitForPresent(VulkanDeviceCommands device, nint swapchainHandle, ulong presentId, ulong timeoutNanoseconds) {
            Waits.Add(item: $"{(m_presented ? "sample" : "queue")} {presentId} {(timeoutNanoseconds / 1_000_000UL)}");
            Assert.True(condition: (timeoutNanoseconds is 0UL or Bound));

            if (Hard) {
                return VkResult.ErrorUnknown;
            }

            return ((presentId <= Displayed) ? VkResult.Success : VkResult.Timeout);
        }
    }
    private sealed class LogicalApi : IVulkanLogicalDeviceApi {
        public VkResult CreateLogicalDevice(VulkanLogicalDeviceCreateRequest request, out VulkanDeviceCommands? device) => throw new NotSupportedException();
        public void DestroyDevice(VulkanDeviceCommands device) { }
        public nint GetDeviceQueue(VulkanDeviceCommands device, uint queueFamilyIndex, uint queueIndex) => throw new NotSupportedException();
    }
    private sealed class CommandResourcesApi : IVulkanCommandResourcesApi {
        public VkResult AllocateCommandBuffers(VulkanCommandBufferAllocateRequest request, nint buffer, uint commandBufferCount) => throw new NotSupportedException();
        public VkResult CreateCommandPool(VulkanCommandPoolCreateRequest request, out nint commandPoolHandle) => throw new NotSupportedException();
        public void DestroyCommandPool(VulkanDeviceCommands device, nint commandPoolHandle) { }
    }
    private sealed class SwapchainApi : IVulkanSwapchainApi {
        public VkResult CreateSwapchain(VulkanSwapchainCreateRequest request, out nint swapchainHandle) => throw new NotSupportedException();
        public void DestroySwapchain(VulkanDeviceCommands device, nint swapchainHandle) { }
    }
}
