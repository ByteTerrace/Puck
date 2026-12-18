using System.Text.Json;
using System.Text.Json.Nodes;

namespace Puck.Launcher.Release;

/// <summary>The names inside a player build (<c>puck assemble player</c>'s folder, and so a player release's payload) that its
/// producer, its publisher and its installer agree on.</summary>
public static class PlayerBuildLayout {
    /// <summary>The build's record: its world, cache directory, backends, targets and how each boot went.</summary>
    public const string RecordName = "player.json";
    /// <summary>The device caches a boot reads and fills (<c>--cache-dir</c>), relative to the build.</summary>
    public const string CacheDirectoryName = "cache";
    /// <summary>The baked-mesh store inside <see cref="CacheDirectoryName"/>.</summary>
    public const string MeshesDirectoryName = "meshes";

    /// <summary>The runtimes a player release is made for. A release that lacks one of them is refused, so no platform is
    /// ever left on an older version than the others.</summary>
    public static readonly IReadOnlyList<string> Platforms = ["linux-x64", "win-x64"];

    /// <summary>The per-user folder a channel's releases keep the person's saves in. A local build keeps its own
    /// (<c>world</c>), and so does each channel, so no build opens a character or a world another one wrote.</summary>
    /// <param name="channel">The channel's name.</param>
    /// <param name="data">The folder that holds them, or <see langword="null"/> for the per-user Puck folder.</param>
    /// <returns>The folder's path.</returns>
    public static string SavesDirectory(string channel, string? data = null) => Path.Join(path1: (data ?? Puck.Abstractions.PuckUserDirectory.Root), path2: "saves", path3: channel.ToLowerInvariant());
    /// <summary>The per-user folder a channel's releases log each run in.</summary>
    /// <param name="channel">The channel's name.</param>
    /// <param name="data">The folder that holds them, or <see langword="null"/> for the per-user Puck folder.</param>
    /// <returns>The folder's path.</returns>
    public static string RunLogsDirectory(string channel, string? data = null) => Path.Join(path1: (data ?? Puck.Abstractions.PuckUserDirectory.Root), path2: "logs", path3: channel.ToLowerInvariant());
    /// <summary>The folder an install of a channel keeps what its versions make on the player's machine: the meshes they bake
    /// beyond the shipped set, shared by every version of the install, since a store keys each mesh by the code that baked
    /// it. It lies in the install's data folder with its saves and logs, so <c>--data</c> holds all an install writes.</summary>
    /// <param name="channel">The channel's name.</param>
    /// <param name="data">The folder that holds it, or <see langword="null"/> for the per-user Puck folder.</param>
    /// <returns>The folder's path.</returns>
    public static string CachesDirectory(string channel, string? data = null) => Path.Join(path1: (data ?? Puck.Abstractions.PuckUserDirectory.Root), path2: "caches", path3: channel.ToLowerInvariant());
    /// <summary>Resolves the two mesh roots shared by player boots, scene queries and audits. A complete player
    /// ships immutable sets. A producer filling an incomplete player and a private benchmark store write directly. Versions
    /// share one writable store per install or, for tools, per person, outside any version's folder: a mesh in it is keyed by its
    /// bake identity and geometry, so an update whose bake identity is unchanged keeps every mesh the device baked, and
    /// the store keeps the running build's set whole and evicts other builds' only past its bound.</summary>
    /// <param name="cacheRoot">The device cache root, or null for the default user store.</param>
    /// <param name="userMeshes">The host's default writable store.</param>
    /// <param name="installCaches">For an install's or a player folder's own run, its <see cref="CachesDirectory"/>: the
    /// writable store is its <c>meshes</c>, beside nothing of any other install's.</param>
    /// <returns>The writable store and optional package store, as absolute paths.</returns>
    public static (string Writable, string? Package) MeshDirectories(string? cacheRoot, string userMeshes, string? installCaches = null) {
        if (cacheRoot is null) { return (Path.GetFullPath(path: userMeshes), null); }
        var meshes = Path.Join(path1: Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: cacheRoot)), path2: MeshesDirectoryName);

        if (!IsCompletePlayerCache(cacheRoot: cacheRoot)) { return (meshes, null); }
        if (installCaches is not null) { return (Path.Join(path1: Path.GetFullPath(path: installCaches), path2: MeshesDirectoryName), meshes); }
        // The players' writable store sits beside the author's store, outside its eviction scope, and outside every
        // version's folder, so it outlives an update.
        var players = (Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: userMeshes)) + "-players");

        return (Path.Join(path1: players, path2: MeshesDirectoryName), meshes);
    }
    /// <summary>Returns whether a device cache root is a complete player build's own (<c>&lt;build&gt;/cache</c> beside a
    /// complete <see cref="RecordName"/>): an installed version's folder, which a boot reads and never writes.</summary>
    /// <param name="cacheRoot">The device cache root (<c>--cache-dir</c>).</param>
    /// <returns>Whether the root is a complete player build's.</returns>
    public static bool IsCompletePlayerCache(string cacheRoot) {
        var root = Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: cacheRoot));

        return (Puck.Abstractions.PuckPaths.Comparer.Equals(x: Path.GetFileName(path: root), y: CacheDirectoryName) &&
            (Path.GetDirectoryName(path: root) is { } folder) && TryReadComplete(folder: folder, record: out _, why: out _));
    }
    /// <summary>Resolves the directories a boot's device caches write: the driver's pipeline caches, the shader
    /// compiler's outputs and the overlay's glyph packs. Under a cache root of the boot's own (a producer filling a
    /// build, an isolated run) each is inside it; with none, or under a complete player build's, each is the person's own
    /// (<see cref="Puck.Abstractions.PuckUserDirectory"/>), outside every version's folder: what the device makes there
    /// is keyed by what it was made from (a pipeline cache by backend, adapter, driver and kernel set; bytecode by its
    /// source closure; a glyph pack by font, code and repertoire), so it outlives an update and is never written into an
    /// installed version.</summary>
    /// <param name="cacheRoot">The device cache root (<c>--cache-dir</c>), or <see langword="null"/>.</param>
    /// <param name="perUser">Resolves a per-user directory by name; <see cref="Puck.Abstractions.PuckUserDirectory.Resolve"/>
    /// when <see langword="null"/>.</param>
    /// <returns>The directories, as absolute paths.</returns>
    public static (string Pipelines, string Shaders, string Glyphs) DeviceCacheDirectories(string? cacheRoot, Func<string, string>? perUser = null) {
        perUser ??= static name => Puck.Abstractions.PuckUserDirectory.Resolve(name: name);
        if ((cacheRoot is null) || IsCompletePlayerCache(cacheRoot: cacheRoot)) {
            return (Path.GetFullPath(path: perUser("pipelines")), Path.GetFullPath(path: perUser("shaders")), Path.GetFullPath(path: perUser("glyphs")));
        }
        var root = Path.GetFullPath(path: cacheRoot);

        return (Path.Join(path1: root, path2: "pipelines"), Path.Join(path1: root, path2: "shaders"), Path.Join(path1: root, path2: "glyphs"));
    }

    /// <summary>The launcher: the stub and the installer, each one self-contained file, which the installer lays beside
    /// an install's release record.</summary>
    public const string LauncherDirectoryName = "launcher";
    /// <summary>The producing boots' logs, which a release never ships.</summary>
    public const string LogsDirectoryName = "player-logs";
    /// <summary>The sign-in configuration of the deployment the build was made for, when it carries one: the file a
    /// boot names to <c>--authentication-config-file</c> with <c>--connect</c>, and the extensions directory holds the
    /// provider it names.</summary>
    public const string SignInName = "world-authentication.json";

    /// <summary>Reads a folder's player-build record (<see cref="RecordName"/>) and whether it says the build is
    /// complete. The producer writes it incomplete first, so its own baking boots read as incomplete, and complete last;
    /// an installed version's directory holds the complete record its release carried.</summary>
    /// <param name="folder">The folder that may hold a player build.</param>
    /// <param name="record">The record, or an empty object when none could be read.</param>
    /// <param name="why">Why the folder is not a complete player build, or <see langword="null"/> when it is.</param>
    /// <returns>Whether the folder holds a complete player build.</returns>
    public static bool TryReadComplete(string folder, out JsonNode record, out string? why) {
        record = new JsonObject();
        try {
            record = (JsonNode.Parse(utf8Json: File.ReadAllBytes(path: Path.Combine(path1: folder, path2: RecordName))) ?? new JsonObject());
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or JsonException)) {
            why = $"holds no readable {RecordName}: {exception.Message}";
            return false;
        }
        why = (((record is JsonObject) && (record["complete"] is JsonValue complete) && complete.TryGetValue(value: out bool done) && done) ? null : $"is not a complete player build ({RecordName} says so)");
        return (why is null);
    }
}
