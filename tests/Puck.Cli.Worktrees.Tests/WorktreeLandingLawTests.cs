using System.Globalization;
using System.Text.Json;
using Puck.Abstractions;
using Puck.Confinement;
using Xunit;

namespace Puck.Cli.Worktrees.Tests;

/// <summary>CONTRACT UNDER TEST: <c>puck worktrees landed</c> recognizes landed histories, retains every unreadable tree,
/// blocks unsafe removals, and leaves Git's recorded state unchanged.</summary>
public abstract class WorktreeLandingLaws {
    private protected sealed class FixedClock(DateTimeOffset now) : TimeProvider {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private protected static readonly TimeProvider Clock = new FixedClock(now: new DateTimeOffset(day: 1, hour: 0, minute: 0, month: 1, offset: TimeSpan.Zero, second: 0, year: 2030));

    private protected static GitScratchCheckout Checkout() {
        var checkout = new GitScratchCheckout();

        _ = checkout.Git("config", "core.longpaths", "true");
        _ = checkout.Git("config", "core.excludesFile", Path.Combine(path1: checkout.Root, path2: ".git/info/exclude"));
        _ = checkout.Git("config", "core.attributesFile", Path.Combine(path1: checkout.Root, path2: ".git/info/attributes"));
        checkout.Write(name: ".gitattributes", text: "* text eol=lf\n");
        checkout.Write(name: "tracked.txt", text: "base\n");
        _ = checkout.Commit(message: "base");
        return checkout;
    }
    /// <summary>One report as its JSON lines: the entries, and the errors after them.</summary>
    private protected sealed class Landing(string output) : IDisposable {
        private readonly JsonDocument[] m_records = [.. output.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n').Select(selector: static line => JsonDocument.Parse(json: line))];

        public JsonElement[] Entries => [.. m_records.Select(selector: static record => record.RootElement).Where(predicate: static record => !record.TryGetProperty(propertyName: "error", value: out _))];
        public string[] Errors => [.. m_records.Select(selector: static record => record.RootElement).Where(predicate: static record => record.TryGetProperty(propertyName: "error", value: out _)).Select(selector: static record => record.GetProperty(propertyName: "error").GetString()!)];
        public string[] Bases => [.. m_records.Select(selector: static record => record.RootElement.GetProperty(propertyName: "base").GetString()!).Distinct(comparer: StringComparer.Ordinal)];

        public void Dispose() {
            foreach (var record in m_records) { record.Dispose(); }
        }
    }

    private protected static Task<(int ExitCode, string Output, string Error)> RunAsync(GitScratchCheckout checkout, string? into, bool json = true, TimeProvider? clock = null) =>
        ConsoleCapture.RunSplitAsync(run: () => WorktreeLanding.ExecuteAsync(baseName: into, cancellationToken: TestContext.Current.CancellationToken, clock: (clock ?? Clock), json: json, repository: checkout.Root));
    private protected static async Task<Landing> ReportAsync(GitScratchCheckout checkout, TimeProvider? clock = null, string into = "main") {
        var result = await RunAsync(checkout: checkout, clock: clock, into: into);

        Assert.True(condition: (result.ExitCode == 0), userMessage: result.Error);
        Assert.Empty(collection: result.Error);
        var report = new Landing(output: result.Output);

        Assert.Equal(expected: [into], actual: report.Bases);
        Assert.Empty(collection: report.Errors);
        return report;
    }
    private protected static JsonElement Entry(Landing report, string branch) => Assert.Single(collection: report.Entries, predicate: entry => (entry.GetProperty(propertyName: "branch").GetString() == branch));
    private protected static string[] Blockers(JsonElement entry) => entry.GetProperty(propertyName: "blockers").EnumerateArray().Select(selector: static value => value.GetString()!).ToArray();
    private protected static void Landed(JsonElement entry, string landed, bool removable) {
        Assert.Equal(expected: landed, actual: entry.GetProperty(propertyName: "landed").GetString());
        Assert.Equal(expected: removable, actual: entry.GetProperty(propertyName: "removable").GetBoolean());
    }
    private protected static string CommitChange(GitScratchCheckout checkout, string name, string text) {
        checkout.Write(name: name, text: text);
        return checkout.Commit(message: name);
    }
    private protected static string GitAsAuthor(GitScratchCheckout checkout, params string[] arguments) => checkout.Git(["-c", "user.name=law", "-c", "user.email=law@example.invalid", "-c", "commit.gpgsign=false", .. arguments]);
    private protected static Dictionary<string, (string Bytes, long Written)> Snapshot(string gitDirectory) => Directory.EnumerateFiles(path: gitDirectory, searchOption: SearchOption.AllDirectories, searchPattern: "*")
        .ToDictionary(keySelector: file => Path.GetRelativePath(path: file, relativeTo: gitDirectory), elementSelector: static file => (Convert.ToBase64String(inArray: File.ReadAllBytes(path: file)), File.GetLastWriteTimeUtc(path: file).Ticks), comparer: StringComparer.Ordinal);
}
/// <summary>The report recognizes landed histories: squash-equivalent, patch-equivalent and ancestor landings, partial landings, unlanded merge resolutions and staged renames.</summary>
public sealed class WorktreeLandingLandingLawTests : WorktreeLandingLaws {
    [Fact]
    public async Task TwoCommitSquashIsRemovableOnlyAfterLanding() {
        using var checkout = Checkout();

        _ = checkout.Git("checkout", "-b", "squashed");
        _ = CommitChange(checkout: checkout, name: "first.txt", text: "first\n");
        _ = CommitChange(checkout: checkout, name: "second.txt", text: "second\n");
        _ = checkout.Git("checkout", "main");
        using (var before = await ReportAsync(checkout: checkout)) {
            Landed(entry: Entry(branch: "squashed", report: before), landed: "no", removable: false);
        }
        _ = checkout.Git("merge", "--squash", "squashed");
        _ = checkout.Commit(message: "land both changes together");
        using var after = await ReportAsync(checkout: checkout);
        var entry = Entry(branch: "squashed", report: after);

        Landed(entry: entry, landed: "squash-equivalent", removable: true);
        Assert.Equal(expected: 2, actual: entry.GetProperty(propertyName: "unlanded").GetInt32());
        Assert.Empty(collection: Blockers(entry: entry));
        Assert.Equal(expected: JsonValueKind.Null, actual: entry.GetProperty(propertyName: "dirty").ValueKind);
    }
    [Fact]
    public async Task CherryPicksArePatchEquivalentAndMergedHistoryIsAncestor() {
        using var checkout = Checkout();

        _ = checkout.Git("checkout", "-b", "picked");
        var first = CommitChange(checkout: checkout, name: "first.txt", text: "first\n");
        var second = CommitChange(checkout: checkout, name: "second.txt", text: "second\n");

        _ = checkout.Git("checkout", "main");
        _ = CommitChange(checkout: checkout, name: "main.txt", text: "move the parent\n");
        _ = GitAsAuthor(checkout, "cherry-pick", first, second);
        _ = checkout.Git("checkout", "-b", "merged");
        _ = CommitChange(checkout: checkout, name: "merged.txt", text: "merged\n");
        _ = checkout.Git("checkout", "main");
        _ = GitAsAuthor(checkout, "merge", "--no-ff", "--message", "merge", "merged");
        using var report = await ReportAsync(checkout: checkout);

        Landed(entry: Entry(branch: "picked", report: report), landed: "patch-equivalent", removable: true);
        Landed(entry: Entry(branch: "merged", report: report), landed: "ancestor", removable: true);
        Assert.Equal(expected: 0, actual: Entry(branch: "picked", report: report).GetProperty(propertyName: "unlanded").GetInt32());
    }
    [Fact]
    public async Task OneUnlandedCommitBlocksRemovalEvenAfterAPartialLanding() {
        using var checkout = Checkout();

        _ = checkout.Git("checkout", "-b", "partial");
        var first = CommitChange(checkout: checkout, name: "first.txt", text: "first\n");

        _ = CommitChange(checkout: checkout, name: "remaining.txt", text: "remaining\n");
        _ = checkout.Git("checkout", "main");
        _ = CommitChange(checkout: checkout, name: "main.txt", text: "different parent\n");
        _ = GitAsAuthor(checkout, "cherry-pick", first);
        using var report = await ReportAsync(checkout: checkout);
        var entry = Entry(branch: "partial", report: report);

        Landed(entry: entry, landed: "no", removable: false);
        Assert.Equal(expected: 1, actual: entry.GetProperty(propertyName: "unlanded").GetInt32());
        Assert.Equal(expected: new[] { "unlanded" }, actual: Blockers(entry: entry));
    }
    [Fact]
    public async Task AMergeWithUnlandedResolutionWorkIsNotPatchEquivalent() {
        using var checkout = Checkout();

        _ = checkout.Git("checkout", "-b", "left");
        var left = CommitChange(checkout: checkout, name: "left.txt", text: "left\n");

        _ = checkout.Git("checkout", "main");
        _ = checkout.Git("checkout", "-b", "right");
        var right = CommitChange(checkout: checkout, name: "right.txt", text: "right\n");

        _ = checkout.Git("checkout", "main");
        _ = checkout.Git("merge", "--ff-only", "left");
        _ = GitAsAuthor(checkout, "merge", "--no-ff", "--message", "land both parents", "right");
        checkout.Write(name: "resolution.txt", text: "work present only in the lane's merge\n");
        _ = checkout.Git("add", "resolution.txt");
        var tree = checkout.Git("write-tree").Trim();
        var merge = GitAsAuthor(checkout, "commit-tree", tree, "-p", left, "-p", right, "-m", "unlanded resolution").Trim();

        _ = checkout.Git("update-ref", "refs/heads/resolution", merge);
        _ = checkout.Git("reset", "--hard", "main");
        using var report = await ReportAsync(checkout: checkout);

        Landed(entry: Entry(branch: "resolution", report: report), landed: "no", removable: false);
        Assert.Equal(expected: new[] { "unlanded" }, actual: Blockers(entry: Entry(branch: "resolution", report: report)));
    }
    [Fact]
    public async Task StagedRenameCountsOnceAndGitRefusalStaysVisible() {
        using var checkout = Checkout();

        _ = checkout.Git("branch", "rename");
        var renamed = checkout.AddWorktree(name: "rename", revision: "rename");

        _ = checkout.Git("-C", renamed, "mv", "tracked.txt", "renamed file.txt");
        _ = checkout.Git("branch", "refused");
        var refused = checkout.AddWorktree(name: "refused", revision: "refused");

        File.SetAttributes(path: Path.Combine(path1: refused, path2: ".git"), fileAttributes: FileAttributes.Normal);
        File.WriteAllText(path: Path.Combine(path1: refused, path2: ".git"), contents: "gitdir: nowhere\n");
        using var report = await ReportAsync(checkout: checkout);
        var rename = Entry(branch: "rename", report: report);

        Assert.Equal(expected: 1, actual: rename.GetProperty(propertyName: "dirty").GetProperty(propertyName: "modified").GetInt32());
        Assert.Equal(expected: 0, actual: rename.GetProperty(propertyName: "dirty").GetProperty(propertyName: "untracked").GetInt32());
        var unreadable = Entry(branch: "refused", report: report);

        Assert.Contains(expectedSubstring: "git rev-parse exited", actualString: unreadable.GetProperty(propertyName: "unreadable").GetString());
        Assert.Equal(expected: new[] { "unreadable" }, actual: Blockers(entry: unreadable));
        Assert.False(condition: unreadable.GetProperty(propertyName: "removable").GetBoolean());
    }
}
/// <summary>The report blocks unsafe removals and leaves Git's recorded state unchanged: dirty, detached and missing worktrees, ages on the supplied clock, and every git file preserved.</summary>
public sealed class WorktreeLandingBlockerLawTests : WorktreeLandingLaws {
    [Fact]
    public async Task ModifiedAndUntrackedFilesBlockALandedWorktree() {
        using var checkout = Checkout();

        _ = checkout.Git("branch", "dirty");
        var path = checkout.AddWorktree(name: "dirty tree", revision: "dirty");

        File.WriteAllText(path: Path.Combine(path1: path, path2: "tracked.txt"), contents: "modified\n");
        File.WriteAllText(path: Path.Combine(path1: path, path2: "untracked.txt"), contents: "untracked\n");
        using var report = await ReportAsync(checkout: checkout);
        var entry = Entry(branch: "dirty", report: report);

        Assert.Equal(expected: 1, actual: entry.GetProperty(propertyName: "dirty").GetProperty(propertyName: "modified").GetInt32());
        Assert.Equal(expected: 1, actual: entry.GetProperty(propertyName: "dirty").GetProperty(propertyName: "untracked").GetInt32());
        Landed(entry: entry, landed: "ancestor", removable: false);
        Assert.Equal(expected: new[] { "dirty" }, actual: Blockers(entry: entry));
        Assert.Equal(expected: PuckPaths.Normalize(path: path), actual: entry.GetProperty(propertyName: "worktree").GetString());
        Assert.Equal(expected: 2, actual: report.Entries.Length);
    }
    [Fact]
    public async Task DetachedWorktreeHasItsOwnEntryAndHeadBasedLanding() {
        using var checkout = Checkout();
        var head = checkout.Git("rev-parse", "HEAD").Trim();
        var path = checkout.AddWorktree(detached: true, name: "detached", revision: head);
        using var report = await ReportAsync(checkout: checkout);
        var entry = Assert.Single(collection: report.Entries, predicate: entry => (entry.GetProperty(propertyName: "branch").ValueKind == JsonValueKind.Null));

        Assert.Equal(expected: head, actual: entry.GetProperty(propertyName: "head").GetString());
        Assert.Equal(expected: PuckPaths.Normalize(path: path), actual: entry.GetProperty(propertyName: "worktree").GetString());
        Landed(entry: entry, landed: "ancestor", removable: true);
        Assert.Equal(expected: 2, actual: report.Entries.Length);
    }
    [Fact]
    public async Task MissingWorktreeStaysListedAndBlocksRemoval() {
        using var checkout = Checkout();

        _ = checkout.Git("branch", "missing");
        var path = checkout.AddWorktree(name: "missing", revision: "missing");

        ConfinedDirectory.RemoveTree(path: path);
        using var report = await ReportAsync(checkout: checkout);
        var entry = Entry(branch: "missing", report: report);

        Assert.Contains(expectedSubstring: "missing", actualString: entry.GetProperty(propertyName: "unreadable").GetString());
        Assert.False(condition: string.IsNullOrEmpty(value: entry.GetProperty(propertyName: "prunable").GetString()));
        Assert.Equal(expected: JsonValueKind.Null, actual: entry.GetProperty(propertyName: "dirty").ValueKind);
        Landed(entry: entry, landed: "ancestor", removable: false);
        Assert.Equal(expected: new[] { "unreadable" }, actual: Blockers(entry: entry));
        Assert.Equal(expected: 2, actual: report.Entries.Length);
    }
    [Fact]
    public async Task AgeUsesTheSuppliedClockAndATagIsNoBase() {
        using var checkout = Checkout();
        var date = DateTimeOffset.Parse(input: checkout.Git("show", "--no-patch", "--format=%cI", "HEAD").Trim(), formatProvider: CultureInfo.InvariantCulture);
        using var report = await ReportAsync(checkout: checkout, clock: new FixedClock(now: date.AddHours(hours: 71)));
        var entry = Entry(branch: "main", report: report);

        Assert.Equal(expected: date, actual: entry.GetProperty(propertyName: "lastCommit").GetDateTimeOffset());
        Assert.Equal(expected: 2, actual: entry.GetProperty(propertyName: "ageDays").GetInt64());
        _ = checkout.Git("tag", "only-a-tag");
        var result = await RunAsync(checkout: checkout, into: "only-a-tag");

        Assert.Equal(actual: result.ExitCode, expected: 2);
        Assert.Empty(collection: result.Output);
        Assert.Contains(actualString: result.Error, expectedSubstring: "puck worktrees landed: only-a-tag: names no local or remote-tracking branch.");
    }
    // Law: with no --base the report measures against the branch the main checkout holds, as status does.
    [Fact]
    public async Task AnOmittedBaseIsTheMainCheckoutsBranch() {
        using var checkout = Checkout();

        _ = checkout.Git("branch", "lane");
        var result = await RunAsync(checkout: checkout, into: null);

        Assert.True(condition: (result.ExitCode == 0), userMessage: result.Error);
        using var report = new Landing(output: result.Output);

        Assert.Equal(expected: ["main"], actual: report.Bases);
        Landed(entry: Entry(branch: "lane", report: report), landed: "ancestor", removable: true);
    }
    // Law: without --json the report is a table: a header, a row per entry naming what blocks it, and a summary.
    [Fact]
    public async Task TheTableNamesEveryEntryAndWhatBlocksIt() {
        using var checkout = Checkout();

        _ = checkout.Git("checkout", "-b", "unlanded");
        _ = CommitChange(checkout: checkout, name: "first.txt", text: "first\n");
        _ = checkout.Git("checkout", "main");
        _ = checkout.Git("branch", "landed");
        var result = await RunAsync(checkout: checkout, into: "main", json: false);

        Assert.True(condition: (result.ExitCode == 0), userMessage: result.Error);
        var lines = result.Output.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n');
        string[] Row(string branch) => lines.Single(predicate: line => (line.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: ' ')[1] == branch)).Split(options: StringSplitOptions.RemoveEmptyEntries, separator: ' ');

        Assert.StartsWith(expectedStartString: "REMOVABLE  BRANCH", actualString: lines[0], comparisonType: StringComparison.Ordinal);
        Assert.Equal(expected: ["yes", "landed", "ancestor", "0"], actual: Row(branch: "landed")[..4]);
        Assert.Equal(expected: ["no", "unlanded", "no", "1"], actual: Row(branch: "unlanded")[..4]);
        Assert.Equal(expected: "unlanded", actual: Row(branch: "unlanded")[^1]);
        Assert.Equal(expected: "main-worktree,integration-branch,main-worktree-branch", actual: Row(branch: "main")[^1]);
        Assert.Equal(expected: "1 of 3 removable against main.", actual: lines[^1]);
    }
    [Fact]
    public async Task ReportPreservesRefsWorktreeListingStatusAndAllGitFiles() {
        using var checkout = Checkout();

        _ = checkout.Git("checkout", "-b", "landed");
        _ = CommitChange(checkout: checkout, name: "first.txt", text: "first\n");
        _ = CommitChange(checkout: checkout, name: "second.txt", text: "second\n");
        _ = checkout.Git("checkout", "main");
        _ = checkout.Git("merge", "--squash", "landed");
        _ = checkout.Commit(message: "squash");
        var path = checkout.AddWorktree(name: "landed", revision: "landed");

        _ = checkout.Git("remote", "add", "origin", "https://example.invalid/no-contact.git");
        _ = checkout.Git("update-ref", "refs/remotes/origin/landed", "landed");
        _ = checkout.Git("branch", "--set-upstream-to=origin/landed", "landed");
        // Changed timestamps force an index refresh if the report forgets --no-optional-locks.
        File.SetLastWriteTimeUtc(path: Path.Combine(path1: path, path2: "tracked.txt"), lastWriteTimeUtc: DateTime.UtcNow.AddHours(value: -2));
        var refs = checkout.Git("for-each-ref", "--format=%(refname)%00%(objectname)");
        var worktrees = checkout.Git("worktree", "list", "--porcelain", "-z");
        var status = checkout.Git("--no-optional-locks", "status", "--porcelain=v2", "-z");
        var gitDirectory = Path.Combine(path1: checkout.Root, path2: ".git");
        var before = Snapshot(gitDirectory: gitDirectory);
        using var report = await ReportAsync(checkout: checkout);

        Assert.Equal(expected: refs, actual: checkout.Git("for-each-ref", "--format=%(refname)%00%(objectname)"));
        Assert.Equal(expected: worktrees, actual: checkout.Git("worktree", "list", "--porcelain", "-z"));
        Assert.Equal(expected: status, actual: checkout.Git("--no-optional-locks", "status", "--porcelain=v2", "-z"));
        var after = Snapshot(gitDirectory: gitDirectory);

        Assert.Equal(expected: before.Keys.Order(comparer: StringComparer.Ordinal), actual: after.Keys.Order(comparer: StringComparer.Ordinal));
        foreach (var pair in before) { Assert.Equal(expected: pair.Value, actual: after[pair.Key]); }
        var upstream = Entry(branch: "landed", report: report).GetProperty(propertyName: "upstream");

        Assert.Equal(expected: "origin/landed", actual: upstream.GetProperty(propertyName: "name").GetString());
        Assert.Equal(expected: string.Empty, actual: upstream.GetProperty(propertyName: "track").GetString());
    }
}
/// <summary>The report protects locked worktrees, the main worktree and the integration branch, and its local counterpart over remote trackers.</summary>
public sealed class WorktreeLandingProtectionLawTests : WorktreeLandingLaws {
    [Fact]
    public async Task LocksMainWorktreeAndIntegrationBranchAreProtectedAndNamesSortOrdinally() {
        using var checkout = Checkout();

        _ = checkout.Git("branch", "zeta");
        _ = checkout.Git("branch", "Alpha");
        _ = checkout.Git("branch", "integration");
        var path = checkout.AddWorktree(name: "locked", revision: "Alpha");

        _ = checkout.Git("worktree", "lock", "--reason", "keep for review", path);
        using var report = await ReportAsync(checkout: checkout, into: "integration");

        Assert.Equal(expected: new[] { "Alpha", "integration", "main", "zeta" }, actual: report.Entries.Select(selector: static entry => entry.GetProperty(propertyName: "branch").GetString()));
        var locked = Entry(branch: "Alpha", report: report);

        Landed(entry: locked, landed: "ancestor", removable: false);
        Assert.Equal(expected: "keep for review", actual: locked.GetProperty(propertyName: "locked").GetString());
        Assert.Equal(expected: new[] { "locked" }, actual: Blockers(entry: locked));
        Assert.Equal(expected: new[] { "integration-branch" }, actual: Blockers(entry: Entry(branch: "integration", report: report)));
        Assert.Equal(expected: new[] { "main-worktree", "main-worktree-branch" }, actual: Blockers(entry: Entry(branch: "main", report: report)));
        Landed(entry: Entry(branch: "zeta", report: report), landed: "ancestor", removable: true);
    }
    [Fact]
    public async Task ARemoteTrackingIntegrationBranchProtectsItsLocalCounterpartNotItsTrackers() {
        using var checkout = Checkout();

        _ = checkout.Git("checkout", "-b", "lane");
        _ = CommitChange(checkout: checkout, name: "lane.txt", text: "lane\n");
        _ = checkout.Git("checkout", "main");
        _ = checkout.Git("merge", "--squash", "lane");
        _ = checkout.Commit(message: "land the lane");
        _ = checkout.Git("remote", "add", "origin", "https://example.invalid/no-contact.git");
        _ = checkout.Git("update-ref", "refs/remotes/origin/integration", "main");
        _ = checkout.Git("branch", "--track", "integration", "origin/integration");
        // A lane that tracks the integration branch is not the integration branch.
        _ = checkout.Git("branch", "--set-upstream-to=origin/integration", "lane");
        using var report = await ReportAsync(checkout: checkout, into: "origin/integration");

        Landed(entry: Entry(branch: "lane", report: report), landed: "patch-equivalent", removable: true);
        Assert.Empty(collection: Blockers(entry: Entry(branch: "lane", report: report)));
        Assert.Equal(expected: new[] { "integration-branch" }, actual: Blockers(entry: Entry(branch: "integration", report: report)));
    }
    [Fact]
    public async Task ALocalBranchWinsOverARemoteTrackingBranchWithTheSameName() {
        using var checkout = Checkout();

        _ = checkout.Git("remote", "add", "origin", "https://example.invalid/no-contact.git");
        _ = checkout.Git("update-ref", "refs/remotes/origin/integration", "main");
        _ = checkout.Git("branch", "integration");
        _ = checkout.Git("checkout", "-b", "origin/integration");
        var local = CommitChange(checkout: checkout, name: "local.txt", text: "local\n");

        _ = checkout.Git("branch", "landed-locally", local);
        _ = checkout.Git("checkout", "main");
        using var report = await ReportAsync(checkout: checkout, into: "origin/integration");

        Assert.Equal(expected: new[] { "integration-branch" }, actual: Blockers(entry: Entry(branch: "origin/integration", report: report)));
        Landed(entry: Entry(branch: "integration", report: report), landed: "ancestor", removable: true);
        Landed(entry: Entry(branch: "landed-locally", report: report), landed: "ancestor", removable: true);
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public async Task AnUnknownRemoteCounterpartBlocksEveryRemoval(bool ambiguous) {
        using var checkout = Checkout();

        _ = checkout.Git("remote", "add", "origin", "https://example.invalid/no-contact.git");
        _ = checkout.Git("update-ref", "refs/remotes/origin/integration", "main");
        _ = checkout.Git("branch", "integration");
        _ = checkout.Git("branch", "lane");
        if (ambiguous) {
            _ = checkout.Git("config", "--add", "remote.origin.fetch", "+refs/heads/other:refs/remotes/origin/integration");
        } else {
            _ = checkout.Git("config", "--unset-all", "remote.origin.fetch");
        }
        var result = await RunAsync(checkout: checkout, into: "origin/integration");

        Assert.Equal(actual: result.ExitCode, expected: 0);
        Assert.Empty(collection: result.Error);
        using var report = new Landing(output: result.Output);

        Assert.Contains(expectedSubstring: "fetch mappings", actualString: Assert.Single(collection: report.Errors));
        Assert.All(collection: report.Entries, action: entry => {
            Assert.False(condition: entry.GetProperty(propertyName: "removable").GetBoolean());
            Assert.Contains(expected: "unreadable", collection: Blockers(entry: entry));
        });
    }
}
/// <summary>The report reads remote counterparts through the fetch mapping and refuses a partial clone only where Git cannot forbid a lazy fetch.</summary>
public sealed class WorktreeLandingRemoteLawTests : WorktreeLandingLaws {
    // A report never lazily fetches: git that can forbid it is told to, and git that cannot reads only a repository
    // with no promisor remote to fetch from.
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [Theory]
    public void OnlyAPartialCloneUnderAGitThatCannotForbidLazyFetchIsRefused(bool gitAcceptsNoLazyFetch, bool partialClone, bool refused) =>
        Assert.Equal(expected: refused, actual: (CliGit.LazyFetchRefusal(gitAcceptsNoLazyFetch: gitAcceptsNoLazyFetch, partialClone: partialClone) is not null));
    [InlineData("extensions.partialClone", "origin")]
    [InlineData("remote.origin.promisor", "true")]
    [Theory]
    public async Task APartialCloneIsReportedOnlyWhereThisGitCanForbidLazyFetch(string key, string value) {
        using var checkout = Checkout();

        _ = checkout.Git("config", key, value);
        var result = await RunAsync(checkout: checkout, into: "main");

        if (CliGit.GitAcceptsNoLazyFetch) {
            Assert.True(condition: (result.ExitCode == 0), userMessage: result.Error);
        } else {
            Assert.Equal(actual: result.ExitCode, expected: 2);
            Assert.Empty(collection: result.Output);
            Assert.Contains(actualString: result.Error, expectedSubstring: "the repository is a partial clone");
        }
    }
    [InlineData("+refs/heads/*:refs/remotes/team/origin/*", "integration", false)]
    [InlineData("+refs/heads/integration:refs/remotes/team/origin/renamed", "renamed", false)]
    [InlineData("+refs/heads/*:refs/remotes/team/origin/*", "integration", true)]
    [Theory]
    public async Task RemoteCounterpartUsesTheFetchMapping(string fetch, string remoteBranch, bool symbolic) {
        using var checkout = Checkout();

        _ = checkout.Git("remote", "add", "team/origin", "https://example.invalid/no-contact.git");
        _ = checkout.Git("config", "remote.team/origin.fetch", fetch);
        _ = checkout.Git("update-ref", $"refs/remotes/team/origin/{remoteBranch}", "main");
        _ = checkout.Git("branch", "integration");
        _ = checkout.Git("branch", $"origin/{remoteBranch}");
        if (symbolic) { _ = checkout.Git("symbolic-ref", "refs/remotes/team/origin/HEAD", $"refs/remotes/team/origin/{remoteBranch}"); }
        using var report = await ReportAsync(checkout: checkout, into: $"team/origin/{(symbolic ? "HEAD" : remoteBranch)}");

        Landed(entry: Entry(branch: "integration", report: report), landed: "ancestor", removable: false);
        Assert.Equal(expected: new[] { "integration-branch" }, actual: Blockers(entry: Entry(branch: "integration", report: report)));
        Landed(entry: Entry(branch: $"origin/{remoteBranch}", report: report), landed: "ancestor", removable: true);
    }
}
