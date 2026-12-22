namespace Puck.Bindings;

/// <summary>Finds the checkout and the sources that are installed here. The tool fetches nothing.</summary>
public static class Locations {
    public static string Root() {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent) {
            if (File.Exists(Path.Combine(d.FullName, "vNext.slnx"))) {
                return d.FullName;
            }
        }
        throw new BindingFailure($"Cannot find `vNext.slnx` in or above `{AppContext.BaseDirectory}`. Run the tool built in the checkout.");
    }

    /// <summary>The newest metadata of the SDK and of the WDK, which has the functions of the kernel's display part, in NuGet's cache.</summary>
    public static IReadOnlyList<string> Metadata() {
        var cache = Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } said ? said : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        static string? Newest(string package, string file) => !Directory.Exists(package) ? null
            : Directory.GetDirectories(package).Select(d => Path.Combine(d, file)).Where(File.Exists)
                .MaxBy(f => Version.TryParse(Path.GetFileName(Path.GetDirectoryName(f)!).Split('-')[0], out var v) ? v : new Version(0, 0));
        return [.. new[] {
            Newest(Path.Combine(cache, "microsoft.windows.sdk.win32metadata"), "Windows.Win32.winmd"),
            Newest(Path.Combine(cache, "microsoft.windows.wdk.win32metadata"), "Windows.Wdk.winmd"),
        }.OfType<string>()];
    }

    public static string? Clang() {
        var name = OperatingSystem.IsWindows() ? "clang.exe" : "clang";
        var places = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (OperatingSystem.IsWindows()) {
            places.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LLVM", "bin"));
        }
        return places.Select(p => Path.Combine(p, name)).FirstOrDefault(File.Exists);
    }

    /// <summary>The directory of Vulkan's headers, or null where they are the system's or absent.</summary>
    public static string? Vulkan() => (Environment.GetEnvironmentVariable("VULKAN_SDK") is { Length: > 0 } sdk ? [sdk]
            : OperatingSystem.IsWindows() && Directory.Exists(@"C:\VulkanSDK") ? Directory.GetDirectories(@"C:\VulkanSDK").Order(StringComparer.Ordinal).Reverse() : [])
        .SelectMany(d => new[] { Path.Combine(d, "Include"), Path.Combine(d, "include") }).FirstOrDefault(d => File.Exists(Path.Combine(d, "vulkan", "vulkan_core.h")));
}
