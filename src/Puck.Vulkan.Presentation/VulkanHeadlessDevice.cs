using Microsoft.Extensions.DependencyInjection;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Windowing;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;

namespace Puck.Vulkan.Presentation;

/// <summary>A Vulkan device with no surface, for compute work outside a presentation (a kernel replay, a device law): the
/// first physical device with a graphics queue family, a discrete one first, brought up through the presenter's own
/// registrations and holding the services <see cref="VulkanPresenterServiceRegistration.DeviceServices"/> creates for it,
/// as a presented device's are. The device owns the service provider it was created from, and disposing it destroys the
/// device, its instance and the provider.</summary>
public sealed class VulkanHeadlessDevice : IVulkanDeviceContext, IGpuDeviceContext, IDisposable {
    private readonly ServiceProvider m_provider;

    private bool m_disposed;

    private VulkanHeadlessDevice(ServiceProvider provider, VulkanInstance instance, VulkanLogicalDevice device, string name, long adapterLuid) {
        m_provider = provider;
        AdapterLuid = adapterLuid;
        Instance = instance;
        LogicalDevice = device;
        device.Commands.TrackTeardown(owner: this);
        Name = name;
        Services = VulkanPresenterServiceRegistration.DeviceServices(serviceProvider: provider)(this);
    }

    /// <inheritdoc/>
    public long AdapterLuid { get; }
    /// <inheritdoc/>
    public GpuDeviceCapabilities? Capabilities => LogicalDevice.Capabilities;
    /// <inheritdoc/>
    public GpuDeviceIdentity? Identity => LogicalDevice.Identity;
    /// <inheritdoc/>
    public VulkanInstance Instance { get; }
    /// <inheritdoc/>
    public VulkanLogicalDevice LogicalDevice { get; }
    /// <inheritdoc/>
    public GpuMemoryProfile MemoryProfile => LogicalDevice.MemoryProfile;
    /// <inheritdoc/>
    /// <remarks>A headless device takes no memory reading: it reads <see cref="GpuMemoryReading.Absent"/>.</remarks>
    public GpuMemoryReading MemoryReading => GpuMemoryReading.Absent;
    /// <summary>Gets the physical device's name, as its driver reports it.</summary>
    public string Name { get; }
    /// <inheritdoc/>
    public VkPhysicalDevice PhysicalDevice => LogicalDevice.PhysicalDevice;
    /// <inheritdoc/>
    public GpuDeviceServices Services { get; }
    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">Always: a headless device has no surface.</exception>
    public VulkanSurface Surface => throw new NotSupportedException(message: "A headless device has no surface.");

    /// <summary>Brings a device up from a service provider holding the Vulkan native APIs and factories
    /// (<see cref="VulkanPresenterServiceRegistration.AddVulkanNativeApis"/>,
    /// <see cref="VulkanPresenterServiceRegistration.AddVulkanFactories"/>), a <see cref="VulkanRendererOptions"/>, a
    /// <see cref="VulkanQueueSubmitter"/> and an allocator.</summary>
    /// <param name="applicationName">The application name the instance is created with.</param>
    /// <param name="validation">The validation the instance runs under.</param>
    /// <param name="provider">The service provider, which the device owns from this call on, even when it throws.</param>
    /// <param name="debugOutput">The writer the instance's debug messages go to, or <see langword="null"/> for the engine diagnostic sink.</param>
    /// <returns>The device, owned by the caller.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="provider"/> is <see langword="null"/>.</exception>
    /// <exception cref="GpuDeviceUnavailableException">The host has no Vulkan loader or driver, no device with a graphics
    /// queue family, or the device could not be created.</exception>
    public static VulkanHeadlessDevice Create(string applicationName, GpuValidation validation, ServiceProvider provider, TextWriter? debugOutput = null) {
        ArgumentNullException.ThrowIfNull(argument: provider);

        VulkanInstance? instance = null;
        VulkanLogicalDevice? device = null;

        try {
            instance = provider.GetRequiredService<IVulkanInstanceFactory>().Create(
                applicationName: applicationName,
                debugOutput: debugOutput,
                displayKind: NativeDisplayKind.Headless,
                validation: validation
            );

            var physicalDeviceApi = provider.GetRequiredService<IVulkanPhysicalDeviceApi>();
            var candidates = physicalDeviceApi.EnumeratePhysicalDevices(instance: instance.Commands)
                .Select(selector: handle => (
                    Handle: handle,
                    Type: physicalDeviceApi.GetPhysicalDeviceType(instance: instance.Commands, physicalDeviceHandle: handle),
                    Graphics: physicalDeviceApi.GetQueueFamilies(instance: instance.Commands, physicalDeviceHandle: handle)
                        .FirstOrDefault(predicate: static family => ((0U != family.QueueCount) && (0 != (family.Flags & VkQueueFlags.Graphics))))
                ))
                .Where(predicate: static candidate => (0U != candidate.Graphics.QueueCount))
                .OrderBy(keySelector: static candidate => ((candidate.Type == VkPhysicalDeviceType.DiscreteGpu) ? 0 : 1))
                .ToArray();

            if (candidates.Length == 0) {
                throw new GpuDeviceUnavailableException(backend: "vulkan", reason: "no Vulkan device with a graphics queue family on this host");
            }

            var chosen = candidates[0];
            var physicalDevice = new VkPhysicalDevice(
                deviceType: chosen.Type,
                handle: chosen.Handle,
                queueFamilySelection: new VulkanQueueFamilySelection(
                    graphicsFamilyIndex: chosen.Graphics.Index,
                    presentFamilyIndex: chosen.Graphics.Index
                )
            );

            device = provider.GetRequiredService<IVulkanLogicalDeviceFactory>().Create(
                instance: instance,
                physicalDevice: physicalDevice
            );

            return new VulkanHeadlessDevice(
                adapterLuid: physicalDeviceApi.GetDeviceLuid(instance: instance.Commands, physicalDeviceHandle: chosen.Handle),
                device: device,
                instance: instance,
                name: physicalDeviceApi.GetDeviceName(instance: instance.Commands, physicalDeviceHandle: chosen.Handle),
                provider: provider
            );
        } catch {
            TearDown(device: device, instance: instance, provider: provider);

            throw;
        }
    }

    /// <summary>Waits for the device, a lost one counting as idle, disposes every object owners retired to it (<see cref="GpuDeviceRetirement.Drain"/>),
    /// then destroys the device, its instance and its service provider. Safe to call more than once.</summary>
    /// <exception cref="AggregateException">A retired object's disposal threw; the device is destroyed regardless.</exception>
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        m_disposed = true;
        // The teardown drain (GpuTeardown): a device neither drained nor proven lost by its deadline is kept, with every
        // object owners retired to it, until the process exits, since its queued work may still read them.
        if (GpuTeardown.Drain(device: this) == GpuTeardownOutcome.Kept) {
            return;
        }
        try {
            Services.Retirement.Drain();
        } finally {
            TearDown(device: LogicalDevice, instance: Instance, provider: m_provider);
        }
    }
    /// <inheritdoc/>
    public void RefreshMemoryReading() { }
    /// <inheritdoc/>
    public void PrioritizeMemory(string owner, GpuResidencyPriority priority) => LogicalDevice.Commands.Memory?.Priorities.Prefer(owner: owner, priority: priority);
    /// <summary>Waits until the device is idle.</summary>
    public void WaitIdle() => LogicalDevice.WaitIdle();

    private static void TearDown(VulkanLogicalDevice? device, VulkanInstance? instance, ServiceProvider provider) {
        try {
            device?.Dispose();
        } finally {
            try {
                instance?.Dispose();
            } finally {
                provider.Dispose();
            }
        }
    }
}
