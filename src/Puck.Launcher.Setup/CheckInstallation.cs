using Microsoft.Extensions.DependencyInjection;
using Puck.Confinement;
using Puck.Launcher.Release;

namespace Puck.Launcher.Setup;

// Nothing runs against the owner's root, even for the first launch. A stub writes launch attempts, and
// a player can change its own folder. Copy bytes, retaining the executable bit, never links.
internal sealed record CheckInstallation(string Root, string Version, ChannelSubscription Channel) {
    public string Folder(string version) => Path.Combine(Root, InstallLayout.VersionsDirectoryName, version);

    public static CheckInstallation Copy(string source, string scratch) {
        if (!ChannelSubscription.TryLoad(source, out var channel, out var error) || !InstallLayout.IsPlainName(channel!.Channel)) {
            throw new InvalidDataException(error ?? "No installed channel found.");
        }
        var version = ReleasePolicy.ReadUnlocked(source).Current ?? throw new InvalidDataException("No current version.");
        var check = new CheckInstallation(Path.Combine(scratch, "player"), version, channel);
        var configuration = StubConfiguration.Load(source);
        if (configuration.AppExecutableFileName != InstallLayout.ExecutableFileName(SetupArguments.DefaultStart)) {
            throw new InvalidDataException("This installation does not start the player.");
        }
        using var root = ConfinedDirectory.OpenAnchor(source, false) ?? throw new DirectoryNotFoundException(source);
        using var versions = root.Child(InstallLayout.VersionsDirectoryName);
        using var current = versions?.Child(version) ?? throw new InvalidDataException($"Missing version {version}.");
        if (!current.TryHoldShared() || InstallRecord.TryRead(current) is null) {
            throw new InvalidDataException($"Cannot hold installed version {version}.");
        }
        var folder = check.Folder(version);
        Directory.CreateDirectory(folder);
        foreach (var item in current.Walk()) {
            if (item.Path.StartsWith("cache/pipelines/", StringComparison.OrdinalIgnoreCase)) { continue; }
            var destination = Path.Combine(folder, item.Path);
            switch (item.Entry.Kind) {
                case ConfinedEntryKind.Directory: Directory.CreateDirectory(destination); break;
                case ConfinedEntryKind.File: CopyFile(item.Directory, item.Entry.Name, destination); break;
                default: throw new InvalidDataException($"Unexpected entry {item.Path}.");
            }
        }
        using var state = root.Child(InstallLayout.StateDirectoryName) ?? throw new InvalidDataException("No release state.");
        var copy = Directory.CreateDirectory(Path.Combine(check.Root, InstallLayout.StateDirectoryName)).FullName;
        foreach (var name in new[] { InstallLayout.ReleasePolicyFileName, InstallLayout.SequenceMarkFileName }) {
            CopyFile(state, name, Path.Combine(copy, name));
        }
        if (File.Exists(Path.Combine(source, ReleaseRolloutBucket.FileName))) {
            CopyFile(root, ReleaseRolloutBucket.FileName, Path.Combine(check.Root, ReleaseRolloutBucket.FileName));
        }
        if (ReleasePolicy.ReadUnlocked(check.Root).Current != version || !PlayerBuildLayout.TryReadComplete(folder, out _, out _)) {
            throw new InvalidDataException("Version changed during the copy or the player record is incomplete.");
        }
        var stub = SetupInstall.StubOf(check.Root);
        CopyFile(root, Path.GetFileName(stub), stub);
        var settings = SetupInstall.Configure(check.Root, channel.Channel, SetupArguments.DefaultStart, scratch) with { MaxAttempts = configuration.MaxAttempts };
        AtomicFile.WriteAllBytes(Path.Combine(check.Root, InstallLayout.StubConfigFileName), settings.Serialize());
        // Background update checks must not change the version between the two samples.
        (channel with { Source = Path.Combine(scratch, "empty-channel") }).Write(check.Root);
        return check;
    }

    private static void CopyFile(ConfinedDirectory from, string name, string path) {
        using var source = from.OpenRead(name) ?? throw new FileNotFoundException(name);
        using var copy = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        source.CopyTo(copy);
        if (!OperatingSystem.IsWindows() && File.GetUnixFileMode(source.SafeFileHandle).HasFlag(UnixFileMode.UserExecute)) {
            File.SetUnixFileMode(copy.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    public async Task<string?> UpdateAsync(CheckReport report, CancellationToken token) {
        var services = new ServiceCollection();
        services.AddSelfUpdate(
            options: new UpdateOptions(SetupArguments.DefaultApp, Channel.Channel, Root, Channel.TrustAnchor, Version),
            releaseSource: Channel.ToReleaseSource(HttpReleaseSource.SharedClient));
        await using var provider = services.BuildServiceProvider();
        var updater = provider.GetRequiredService<UpdateService>();
        var check = await updater.CheckAsync(DateTimeOffset.UtcNow, token);
        if (check.Outcome != UpdateCheckOutcome.Available) {
            // The normal verifier also rejects the installed manifest as a replay. No accepted offer
            // means we cannot exercise a transition. Retain refusals verbatim, never count one as a pass.
            report.Block("update", $"No verified update offered to {Version} ({check.Outcome}). {check.Detail}");
            return null;
        }
        var applied = await updater.ApplyAsync(now: DateTimeOffset.UtcNow, cancellationToken: token, waitForOtherAppliers: true);
        var offered = check.Manifest!.Version;
        if (!applied.Applied || ReleasePolicy.ReadUnlocked(Root).Current != offered || offered == Version) {
            throw new InvalidDataException($"The offered version {offered} did not become current. {applied.Detail}");
        }
        return offered;
    }
}
