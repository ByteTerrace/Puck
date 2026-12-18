using Puck.Testing;
using Xunit;

namespace Puck.Assets.Tests;

public sealed class CodeIdentityLawTests {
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
