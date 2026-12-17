using System.Diagnostics;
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
        using (var held = sources.OpenLeaseSpeaker()) {
            Assert.Equal(new string(c: 'b', count: 32), File.ReadAllText(path: held!.Path));
        }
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

    // Law: build/cli.inputs names the CLI's project closure and the files git lists at the root, so every checkout of the
    // same sources generates the same text: a linked worktree's .git file and ignored leftovers never enter it, and an
    // edit outside the closure leaves the key alone.
    [Fact]
    public async Task TheInputsAreTheClosureAndEveryCheckoutGeneratesTheSameText() {
        using var tree = new GitScratchCheckout();

        tree.Write(".gitignore", "bin/\nobj/\njunk.txt\n");
        tree.Write("global.json", "{}\n");
        tree.Write("README.md", "readme\n");
        tree.Write("src/Puck.Cli/Puck.Cli.csproj", "<Project><ItemGroup><ProjectReference Include=\"../Puck.Lib/Puck.Lib.csproj\" /></ItemGroup></Project>\n");
        tree.Write("src/Puck.Lib/Puck.Lib.csproj", "<Project />\n");
        tree.Write("src/Puck.World/Puck.World.csproj", "<Project />\n");
        tree.Write("src/Puck.World/World.cs", "world\n");
        _ = tree.Commit(message: "graph");
        tree.Write("junk.txt", "ignored\n");
        var text = CliInputs.Text(repositoryRoot: tree.Root);

        Assert.Equal($"{CliSources.Protocol}\n.gitignore\nglobal.json\nsrc/Puck.Cli\nsrc/Puck.Lib\n", text);
        Assert.Equal(text, CliInputs.Text(repositoryRoot: tree.AddWorktree(name: "peer", revision: "HEAD", detached: true)));
        tree.Write(CliSources.Inputs, text);
        Assert.Null(CliInputs.Drift(repositoryRoot: tree.Root));
        var before = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);

        tree.Write("src/Puck.World/World.cs", "edited\n");
        Assert.Equal(before.Key, (await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token)).Key);
        tree.Write("src/Puck.Lib/Lib.cs", "edited\n");
        Assert.NotEqual(before.Key, (await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token)).Key);
        tree.Write("src/Puck.Cli/Puck.Cli.csproj", "<Project><ItemGroup><ProjectReference Include=\"../Puck.World/Puck.World.csproj\" /></ItemGroup></Project>\n");
        Assert.Contains("puck generate cli-inputs", CliInputs.Drift(repositoryRoot: tree.Root), StringComparison.Ordinal);
    }
}
