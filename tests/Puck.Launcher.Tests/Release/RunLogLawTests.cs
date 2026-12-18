using Puck.Confinement;
using Puck.Testing;
using Xunit;

namespace Puck.Launcher.Tests.Release;

/// <summary>A run's log keeps what a report needs, nothing a person should not send, and never stops the run it
/// watches.</summary>
public sealed class RunLogLawTests : IDisposable {
    private readonly TemporaryDirectory m_directory = new(prefix: "puck-run-log-");

    public void Dispose() => m_directory.Dispose();

    // A disk that takes a little and then no more.
    private sealed class FullDisk(int room) : MemoryStream {
        public override void Write(ReadOnlySpan<byte> buffer) {
            if ((Length + buffer.Length) > room) { throw new IOException(message: "There is not enough space on the disk."); }
            base.Write(buffer: buffer);
        }
    }

    private static string Read(string path) {
        using var reader = new StreamReader(stream: new FileStream(access: FileAccess.Read, mode: FileMode.Open, path: path, share: (FileShare.ReadWrite | FileShare.Delete)));

        return reader.ReadToEnd();
    }

    // A report and a reader take the newest log by its name, so the names sort as the runs began, two in one second too.
    [Fact]
    public void LogsSortAsTheirRunsBegan() {
        var directory = Directory.CreateTempSubdirectory(prefix: "puck-run-log-order-").FullName;

        try {
            var names = new List<string>();

            for (var run = 0; (run < 3); run++) {
                using var log = RunLog.Open(directory: directory, name: "play");

                names.Add(item: Path.GetFileName(path: log.Path!));
                Thread.Sleep(millisecondsTimeout: 5);
            }
            Assert.Equal(expected: names, actual: names.Order(comparer: StringComparer.Ordinal));
            Assert.Equal(expected: 3, actual: names.Distinct(comparer: StringComparer.Ordinal).Count());
        } finally {
            Directory.Delete(path: directory, recursive: true);
        }
    }
    [Fact]
    public void ALineIsOnDiskTheMomentItIsWritten() {
        using var log = RunLog.Open(directory: m_directory.PathOf(name: "logs"), name: "play");

        log.Write(line: "the last words");
        Assert.Contains(actualString: Read(path: log.Path!), expectedSubstring: "the last words");
    }
    [Fact]
    public void ALogThatCannotBeOpenedKeepsNothingAndSaysNothing() {
        File.WriteAllText(contents: "a file stands where the folder would", path: m_directory.PathOf(name: "logs"));
        using var log = RunLog.Open(directory: m_directory.PathOf(name: "logs"), name: "play");

        log.Write(line: "unheard");
        Assert.Null(@object: log.Path);
    }
    [Fact]
    public void ADiskThatFillsEndsTheLogAndNotTheRun() {
        using var log = RunLog.Over(stream: new FullDisk(room: 64));

        for (var line = 0; (line < 100); line++) { log.Write(line: "a line of the run that goes on"); }
    }
    [InlineData("password=hunter2hunter2", "hunter2")]
    [InlineData("{\"access_token\": \"abcdef012345\"}", "abcdef012345")]
    [InlineData("AccountKey=Zm9vYmFyYmF6;EndpointSuffix=core", "Zm9vYmFyYmF6")]
    [InlineData("Authorization: Bearer abc.def.ghi", "abc.def.ghi")]
    [InlineData("got eyJhbGciOiJFUzI1NiJ9.eyJzdWIiOiJtZSJ9.c2lnbmF0dXJl back", "eyJzdWIiOiJtZSJ9")]
    [InlineData("-----BEGIN PRIVATE KEY-----MIGHAgEAMBMG", "MIGHAgEAMBMG")]
    [InlineData("https://x.blob.example/c?sv=1&sig=c2lnbmF0dXJl", "c2lnbmF0dXJl")]
    [Theory]
    public void ASecretNeverReachesTheLog(string line, string secret) {
        using var log = RunLog.Open(directory: m_directory.PathOf(name: "logs"), name: "play");

        log.Write(line: line);
        Assert.DoesNotContain(actualString: Read(path: log.Path!), expectedSubstring: secret);
    }
    [Fact]
    public void TheHomeFolderWhichHoldsAPersonsNameIsSpelledShort() {
        var home = Environment.GetFolderPath(folder: Environment.SpecialFolder.UserProfile);

        Assert.Equal(actual: RunLog.Clean(text: $"saves in {Path.Combine(path1: home, path2: "Puck")}"), expected: $"saves in ~{Path.DirectorySeparatorChar}Puck");
        Assert.Equal(actual: RunLog.Clean(text: "[run: first frame 4.2 s after the start]"), expected: "[run: first frame 4.2 s after the start]");
    }
    [Fact]
    public void ALongRunKeepsItsStartAndItsEnd() {
        using var log = RunLog.Open(directory: m_directory.PathOf(name: "logs"), name: "play");
        var filler = new string(c: 'x', count: 1000);

        log.Write(line: "the start");
        for (var line = 0; (line < ((RunLog.SegmentBytes / 1000) * 4)); line++) { log.Write(line: filler); }
        log.Write(line: "the end");
        var parts = Directory.GetFiles(path: m_directory.PathOf(name: "logs"));

        Assert.Equal(actual: parts.Length, expected: 3);
        Assert.Contains(actualString: Read(path: log.Path!), expectedSubstring: "the start");
        Assert.Contains(collection: parts, filter: static part => Read(path: part).Contains(comparisonType: StringComparison.Ordinal, value: "the end"));
        Assert.All(action: static part => Assert.True(condition: (new FileInfo(fileName: part).Length <= RunLog.SegmentBytes)), collection: parts);
    }
    [Fact]
    public void OpeningALogRemovesTheOldestPastTheBounds() {
        var logs = Directory.CreateDirectory(path: m_directory.PathOf(name: "logs")).FullName;

        for (var run = 0; (run < (RunLog.MaximumFiles + 20)); run++) {
            var path = Path.Combine(path1: logs, path2: $"{run:D4}.log");

            File.WriteAllText(contents: "run", path: path);
            File.SetLastWriteTimeUtc(lastWriteTimeUtc: DateTime.UtcNow.AddDays(value: (run - 1000)), path: path);
        }
        File.WriteAllText(contents: "a note of the person's own", path: Path.Combine(path1: logs, path2: "notes.txt"));
        using (RunLog.Open(directory: logs, name: "play")) { }
        Assert.Equal(actual: Directory.GetFiles(path: logs, searchPattern: "*.log").Length, expected: RunLog.MaximumFiles);
        Assert.False(condition: File.Exists(path: Path.Combine(path1: logs, path2: "0000.log")));
        Assert.True(condition: File.Exists(path: Path.Combine(path1: logs, path2: "notes.txt")));
    }
}
