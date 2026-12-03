using System.Reflection;
using System.Runtime.Versioning;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.DirectX.Apis;
using Puck.DirectX.Interop;
using Puck.DirectX.Presentation;
using Puck.Shaders;
using Puck.Testing;
using Windows.Win32.Graphics.Dxgi.Common;
using Xunit;

namespace Puck.DirectX.Tests;

/// <summary>Device-free laws for the compositor's source descriptor cache. An uninitialized swap chain presents
/// nothing, so Blit exercises its real descriptor decisions using fake bindings without opening a device.</summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed class DirectXSurfaceCompositorLawTests {
    [Fact]
    public void AReplacementAtTheSameResourceAddressRewritesTheSourceDescriptor() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Direct3D 12 exists only on Windows."); }

        var bindings = new FakeGpuDevice(countCalls: true);
        // The context never creates its device; a software API keeps even an accidental creation off the GPU.
        using var context = new DirectXDeviceContext(
            adapterLuid: 1L,
            deviceApi: new DirectXWarpDeviceApi(),
            minimumFeatureLevel: DirectXFeatureLevel.Level110
        );
        using var compositor = new DirectXSurfaceCompositor(
            commandListRecorder: new DirectXCommandListRecorder(),
            presentationOptions: new PresentationOptions(),
            pipelines: new GpuPassPipelineCache(),
            presentation: new PresentationWork(name: "presentation.directx")
        );

        typeof(DirectXSurfaceCompositor).GetField(bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic, name: "m_bindings")!.SetValue(obj: compositor, value: bindings);
        // The display encode stands built (EnsureEncode), so Blit reaches its descriptor decision rather than skipping the
        // present while the pipeline builds.
        var encodeDrawCommands = (DirectXDrawCommand[]?[])typeof(DirectXSurfaceCompositor).GetField(bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic, name: "m_encodeDrawCommands")!.GetValue(obj: compositor)!;

        Array.Fill(array: encodeDrawCommands, value: []);
        const nint Resource = 0x1234;
        var first = DirectXImageViews.Register(view: new DirectXImageView { Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, ResourceHandle = Resource });
        nint next = 0;

        Surface Image(nint handle, GpuPixelFormat format) => Surface.SameDeviceImage(format: format, height: 4, imageHandle: Resource, imageViewHandle: handle, width: 4);

        try {
            compositor.Blit(deviceContext: context, surface: Image(format: GpuPixelFormat.R8G8B8A8Unorm, handle: first));
            compositor.Blit(deviceContext: context, surface: Image(format: GpuPixelFormat.R8G8B8A8Unorm, handle: first));
            Assert.Equal(expected: 1, actual: bindings.Count(key: "IGpuBindings.WriteSampledImage"));

            DirectXImageViews.Release(handle: first);
            next = DirectXImageViews.Register(view: new DirectXImageView { Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, ResourceHandle = Resource });
            compositor.Blit(deviceContext: context, surface: Image(format: GpuPixelFormat.B8G8R8A8Unorm, handle: next));
            Assert.Equal(expected: 2, actual: bindings.Count(key: "IGpuBindings.WriteSampledImage"));
            Assert.False(condition: context.IsInitialized);
        } finally {
            DirectXImageViews.Release(handle: first);
            DirectXImageViews.Release(handle: next);
        }
    }
}
