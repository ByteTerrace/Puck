using Puck.Abstractions;
using Puck.Confinement;
using Puck.Launcher.Release;

namespace Puck.World;

/// <summary>What a World that runs as a player's build, an installed release or an unpacked player folder, takes from where it
/// stands instead of from its command line: the world it opens, its shipped caches and where it keeps the person's saves.
/// A local build takes none of them.</summary>
/// <param name="World">The world the build was made for, or <see langword="null"/> for a local build.</param>
/// <param name="CacheDirectory">The build's shipped caches, or <see langword="null"/> for a local build.</param>
/// <param name="SavesDirectory">The folder the run keeps its state in when the command line names none.</param>
/// <param name="Description">What the run says it is: the release's version, commit and channel, or a local build.</param>
/// <param name="IsPlayer">Whether the run is a player's build.</param>
/// <param name="InstallCaches">The folder the build's install keeps what it makes on this machine, or <see langword="null"/>
/// for a local build.</param>
internal sealed record WorldPlayerBuild(string? World, string? CacheDirectory, string SavesDirectory, string Description, bool IsPlayer, string? InstallCaches = null) {
    // An unpacked folder belongs to no channel, so it keeps saves of its own.
    private const string Unpacked = "unpacked";

    /// <summary>Reads what this process runs from.</summary>
    /// <returns>The build.</returns>
    public static WorldPlayerBuild OfProcess() {
        var folder = AppContext.BaseDirectory;

        if (!PlayerBuildLayout.TryReadComplete(folder: folder, record: out var record, why: out _)) {
            return new WorldPlayerBuild(CacheDirectory: null, Description: "a local build", IsPlayer: false, SavesDirectory: PuckUserDirectory.Resolve(name: "world"), World: null);
        }

        // A release's record says what it was made from (ReleaseProvenance); a folder assembled alone, only its commit.
        var commit = (((string?)record["provenance"]) ?? $"commit {(((string?)record["commit"]) ?? "unknown")}");

        // And what its baked meshes hold, so a log tells a whole set from a partial one.
        if (((string?)record["meshSet"]) is { } meshes) { commit = $"{commit}; {meshes}"; }
        var world = Path.Join(path1: folder, path2: (((string?)record["world"]) ?? string.Empty));
        var caches = Path.Join(path1: folder, path2: PlayerBuildLayout.CacheDirectoryName);

        if ((ChannelSubscription.ProcessInstallRoot() is not { } root) || !ChannelSubscription.TryLoad(error: out _, installRoot: root, subscription: out var channel)) {
            return new WorldPlayerBuild(CacheDirectory: caches, Description: $"a player folder of {commit}, installed from no channel", InstallCaches: PlayerBuildLayout.CachesDirectory(channel: Unpacked), IsPlayer: true, SavesDirectory: PlayerBuildLayout.SavesDirectory(channel: Unpacked), World: world);
        }
        return new WorldPlayerBuild(
            CacheDirectory: caches,
            Description: $"release {InstallRegistration.Process!.Version} ({commit}), from the {(channel!.Test ? $"test channel '{channel.Channel}', not an official release" : $"channel '{channel.Channel}'")}",
            // Where the install's own data goes, its --data folder's when it was given one.
            InstallCaches: (Configured(root: root)?.CachesDirectory ?? PlayerBuildLayout.CachesDirectory(channel: channel.Channel)),
            IsPlayer: true,
            // The launcher copies and puts back exactly the folder its configuration names, so this reads it from there.
            SavesDirectory: (Configured(root: root)?.SavesDirectory ?? PlayerBuildLayout.SavesDirectory(channel: channel.Channel)),
            World: world
        );
    }

    private static StubConfiguration? Configured(string root) {
        try {
            return StubConfiguration.Load(installRoot: root);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)) {
            return null;
        }
    }
}
