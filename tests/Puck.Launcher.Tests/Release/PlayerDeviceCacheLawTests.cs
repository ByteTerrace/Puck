using Puck.Launcher.Release;
using Puck.Overlays;
using Puck.Testing;
using Xunit;

namespace Puck.Launcher.Tests.Release;

// What a player's device makes (driver pipeline caches, shader bytecode, glyph packs) is keyed by what it was made from,
// so it belongs to the person, not to the version that made it. A boot of an installed version once wrote each into the
// version's own folder (cache/pipelines, cache/shaders, Assets/Fonts), which an update replaces, so every update began
// those caches empty: on the Steam Machine's RADV, Puck's pipeline cache alone turns a 64.8 s cold first view into 16.0 s.
public sealed class PlayerDeviceCacheLawTests {
    [Fact]
    public void ACompletePlayerWritesItsDeviceCachesOutsideItsFolderAndAProducerInsideIt() {
        using var directory = new TemporaryDirectory(prefix: "puck-player-caches-");
        var folder = directory.PathOf(name: "build");
        var cache = Path.Join(path1: folder, path2: PlayerBuildLayout.CacheDirectoryName);
        var person = directory.PathOf(name: "person");

        string PerUser(string name) => Path.Join(path1: person, path2: name);

        Directory.CreateDirectory(path: cache);
        File.WriteAllText(path: Path.Join(path1: folder, path2: PlayerBuildLayout.RecordName), contents: """{"complete":false}""");

        // A producer filling the build, or an isolated run, keeps its caches under its own root.
        var producing = PlayerBuildLayout.DeviceCacheDirectories(cacheRoot: cache, installCaches: person);

        Assert.Null(@object: producing.PackageDerived);
        Assert.All(collection: ((string[])[producing.Pipelines, producing.Shaders, producing.Glyphs, producing.Derived]), action: path => Assert.True(condition: Puck.Abstractions.PuckPaths.IsWithin(path: path, root: cache), userMessage: path));

        // The complete build an install holds is read, never written: every device cache is the person's own, the same
        // for every version.
        File.WriteAllText(path: Path.Join(path1: folder, path2: PlayerBuildLayout.RecordName), contents: """{"complete":true,"version":"one"}""");
        var first = PlayerBuildLayout.DeviceCacheDirectories(cacheRoot: cache, installCaches: person);

        Assert.Equal(expected: (PerUser(name: "pipelines"), PerUser(name: "shaders"), PerUser(name: "glyphs"), PerUser(name: "derived"), Path.Join(path1: cache, path2: "derived")), actual: first);
        File.WriteAllText(path: Path.Join(path1: folder, path2: PlayerBuildLayout.RecordName), contents: """{"complete":true,"version":"two"}""");
        Assert.Equal(expected: first, actual: PlayerBuildLayout.DeviceCacheDirectories(cacheRoot: cache, installCaches: person));
        Assert.Equal(expected: PlayerBuildLayout.DeviceCacheDirectories(cacheRoot: null).Derived, actual: PlayerBuildLayout.DeviceCacheDirectories(cacheRoot: cache).Derived);
    }
    [Fact]
    public void AGlyphPackIsCachedWhereItsHostNamesNeverBesideAnInstalledFont() {
        using var directory = new TemporaryDirectory(prefix: "puck-glyph-packs-");
        var fonts = directory.PathOf(name: "install/Assets/Fonts");
        var packs = directory.PathOf(name: "person/glyphs");
        var font = Path.Combine(path1: AppContext.BaseDirectory, path2: "Assets", path3: "Fonts", path4: "source");

        Directory.CreateDirectory(path: Path.Join(path1: fonts, path2: "source"));
        File.Copy(destFileName: Path.Join(path1: fonts, path2: "source", path3: "JetBrainsMono-Regular.ttf"), sourceFileName: Path.Join(path1: font, path2: "JetBrainsMono-Regular.ttf"));
        var before = Directory.GetFiles(path: fonts, searchOption: SearchOption.AllDirectories, searchPattern: "*");

        var built = new OverlayGlyphAtlasSet(fontsDirectory: fonts, packsDirectory: packs).LoadOverlayPack(extraCodePoints: [0x2190]);

        Assert.NotNull(@object: built);
        Assert.Equal(expected: before, actual: Directory.GetFiles(path: fonts, searchOption: SearchOption.AllDirectories, searchPattern: "*"));
        Assert.Single(collection: Directory.GetFiles(path: packs, searchPattern: "*.pack"));
        // The next start reads the cached pack.
        Assert.Equal(expected: built.Words.ToArray(), actual: new OverlayGlyphAtlasSet(fontsDirectory: fonts, packsDirectory: packs).LoadOverlayPack(extraCodePoints: [0x2190])!.Words.ToArray());
    }
}
