using System.Text;
using System.Text.RegularExpressions;
using Puck.Compiler;
using Puck.Vulkan;

namespace Puck.Laws;

/// <summary>
/// src/gpu/vulkan.puck, which bootstrap/Vulkan writes from Khronos's registry: it is what the tool writes, it says of every structure and number what
/// the C header says to a C compiler, and it holds nothing the engine does not use.
/// </summary>
public static class VulkanLaws {
    static string List => File.ReadAllText(Locations.List(Paths.Root));

    static readonly Shared<Compiled> Vk = new("Vulkan's names", () => {
        var c = new Session().Compile([Files.Read(Paths.Root, Locations.Written(Paths.Root))], false);
        Assert.True(c.Succeeded, $"src/gpu/vulkan.puck compiles alone:\n{string.Join("\n", c.Diagnostics)}");
        return c;
    });

    static string Sdk() => Locations.Find(Bindings.VersionOf(List)) ?? throw new LawFailure($"not run: no Vulkan SDK of version {Bindings.VersionOf(List)} is installed");

    [Law("vulkan/refusals", Most = 160)]
    public static void Refusals() {
        var registry = new Registry(Sdk());
        var version = Bindings.VersionOf(List);
        void Refused(string request, string name) {
            try {
                Bindings.Write(registry, request);
            } catch (BindingFailure e) {
                Assert.True(e.Message.Contains(name, StringComparison.Ordinal), $"expected {name} in '{e.Message}'");
                return;
            }
            throw new LawFailure($"wrote bindings for {name}");
        }
        Refused("registry 1.3.1", version);
        var first = $"registry {version}\n";
        Refused(first + "device vkNoSuchCommand", "vkNoSuchCommand");
        Refused(first + "structures VkMissing", "VkMissing");
        Refused(first + "structures VkAccelerationStructureInstanceKHR", "VkAccelerationStructureInstanceKHR.instanceCustomIndex");
        Refused(first + "unions VkClearValue.depthStencil", "VkClearValue");
        Refused(first + "unions VkClearValue.missing", "missing");
        Refused(first + "unions VkClearValue", "VkClearValue");
        Refused(first + "unions VkClearValue.color VkClearValue.color", "VkClearValue");
        Refused(first + "device:VK_missing vkCmdDraw", "VK_missing");
        Refused(first + "values:bad VK_SUCCESS", "values:bad");
        Refused(first + "constants VK_LOD_CLAMP_NONE", "VK_LOD_CLAMP_NONE");
        Refused(first + "constants VK_HEADER_VERSION_COMPLETE", "VK_HEADER_VERSION_COMPLETE");
        Refused("structures VkExtent2D", "registry");
    }

    [Law("vulkan/sdk-version")]
    public static void SdkVersion() {
        // The patch alone cannot identify a registry. A new release may put the defines later, or space them differently.
        var root = Scratch.Fresh("sdk");
        var dir = Directory.CreateDirectory(Path.Combine(root, "share", "vulkan", "registry"));
        var xml = Path.Combine(dir.FullName, "vk.xml");
        var prior = Environment.GetEnvironmentVariable("VULKAN_SDK");
        try {
            Environment.SetEnvironmentVariable("VULKAN_SDK", root);
            Assert.True(Locations.Find("9.8.7654") is null, "absent SDK");
            const string header = """
                <registry><types>
                <type api="vulkan" category="define">#define <name>VK_HEADER_VERSION</name> 7654</type>
                <type api="vulkan" category="define">#define <name>VK_HEADER_VERSION_COMPLETE</name> <type>VK_MAKE_API_VERSION</type>(0, 9, 8, VK_HEADER_VERSION)</type>
                </types></registry>
                """;
            File.WriteAllText(xml, header);
            Assert.True(Locations.Find("9.7.7654") is null, "a newer registry sharing the patch number is not the SDK");
            File.WriteAllText(xml, new string('\n', 410) + header);
            Assert.Equal(xml, Locations.Find("9.8.7654") ?? "", "find the complete version");
        } finally {
            Environment.SetEnvironmentVariable("VULKAN_SDK", prior);
        }
    }

    /// <summary>The file is what the tool writes from that version's registry and the list, wherever that SDK is.</summary>
    [Law("vulkan/written", Most = 160)]  // the registry is three megabytes of XML, held as a tree
    public static void Written() {
        var (want, got) = (Bindings.Write(new Registry(Sdk()), List).Split('\n'), File.ReadAllText(Locations.Written(Paths.Root)).ReplaceLineEndings("\n").Split('\n'));
        for (var i = 0; i < Math.Max(want.Length, got.Length); i++) {
            Assert.Equal(i < want.Length ? want[i] : "(the end)", i < got.Length ? got[i] : "(the end)", $"src/gpu/vulkan.puck, line {i + 1}; change bootstrap/Vulkan/engine.txt and write it again (dotnet run --project bootstrap/Vulkan)");
        }
    }

    /// <summary>
    /// Every structure's size, every member's offset and size, every value and every constant, as our compiler has them, put to clang beside
    /// vulkan_core.h: both compilers read one list, and neither reads the other's.
    /// </summary>
    [Law("vulkan/as-in-c", Most = 160)]
    public static void AsInC() {
        var (registry, clang) = (Sdk(), Clang.Compiler());
        var module = Vk.Value.Modules["Vk"];
        var c = new StringBuilder("#include <stddef.h>\n#include <vulkan/vulkan_core.h>\n");
        var asserted = 0;
        void Same(string expression, object number, string what) {
            c.Append($"_Static_assert({expression} == {number}, \"{what}\");\n");
            asserted++;
        }
        var listed = Regex.Matches(List, @"^(?:structures|unions) (.*)$", RegexOptions.Multiline).SelectMany(m => m.Groups[1].Value.Trim().Split(' ')).Select(n => n.Split('.')[0]).ToList();
        foreach (var name in listed) {
            var (size, offsets) = module.Symbol!.Placement(name[2..]);
            var layout = new Layouts(Vk.Value, "Vk", name[2..]);
            Same($"sizeof({name})", size, $"the size of {name}");
            foreach (var (member, at) in offsets) {
                Same($"offsetof({name}, {member.TrimEnd('_')})", at, $"{name}.{member}'s offset");
                Same($"sizeof((({name}*)0)->{member.TrimEnd('_')})", layout.SizeOf(member), $"{name}.{member}'s size");
            }
        }
        foreach (var (value, type, ours) in Bindings.Values(new Registry(registry), List)) {
            var number = ((Ty.Enum)module.Interface.Type(type)!).Find(ours)?.Number ?? throw new LawFailure($"Vk.{type} has no {ours}");
            Same($"(long long){value}", $"{number}LL", $"{value}, Vk.{type}.{ours}");
        }
        foreach (var constant in module.Interface.Constants) {
            Same($"(unsigned long long)VK_{constant.Name}", $"{(ulong)constant.Values[0]}ULL", $"VK_{constant.Name}");
        }
        var directory = Scratch.Fresh("vulkan");
        File.WriteAllText(Path.Combine(directory, "vulkan.c"), c.ToString());
        var headers = new[] { "Include", "include" }.Select(d => Path.GetFullPath(Path.Combine(registry, "..", "..", "..", "..", d))).FirstOrDefault(d => File.Exists(Path.Combine(d, "vulkan", "vulkan_core.h")))
            ?? throw new LawFailure($"not run: no Vulkan headers beside {registry}");
        Clang.Run(clang, "-std=c17", "-fsyntax-only", "-Wall", "-Werror", "-I", headers, Path.Combine(directory, "vulkan.c"));
        Console.WriteLine($"as-in-c: {asserted} sizes, offsets and numbers of {listed.Count} structures hold in C");
    }

    /// <summary>Everything the list names is used by a module of src/gpu, or is a part of a structure that is.</summary>
    [Law("vulkan/no-others")]
    public static void NoOthers() {
        var source = string.Join('\n', MappedModules.Sources("src/gpu").Where(s => !s.Path.EndsWith("vulkan.puck", StringComparison.Ordinal)).Select(s => Regex.Replace(s.Text, "//.*", "")));
        var used = Regex.Matches(source, @"\bVk\.(\w+)(?:\.(\w+))?").SelectMany(m => new[] { m.Groups[1].Value, $"{m.Groups[1].Value}.{m.Groups[2].Value}" }).ToHashSet(StringComparer.Ordinal);
        var face = Vk.Value.Modules["Vk"].Interface;
        static IEnumerable<string> Inside(Ty type) => type switch {
            Ty.Record r => r.Members.SelectMany(m => Inside(m.Type)).Prepend(r.Name), Ty.Array a => Inside(a.Element), Ty.Enum e => [e.Name], _ => [],
        };
        // A structure counts where the engine names it, as a type or by starting it, with what lies in it; a command's types with the command.
        var types = face.Types.OfType<Ty.Record>().Where(r => used.Contains(r.Name)).SelectMany(Inside)
            .Concat(face.Exports.Where(e => used.Contains(e.Name)).SelectMany(e => e.Parameters.Append(e.Result)).SelectMany(t => Inside(t is Ty.Ref f ? f.Target : t))).ToHashSet(StringComparer.Ordinal);
        var idle = new List<string>();
        idle.AddRange(face.Types.OfType<Ty.Record>().Select(r => r.Name).Where(n => !types.Contains(n)));
        // An arm of a match gives its names bare.
        var arms = Regex.Matches(source, @"^\s*((?:\w+, *)*\w+) \{", RegexOptions.Multiline).SelectMany(m => m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries)).ToHashSet(StringComparer.Ordinal);
        idle.AddRange(face.Types.OfType<Ty.Enum>().Where(e => e.Name != "StructureType").SelectMany(e => e.Values.Where(v => !v.Number.IsZero && !used.Contains($"{e.Name}.{v.Name}") && !arms.Contains(v.Name)).Select(v => $"{e.Name}.{v.Name}")));
        idle.AddRange(face.Constants.Select(c => c.Name).Where(n => !used.Contains(n)));
        idle.AddRange(face.Exports.Select(e => e.Name).Where(n => !used.Contains(n)));
        Assert.True(idle.Count == 0, $"bootstrap/Vulkan/engine.txt names what nothing in src/gpu uses, or a structure that is used and never started: {string.Join(", ", idle)}");
        // And no module of the engine counts Vulkan's numbers for itself.
        var numbers = MappedModules.Sources("src/gpu").Where(s => !s.Path.EndsWith("vulkan.puck", StringComparison.Ordinal))
            .SelectMany(s => Regex.Matches(Regex.Replace(s.Text, "//.*", ""), @"\b1000\d{6}\b|""vk[A-Z]\w+""|""VK_\w+""").Select(m => $"{s.Path}: {m.Value}").Distinct()).Where(m => !m.EndsWith(": 1000000000", StringComparison.Ordinal)).ToList();
        Assert.True(numbers.Count == 0, $"what Vulkan numbers or names comes from Vk: {string.Join(", ", numbers)}");
    }
}
