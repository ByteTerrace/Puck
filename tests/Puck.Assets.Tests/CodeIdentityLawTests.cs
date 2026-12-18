using Puck.Testing;
using Xunit;

namespace Puck.Assets.Tests;

public sealed class CodeIdentityLawTests {
    [Fact]
    public void APlayerReadsPackagedProductsWithoutStampingThemAndKeepsNewProductsLocally() {
        using var files = new TemporaryDirectory(prefix: "puck-player-products-");
        var package = files.PathOf(name: "cache/derived");
        var writable = files.PathOf(name: "person/derived");
        var previous = (DerivedBytes.DefaultDirectory, CodeIdentity.MemoDirectory);
        var product = new DerivedBytes(name: "cartridge", roots: [("Puck.Assets", typeof(ContentPin).FullName!, nameof(ContentPin.Compute))]);

        try {
            DerivedBytes.DefaultDirectory = package;
            CodeIdentity.MemoDirectory = Path.Join(path1: writable, path2: "code");
            product.Ship(bytes: [7], inputs: "one", packageDirectory: package);
            var entries = Directory.GetFiles(path: package, searchOption: SearchOption.AllDirectories, searchPattern: "*");

            foreach (var entry in entries) { File.SetLastWriteTimeUtc(lastWriteTimeUtc: DateTime.UnixEpoch, path: entry); }
            Assert.Equal(expected: (byte)7, actual: Assert.Single(collection: product.Get(derive: static () => throw new InvalidOperationException(), inputs: "one")));
            Assert.All(collection: entries, action: entry => Assert.Equal(expected: DateTime.UnixEpoch, actual: File.GetLastWriteTimeUtc(path: entry)));
            Assert.Equal(expected: (byte)8, actual: Assert.Single(collection: product.Get(derive: static () => [8], inputs: "two")));
            Assert.Equal(expected: entries.Length, actual: Directory.GetFiles(path: package, searchOption: SearchOption.AllDirectories, searchPattern: "*").Length);
            Assert.True(condition: product.TryRead(bytes: out _, directory: writable, inputs: "two"));
        } finally {
            (DerivedBytes.DefaultDirectory, CodeIdentity.MemoDirectory) = previous;
        }
    }

    [Fact]
    public void AColdPlayerUsesTheWalkItShipsWithoutStampingItAndKeepsMissingWalksLocally() {
        using var files = new TemporaryDirectory(prefix: "puck-memo-");
        var package = files.PathOf(name: "cache/derived");
        var shipped = Path.Join(path1: package, path2: "code");
        var writable = files.PathOf(name: "person/derived/code");
        var previous = (DerivedBytes.DefaultDirectory, CodeIdentity.MemoDirectory);

        static UInt128 Read() => CodeIdentity.Of(directory: AppContext.BaseDirectory,
            roots: [("Puck.Assets", typeof(ContentPin).FullName!, nameof(ContentPin.Compute))]).Hash;

        try {
            DerivedBytes.DefaultDirectory = package;
            CodeIdentity.MemoDirectory = shipped;
            var expected = Read();
            var entries = Directory.GetFiles(path: shipped, searchOption: SearchOption.AllDirectories, searchPattern: "*");
            var stamp = DateTime.UnixEpoch;

            Assert.NotEmpty(collection: entries);
            foreach (var entry in entries) { File.SetLastWriteTimeUtc(lastWriteTimeUtc: stamp, path: entry); }
            CodeIdentity.MemoDirectory = writable;
            Assert.Equal(expected: expected, actual: Read());
            Assert.All(collection: entries, action: entry => Assert.Equal(expected: stamp, actual: File.GetLastWriteTimeUtc(path: entry)));
            Assert.False(condition: Directory.Exists(path: writable), userMessage: "Recomputed a shipped walk on a cold start.");

            DerivedBytes.DefaultDirectory = files.PathOf(name: "empty");
            Assert.Equal(expected: expected, actual: Read());
            Assert.True(condition: Directory.Exists(path: writable));
            Assert.False(condition: Directory.Exists(path: DerivedBytes.DefaultDirectory));
        } finally {
            (DerivedBytes.DefaultDirectory, CodeIdentity.MemoDirectory) = previous;
        }
    }
}
