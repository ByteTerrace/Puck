using System.Globalization;
using System.Text.Json;
using Puck.Abstractions;
using Xunit;

namespace Puck.Cli.Worktrees.Tests;

/// <summary>CONTRACT UNDER TEST: <c>puck worktrees status</c> reads each worktree's git state, newest write, lease use and
/// stall mark, matches leases to worktrees by the checkout their holders and waiters recorded, measures against one
/// <c>--base</c> branch, prints changes between polls, and leaves every file, index and lease as it found them.</summary>
public sealed class WorktreeStatusLawTests {
    private sealed class OffsetClock(TimeSpan offset) : TimeProvider {
        public override DateTimeOffset GetUtcNow() => (DateTimeOffset.UtcNow + offset);
    }

    private static void Commit(string worktree, string name, string message) {
        File.WriteAllText(path: Path.Combine(path1: worktree, path2: name), contents: (name + "\n"));
        _ = CliGit.Run(worktree, "add", name);
        var result = CliGit.Run(worktree, "-c", "user.name=law", "-c", "user.email=law@example.invalid", "-c", "commit.gpgsign=false", "commit", "--quiet", "--message", message);

        Assert.True(condition: (result.ExitCode == 0), userMessage: result.Stderr);
    }
    private static string[] Metadata(string holder, int pid, long ticks) => [holder, DateTimeOffset.UtcNow.ToString(format: "O", formatProvider: CultureInfo.InvariantCulture), pid.ToString(provider: CultureInfo.InvariantCulture), ticks.ToString(provider: CultureInfo.InvariantCulture)];
    private static Dictionary<string, (string Text, long Written)> Snapshot(string directory) => (Directory.Exists(path: directory)
        ? Directory.EnumerateFiles(path: directory, searchOption: SearchOption.AllDirectories, searchPattern: "*").ToDictionary(keySelector: file => Path.GetRelativePath(path: file, relativeTo: directory), elementSelector: file => (((Path.GetExtension(path: file) == ".guard") ? string.Empty : File.ReadAllText(path: file)), File.GetLastWriteTimeUtc(path: file).Ticks), comparer: StringComparer.Ordinal)
        : []);
    private static async Task<WorktreeBase> BaseAsync(string repository, string? name = "main") {
        var (resolved, what, why) = await WorktreeBase.ResolveAsync(cancellationToken: TestContext.Current.CancellationToken, given: name, repository: repository, warnings: []);

        Assert.True(condition: (resolved is not null), userMessage: $"{what}: {why}");
        return resolved!;
    }

    private sealed class Layout : IDisposable {
        public GitScratchCheckout Checkout { get; } = new();

        public string Leases => Path.Combine(path1: Path.GetDirectoryName(path: Checkout.Root)!, path2: "leases");

        public Dictionary<string, string> Paths { get; } = [];

        public Layout() {
            Checkout.Write(name: "tracked.txt", text: "base\n");
            _ = Checkout.Commit(message: "base");
            foreach (var lane in new[] { "lane-a", "lane-b", "lane-c", "lane-d", "lane-e" }) {
                _ = Checkout.Git("branch", lane);
                Paths[lane] = Checkout.AddWorktree(name: lane, revision: lane);
            }
            // lane-a: holds the gpu lease, with one unstaged change. lane-b: waits for it. lane-c and lane-d: committed
            // work and wrote nothing since. lane-e: nothing at all.
            Commit(worktree: Paths["lane-a"], name: "a.txt", message: "lane-a: work");
            File.WriteAllText(path: Path.Combine(path1: Paths["lane-a"], path2: "tracked.txt"), contents: "changed\n");
            Commit(worktree: Paths["lane-c"], name: "c.txt", message: "lane-c: work");
            Commit(worktree: Paths["lane-d"], name: "d.txt", message: "lane-d: work");
            // The start identity lease files record and LeaseFiles compares, which on Linux Process.StartTime is not.
            var ticks = Puck.Hosting.ProcessInspection.StartTicks(processId: Environment.ProcessId);

            // The holder and the live waiter are named for no lane; only the checkouts recorded beside them say whose
            // they are. The guard is what makes the holder live.
            _ = Directory.CreateDirectory(path: Path.Combine(path1: Leases, path2: "gpu"));
            Guard = FileLock.TryAcquire(path: Path.Combine(path1: Leases, path2: "gpu.guard"));
            File.WriteAllLines(path: Path.Combine(path1: Leases, path2: "gpu", path3: "holder"), contents: Metadata(holder: "boot-runner", pid: Environment.ProcessId, ticks: ticks));
            File.WriteAllText(path: Path.Combine(path1: Leases, path2: "gpu", path3: "checkout"), contents: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Environment.ProcessId}\n{ticks}\n{Paths["lane-a"]}\n"));
            _ = Directory.CreateDirectory(path: Path.Combine(path1: Leases, path2: "gpu.queue"));
            File.WriteAllLines(path: Path.Combine(path1: Leases, path2: "gpu.queue", path3: "000000000003"), contents: Metadata(holder: "lane-e dead", pid: 2147483, ticks: 1));
            File.WriteAllLines(path: Path.Combine(path1: Leases, path2: "gpu.queue", path3: "000000000007"), contents: Metadata(holder: "capture-runner", pid: Environment.ProcessId, ticks: ticks));
            _ = Directory.CreateDirectory(path: Path.Combine(path1: Leases, path2: "gpu.checkouts"));
            File.WriteAllText(path: Path.Combine(path1: Leases, path2: "gpu.checkouts", path3: "000000000007"), contents: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Environment.ProcessId}\n{ticks}\n{Paths["lane-b"]}\n"));
        }

        public FileStream? Guard { get; set; }

        public async Task<IReadOnlyList<WorktreeStatus.Row>> SnapshotAsync(TimeSpan later) => await WorktreeStatus.SnapshotAsync(leaseRoot: Leases, now: (DateTimeOffset.UtcNow + later), repository: Checkout.Root, stall: TimeSpan.FromMinutes(minutes: 30), statusBase: await BaseAsync(repository: Checkout.Root));
        public void Dispose() {
            Guard?.Dispose();
            Checkout.Dispose();
        }
    }

    [Fact]
    public async Task AHolderFileNoProcessHoldsTheGuardForHoldsNothing() {
        using var layout = new Layout();

        // The holder file still names this live process, but nothing holds the guard: the lock decides, not the pid.
        layout.Guard!.Dispose();
        layout.Guard = null;
        var rows = (await layout.SnapshotAsync(later: TimeSpan.Zero)).ToDictionary(keySelector: static row => row.Name);

        Assert.Empty(collection: rows["lane-a"].Leases);
        Assert.False(condition: CliLease.Inspect(name: "gpu", now: DateTimeOffset.UtcNow, root: layout.Leases).HolderAlive);
    }
    [Fact]
    public async Task EachWorktreeReportsItsGitStateLeaseAndStall() {
        using var layout = new Layout();
        var rows = (await layout.SnapshotAsync(later: TimeSpan.FromHours(hours: 2))).ToDictionary(keySelector: static row => row.Name);

        Assert.Equal(expected: 6, actual: rows.Count);
        Assert.True(condition: rows.Values.First().Main);
        Assert.Equal(expected: ("main", false), actual: (rows[Path.GetFileName(path: layout.Checkout.Root)].State, rows[Path.GetFileName(path: layout.Checkout.Root)].Stall));
        var a = rows["lane-a"];

        Assert.Equal(expected: 1, actual: a.Ahead);
        Assert.Equal(expected: 1, actual: a.Files);
        Assert.Equal(expected: 1, actual: a.Unstaged);
        Assert.Equal(expected: "lane-a: work", actual: a.Subject);
        Assert.Equal(expected: ["gpu:holding"], actual: a.Leases.Select(selector: static use => use.ToString()));
        Assert.False(condition: a.Stall);
        var b = Assert.Single(collection: rows["lane-b"].Leases);

        Assert.Equal(expected: ("queued", "7", 0), actual: (b.State, b.Ticket, b.Ahead));
        Assert.False(condition: rows["lane-b"].Stall);
        // Two hours without a write, holding and awaiting no lease: stalled, whatever their history.
        Assert.All(collection: ((string[])["lane-c", "lane-d", "lane-e"]), action: name => Assert.Equal(expected: ("active", true), actual: (rows[name].State, rows[name].Stall)));
        Assert.Equal(expected: (1, 0), actual: (rows["lane-c"].Ahead, rows["lane-e"].Ahead));
        Assert.Contains(expectedSubstring: "STALL", actualString: WorktreeStatus.Line(row: rows["lane-e"], now: DateTimeOffset.UtcNow.AddHours(hours: 2)));
        // The same layout read now has written within the interval, so nothing stalls.
        Assert.DoesNotContain(collection: await layout.SnapshotAsync(later: TimeSpan.Zero), filter: static row => row.Stall);
    }
    [Fact]
    public async Task TheReportChangesNothingAndTheJsonFormListsEveryWorktree() {
        using var layout = new Layout();
        var leases = Snapshot(directory: layout.Leases);
        var index = File.ReadAllBytes(path: Path.Combine(path1: layout.Checkout.Root, path2: ".git/worktrees/lane-a/index"));
        var indexWritten = File.GetLastWriteTimeUtc(path: Path.Combine(path1: layout.Checkout.Root, path2: ".git/worktrees/lane-a/index"));
        var main = await BaseAsync(repository: layout.Checkout.Root);
        var result = await ConsoleCapture.RunSplitAsync(run: () => WorktreeStatus.ExecuteAsync(clock: TimeProvider.System, json: true, leaseRoot: layout.Leases, repository: layout.Paths["lane-a"], stall: TimeSpan.FromMinutes(minutes: 30), statusBase: main));

        Assert.True(condition: (result.ExitCode == 0), userMessage: result.Error);
        var worktrees = result.Output.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n').Select(selector: static line => JsonDocument.Parse(json: line).RootElement).ToArray();

        Assert.Equal(expected: 6, actual: worktrees.Length);
        Assert.Contains(collection: worktrees, filter: static worktree => (worktree.GetProperty(propertyName: "name").GetString() == "lane-b"));
        Assert.All(collection: worktrees, action: static worktree => Assert.Equal(expected: "main", actual: worktree.GetProperty(propertyName: "base").GetString()));
        Assert.Equal(expected: leases, actual: Snapshot(directory: layout.Leases));
        Assert.Equal(expected: index, actual: File.ReadAllBytes(path: Path.Combine(path1: layout.Checkout.Root, path2: ".git/worktrees/lane-a/index")));
        Assert.Equal(expected: indexWritten, actual: File.GetLastWriteTimeUtc(path: Path.Combine(path1: layout.Checkout.Root, path2: ".git/worktrees/lane-a/index")));
        Assert.True(condition: File.Exists(path: Path.Combine(path1: layout.Leases, path2: "gpu.queue", path3: "000000000003")), userMessage: "a dead ticket is left for its next waiter to drop");
        var text = await ConsoleCapture.RunSplitAsync(run: () => WorktreeStatus.ExecuteAsync(clock: new OffsetClock(offset: TimeSpan.FromHours(hours: 2)), json: false, leaseRoot: layout.Leases, repository: layout.Checkout.Root, stall: TimeSpan.FromMinutes(minutes: 30), statusBase: main));

        Assert.Equal(expected: 6, actual: text.Output.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n').Length);
        // The holder, the waiter and the main checkout are not stalled; every other quiet worktree is.
        Assert.Equal(expected: ["lane-c", "lane-d", "lane-e"], actual: text.Output.Split(separator: '\n').Where(predicate: static line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: "STALL")).Select(selector: static line => line.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: ' ')[1]));
    }
    // Law: --base names a branch, local first, by exact name, and defaults to the branch the main checkout holds, from any
    // worktree; a tag is no branch.
    [Fact]
    public async Task TheBaseIsABranchDefaultingToTheMainCheckouts() {
        using var layout = new Layout();
        var fromLane = await BaseAsync(name: null, repository: layout.Paths["lane-c"]);

        Assert.Equal(expected: ("main", "refs/heads/main", true), actual: (fromLane.Name, fromLane.Reference, fromLane.Local));
        _ = layout.Checkout.Git("tag", "only-a-tag");
        var (tag, what, why) = await WorktreeBase.ResolveAsync(cancellationToken: TestContext.Current.CancellationToken, given: "only-a-tag", repository: layout.Checkout.Root, warnings: []);

        Assert.Null(@object: tag);
        Assert.Equal(actual: (what, why), expected: ("only-a-tag", "names no local or remote-tracking branch."));
        _ = layout.Checkout.Git("update-ref", "refs/remotes/origin/lane-c", "lane-c");
        var remote = await BaseAsync(name: "origin/lane-c", repository: layout.Checkout.Root);

        Assert.Equal(expected: ("refs/remotes/origin/lane-c", false), actual: (remote.Reference, remote.Local));
        // Against lane-c's remote-tracking branch, lane-c is ahead by nothing and lane-a by its own commit.
        var rows = (await WorktreeStatus.SnapshotAsync(leaseRoot: layout.Leases, now: DateTimeOffset.UtcNow, repository: layout.Checkout.Root, stall: TimeSpan.FromMinutes(minutes: 30), statusBase: remote, cancellationToken: TestContext.Current.CancellationToken)).ToDictionary(keySelector: static row => row.Name);

        Assert.Equal(expected: (0, 1), actual: (rows["lane-c"].Ahead, rows["lane-a"].Ahead));
    }
    // Law: a worktree is the one at its path. Worktrees elsewhere on the machine often share a directory name (each a
    // checkout called Puck); the watch compared rows by name, so two of them threw instead of printing what changed.
    [Fact]
    public void WorktreesSharingADirectoryNameAreToldApartByTheirPaths() {
        static WorktreeStatus.Row Row(string path, bool stall) => new(Ahead: 0, Branch: "lane", CommitAt: null, Error: null, Files: 0, Leases: [], Main: false, Name: "Puck", Path: path, Staged: 0, Stall: stall, State: "active", Subject: string.Empty, Unstaged: 0, WriteAt: null);
        WorktreeStatus.Row[] before = [Row(path: "C:/lanes/a/Puck", stall: false), Row(path: "C:/lanes/b/Puck", stall: false)];
        WorktreeStatus.Row[] after = [Row(path: "C:/lanes/a/Puck", stall: false), Row(path: "C:/lanes/b/Puck", stall: true), Row(path: "C:/lanes/c/Puck", stall: false)];

        Assert.Equal(expected: ["C:/lanes/b/Puck: STALL, no write for -", "C:/lanes/c/Puck: appeared on lane"], actual: WorktreeStatus.Changes(current: after, now: DateTimeOffset.UnixEpoch, previous: before));
    }
    [Fact]
    public async Task WatchingPrintsOnlyWhatChanged() {
        using var layout = new Layout();
        var before = await layout.SnapshotAsync(later: TimeSpan.FromHours(hours: 2));
        var now = DateTimeOffset.UtcNow.AddHours(hours: 2);

        Assert.Empty(collection: WorktreeStatus.Changes(current: before, now: now, previous: before));
        File.Delete(path: Path.Combine(path1: layout.Leases, path2: "gpu", path3: "holder"));
        var messages = WorktreeStatus.Changes(previous: before, current: await layout.SnapshotAsync(later: TimeSpan.FromHours(hours: 2)), now: now);

        Assert.Contains(collection: messages, filter: static message => (message == "lane-a: lease gpu:holding -> -"));
        // Without its lease the worktree that held it now reads as stalled; the queued and the already-stalled ones say nothing.
        Assert.Contains(collection: messages, filter: static message => message.StartsWith(comparisonType: StringComparison.Ordinal, value: "lane-a: STALL"));
        Assert.Equal(expected: 2, actual: messages.Count);
    }
}
