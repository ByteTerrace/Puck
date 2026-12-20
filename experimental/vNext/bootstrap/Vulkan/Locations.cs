namespace Puck.Vulkan;

/// <summary>Locates repository binding files and an installed Vulkan SDK's <c>vk.xml</c> registry.</summary>
public static class Locations {
    public static string List(string root) => Path.Combine(root, "bootstrap", "Vulkan", "engine.txt");
    public static string Written(string root) => Path.Combine(root, "src", "gpu", "vulkan.puck");

    public static string Root() {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent) {
            if (File.Exists(Path.Combine(d.FullName, "vNext.slnx"))) {
                return d.FullName;
            }
        }
        throw new BindingFailure($"Cannot find `vNext.slnx` in or above `{AppContext.BaseDirectory}`. Run the tool built in the checkout.");
    }

    /// <summary>
    /// Searches the supplied SDK or <c>VULKAN_SDK</c>, <c>C:\VulkanSDK</c> (Windows), and <c>/usr</c> for a <c>vk.xml</c> matching <paramref name="version"/>.
    /// </summary>
    public static string? Find(string version, string? sdk = null) {
        var roots = new List<string>();
        sdk ??= Environment.GetEnvironmentVariable("VULKAN_SDK");
        if (sdk is { Length: > 0 }) {
            roots.Add(sdk);
        }
        if (OperatingSystem.IsWindows() && Directory.Exists(@"C:\VulkanSDK")) {
            roots.AddRange(Directory.GetDirectories(@"C:\VulkanSDK"));
        }
        roots.Add("/usr");
        foreach (var path in roots.Select(r => Path.Combine(r, "share", "vulkan", "registry", "vk.xml")).Where(File.Exists)) {
            try {
                if (Registry.HeaderVersion(path) == version) {
                    return path;
                }
            } catch (Exception e) when (e is BindingFailure or System.Xml.XmlException) {
                // Malformed XML or unrecognized header version; continue searching remaining candidates.
            }
        }
        return null;
    }
}
