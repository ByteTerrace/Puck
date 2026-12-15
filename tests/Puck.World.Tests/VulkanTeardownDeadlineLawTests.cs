using System.Diagnostics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Testing;
using Puck.Vulkan;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interop;
using Xunit;

namespace Puck.World.Tests;

[Trait("Category", "Gpu")]
public sealed class VulkanTeardownDeadlineLawTests {
    private const string ChildVariable = "PUCK_VULKAN_TEARDOWN_DEADLINE_LAW";

    [Fact]
    public async Task LateBufferAndImageReleasesLeaveAStalledDeviceIntact() {
        if (Environment.GetEnvironmentVariable(ChildVariable) is null) {
            await InChild(nameof(LateBufferAndImageReleasesLeaveAStalledDeviceIntact));
            return;
        }
        HoldQueueThroughTeardown();
    }

    // The test owns the host end of a timeline. Only this call can release the queued wait.
    [StructLayout(LayoutKind.Sequential)]
    private struct SignalInfo {
        public uint SType;
        public nint Next;
        public nint Semaphore;
        public ulong Value;
    }

    private static unsafe void HoldQueueThroughTeardown() {
        var context = HeadlessVulkanDevice.Create(nameof(VulkanTeardownDeadlineLawTests), validation: true);
        var logical = context.LogicalDevice;
        var commands = logical.Commands;
        var buffer = context.Services.BufferFactory.CreateHostVisible(sizeBytes: 256, usage: GpuBufferUsage.Storage, name: default);
        var image = context.Services.ImageFactory.Create(format: GpuPixelFormat.R8G8B8A8Unorm, width: 4, height: 4, usage: GpuImageUsage.Storage, name: default);
        var before = (buffer.BufferHandle, image.ImageHandle, image.ImageViewHandle);
        Assert.True(before.BufferHandle != 0 && before.ImageHandle != 0 && before.ImageViewHandle != 0);

        var signal = (delegate* unmanaged[Cdecl]<nint, in SignalInfo, VkResult>)new VulkanProcResolver().ResolveDeviceProc(commands.Handle, "vkSignalSemaphore"u8);
        var timeline = new VkSemaphoreTypeCreateInfo { SType = VkSemaphoreTypeCreateInfo.StructureType, SemaphoreType = VkSemaphoreTypeCreateInfo.Timeline };
        var create = new VkSemaphoreCreateInfo { SType = 9, PNext = (nint)(&timeline) };
        Assert.Equal(VkResult.Success, commands.CreateSemaphore(commands.Handle, in create, 0, out var semaphore));
        new VulkanQueueSubmitter().Submit(device: commands, graphicsQueue: logical.GraphicsQueue, commandBufferHandles: [], fenceHandle: 0, waitSemaphores: [semaphore], waitValues: [1UL]);
        try {
            context.Dispose();
            Assert.True(commands.IsKept);
            Assert.False(logical.IsDisposed);
            logical.TryWaitIdle();
            Assert.Throws<ObjectDisposedException>(logical.WaitIdle);
            buffer.Dispose();
            image.Dispose();
            Assert.Equal(before, (buffer.BufferHandle, image.ImageHandle, image.ImageViewHandle));
        } finally {
            var release = new SignalInfo { SType = 1000207005, Semaphore = semaphore, Value = 1 };
            Assert.Equal(VkResult.Success, signal(commands.Handle, in release));
        }
        // Only the test releases the stalled queue. Wait on the queue itself to include any late diagnostics,
        // without resubmitting the teardown's still-armed fence.
        var wait = (delegate* unmanaged[Cdecl]<nint, VkResult>)new VulkanProcResolver().ResolveDeviceProc(commands.Handle, "vkQueueWaitIdle"u8);
        Assert.Equal(VkResult.Success, wait(logical.GraphicsQueue.Handle));
        if (context.ValidationMessages.Count != 0) { Assert.Fail(string.Join(Environment.NewLine, context.ValidationMessages)); }
    }

    // Runs this suite's `method` alone in a child of the shared host, the variable set so it runs its body, and holds
    // that exactly that one law ran and passed.
    private static async Task InChild(string method) {
        var start = new ProcessStartInfo(fileName: (Environment.ProcessPath ?? "dotnet")) {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };

        start.ArgumentList.Add(item: typeof(VulkanTeardownDeadlineLawTests).Assembly.Location);
        start.ArgumentList.Add(item: "--filter-method");
        start.ArgumentList.Add(item: $"{typeof(VulkanTeardownDeadlineLawTests).FullName}.{method}");
        start.Environment[ChildVariable] = "1";

        using var child = Process.Start(startInfo: start)!;
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(token: TestContext.Current.CancellationToken);

        bound.CancelAfter(delay: TestLiveness.Bound);

        var output = child.StandardOutput.ReadToEndAsync(cancellationToken: bound.Token);
        var error = child.StandardError.ReadToEndAsync(cancellationToken: bound.Token);

        await child.WaitForExitAsync(cancellationToken: bound.Token);

        var said = ((await output) + (await error));

        Assert.True(condition: ((child.ExitCode == 0) && said.Contains(value: "succeeded: 1", comparisonType: StringComparison.Ordinal)), userMessage: $"The law's own process exited {child.ExitCode}:\n{said}");
    }
}
