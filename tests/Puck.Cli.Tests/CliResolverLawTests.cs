using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Puck.Abstractions;
using Xunit;

namespace Puck.Cli.Tests;

public sealed class CliResolverLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void OnlyExplicitRepairsCanRunBeforeAFullBuild() {
        Assert.True(CliBootstrap.SchemaRequested(["generate", "schema", "--bootstrap"]));
        Assert.True(CliBootstrap.SchemaRequested(["generate", "schema", "--check", "--bootstrap"]));
        Assert.True(CliBootstrap.SchemaRequested(["generate", "schema", "--bootstrap", "--check"]));
        Assert.False(CliBootstrap.SchemaRequested(["generate", "schema"]));
        Assert.False(CliBootstrap.SchemaRequested(["generate", "--check"]));
        Assert.False(CliBootstrap.SchemaRequested(["lease", "build", "--", "puck", "generate", "schema", "--bootstrap"]));
        Assert.True(CliBootstrap.LocksRequested(["locks"]));
        Assert.True(CliBootstrap.LocksRequested(["locks", "--check"]));
        Assert.True(CliBootstrap.LocksRequested(["locks", "--update"]));
        Assert.False(CliBootstrap.LocksRequested(["locks", "--help"]));
        Assert.False(CliBootstrap.LocksRequested(["gate"]));
    }

    private static GitScratchCheckout Tree() {
        var tree = new GitScratchCheckout();

        tree.Write("Puck.slnx", "<Solution />\n");
        tree.Write(CliSources.Inputs, $"{CliSources.Protocol}\nbuild\nsrc\n");
        tree.Write("src/one.cs", "one\n");
        tree.Write(".gitignore", "bin/\n");
        _ = tree.Commit(message: "inputs");
        return tree;
    }

    [Fact]
    public async Task TheSameBytesHaveOneKeyAcrossWorktreesAndStaging() {
        using var tree = Tree();
        var peer = tree.AddWorktree(name: "other lane", revision: "HEAD", detached: true);
        var original = await CliSources.ReadAsync(checkout: peer, cancellationToken: Token);

        tree.Write("src/bin/out.dll", "output");
        tree.Write("src/guide.md", "docs");
        tree.Write("worlds/example.puck", "document");
        _ = tree.Commit(message: "different commit");
        var same = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);

        Assert.Equal(original.Key, same.Key);
        Assert.Equal(original.Store.Root, same.Store.Root);

        tree.Write("src/one.cs", "two\n");
        tree.Write("src/new name.cs", "new\n");
        var changed = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);

        Assert.NotEqual(original.Key, changed.Key);
        _ = tree.Git("add", "--all");
        Assert.Equal(changed, await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token));
        tree.Write("src/one.cs", "six\n");
        Assert.NotEqual(changed, await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token));
        tree.Write("src/one.cs", "two\n");
        _ = tree.Commit(message: "same bytes");
        Assert.Equal(changed, await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token));
        File.Delete(path: Path.Combine(path1: tree.Root, path2: "src/one.cs"));
        Assert.NotEqual(changed, await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token));
    }

    [Fact]
    public async Task AReadOnlyHitPinsThePublishedBuildWithoutWritingOrTakingTheBuildLease() {
        using var tree = Tree();
        var sources = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);
        var store = sources.Store;
        var clock = Stopwatch.StartNew();
        var budget = TimeSpan.FromMinutes(minutes: 1);

        using (var claim = store.AcquireBuild(sources.Key, clock, budget, out _, cancellationToken: Token)!) {
            var staging = store.CreateStaging(claim: claim);

            File.WriteAllText(path: Path.Combine(path1: staging, path2: CliSources.Entry), contents: "published");
            using var published = store.Publish(claim, staging, CliSources.Entry, clock, budget, cancellationToken: Token);

            Assert.NotNull(published);
        }
        var used = Path.Combine(path1: store.Root, path2: $"{sources.Key}.used");
        var before = File.GetLastWriteTimeUtc(path: used);
        using var held = await CliResolver.ResolveAsync(checkout: tree.Root, cancellationToken: Token);

        Assert.Equal("published", File.ReadAllText(path: held.Path));
        Assert.Equal(before, File.GetLastWriteTimeUtc(path: used));
        Assert.False(Directory.Exists(path: Path.Combine(path1: tree.Root, path2: ".claude/leases")));
        Assert.Null(Puck.Abstractions.FileLock.TryAcquire(path: held.Lease.Name));
    }

    [Fact]
    public async Task AMissingBuildNamesTheRecoveryCommandAndANewerProtocolRefusesBeforeBuilding() {
        using var tree = Tree();
        var sources = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);

        File.WriteAllText(path: sources.Store.Root, contents: "store cannot be created");
        var miss = await Assert.ThrowsAsync<IOException>(() => CliResolver.ResolveAsync(checkout: tree.Root, cancellationToken: Token));

        Assert.Contains("puck --version", miss.Message, StringComparison.Ordinal);
        Assert.Contains(tree.Root, miss.Message, StringComparison.Ordinal);
        tree.Write(CliSources.Inputs, $"{CliSources.Protocol + 1}\nsrc\n");
        var old = await Assert.ThrowsAsync<InvalidOperationException>(() => CliResolver.ResolveAsync(checkout: tree.Root, cancellationToken: Token));

        Assert.Contains($"launcher protocol {CliSources.Protocol + 1}", old.Message, StringComparison.Ordinal);
    }

    private static string Publish(BuildArtifactStore store, string key) {
        var clock = Stopwatch.StartNew();
        var budget = TimeSpan.FromMinutes(minutes: 1);

        using var claim = store.AcquireBuild(key, clock, budget, out _, cancellationToken: Token)!;
        var staging = store.CreateStaging(claim: claim);

        File.WriteAllText(path: Path.Combine(path1: staging, path2: CliSources.Entry), contents: key);
        using var published = store.Publish(claim, staging, CliSources.Entry, clock, budget, cancellationToken: Token)!;

        return Path.GetDirectoryName(path: published.Path)!;
    }

    // Law: a miss builds with the published build the lease root's protocol record names, only when this checkout's store
    // publishes it; otherwise with the helper installed beside the launcher, which its pointer names.
    [Fact]
    public async Task AMissBuildsWithTheRecordedLeaseSpeakerFromThisStoreOrTheInstalledHelper() {
        using var tree = Tree();
        var sources = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);
        var speaker = Publish(store: sources.Store, key: new string(c: 'b', count: 32));
        var record = Path.Combine(path1: sources.LeaseRoot, path2: "protocol");

        Assert.Equal(Path.GetFullPath(path: Path.Combine(path1: tree.Root, path2: ".claude/leases")), Path.GetFullPath(path: sources.LeaseRoot));
        Assert.Null(sources.OpenLeaseSpeaker());
        Directory.CreateDirectory(path: sources.LeaseRoot);
        File.WriteAllText(record, $"9\nabc123\n{tree.Root}\n");
        Assert.Null(sources.OpenLeaseSpeaker());
        File.WriteAllText(record, $"9\nabc123\n{tree.Root}\n{speaker}\n");
        Assert.Null((sources with { RequiredProtocol = 2 }).OpenLeaseSpeaker());
        using (var legacy = (sources with { RequiredProtocol = 1 }).OpenLeaseSpeaker()) {
            Assert.NotNull(legacy);
        }
        File.WriteAllText(record, $"9\nabc123\n{tree.Root}\n{speaker}\n{CliSources.Protocol}\n");
        using (var held = sources.OpenLeaseSpeaker()) {
            Assert.Equal(new string(c: 'b', count: 32), File.ReadAllText(path: held!.Path));
        }
        File.WriteAllText(record, $"9\nabc123\n{tree.Root}\n{speaker}-wrong\n{CliSources.Protocol}\n");
        Assert.Null(sources.OpenLeaseSpeaker());
        var launcher = Path.Combine(path1: tree.Root, path2: "launcher");
        var helper = Publish(store: new BuildArtifactStore(root: Path.Combine(path1: launcher, path2: CliSources.StoreName)), key: new string(c: 'c', count: 32));

        File.WriteAllText(record, $"9\nabc123\n{tree.Root}\n{helper}\n");
        Assert.Null(sources.OpenLeaseSpeaker());
        Assert.Null(CliSources.OpenHelper(directory: launcher));
        File.WriteAllText(Path.Combine(path1: launcher, path2: CliSources.HelperPointer), new string(c: 'c', count: 32));
        using (var held = CliSources.OpenHelper(directory: launcher)) {
            Assert.Equal(new string(c: 'c', count: 32), File.ReadAllText(path: held!.Path));
        }
        File.WriteAllText(Path.Combine(path1: launcher, path2: CliSources.HelperPointer), "../escape");
        Assert.Null(CliSources.OpenHelper(directory: launcher));
    }

    [Fact]
    public async Task LiveProjectAndImportChangesMoveTheClosureWithoutRegeneratingAnything() {
        using var tree = new GitScratchCheckout();

        tree.Write(CliSources.Inputs, $"{CliSources.Protocol}\nbuild\n");
        tree.Write(".gitignore", "bin/\nobj/\njunk.txt\n");
        tree.Write("global.json", "{}\n");
        tree.Write(CliSources.Project, """<Project><ItemGroup><ProjectReference Include="../Puck.Lib/Puck.Lib.csproj" /></ItemGroup></Project>""");
        tree.Write("src/Puck.Lib/Puck.Lib.csproj", """<Project><Import Project="../../config/lib.props" /></Project>""");
        tree.Write("config/lib.props", "<Project />");
        tree.Write("src/Other/Other.csproj", "<Project />");
        tree.Write("src/Other/Other.cs", "original");
        _ = tree.Commit(message: "graph");
        var peer = tree.AddWorktree(name: "peer", revision: "HEAD", detached: true);

        async Task<string> Key() => (await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token)).Key;

        var original = await Key();

        tree.Write("junk.txt", "ignored");
        tree.Write("src/Other/Other.cs", "outside");
        Assert.Equal(original, await Key());
        Assert.Equal(original, (await CliSources.ReadAsync(checkout: peer, cancellationToken: Token)).Key);

        tree.Write("config/lib.props", """<Project><ItemGroup><ProjectReference Include="../Other/Other.csproj" /></ItemGroup></Project>""");
        var expanded = await Key();

        Assert.NotEqual(original, expanded);
        tree.Write("src/Other/Other.cs", "now inside");
        Assert.NotEqual(expanded, await Key());
        _ = tree.Git("add", "--all");
        var staged = await Key();

        tree.Write("src/Other/Extra.cs", "untracked");
        Assert.NotEqual(staged, await Key());
        tree.Write(CliSources.Project, "<Project />");
        var narrowed = await Key();

        tree.Write("src/Other/Other.cs", "outside again");
        Assert.Equal(narrowed, await Key());
        tree.Write("Directory.Build.props", "<Project />");
        Assert.NotEqual(narrowed, await Key());
    }

    [Fact]
    public async Task ANewLauncherStillHitsThePublicationOfAnEarlierCheckout() {
        using var tree = Tree();

        tree.Write(CliSources.Inputs, "1\nbuild\nsrc\n");
        var expected = ReferenceKey(checkout: tree.Root, roots: ["build", "src"], protocol: 1);
        var sources = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);

        _ = Publish(store: sources.Store, key: expected);
        using var build = await CliResolver.ResolveAsync(sources: sources, cancellationToken: Token);

        Assert.Equal(expected, build.Key);
        Assert.True(build.Reused);
    }

    // Reference implementation matching the original two-git-query key computation so the direct index reader,
    // pathspec-less status partition, and in-process blob hasher are proved bit-for-bit identical across index versions.
    private static string ReferenceKey(string checkout, string[] roots, int protocol = CliSources.Protocol) {
        Assert.True(SourceTreeStamp.TryGit(checkout: checkout, arguments: ["--literal-pathspecs", "ls-files", "--stage", "-z", "--", .. roots], stdout: out var stage, reason: out var stageReason), stageReason);
        Assert.True(SourceTreeStamp.TryGit(checkout: checkout, arguments: ["--literal-pathspecs", "status", "--porcelain=v1", "-z", "--no-renames", "--untracked-files=all", "--", .. roots], stdout: out var status, reason: out var statusReason), statusReason);
        var files = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        foreach (var entry in stage.Split(separator: '\0', options: StringSplitOptions.RemoveEmptyEntries)) {
            var tab = entry.IndexOf(value: '\t');

            files.Add(key: entry[(tab + 1)..], value: entry[7..(tab - 2)]);
        }
        var unstaged = string.Join(separator: '\0', values: status.Split(separator: '\0').Where(predicate: static line =>
            (line.Length > 3) && (line[1] != ' ') && SourceTreeStamp.IsBuildInput(path: line[3..])));

        foreach (var change in SourceTreeStamp.ReadChanges(checkout: checkout, status: unstaged)) {
            if (change.Content == "absent") { files.Remove(key: change.Path); }
            else { files[change.Path] = change.Content; }
        }
        var listing = new StringBuilder();

        _ = listing.Append(value: $"puck.cli.{protocol} {RuntimeInformation.RuntimeIdentifier} CI={Environment.GetEnvironmentVariable(variable: "CI")}").Append(value: '\0');
        foreach (var path in files.Keys.Order(comparer: StringComparer.Ordinal)) {
            if (!SourceTreeStamp.IsBuildInput(path: path)) { continue; }
            _ = listing.Append(value: path).Append(value: '\0').Append(value: files[path]).Append(value: '\0');
        }
        return Convert.ToHexStringLower(bytes: SHA256.HashData(source: Encoding.UTF8.GetBytes(s: listing.ToString())).AsSpan(start: 0, length: 16));
    }

    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [Theory]
    public async Task DirectIndexReaderAndInProcessHasherMatchGitAcrossIndexVersions(int indexVersion) {
        using var tree = new GitScratchCheckout();
        string[] roots = ["Puck.slnx", "build", "src/Puck.Cli", "src/Puck.Platform.Windows/WindowsCaptureProjection.targets"];

        tree.Write("Puck.slnx", "<Solution />\n");
        tree.Write(CliSources.Inputs, $"{CliSources.Protocol}\n{string.Join(separator: '\n', value: roots)}\n");
        tree.Write("build/props.cs", "props\n");
        tree.Write("src/Puck.Cli/Program.cs", "main\n");
        tree.Write("src/Puck.Cli/Deleted.cs", "gone\n");
        tree.Write("src/Puck.Cli/StagedModified.cs", "base\n");
        tree.Write("src/Puck.Platform.Windows/WindowsCaptureProjection.targets", "<Project />\n");
        tree.Write("src/Puck.Platform.Windows/Ignored.cs", "outside\n");
        tree.Write("src/Puck.World/World.cs", "world\n");
        _ = tree.Commit(message: "base");
        _ = tree.Git("update-index", "--index-version", indexVersion.ToString(provider: System.Globalization.CultureInfo.InvariantCulture));
        if (indexVersion == 3) {
            tree.Write("src/Puck.Cli/Intent.cs", "intent\n");
            _ = tree.Git("add", "--intent-to-add", "src/Puck.Cli/Intent.cs");
        }
        Assert.Equal(ReferenceKey(checkout: tree.Root, roots: roots), (await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token)).Key);

        // Staged add + staged/unstaged modify + unstaged delete + nested untracked dir with .gitignore + edits outside roots.
        tree.Write("src/Puck.Cli/StagedOnly.cs", "staged\n");
        tree.Write("src/Puck.Cli/StagedModified.cs", "staged-v1\n");
        _ = tree.Git("add", "src/Puck.Cli/StagedOnly.cs", "src/Puck.Cli/StagedModified.cs");
        tree.Write("src/Puck.Cli/StagedModified.cs", "worktree-v2\n");
        tree.Write("src/Puck.Cli/Program.cs", "edited\n");
        File.Delete(path: Path.Combine(path1: tree.Root, path2: "src/Puck.Cli/Deleted.cs"));
        tree.Write("src/Puck.Cli/nested/.gitignore", "*.tmp\n");
        tree.Write("src/Puck.Cli/nested/Keep.cs", "keep\n");
        tree.Write("src/Puck.Cli/nested/skip.tmp", "ignored\n");
        tree.Write("src/Puck.Cli/nested/Notes.md", "markdown\n");
        tree.Write("src/Puck.Platform.Windows/UntrackedSibling.cs", "sibling\n");
        tree.Write("src/Puck.World/newdir/IgnoredWorld.cs", "world-edit\n");
        Assert.Equal(ReferenceKey(checkout: tree.Root, roots: roots), (await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token)).Key);
    }

    [Fact]
    public async Task DirectIndexReaderThrowsOnUnmergedInputInsideRoots() {
        using var tree = Tree();
        var branch = tree.Git("rev-parse", "--abbrev-ref", "HEAD").Trim();

        tree.Write("src/conflict.cs", "left\n");
        _ = tree.Commit(message: "left");
        _ = tree.Git("checkout", "-b", "other", "HEAD~1");
        tree.Write("src/conflict.cs", "right\n");
        _ = tree.Commit(message: "right");
        _ = tree.Git("checkout", branch);
        Assert.NotEqual(0, CliGit.Run(repository: tree.Root, "-c", "user.name=law", "-c", "user.email=law@example.invalid", "merge", "other").ExitCode);
        var error = await Assert.ThrowsAsync<IOException>(() => CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token));

        Assert.Contains("Unmerged CLI input", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelperRefusalAndResolveCliRefuseNewerLeaseProtocolWithAdvice() {
        using var tree = Tree();
        var leases = Directory.CreateDirectory(path: Path.Combine(path1: tree.Root, path2: ".claude/leases")).FullName;
        var higher = CliLease.Protocol + 1;

        File.WriteAllText(Path.Combine(path1: leases, path2: "protocol"), $"{higher}\nabc123deadbeef\nD:/newer/worktree\n");
        var advice = CliResolver.HelperRefusal(error: new LeaseProtocolException(root: leases, recorded: higher, spoken: CliLease.Protocol));

        Assert.Contains($"lease protocol {CliLease.Protocol}", advice, StringComparison.Ordinal);
        Assert.Contains($"records {higher}", advice, StringComparison.Ordinal);
        Assert.Contains("abc123deadbeef", advice, StringComparison.Ordinal);
        Assert.Contains("D:/newer/worktree", advice, StringComparison.Ordinal);
        Assert.Contains("setup --launcher", advice, StringComparison.Ordinal);

        var run = await ChildProcess.RunAsync(
            arguments: [CliPaths.Tool, "--resolve-cli", "--version"],
            cancellationToken: Token,
            fileName: "dotnet",
            input: string.Empty,
            workingDirectory: tree.Root);

        Assert.Equal(CliExit.Refused, run.ExitCode);
        Assert.Contains($"lease protocol {CliLease.Protocol}", run.Stderr, StringComparison.Ordinal);
        Assert.Contains($"records {higher}", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("abc123deadbeef", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("D:/newer/worktree", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("setup --launcher", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task McpFrontActivationCachesBrokenKeyAndRecoversWhenPublishedOrChanged() {
        using var tree = Tree();
        var sources = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);
        var resolves = 0;
        var transient = false;
        using var activation = new Mcp.McpCommand.FrontActivation(checkout: tree.Root, resolve: (current, cancellationToken) => {
            resolves++;
            if (transient) { throw new CliBuildFailedException(key: null, message: "inputs changed"); }
            if (current.Key == sources.Key) { throw new CliBuildFailedException(key: current.Key, message: "compile error"); }
            _ = Publish(store: current.Store, key: current.Key);

            return Task.FromResult(result: current.Store.OpenPublished(artifactName: CliSources.Entry, key: current.Key)!);
        });

        // A transient failure (key == null) is never cached.
        transient = true;
        await Assert.ThrowsAsync<CliBuildFailedException>(() => activation.ActivateAsync(cancellationToken: Token));
        await Assert.ThrowsAsync<CliBuildFailedException>(() => activation.ActivateAsync(cancellationToken: Token));
        Assert.Equal(2, resolves);

        // A build failure for a specific key is remembered without re-running the failing build.
        transient = false;
        var failed = await Assert.ThrowsAsync<CliBuildFailedException>(() => activation.ActivateAsync(cancellationToken: Token));

        Assert.Equal(sources.Key, failed.Key);
        await Assert.ThrowsAsync<CliBuildFailedException>(() => activation.ActivateAsync(cancellationToken: Token));
        Assert.Equal(3, resolves);

        // Once another session publishes that key, activation picks it up at once without calling resolve.
        _ = Publish(store: sources.Store, key: sources.Key);
        var published = await activation.ActivateAsync(cancellationToken: Token);

        Assert.Equal(sources.Key, File.ReadAllText(path: published));
        Assert.Equal(3, resolves);

        // Changing inputs clears the failure and resolves the new key.
        tree.Write("src/one.cs", "changed\n");
        var nextSources = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);
        var nextPath = await activation.ActivateAsync(cancellationToken: Token);

        Assert.Equal(nextSources.Key, File.ReadAllText(path: nextPath));
        Assert.Equal(4, resolves);
    }
}
