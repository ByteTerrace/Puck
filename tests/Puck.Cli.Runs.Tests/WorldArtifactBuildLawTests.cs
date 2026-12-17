using System.Diagnostics;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="WorldArtifactBuild"/> builds the World once per source state and every
/// later resolution of that state takes the kept build. Each law runs over a small git checkout of its own, shaped like
/// the real one (a World project referencing a library, root build properties, a documentation directory outside the
/// closure), and a builder that counts its calls in place of <c>dotnet build</c>, so the laws count builds rather than
/// time them.</summary>
public sealed class WorldArtifactBuildLawTests {
    private const string LibrarySource = "src/Puck.Library/Library.cs";

    [Fact]
    public void VulkanPreflightsANamedPlayerBeforeStartingIt() {
        using var directory = new TemporaryDirectory();
        var player = directory.PathOf("Puck.World.dll");
        File.WriteAllBytes(player, []);

        bool Resolve(bool vulkan, out string error) {
            var resolved = WorldLaunch.TryResolve("benchmark", directory.RootPath, directory.RootPath,
                player, true, out var build, out error, TestContext.Current.CancellationToken, requiresVulkan: vulkan);
            build?.Dispose();
            return resolved;
        }

        Assert.True(Resolve(false, out var error), error);
        Assert.False(Resolve(true, out error));
        Assert.Contains("sdf-mesh.frag.spv", error);
        Assert.Contains("-p:PuckShaderSpirvEnabled=true", error);
        var passes = Directory.CreateDirectory(Path.Combine(directory.RootPath, "Assets", "Shaders", "Sdf", "passes"));
        File.WriteAllBytes(Path.Combine(passes.FullName, "sdf-mesh.frag.spv"), [3, 2, 35, 7]);
        Assert.True(Resolve(true, out error), error);
    }

    private sealed class Checkout : IDisposable {
        private readonly TemporaryDirectory m_directory = new();

        public Checkout() {
            Write(
                name: "Directory.Build.props",
                text: "<Project />\n"
            );
            Write(
                name: ProjectClosure.WorldProject,
                text: """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <ProjectReference Include="../Puck.Library/Puck.Library.csproj" />
                  </ItemGroup>
                </Project>

                """
            );
            Write(
                name: "src/Puck.World/Program.cs",
                text: "return 0;\n"
            );
            Write(
                name: "src/Puck.Library/Puck.Library.csproj",
                text: "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"
            );
            Write(
                name: LibrarySource,
                text: "namespace Library;\n"
            );
            Write(
                name: "src/Puck.Unrelated/Puck.Unrelated.csproj",
                text: "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"
            );
            Write(
                name: "docs/guide.md",
                text: "# Guide\n"
            );
            GitScratchCheckout.Initialize(repository: m_directory.RootPath);
            Git("add", "--all");
            Commit(message: "initial");
        }

        public string LogDirectory => m_directory.PathOf(name: "run");
        public string Root => m_directory.RootPath;
        public BuildArtifactStore Store => new(root: m_directory.PathOf(name: "store"));

        public void Commit(string message) =>
            Git("-c", "user.name=law", "-c", "user.email=law@example.invalid", "-c", "commit.gpgsign=false", "commit", "--quiet", "--all", "--message", message);
        public void Dispose() {
            // Git writes its object files read-only, which a recursive delete refuses on Windows.
            foreach (var file in Directory.EnumerateFiles(
                path: Root,
                searchOption: SearchOption.AllDirectories,
                searchPattern: "*"
            )) {
                File.SetAttributes(
                    fileAttributes: FileAttributes.Normal,
                    path: file
                );
            }

            m_directory.Dispose();
        }
        public void Git(params string[] arguments) {
            var result = CliGit.Run(
                arguments: [.. arguments],
                repository: Root
            );

            Assert.True(
                condition: (result.ExitCode == 0),
                userMessage: $"git {string.Join(separator: ' ', values: arguments)} exited {result.ExitCode}: {result.Stderr}"
            );
        }
        public string Key() {
            var (roots, _) = ProjectClosure.Walk(repositoryRoot: Root);

            Assert.True(
                condition: WorldArtifactKey.TryCompute(
                buildArguments: ["build"],
                key: out var key,
                reason: out var reason,
                repositoryRoot: Root,
                roots: roots
            ),
                userMessage: reason
            );

            return key;
        }
        public void Write(string name, string text) =>
            m_directory.WriteText(
                name: name,
                text: text
            );
    }
    private static string VulkanShader(string directory) =>
        Path.Combine(directory, "Assets", "Shaders", "Sdf", "passes", "sdf-mesh.frag.spv");

    private static void WriteVulkanShader(string directory) {
        var shader = VulkanShader(directory);
        Directory.CreateDirectory(Path.GetDirectoryName(shader)!);
        File.WriteAllBytes(shader, [3, 2, 35, 7]);
    }

    private sealed class CountingBuilder(Action? entered = null, bool omitVulkanShader = false) {
        private int m_builds;

        public int Builds => Volatile.Read(location: ref m_builds);

        public CliProcessResult Build(IReadOnlyList<string> arguments, TimeSpan timeout) {
            var outputDirectory = arguments[^1];

            _ = Interlocked.Increment(location: ref m_builds);
            entered?.Invoke();
            if (!omitVulkanShader && arguments.Contains("-p:PuckShaderSpirvEnabled=true")) {
                WriteVulkanShader(outputDirectory);
            }
            File.WriteAllText(
                contents: Guid.NewGuid().ToString(format: "N"),
                path: Path.Combine(
                    path1: outputDirectory,
                    path2: WorldArtifactBuild.ArtifactName
                )
            );
            return new CliProcessResult(ExitCode: 0, OutputLines: [], Stderr: string.Empty, Stdout: "Build succeeded.", TimedOut: false);
        }
    }

    private static BuildArtifact Resolve(Checkout checkout, BuildArtifactStore store, CountingBuilder builder, Action? waiting = null, bool agility = false, bool spirv = false) {
        Assert.True(
            condition: WorldArtifactBuild.TryResolve(
            agility: agility,
            cancellationToken: TestContext.Current.CancellationToken,
            artifact: out var artifact,
            builder: builder.Build,
            error: out var error,
            logDirectory: checkout.LogDirectory,
            repositoryRoot: checkout.Root,
            spirv: spirv,
            store: store,
            timeout: TestLiveness.Bound,
            verb: "law",
            waiting: waiting
        ),
            userMessage: error
        );

        return artifact;
    }

    [Fact]
    public void AVulkanPublishWithoutItsShaderLeavesNoEntryOrStagingDirectory() {
        using var checkout = new Checkout();
        var store = checkout.Store;
        var incomplete = new CountingBuilder(omitVulkanShader: true);
        Assert.False(WorldArtifactBuild.TryResolve("law", checkout.Root, store, incomplete.Build,
            checkout.LogDirectory, TestLiveness.Bound, out var artifact, out var error, spirv: true,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(artifact);
        Assert.Contains("sdf-mesh.frag.spv", error);
        Assert.Empty(Directory.EnumerateFiles(store.Root, "*.entry"));
        Assert.Empty(Directory.EnumerateDirectories(store.Root));

        using var complete = Resolve(checkout, store, new CountingBuilder(), spirv: true);
        Assert.False(complete.Reused);
        Assert.True(File.Exists(VulkanShader(Path.GetDirectoryName(complete.Path)!)));
    }

    [Fact]
    public void AMissingVulkanStageRebuildsOnceWhileAnEarlierRunKeepsItsLease() {
        using var checkout = new Checkout();
        var store = checkout.Store;
        var builder = new CountingBuilder();
        string previous;
        using (var held = Resolve(checkout, store, builder, spirv: true)) {
            previous = held.Path;
            File.Delete(VulkanShader(Path.GetDirectoryName(previous)!));
            using var repaired = Resolve(checkout, store, builder, spirv: true);
            Assert.Equal(held.Key, repaired.Key);
            Assert.NotEqual(previous, repaired.Path);
            Assert.False(repaired.Reused);
            Assert.True(File.Exists(VulkanShader(Path.GetDirectoryName(repaired.Path)!)));

            using var again = Resolve(checkout, store, builder, spirv: true);
            Assert.True(again.Reused);
            Assert.Equal(repaired.Path, again.Path);
            Assert.Equal(2, builder.Builds);
            Assert.True(File.Exists(previous));
        }
        // A take of another key can now prune the old directory.
        using var plain = Resolve(checkout, store, builder);
        Assert.False(File.Exists(previous));
    }

    [Fact]
    public void ABuildWithTheAgilitySdkIsKeyedApartFromOneWithout() {
        using var checkout = new Checkout();
        var builder = new CountingBuilder();

        using var plain = Resolve(checkout: checkout, store: checkout.Store, builder: builder);
        using var agility = Resolve(agility: true, checkout: checkout, store: checkout.Store, builder: builder);

        Assert.NotEqual(expected: plain.Key, actual: agility.Key);
        Assert.Equal(expected: 2, actual: builder.Builds);
        Assert.Contains(expectedSubstring: "-p:PuckDirect3DAgility=true", actualString: string.Join(separator: ' ', values: WorldArtifactBuild.Command(agility: true, spirv: false)));
        Assert.DoesNotContain(expectedSubstring: "PuckDirect3DAgility", actualString: string.Join(separator: ' ', values: WorldArtifactBuild.Command(spirv: false)));

        using var again = Resolve(checkout: checkout, store: checkout.Store, builder: builder);

        Assert.Equal(expected: plain.Key, actual: again.Key);
        Assert.Equal(expected: 2, actual: builder.Builds);
    }
    [Fact]
    public void CancellingAResolutionWhileAnotherBuilderOwnsItsKeyStopsBeforeBuilding() {
        using var checkout = new Checkout();
        var store = checkout.Store;

        var (roots, _) = ProjectClosure.Walk(repositoryRoot: checkout.Root);
        Assert.True(condition: WorldArtifactKey.TryCompute(
            buildArguments: WorldArtifactBuild.Command(spirv: false),
            key: out var key, reason: out var reason, repositoryRoot: checkout.Root, roots: roots), userMessage: reason);
        using var claim = store.AcquireBuild(key: key, clock: Stopwatch.StartNew(), budget: TestLiveness.Bound,
            waited: out _, cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(@object: claim);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token: TestContext.Current.CancellationToken);
        var builder = new CountingBuilder();

        Assert.ThrowsAny<OperationCanceledException>(testCode: () => WorldArtifactBuild.TryResolve(
            verb: "law", repositoryRoot: checkout.Root, store: store, builder: builder.Build,
            logDirectory: checkout.LogDirectory, timeout: TestLiveness.Bound, artifact: out _, error: out _,
            waiting: cancellation.Cancel, cancellationToken: cancellation.Token));
        Assert.Equal(expected: 0, actual: builder.Builds);
    }
    [Fact]
    public void BuildGeneratedDeclarationsDoNotDiscardTheBuildOrChangeItsKey() {
        using var checkout = new Checkout();
        var generated = Puck.SdfVm.ShaderDeclarations.Of(files: [], packages: Puck.Shaders.RenderGraphPackageCatalog.Engine, problems: []);

        checkout.Write(name: "src/Puck.SdfVm/Puck.SdfVm.csproj", text: "<Project />");
        checkout.Write(name: ProjectClosure.WorldProject, text: "<Project><ItemGroup><ProjectReference Include=\"../Puck.SdfVm/Puck.SdfVm.csproj\" /></ItemGroup></Project>");
        // The key learns what the model owns from the checkout alone, so the list must name every file the build rewrites.
        var list = generated.Single(predicate: static declaration => (declaration.Path == ProjectClosure.DeclarationList));

        foreach (var declaration in generated) { checkout.Write(name: declaration.Path, text: ((declaration == list) ? list.Generate() : "old generated text")); }
        checkout.Git("add", "--all");
        checkout.Commit(message: "generated outputs");
        var key = checkout.Key();
        var builder = new CountingBuilder(entered: () => {
            foreach (var declaration in generated) { checkout.Write(name: declaration.Path, text: ((declaration == list) ? $"{list.Generate()}src/Puck.SdfVm/Next.hlsli\n" : "regenerated text")); }
        });
        using var build = Resolve(checkout, checkout.Store, builder);

        Assert.Equal(key, checkout.Key());
        Assert.Equal(1, builder.Builds);
    }
    [Fact]
    public void TwoResolutionsOfAnUnchangedTreeProduceOneBuild() {
        using var checkout = new Checkout();
        var store = checkout.Store;
        var builder = new CountingBuilder();

        using var first = Resolve(
            builder: builder,
            checkout: checkout,
            store: store
        );
        using var second = Resolve(
            builder: builder,
            checkout: checkout,
            store: store
        );

        Assert.Equal(
            actual: builder.Builds,
            expected: 1
        );
        Assert.False(condition: first.Reused);
        Assert.True(condition: second.Reused);
        Assert.Equal(
            actual: second.Path,
            expected: first.Path
        );
        Assert.Equal(
            actual: File.ReadAllText(path: second.Path),
            expected: File.ReadAllText(path: first.Path)
        );
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void SourcesChangingAfterKeyingNeverPublishUnderTheEarlierKey(bool duringBuild) {
        using var checkout = new Checkout();
        using var leases = new TemporaryDirectory();
        var store = checkout.Store;

        void Change() => checkout.Write(name: LibrarySource, text: "namespace Changed;\n");
        var builder = new CountingBuilder(entered: (duringBuild ? Change : null));
        BuildArtifact? artifact = null;

        try {
            Assert.False(condition: WorldArtifactBuild.TryResolve(
                cancellationToken: TestContext.Current.CancellationToken,
                artifact: out artifact,
                builder: builder.Build,
                error: out var error,
                leaseRoot: () => { if (!duringBuild) { Change(); } return leases.RootPath; },
                logDirectory: checkout.LogDirectory,
                repositoryRoot: checkout.Root,
                store: store,
                timeout: TestLiveness.Bound,
                verb: "law"));
            Assert.Null(@object: artifact);
            Assert.Contains(actualString: error, expectedSubstring: "sources changed");
            Assert.Equal(expected: (duringBuild ? 1 : 0), actual: builder.Builds);
        } finally { artifact?.Dispose(); }

        // The earlier state must still miss: a refused build cannot poison a later return to these bytes.
        checkout.Write(name: LibrarySource, text: "namespace Library;\n");
        var restoredBuilder = new CountingBuilder();
        using var restored = Resolve(checkout: checkout, store: store, builder: restoredBuilder);

        Assert.False(condition: restored.Reused);
        Assert.Equal(expected: 1, actual: restoredBuilder.Builds);
    }
    // Law: waiting in the build lease's queue is not part of the build's own timeout, so a build that waited its turn
    // still gets the whole timeout its caller named.
    [Fact]
    public async Task WaitingForTheBuildLeaseNeverShortensTheBuildsTimeout() {
        using var checkout = new Checkout();
        using var leases = new TemporaryDirectory();
        var buildTimeout = TimeSpan.FromMinutes(minutes: 7);
        TimeSpan? given = null;

        using var holder = await CliLease.AcquireAsync(checkout: leases.RootPath, clock: TimeProvider.System, holder: "holder", name: "build", root: leases.RootPath, wait: TimeSpan.Zero, cancellationToken: TestContext.Current.CancellationToken);
        var release = Task.Run(action: () => { Thread.Sleep(millisecondsTimeout: 1500); holder.Dispose(); }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(
            condition: WorldArtifactBuild.TryResolve(
                cancellationToken: TestContext.Current.CancellationToken,
                artifact: out var artifact,
                builder: (arguments, timeout) => {
                    given = timeout;
                    File.WriteAllText(contents: "built", path: Path.Combine(path1: arguments[^1], path2: WorldArtifactBuild.ArtifactName));

                    return new CliProcessResult(ExitCode: 0, OutputLines: [], Stderr: string.Empty, Stdout: "Build succeeded.", TimedOut: false);
                },
                error: out var error,
                leaseRoot: () => leases.RootPath,
                logDirectory: checkout.LogDirectory,
                repositoryRoot: checkout.Root,
                store: checkout.Store,
                timeout: buildTimeout,
                verb: "law",
                wait: TestLiveness.Bound
            ),
            userMessage: error
        );
        await release;
        artifact.Dispose();
        Assert.Equal(actual: given, expected: buildTimeout);
    }
    [InlineData("world")]
    [InlineData("stub")]
    [Theory]
    public void ABuildLogDirectoryExistsOnlyWhenABuildWritesItsLog(string id) {
        using var checkout = new Checkout();
        var builder = new CountingBuilder();
        string LogDirectory() => Path.Combine(path1: Path.GetTempPath(), path2: $"puck-test-{id}-build-{Environment.ProcessId}-{Guid.NewGuid():N}");
        var builtLogDirectory = LogDirectory();
        var reusedLogDirectory = LogDirectory();
        var namedLogDirectory = LogDirectory();

        try {
            Assert.False(condition: Directory.Exists(path: builtLogDirectory));
            Assert.True(condition: WorldArtifactBuild.TryResolve(
                cancellationToken: TestContext.Current.CancellationToken,
                artifact: out var built,
                builder: builder.Build,
                error: out var error,
                logDirectory: builtLogDirectory,
                repositoryRoot: checkout.Root,
                store: checkout.Store,
                timeout: TestLiveness.Bound,
                verb: "law"
            ), userMessage: error);
            using var buildLease = built;

            Assert.True(condition: File.Exists(path: Path.Combine(path1: builtLogDirectory, path2: "Puck.World.build.log")));

            Assert.True(condition: WorldArtifactBuild.TryResolve(
                cancellationToken: TestContext.Current.CancellationToken,
                artifact: out var reused,
                builder: builder.Build,
                error: out error,
                logDirectory: reusedLogDirectory,
                repositoryRoot: checkout.Root,
                store: checkout.Store,
                timeout: TestLiveness.Bound,
                verb: "law"
            ), userMessage: error);
            using var reusedLease = reused;

            Assert.True(condition: reused.Reused);
            Assert.False(condition: Directory.Exists(path: reusedLogDirectory));

            Assert.True(condition: WorldArtifactBuild.TryResolveNamed(
                cancellationToken: TestContext.Current.CancellationToken,
                error: out error,
                lease: out var namedLease,
                logDirectory: namedLogDirectory,
                named: built.Path,
                path: out var namedPath,
                repositoryRoot: checkout.Root,
                timeout: TestLiveness.Bound,
                verb: "law"
            ), userMessage: error);
            Assert.Null(@object: namedLease);
            Assert.Equal(expected: built.Path, actual: namedPath);
            Assert.False(condition: Directory.Exists(path: namedLogDirectory));
            Assert.Equal(expected: 1, actual: builder.Builds);
        } finally {
            _ = RunDirectory.TryDelete(path: builtLogDirectory);
            _ = RunDirectory.TryDelete(path: reusedLogDirectory);
            _ = RunDirectory.TryDelete(path: namedLogDirectory);
        }
    }
    [Fact]
    public void AOneByteChangeUnderTheClosureProducesANewKeyAndAChangeOutsideItDoesNot() {
        using var checkout = new Checkout();
        var clean = checkout.Key();

        Assert.Equal(
            actual: checkout.Key(),
            expected: clean
        );

        // One byte of a referenced project's source, uncommitted.
        checkout.Write(
            name: LibrarySource,
            text: "namespace Librarz;\n"
        );

        var edited = checkout.Key();

        Assert.NotEqual(
            actual: edited,
            expected: clean
        );

        checkout.Write(
            name: LibrarySource,
            text: "namespace Library;\n"
        );
        Assert.Equal(
            actual: checkout.Key(),
            expected: clean
        );

        // Documentation, and a project the World does not reference, are outside the closure.
        checkout.Write(
            name: "docs/guide.md",
            text: "# Guidf\n"
        );
        checkout.Write(
            name: "src/Puck.Unrelated/Unrelated.cs",
            text: "namespace Unrelated;\n"
        );
        Assert.Equal(
            actual: checkout.Key(),
            expected: clean
        );

        // An untracked file inside a closure project is an input, and so is a root-level file.
        checkout.Write(
            name: "src/Puck.World/Added.cs",
            text: "namespace World;\n"
        );

        var untracked = checkout.Key();

        Assert.NotEqual(
            actual: untracked,
            expected: clean
        );

        // Committing the same bytes moves them from the working-tree half of the key to the committed half.
        checkout.Git("add", "src/Puck.World/Added.cs");
        checkout.Commit(message: "add a source");
        var committed = checkout.Key();

        Assert.NotEqual(
            actual: committed,
            expected: clean
        );
        Assert.NotEqual(
            actual: committed,
            expected: untracked
        );
        checkout.Write(
            name: "Directory.Build.props",
            text: "<Project></Project>\n"
        );
        Assert.NotEqual(
            actual: checkout.Key(),
            expected: committed
        );
    }
    [Fact]
    public void ATreeWithoutItsOwnGitEntryIsKeyedByItsOwnFilesNotByTheRepositoryAroundIt() {
        using var checkout = new Checkout();

        // Two extractions of different sources inside one repository, neither carrying a .git entry.
        foreach (var (tree, library) in new[] { ("archive-a", "namespace Library;\n"), ("archive-b", "namespace Librarz;\n") }) {
            checkout.Write(name: $"{tree}/Directory.Build.props", text: "<Project />\n");
            checkout.Write(
                name: $"{tree}/{ProjectClosure.WorldProject}",
                text: "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"../Puck.Library/Puck.Library.csproj\" /></ItemGroup></Project>\n"
            );
            checkout.Write(name: $"{tree}/src/Puck.World/Program.cs", text: "return 0;\n");
            checkout.Write(name: $"{tree}/src/Puck.Library/Puck.Library.csproj", text: "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
            checkout.Write(name: $"{tree}/{LibrarySource}", text: library);
        }

        string KeyOf(string tree) {
            var root = Path.Combine(path1: checkout.Root, path2: tree);

            var (roots, _) = ProjectClosure.Walk(repositoryRoot: root);

            Assert.True(
                condition: WorldArtifactKey.TryCompute(buildArguments: ["build"], key: out var key, reason: out var reason, repositoryRoot: root, roots: roots),
                userMessage: reason
            );

            return key;
        }

        var first = KeyOf(tree: "archive-a");

        Assert.Equal(actual: KeyOf(tree: "archive-a"), expected: first);
        Assert.NotEqual(actual: KeyOf(tree: "archive-b"), expected: first);

        // Build output inside the tree is not an input, and an edited source is.
        checkout.Write(name: "archive-a/src/Puck.World/obj/Generated.cs", text: "namespace Built;\n");
        Assert.Equal(actual: KeyOf(tree: "archive-a"), expected: first);
        checkout.Write(name: $"archive-a/{LibrarySource}", text: "namespace Librarz;\n");
        Assert.NotEqual(actual: KeyOf(tree: "archive-a"), expected: first);
    }
    [Fact]
    public async Task ConcurrentResolutionsOfOneSourceStateShareOneBuild() {
        using var checkout = new Checkout();
        var store = checkout.Store;
        const int Resolvers = 6;
        using var waiting = new CountdownEvent(initialCount: (Resolvers - 1));
        var builder = new CountingBuilder(entered: () => Assert.True(condition: waiting.Wait(timeout: TestLiveness.Bound), userMessage: "The other resolvers never contended on the in-flight build."));
        var artifacts = new BuildArtifact[Resolvers];
        using var start = new Barrier(participantCount: Resolvers);

        var tasks = Enumerable.Range(
            count: Resolvers,
            start: 0
        ).Select(selector: index => Task.Factory.StartNew(action: () => {
            start.SignalAndWait();
            artifacts[index] = Resolve(
                builder: builder,
                checkout: checkout,
                store: store,
                waiting: () => waiting.Signal()
            );
        }, cancellationToken: CancellationToken.None, creationOptions: TaskCreationOptions.LongRunning, scheduler: TaskScheduler.Default)).ToArray();

        try {
            await Task.WhenAll(tasks: tasks);
            Assert.Equal(
                actual: builder.Builds,
                expected: 1
            );
            Assert.Single(collection: artifacts.Select(selector: static artifact => artifact.Path).Distinct());
            Assert.Single(collection: artifacts, predicate: static artifact => !artifact.Reused);
        } finally {
            foreach (var artifact in artifacts) {
                artifact?.Dispose();
            }
        }
    }
    [Fact]
    public async Task BuildsOfDifferentSourceStatesQueueOnTheBuildLeaseAndSpirvKeysApart() {
        using var checkout = new Checkout();
        using var leases = new TemporaryDirectory();
        var store = checkout.Store;
        var running = 0;
        var peak = 0;
        var spirvArguments = 0;
        var builds = 0;

        CliProcessResult Build(IReadOnlyList<string> arguments, TimeSpan timeout) {
            var now = Interlocked.Increment(location: ref running);

            InterlockedMax(location: ref peak, value: now);
            _ = Interlocked.Increment(location: ref builds);

            if (arguments.Contains(value: "-p:PuckShaderSpirvEnabled=true")) {
                _ = Interlocked.Increment(location: ref spirvArguments);
                WriteVulkanShader(arguments[^1]);
            }

            Thread.Sleep(millisecondsTimeout: 400);
            File.WriteAllText(contents: "built", path: Path.Combine(path1: arguments[^1], path2: WorldArtifactBuild.ArtifactName));
            _ = Interlocked.Decrement(location: ref running);

            return new CliProcessResult(ExitCode: 0, OutputLines: [], Stderr: string.Empty, Stdout: "Build succeeded.", TimedOut: false);
        }
        BuildArtifact Resolve(bool spirv) {
            Assert.True(
                condition: WorldArtifactBuild.TryResolve(
                cancellationToken: TestContext.Current.CancellationToken,
                artifact: out var artifact,
                builder: Build,
                error: out var error,
                leaseRoot: () => leases.RootPath,
                logDirectory: checkout.LogDirectory,
                repositoryRoot: checkout.Root,
                spirv: spirv,
                store: store,
                timeout: TestLiveness.Bound,
                verb: "law"
            ),
                userMessage: error
            );

            return artifact;
        }

        var artifacts = await Task.WhenAll(
            Task.Run(function: () => Resolve(spirv: false)),
            Task.Run(function: () => Resolve(spirv: true))
        );

        try {
            Assert.Equal(expected: 2, actual: Volatile.Read(location: ref builds));
            Assert.Equal(expected: 1, actual: Volatile.Read(location: ref peak));
            Assert.Equal(expected: 1, actual: Volatile.Read(location: ref spirvArguments));
            Assert.NotEqual(actual: artifacts[0].Path, expected: artifacts[1].Path);
            Assert.False(condition: Directory.Exists(path: Path.Combine(path1: leases.RootPath, path2: "build")));
        } finally {
            foreach (var artifact in artifacts) {
                artifact.Dispose();
            }
        }

        static void InterlockedMax(ref int location, int value) {
            int seen;

            do {
                seen = Volatile.Read(location: ref location);
            } while ((value > seen) && (Interlocked.CompareExchange(comparand: seen, location1: ref location, value: value) != seen));
        }
    }
    [Fact]
    public void APublishOfAnAlreadyPublishedKeyDiscardsItsOwnBuildAndTakesTheFirst() {
        using var checkout = new Checkout();
        var store = checkout.Store;
        var clock = Stopwatch.StartNew();
        var key = checkout.Key();

        (BuildArtifact? Artifact, string Staging) Build(string contents) {
            using var claim = store.AcquireBuild(budget: TimeSpan.FromSeconds(value: 30), clock: clock, key: key, waited: out _);
            var staging = store.CreateStaging(claim: claim!);

            File.WriteAllText(
                contents: contents,
                path: Path.Combine(
                    path1: staging,
                    path2: WorldArtifactBuild.ArtifactName
                )
            );
            var published = store.Publish(
                artifactName: WorldArtifactBuild.ArtifactName,
                budget: TimeSpan.FromSeconds(value: 30),
                claim: claim!,
                clock: clock,
                staging: staging
            );

            return (published, staging);
        }

        var (first, kept) = Build(contents: "winner");
        var (second, discarded) = Build(contents: "loser");

        using var firstLease = first;
        using var secondLease = second;

        Assert.True(condition: Directory.Exists(path: kept));
        Assert.False(condition: Directory.Exists(path: discarded));

        Assert.NotNull(@object: first);
        Assert.NotNull(@object: second);
        Assert.Equal(
            actual: second.Path,
            expected: first.Path
        );
        Assert.Equal(
            actual: File.ReadAllText(path: second.Path),
            expected: "winner"
        );
    }
    [Fact]
    public void PruningKeepsTheMostRecentlyUsedBuildsAndEveryLeasedOne() {
        using var checkout = new Checkout();
        var store = checkout.Store;
        var builder = new CountingBuilder();
        var edits = (BuildArtifactStore.KeepCount + 2);
        BuildArtifact? held = null;

        try {
            for (var edit = 0; (edit < edits); edit++) {
                checkout.Write(
                    name: LibrarySource,
                    text: $"namespace Library{edit};\n"
                );

                var artifact = Resolve(
                    builder: builder,
                    checkout: checkout,
                    store: store
                );

                if (edit == 0) {
                    // The oldest build stays leased, as by a run whose legs are still going.
                    held = artifact;
                } else {
                    artifact.Dispose();
                }
            }

            var entries = Directory.EnumerateDirectories(path: store.Root).Select(selector: Path.GetFileName).ToArray();

            Assert.Equal(
                actual: builder.Builds,
                expected: edits
            );
            Assert.Equal(
                actual: entries.Length,
                expected: (BuildArtifactStore.KeepCount + 1)
            );
            Assert.True(condition: File.Exists(path: held!.Path));
        } finally {
            held?.Dispose();
        }
    }
    [Fact]
    public void StagingIsSweptOnceItsBuildLockIsFreeAndSidecarsOnceTheyAreSixHoursOld() {
        using var checkout = new Checkout();
        var store = checkout.Store;
        var old = DateTime.UtcNow.AddHours(value: -7);

        _ = Directory.CreateDirectory(path: store.Root);

        string Leftover(string name, bool aged, bool directory) {
            var path = Path.Combine(
                path1: store.Root,
                path2: name
            );

            if (directory) {
                _ = Directory.CreateDirectory(path: path);
                if (aged) {
                    Directory.SetLastWriteTimeUtc(
                        lastWriteTimeUtc: old,
                        path: path
                    );
                }
            } else {
                File.WriteAllText(
                    contents: string.Empty,
                    path: path
                );
                if (aged) {
                    File.SetLastWriteTimeUtc(
                        lastWriteTimeUtc: old,
                        path: path
                    );
                }
            }

            return path;
        }

        var agedBuilding = Leftover(aged: true, directory: true, name: "dead.building-0");
        var freshBuilding = Leftover(aged: false, directory: true, name: "live.building-0");
        var ownedBuilding = Leftover(aged: true, directory: true, name: "held.building-0");
        var freshPruned = Leftover(aged: false, directory: true, name: "gone.pruned-0");
        var agedLock = Leftover(aged: true, directory: false, name: "dead.build.lock");
        var agedLease = Leftover(aged: true, directory: false, name: "dead.lease");
        var freshLease = Leftover(aged: false, directory: false, name: "idle.lease");
        var freshLock = Leftover(aged: false, directory: false, name: "live.build.lock");
        var heldLock = Leftover(aged: true, directory: false, name: "held.build.lock");

        using (var held = new FileStream(
            access: FileAccess.ReadWrite,
            mode: FileMode.Open,
            path: heldLock,
            share: FileShare.None
        )) {
            using var artifact = Resolve(
                builder: new CountingBuilder(),
                checkout: checkout,
                store: store
            );
        }

        // Staging whose build lock nobody holds is abandoned whatever its age; the staging of a held lock is a live build.
        Assert.False(condition: Directory.Exists(path: agedBuilding));
        Assert.False(condition: Directory.Exists(path: freshBuilding));
        Assert.True(condition: Directory.Exists(path: ownedBuilding));
        Assert.False(condition: Directory.Exists(path: freshPruned));
        // A build lock nobody holds is deleted whatever its age, with the hold itself; a held one stays.
        Assert.False(condition: File.Exists(path: agedLock));
        Assert.False(condition: File.Exists(path: freshLock));
        Assert.True(condition: File.Exists(path: heldLock));
        Assert.False(condition: File.Exists(path: agedLease));
        Assert.True(condition: File.Exists(path: freshLease));
    }
    [Fact]
    public void AnOrphanSidecarThatCannotBeOpenedNeverFailsTheTakeThatPrunedBesideIt() {
        using var checkout = new Checkout();
        var store = checkout.Store;
        var builder = new CountingBuilder();

        using (Resolve(builder: builder, checkout: checkout, store: store)) { }
        var orphan = Path.Combine(path1: store.Root, path2: "orphan.used");

        File.WriteAllText(contents: string.Empty, path: orphan);
        File.SetLastWriteTimeUtc(lastWriteTimeUtc: DateTime.UtcNow.AddHours(value: -7), path: orphan);
        File.SetAttributes(fileAttributes: FileAttributes.ReadOnly, path: orphan);
        try {
            using var again = Resolve(builder: builder, checkout: checkout, store: store);

            Assert.Equal(actual: builder.Builds, expected: 1);
        } finally {
            File.SetAttributes(fileAttributes: FileAttributes.Normal, path: orphan);
        }
    }
    [Fact]
    public void TheRepositoryKeyIsStableAcrossResolutions() {
        var root = RepositoryPaths.RequireRoot();

        var (roots, projects) = ProjectClosure.Walk(repositoryRoot: root);

        Assert.Contains(
            collection: projects,
            expected: ProjectClosure.WorldProject
        );
        // The engine's build compiles no world, so no verb assembly is in its closure.
        Assert.DoesNotContain(
            collection: projects,
            expected: "src/Puck.Cli.Worlds/Puck.Cli.Worlds.csproj"
        );
        Assert.DoesNotContain(
            collection: projects,
            expected: "src/Puck.Cli/Puck.Cli.csproj"
        );
        Assert.DoesNotContain(
            collection: roots,
            expected: "docs"
        );
        Assert.True(condition: WorldArtifactKey.TryCompute(
            buildArguments: ["build"],
            key: out var first,
            reason: out var reason,
            repositoryRoot: root,
            roots: roots
        ), userMessage: reason);
        Assert.True(condition: WorldArtifactKey.TryCompute(
            buildArguments: ["build"],
            key: out var second,
            reason: out reason,
            repositoryRoot: root,
            roots: roots
        ), userMessage: reason);
        Assert.Equal(
            actual: second,
            expected: first
        );
    }
    [Fact]
    public void AFailedBuildsRefusalQuotesItsFirstErrorsAndNamesTheLogThatKeepsItsWholeOutput() {
        using var checkout = new Checkout();
        const string Error = @"C:\x\Library.cs(1,1): error CS1002: ; expected [C:\x\Puck.Library.csproj]";
        var stdout = $"  Determining projects to restore...\n  3>{Error}\n\nBuild FAILED.\n\n    {Error}\n    0 Warning(s)\n    1 Error(s)\n";

        Assert.False(condition: WorldArtifactBuild.TryResolve(
            cancellationToken: TestContext.Current.CancellationToken,
            artifact: out _,
            builder: (arguments, timeout) => new CliProcessResult(
                    ExitCode: 1,
                    OutputLines: [],
                    Stderr: "a line on standard error\n",
                    Stdout: stdout,
                    TimedOut: false
                ),
            error: out var refusal,
            logDirectory: checkout.LogDirectory,
            repositoryRoot: checkout.Root,
            store: checkout.Store,
            timeout: TestLiveness.Bound,
            verb: "law"
        ));

        var log = Path.Combine(
            path1: checkout.LogDirectory,
            path2: CliProjectBuild.LogName(project: ProjectClosure.WorldProject)
        );

        Assert.StartsWith(
            actualString: refusal,
            expectedStartString: "the Puck.World build exited 1. First errors:"
        );
        Assert.Equal(
            actual: refusal.Split(separator: Error).Length,
            expected: 2
        );
        Assert.Contains(
            actualString: refusal,
            expectedSubstring: CliPaths.ToDisplay(fullPath: log)
        );
        Assert.True(
            condition: File.Exists(path: log),
            userMessage: $"{log} was not kept"
        );
        Assert.Contains(
            actualString: File.ReadAllText(path: log),
            expectedSubstring: "Determining projects to restore"
        );
        Assert.Contains(
            actualString: File.ReadAllText(path: log),
            expectedSubstring: "a line on standard error"
        );
    }
    [Fact]
    public void AFailedBuildQuotesOnlyErrorDiagnosticsAndCapsDistinctErrorsAtFive() {
        using var checkout = new Checkout();
        string[] diagnostics = [
            "C:/x/error/Library.cs(1,1): error CS1002: ; expected [C:/x/Library.csproj]",
            "MSBUILD : error MSB1009: Project file does not exist.",
            "CSC : error CS0006: Metadata file could not be found.",
            "error NETSDK1004: Assets file not found.",
            "error NU1101: Unable to find package Missing.",
        ];
        string[] noise = [
            "C:/x/Library.cs(1,1): warning CS1030: #warning: 'reported error: one' [C:/x/Library.csproj]",
            "C:/x/Library.cs(2,1): warning CS1030: #warning: 'reported error: two' [C:/x/Library.csproj]",
            "C:/x/Library.cs(3,1): warning CS1030: #warning: 'reported error: three' [C:/x/Library.csproj]",
            "C:/x/Library.cs(4,1): warning CS1030: #warning: 'reported error: four' [C:/x/Library.csproj]",
            "C:/x/Library.cs(5,1): warning CS1030: #warning: 'reported error: five' [C:/x/Library.csproj]",
            "warning NU1900: error: could not load vulnerability data.",
            "a message mentioning error: without a diagnostic",
            "C:/x/error/Library.cs -> C:/x/error/Library.dll",
            "    0 Error(s)",
        ];
        var stdout = string.Join(separator: "\r\n", values: ((string[])[
            " \t ", .. noise,
            .. diagnostics.Select(selector: static line => $"  12>{line}"),
            "Build FAILED.", .. diagnostics,
            "error MSB4018: This sixth error is kept only in the log.",
            " \t ",
        ]));
        const string Stderr = "error MSB9999: This seventh error is kept only in the log.\r\n";

        Assert.False(condition: WorldArtifactBuild.TryResolve(
            cancellationToken: TestContext.Current.CancellationToken,
            artifact: out _,
            builder: (arguments, timeout) => new CliProcessResult(
                    ExitCode: 1,
                    OutputLines: [],
                    Stderr: Stderr,
                    Stdout: stdout,
                    TimedOut: false
                ),
            error: out var refusal,
            logDirectory: checkout.LogDirectory,
            repositoryRoot: checkout.Root,
            store: checkout.Store,
            timeout: TestLiveness.Bound,
            verb: "law"
        ));

        var log = Path.Combine(path1: checkout.LogDirectory, path2: CliProjectBuild.LogName(project: ProjectClosure.WorldProject));

        Assert.Equal(
            actual: refusal,
            expected: string.Join(separator: Environment.NewLine, values: ((string[])[
                "the Puck.World build exited 1. First errors:",
                .. diagnostics.Select(selector: static line => $"  {line}"),
                $"Its whole output is in {CliPaths.ToDisplay(fullPath: log)}.",
            ]))
        );
        Assert.Equal(
            actual: File.ReadAllText(path: log),
            expected: $"{stdout}{Environment.NewLine}--- stderr ---{Environment.NewLine}{Stderr}"
        );
    }
}
