namespace Puck.Vulkan;

/// <summary>Where the tool's files are, and the SDK's registry.</summary>
public static class Locations {
    public static string List(string root) => Path.Combine(root, "bootstrap", "Vulkan", "engine.txt");
    public static string Written(string root) => Path.Combine(root, "src", "gpu", "vulkan.puck");

    public static string Root() {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent) {
            if (File.Exists(Path.Combine(d.FullName, "vNext.slnx"))) {
                return d.FullName;
            }
        }
        throw new BindingFailure($"no vNext.slnx above {AppContext.BaseDirectory}; run it from a checkout");
    }

    /// <summary>
    /// The registry of an installed SDK or package whose headers are of a version, or null: VULKAN_SDK's, LunarG's own directory on Windows, or a Linux
    /// distribution's.
    /// </summary>
    public static string? Find(string version) {
        var roots = new List<string>();
        if (Environment.GetEnvironmentVariable("VULKAN_SDK") is { Length: > 0 } sdk) {
            roots.Add(sdk);
        }
        if (OperatingSystem.IsWindows() && Directory.Exists(@"C:\VulkanSDK")) {
            roots.AddRange(Directory.GetDirectories(@"C:\VulkanSDK"));
        }
        roots.Add("/usr");
        foreach (var path in roots.Select(r => Path.Combine(r, "share", "vulkan", "registry", "vk.xml")).Where(File.Exists)) {
            // The whole registry is three megabytes of XML: its version stands near its head.
            var patch = File.ReadLines(path).Take(400).FirstOrDefault(l => l.Contains("#define <name>VK_HEADER_VERSION</name>", StringComparison.Ordinal));
            if (patch is not null && patch.Contains($"</name> {version.Split('.')[^1]}<", StringComparison.Ordinal)) {
                return path;
            }
        }
        return null;
    }
}
