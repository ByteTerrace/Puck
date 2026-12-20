using System.Diagnostics;
using Puck.Formats;

namespace Puck.SpirV;

/// <summary>
/// Runs Khronos <c>spirv-val --target-env vulkan1.3</c> on assembled shader modules (developer and publishing machines only).
/// </summary>
public static class SpirvVal {
    /// <summary>Gets the resolved path to <c>spirv-val</c> from <c>PATH</c> or <c>VULKAN_SDK</c>, or <see langword="null"/> if absent.</summary>
    public static string? Tool { get; } = Find();

    static string? Find() {
        var name = OperatingSystem.IsWindows() ? "spirv-val.exe" : "spirv-val";
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (Environment.GetEnvironmentVariable("VULKAN_SDK") is { Length: > 0 } sdk) {
            dirs.Add(Path.Combine(sdk, "bin"));
            dirs.Add(Path.Combine(sdk, "Bin"));
        }
        return dirs.Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
    }

    /// <summary>Validates <paramref name="blob"/> with <c>spirv-val</c>; throws <c>FRM08</c> with the validator output on failure.</summary>
    public static void Check(ReadOnlySpan<byte> blob) {
        var tool = Tool ?? throw new InvalidOperationException("spirv-val is not on PATH or under VULKAN_SDK; install SPIRV-Tools (the Vulkan SDK, or spirv-tools on Arch and SteamOS)");
        var file = Path.Combine(Path.GetTempPath(), $"puck-{Guid.NewGuid():N}.spv");
        File.WriteAllBytes(file, blob.ToArray());
        try {
            var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            start.ArgumentList.Add("--target-env");
            start.ArgumentList.Add("vulkan1.3");
            start.ArgumentList.Add(file);
            using var p = Process.Start(start)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) {
                var message = (stderr + stdout.Result).Replace(file, "<blob>", StringComparison.Ordinal).Trim();
                throw new Refusal("FRM08", $"Internal compiler error: shader module {Digest.Of(blob)} failed SPIR-V validation. Include the validator output below when reporting this failure:\n{message}");
            }
        } finally {
            File.Delete(file);
        }
    }
}
