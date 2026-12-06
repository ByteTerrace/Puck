using Puck.Abstractions.Waiting;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interop;

namespace Puck.Vulkan.Interfaces;

/// <summary>
/// Exposes the core Vulkan objects established during bootstrap — the instance, surface, physical device,
/// and logical device — as a single shared context for the layers built on top of them.
/// </summary>
public interface IVulkanDeviceContext {
    /// <summary>Gets the Vulkan instance.</summary>
    VulkanInstance Instance { get; }
    /// <summary>Gets the logical device.</summary>
    VulkanLogicalDevice LogicalDevice { get; }
    /// <summary>Gets the selected physical device.</summary>
    VkPhysicalDevice PhysicalDevice { get; }
    /// <summary>Gets the presentation surface.</summary>
    VulkanSurface Surface { get; }

    /// <summary>Holds the current logical device for one creation on any thread (<see cref="VulkanLogicalDevice.Hold"/>),
    /// so its destruction waits for the creation. A device refused because it is being destroyed is read again, and a
    /// replacement already in its place is held instead.</summary>
    /// <returns>The hold, which the creation disposes once, after its last call into the device.</returns>
    /// <exception cref="DeviceLostException">The current device is being destroyed and no replacement has taken its
    /// place, or the context has no device while it recreates one.</exception>
    ReleaseGate.Hold HoldDevice() {
        var device = LogicalDevice;

        while (true) {
            if (device.TryHold(hold: out var hold)) {
                return hold;
            }

            var current = LogicalDevice;

            if (ReferenceEquals(objA: current, objB: device)) {
                throw new DeviceLostException(message: "The Vulkan device is being destroyed; a creation for it is refused.");
            }

            device = current;
        }
    }
}
