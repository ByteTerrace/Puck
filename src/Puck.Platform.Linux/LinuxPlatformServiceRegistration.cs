using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Puck.Abstractions.Pacing;
using Puck.Abstractions.Recording;
using Puck.Platform.Audio;
using Puck.Platform.Linux.Audio;
using Puck.Platform.Recording;

namespace Puck.Platform.Linux;

/// <summary>
/// Registers Puck.Platform.Linux's contribution behind the contracts <c>Puck.Platform</c> declares: native windowing
/// (the null clipboard + the Wayland/Xcb window backends), audio render through PipeWire
/// (<see cref="AddLinuxAudioRender"/>), and the recording graph's declining encoder/audio-source factories — no Linux
/// camera-capture backend exists yet, so <see cref="AddLinuxCameraCapture"/> registers the null services.
/// </summary>
public static class LinuxPlatformServiceRegistration {
    /// <summary>Registers the PipeWire <see cref="IAudioRenderDeviceFactory"/> on Linux; a no-op elsewhere. The factory
    /// loads libpipewire when it first opens a stream, so a machine without it, or without a running PipeWire server,
    /// declines each open with a reason and the world speaker service plays silent and retries.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddLinuxAudioRender(this IServiceCollection services) {
        ArgumentNullException.ThrowIfNull(services);

        if (OperatingSystem.IsLinux()) {
            services.TryAddSingleton<IAudioRenderDeviceFactory, PipeWireAudioRenderDeviceFactory>();
        }

        return services;
    }
    /// <summary>Registers the null camera and desktop-capture services.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddLinuxCameraCapture(this IServiceCollection services) {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ICameraCaptureService, NullCameraCaptureService>();
        services.TryAddSingleton<INativeImageCaptureService, NullNativeImageCaptureService>();

        return services;
    }
    /// <summary>Registers the null clipboard service and the Wayland/Xcb native-window backends.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddLinuxPlatformWindowing(this IServiceCollection services) {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IClipboardService, NullClipboardService>();
        services.TryAddEnumerable(descriptor: ServiceDescriptor.Singleton<INativeWindowBackend, WaylandNativeWindowBackend>());
        services.TryAddEnumerable(descriptor: ServiceDescriptor.Singleton<INativeWindowBackend, XcbNativeWindowBackend>());

        return services;
    }
    /// <summary>Registers the <see cref="LinuxPrecisionWaiter"/> the host loop's pacer sleeps on, on Linux; a no-op
    /// elsewhere, so a composition root for both desktops calls it beside <c>AddWindowsPrecisionWaiter</c>.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddLinuxPrecisionWaiter(this IServiceCollection services) {
        ArgumentNullException.ThrowIfNull(services);

        if (LinuxPrecisionWaiter.TryCreate() is { } waiter) {
            services.TryAddSingleton<IPrecisionWaiter>(instance: waiter);
        }

        return services;
    }
    /// <summary>Registers the declining video-encoder and audio-capture-source factories.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddLinuxRecordingPlatform(this IServiceCollection services) {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<RecordingSessionClock>();
        services.TryAddSingleton<IVideoEncoderFactory>(implementationFactory: static _ =>
            new DecliningVideoEncoderFactory(reason: "video encoding requires Windows Media Foundation"));
        services.TryAddSingleton<IAudioCaptureSourceFactory>(implementationFactory: static _ =>
            new DecliningAudioCaptureSourceFactory(reason: "audio capture requires Windows WASAPI"));

        return services;
    }
}
