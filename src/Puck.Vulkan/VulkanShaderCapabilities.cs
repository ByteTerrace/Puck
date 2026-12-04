using System.Buffers.Binary;

namespace Puck.Vulkan;

/// <summary>
/// The SPIR-V capabilities a shader module may declare on a Vulkan device Puck creates, and the check every module
/// passes before <c>vkCreateShaderModule</c> (<see cref="Factories.VulkanShaderModuleFactory"/>). A capability is
/// enabled when Vulkan 1.3 core grants it to every device, or when it needs a device feature that
/// <see cref="Factories.VulkanLogicalDeviceFactory"/> requires at creation and refuses a device without; or, for an
/// optional capability (<see cref="Optional"/>), when the device was created with it
/// (<see cref="GpuDeviceCapabilities.Optional"/>). A module declaring any other capability is refused by name when it is
/// created, so a shader can never reach a device that was not created to run it. The view-local character fade's fragment <c>discard</c> compiles to
/// <c>OpDemoteToHelperInvocation</c>, enabled by the required <c>shaderDemoteToHelperInvocation</c> feature.
/// </summary>
public static class VulkanShaderCapabilities {
    /// <summary>The SPIR-V <c>Shader</c> capability, which every graphics and compute module declares.</summary>
    public const uint Shader = 1u;
    /// <summary>The SPIR-V <c>Geometry</c> capability, which a fragment stage's <c>PrimitiveId</c> declares: the mesh and
    /// glass passes name the triangle a fragment of an indexed draw covers by it. Requires the device's
    /// <c>geometryShader</c> feature.</summary>
    public const uint Geometry = 2u;
    /// <summary>The SPIR-V <c>Int64</c> capability, which a 64-bit integer type declares: the glass raster's layer list
    /// keys its faces in 64-bit words. Requires the device's <c>shaderInt64</c> feature.</summary>
    public const uint Int64 = 11u;
    /// <summary>The SPIR-V <c>Int64Atomics</c> capability, for a 64-bit atomic on a storage buffer: the glass raster's
    /// layer list keeps the nearest faces by 64-bit atomic maximum. Requires the device's
    /// <c>shaderBufferInt64Atomics</c> feature.</summary>
    public const uint Int64Atomics = 12u;
    /// <summary>The SPIR-V <c>ClipDistance</c> capability, with which the mesh and shadow passes clip a body at a portal's
    /// glass. Requires the device's <c>shaderClipDistance</c> feature.</summary>
    public const uint ClipDistance = 32u;
    /// <summary>The SPIR-V storage-image formats beyond the core set, including R8 and R8G8 handoff visibility.
    /// Requires the device's <c>shaderStorageImageExtendedFormats</c> feature.</summary>
    public const uint StorageImageExtendedFormats = 49u;
    /// <summary>The SPIR-V <c>StorageImageWriteWithoutFormat</c> capability, with which a probe kernel writes its output
    /// storage image with no format qualifier (<c>-fspv-use-unknown-image-format</c>). Requires the device's
    /// <c>shaderStorageImageWriteWithoutFormat</c> feature.</summary>
    public const uint StorageImageWriteWithoutFormat = 56u;
    /// <summary>The SPIR-V <c>StorageBufferArrayDynamicIndexing</c> capability, with which the mesh words' slab read
    /// indexes an array of storage buffers. Requires the device's <c>shaderStorageBufferArrayDynamicIndexing</c>
    /// feature.</summary>
    public const uint StorageBufferArrayDynamicIndexing = 30u;
    /// <summary>The SPIR-V <c>ImageQuery</c> capability, for an image's size and levels.</summary>
    public const uint ImageQuery = 50u;
    /// <summary>The SPIR-V <c>GroupNonUniform</c> capability, for the subgroup's lanes.</summary>
    public const uint GroupNonUniform = 61u;
    /// <summary>The SPIR-V <c>GroupNonUniformVote</c> capability, for a subgroup's all, any and all-equal votes.</summary>
    public const uint GroupNonUniformVote = 62u;
    /// <summary>The SPIR-V <c>GroupNonUniformArithmetic</c> capability, for subgroup sums.</summary>
    public const uint GroupNonUniformArithmetic = 63u;
    /// <summary>The SPIR-V <c>GroupNonUniformBallot</c> capability, for subgroup ballots.</summary>
    public const uint GroupNonUniformBallot = 64u;
    /// <summary>The SPIR-V <c>DrawParameters</c> capability used to read indirect mesh identities through
    /// <c>DrawIndex</c>. Requires <c>shaderDrawParameters</c>.</summary>
    public const uint DrawParameters = 4427u;
    /// <summary>The SPIR-V fragment demotion capability used by the view-local character fade. Requires
    /// <c>shaderDemoteToHelperInvocation</c>.</summary>
    public const uint DemoteToHelperInvocation = 5379u;
    /// <summary>The SPIR-V <c>ShaderNonUniform</c> capability, for the <c>NonUniform</c> decoration
    /// <c>NonUniformResourceIndex</c> compiles to. Vulkan 1.2 core.</summary>
    public const uint ShaderNonUniform = 5301u;
    /// <summary>The SPIR-V <c>StorageBufferArrayNonUniformIndexing</c> capability, with which the slab read indexes its
    /// storage buffers by each lane's own value. Requires <c>shaderStorageBufferArrayNonUniformIndexing</c>.</summary>
    public const uint StorageBufferArrayNonUniformIndexing = 5308u;
    /// <summary>The SPIR-V <c>RayQueryKHR</c> capability, with which a compute kernel traces an inline ray query
    /// (SPIR-V headers 1.4.363, <c>SpvCapabilityRayQueryKHR</c>). Requires <c>rayQuery</c>, which a device has only with
    /// <see cref="GpuOptionalCapabilities.RayQuery"/>.</summary>
    public const uint RayQuery = 4472u;

    // The SPIR-V module's magic number, its first word: the specification's, not a format Puck versions.
    private const uint SpirvMagic = 0x07230203u;
    // The words of a module's header before its first instruction: magic, version, generator, bound and schema.
    private const int HeaderWords = 5;
    // The opcode of OpCapability.
    private const ushort CapabilityOpcode = 17;

    /// <summary>Gets every capability a module may declare, each with its name and what enables it on every device Puck
    /// creates.</summary>
    public static IReadOnlyList<(uint Capability, string Name, string EnabledBy)> Enabled { get; } = [
        (Shader, "Shader", "Vulkan core"),
        (Geometry, "Geometry", "the geometryShader feature every device is created with"),
        (Int64, "Int64", "the shaderInt64 feature every device is created with"),
        (Int64Atomics, "Int64Atomics", "the shaderBufferInt64Atomics feature every device is created with"),
        (ClipDistance, "ClipDistance", "the shaderClipDistance feature every device is created with"),
        (StorageImageExtendedFormats, "StorageImageExtendedFormats", "the shaderStorageImageExtendedFormats feature every device is created with"),
        (StorageImageWriteWithoutFormat, "StorageImageWriteWithoutFormat", "the shaderStorageImageWriteWithoutFormat feature every device is created with"),
        (StorageBufferArrayDynamicIndexing, "StorageBufferArrayDynamicIndexing", "the shaderStorageBufferArrayDynamicIndexing feature every device is created with"),
        (ImageQuery, "ImageQuery", "Vulkan core"),
        (GroupNonUniform, "GroupNonUniform", "Vulkan 1.1 core"),
        (GroupNonUniformVote, "GroupNonUniformVote", "Vulkan 1.1 core"),
        (GroupNonUniformArithmetic, "GroupNonUniformArithmetic", "Vulkan 1.1 core"),
        (GroupNonUniformBallot, "GroupNonUniformBallot", "Vulkan 1.1 core"),
        (DrawParameters, "DrawParameters", "the shaderDrawParameters feature every device is created with"),
        (DemoteToHelperInvocation, "DemoteToHelperInvocation", "the shaderDemoteToHelperInvocation feature every device is created with"),
        (ShaderNonUniform, "ShaderNonUniform", "Vulkan 1.2 core"),
        (StorageBufferArrayNonUniformIndexing, "StorageBufferArrayNonUniformIndexing", "the shaderStorageBufferArrayNonUniformIndexing feature every device is created with"),
    ];

    /// <summary>Gets every capability a module may declare only on a device created with an optional capability, each
    /// with its name and the optional capability that enables it.</summary>
    public static IReadOnlyList<(uint Capability, string Name, GpuOptionalCapabilities EnabledBy)> Optional { get; } = [
        (RayQuery, "RayQueryKHR", GpuOptionalCapabilities.RayQuery),
    ];

    /// <summary>Returns the capabilities a SPIR-V module declares, in declaration order.</summary>
    /// <param name="spirv">The module's bytes, little-endian words.</param>
    /// <returns>The declared capabilities.</returns>
    /// <exception cref="ArgumentException">The bytes are not a SPIR-V module: too short, not whole words, without its
    /// magic number, or with an instruction that runs past the end or has no words.</exception>
    public static IReadOnlyList<uint> Declared(ReadOnlySpan<byte> spirv) {
        if (((spirv.Length % sizeof(uint)) != 0) || (spirv.Length < (HeaderWords * sizeof(uint))) || (Word(index: 0, spirv: spirv) != SpirvMagic)) {
            throw new ArgumentException(message: "The bytes are not a little-endian SPIR-V module.", paramName: nameof(spirv));
        }

        var words = (spirv.Length / sizeof(uint));
        var declared = new List<uint>();

        for (var index = HeaderWords; (index < words);) {
            var instruction = Word(index: index, spirv: spirv);
            var count = ((int)(instruction >> 16));

            if ((count == 0) || ((index + count) > words)) {
                throw new ArgumentException(message: $"The SPIR-V module's instruction at word {index} has {count} words, which do not fit the module.", paramName: nameof(spirv));
            }
            if ((((ushort)instruction) == CapabilityOpcode) && (count == 2)) {
                declared.Add(item: Word(index: (index + 1), spirv: spirv));
            }

            index += count;
        }

        return declared;
    }
    /// <summary>Refuses a module that declares a capability the device was not created with.</summary>
    /// <param name="spirv">The module's bytes.</param>
    /// <param name="module">The module's name, for the refusal.</param>
    /// <param name="optional">The optional capabilities the device was created with
    /// (<see cref="GpuDeviceCapabilities.Optional"/>).</param>
    /// <exception cref="ArgumentException">The bytes are not a SPIR-V module.</exception>
    /// <exception cref="NotSupportedException">The module declares a capability outside <see cref="Enabled"/> and
    /// outside what <paramref name="optional"/> enables of <see cref="Optional"/>; the message names the module and the
    /// capability.</exception>
    public static void Require(ReadOnlySpan<byte> spirv, string module, GpuOptionalCapabilities optional = GpuOptionalCapabilities.None) {
        foreach (var capability in Declared(spirv: spirv)) {
            if (!IsEnabled(capability: capability, optional: optional)) {
                throw new NotSupportedException(message: $"The shader module '{module}' declares the SPIR-V capability {capability}, which this Vulkan device was not created with; require the device feature it needs at device creation and list it in VulkanShaderCapabilities.Enabled, or build the kernel variant only on a device whose optional capabilities ({GpuOptionalCapabilitiesSpelling.Of(capabilities: optional)}) enable it.");
            }
        }
    }
    /// <summary>Indicates whether a device created with some optional capabilities enables a SPIR-V capability.</summary>
    /// <param name="capability">The SPIR-V capability.</param>
    /// <param name="optional">The optional capabilities the device was created with.</param>
    /// <returns><see langword="true"/> when the capability is in <see cref="Enabled"/>, or in <see cref="Optional"/> with
    /// its enabling capability in <paramref name="optional"/>.</returns>
    public static bool IsEnabled(uint capability, GpuOptionalCapabilities optional = GpuOptionalCapabilities.None) {
        foreach (var (enabled, _, _) in Enabled) {
            if (enabled == capability) {
                return true;
            }
        }
        foreach (var (enabled, _, enabledBy) in Optional) {
            if ((enabled == capability) && ((optional & enabledBy) == enabledBy)) {
                return true;
            }
        }

        return false;
    }

    private static uint Word(ReadOnlySpan<byte> spirv, int index) =>
        BinaryPrimitives.ReadUInt32LittleEndian(source: spirv[(index * sizeof(uint))..]);
}
