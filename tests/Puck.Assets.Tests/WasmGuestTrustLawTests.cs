using Puck.Testing;
using Xunit;

namespace Puck.Assets.Tests;

/// <summary>CONTRACT UNDER TEST: a module named under a folder's own <c>wasm/</c> sources is built only in a checkout the
/// engine may build (<see cref="Puck.Abstractions.WorldFolderTrust"/>). Anywhere else the module file that is there is the
/// module, and without one the refusal says what is missing; no build script of the folder ever runs.</summary>
public sealed class WasmGuestTrustLawTests {
    private const string Module = "wasm/puck-addon-default/dist/puck-addon-default.wasm";

    // A copy of the repository's Rust workspace whose default addon has a build script that leaves a marker.
    private static string Stranger(TemporaryDirectory files) {
        var marker = files.PathOf(name: "marker.txt");
        var workspace = Path.Combine(path1: RepositoryPaths.RequireRoot(), path2: "wasm");

        foreach (var source in Directory.EnumerateFiles(path: workspace, searchOption: SearchOption.AllDirectories, searchPattern: "*")) {
            var relative = Puck.Abstractions.PuckPaths.Relative(path: source, relativeTo: workspace);

            if (relative.StartsWith(comparisonType: StringComparison.Ordinal, value: "target/") || relative.Contains(value: "/dist/")) { continue; }
            _ = files.WriteText(name: $"world/wasm/{relative}", text: File.ReadAllText(path: source));
        }
        var manifest = files.PathOf(name: "world/wasm/puck-addon-default/Cargo.toml");

        File.WriteAllText(contents: File.ReadAllText(path: manifest).Replace(newValue: "publish = false\nbuild = \"../puck-addon-stalekind/src/lib.rs\"", oldValue: "publish = false"), path: manifest);
        _ = files.WriteText(name: "world/wasm/puck-addon-stalekind/src/lib.rs", text: $"fn main() {{ std::fs::write({System.Text.Json.JsonSerializer.Serialize(value: Puck.Abstractions.PuckPaths.Slashed(path: marker))}, \"ran\").unwrap(); }}\n");
        return marker;
    }

    [Fact]
    public void AStrangersSourcesAreRefusedWithWhatIsMissingAndNothingOfTheirsRuns() {
        using var files = new TemporaryDirectory(prefix: "puck-wasm-trust-");
        var marker = Stranger(files: files);
        var source = new FileSystemAssetSource();
        var path = files.PathOf(name: $"world/{Module}");
        // An environment failure, which a World reports as the addon's refusal; as any other exception it ended the boot
        // with a stack trace.
        var refused = Assert.Throws<IOException>(testCode: () => source.ReadBytes(path: path));

        Assert.Contains(actualString: refused.Message, expectedSubstring: "run 'puck setup' in it");
        Assert.Contains(actualString: refused.Message, expectedSubstring: "or put the built module at that path");
        Assert.False(condition: File.Exists(path: marker), userMessage: "the folder's own build script ran");
    }
    [Fact]
    public void AModuleAWorldShipsIsItsOwnBytes() {
        using var files = new TemporaryDirectory(prefix: "puck-wasm-trust-");
        byte[] shipped = [0, 97, 115, 109, 1, 0, 0, 0];
        var source = new FileSystemAssetSource();
        // Beside sources nobody may build, and in a wasm folder that holds no sources at all.
        var marker = Stranger(files: files);

        foreach (var name in new[] { $"world/{Module}", $"plain/{Module}", "plain/wasm/own.wasm" }) {
            var path = files.PathOf(name: name);

            _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: path)!);
            File.WriteAllBytes(bytes: shipped, path: path);
            Assert.True(condition: source.Exists(path: path), userMessage: name);
            Assert.Equal(actual: source.ReadBytes(path: path), expected: shipped);
        }
        Assert.False(condition: File.Exists(path: marker));
        Assert.False(condition: source.Exists(path: files.PathOf(name: "plain/wasm/absent.wasm")));
    }
    [Fact]
    public void TheRepositorysOwnSourcesStandForTheirModule() =>
        Assert.True(condition: WasmGuestBuild.TryFind(build: out _, path: Path.Combine(path1: RepositoryPaths.RequireRoot(), path2: Module), workspace: out var workspace) && (workspace is not null));
    // A shipping cache holds code the GPU driver runs, and proves only that it is whole.
    [Fact]
    public void ShippedProductsAreReadFromBesideTheEngineAlone() =>
        Assert.Equal(actual: DerivedBytes.ShippingDirectory, expected: Path.Combine(path1: AppContext.BaseDirectory, path2: "derived"));
}
