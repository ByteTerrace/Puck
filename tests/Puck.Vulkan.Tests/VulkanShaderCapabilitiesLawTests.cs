using System.Buffers.Binary;
using Xunit;

namespace Puck.Vulkan.Tests;

/// <summary>Laws for the SPIR-V capabilities a Vulkan device runs (<see cref="VulkanShaderCapabilities"/>): a module's
/// declared capabilities read in order, a capability outside <see cref="VulkanShaderCapabilities.Enabled"/> refused by
/// name before the module is created, and a malformed module refused.</summary>
public sealed class VulkanShaderCapabilitiesLawTests {
    // OpCapability, OpMemoryModel and the Logical addressing and GLSL450 memory models.
    private const uint CapabilityOpcode = 17u;
    private const uint MemoryModelOpcode = 14u;

    [Fact]
    public void A_modules_capabilities_read_in_declaration_order() {
        var module = Module(VulkanShaderCapabilities.Shader, VulkanShaderCapabilities.GroupNonUniform);

        Assert.Equal(
            actual: VulkanShaderCapabilities.Declared(spirv: module),
            expected: [VulkanShaderCapabilities.Shader, VulkanShaderCapabilities.GroupNonUniform]
        );
    }
    [Fact]
    public void A_capability_no_device_enables_is_refused_naming_the_module_and_the_capability() {
        // Float16 (SPIR-V capability 9) needs shaderFloat16, which no device is required to have.
        var refusal = Assert.Throws<NotSupportedException>(testCode: () => VulkanShaderCapabilities.Require(
            module: "half.comp.spv",
            spirv: Module(VulkanShaderCapabilities.Shader, 9u)
        ));

        Assert.Contains(actualString: refusal.Message, expectedSubstring: "half.comp.spv");
        Assert.Contains(actualString: refusal.Message, expectedSubstring: "capability 9");
    }
    [Fact]
    public void Every_enabled_capability_is_accepted() {
        foreach (var (capability, _, _) in VulkanShaderCapabilities.Enabled) {
            VulkanShaderCapabilities.Require(module: "enabled", spirv: Module(capability));
        }
    }
    [Fact]
    public void Every_module_the_World_ships_declares_only_capabilities_its_device_is_created_with() {
        var refusals = new List<string>();

        foreach (var (module, spirv) in ShippedModules()) {
            try {
                VulkanShaderCapabilities.Require(module: module, optional: AllOptional(), spirv: spirv);
            } catch (NotSupportedException refusal) {
                refusals.Add(item: refusal.Message);
            }
        }

        Assert.Empty(collection: refusals);
    }
    [Fact]
    public void Every_listed_capability_is_declared_by_a_module_the_World_ships() {
        var declared = new HashSet<uint>();

        foreach (var (_, spirv) in ShippedModules()) {
            declared.UnionWith(other: VulkanShaderCapabilities.Declared(spirv: spirv));
        }

        Assert.Empty(collection: VulkanShaderCapabilities.Enabled
            .Select(selector: static row => (row.Capability, row.Name))
            .Concat(second: VulkanShaderCapabilities.Optional.Select(selector: static row => (row.Capability, row.Name)))
            .Where(predicate: row => !declared.Contains(item: row.Capability))
            .Select(selector: static row => row.Name));
    }
    [Fact]
    public void A_malformed_module_is_refused() {
        var module = Module(VulkanShaderCapabilities.Shader);

        module[0] ^= 0xFF;
        _ = Assert.Throws<ArgumentException>(testCode: () => VulkanShaderCapabilities.Declared(spirv: module));
        // An instruction claiming more words than the module holds.
        var truncated = Module(VulkanShaderCapabilities.Shader);

        BinaryPrimitives.WriteUInt32LittleEndian(destination: truncated.AsSpan(start: (truncated.Length - 12)), value: (5u << 16) | CapabilityOpcode);
        _ = Assert.Throws<ArgumentException>(testCode: () => VulkanShaderCapabilities.Declared(spirv: truncated));
        _ = Assert.Throws<ArgumentException>(testCode: () => VulkanShaderCapabilities.Declared(spirv: new byte[6]));
    }

    // Every optional capability a device may be created with, which a module's variant for such a device may use.
    private static GpuOptionalCapabilities AllOptional() =>
        VulkanShaderCapabilities.Optional.Aggregate(seed: GpuOptionalCapabilities.None, func: static (all, row) => (all | row.EnabledBy));
    // Every SPIR-V module in the World's own build output beside this suite's (the World is a build-order reference), named
    // by its path there. Whatever the shader build writes and the World ships (stage outputs, probe kernels, any later kind
    // of output) is read here with no list of its own; an output with no modules fails rather than passing empty.
    private static IReadOnlyList<(string Module, byte[] Spirv)> ShippedModules() {
        var output = new DirectoryInfo(path: AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var world = Path.Combine(path1: RepositoryPaths.RequireRoot(), path2: $"src/Puck.World/bin/{output.Parent!.Name}/{output.Name}");
        var modules = Directory.GetFiles(path: world, searchOption: SearchOption.AllDirectories, searchPattern: "*.spv")
            .Order(comparer: StringComparer.Ordinal)
            .Select(selector: path => (Path.GetRelativePath(path: path, relativeTo: world).Replace(oldChar: '\\', newChar: '/'), File.ReadAllBytes(path: path)))
            .ToArray();

        Assert.NotEmpty(collection: modules);
        return modules;
    }
    // A minimal module: the header, one OpCapability per capability, and OpMemoryModel Logical GLSL450.
    private static byte[] Module(params uint[] capabilities) {
        var words = new List<uint> { 0x07230203u, 0x00010600u, 0u, 1u, 0u };

        foreach (var capability in capabilities) {
            words.Add(item: (2u << 16) | CapabilityOpcode);
            words.Add(item: capability);
        }
        words.Add(item: (3u << 16) | MemoryModelOpcode);
        words.Add(item: 0u);
        words.Add(item: 1u);
        var bytes = new byte[(words.Count * sizeof(uint))];

        for (var index = 0; (index < words.Count); index++) {
            BinaryPrimitives.WriteUInt32LittleEndian(destination: bytes.AsSpan(start: (index * sizeof(uint))), value: words[index]);
        }

        return bytes;
    }
}
