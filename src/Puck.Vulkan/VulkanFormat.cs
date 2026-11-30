namespace Puck.Vulkan;

/// <summary>
/// The <c>VkFormat</c> values the backend names: images, image views and offscreen render targets, vertex attributes
/// and acceleration-structure vertices. Each value is the Vulkan registry's (<c>vk.xml</c>, the <c>VkFormat</c> enum); a
/// format the backend needs is added here, never as a private constant beside its one caller.
/// </summary>
public static class VulkanFormat {
    /// <summary>The <c>VK_FORMAT_A2B10G10R10_UNORM_PACK32</c> value.</summary>
    public const uint A2B10G10R10UnormPack32 = 64;
    /// <summary>The <c>VK_FORMAT_B8G8R8A8_SRGB</c> value.</summary>
    public const uint B8G8R8A8Srgb = 50;
    /// <summary>The <c>VK_FORMAT_B8G8R8A8_UNORM</c> format.</summary>
    public const uint B8G8R8A8Unorm = 44;
    /// <summary>The <c>VK_FORMAT_D32_SFLOAT</c> value.</summary>
    public const uint D32Sfloat = 126;
    /// <summary>The <c>VK_FORMAT_R16G16B16A16_SNORM</c> value.</summary>
    public const uint R16G16B16A16Snorm = 92;
    /// <summary>The <c>VK_FORMAT_R16G16B16A16_SFLOAT</c> value.</summary>
    public const uint R16G16B16A16Sfloat = 97;
    /// <summary>The <c>VK_FORMAT_R32G32_SFLOAT</c> value.</summary>
    public const uint R32G32Sfloat = 103;
    /// <summary>The <c>VK_FORMAT_R32G32B32_SFLOAT</c> value.</summary>
    public const uint R32G32B32Sfloat = 106;
    /// <summary>The <c>VK_FORMAT_R32G32B32A32_SFLOAT</c> value.</summary>
    public const uint R32G32B32A32Sfloat = 109;
    /// <summary>The <c>VK_FORMAT_R8G8B8A8_SRGB</c> value.</summary>
    public const uint R8G8B8A8Srgb = 43;
    /// <summary>The <c>VK_FORMAT_R8G8B8A8_UNORM</c> format.</summary>
    public const uint R8G8B8A8Unorm = 37;
    /// <summary>The <c>VK_FORMAT_R8G8_UNORM</c> value.</summary>
    public const uint R8G8Unorm = 16;
    /// <summary>The <c>VK_FORMAT_R8_UNORM</c> value.</summary>
    public const uint R8Unorm = 9;
}
