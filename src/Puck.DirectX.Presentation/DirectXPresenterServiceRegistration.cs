using System.Runtime.Versioning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.DirectX.Apis;
using Puck.DirectX.Interfaces;
using Puck.DirectX.Interop;
using Puck.Hosting;
using Puck.Hosting.Jobs;
using Puck.Shaders;

namespace Puck.DirectX.Presentation;

/// <summary>
/// Composes the Direct3D 12 backend: the device context, all <c>IGpu*</c> adapters, and their
/// <see cref="HostCapabilityContribution"/>s. Pair it with a host that aggregates contributions and drives the
/// run loop. The device is created lazily — for cross-backend resource sharing, register your own
/// <see cref="DirectXDeviceContext"/> with a LUID provider before calling this.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public static class DirectXPresenterServiceRegistration {
    // The key the backend's GpuPipelineCacheWork is registered under, and the name its counts report.
    private const string PipelineCacheBackend = "directx";
    private const string PresentationWorkName = "presentation.directx";

    /// <summary>
    /// Registers the Direct3D 12 backend: the device context, which creates its neutral services
    /// (<see cref="IGpuDeviceContext.Services"/>) with itself, the optional surface export, the presenter, and the
    /// <see cref="IDirectXDeviceContext"/> / <see cref="IGpuDeviceContext"/> capability contributions.
    /// </summary>
    /// <param name="services">The service collection.</param>
    public static IServiceCollection AddDirectXPresenter(this IServiceCollection services) {
        services.AddGpuPipelineCacheWork(backend: PipelineCacheBackend);
        services.AddGpuQueueWork();
        services.AddGpuDeviceMemoryWork(backend: PipelineCacheBackend, owners: MemoryAccount.Shared.DeviceOwners(backend: PipelineCacheBackend));
        // The presenter's presentation counters live in the composition, keyed by backend, and are the counter source
        // world.counters reads, as the Vulkan backend's are, so a readout never resolves the device or the compositor.
        if (!services.Any(predicate: static descriptor => (descriptor.IsKeyedService && (descriptor.ServiceType == typeof(PresentationWork)) && Equals(objA: descriptor.ServiceKey, objB: PipelineCacheBackend)))) {
            var presentation = new PresentationWork(name: PresentationWorkName);

            services.AddKeyedSingleton(implementationInstance: presentation, serviceKey: PipelineCacheBackend);
            services.AddSingleton<IWorkCounterSource>(implementationInstance: presentation);
        }
        // The device is created lazily on the default adapter, or on WARP when the host's GpuDeviceOptions asks for the
        // software device; its pipeline library lives under the host's
        // GpuPipelineCacheStore when one is registered, and in memory otherwise. The debug layer follows the host's
        // GpuDeviceOptions, and is off when none is registered. Its services pass through the host's GpuCreationFaults
        // when one is registered.
        services.TryAddSingleton(implementationFactory: static sp => new DirectXDeviceContext(
            adapterLuid: 0,
            creationFaults: sp.GetService<GpuCreationFaults>(),
            deviceApi: ((sp.GetService<GpuDeviceOptions>()?.Software ?? false) ? new DirectXWarpDeviceApi() : new DirectXNativeDeviceApi()),
            minimumFeatureLevel: DirectXFeatureLevel.Level110,
            pipelineCacheStore: sp.GetService<GpuPipelineCacheStore>(),
            pipelineCacheWork: sp.GetRequiredKeyedService<GpuPipelineCacheWork>(serviceKey: PipelineCacheBackend)
        ) {
            Breadcrumbs = (sp.GetService<GpuDeviceOptions>()?.Breadcrumbs ?? false),
            NameObjects = (sp.GetService<GpuDeviceOptions>()?.NameObjects ?? false),
            Validation = (sp.GetService<GpuDeviceOptions>()?.Validation ?? GpuValidation.Off),
            Withheld = (sp.GetService<GpuDeviceOptions>()?.Withheld ?? GpuOptionalCapabilities.None),
            Memory = sp.GetRequiredKeyedService<GpuDeviceMemoryWork>(serviceKey: PipelineCacheBackend),
        });
        services.TryAddSingleton<IDirectXDeviceContext>(implementationFactory: static sp => sp.GetRequiredService<DirectXDeviceContext>());
        services.TryAddSingleton<IGpuDeviceContext>(implementationFactory: static sp => sp.GetRequiredService<DirectXDeviceContext>());

        // Neutral presentation preferences (present mode + surface format); a consumer may register its own
        // before calling this to override the defaults (Vsync + R8G8B8A8).
        services.TryAddSingleton(instance: new PresentationOptions());
        services.TryAddSingleton<IDirectXCommandListRecorder>(implementationFactory: static _ => new DirectXCommandListRecorder());
        // The composition's pass pipelines, which the display encode is an entry of; a host that registers its own shares it.
        services.TryAddSingleton<GpuPassPipelineCache>();
        services.TryAddSingleton<DirectXSurfaceCompositor>(implementationFactory: static sp => new DirectXSurfaceCompositor(
            commandListRecorder: sp.GetRequiredService<IDirectXCommandListRecorder>(),
            pipelines: sp.GetRequiredService<GpuPassPipelineCache>(),
            presentation: sp.GetRequiredKeyedService<PresentationWork>(serviceKey: PipelineCacheBackend),
            presentationOptions: sp.GetRequiredService<PresentationOptions>()
        ));
        services.TryAddSingleton(implementationFactory: static sp => new DirectXSurfacePresenter(
            compositor: sp.GetRequiredService<DirectXSurfaceCompositor>(),
            deviceContext: sp.GetRequiredService<DirectXDeviceContext>(),
            pipelines: sp.GetRequiredService<GpuPassPipelineCache>()
        ));
        services.TryAddSingleton<ISurfacePresenter>(implementationFactory: static sp => sp.GetRequiredService<DirectXSurfacePresenter>());

        services.AddSingleton(implementationFactory: static sp => new HostCapabilityContribution(
            CapabilityType: typeof(IDirectXDeviceContext),
            Instance: sp.GetRequiredService<DirectXDeviceContext>(),
            IsHeld: false
        ));
        services.AddSingleton(implementationFactory: static sp => new HostCapabilityContribution(
            CapabilityType: typeof(IGpuDeviceContext),
            Instance: sp.GetRequiredService<DirectXDeviceContext>(),
            IsHeld: false
        ));

        return services;
    }
}
