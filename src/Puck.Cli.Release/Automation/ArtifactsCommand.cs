using System.CommandLine;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Puck.Assets;

namespace Puck.Cli.Automation;

/// <summary>
/// <c>puck artifacts</c> — the compiled-output archive that lets every later CI job test, verify, and deploy exactly
/// what one Windows build produced, without compiling again.
/// </summary>
public static class ArtifactsCommand {
    /// <summary>Returns the <c>dotnet</c> arguments <c>test</c> runs one archived test assembly with. The runner has
    /// no GPU and its tree is a restored archive rather than a build, so the run takes the CPU selection
    /// (<see cref="CliTestRun.CpuSelection"/>) and leaves out the laws that read a build tree
    /// (<see cref="CliTestRun.WithoutBuildTree"/>), writes its TRX report, and dumps and ends a run that stops making
    /// progress.</summary>
    /// <param name="assembly">The test assembly.</param>
    /// <param name="results">The results directory, absolute.</param>
    /// <param name="report">The TRX report's file name in it.</param>
    /// <returns>The arguments.</returns>
    public static string[] TestArchiveArguments(string assembly, string results, string report) => [
        assembly,
        .. CliTestRun.CpuSelection,
        .. CliTestRun.WithoutBuildTree,
        .. CliTestRun.Report(directory: results, fileName: report),
        .. CliTestRun.HangDump(timeout: TimeSpan.FromMinutes(minutes: 15)),
    ];
    /// <summary>Splits the test assemblies into <paramref name="count"/> shards round-robin: in ordinal order, the
    /// assembly at index <c>i</c> goes to shard <c>i</c> modulo <paramref name="count"/>. The shards together hold every
    /// assembly exactly once, each in ordinal order, and the split depends only on the set of assemblies, so every
    /// runner computes the same one.</summary>
    /// <param name="assemblies">The test assemblies, as paths.</param>
    /// <param name="count">The number of shards.</param>
    /// <returns>The shards, in index order.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is less than one.</exception>
    /// <exception cref="ArgumentException"><paramref name="assemblies"/> names one assembly twice.</exception>
    public static IReadOnlyList<IReadOnlyList<string>> Partition(IReadOnlyList<string> assemblies, int count) {
        ArgumentOutOfRangeException.ThrowIfLessThan(other: 1, value: count);
        if (assemblies.Distinct(comparer: StringComparer.OrdinalIgnoreCase).Count() != assemblies.Count) { throw new ArgumentException(message: "An assembly is listed twice.", paramName: nameof(assemblies)); }
        var ordered = assemblies.Order(comparer: StringComparer.Ordinal).ToArray();
        var shards = Enumerable.Range(count: count, start: 0).Select(selector: _ => new List<string>()).ToArray();

        for (var index = 0; (index < ordered.Length); index++) {
            shards[(index % count)].Add(item: ordered[index]);
        }
        return shards;
    }

    // The captured outputs and the results of running them, below the checkout's artifacts directory. Capture and restore
    // share the archive and capture and the world tests share the copied test assemblies, so each is named once here.
    private static string Archive => RepositoryPaths.Artifact(relativePath: "compiled-windows.zip");
    private static string WorldTestAssemblies => RepositoryPaths.Artifact(relativePath: "world-tests");
    private static string TestResults => RepositoryPaths.Artifact(relativePath: "test-results");
    private static string WorldTestResults => RepositoryPaths.Artifact(relativePath: "world-test-results");
    private const string Identity = "source.json";
    // The classes `test --set world` runs, and with them the test projects `capture` copies for it.
    private static readonly (string Project, string Class)[] WorldTests = [
        ("Puck.World.Azure.Tests", "EntraSignInTests"),
        ("Puck.World.Schema.Tests", "WorldSiloDefinitionLawTests"),
        ("Puck.World.Silo.Tests", "WorldSiloLifecycleLawTests"),
        ("Puck.World.Silo.Tests", "WorldReleaseCutoverLawTests"),
        ("Puck.World.Silo.Tests", "WorldSiloDocumentDirectoryLawTests"),
    ];

    private static async Task<int> CaptureAsync(CancellationToken cancellationToken) {
        if (!OperatingSystem.IsWindows()) { throw new InvalidOperationException(message: "The solution artifact is produced on Windows."); }
        var root = RepositoryPaths.RequireRoot();
        var changes = (await CliProcess.RunCheckedAsync(
            arguments: ["status", "--porcelain", "--untracked-files=no"],
            cancellationToken: cancellationToken,
            capture: true,
            fileName: "git",
            workingDirectory: root
        )).Trim();

        if (changes.Length != 0) { throw new InvalidDataException(message: $"Tracked source changed while producing release artifacts:\n{changes}"); }
        var commit = await CliGit.CommitAsync(repository: root);
        var source = new JsonObject { ["commit"] = commit, ["configuration"] = "Release", ["platform"] = "windows", ["architecture"] = RuntimeInformation.ProcessArchitecture.ToString() };

        CliFiles.WriteJson(
            path: RepositoryPaths.Artifact(relativePath: "runtime/source.json"),
            value: source
        );
        CliFiles.CopyDirectory(
            destination: RepositoryPaths.Artifact(relativePath: "batteries/hgb"),
            source: Path.Combine(path1: root, path2: "src/Puck.HumbleGamingBrick.Post/bin/Release/net11.0")
        );
        CliFiles.CopyDirectory(
            destination: RepositoryPaths.Artifact(relativePath: "batteries/agb"),
            source: Path.Combine(path1: root, path2: "src/Puck.AdvancedGamingBrick.Post/bin/Release/net11.0")
        );
        CliFiles.CopyDirectory(
            destination: RepositoryPaths.Artifact(relativePath: "batteries/hgd"),
            source: Path.Combine(path1: root, path2: "src/Puck.HumbleGamingDeck.Post/bin/Release/net11.0")
        );
        foreach (var project in WorldTests.Select(selector: static test => test.Project).Distinct()) {
            CliFiles.CopyDirectory(
                destination: Path.Combine(path1: WorldTestAssemblies, path2: project),
                source: Path.Combine(path1: root, path2: $"tests/{project}/bin/Release/net11.0")
            );
        }
        using var stream = new FileStream(
            mode: FileMode.CreateNew,
            path: Archive
        );
        using var archive = new ZipArchive(
            mode: ZipArchiveMode.Create,
            stream: stream
        );
        var tests = new JsonArray();
        var contents = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
        var copies = new JsonObject();

        // The archive's entry order and its tests array are the walk order, so the walk is ordinal: a directory listing is the
        // host's order, and two hosts would write two archives from one tree.
        var files = new[] { "src", "tests" }.SelectMany(selector: parent => Directory.EnumerateDirectories(path: Path.Combine(
            path1: root,
            path2: parent
        )).Order(comparer: StringComparer.Ordinal)).Select(selector: project => Path.Combine(
            path1: project,
            path2: "bin/Release"
        )).Where(predicate: Directory.Exists).SelectMany(selector: output => Directory.EnumerateFiles(
            path: output,
            searchOption: SearchOption.AllDirectories,
            searchPattern: "*"
        ).Order(comparer: StringComparer.Ordinal)).ToArray();
        // Hashing reads every name in the outputs, most of them hard links to one another, so it runs on every core;
        // which file is kept and which recorded as a copy still follows the walk order alone.
        var hashes = new string[files.Length];

        Parallel.For(
            body: index => { hashes[index] = ContentPin.OfFile(path: files[index]).Hex; },
            fromInclusive: 0,
            toExclusive: files.Length
        );
        for (var index = 0; (index < files.Length); index++) {
            var file = files[index];
            var relative = Puck.Abstractions.PuckPaths.Relative(
                path: file,
                relativeTo: root
            );
            var hash = hashes[index];

            if (contents.TryGetValue(
                key: hash,
                value: out var original
            )) {
                copies[relative] = original;
            } else {
                contents.Add(
                    key: hash,
                    value: relative
                );
                archive.CreateEntryFromFile(
                    compressionLevel: CompressionLevel.Fastest,
                    entryName: relative,
                    sourceFileName: file
                );
            }
            if (Path.GetFileName(path: file) == "Puck.TestAssembly") {
                var name = File.ReadAllText(path: file).Trim();
                var assembly = Path.Combine(
                    path1: Path.GetDirectoryName(path: file)!,
                    path2: name
                );

                if (
                    (name != Path.GetFileName(path: name)) ||
                    !name.EndsWith(
                    comparisonType: StringComparison.Ordinal,
                    value: ".dll"
                ) ||
                    !File.Exists(path: assembly)
                ) {
                    throw new InvalidDataException(message: $"Invalid test assembly marker: {file}");
                }
                tests.Add(item: new JsonObject {
                    ["assembly"] = Puck.Abstractions.PuckPaths.Relative(
                    path: assembly,
                    relativeTo: root
                ),
                });
            }
        }
        if (tests.Count == 0) { throw new InvalidDataException(message: "No evaluated test outputs; build with -p:PuckCaptureTestArtifacts=true."); }
        source["testAssemblies"] = tests;
        source["copies"] = copies;
        using (var writer = new StreamWriter(stream: archive.CreateEntry(entryName: Identity).Open())) { writer.Write(value: source.ToJsonString()); }
        Console.WriteLine(value: $"Captured compiled Release outputs for {commit}.");
        return 0;
    }
    // Every destination is validated before any entry is extracted.
    private static async Task<(ZipArchive Archive, JsonNode Source, JsonObject Copies, HashSet<string> Paths)> OpenArchiveAsync(bool occupiedIsError, string root) {
        var archive = ZipFile.OpenRead(archiveFileName: Archive);

        if (archive.Entries.Count(predicate: entry => (entry.FullName == Identity)) != 1) { throw new InvalidDataException(message: "Expected exactly one source identity."); }
        using var reader = new StreamReader(stream: archive.GetEntry(entryName: Identity)!.Open());
        var source = JsonNode.Parse(json: await reader.ReadToEndAsync())!;

        if (
            (((string?)source["commit"]) != await CliGit.CommitAsync(repository: root)) ||
            (((string?)source["configuration"]) != "Release") ||
            (((string?)source["platform"]) != "windows") ||
            !OperatingSystem.IsWindows() ||
            (((string?)source["architecture"]) != RuntimeInformation.ProcessArchitecture.ToString())
        ) {
            throw new InvalidDataException(message: "Compiled artifacts do not match this commit and platform.");
        }
        var paths = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);
        var copies = (source["copies"]?.AsObject() ?? new JsonObject());

        foreach (var name in archive.Entries.Where(predicate: entry => (entry.FullName != Identity)).Select(selector: entry => entry.FullName).Concat(second: copies.Select(selector: copy => copy.Key))) {
            var admitted = Puck.Confinement.PortablePath.IsRelative(path: name);
            var destination = (admitted
                ? Path.GetFullPath(path: Path.Combine(
                path1: root,
                path2: name
            ))
                : root);

            if (
                !admitted ||
                (!name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: "src/"
            ) && !name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: "tests/"
            )) ||
                !name.Contains(
                comparisonType: StringComparison.Ordinal,
                value: "/bin/Release/"
            ) ||
                !Puck.Abstractions.PuckPaths.IsWithin(
                path: destination,
                root: root
            ) ||
                !paths.Add(item: destination) ||
                (occupiedIsError && File.Exists(path: destination))
            ) {
                throw new InvalidDataException(message: $"Invalid or occupied artifact destination: {name}");
            }
        }
        foreach (var copy in copies) {
            if (
                (((string?)copy.Value) is not { } original) ||
                (original == Identity) ||
                (archive.GetEntry(entryName: original) is null)
            ) {
                throw new InvalidDataException(message: $"Missing original artifact content for {copy.Key}.");
            }
        }
        return (archive, source, copies, paths);
    }
    private static async Task<int> RestoreAsync(CancellationToken cancellationToken) {
        var root = RepositoryPaths.RequireRoot();

        var (archive, source, copies, _) = await OpenArchiveAsync(
            occupiedIsError: true,
            root: root
        );

        using (archive) {
            foreach (var entry in archive.Entries.Where(predicate: entry => (entry.FullName != Identity))) {
                cancellationToken.ThrowIfCancellationRequested();

                var destination = Path.Combine(
                    path1: root,
                    path2: entry.FullName
                );

                Directory.CreateDirectory(path: Path.GetDirectoryName(path: destination)!);
                entry.ExtractToFile(destinationFileName: destination);
            }
            foreach (var copy in copies) {
                var destination = Path.Combine(
                    path1: root,
                    path2: copy.Key
                );

                Directory.CreateDirectory(path: Path.GetDirectoryName(path: destination)!);
                File.Copy(
                    destFileName: destination,
                    sourceFileName: Path.Combine(
                        path1: root,
                        path2: copy.Value!.GetValue<string>()
                    )
                );
            }
        }
        Console.WriteLine(value: $"Restored compiled Release outputs for {source["commit"]}; no compilation was performed.");
        return 0;
    }
    private static async Task<int> TestArchiveAsync(int shard, int shards, CancellationToken cancellationToken) {
        if ((shards < 1) || (shard < 0) || (shard >= shards)) { throw new ArgumentOutOfRangeException(paramName: nameof(shard), message: $"Shard {shard} is not one of {shards} (zero-based)."); }
        var root = RepositoryPaths.RequireRoot();

        var (archive, source, _, paths) = await OpenArchiveAsync(
            occupiedIsError: false,
            root: root
        );

        archive.Dispose();
        var tests = (source["testAssemblies"]?.AsArray() ?? throw new InvalidDataException(message: "Missing evaluated test assembly manifest."));
        var selected = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);

        foreach (var test in tests) {
            var name = (((string?)test?["assembly"]) ?? throw new InvalidDataException(message: "Missing test assembly path."));
            var path = Path.GetFullPath(path: Path.Combine(
                path1: root,
                path2: name
            ));

            if (
                !paths.Contains(item: path) ||
                !name.EndsWith(
                comparisonType: StringComparison.Ordinal,
                value: ".dll"
            ) ||
                !File.Exists(path: path) ||
                !selected.Add(item: path)
            ) {
                throw new InvalidDataException(message: $"Invalid, missing or duplicate test assembly: {name}");
            }
        }
        if (selected.Count == 0) { throw new InvalidDataException(message: "No test assemblies selected."); }
        var results = TestResults;

        if (Directory.Exists(path: results)) { throw new IOException(message: $"Use a fresh test result directory: {results}"); }
        Directory.CreateDirectory(path: results);
        // The manifest's ordinal order numbers the reports, so a report's name is the same whichever shard runs it.
        var manifest = selected.Order(comparer: StringComparer.Ordinal).ToArray();
        var assemblies = Partition(assemblies: manifest, count: shards)[shard];
        // Two assemblies at a time. Each run's output is printed whole when it finishes, so two runs never interleave.
        // Every assembly runs whatever another one did, so one CI run names every failing assembly instead of the first.
        // The platform exits nonzero for a run that discovered no test; a hardware-only assembly may still skip every
        // case. Each run's selection is TestArchiveArguments'.
        const int Concurrency = 2;
        var console = new Lock();
        var failures = new List<string>();

        Console.WriteLine(value: $"Shard {shard} of {shards} (zero-based): {assemblies.Count} of {manifest.Length} test assemblies, {Concurrency} at a time on {Environment.ProcessorCount} processors:");
        foreach (var name in assemblies.Select(selector: Path.GetFileNameWithoutExtension)) {
            Console.WriteLine(value: $"  {name}");
        }
        await Parallel.ForEachAsync(
            body: async (assembly, cancellationToken) => {
                var name = Path.GetFileNameWithoutExtension(path: assembly);
                // The results directory is passed whole: a test host resolves a relative one from where it stands, which
                // for some assemblies is their own output directory, and their reports would miss the upload.
                var run = await CliProcess.RunAsync(
                    arguments: TestArchiveArguments(assembly: assembly, report: $"{Array.IndexOf(array: manifest, value: assembly):D3}-{name}.trx", results: results),
                    cancellationToken: cancellationToken,
                    capture: true,
                    fileName: "dotnet",
                    workingDirectory: root
                );
                lock (console) {
                    Console.Write(value: run.Stdout);
                    Console.Error.Write(value: run.Stderr);
                    if (run.ExitCode != 0) { failures.Add(item: $"{Path.GetFileName(path: assembly)} exited with code {run.ExitCode}."); }
                }
            },
            parallelOptions: new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Concurrency },
            source: assemblies
        );
        if (failures.Count != 0) {
            failures.Sort(comparer: StringComparer.Ordinal);
            Console.Error.WriteLine(value: $"{failures.Count} of {assemblies.Count} compiled test assemblies failed:");
            foreach (var failure in failures) { Console.Error.WriteLine(value: $"  {failure}"); }
            return 1;
        }
        Console.WriteLine(value: $"Verified {assemblies.Count} compiled test assemblies without solution restore or workload installation.");
        return 0;
    }
    private static async Task<int> TestWorldAsync(CancellationToken cancellationToken) {
        var results = WorldTestResults;
        var root = RepositoryPaths.RequireRoot();
        var failures = new List<string>();

        Directory.CreateDirectory(path: results);
        foreach (var (project, testClass) in WorldTests) {
            var report = $"{project}.{testClass}.trx";

            if (File.Exists(path: Path.Combine(path1: results, path2: report))) { throw new IOException(message: $"Use a fresh test report: {report}"); }
            // The test assembly is portable: dotnet runs the Windows build's dll here without its apphost. A run in
            // which every selected test skipped exits nonzero, so a passing run executed the class.
            var run = await CliProcess.RunAsync(
                arguments: [Path.Combine(path1: WorldTestAssemblies, path2: project, path3: $"{project}.dll"), .. CliTestRun.Class(fullName: $"{project}.{testClass}"), .. CliTestRun.SomeTestExecutes(), .. CliTestRun.Report(directory: results, fileName: report)],
                cancellationToken: cancellationToken,
                capture: false,
                fileName: "dotnet",
                workingDirectory: root
            );

            // A class that failed or executed nothing is a failed check; every class runs, so one CI run names each.
            if (run.ExitCode != 0) { failures.Add(item: $"{project}.{testClass} exited with code {run.ExitCode}."); }
        }
        if (failures.Count != 0) {
            Console.Error.WriteLine(value: $"{failures.Count} of {WorldTests.Length} world test classes failed:");
            foreach (var failure in failures) { Console.Error.WriteLine(value: $"  {failure}"); }
            return CliExit.Failed;
        }
        Console.WriteLine(value: $"Verified {WorldTests.Length} compiled world test classes.");
        return CliExit.Success;
    }

    // The sets `test` runs: every archived test assembly (all, sharded), or the compiled world classes (world).
    private const string AllSet = "all";
    private const string WorldSet = "world";

    public static Command Create() {
        var capture = new Command(
            description: "Archive every compiled Release output with its source identity, and stage the outputs later jobs upload (Windows).",
            name: "capture"
        );
        var restore = new Command(
            description: "Extract this commit's archive into place without compiling.",
            name: "restore"
        );
        var shardOption = CliOptions.Count(defaultValue: 0, description: "The zero-based shard of the archived manifest to run, below --shards.", minimum: 0, name: "--shard");
        var shardsOption = CliOptions.Count(defaultValue: 1, description: "The number of shards the archived manifest splits into, dealt round-robin in ordinal order.", minimum: 1, name: "--shards");
        var setOption = new Option<string>(name: "--set") { DefaultValueFactory = static _ => AllSet, Description = "What runs: all, every archived test assembly through the producer's manifest (sharded by --shard and --shards); or world, the compiled world authentication and recovery classes capture copied, which run on Linux." };

        setOption.AcceptOnlyFromAmong(AllSet, WorldSet);
        var test = new Command(
            description: "Run the archived test assemblies through the producer's manifest, one shard of it, or the compiled world classes.",
            name: "test"
        ) { shardOption, shardsOption, setOption };
        var command = new Command(
            description: "Capture, restore, and test the compiled Release outputs of one build.",
            name: "artifacts"
        ) { capture, restore, test };

        capture.Detail(detail: """
            Writes artifacts/compiled-windows.zip: every src/ and tests/ project's bin/Release output, with source.json (the
            commit, configuration, platform, architecture, the evaluated test assemblies and the hard-linked copies) as its
            first entry. Beside the archive it stages what later jobs upload: artifacts/runtime/source.json (the payloads'
            source identity), artifacts/batteries/{hgb,agb,hgd} (the emulator Post projects' outputs), and
            artifacts/world-tests (the test projects `test --set world` runs). Refuses a tree whose tracked sources changed.
            """);
        test.Detail(detail: """
            --set all runs every archived test assembly of the manifest's --shard of --shards, two at a time, with the CPU
            selection and without the laws that read a build tree, each writing its TRX report under artifacts/test-results;
            every assembly runs whatever another one did. --set world runs each compiled world class capture copied, writing
            its report under artifacts/world-test-results; a class whose every test skipped fails.

            Exit codes: 0 every selected assembly or class passed; 1 one failed or executed nothing; 2 a refusal (an archive
            of another commit or platform, a shard outside --shards, --shard with --set world, a results directory in use).
            """);
        test.Validators.Add(item: result => {
            if (string.Equals(a: result.GetValue(option: setOption), b: WorldSet, comparisonType: StringComparison.Ordinal) && ((result.GetValue(option: shardOption) != 0) || (result.GetValue(option: shardsOption) != 1))) {
                result.AddError(errorMessage: "--set world runs the world classes whole, so it takes no --shard or --shards.");
            }
        });
        capture.SetAction(action: (_, cancellationToken) => CaptureAsync(cancellationToken: cancellationToken));
        restore.SetAction(action: (_, cancellationToken) => RestoreAsync(cancellationToken: cancellationToken));
        test.SetAction(action: (parseResult, cancellationToken) => (string.Equals(a: parseResult.GetValue(option: setOption), b: WorldSet, comparisonType: StringComparison.Ordinal)
            ? TestWorldAsync(cancellationToken: cancellationToken)
            : TestArchiveAsync(
                cancellationToken: cancellationToken,
                shard: parseResult.GetValue(option: shardOption),
                shards: parseResult.GetValue(option: shardsOption)
            )));
        return command;
    }
}
