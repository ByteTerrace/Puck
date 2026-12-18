using System.CommandLine;
using System.Text.Json;
using Puck.Assets.Documents;
using Puck.Launcher.Release;

namespace Puck.Cli.Channel;

/// <summary><c>puck channel</c>: the one home of release-channel trees. <c>release</c> makes a player release for every
/// platform from this checkout; <c>publish</c> writes an unsigned tree from assembled folders; <c>push</c> signs the release a tree holds with a channel host's root key and writes the tree through
/// that host, objects it lacks first and the manifest last, so consumers following the channel (the installer, a World
/// running from an install) see the release only once every file it names is there; <c>install</c> installs a signed host
/// release as a hosting machine does; <c>serve</c> serves a tree over HTTP, to this machine or its network; <c>rehearse</c> takes a release through every scenario a
/// player meets; <c>key</c> reads a
/// channel's root key fingerprint; <c>caches</c> carries baked mesh cache sets through the same store.</summary>
public static class ChannelCommand {
    private const string Verb = "channel push";

    /// <summary>Creates the <c>channel</c> verb.</summary>
    /// <param name="clock">The CLI host's clock, which a cache fetch's wait runs on.</param>
    /// <returns>The verb.</returns>
    public static Command Create(TimeProvider clock) => new(description: "Write, sign, push, install, serve and rehearse release-channel trees and the mesh cache sets they ship.", name: "channel") {
        ChannelReleaseCommand.Create(clock: clock), ChannelPublishCommand.Create(), PushCommand(), ChannelKeyCommand.Create(), ChannelInstallCommand.Create(), ChannelServeCommand.Create(), ChannelRehearseCommand.Create(), ChannelCachesCommand.Create(clock: clock),
    };

    private static Command PushCommand() {
        var tree = new Option<string>(name: "--tree") { Description = "The release-source tree `puck channel publish` wrote; it is signed in place.", Required = true };
        var channel = new Option<string>(name: "--channel") { Description = "The channel whose manifest is signed and pushed.", Required = true };
        var sequence = CliOptions.Count(description: "The manifest's replay sequence: larger than every sequence this root signed for the application before (a CI run number).", minimum: 1UL, name: "--sequence");

        sequence.Required = true;
        var host = new Option<string?>(name: "--host") { Description = "The installed channel host to write to and take the root key from (a deployment provider's, such as azure). Absent with --to, the local directory host; absent otherwise, the single installed host." };
        var to = new Option<string?>(name: "--to") { Description = "Mirror the channel into this directory instead of a provider's host, signed by --signing-key." };
        var key = new Option<string?>(name: "--signing-key") { Description = "With --to: the PKCS#8 root key file, created on first use." };
        var validity = CliOptions.Count(defaultValue: ((int)ReleaseSigner.DefaultValidity.TotalDays), description: "Days the signature verifies; at most the consumers' replay horizon.", maximum: ((int)ReleaseSigner.DefaultValidity.TotalDays), minimum: 1, name: "--validity-days");
        var command = new Command(description: "Sign a channel publish tree's release in place with a channel host's root key and write the tree through the host.", name: "push") {
            tree, channel, sequence, host, to, key, validity,
        };

        command.Detail(detail: """
            Reads <tree>/<channel>/manifest.json (unsigned), signs it with the host's root key (a fresh issuing and
            application key vouched for by the root), and signs the tree in place: it replaces the manifest with the
            signed one, writes the signed manifest as an object of its own under <tree>/objects, and writes
            <tree>/<channel>/trust.json (the root's anchor, which a first install pins). It then writes the tree through
            the host: every object under <tree>/objects the host lacks, the files under <tree>/<channel>/ other than the
            manifest, and the manifest last. To keep an unsigned tree, push a copy.
            Exit codes: 0 pushed, 1 the host refused or failed, 2 a usage error or an unreadable tree.
            """);
        command.SetAction(action: async (parse, cancellationToken) => {
            var root = Path.GetFullPath(path: parse.GetRequiredValue(option: tree));
            var name = parse.GetRequiredValue(option: channel);
            var directory = parse.GetValue(option: to);
            var keyFile = parse.GetValue(option: key);
            ReleaseChannelHost selected;

            if ((directory is not null) && (keyFile is null)) { return CliExit.Refuse(verb: Verb, what: "--to", why: "needs --signing-key, the root key that signs the mirror."); }
            try {
                selected = ReleaseChannelHost.Open(directory: directory, keyFile: keyFile, name: parse.GetValue(option: host));
            } catch (InvalidOperationException exception) {
                return CliExit.Refuse(verb: Verb, what: "--host", why: exception.Message);
            }
            return await PushAsync(cancellationToken: cancellationToken, channel: name, host: selected, sequence: parse.GetRequiredValue(option: sequence), tree: root,
                validity: TimeSpan.FromDays(value: parse.GetValue(option: validity))).ConfigureAwait(continueOnCapturedContext: false);
        });
        return command;
    }

    /// <summary>Signs and pushes a channel's release.</summary>
    /// <param name="tree">The release-source tree's root.</param>
    /// <param name="channel">The channel's name.</param>
    /// <param name="host">The host to write through.</param>
    /// <param name="sequence">The manifest's replay sequence.</param>
    /// <param name="validity">How long the signature verifies.</param>
    /// <param name="cancellationToken">Cancels the push.</param>
    /// <returns>The verb's exit code.</returns>
    public static async Task<int> PushAsync(string tree, string channel, ReleaseChannelHost host, ulong sequence, TimeSpan validity, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(argument: host);
        var manifestPath = Path.Combine(path1: tree, path2: channel, path3: ChannelSubscription.ManifestFileName);
        ReleaseManifest manifest;

        try {
            manifest = (JsonSerializer.Deserialize<ReleaseManifest>(options: DocumentJsonOptions.Shared, utf8Json: File.ReadAllBytes(path: manifestPath)) ?? throw new JsonException(message: "the manifest is empty"));
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or JsonException)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: manifestPath), why: $"is not a release manifest: {exception.Message}");
        }

        // Both are judged before any key is loaded: a release that is not whole, and the official channel while nobody has
        // confirmed its key.
        if (manifest.Channel != channel) { return CliExit.Refuse(verb: Verb, what: $"--channel {channel}", why: $"does not match the manifest's channel '{manifest.Channel}'."); }
        if (PlayerRelease.Refuse(manifest: manifest, tree: tree) is { } unfit) { return CliExit.Refuse(verb: Verb, what: $"{manifest.App} {channel} {manifest.Version}", why: $"is not one release: {unfit}."); }
        if (OfficialRelease.Current.RefuseToPublish(channel: channel, rootKey: OfficialRelease.Current.TrustAnchor.Domain) is { } unconfirmed) { return CliExit.Refuse(verb: Verb, what: $"--channel {channel}", why: $"{unconfirmed}."); }

        var objects = new List<string>();

        foreach (var file in manifest.Payloads.SelectMany(selector: static payload => payload.Files)) {
            var path = Puck.Assets.ContentAddressedStore.ObjectRelativePath(pin: Puck.Assets.ContentPin.Parse(text: (file.Packed?.Hash ?? file.Hash)));

            if (!File.Exists(path: Path.Combine(path1: tree, path2: path))) {
                return CliExit.Refuse(verb: Verb, what: file.Path, why: $"is named by the manifest, but its object {path} is not in the tree.");
            }
            objects.Add(item: path);
        }

        try {
            using var key = await host.LoadSigningKeyAsync(cancellationToken: cancellationToken, create: true).ConfigureAwait(continueOnCapturedContext: false);

            if (OfficialRelease.Current.RefuseToPublish(channel: channel, rootKey: ReleaseSigner.AnchorOf(root: key).Domain) is { } foreign) { return CliExit.Refuse(verb: Verb, what: $"--channel {channel}", why: $"{foreign}."); }

            var signed = ReleaseSigner.Sign(manifest: (manifest with { Signature = null }), root: key, sequence: sequence, validity: validity);

            var signedBytes = JsonSerializer.SerializeToUtf8Bytes(options: DocumentJsonOptions.Shared, value: signed.Manifest);

            Puck.Confinement.AtomicFile.WriteAllBytes(bytes: signedBytes, path: manifestPath);
            // The signed manifest is also an object of its own, so the release stays installable by its pin
            // (PinnedReleaseSource) after the channel's manifest moves on; objects are written before any document.
            var manifestPin = Puck.Assets.ContentPin.Compute(content: signedBytes);
            var manifestObject = Puck.Assets.ContentAddressedStore.ObjectRelativePath(pin: manifestPin);

            Directory.CreateDirectory(path: Path.GetDirectoryName(path: Path.Combine(path1: tree, path2: manifestObject))!);
            File.WriteAllBytes(path: Path.Combine(path1: tree, path2: manifestObject), bytes: signedBytes);
            objects.Add(item: manifestObject);
            Console.Out.WriteLine(value: $"{Verb}: the signed manifest is object {manifestPin} ({signedBytes.Length} bytes).");
            Puck.Confinement.AtomicFile.WriteAllBytes(bytes: ChannelSubscription.SerializeAnchor(anchor: signed.TrustAnchor), path: Path.Combine(path1: tree, path2: channel, path3: ChannelSubscription.TrustFileName));

            var channelDirectory = Path.Combine(path1: tree, path2: channel);

            // The official channel has one known address, so its downloads are files beside its manifest; a server that only
            // knows its address as it is asked writes its own (`channel serve`).
            if (channel == OfficialRelease.Current.Channel) {
                var downloads = new ChannelDownloads(Address: OfficialRelease.Current.Source, Anchor: signed.TrustAnchor, Manifest: signed.Manifest);

                foreach (var name in ((string[])[ChannelDownloads.Page, ChannelDownloads.Shell, ChannelDownloads.PowerShell])) {
                    if (downloads.Write(name: name) is { } download) { Puck.Confinement.AtomicFile.WriteAllText(contents: download.Text, path: Path.Combine(path1: channelDirectory, path2: name)); }
                }
                foreach (var name in ((string[])[ChannelDownloads.Windows, ChannelDownloads.Linux])) {
                    if (downloads.Installer(rid: ChannelDownloads.RuntimeOf(name: name)!) is { } installer) {
                        _ = Puck.Confinement.AtomicFile.CopyIfChanged(destination: Path.Combine(path1: channelDirectory, path2: name), source: Puck.Assets.ContentAddressedStore.ObjectPath(pin: Puck.Assets.ContentPin.Parse(text: installer.Hash), root: tree));
                    }
                }
            }
            var documents = Directory.EnumerateFiles(path: channelDirectory, searchOption: SearchOption.AllDirectories, searchPattern: "*")
                .Select(selector: path => Puck.Abstractions.PuckPaths.Relative(path: path, relativeTo: tree))
                .Where(predicate: path => !path.EndsWith(comparisonType: StringComparison.Ordinal, value: $"/{ChannelSubscription.ManifestFileName}"))
                .Order(comparer: StringComparer.Ordinal)
                .Append(element: $"{channel}/{ChannelSubscription.ManifestFileName}")
                .ToArray();

            Console.Out.WriteLine(value: $"{Verb}: signed {manifest.App} {channel} {manifest.Version} (sequence {sequence}, root key {signed.TrustAnchor.Domain}); writing {objects.Distinct(comparer: StringComparer.Ordinal).Count()} object(s) the host lacks and {documents.Length} document(s) to {host.Describe}.");
            await host.UploadAsync(cancellationToken: cancellationToken, documents: documents, objects: [.. objects.Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal)], tree: tree).ConfigureAwait(continueOnCapturedContext: false);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or System.Security.Cryptography.CryptographicException)) {
            Console.Error.WriteLine(value: $"{Verb}: {exception.Message}");
            return 1;
        }
        Console.Out.WriteLine(value: $"{Verb}: {manifest.App} {channel} {manifest.Version} is published to {host.Describe}.");
        return 0;
    }
}
