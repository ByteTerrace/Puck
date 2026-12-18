using Puck.Confinement;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Core.Tests;

public sealed class RunDirectorySweepLawTests : IDisposable {
    // Past the depth at which a recursive delete overflows the stack.
    private const int Depth = 5000;
    private const string Kind = "sweeplaw";
    private const int SmallStackBytes = (256 * 1024);

    private readonly TemporaryDirectory m_root = new(prefix: "puck-sweeproot-");

    // A finished run's directory: this process's id with a creation time that makes the process a later reuse of the id.
    // The law ages it (Age) once it holds what the law puts in it: Linux has no settable birth time, so .NET sets the
    // directory's last write time there, and its creation time reads as the earlier of the two; adding an entry writes
    // the directory again and would make it new.
    private string StaleDirectory(string token) {
        var path = m_root.PathOf(name: $"puck-{Kind}-{Environment.ProcessId}-{token}");

        _ = Directory.CreateDirectory(path: path);
        Age(path: path);

        return path;
    }
    private static void Age(string path) {
        Directory.SetCreationTimeUtc(creationTimeUtc: (DateTime.UtcNow - TimeSpan.FromDays(value: 2)), path: path);
        Directory.SetLastWriteTimeUtc(lastWriteTimeUtc: (DateTime.UtcNow - TimeSpan.FromDays(value: 2)), path: path);
    }

    [Fact]
    public void AnOldCreationTimeCannotMakeALiveRunSweepable() {
        var kind = $"sweeplaw-{Guid.NewGuid():N}";
        using var active = RunDirectory.Create(prefix: kind, keepOnFailure: false);
        var file = Path.Combine(path1: active.Path, path2: "live");

        File.WriteAllText(contents: "owned", path: file);
        Age(path: active.Path);
        Assert.Equal(0, RunDirectory.Sweep(prefix: kind, age: RunDirectory.StaleAge));
        Assert.Equal("owned", File.ReadAllText(path: file));
        active.Conclude(passed: true);
        Assert.False(condition: Directory.Exists(path: active.Path));
    }
    [Fact]
    public void AStaleDirectoryOfAnyDepthIsSweptWithoutOverflowingTheStack() {
        var stale = StaleDirectory(token: "deep");

        using (var anchor = ConfinedDirectory.OpenAnchor(create: false, path: stale)) {
            var current = anchor!;

            for (var level = 0; (level < Depth); level++) {
                var next = current.Child(create: true, name: "d")!;

                if (level > 0) {
                    current.Dispose();
                }

                current = next;
            }

            using (current.OpenFile(create: true, name: "leaf.txt")) { }
            current.Dispose();
        }
        Age(path: stale);

        var report = new StringWriter();
        var removed = -1;

        // A recursive removal of this depth needs far more than the stack this thread has; an iterative one needs none.
        var sweeper = new Thread(
            maxStackSize: SmallStackBytes,
            start: () => removed = RunDirectory.Sweep(age: TimeSpan.FromHours(value: 1), prefix: Kind, report: report, root: m_root.RootPath)
        );

        sweeper.Start();
        sweeper.Join();
        Assert.Equal(actual: removed, expected: 1);
        Assert.False(condition: Directory.Exists(path: stale));
        Assert.Equal(expected: "", actual: report.ToString());
    }
    [Fact]
    public void AStaleDirectoryHoldingALinkOutOfTheRootIsRemovedWithTheTargetUntouched() {
        var outside = m_root.PathOf(name: "outside");
        var stale = StaleDirectory(token: "linked");

        _ = Directory.CreateDirectory(path: outside);
        File.WriteAllText(contents: "kept", path: Path.Combine(path1: outside, path2: "evidence.txt"));
        File.WriteAllText(contents: "gone", path: Path.Combine(path1: stale, path2: "loose.txt"));
        DirectoryLinks.Create(link: Path.Combine(path1: stale, path2: "escape"), target: outside);
        Age(path: stale);

        var report = new StringWriter();

        Assert.Equal(expected: 1, actual: RunDirectory.Sweep(age: TimeSpan.FromHours(value: 1), prefix: Kind, report: report, root: m_root.RootPath));
        Assert.False(condition: Directory.Exists(path: stale));
        Assert.Equal(expected: "kept", actual: File.ReadAllText(path: Path.Combine(path1: outside, path2: "evidence.txt")));
        Assert.Equal(expected: "", actual: report.ToString());

        // A later sweep still removes another finished run.
        var next = StaleDirectory(token: "plain");

        File.WriteAllText(contents: "gone", path: Path.Combine(path1: next, path2: "loose.txt"));
        Age(path: next);
        Assert.Equal(expected: 1, actual: RunDirectory.Sweep(age: TimeSpan.FromHours(value: 1), prefix: Kind, report: new StringWriter(), root: m_root.RootPath));
        Assert.False(condition: Directory.Exists(path: next));
    }
    public void Dispose() => m_root.Dispose();
}
