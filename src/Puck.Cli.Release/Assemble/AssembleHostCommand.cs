using System.CommandLine;
using System.Formats.Tar;
using System.IO.Compression;
using Puck.Abstractions;
using Puck.Assets;
using Puck.Cli.Automation;
using Puck.World;

namespace Puck.Cli.Assemble;

/// <summary><c>puck assemble host</c>: assembles a host release folder, the release a hosting machine installs from its
/// signed server channel and runs with <c>puck silo</c>: the CLI (which carries the silo) published self-contained, its
/// launcher, the packages the primary world reads with its composed hosted documents beside the primary package, and the
/// named world extensions. A server is a World configured to host, so its worlds are assembled as every World folder's
/// are (<see cref="WorldAssembly"/>).</summary>
public static class AssembleHostCommand {
    private const string Verb = "assemble host";
    // The TLS front: Caddy's official Linux release, pinned by the archive's SHA-256. Its SHA-512 matches the checksum
    // file Caddy publishes with the release (caddy_2.11.7_checksums.txt).
    private const string TlsFrontUrl = "https://github.com/caddyserver/caddy/releases/download/v2.11.7/caddy_2.11.7_linux_amd64.tar.gz";
    private const string TlsFrontSha256 = "727b91701a392de6ebc5027509f548bf39979e5216340d0faed8fa5e69c84f8b";

    /// <summary>Creates the <c>assemble host</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() {
        var package = new Argument<string>(name: "package") { Description = "The primary world's asset package folder (worlds/official)." };
        var output = CliOptions.Output(description: "The host release folder; it must be missing or empty.", required: true);
        var extensions = new Option<string[]>(name: "--extension") { AllowMultipleArgumentsPerToken = true, Description = "A world extension project installed into extensions/<name>/, such as src/Puck.World.Azure for a deployment's store, sign-in and telemetry. Repeatable." };
        var tlsFront = new Option<bool>(name: "--tls-front") { Description = "Carry the TLS front (Caddy, pinned by its archive's digest) at tls/caddy, for a deployment that exposes the hosted MCP front." };
        var wait = HeavyLease.WaitOption();
        var command = new Command(description: "Assemble a host release folder for this machine's runtime: the CLI (which carries the silo) published self-contained, its launcher, the packages the primary world reads with its composed hosted documents, and the named world extensions.", name: "host") {
            package, output, extensions, tlsFront, wait,
        };

        command.Detail(detail: """
            Publishes the CLI self-contained with its launcher and each --extension, assembles the primary world's packages
            into worlds/ as `puck assemble worlds` does, writes the composed hosted documents into the primary package's
            directory (where the silo's documentDirectory names them), and prewarms the derived products they reference
            beside the executable; a silo presents nothing, so no map's ground. --tls-front fetches the pinned Caddy archive
            (linux-x64 only). The build work runs under the heavy lease. `puck channel publish --channel server` turns the
            folder into a release, and a hosting machine installs it with `puck channel install` and runs it with `puck
            silo`.

            Exit codes: 0 the folder holds the host release; 1 a publish, a composition or a compile failed, or the TLS
            front did not fetch or match its pin; 2 a refusal (not a package whose entry stands at its root, an output that
            is not empty, --tls-front on another runtime, the lease not granted within --wait).
            """);
        command.SetAction(action: (parse, cancellationToken) => RunAsync(
            cancellationToken: cancellationToken,
            extensions: (parse.GetValue(option: extensions) ?? []),
            output: Path.GetFullPath(path: parse.GetRequiredValue(option: output)),
            package: Path.GetFullPath(path: parse.GetRequiredValue(argument: package)),
            tlsFront: parse.GetValue(option: tlsFront),
            waitSeconds: parse.GetValue(option: wait)
        ));
        return command;
    }
    private static async Task<int> RunAsync(string package, string output, IReadOnlyList<string> extensions, bool tlsFront, int waitSeconds, CancellationToken cancellationToken) {
        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repository)) { return CliExit.Refused; }
        if (!Directory.Exists(path: package)) { return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: package), why: "is not an asset package folder."); }
        if (Directory.Exists(path: output) && Directory.EnumerateFileSystemEntries(path: output).Any()) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: output), why: "is not empty.");
        }
        if (tlsFront && (System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier != "linux-x64")) {
            return CliExit.Refuse(verb: Verb, what: "--tls-front", why: "carries the linux-x64 front, and this machine's runtime is another.");
        }
        if (!ComposedWorlds.TryResolvePrimary(entry: out var entry, primary: package, reason: out var refusal)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: package), why: refusal);
        }
        // The hosted documents land in the primary package's directory (WorldHostLayout.DocumentDirectory), so the
        // entry sits at that package's root, and the packages stand side by side in the directory that is the tree.
        if (!WorldPackageManifest.TryFindRoot(manifest: out _, path: entry, root: out var packageRoot) ||
            !PuckPaths.Comparer.Equals(x: Path.TrimEndingDirectorySeparator(path: PuckPaths.Normalize(path: packageRoot)), y: Path.TrimEndingDirectorySeparator(path: PuckPaths.Normalize(path: Path.GetDirectoryName(path: entry)!)))) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: package), why: "is not an asset package whose entry stands at its root, which a host release ships its documents beside.");
        }
        // The composition names what the release ships, as it does for every assembled folder; it is planned before the
        // lease is waited for, so a world that does not compose is reported at once.
        WorldAssembly.Plan plan;

        try {
            if (!WorldAssembly.TryPlan(entries: [package], plan: out var planned, refusal: out var unplanned, tree: Path.GetDirectoryName(path: Path.TrimEndingDirectorySeparator(path: packageRoot)))) {
                return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: package), why: unplanned);
            }
            plan = planned;
        } catch (InvalidDataException exception) {
            Console.Error.WriteLine(value: $"puck {Verb}: {exception.Message}");
            return CliExit.Failed;
        }
        if (!AssembleLease.TryHold(cancellationToken: cancellationToken, hold: out var hold, verb: Verb, waitSeconds: waitSeconds)) {
            return CliExit.Refused;
        }

        using (hold) {
            _ = Directory.CreateDirectory(path: output);
            try {
                Console.WriteLine(value: $"{Verb}: publishing the CLI self-contained for {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}.");
                await AssemblePublish.ProjectAsync(
                    cancellationToken: cancellationToken,
                    output: output,
                    project: "src/Puck.Cli/Puck.Cli.csproj",
                    properties: ["-p:DebugType=none", "-p:PublishDocumentationFile=false", "-p:PublishReferencesDocumentationFiles=false"],
                    repository: repository
                ).ConfigureAwait(continueOnCapturedContext: false);
                await AssemblePublish.LauncherAsync(cancellationToken: cancellationToken, output: output, repository: repository, verb: Verb).ConfigureAwait(continueOnCapturedContext: false);
                foreach (var extension in extensions) {
                    _ = await AssemblePublish.ExtensionAsync(cancellationToken: cancellationToken, output: output, project: extension, repository: repository, verb: Verb).ConfigureAwait(continueOnCapturedContext: false);
                }

                // The packages the composition read stand in their authored layout, and the hosted documents join the
                // primary package's directory: the documents' machine content paths resolve beside it, as they do in the
                // repository. The silo reads its prewarmed products from the shipping directory beside the executable; it
                // presents nothing, so it carries no map's ground.
                plan.Lay(folder: output, verb: Verb);
                ComposedWorlds.WriteDocuments(composed: plan.Compositions[0], output: Path.Combine(path1: output, path2: WorldHostLayout.DocumentDirectory(primary: package)));
                plan.Prewarm(folder: output, maps: false);
                if (tlsFront && OperatingSystem.IsLinux()) { await FetchTlsFrontAsync(cancellationToken: cancellationToken, output: output).ConfigureAwait(continueOnCapturedContext: false); }
            } catch (Exception exception) when ((exception is InvalidOperationException or IOException or HttpRequestException or InvalidDataException)) {
                Console.Error.WriteLine(value: $"puck {Verb}: {exception.Message}");
                return CliExit.Failed;
            }
        }
        Console.WriteLine(value: $"{Verb}: {CliPaths.ToDisplay(fullPath: output)} holds the host release.");
        return CliExit.Success;
    }
    [System.Runtime.Versioning.SupportedOSPlatform(platformName: "linux")]
    private static async Task FetchTlsFrontAsync(string output, CancellationToken cancellationToken) {
        Console.WriteLine(value: $"{Verb}: fetching the TLS front from {TlsFrontUrl}.");
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(minutes: 5) };
        var archive = await Puck.Abstractions.Retry.RetryAsync(action: () => client.GetByteArrayAsync(cancellationToken: cancellationToken, requestUri: TlsFrontUrl), attempts: 6, delay: TimeSpan.FromSeconds(seconds: 10),
            retryable: static exception => (exception is HttpRequestException or TaskCanceledException)).ConfigureAwait(continueOnCapturedContext: false);

        if (ContentPin.Compute(content: archive).Hex != TlsFrontSha256) { throw new InvalidDataException(message: $"{TlsFrontUrl} does not match its pinned digest."); }
        using var tar = new TarReader(archiveStream: new GZipStream(mode: CompressionMode.Decompress, stream: new MemoryStream(buffer: archive)));

        while (tar.GetNextEntry() is { } entry) {
            if (entry.Name != "caddy") { continue; }
            var path = Path.Combine(path1: output, path2: WorldHostLayout.TlsFrontExecutable);

            _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: path)!);
            entry.ExtractToFile(destinationFileName: path, overwrite: false);
            File.SetUnixFileMode(mode: UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute, path: path);
            return;
        }
        throw new InvalidDataException(message: $"{TlsFrontUrl} holds no caddy executable.");
    }
}
