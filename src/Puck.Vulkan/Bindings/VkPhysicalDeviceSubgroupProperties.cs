using System.Runtime.InteropServices;

namespace Puck.Vulkan.Bindings;

/// <summary>
/// Receives a physical device's subgroup support through a <c>VkPhysicalDeviceProperties2</c> <c>pNext</c> chain
/// (Vulkan 1.1 core): the shader stages that may run subgroup operations and the classes of operation they may run.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct VkPhysicalDeviceSubgroupProperties {
    /// <summary>The type of this structure, as a <c>VkStructureType</c> value
    /// (<c>VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_SUBGROUP_PROPERTIES</c>).</summary>
    public uint SType;
    /// <summary>A pointer to the next structure in the chain, or zero.</summary>
    public nint PNext;
    /// <summary>The default number of invocations in a subgroup.</summary>
    public uint SubgroupSize;
    /// <summary>The <c>VkShaderStageFlags</c> of the stages that may run subgroup operations.</summary>
    public uint SupportedStages;
    /// <summary>The <c>VkSubgroupFeatureFlags</c> of the operation classes those stages may run.</summary>
    public uint SupportedOperations;
    /// <summary>Whether quad operations run in every stage, as a <c>VkBool32</c>.</summary>
    public uint QuadOperationsInAllStages;
}
