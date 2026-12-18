using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Assets;
using Puck.Launcher.Release;

namespace Puck.Cli.Channel;

/// <summary>What makes several runtimes' payloads one player release: every platform a player release is made for, each a
/// complete player build, all built from the same sources and shipping the same worlds. A release that fails it is never
/// signed, whoever assembled it and wherever.</summary>
public static class PlayerRelease {
    /// <summary>Returns why a manifest's payloads are not one player release.</summary>
    /// <param name="manifest">The manifest.</param>
    /// <param name="tree">The release-source tree that holds its objects.</param>
    /// <returns>The refusal, or <see langword="null"/> when they are one, or when the manifest carries no player build (a
    /// host release).</returns>
    /// <exception cref="IOException">A build's record cannot be read from the tree.</exception>
    public static string? Refuse(ReleaseManifest manifest, string tree) {
        ArgumentNullException.ThrowIfNull(argument: manifest);
        var builds = new List<(ReleasePayload Payload, JsonNode Record)>();

        foreach (var payload in manifest.Payloads) {
            if (payload.Files.FirstOrDefault(predicate: static file => (file.Path == PlayerBuildLayout.RecordName)) is not { } file) { continue; }
            try {
                builds.Add(item: (payload, (JsonNode.Parse(utf8Json: Read(file: file, tree: tree)) ?? throw new JsonException(message: "it is empty"))));
            } catch (JsonException exception) {
                return $"the {payload.Rid} build's {PlayerBuildLayout.RecordName} does not parse: {exception.Message}";
            }
        }
        if ((builds.Count == 0) && (manifest.App != ChannelReleaseCommand.App)) { return null; }
        if (builds.Count != manifest.Payloads.Count) { return $"every player platform needs its {PlayerBuildLayout.RecordName}"; }
        if (PlayerBuildLayout.Platforms.Except(second: builds.Select(selector: static build => build.Payload.Rid), comparer: StringComparer.Ordinal).ToArray() is { Length: > 0 } missing) {
            return $"it lacks {string.Join(separator: " and ", values: missing)}: a player release is made for {string.Join(separator: " and ", values: PlayerBuildLayout.Platforms)} together";
        }

        var (first, sources) = (builds[0].Payload, ((string?)builds[0].Record["sources"]));

        foreach (var (payload, record) in builds) {
            if (((string?)record["runtime"]) != payload.Rid) { return $"the {payload.Rid} payload holds a build for {((string?)record["runtime"])}"; }
            if (((bool?)record["complete"]) != true) { return $"the {payload.Rid} build is not complete ({PlayerBuildLayout.RecordName} says so)"; }
            var builtFrom = ((string?)record["sources"]);

            if (string.IsNullOrWhiteSpace(value: builtFrom)) { return $"the {payload.Rid} build does not record its sources"; }
            if (builtFrom != sources) { return $"its platforms were built from different sources: {first.Rid} from {sources}, {payload.Rid} from {builtFrom}"; }
            foreach (var launcher in ((string[])["Puck.Launcher.Setup", "Puck.Launcher.Stub"])) {
                var path = LauncherFile(name: launcher, rid: payload.Rid);

                if (!payload.Files.Any(predicate: file => (file.Path == path))) { return $"the {payload.Rid} build carries no {path}"; }
            }
            if (DifferentWorld(left: first, right: payload) is { } world) { return $"its platforms ship different worlds: {world} is not the same in {first.Rid} and {payload.Rid}"; }
        }
        return null;
    }
    /// <summary>Returns a launcher program's path in a payload.</summary>
    /// <param name="name">The program, without an extension.</param>
    /// <param name="rid">The payload's runtime.</param>
    /// <returns>The slashed path.</returns>
    public static string LauncherFile(string name, string rid) => $"{PlayerBuildLayout.LauncherDirectoryName}/{name}{(rid.StartsWith(comparisonType: StringComparison.Ordinal, value: "win") ? ".exe" : string.Empty)}";

    // The first world file one payload holds otherwise than the other, or null when the two ship the same worlds.
    private static string? DifferentWorld(ReleasePayload left, ReleasePayload right) {
        static Dictionary<string, string> Worlds(ReleasePayload payload) => payload.Files
            .Where(predicate: static file => file.Path.StartsWith(comparisonType: StringComparison.Ordinal, value: "worlds/"))
            .ToDictionary(comparer: StringComparer.Ordinal, elementSelector: static file => file.Hash, keySelector: static file => file.Path);

        var (these, those) = (Worlds(payload: left), Worlds(payload: right));

        return these.Keys.Union(second: those.Keys, comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal)
            .FirstOrDefault(predicate: path => (these.GetValueOrDefault(key: path) != those.GetValueOrDefault(key: path)));
    }
    private static byte[] Read(string tree, ReleasePayloadFile file) {
        var held = File.ReadAllBytes(path: ContentAddressedStore.ObjectPath(pin: ContentPin.Parse(text: (file.Packed?.Hash ?? file.Hash)), root: tree));

        return ((file.Packed is null) ? held : (ReleasePacking.Unpack(packed: held, size: file.Size) ?? throw new IOException(message: $"the packed object of {file.Path} does not unpack")));
    }
}
