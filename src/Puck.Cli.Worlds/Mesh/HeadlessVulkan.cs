using Microsoft.Extensions.DependencyInjection;
using Puck.Abstractions.Gpu;
using Puck.Memory;
using Puck.Vulkan;
using Puck.Vulkan.Presentation;

namespace Puck.Cli.Mesh;

/// <summary>Brings up the headless Vulkan device the device verbs (<c>mesh replay-bake</c>, <c>shaders statistics</c>)
/// run on: whichever device the Vulkan loader picks, which the loader's and driver's own environment chooses and
/// configures.</summary>
internal static class HeadlessVulkan {
    /// <summary>Creates the device.</summary>
    /// <param name="applicationName">The application name the instance is created with.</param>
    /// <param name="validation">Whether the device runs under the Khronos validation layer.</param>
    /// <param name="nameObjects">Whether the device names its objects, which also makes every pipeline it creates report
    /// the driver's statistics for it on standard error.</param>
    /// <returns>The device, owned by the caller.</returns>
    /// <exception cref="GpuDeviceUnavailableException">The host has no usable Vulkan device.</exception>
    public static VulkanHeadlessDevice Create(string applicationName, bool validation, bool nameObjects) {
        var level = (validation ? GpuValidation.Basic : GpuValidation.Off);
        var provider = new ServiceCollection()
            .AddPuckAllocator()
            .AddVulkanNativeApis()
            .AddVulkanFactories()
            .AddSingleton(implementationInstance: new VulkanRendererOptions { ApplicationName = applicationName, NameObjects = nameObjects, Validation = level })
            .AddSingleton(implementationInstance: new VulkanQueueSubmitter())
            .BuildServiceProvider();

        return VulkanHeadlessDevice.Create(applicationName: applicationName, provider: provider, validation: level);
    }
}
