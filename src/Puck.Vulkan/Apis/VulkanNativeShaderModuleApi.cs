using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;

namespace Puck.Vulkan;

/// <summary>
/// The native implementation of <see cref="IVulkanShaderModuleApi"/>, marshaling to the
/// <c>vkCreateShaderModule</c> and <c>vkDestroyShaderModule</c> entry points resolved from the Vulkan loader.
/// </summary>
public unsafe sealed class VulkanNativeShaderModuleApi : IVulkanShaderModuleApi {
    private const uint StructureTypeShaderModuleCreateInfo = 16;

    /// <inheritdoc/>
    public VkResult CreateShaderModule(VulkanShaderModuleCreateRequest request, out nint moduleHandle) {
        ArgumentNullException.ThrowIfNull(
            argument: request.Device,
            paramName: nameof(request)
        );

        var createShaderModule = request.Device.CreateShaderModule;

        // The driver consumes the module during the call. An offset byte slice can
        // start between words, in which case only that slice needs aligned storage.
        var spirVBytes = request.SpirVBytes.Span;
        fixed (byte* bytes = spirVBytes) {
            using var aligned = ((nuint)bytes % sizeof(uint)) == 0 ? null :
                OwnedBuffer<byte>.OfLength(null, spirVBytes.Length, clear: false);
            if (aligned is not null) { spirVBytes.CopyTo(aligned.GetSpan()); }
            fixed (byte* code = aligned is null ? spirVBytes : aligned.GetSpan()) {
                var createInfo = new VkShaderModuleCreateInfo {
                    CodeSize = ((nuint)spirVBytes.Length),
                    PCode = ((nint)code),
                    SType = StructureTypeShaderModuleCreateInfo,
                };

                return createShaderModule(
                    request.Device.Handle,
                    in createInfo,
                    0,
                    out moduleHandle
                );
            }
        }
    }
    /// <inheritdoc/>
    public void DestroyShaderModule(VulkanDeviceCommands device, nint moduleHandle) =>
        device?.Destroy(
            destroy: device.DestroyShaderModule,
            handle: moduleHandle
        );
}
