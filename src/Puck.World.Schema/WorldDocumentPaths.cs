using System.Text.Json.Nodes;
using Puck.Abstractions;

namespace Puck.World;

/// <summary>The one resolver for a relative path a world document authors: an asset row's source, an addon's module,
/// a pipeline, graph or probe track, a window icon, a machine's content, a neighbour or basis reference. Every such
/// path resolves beside the document that authored it, so a document and the files it names move together. A rooted
/// path is honored as written, except that a network path (<see cref="PuckPaths.IsNetwork"/>) is refused unless it stays on
/// the share the document itself was opened from: opening one signs in to whatever server it names with the person's own
/// credentials. A document with no directory (read from stdin, built in memory, delivered over the
/// wire) resolves no relative path: the refusal names the path. Files the engine ships beside its executable resolve
/// through <see cref="PuckPaths.Shipped"/> instead.</summary>
public static class WorldDocumentPaths {
    /// <summary>Returns the directory a document file's relative paths resolve against.</summary>
    /// <param name="documentPath">The document file's path, absolute or relative to the current directory.</param>
    /// <returns>The full, forward-slashed path of the file's directory.</returns>
    /// <exception cref="ArgumentException"><paramref name="documentPath"/> is empty or names no directory the platform
    /// can form.</exception>
    public static string DirectoryOf(string documentPath) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: documentPath);

        var full = Path.GetFullPath(path: documentPath);

        return PuckPaths.Normalize(path: (Path.GetDirectoryName(path: full) ?? full));
    }
    /// <summary>Resolves a path a document authored against the document's directory.</summary>
    /// <param name="documentDirectory">The document's directory (<see cref="WorldDefinition.DocumentDirectory"/>), or
    /// <see langword="null"/> for a document that has none.</param>
    /// <param name="path">The path as the document spells it.</param>
    /// <param name="resolved">The full, forward-slashed path on success; empty on refusal.</param>
    /// <param name="reason">The named refusal, or empty on success.</param>
    /// <returns><see langword="true"/> when the path resolved: it is rooted, or relative with a directory to resolve
    /// against.</returns>
    public static bool TryResolve(string? documentDirectory, string path, out string resolved, out string reason) {
        resolved = string.Empty;

        if (string.IsNullOrWhiteSpace(value: path)) {
            reason = "the path is empty";
            return false;
        }

        try {
            if (Path.IsPathRooted(path: path)) {
                if (PuckPaths.IsNetwork(path: path) && ((documentDirectory is null) || !PuckPaths.Comparer.Equals(x: Path.GetPathRoot(path: Path.GetFullPath(path: path)), y: Path.GetPathRoot(path: Path.GetFullPath(path: documentDirectory))))) {
                    reason = $"'{path}' is on another computer, and opening it would sign in there as you; put the file beside the document";
                    return false;
                }
                resolved = PuckPaths.Normalize(path: path);
            } else if (documentDirectory is null) {
                reason = $"'{path}' is relative, and this document has no directory to resolve it beside; load the document from a file or author an absolute path";
                return false;
            } else {
                resolved = PuckPaths.Normalize(path: Path.Combine(
                    path1: documentDirectory,
                    path2: path
                ));
            }
        } catch (Exception exception) when ((exception is ArgumentException or NotSupportedException or PathTooLongException)) {
            reason = $"'{path}' does not form a path: {exception.Message.ReplaceLineEndings(replacementText: " ")}";
            return false;
        }

        reason = string.Empty;
        return true;
    }
    /// <summary>Resolves a path a document authored against a directory the caller holds.</summary>
    /// <param name="documentDirectory">The document's directory.</param>
    /// <param name="path">The path as the document spells it.</param>
    /// <returns>The full, forward-slashed path.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="path"/> is empty, relative while
    /// <paramref name="documentDirectory"/> is <see langword="null"/>, or does not form a path.</exception>
    public static string Resolve(string? documentDirectory, string path) => (TryResolve(
        documentDirectory: documentDirectory,
        path: path,
        reason: out var reason,
        resolved: out var resolved
    )
        ? resolved
        : throw new InvalidOperationException(message: reason));
    /// <summary>Re-expresses a path authored by one document as the same file named from another document, so a
    /// basis or an import merged into a document in another directory keeps naming the files it named. A rooted path
    /// passes through unchanged.</summary>
    /// <param name="path">The path as the source document spells it.</param>
    /// <param name="sourceDocumentPath">The authoring document's resolved name or path.</param>
    /// <param name="targetDocumentPath">The receiving document's resolved name or path.</param>
    /// <returns>The path relative to the receiving document's directory, spelled with <c>/</c>.</returns>
    public static string Relocate(string path, string sourceDocumentPath, string targetDocumentPath) {
        if (Path.IsPathRooted(path: path)) {
            return path;
        }

        if (
            Path.IsPathRooted(path: sourceDocumentPath) ||
            Path.IsPathRooted(path: targetDocumentPath)
        ) {
            return RelocateBetween(
                path: path,
                sourceDirectory: (Path.GetDirectoryName(path: Path.GetFullPath(path: sourceDocumentPath)) ?? "."),
                targetDirectory: (Path.GetDirectoryName(path: Path.GetFullPath(path: targetDocumentPath)) ?? ".")
            );
        }

        var sourceAsset = WorldDefinitionFileSource.CombineRelativeDocumentName(
            name: path,
            referrerName: sourceDocumentPath
        );
        var targetDirectory = Puck.Abstractions.PuckPaths.Slashed(path: targetDocumentPath);
        var slash = targetDirectory.LastIndexOf(value: '/');

        targetDirectory = ((slash >= 0)
            ? targetDirectory[..slash]
            : string.Empty
        );
        var from = targetDirectory.Split(
            options: StringSplitOptions.RemoveEmptyEntries,
            separator: '/'
        );
        var to = sourceAsset.Split(
            options: StringSplitOptions.RemoveEmptyEntries,
            separator: '/'
        );
        var common = 0;

        while (
            (common < from.Length) &&
            (common < to.Length) &&
            string.Equals(
            a: from[common],
            b: to[common],
            comparisonType: StringComparison.OrdinalIgnoreCase
        )
        ) {
            common++;
        }

        var segments = new List<string>();

        for (var i = common; (i < from.Length); i++) {
            segments.Add(item: "..");
        }

        for (var i = common; (i < to.Length); i++) {
            segments.Add(item: to[i]);
        }

        return ((segments.Count == 0)
            ? "."
            : string.Join(
                separator: "/",
                values: segments
            )
        );
    }
    /// <summary>Returns the full path of a directory, reading an empty one as the current directory, which is what a
    /// file path with no directory part (<c>sample.puck</c>) is beside.</summary>
    /// <param name="directory">The directory, absolute, relative to the current directory, or empty.</param>
    /// <returns>The full path.</returns>
    public static string FullDirectory(string directory) {
        ArgumentNullException.ThrowIfNull(argument: directory);

        if ((LastFull is { } last) && string.Equals(a: last.Directory, b: directory, comparisonType: StringComparison.Ordinal)) {
            return last.Full;
        }
        var full = Path.GetFullPath(path: ((directory.Length == 0) ? "." : directory));

        // A relative directory resolves against the current directory, which can move, so only a qualified one is held.
        if (Path.IsPathFullyQualified(path: directory)) {
            LastFull = (directory, full);
        }
        return full;
    }
    // The last qualified directory this thread spelled full: a compile asks about the directory its strings were written
    // in once a string, and consecutive strings are nearly always written in the same one.
    [ThreadStatic] private static (string Directory, string Full)? LastFull;
    /// <summary>Re-expresses a path written beside one directory as the same file named from another. A rooted path
    /// passes through unchanged; a relative one resolves against <paramref name="sourceDirectory"/> and is spelled
    /// relative to <paramref name="targetDirectory"/>.</summary>
    /// <param name="path">The path as it is written beside <paramref name="sourceDirectory"/>.</param>
    /// <param name="sourceDirectory">The directory the path was written beside, absolute or relative to the current
    /// directory.</param>
    /// <param name="targetDirectory">The directory the path is re-expressed for, absolute or relative to the current
    /// directory.</param>
    /// <returns>The path relative to <paramref name="targetDirectory"/>, spelled with <c>/</c>.</returns>
    public static string RelocateBetween(string path, string sourceDirectory, string targetDirectory) {
        ArgumentNullException.ThrowIfNull(argument: path);
        ArgumentNullException.ThrowIfNull(argument: sourceDirectory);
        ArgumentNullException.ThrowIfNull(argument: targetDirectory);

        if (Path.IsPathRooted(path: path)) {
            return path;
        }

        return Puck.Abstractions.PuckPaths.Relative(
            path: Path.GetFullPath(path: Path.Combine(
                path1: FullDirectory(directory: sourceDirectory),
                path2: path
            )),
            relativeTo: FullDirectory(directory: targetDirectory)
        );
    }
    /// <summary>Returns a value indicating whether a document member holds a file path its document authors, one
    /// that resolves beside the document and moves with it.</summary>
    /// <param name="declaringType">The model type declaring the member.</param>
    /// <param name="member">The member's C# name.</param>
    /// <returns><see langword="true"/> when the member is one of the document's file references.</returns>
    public static bool IsFileField(Type declaringType, string member) {
        ArgumentNullException.ThrowIfNull(argument: declaringType);

        foreach (var field in FileFields) {
            if ((field.Owner == declaringType) && string.Equals(a: field.Member, b: member, comparisonType: StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }
    /// <summary>Re-expresses every document-authored file path of a composed fragment (each member
    /// <see cref="IsFileField"/> names: asset rows, addon modules, graph sources, probe tracks, text fonts, the window
    /// icon) from the document that authored it to the document it merges into. Document names (<c>references</c>, a
    /// <c>schedule</c> instance) stay as written, since a world reaches its siblings by name. Machine configuration
    /// paths are relocated with the machine catalog
    /// (<see cref="WorldModuleNamespace.TryRelocateConfigurationAssets"/>).</summary>
    /// <param name="module">The fragment's composed tree, rewritten in place.</param>
    /// <param name="origins">Optional origins retained when file-reference values are rewritten.</param>
    /// <param name="sourceDocumentPath">The fragment's resolved name or path.</param>
    /// <param name="targetDocumentPath">The receiving document's resolved name or path.</param>
    public static void RelocateDocumentFields(JsonObject module, string sourceDocumentPath, string targetDocumentPath, WorldDocumentOrigins? origins = null) {
        ArgumentNullException.ThrowIfNull(argument: module);
        foreach (var field in FileFields) {
            RelocateSection(depth: 0, field: field, node: module, origins: origins, sourceDocumentPath: sourceDocumentPath, targetDocumentPath: targetDocumentPath);
        }
    }

    // Sections may contain arrays (HUD panels and their elements). Only registered paths are walked;
    // similarly named keys inside arbitrary machine configuration or other payloads stay untouched.
    private static void RelocateSection(JsonNode? node, FileField field, int depth, string sourceDocumentPath, string targetDocumentPath, WorldDocumentOrigins? origins) {
        if (node is JsonArray rows) {
            foreach (var row in rows) { RelocateSection(depth: depth, field: field, node: row, origins: origins, sourceDocumentPath: sourceDocumentPath, targetDocumentPath: targetDocumentPath); }
        } else if (node is JsonObject row) {
            if (depth == field.Section.Length) {
                RelocateMember(row, field.JsonName, sourceDocumentPath, targetDocumentPath, origins);
            } else {
                RelocateSection(row[field.Section[depth]], field, (depth + 1), sourceDocumentPath, targetDocumentPath, origins);
            }
        }
    }

    // One file reference a document authors: the model member, and the section of the document holding its rows (an
    // array) or its one object.
    private sealed record FileField(Type Owner, string Member, string JsonName, string[] Section);

    private static readonly FileField[] FileFields = [
        new(typeof(WorldVoiceProfile), nameof(WorldVoiceProfile.SampleSet), "sampleSet", ["identity", "voice"]),
        new(typeof(WorldVoiceProfile), nameof(WorldVoiceProfile.SampleSet), "sampleSet", ["hud", "panels", "elements", "voice"]),
        new(typeof(WorldMusicRow), nameof(WorldMusicRow.Source), "source", ["music"]),
        new(typeof(Puck.State.TableRow), nameof(Puck.State.TableRow.Source), "source", ["tables"]),
        new(typeof(WorldTune), nameof(WorldTune.Source), "source", ["tunes"]),
        new(typeof(WorldPatch), nameof(WorldPatch.Source), "source", ["patches"]),
        new(typeof(WorldAddonRow), nameof(WorldAddonRow.ModulePath), "modulePath", ["addons"]),
        new(typeof(WorldProbe), nameof(WorldProbe.Track), "track", ["probes"]),
        new(typeof(WorldViewGraph), nameof(WorldViewGraph.Source), "source", ["views", "graphs"]),
        new(typeof(Puck.Text.TextFontDefinition), nameof(Puck.Text.TextFontDefinition.Source), "source", ["text", "fonts"]),
        new(typeof(WorldHostDefaults), nameof(WorldHostDefaults.Icon), "icon", ["host"]),
        new(typeof(WorldPlayerDefaults), nameof(WorldPlayerDefaults.IdentityTemplate), "identityTemplate", ["seatDefaults"]),
        new(typeof(WorldMachine), nameof(WorldMachine.ContentFolders), "contentFolders", ["machines"]),
    ];

    // A member holds one path, or a list of them (a machine's contentFolders), each relocated in place.
    private static void RelocateMember(JsonObject row, string member, string sourceDocumentPath, string targetDocumentPath, WorldDocumentOrigins? origins) {
        switch (row[member]) {
            case JsonValue value:
                if (Relocated(origins: origins, sourceDocumentPath: sourceDocumentPath, targetDocumentPath: targetDocumentPath, value: value) is { } relocated) {
                    row[member] = relocated;
                }
                break;
            case JsonArray paths:
                for (var index = 0; (index < paths.Count); index++) {
                    if (
                        (paths[index] is JsonValue item) &&
                        (Relocated(origins: origins, sourceDocumentPath: sourceDocumentPath, targetDocumentPath: targetDocumentPath, value: item) is { } relocatedItem)
                    ) {
                        paths[index] = relocatedItem;
                    }
                }
                break;
        }
    }
    private static JsonValue? Relocated(JsonValue value, string sourceDocumentPath, string targetDocumentPath, WorldDocumentOrigins? origins) {
        if (
            !value.TryGetValue<string>(value: out var path) ||
            (path.Length == 0)
        ) {
            return null;
        }

        var relocated = JsonValue.Create(value: Relocate(
            path: path,
            sourceDocumentPath: sourceDocumentPath,
            targetDocumentPath: targetDocumentPath
        ));

        origins?.Copy(source: value, target: relocated);
        return relocated;
    }
}
