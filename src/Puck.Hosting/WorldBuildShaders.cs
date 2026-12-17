namespace Puck.World;

/// <summary>What a World build's deployed shaders let it run. The World reads this of its own directory and the CLI of a
/// build it is about to launch, so both refuse a build without Vulkan bytecode alike.</summary>
public static class WorldBuildShaders {
    /// <summary>The deployed stage whose SPIR-V stands for the whole Vulkan set, relative to the build's directory. A
    /// Windows build of one project deploys its Direct3D 12 bytecode alone (<c>build/Shaders.targets</c>).</summary>
    public const string VulkanStage = "Assets/Shaders/Sdf/passes/sdf-mesh.frag.spv";

    /// <summary>Returns whether a deployed World carries Vulkan SPIR-V.</summary>
    /// <param name="directory">The application's base directory.</param>
    /// <returns><see langword="true"/> when <see cref="VulkanStage"/> is deployed there.</returns>
    public static bool HasVulkan(string directory) => File.Exists(path: Path.Combine(path1: directory, path2: VulkanStage));
}
