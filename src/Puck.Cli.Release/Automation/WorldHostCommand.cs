using System.CommandLine;
using System.Formats.Tar;
using System.IO.Compression;
using Puck.Abstractions;
using Puck.Assets;
using Puck.World;

namespace Puck.Cli.Automation;

/// <summary>The <c>world host</c> verbs: build a host release, and the programs a hosting machine runs from the release it
/// installed (its bootstrap, its services and the guest commands a deploying controller sends it). A server is a World
/// configured to host: the machine installs its release from a signed channel through the same installer and update
/// chain a player's machine uses, and systemd runs the installed CLI directly.</summary>
public static class WorldHostCommand {
    private const string Verb = "world host build";
    // The TLS front: Caddy's official Linux release, pinned by the archive's SHA-256. Its SHA-512 matches the checksum
    // file Caddy publishes with the release (caddy_2.11.7_checksums.txt).
    private const string TlsFrontUrl = "https://github.com/caddyserver/caddy/releases/download/v2.11.7/caddy_2.11.7_linux_amd64.tar.gz";
    private const string TlsFrontSha256 = "727b91701a392de6ebc5027509f548bf39979e5216340d0faed8fa5e69c84f8b";

    /// <summary>Creates the <c>world host</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() => new(description: "Build a host release, and run the programs a hosting machine runs from one: its bootstrap, its services and its guest commands.", name: "host") {
        Build(), Fetch(), Install(), Serve(), Tls(), Guard(), Probe(), Request(),
    };

    private static Command Build() {
        var package = new Argument<string>(name: "package") { Description = "The primary world's asset package folder (worlds/official)." };
        var output = CliOptions.Output(description: "The host release folder; it must be missing or empty.", required: true);
        var extensions = new Option<string[]>(name: "--extension") { AllowMultipleArgumentsPerToken = true, Description = "A world extension project installed into extensions/<name>/, such as src/Puck.World.Azure for a deployment's store, sign-in and telemetry. Repeatable." };
        var tlsFront = new Option<bool>(name: "--tls-front") { Description = "Carry the TLS front (Caddy, pinned by its archive's digest) at tls/caddy, for a deployment that exposes the hosted MCP front." };
        var command = new Command(description: "Assemble a host release folder for this machine's runtime: the CLI (which carries the silo) published self-contained, its launcher, the packages the primary world reads with its composed hosted documents, and the named world extensions. `puck publish --channel server` turns it into a release.", name: "build") {
            package, output, extensions, tlsFront,
        };

        command.SetAction(action: parse => RunBuild(
            extensions: (parse.GetValue(option: extensions) ?? []),
            output: Path.GetFullPath(path: parse.GetRequiredValue(option: output)),
            package: Path.GetFullPath(path: parse.GetRequiredValue(argument: package)),
            tlsFront: parse.GetValue(option: tlsFront)
        ));
        return command;
    }
    private static int RunBuild(string package, string output, IReadOnlyList<string> extensions, bool tlsFront) {
        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repository)) { return 2; }
        if (!Directory.Exists(path: package)) { return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: package), why: "is not an asset package folder."); }
        if (Directory.Exists(path: output) && Directory.EnumerateFileSystemEntries(path: output).Any()) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: output), why: "is not empty.");
        }
        if (tlsFront && (System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier != "linux-x64")) {
            return CliExit.Refuse(verb: Verb, what: "--tls-front", why: "carries the linux-x64 front, and this machine's runtime is another.");
        }
        if (!WorldPrepareCommand.TryResolvePrimary(entry: out var entry, primary: package, reason: out var refusal)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: package), why: refusal);
        }
        // The hosted documents land in the primary package's directory (WorldHostLayout.DocumentDirectory), so the
        // entry sits at that package's root, and the packages stand side by side in the directory that is the tree.
        if (!WorldPackageManifest.TryFindRoot(manifest: out _, path: entry, root: out var packageRoot) ||
            !PuckPaths.Comparer.Equals(x: Path.TrimEndingDirectorySeparator(path: PuckPaths.Normalize(path: packageRoot)), y: Path.TrimEndingDirectorySeparator(path: PuckPaths.Normalize(path: Path.GetDirectoryName(path: entry)!)))) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: package), why: "is not an asset package whose entry stands at its root, which a host release ships its documents beside.");
        }

        var tree = Path.GetDirectoryName(path: Path.TrimEndingDirectorySeparator(path: packageRoot))!;

        _ = Directory.CreateDirectory(path: output);
        try {
            // The composition names what the release ships, as it does for a player build.
            var composed = WorldPrepareCommand.Compose(primary: entry);
            var shipment = WorldShipment.Of(composed: composed, tree: tree);

            Console.WriteLine(value: $"{Verb}: publishing the CLI self-contained for {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}.");
            _ = CliProcess.RunCheckedAsync(
                arguments: [.. CliProjectBuild.Arguments(project: Path.Combine(path1: repository, path2: "src/Puck.Cli/Puck.Cli.csproj"), publish: true),
                    "-p:PuckSelfContained=true", "-p:DebugType=none", "-p:PublishDocumentationFile=false", "-p:PublishReferencesDocumentationFiles=false", "-o", output],
                fileName: "dotnet",
                timeout: WorldPlayerCommand.BuildTimeout,
                workingDirectory: repository
            ).GetAwaiter().GetResult();
            WorldPlayerCommand.PublishLauncher(output: output, repository: repository, verb: Verb);
            foreach (var extension in extensions) { _ = WorldPlayerCommand.PublishExtension(output: output, project: extension, repository: repository, verb: Verb); }

            // The packages the composition read stand in their authored layout, and the hosted documents join the primary
            // package's directory: the documents' machine content paths resolve beside it, as they do in the repository.
            shipment.Lay(destination: Path.Combine(path1: output, path2: WorldHostLayout.WorldsDirectory), tree: tree, verb: Verb);
            WorldPrepareCommand.WriteDocuments(composed: composed, output: Path.Combine(path1: output, path2: WorldHostLayout.DocumentDirectory(primary: package)));
            // The silo reads its prewarmed products from the shipping directory beside the executable; it presents nothing,
            // so it carries no map's ground.
            PlayerDerivedProducts.Prepare(output: output, agbBios: composed.Needs.AgbBios, guests: [.. composed.Needs.Guests], maps: []);
            WorldPrepareCommand.PrepareShading(output: output, sets: composed.ShadeSets);
            if (tlsFront && OperatingSystem.IsLinux()) { FetchTlsFront(output: output); }
        } catch (Exception exception) when ((exception is InvalidOperationException or IOException or HttpRequestException or InvalidDataException)) {
            Console.Error.WriteLine(value: $"{Verb}: {exception.Message}");
            return 1;
        }
        Console.WriteLine(value: $"{Verb}: {CliPaths.ToDisplay(fullPath: output)} holds the host release.");
        return 0;
    }
    [System.Runtime.Versioning.SupportedOSPlatform(platformName: "linux")]
    private static void FetchTlsFront(string output) {
        Console.WriteLine(value: $"{Verb}: fetching the TLS front from {TlsFrontUrl}.");
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(minutes: 5) };
        var archive = Puck.Abstractions.Retry.RetryAsync(action: () => client.GetByteArrayAsync(requestUri: TlsFrontUrl), attempts: 6, delay: TimeSpan.FromSeconds(seconds: 10),
            retryable: static exception => (exception is HttpRequestException or TaskCanceledException)).GetAwaiter().GetResult();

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
    private static Command Fetch() {
        var tree = new Argument<string>(name: "tree") { Description = "The signed release tree (`puck channel push` signed its server channel)." };
        var to = new Option<string>(name: "--to") { Description = "The install root.", Required = true };
        var source = new Option<string?>(name: "--source") { Description = "The address the tree is published at; absent, the tree itself." };
        var command = new Command(description: "Install a signed host release's payload for this machine's runtime into an install root exactly as a hosting machine does: the installer the release carries, fetched by its pin, installs the release's signed manifest by its pin. Prints the installed version's directory.", name: "fetch") { tree, to, source };

        command.SetAction(action: async (parse, token) => {
            var root = Path.GetFullPath(path: parse.GetRequiredValue(argument: tree));

            try {
                var release = WorldHostRelease.FromTree(rid: System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier, source: ((parse.GetValue(option: source) is { } address) ? (Puck.Launcher.Release.ChannelSubscription.IsHttpSource(source: address) ? address : Path.GetFullPath(path: address)) : root), tree: root);

                Console.Out.WriteLine(value: await release.InstallAsync(cancellationToken: token, installRoot: parse.GetRequiredValue(option: to)).ConfigureAwait(continueOnCapturedContext: false));
                return 0;
            } catch (Exception exception) when ((exception is IOException or InvalidDataException or InvalidOperationException or HttpRequestException or UnauthorizedAccessException)) {
                Console.Error.WriteLine(value: $"world host fetch: {exception.Message}");
                return 1;
            }
        });
        return command;
    }
    private static Command Install() {
        var command = new Command(description: $"A hosting machine's bootstrap, run as root from the version its installer installed under {WorldHostLayout.InstallRoot}, with the protected bootstrap (base64 JSON) on standard input: read the retained inputs it pins, check the boot guard under the release lock, write the configuration and credentials, start the sandboxed units and wait for private health (and the TLS front). Exit 0 the candidate is ready, 1 refused or not ready.", name: "install");

        command.SetAction(action: async (parse, token) => {
            if (!OperatingSystem.IsLinux()) { return CliExit.Refuse(verb: "world host install", what: "this machine", why: "is not Linux; a hosting machine runs its units under systemd."); }
            try {
                var encoded = (await Console.In.ReadToEndAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false)).Trim();

                return await WorldHostInstall.RunAsync(bootstrap: WorldHostBootstrap.Decode(value: encoded), cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);
            } catch (Exception exception) when ((exception is not OperationCanceledException)) {
                Console.Error.WriteLine(value: $"world host install refused: {exception.Message}");
                return 1;
            }
        });
        return command;
    }
    private static Command Serve() {
        var silo = new Option<string>(name: "--silo") { Description = "The silo document.", Required = true };
        var mcp = new Option<string?>(name: "--mcp") { Description = "The remote MCP configuration, for a host that exposes the MCP front." };
        var extensions = new Option<string?>(name: "--extensions-dir") { Description = "The one extensions directory to search; absent, the release's own." };
        var command = new Command(description: "Run the silo a hosting machine serves, with its installed world extensions; its unit runs this.", name: "serve") { silo, mcp, extensions };

        command.SetAction(action: (parse, token) => Puck.World.Silo.WorldSiloApplication.RunAsync(cancellationToken: token, args: [
            "--silo", parse.GetRequiredValue(option: silo),
            .. ((parse.GetValue(option: mcp) is { } http) ? (string[])["--mcp", http] : []),
            .. ((parse.GetValue(option: extensions) is { } directory) ? (string[])["--extensions-dir", directory] : []),
        ]));
        return command;
    }
    private static Command Tls() {
        var machine = new Option<string>(name: "--machine") { Description = "The machine record.", Required = true };
        var command = new Command(description: "Keep the MCP front's TLS state in the owner's store, and report readiness to systemd once the front may start; its unit runs this.", name: "tls") { machine };

        command.SetAction(action: async (parse, token) => {
            if (!OperatingSystem.IsLinux()) { return CliExit.Refuse(verb: "world host tls", what: "this machine", why: "is not Linux."); }
            try {
                await WorldHostTlsKeeper.RunAsync(cancellationToken: token, machinePath: parse.GetRequiredValue(option: machine)).ConfigureAwait(continueOnCapturedContext: false);
            } catch (OperationCanceledException) { }
            return 0;
        });
        return command;
    }
    private static Command Guard() {
        var request = new Argument<string>(name: "request") { Description = "The base64 JSON guard request." };
        var command = new Command(description: $"Refuse a delayed effect whose release operation is no longer current; the caller holds {WorldHostLayout.ReleaseLock}. Exit 0 the effect may run, 1 refused.", name: "guard") { request };

        command.SetAction(action: async (parse, token) => {
            try {
                return await WorldHostGuest.GuardAsync(cancellationToken: token, request: parse.GetRequiredValue(argument: request)).ConfigureAwait(continueOnCapturedContext: false);
            } catch (Exception exception) when ((exception is not OperationCanceledException)) {
                Console.Error.WriteLine(value: $"world release guest guard refused: {exception.Message}");
                return 1;
            }
        });
        return command;
    }
    private static Command Probe() {
        var command = new Command(description: "Print the machine's engine, whether its silo runs, its release status and its private health as one JSON object.", name: "probe");

        command.SetAction(action: (parse, token) => WorldHostGuest.ProbeAsync(cancellationToken: token));
        return command;
    }
    private static Command Request() {
        var method = new Argument<string>(name: "method") { Description = "The HTTP method." };
        var path = new Argument<string>(name: "path") { Description = "The release-control route." };
        var timeout = CliOptions.Count(defaultValue: 30, description: "Seconds the request may take, 1 to 3600.", maximum: 3600, minimum: 1, name: "--timeout-seconds");
        var command = new Command(description: "Send one release-control request to the silo on loopback and print its body; a refusal's body goes to standard error. Exit 0 success, 1 failure.", name: "request") { method, path, timeout };

        command.SetAction(action: (parse, token) => WorldHostGuest.RequestAsync(cancellationToken: token, method: parse.GetRequiredValue(argument: method), path: parse.GetRequiredValue(argument: path), timeoutSeconds: parse.GetValue(option: timeout)));
        return command;
    }
}
