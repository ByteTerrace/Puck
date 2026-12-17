using System.Text.Json;
using Puck.Abstractions;

namespace Puck.Assets;

/// <summary>An authored Rust guest variant. Its output paths are logical names, never authoritative built bytes.</summary>
/// <param name="Crate">Cargo package name.</param>
/// <param name="Features">Explicit features, or null for the crate defaults.</param>
/// <param name="Outputs">Logical module paths relative to the package root.</param>
public sealed record WasmGuestBuild(string Crate, IReadOnlyList<string>? Features, IReadOnlyList<string> Outputs) {
    private static readonly Lazy<DerivedBytes> Cache = new(() => new("wasm-guest",
        [("Puck.Assets", "Puck.Assets.WasmGuestBuild", "Build")]));

    /// <summary>The complete Cargo argument vector for this variant.</summary>
    public IReadOnlyList<string> CargoArguments => ["build", "--locked", "--offline", "--release", "--target", "wasm32-unknown-unknown", "--package", Crate,
        .. (Features is { } features ? (IEnumerable<string>)["--no-default-features", "--features", string.Join(',', features)] : [])];

    /// <summary>Cargo's output path relative to the workspace.</summary>
    public string Module => $"target/wasm32-unknown-unknown/release/{Crate.Replace('-', '_')}.wasm";

    /// <summary>Reads the authored variant inventory, also available without Cargo in shipped builds.</summary>
    /// <param name="workspace">Live Rust workspace, or null for the sources embedded in this engine.</param>
    /// <returns>The declared guest builds.</returns>
    public static IReadOnlyList<WasmGuestBuild> ReadBuilds(string? workspace = null) {
        var files = ReadSources(workspace);
        using var document = JsonDocument.Parse(files["builds.json"]);
        return document.RootElement.EnumerateArray().Select(entry => new WasmGuestBuild(
            entry.GetProperty("crate").GetString()!,
            entry.GetProperty("features").ValueKind == JsonValueKind.Null ? null : Strings(entry.GetProperty("features")),
            Strings(entry.GetProperty("outputs")))).OrderBy(build => build.Outputs[0], StringComparer.Ordinal).ToArray();
    }

    private static string[] Strings(JsonElement element) => element.EnumerateArray().Select(item => item.GetString()!).ToArray();
    private static SortedDictionary<string, byte[]> ReadSources(string? workspace) =>
        ToolchainBuild.Sources(typeof(WasmGuestBuild).Assembly, "Puck.WasmSources/", workspace);

    /// <summary>Derives this variant through the shared counted cache. Sources the engine may not build
    /// (<see cref="WorldFolderTrust.MayBuild"/>) still answer from a cache that holds their product, or when they are the
    /// engine's own sources unchanged; nothing of theirs is run.</summary>
    /// <param name="workspace">Live sources, or null for built-in sources.</param>
    /// <param name="cacheDirectory">Explicit local cache, or the per-user cache.</param>
    /// <param name="packageDirectory">Shipping cache to read or prewarm.</param>
    /// <param name="prewarm">Whether to populate the shipping cache.</param>
    /// <returns>The compiled guest bytes.</returns>
    /// <exception cref="InvalidOperationException">The compiler is missing or failed, or no cache holds the product of
    /// sources the engine may not build.</exception>
    public byte[] GetImage(string? workspace = null, string? cacheDirectory = null, string? packageDirectory = null, bool prewarm = false) {
        var refusal = string.Empty;
        var buildable = ((workspace is null) || WorldFolderTrust.Process.MayBuild(sources: workspace, refusal: out refusal));
        SortedDictionary<string, byte[]> files;

        try {
            files = ReadSources(workspace);
        } catch (Exception error) when (!buildable && (error is IOException or UnauthorizedAccessException)) {
            throw Refused(inner: error);
        }
        var identity = ToolchainBuild.Identity(files);

        buildable |= (identity == ToolchainBuild.Identity(ReadSources(workspace: null)));
        return Cache.Value.GetToolchain($"{Crate} {string.Join(' ', CargoArguments)} {identity}",
            () => {
                try {
                    return ToolchainBuild.Identify("cargo", new Version(1, 96, 0)) + "\n" + ToolchainBuild.Identify("rustc", new Version(1, 96, 0), "-vV");
                } catch (InvalidOperationException error) when (!buildable) {
                    // Without the compiler no cache entry can be named, and these sources would not be built with it.
                    throw Refused(inner: error);
                }
            },
            () => (buildable ? ToolchainBuild.Derive(files, Build) : throw Refused(inner: null)), cacheDirectory, packageDirectory, prewarm);

        InvalidOperationException Refused(Exception? inner) => new(innerException: inner, message: $"'{Outputs[0]}' is built from source here, and {refusal}; or put the built module at that path");
    }

    private byte[] Build(string directory) {
        ToolchainBuild.Run("cargo", CargoArguments, directory, new Dictionary<string, string?> {
            ["RUSTC"] = Puck.Abstractions.ChildProcess.FindExecutable("rustc"),
            ["CARGO_ENCODED_RUSTFLAGS"] = $"--remap-path-prefix={directory}=.",
            ["CARGO_HOME"] = Path.Combine(directory, ".cargo-home"),
        });
        return File.ReadAllBytes(Path.Combine(directory, Module));
    }

    /// <summary>Resolves a declared logical module through its sources, as <see cref="TryFind"/> recognizes it.</summary>
    /// <param name="path">Absolute requested module path.</param>
    /// <param name="bytes">Derived bytes when the module is declared.</param>
    /// <returns>Whether this is a source-backed module.</returns>
    public static bool TryRead(string path, out byte[] bytes) {
        if (TryFind(path, out var build, out var workspace)) {
            bytes = build!.GetImage(workspace);
            return true;
        }
        bytes = [];
        return false;
    }

    /// <summary>Returns whether a path is spelled the way a source-backed module's logical path is, a <c>.wasm</c> file
    /// under a <c>wasm</c> directory, without reading the build inventory. Only such a path can be one whose bytes are
    /// derived (<see cref="TryFind"/>) rather than the file's own.</summary>
    /// <param name="path">Absolute requested path.</param>
    /// <returns>Whether <see cref="TryFind"/> could recognize the path.</returns>
    public static bool MayName(string path) {
        // Asked of every compile input on every source-watch poll, so a path that cannot be a module spells nothing.
        if (!path.EndsWith(".wasm", StringComparison.Ordinal)) { return false; }

        return Puck.Abstractions.PuckPaths.Slashed(path: path).Contains("/wasm/", StringComparison.Ordinal);
    }
    /// <summary>Recognizes a declared source-backed module without compiling it. In a checkout the engine may build, the
    /// checkout's own inventory answers, and its sources stand for the module even if an old dist file exists. Anywhere
    /// else a module file that is there is itself the module, and the inventory is the engine's own: a folder's
    /// <c>wasm/builds.json</c> is never read before the folder is trusted.</summary>
    /// <param name="path">Requested absolute module path.</param>
    /// <param name="build">The declared variant.</param>
    /// <param name="workspace">Live source workspace, or null for packaged sources.</param>
    /// <returns>Whether the logical module exists in the source inventory.</returns>
    public static bool TryFind(string path, out WasmGuestBuild? build, out string? workspace) {
        build = null;
        workspace = null;
        if (!MayName(path: path)) {
            return false;
        }
        var normalized = Puck.Abstractions.PuckPaths.Slashed(path: path);
        var liveWorkspace = normalized[..normalized.LastIndexOf("/wasm/", StringComparison.Ordinal)] + "/wasm";
        workspace = Directory.Exists(liveWorkspace) ? liveWorkspace : null;
        var trusted = ((workspace is not null) && WorldFolderTrust.Process.MayBuild(sources: workspace, refusal: out _));

        if (!trusted && File.Exists(path: path)) { return false; }
        foreach (var candidate in ReadBuilds(trusted ? workspace : null)) {
            var output = candidate.Outputs.FirstOrDefault(output => normalized.EndsWith("/" + output, StringComparison.Ordinal));
            if (output is null) { continue; }
            var root = normalized[..^output.Length];
            var live = Path.Combine(root, "wasm");
            workspace = Directory.Exists(live) ? live : null;
            build = candidate;
            return true;
        }
        return false;
    }
}
