using System.Diagnostics;
using System.Runtime.Versioning;
using Puck.Abstractions.Gpu;
using Puck.DirectX.Apis;
using Puck.DirectX.Interop;
using Puck.Testing;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.System.Com;
using Xunit;

namespace Puck.DirectX.Tests;

/// <summary>A teardown past its deadline (<see cref="GpuTeardown.Deadline"/>): the queue waits on a fence nothing signals,
/// so the device's drain neither finishes nor is proven lost, and the context keeps the device, with every object on it,
/// until the process exits. The owners that release their objects after it, in the teardown's order, release nothing
/// their device's queued work may still read, and say nothing: no throw, as an owner releasing after its device would
/// otherwise draw. The law runs in a process of its own, which it starts: Direct3D 12 hands every context on an adapter
/// the one device, so a device kept until the process exits would stand in every later law's, and a debug-layer law
/// enabling the layer removes whatever device stands.</summary>
[SupportedOSPlatform("windows10.0.10240")]
[Trait("Category", "Gpu")]
public sealed class DirectXTeardownDeadlineLawTests {
    private const string ChildVariable = "PUCK_TEARDOWN_DEADLINE_LAW";

    [Fact]
    public async Task OwnersReleasingAfterATeardownPastItsDeadlineKeepTheirObjectsQuietly() {
        if (Environment.GetEnvironmentVariable(variable: ChildVariable) is null) {
            await InChild(method: nameof(OwnersReleasingAfterATeardownPastItsDeadlineKeepTheirObjectsQuietly));
            return;
        }
        KeepPastTheDeadline();
    }
    // The law's body, in its own process: the device kept, then the owners' releases.
    private static unsafe void KeepPastTheDeadline() {
        var context = DirectXTestDevices.Warp();
        var device = ((ID3D12Device*)context.Device.Handle);
        var buffer = new DirectXGpuBufferFactory(deviceContext: context).CreateHostVisible(
            name: default,
            sizeBytes: 256,
            usage: GpuBufferUsage.Storage
        );
        var image = new DirectXGpuExportableImage(
            access: DirectXExportableImageAccess.ForeignWrite,
            format: GpuPixelFormat.R8G8B8A8Unorm,
            request: new DirectXGpuImageRequest(DeviceContext: context, Format: DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, Height: 4, Width: 4),
            usage: GpuImageUsage.ColorAttachment
        );

        device->CreateFence(
            Flags: default,
            InitialValue: 0,
            ppFence: out ID3D12Fence* fence
        );
        try {
            Assert.True(condition: DirectXDeviceCommandCalls.Of(deviceContext: context).QueueWait(
                fence: fence,
                queue: ((ID3D12CommandQueue*)context.CommandQueueHandle),
                value: 1
            ).Succeeded);
            context.Dispose();
            Assert.True(condition: GpuTeardown.IsKept(closure: context), userMessage: "The device's drain finished or was proven lost, so no teardown passed its deadline.");
            buffer.Dispose();
            image.Dispose();
        } finally {
            // The kept queue goes on; its device stays kept until the process exits.
            fence->Signal(Value: 1);
            _ = ((IUnknown*)fence)->Release();
        }
    }

    // Runs this suite's `method` alone in a child of the shared host, the variable set so it runs its body, and holds
    // that exactly that one law ran and passed.
    private static async Task InChild(string method) {
        var start = new ProcessStartInfo(fileName: (Environment.ProcessPath ?? "dotnet")) {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };

        start.ArgumentList.Add(item: typeof(DirectXTeardownDeadlineLawTests).Assembly.Location);
        start.ArgumentList.Add(item: "--filter-method");
        start.ArgumentList.Add(item: $"{typeof(DirectXTeardownDeadlineLawTests).FullName}.{method}");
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
