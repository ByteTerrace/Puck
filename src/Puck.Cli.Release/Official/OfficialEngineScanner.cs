using Puck.Launcher.Release;
using Puck.World;

namespace Puck.Cli.Official;

// Walks a browser-wasm AppBundle directory into the engine[] the official manifest ships: every file except
// .stamp/*.map/*.symbols and the literal name package.json (excluded by name, not by extension — a shipped
// runtimeconfig.json is an ordinary .json file and stays in), by relative forward-slashed path from the bundle
// root.
internal static class OfficialEngineScanner {
    private const string EntryFileName = "main.mjs";
    // The runtime's loader, into which the WebAssembly SDK writes the boot configuration the runtime reads at start, the
    // runtime configuration's properties included, between these two markers.
    private const string LoaderRelativePath = "_framework/dotnet.js";
    private const string BootConfigStart = "/*json-start*/";
    private const string BootConfigEnd = "/*json-end*/";

    /// <summary>Reads the content identity of the world schema an AppBundle's engine was built with: the
    /// <c>Puck.WorldSchemaIdentity</c> property of the runtime configuration its loader boots with, the value its
    /// <c>Version</c> export reports (<c>WorldSchema.BuiltIdentity</c>).</summary>
    /// <param name="appBundleDirectory">The AppBundle directory.</param>
    /// <param name="identity">The identity, or <see langword="null"/> when it cannot be read.</param>
    /// <param name="reason">Why the identity could not be read, or empty.</param>
    /// <returns><see langword="true"/> when the engine names an identity.</returns>
    public static bool TryReadSchemaIdentity(string appBundleDirectory, out string? identity, out string reason) {
        identity = null;

        var loader = Path.Combine(path1: Path.GetFullPath(path: appBundleDirectory), path2: LoaderRelativePath);

        if (!File.Exists(path: loader)) {
            reason = $"engine directory '{appBundleDirectory}' has no '{LoaderRelativePath}' to read its boot configuration from.";

            return false;
        }

        var text = File.ReadAllText(path: loader);
        var start = text.IndexOf(value: BootConfigStart, comparisonType: StringComparison.Ordinal);
        var end = ((start < 0) ? -1 : text.IndexOf(value: BootConfigEnd, startIndex: (start + BootConfigStart.Length), comparisonType: StringComparison.Ordinal));

        if (end < 0) {
            reason = $"'{LoaderRelativePath}' in engine directory '{appBundleDirectory}' carries no boot configuration between '{BootConfigStart}' and '{BootConfigEnd}'.";

            return false;
        }

        try {
            var boot = System.Text.Json.Nodes.JsonNode.Parse(json: text[(start + BootConfigStart.Length)..end]);

            identity = (boot?["runtimeConfig"]?["runtimeOptions"]?["configProperties"]?[WorldSchema.BuiltIdentityKey] as System.Text.Json.Nodes.JsonValue)?.GetValue<string>();
        } catch (Exception exception) when (exception is System.Text.Json.JsonException or InvalidOperationException or FormatException) {
            reason = $"the boot configuration in '{LoaderRelativePath}' of engine directory '{appBundleDirectory}' is not readable JSON: {exception.Message}";

            return false;
        }

        if (string.IsNullOrEmpty(value: identity)) {
            identity = null;
            reason = $"the engine in '{appBundleDirectory}' names no world schema identity ('{WorldSchema.BuiltIdentityKey}' in its runtime configuration), so it was built without one; publish it again from this tree (puck assemble browser).";

            return false;
        }

        reason = string.Empty;

        return true;
    }

    private static string ContentTypeOf(string extension) => extension.ToLowerInvariant() switch {
        ".js" or ".mjs" => "text/javascript",
        ".wasm" => "application/wasm",
        ".json" => "application/json",
        _ => "application/octet-stream",
    };

    public static bool TryScan(string appBundleDirectory, OfficialObjectWriter writer, out OfficialEngine? engine, out string reason) {
        engine = null;

        if (!Directory.Exists(path: appBundleDirectory)) {
            reason = $"engine directory '{appBundleDirectory}' does not exist.";

            return false;
        }

        var files = new List<OfficialEngineFile>();
        var full = Path.GetFullPath(path: appBundleDirectory);

        foreach (var filePath in Directory.EnumerateFiles(
            path: full,
            searchOption: SearchOption.AllDirectories,
            searchPattern: "*"
        )) {
            var fileName = Path.GetFileName(path: filePath);
            var extension = Path.GetExtension(path: filePath);

            if (
                string.Equals(
                a: fileName,
                b: "package.json",
                comparisonType: StringComparison.OrdinalIgnoreCase
            ) ||
                string.Equals(
                a: extension,
                b: ".stamp",
                comparisonType: StringComparison.OrdinalIgnoreCase
            ) ||
                string.Equals(
                a: extension,
                b: ".map",
                comparisonType: StringComparison.OrdinalIgnoreCase
            ) ||
                string.Equals(
                a: extension,
                b: ".symbols",
                comparisonType: StringComparison.OrdinalIgnoreCase
            )
            ) {
                continue;
            }

            var name = Puck.Abstractions.PuckPaths.Relative(
                path: filePath,
                relativeTo: full
            );
            var bytes = File.ReadAllBytes(path: filePath);

            var (objectPath, hash, size) = writer.Put(bytes: bytes);

            files.Add(item: new OfficialEngineFile(
                ContentType: ContentTypeOf(extension: extension),
                Hash: hash,
                Name: name,
                Path: objectPath,
                Size: size
            ));
        }

        if (files.Count == 0) {
            reason = $"engine directory '{appBundleDirectory}' contains no shippable files.";

            return false;
        }

        if (!files.Any(predicate: static file => string.Equals(
            a: file.Name,
            b: EntryFileName,
            comparisonType: StringComparison.Ordinal
        ))) {
            reason = $"engine directory '{appBundleDirectory}' does not contain '{EntryFileName}'.";

            return false;
        }

        engine = new OfficialEngine(
            Entry: EntryFileName,
            Files: files
        );
        reason = string.Empty;

        return true;
    }
}
