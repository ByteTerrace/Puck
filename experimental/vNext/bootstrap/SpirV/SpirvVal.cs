using System.Diagnostics;
using Puck.Formats;

namespace Puck.SpirV;

/// <summary>
/// The Khronos validator, <c>spirv-val</c> from SPIRV-Tools, as the gate spec/frame.md §2 puts on every blob until our
/// own checker covers its rules: <c>spirv-val --target-env vulkan1.3</c>, and <c>FRM08</c> when it refuses. It runs on
/// developer and publishing machines only; nothing here runs on a player's.
/// </summary>
public static class SpirvVal {
    /// <summary>The validator's path: on PATH, else under the Vulkan SDK's bin directory; null when neither has it.</summary>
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

    /// <summary>Validates <paramref name="blob"/>; throws <c>FRM08</c> with the validator's message when it fails.</summary>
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
                throw new Refusal("FRM08", $"SPIR-V {Digest.Of(blob)} fails spirv-val: {message}; the back end emitted an invalid module, so fix the emitter, not the shader");
            }
        } finally {
            File.Delete(file);
        }
    }
}
