using Puck.Abstractions.Gpu;
using Puck.World;
using Puck.World.Transpiler;

namespace Puck.Cli;

/// <summary>What the offline world verbs (<c>mesh</c> and <c>creation</c>) share: loading a world file the way a boot
/// would draw it, the shader extension a backend names, and where a bake store lives.</summary>
public static class CliWorldDocuments {
    /// <summary>Loads a world file for inspection, reporting a failure on standard error.</summary>
    /// <param name="verb">The verb as it prefixes its messages, such as <c>creation stats</c>.</param>
    /// <param name="path">The world file, or a package folder or manifest, which reads as its entry document.</param>
    /// <param name="definition">The loaded definition, when the load succeeded.</param>
    /// <param name="fullPath">The full path of the document that was read.</param>
    /// <returns><see langword="true"/> when the file loaded.</returns>
    public static bool TryLoad(string verb, string path, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldDefinition? definition, out string fullPath) {
        if (TryLoad(definition: out definition, fullPath: out fullPath, path: path, reason: out var reason)) {
            return true;
        }

        _ = CliExit.Refuse(verb: verb, what: CliPaths.ToDisplay(fullPath: fullPath), why: reason);

        return false;
    }
    /// <summary>Loads a world file for inspection the way a boot would draw it, offline: a cross-document claim needs
    /// its neighbours, which an offline inspection has none of.</summary>
    /// <param name="path">The world file, or a package folder or manifest, which reads as its entry document.</param>
    /// <param name="definition">The loaded definition, when the load succeeded.</param>
    /// <param name="fullPath">The full path of the document that was read, or of the path given when it named none.</param>
    /// <param name="reason">Why the world did not load, or empty.</param>
    /// <returns><see langword="true"/> when the file loaded.</returns>
    public static bool TryLoad(string path, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldDefinition? definition, out string fullPath, out string reason) {
        fullPath = Path.GetFullPath(path: path);
        definition = null;

        // A world's document parses masks and bindings through the Schema hooks, which the CLI installs per invocation.
        _ = CliWorldVocabulary.EnsureInstalled();

        // A package reads as the document its manifest names, as a boot of the package does.
        if (!WorldPackageManifest.TryResolveWorld(manifest: out _, path: fullPath, reason: out reason, worldPath: out var world)) {
            return false;
        }
        fullPath = world;

        if (!WorldDefinitionLoader.TryLoadFileForAdmission(admission: out var admission, contentHash: out _, documents: WorldCompileSession.Shared, path: fullPath, proveNeighbours: false, reason: out var failure)) {
            reason = $"failed to load: {failure}";

            return false;
        }

        definition = admission!.Definition;
        reason = string.Empty;

        return true;
    }
    /// <summary>Names the compiled-shader extension of a backend, which identifies the build's bake.</summary>
    /// <param name="verb">The verb as it prefixes its messages.</param>
    /// <param name="backend">The <c>--backend</c> value.</param>
    /// <param name="extension">The extension, when the backend is known.</param>
    /// <returns><see langword="true"/> when the backend is <c>directx</c>, <c>vulkan</c> or <c>auto</c>, the one this machine
    /// runs as a World does with no backend named: Direct3D 12 on Windows and Vulkan elsewhere.</returns>
    public static bool TryExtension(string verb, string backend, out string extension) {
        extension = (backend switch {
            "auto" => ShaderBytecode.FileExtension(hostsOnDirectX: OperatingSystem.IsWindows()),
            "directx" => ShaderBytecode.FileExtension(hostsOnDirectX: true),
            "vulkan" => ShaderBytecode.FileExtension(hostsOnDirectX: false),
            _ => string.Empty,
        });

        if (extension.Length == 0) {
            Console.Error.WriteLine(value: $"{verb}: unknown --backend '{backend}'; expected auto, directx or vulkan.");

            return false;
        }

        return true;
    }
    /// <summary>Resolves the directories of the baked-mesh store a World booted with <c>--cache-dir</c> reads and fills.</summary>
    /// <param name="cacheRoot">The <c>--cache-dir</c> value, or <see langword="null"/> for the per-user store.</param>
    /// <returns>The writable store and optional player package directories.</returns>
    public static (string Writable, string? Package) MeshDirectories(string? cacheRoot) =>
        Puck.Launcher.Release.PlayerBuildLayout.MeshDirectories(cacheRoot: cacheRoot, userMeshes: Puck.Abstractions.PuckUserDirectory.Resolve(name: "meshes"));
    /// <summary>Opens the same mesh directories as the World.</summary>
    /// <param name="cacheRoot">The <c>--cache-dir</c> value, or <see langword="null"/> for the per-user store.</param>
    /// <returns>The store, including a complete player's immutable package.</returns>
    public static Puck.SdfVm.SdfMeshStore MeshStore(string? cacheRoot) {
        var (directory, package) = MeshDirectories(cacheRoot: cacheRoot);
        return new Puck.SdfVm.SdfMeshStore(directory, packageDirectory: package);
    }
}
