using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Puck.Assets;
using Puck.Confinement;
using Puck.Launcher.Release;

namespace Puck.Launcher.Setup;

// Nothing runs against the owner's root, even for the first launch. A stub writes launch attempts, and
// a player can change its own folder. Copy bytes, retaining the executable bit, never links.
/// <summary>A private copy of an installed release that the check runs, updates and removes: the files the version's
/// install record pins, byte for byte, and nothing its runs wrote beside them.</summary>
/// <param name="Root">The private install root.</param>
/// <param name="Version">The version the copy starts.</param>
/// <param name="Channel">The installed channel subscription, whose source the update probe reads.</param>
/// <param name="LeftOut">The version's files, relative to its folder, whose bytes the release did not ship: caches and
/// hints its runs wrote, or shipped files that changed since.</param>
public sealed record CheckInstallation(string Root, string Version, ChannelSubscription Channel, IReadOnlyList<string> LeftOut) {
    /// <summary>Returns a version's folder in the private root.</summary>
    /// <param name="version">The version.</param>
    /// <returns>The folder's path.</returns>
    public string Folder(string version) => Path.Combine(path1: Root, path2: InstallLayout.VersionsDirectoryName, path3: version);
    /// <summary>Copies the installed release at <paramref name="source"/> into <c>player</c> under <paramref name="scratch"/>.</summary>
    /// <param name="source">The installed root, which is only read.</param>
    /// <param name="scratch">The empty directory the copy and its data go in.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="InvalidDataException">The root holds no complete current player.</exception>
    public static CheckInstallation Copy(string source, string scratch) {
        if (!ChannelSubscription.TryLoad(error: out var error, installRoot: source, subscription: out var channel) || !InstallLayout.IsPlainName(name: channel!.Channel)) {
            throw new InvalidDataException(message: (error ?? "No installed channel found."));
        }
        var version = (ReleasePolicy.ReadUnlocked(installRoot: source).Current ?? throw new InvalidDataException(message: "No current version."));
        var leftOut = new List<string>();
        var check = new CheckInstallation(Root: Path.Combine(path1: scratch, path2: "player"), Version: version, Channel: channel, LeftOut: leftOut);
        var configuration = StubConfiguration.Load(installRoot: source);

        if (configuration.AppExecutableFileName != InstallLayout.ExecutableFileName(name: SetupArguments.DefaultStart)) {
            throw new InvalidDataException(message: "This installation does not start the player.");
        }
        using var root = (ConfinedDirectory.OpenAnchor(create: false, path: source) ?? throw new DirectoryNotFoundException(message: source));
        using var versions = root.Child(InstallLayout.VersionsDirectoryName);
        using var current = (versions?.Child(version) ?? throw new InvalidDataException(message: $"Missing version {version}."));

        if (!current.TryHoldShared() || (InstallRecord.TryRead(version: current) is not { } record)) {
            throw new InvalidDataException(message: $"Cannot hold installed version {version}.");
        }
        var folder = check.Folder(version: version);
        var pins = record.Files.ToHashSet(comparer: StringComparer.Ordinal);

        Directory.CreateDirectory(path: folder);
        foreach (var item in current.Walk()) {
            var destination = Path.Combine(path1: folder, path2: item.Path);

            switch (item.Entry.Kind) {
                case ConfinedEntryKind.Directory: Directory.CreateDirectory(path: destination); break;
                case ConfinedEntryKind.File:
                    var pin = CopyFile(from: item.Directory, name: item.Entry.Name, path: destination);

                    if ((item.Path != InstallRecord.FileName) && !pins.Contains(item: pin.ToString())) {
                        File.Delete(path: destination);
                        leftOut.Add(item: item.Path);
                    }
                    break;
                default: throw new InvalidDataException(message: $"Unexpected entry {item.Path}.");
            }
        }
        using var state = (root.Child(InstallLayout.StateDirectoryName) ?? throw new InvalidDataException(message: "No release state."));
        var copy = Directory.CreateDirectory(path: Path.Combine(path1: check.Root, path2: InstallLayout.StateDirectoryName)).FullName;

        foreach (var name in new[] { InstallLayout.ReleasePolicyFileName, InstallLayout.SequenceMarkFileName }) {
            CopyFile(from: state, name: name, path: Path.Combine(path1: copy, path2: name));
        }
        if (File.Exists(path: Path.Combine(path1: source, path2: ReleaseRolloutBucket.FileName))) {
            CopyFile(from: root, name: ReleaseRolloutBucket.FileName, path: Path.Combine(path1: check.Root, path2: ReleaseRolloutBucket.FileName));
        }
        if ((ReleasePolicy.ReadUnlocked(installRoot: check.Root).Current != version) || !PlayerBuildLayout.TryReadComplete(folder: folder, record: out _, why: out _)) {
            throw new InvalidDataException(message: "Version changed during the copy or the player record is incomplete.");
        }
        var stub = SetupInstall.StubOf(installRoot: check.Root);

        CopyFile(from: root, name: Path.GetFileName(path: stub), path: stub);
        var settings = SetupInstall.Configure(installRoot: check.Root, channel: channel.Channel, start: SetupArguments.DefaultStart, data: scratch) with { MaxAttempts = configuration.MaxAttempts };

        AtomicFile.WriteAllBytes(Path.Combine(path1: check.Root, path2: InstallLayout.StubConfigFileName), settings.Serialize());
        // Background update checks must not change the version between the two samples.
        (channel with { Source = Path.Combine(path1: scratch, path2: "empty-channel") }).Write(installRoot: check.Root);
        return check;
    }

    // Returns the pin of the bytes copied, read once.
    private static ContentPin CopyFile(ConfinedDirectory from, string name, string path) {
        using var source = (from.OpenRead(name: name) ?? throw new FileNotFoundException(message: name));
        using var copy = new FileStream(access: FileAccess.Write, mode: FileMode.CreateNew, path: path);
        using var hash = IncrementalHash.CreateHash(hashAlgorithm: HashAlgorithmName.SHA256);
        var buffer = new byte[(1 << 20)];

        while (source.Read(buffer: buffer) is (> 0) and var count) {
            hash.AppendData(data: buffer.AsSpan(length: count, start: 0));
            copy.Write(buffer: buffer.AsSpan(length: count, start: 0));
        }
        if (!OperatingSystem.IsWindows() && File.GetUnixFileMode(fileHandle: source.SafeFileHandle).HasFlag(flag: UnixFileMode.UserExecute)) {
            File.SetUnixFileMode(fileHandle: copy.SafeFileHandle, mode: UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return ContentPin.FromDigest(digest: hash.GetHashAndReset());
    }

    /// <summary>Asks the installed channel for a verified offer and applies it to the private root.</summary>
    /// <param name="report">Receives a blocked update when nothing newer is offered.</param>
    /// <param name="token">Ends the probe.</param>
    /// <returns>The version now current in the private root, or <see langword="null"/> when none was offered.</returns>
    public async Task<string?> UpdateAsync(CheckReport report, CancellationToken token) {
        var services = new ServiceCollection();

        services.AddSelfUpdate(
            options: new UpdateOptions(SetupArguments.DefaultApp, Channel.Channel, Root, Channel.TrustAnchor, Version),
            releaseSource: Channel.ToReleaseSource(httpClient: HttpReleaseSource.SharedClient));
        await using var provider = services.BuildServiceProvider();
        var updater = provider.GetRequiredService<UpdateService>();
        var check = await updater.CheckAsync(now: DateTimeOffset.UtcNow, cancellationToken: token);

        if (check.Outcome != UpdateCheckOutcome.Available) {
            // The normal verifier also rejects the installed manifest as a replay. No accepted offer
            // means we cannot exercise a transition. Retain refusals verbatim, never count one as a pass.
            report.Block(name: "update", reason: $"No verified update offered to {Version} ({check.Outcome}). {check.Detail}");
            return null;
        }
        var applied = await updater.ApplyAsync(now: DateTimeOffset.UtcNow, cancellationToken: token, waitForOtherAppliers: true);
        var offered = check.Manifest!.Version;

        if (!applied.Applied || (ReleasePolicy.ReadUnlocked(installRoot: Root).Current != offered) || (offered == Version)) {
            throw new InvalidDataException(message: $"The offered version {offered} did not become current. {applied.Detail}");
        }
        return offered;
    }
}
