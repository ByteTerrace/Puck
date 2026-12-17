using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Puck.Abstractions;
using Puck.Cli.Locks;
using Xunit;

namespace Puck.Cli.Tests;

public sealed class CliResolverLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(CliSources.Project)]
    [InlineData(CliSources.EngineProject)]
    public void EachShippedImageUsesOneRoslynVersion(string image) {
        var root = RepositoryPaths.RequireRoot();
        var closure = ProjectClosure.Walk(repositoryRoot: root, start: image);
        var resolved = new List<(string Project, string Package, string Version)>();

        foreach (var project in closure.Projects) {
            // The SDK loads this compiler extension outside the image's runtime.
            if (Path.GetFileNameWithoutExtension(path: project) == "Puck.Analyzers") { continue; }
            var lockPath = Path.Combine(root, Path.GetDirectoryName(path: project)!, LockFiles.FileName);

            foreach (var (id, _, version) in LockPins.Resolved(text: File.ReadAllText(path: lockPath))) {
                if (id.StartsWith(value: "Microsoft.CodeAnalysis.", comparisonType: StringComparison.Ordinal) && (id != "Microsoft.CodeAnalysis.Analyzers")) {
                    resolved.Add(item: (project, id, version));
                }
            }
        }

        Assert.NotEmpty(resolved);
        var versions = resolved.Select(selector: static entry => entry.Version).Distinct(comparer: StringComparer.Ordinal);

        Assert.True(condition: (versions.Count() == 1), userMessage: $"{image} resolves mixed Roslyn versions:\n{string.Join(separator: '\n', values: resolved.Select(selector: static entry => $"{entry.Project}: {entry.Package} {entry.Version}"))}");
    }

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

    private static string Publish(BuildArtifactStore store, string key, string entry = CliSources.Entry) {
        var clock = Stopwatch.StartNew();
        var budget = TimeSpan.FromMinutes(minutes: 1);

        using var claim = store.AcquireBuild(key, clock, budget, out _, cancellationToken: Token)!;
        var staging = store.CreateStaging(claim: claim);

        File.WriteAllText(path: Path.Combine(path1: staging, path2: entry), contents: key);
        using var published = store.Publish(claim, staging, entry, clock, budget, cancellationToken: Token)!;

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
        Assert.Null((sources with { RequiredProtocol = 1 }).OpenLeaseSpeaker());
        File.WriteAllText(record, $"9\nabc123\n{tree.Root}\n{speaker}\n{CliSources.Protocol}\n");
        // The pre-fallback helper is live and speaks both protocols. It still cannot handle this miss.
        Assert.Null(sources.OpenLeaseSpeaker());
        File.WriteAllText(record, $"9\nabc123\n{tree.Root}\n{speaker}\n{CliSources.Protocol}\n{CliSources.ResolverCapability}\n{CliSources.Entry}\n");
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
    public async Task RendererEditsMoveOnlyTheEngineEvenBeforeTheWorktreeHasALastBuild() {
        var root = RepositoryPaths.RequireRoot();
        var tools = ProjectClosure.Walk(repositoryRoot: root, start: CliSources.Project);
        var engine = ProjectClosure.Walk(repositoryRoot: root, start: CliSources.EngineProject);

        // The launcher's key covers every project a build reads, the analyzer and build-only references included, while the
        // architecture gate sees assemblies. Both hold to the ledger's one list, so a project joins the tools by a decision.
        var allowed = Puck.Cli.Architecture.ArchitectureModel.Load(repositoryRoot: root).Profiles["Puck.Cli.Tools"].Allow;

        Assert.Equal(
            actual: tools.Projects.Select(selector: static project => Path.GetFileNameWithoutExtension(path: project)).Order(comparer: StringComparer.Ordinal),
            expected: allowed.Concat(second: ["Puck.Analyzers", "Puck.Cli.Tools"]).Order(comparer: StringComparer.Ordinal)
        );
        foreach (var name in new[] { "Puck.SdfVm", "Puck.SdfVm.Model", "Puck.SignedDistance", "Puck.Shaders", "Puck.Launcher", "Puck.World.Server", "Puck.Cli.Runs", "Puck.Cli.Worlds" }) {
            Assert.DoesNotContain($"src/{name}/{name}.csproj", tools.Projects);
            Assert.Contains($"src/{name}/{name}.csproj", engine.Projects);
        }

        using var tree = new GitScratchCheckout();

        tree.Write(CliSources.Inputs, $"{CliSources.Protocol}\nbuild\n");
        tree.Write(CliSources.Project, "<Project />");
        tree.Write(CliSources.EngineProject, """<Project><ItemGroup><ProjectReference Include="../Puck.SdfVm/Puck.SdfVm.csproj" /></ItemGroup></Project>""");
        tree.Write("src/Puck.SdfVm/Puck.SdfVm.csproj", "<Project />");
        _ = tree.Commit(message: "clean");
        var before = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);
        var full = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token, engine: true);

        _ = Publish(store: before.Store, key: before.Key);
        tree.Write("src/Puck.SdfVm/Broken.cs", "#error renderer broken");
        Assert.NotEqual(full.Key, (await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token, engine: true)).Key);
        using var hit = await CliResolver.ResolveAsync(checkout: tree.Root, cancellationToken: Token);

        Assert.Equal(before.Key, hit.Key);
        Assert.False(Directory.Exists(path: before.LeaseRoot));
    }

    // Law: an engine build rewrites the declarations its model owns, so they never move the engine's key: a build that
    // regenerated one is published, not discarded as changed sources. A model edit and any other shader still move it.
    [Fact]
    public async Task ADeclarationTheEngineBuildRegeneratesNeverMovesItsKey() {
        using var tree = Tree();
        const string Listed = "src/Puck.SdfVm/Assets/Shaders/Sdf/isa/sdf-isa.hlsli";
        const string Added = "src/Puck.SdfVm/Assets/Shaders/Sdf/isa/sdf-next.hlsli";
        async Task<string> Key() => (await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token, engine: true)).Key;

        tree.Write(ProjectClosure.DeclarationList, $"{ProjectClosure.DeclarationList}\n{Listed}\n");
        tree.Write(Listed, "old\n");
        tree.Write("src/Puck.SdfVm/Assets/Shaders/hand.hlsli", "hand\n");
        _ = tree.Commit(message: "declarations");
        var key = await Key();

        // One build: an owned file's text, a file the model has just gained, and the list that names it.
        tree.Write(Listed, "regenerated\n");
        tree.Write(Added, "new\n");
        tree.Write("src/Puck.Overlays/Assets/Shaders/overlay.interface.hlsli", "new\n");
        tree.Write(ProjectClosure.DeclarationList, $"{ProjectClosure.DeclarationList}\n{Listed}\n{Added}\n");
        Assert.Equal(key, await Key());
        tree.Write("src/Puck.SdfVm/Assets/Shaders/hand.hlsli", "edited\n");
        Assert.NotEqual(key, await Key());
    }

    [Fact]
    public async Task ANewLauncherStillHitsThePublicationOfAnEarlierCheckout() {
        using var tree = Tree();

        tree.Write(CliSources.Inputs, "1\nbuild\nsrc\n");
        var expected = ReferenceKey(checkout: tree.Root, roots: ["build", "src"], protocol: 1);
        var sources = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);

        _ = Publish(store: sources.Store, key: expected, entry: sources.Artifact);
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

    // A split index is one the direct reader leaves to git, so it proves the fallback computes the same key.
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(2, true)]
    [Theory]
    public async Task DirectIndexReaderAndInProcessHasherMatchGitAcrossIndexVersions(int indexVersion, bool split) {
        using var tree = new GitScratchCheckout();
        string[] roots = ["Puck.slnx", "build", "src/Puck.Cli", "src/Puck.Platform.Windows/WindowsCaptureProjection.targets"];

        tree.Write("Puck.slnx", "<Solution />\n");
        tree.Write(CliSources.Inputs, $"{CliSources.Protocol}\n{string.Join(separator: '\n', value: roots)}\n");
        tree.Write("build/props.cs", "props\n");
        tree.Write("src/Puck.Cli/Program.cs", "main\n");
        // Version 4 spells the next path by how much of this one it drops, more than one byte of length can say.
        tree.Write($"src/Puck.Cli/{new string(c: 'L', count: 130)}.cs", "long\n");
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
        if (split) { _ = tree.Git("update-index", "--split-index"); }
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

    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public async Task AnUnmergedInputInsideRootsIsRefusedHoweverTheIndexIsRead(bool split) {
        using var tree = Tree();
        var branch = tree.Git("rev-parse", "--abbrev-ref", "HEAD").Trim();

        tree.Write("src/conflict.cs", "left\n");
        _ = tree.Commit(message: "left");
        _ = tree.Git("checkout", "-b", "other", "HEAD~1");
        tree.Write("src/conflict.cs", "right\n");
        _ = tree.Commit(message: "right");
        _ = tree.Git("checkout", branch);
        Assert.NotEqual(0, CliGit.Run(repository: tree.Root, "-c", "user.name=law", "-c", "user.email=law@example.invalid", "merge", "other").ExitCode);
        if (split) { _ = tree.Git("update-index", "--split-index"); }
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

    // Law: a front keeps no failure of its own. A session with no build yet starts on the worktree's last build while the
    // sources do not build, one already serving keeps its worker (the failure reaches OperatorMcpFront), a failure the
    // sources did not cause never falls back, and a publication of the sources is picked up without resolving.
    [Fact]
    public async Task McpFrontStartsOnTheLastBuildWhileTheSourcesDoNotBuild() {
        using var tree = Tree();
        var good = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);

        _ = Publish(store: good.Store, key: good.Key);
        using (var first = new Mcp.McpCommand.FrontActivation(checkout: tree.Root, resolve: static (_, _) => throw new InvalidOperationException(message: "a hit never resolves"))) {
            Assert.Equal(good.Key, File.ReadAllText(path: await first.ActivateAsync(cancellationToken: Token)));
        }
        tree.Write("src/one.cs", "broken\n");
        var broken = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);
        var resolves = 0;
        var transient = true;
        using (var unrelated = new Mcp.McpCommand.FrontActivation(checkout: tree.Root, resolve: (current, _) => {
            resolves++;
            throw new CliBuildFailedException(key: transient ? null : current.Key, message: "src/one.cs(1,1): error CS1002: ; expected");
        })) {
            await Assert.ThrowsAsync<CliBuildFailedException>(() => unrelated.ActivateAsync(cancellationToken: Token));
            transient = false;
            Assert.Equal(good.Key, File.ReadAllText(path: await unrelated.ActivateAsync(cancellationToken: Token)));
            var kept = await Assert.ThrowsAsync<CliBuildFailedException>(() => unrelated.ActivateAsync(cancellationToken: Token));

            Assert.Equal(broken.Key, kept.Key);
            Assert.Equal(3, resolves);
            _ = Publish(store: broken.Store, key: broken.Key);
            Assert.Equal(broken.Key, File.ReadAllText(path: await unrelated.ActivateAsync(cancellationToken: Token)));
            Assert.Equal(3, resolves);
        }
        // The engine a language call needs falls back the same way, on the engine's own last build.
        var engine = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token, engine: true);

        _ = Publish(store: engine.Store, key: engine.Key, entry: engine.Artifact);
        using (var current = await Mcp.McpCommand.SelectEngineAsync(checkout: tree.Root, cancellationToken: Token)) { Assert.Equal(engine.Key, current.Key); }
        tree.Write("src/one.cs", "broken again\n");
        engine = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token, engine: true);
        using (var claim = engine.Store.AcquireBuild(engine.Key, Stopwatch.StartNew(), TimeSpan.FromMinutes(minutes: 1), out _, cancellationToken: Token)!) {
            engine.Store.RecordFailure(claim: claim, reason: "src/one.cs(1,1): error CS1002: ; expected");
        }
        using (var last = await Mcp.McpCommand.SelectEngineAsync(checkout: tree.Root, cancellationToken: Token)) { Assert.NotEqual(engine.Key, last.Key); }
        tree.Write("src/one.cs", "broken\n");
        // The activation remembered the sources it published, so they are no fallback for themselves.
        Assert.Null((await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token)).OpenLastBuild());
    }

    // Law: a build that blames the checkout's own files is recorded for its sources. A later resolve of the same sources
    // fails at once without the build lease, and a publication of the key clears the record.
    [Fact]
    public async Task ARecordedFailureFailsTheSameSourcesWithoutTheLeaseUntilTheyPublish() {
        using var tree = Tree();
        var sources = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);
        var store = sources.Store;

        using (var claim = store.AcquireBuild(sources.Key, Stopwatch.StartNew(), TimeSpan.FromMinutes(minutes: 1), out _, cancellationToken: Token)!) {
            store.RecordFailure(claim: claim, reason: "the Puck.Cli build exited 1. First errors:\n  src/one.cs(1,1): error CS1002: ; expected\nIts whole output is in obj/Puck.Cli.build.log.");
        }
        var failed = await Assert.ThrowsAsync<CliBuildFailedException>(() => CliResolver.ResolveAsync(sources: sources, cancellationToken: Token));

        Assert.True(failed.Recorded);
        Assert.Equal(sources.Key, failed.Key);
        Assert.Equal("src/one.cs(1,1): error CS1002: ; expected", failed.FirstError);
        Assert.False(Directory.Exists(path: Path.Combine(path1: tree.Root, path2: ".claude/leases")));
        _ = Publish(store: store, key: sources.Key);
        Assert.Null(store.Failure(key: sources.Key));
        using var held = await CliResolver.ResolveAsync(sources: sources, cancellationToken: Token);

        Assert.Equal(sources.Key, held.Key);
    }

    // Law: only an error MSBuild locates at a line of a file in the checkout blames the sources. The SDK's targets (a locked
    // output), an unlocated compiler error and another checkout's file are the environment, which a retry may get past.
    [Fact]
    public void OnlyErrorsLocatedInTheCheckoutBlameItsSources() {
        var root = Path.Combine(path1: Path.GetTempPath(), path2: "puck law checkout");
        var sibling = $"{root}-sibling";

        static CliProcessResult Build(string stdout) => new(ExitCode: 1, OutputLines: [], Stderr: string.Empty, Stdout: stdout, TimedOut: false);

        Assert.True(CliProjectBuild.BlamesSources(repositoryRoot: root, build: Build(stdout: $"  3>{Path.Combine(path1: root, path2: "src", path3: "One.cs")}(29,1): error CS1031: Type expected [{Path.Combine(path1: root, path2: "src", path3: "One.csproj")}]")));
        Assert.True(CliProjectBuild.BlamesSources(repositoryRoot: root, build: Build(stdout: $"{Path.Combine(path1: root, path2: "Directory.Build.props")}(4,5): error MSB4025: The project file could not be loaded.")));
        Assert.False(CliProjectBuild.BlamesSources(repositoryRoot: root, build: Build(stdout: @"C:\Program Files\dotnet\sdk\11.0.100\Microsoft.Common.CurrentVersion.targets(5034,5): error MSB3027: Could not copy. The file is locked.")));
        Assert.False(CliProjectBuild.BlamesSources(repositoryRoot: root, build: Build(stdout: "CSC : error CS2012: Cannot open 'obj/One.dll' for writing")));
        Assert.False(CliProjectBuild.BlamesSources(repositoryRoot: root, build: Build(stdout: $"{Path.Combine(path1: sibling, path2: "One.cs")}(1,1): error CS1002: ; expected")));
        Assert.False(CliProjectBuild.BlamesSources(repositoryRoot: root, build: Build(stdout: $"{Path.Combine(path1: root, path2: "One.cs")}(1,1): warning CS0168: mentions error CS1002: here")));
    }

    // Law: the helper a launcher miss runs keeps puck usable while the sources do not build: it names the first error and
    // runs the worktree's last build (here a stand-in whose start fails) rather than refusing the command.
    [Fact]
    public async Task AHelperRunsTheWorktreesLastBuildWhileItsSourcesDoNotBuild() {
        using var tree = Tree();
        var good = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);

        _ = Publish(store: good.Store, key: good.Key);
        good.RememberBuild(key: good.Key);
        tree.Write("src/one.cs", "broken\n");
        var broken = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);

        Assert.Equal(good.Key, (broken.OpenLastBuild() ?? throw new InvalidOperationException(message: "no last build")).Key);
        using (var claim = broken.Store.AcquireBuild(broken.Key, Stopwatch.StartNew(), TimeSpan.FromMinutes(minutes: 1), out _, cancellationToken: Token)!) {
            broken.Store.RecordFailure(claim: claim, reason: "First errors:\n  src/one.cs(1,1): error CS1002: ; expected");
        }
        var run = await ChildProcess.RunAsync(
            arguments: [CliPaths.Tool, "--resolve-cli", "--version"],
            cancellationToken: Token,
            fileName: "dotnet",
            input: string.Empty,
            workingDirectory: tree.Root);

        Assert.Contains("src/one.cs(1,1): error CS1002: ; expected", run.Stderr, StringComparison.Ordinal);
        Assert.Contains($"last CLI build ({good.Key})", run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("does not build its CLI (recorded", run.Stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(path: Path.Combine(path1: tree.Root, path2: ".claude/leases")));
    }

    // Law: a worktree created broken, with no build of its own to fall back on, is answered by the helper, which says so.
    // An engine command there has no engine to run and reports the errors.
    [Fact]
    public async Task ANewWorktreeWhoseToolsDoNotBuildIsAnsweredByTheHelper() {
        using var tree = Tree();

        foreach (var engine in new[] { false, true }) {
            var sources = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token, engine: engine);
            using var claim = sources.Store.AcquireBuild(sources.Key, Stopwatch.StartNew(), TimeSpan.FromMinutes(minutes: 1), out _, cancellationToken: Token)!;

            sources.Store.RecordFailure(claim: claim, reason: "First errors:\n  src/one.cs(1,1): error CS1002: ; expected");
        }
        async Task<ChildProcessResult> Run(params string[] arguments) => await ChildProcess.RunAsync(arguments: [CliPaths.Tool, .. arguments], cancellationToken: Token, fileName: "dotnet", input: string.Empty, workingDirectory: tree.Root);
        var answered = await Run("--resolve-cli", "lease", "list");

        Assert.Equal(CliExit.Success, answered.ExitCode);
        Assert.Contains("build: idle", answered.Stdout, StringComparison.Ordinal);
        Assert.Contains("src/one.cs(1,1): error CS1002: ; expected", answered.Stderr, StringComparison.Ordinal);
        Assert.Contains("build helper is answering", answered.Stderr, StringComparison.Ordinal);

        var refused = await Run("--populate-cli", "engine");

        Assert.Equal(CliExit.Refused, refused.ExitCode);
        Assert.Contains("src/one.cs(1,1): error CS1002: ; expected", refused.Stderr, StringComparison.Ordinal);
    }

    // Law: `puck lease` wraps the builds that make edits current, so a miss runs the worktree's last build at once instead
    // of queueing a CLI build for the same lease first. Other verbs still build the edits.
    [Fact]
    public async Task ALeaseMissRunsTheLastBuildWithoutBuildingTheEditsFirst() {
        using var tree = Tree();
        var good = await CliSources.ReadAsync(checkout: tree.Root, cancellationToken: Token);

        _ = Publish(store: good.Store, key: good.Key);
        good.RememberBuild(key: good.Key);
        tree.Write("src/one.cs", "edited\n");
        var run = await ChildProcess.RunAsync(
            arguments: [CliPaths.Tool, "--resolve-cli", "lease", "list"],
            cancellationToken: Token,
            fileName: "dotnet",
            input: string.Empty,
            workingDirectory: tree.Root);

        Assert.Contains($"lease runs this worktree's last CLI build ({good.Key})", run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("puck: building", run.Stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(path: Path.Combine(path1: tree.Root, path2: ".claude/leases")));
    }
}
