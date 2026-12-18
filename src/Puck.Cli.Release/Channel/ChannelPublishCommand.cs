using System.CommandLine;

using Puck.Assets.Documents;
using Puck.Launcher.Release;

namespace Puck.Cli.Channel;

/// <summary><c>puck channel publish</c>: walks assembled folders (a host release, or every platform's player folder) into one
/// <c>puck.release.manifest.v1</c> and writes it, canonical and unsigned, with the payload objects into a release-source tree
/// shaped exactly as <see cref="DirectoryReleaseSource"/> reads it. Signing and upload belong to <c>puck channel push</c>,
/// which holds the root key through a key custody and writes the tree to a host.</summary>
public static class ChannelPublishCommand {
    private const string Verb = "channel publish";

    /// <summary>Writes assembled folders as one release's unsigned tree, after checking that player builds among them are one
    /// release (<see cref="PlayerRelease"/>).</summary>
    /// <param name="manifest">The release, its payloads empty.</param>
    /// <param name="inputs">Each runtime with the folder assembled for it.</param>
    /// <param name="outputRoot">The tree's root.</param>
    /// <param name="verb">The verb narrating the publish.</param>
    /// <param name="excludes">Paths left out of every payload, besides what a player folder never ships.</param>
    /// <returns>The verb's exit code.</returns>
    public static int Publish(ReleaseManifest manifest, IReadOnlyList<(string Rid, string Input)> inputs, string outputRoot, string verb, IReadOnlyList<string>? excludes = null) {
        var excluded = (excludes ?? []).Select(selector: static path => path.Replace(oldChar: '\\', newChar: '/').Trim('/')).Where(predicate: static path => path.Length > 0).ToArray();
        CanonicalDocument<ReleaseManifest> canonical;

        try {
            var payloads = new List<ReleasePayload>();

            foreach (var (rid, input) in inputs) {
                var ships = Ships(input: input, rid: rid);

                payloads.AddRange(collection: new DirectoryReleaseSource(root: outputRoot).Publish(include: relative => (ships(arg: relative) && !excluded.Any(predicate: prefix => Under(path: relative, prefix: prefix))), inputs: [(rid, input)], manifest: manifest, pack: true).Payloads);
            }
            manifest = (manifest with { Payloads = payloads });
            if (PlayerRelease.Refuse(manifest: manifest, tree: outputRoot) is { } refusal) {
                // What was written meanwhile is not a release; a reader must not find it.
                File.Delete(path: Path.Combine(path1: outputRoot, path2: manifest.Channel, path3: ChannelSubscription.ManifestFileName));
                Console.Error.WriteLine(value: $"puck {verb}: {manifest.App} {manifest.Channel} {manifest.Version} is refused: {refusal}.");
                return CliExit.Failed;
            }
            canonical = ReleaseCanonicalizer.Canonicalize(document: manifest);
            Puck.Confinement.AtomicFile.WriteAllBytes(bytes: canonical.Bytes, path: Path.Combine(path1: outputRoot, path2: manifest.Channel, path3: ChannelSubscription.ManifestFileName));
        } catch (Exception exception) when ((exception is DocumentValidationException or IOException or UnauthorizedAccessException)) {
            return CliExit.Refuse(verb: verb, what: $"{manifest.App} {manifest.Channel} {manifest.Version}", why: exception.Message);
        }
        foreach (var payload in manifest.Payloads) {
            Console.Out.WriteLine(value: string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{verb}: {manifest.App} {manifest.Channel} {manifest.Version} {payload.Rid}: {payload.Files.Count} files, {(payload.Files.Sum(selector: static file => file.Size) / 1e6):F1} MB installed, {(payload.Files.DistinctBy(keySelector: static file => file.Hash).Sum(selector: static file => (file.Packed?.Size ?? file.Size)) / 1e6):F1} MB to download."));
        }
        Console.Out.WriteLine(value: $"{verb}: wrote the unsigned release (hash {canonical.Hash}) to {CliPaths.ToDisplay(fullPath: outputRoot)}.");
        return CliExit.Success;
    }
    private static bool Under(string path, string prefix) => (string.Equals(a: path, b: prefix, comparisonType: StringComparison.Ordinal) || path.StartsWith(value: (prefix + "/"), comparisonType: StringComparison.Ordinal));
    // What an assembled folder ships. A host release ships all of it. A player folder keeps its producer's logs and
    // intermediates to itself, and of its caches ships the ones every machine reads alike and the meshes of the one backend
    // the platform's players draw with: a driver's pipelines are its own adapter's, and another backend's meshes are the
    // largest thing a player would download and never use.
    private static Func<string, bool> Ships(string input, string rid) {
        if (!PlayerBuildLayout.TryReadComplete(folder: input, record: out _, why: out _)) { return static _ => true; }

        var backend = Puck.World.WorldBackendTokens.Token(backend: Puck.Cli.Assemble.PlayerAssembly.BackendOf(rid: rid));
        var meshes = (ChannelCachesCommand.TryIdentity(backend: backend, folder: input, identity: out var identity, why: out var why)
            ? Puck.Abstractions.PuckPaths.Relative(path: ChannelCachesCommand.SetDirectory(folder: input, identity: identity), relativeTo: input)
            : throw new IOException(message: $"{CliPaths.ToDisplay(fullPath: input)} {why}"));
        string[] caches = [$"{PlayerBuildLayout.CacheDirectoryName}/derived", $"{PlayerBuildLayout.CacheDirectoryName}/compiled-worlds", $"{PlayerBuildLayout.CacheDirectoryName}/compilations", meshes];

        return path => (Under(path: path, prefix: PlayerBuildLayout.CacheDirectoryName)
            ? caches.Any(predicate: prefix => Under(path: path, prefix: prefix))
            : (!Under(path: path, prefix: PlayerBuildLayout.LogsDirectoryName) && !Under(path: path, prefix: "player-caches")));
    }
    public static Command Create() {
        var appOption = new Option<string>(name: "--app") { Description = "The application id (e.g. puck.world).", Required = true };
        var channelOption = new Option<string>(name: "--channel") { Description = "The release channel (e.g. stable).", Required = true };
        var inputOption = new Option<string[]>(name: "--input") { Description = "The assembled folder of the --rid at the same place in the command line. Repeatable, one for each --rid.", Required = true };
        var minimumSupportedOption = new Option<string?>(name: "--minimum-supported") { Description = "The oldest version this release upgrades from. Absent leaves no floor." };
        var notesOption = new Option<string?>(name: "--notes") { Description = "The release notes. Absent leaves them unauthored." };
        var outputOption = CliOptions.Output(
            description: "The release-source tree's root, created if missing.",
            required: true
        );
        var ridOption = new Option<string[]>(name: "--rid") { Description = "The .NET runtime identifier a payload targets (e.g. win-x64). Repeatable; a player release needs every platform at once.", Required = true };
        var rolloutPercentOption = CliOptions.Count(defaultValue: 100, description: "The percentage of clients this release rolls out to, 0 to 100.", maximum: 100, minimum: 0, name: "--rollout-percent");
        var stateGenerationOption = CliOptions.Count(defaultValue: 0, description: "The state generation this release's payload reads and writes.", minimum: 0, name: "--state-generation");
        var versionOption = new Option<string>(name: "--release-version") { Description = "The release's semantic version.", Required = true };
        var excludeOption = new Option<string[]>(name: "--exclude") { AllowMultipleArgumentsPerToken = true, Description = "A path under --input, a file or a directory, every payload leaves out, besides what a player folder never ships. Repeatable." };
        var command = new Command(
            description: "Write an unsigned puck.release.manifest.v1 release-source tree from assembled folders, one for each runtime.",
            name: "publish"
        ) { appOption, channelOption, inputOption, minimumSupportedOption, notesOption, outputOption, ridOption, rolloutPercentOption, stateGenerationOption, versionOption, excludeOption };

        command.Detail(detail: """
            Writes <output>/<channel>/manifest.json (canonical, UNSIGNED: Signature is null) and every payload file under
            <output>/objects/sha256/<hex[0..2]>/<hex64>. A DirectoryReleaseSource rooted at <output> reads this tree as-is;
            `puck channel push` signs it and writes it to a host. A file that shrinks by a tenth or more is stored
            compressed, and the manifest names both. Player folders are refused unless they are one release: every platform,
            from the same sources, shipping the same worlds. `puck channel release` makes such a release whole.

            Exit codes: 0 wrote the tree; 1 the player folders are not one release; 2 an unreadable or unwritable path, or a manifest that does not validate.
            """);

        command.SetAction(action: parseResult => {
            var rids = parseResult.GetRequiredValue(option: ridOption);
            var folders = parseResult.GetRequiredValue(option: inputOption);

            if (rids.Length != folders.Length) { return CliExit.Refuse(verb: Verb, what: $"{rids.Length} --rid and {folders.Length} --input", why: "do not pair up: name one folder for each runtime, in the same order."); }
            if (folders.FirstOrDefault(predicate: static folder => !Directory.Exists(path: folder)) is { } absent) { return CliExit.Refuse(verb: Verb, what: $"--input {absent}", why: "does not exist."); }
            return Publish(
                excludes: parseResult.GetValue(option: excludeOption),
                inputs: [.. rids.Zip(second: folders.Select(selector: Path.GetFullPath))],
                manifest: new ReleaseManifest(
                    App: parseResult.GetRequiredValue(option: appOption),
                    Channel: parseResult.GetRequiredValue(option: channelOption),
                    MinimumSupported: parseResult.GetValue(option: minimumSupportedOption),
                    Notes: parseResult.GetValue(option: notesOption),
                    Payloads: [],
                    Revoked: null,
                    Rollout: new ReleaseRollout(Percent: parseResult.GetRequiredValue(option: rolloutPercentOption)),
                    Schema: ReleaseManifest.CurrentSchema,
                    Signature: null,
                    StateGeneration: parseResult.GetRequiredValue(option: stateGenerationOption),
                    Version: parseResult.GetRequiredValue(option: versionOption)
                ),
                outputRoot: Path.GetFullPath(path: parseResult.GetRequiredValue(option: outputOption)),
                verb: Verb
            );
        });

        return command;
    }
}
