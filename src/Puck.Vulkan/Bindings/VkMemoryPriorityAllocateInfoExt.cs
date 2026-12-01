using System.Runtime.InteropServices;

namespace Puck.Vulkan.Bindings;

/// <summary>
/// Chained onto a <c>VkMemoryAllocateInfo</c> to set the allocation's priority, which the device's memory manager weighs
/// when it must demote memory (<c>VK_EXT_memory_priority</c>).
/// </summary>
/// <remarks>
/// 1:1 ABI mirror of VkMemoryPriorityAllocateInfoEXT (vulkan_core.h, SDK 1.4).
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct VkMemoryPriorityAllocateInfoExt {
    /// <summary>The type of this structure (<c>VK_STRUCTURE_TYPE_MEMORY_PRIORITY_ALLOCATE_INFO_EXT</c>, 1000238001).</summary>
    public uint SType;
    /// <summary>A pointer to the next structure in the chain, or <see langword="null"/>.</summary>
    public nint PNext;
    /// <summary>The priority, from zero to one; an allocation without this structure has one half.</summary>
    public float Priority;
}
