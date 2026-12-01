using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>The one enumeration of the shipped world corpus, the one compilation of each committed source, and the one
/// structural JSON comparison, that every corpus-wide gate in this assembly runs over.</summary>
/// <remarks>Enumeration is recursive. <see cref="Sources"/> is every committed <c>.puck</c> world source, the corpus of
/// gates that judge a source as committed text — reference linting, formatter idempotence, formatting preserving what
/// a source compiles to. The hand-authored world document corpus and the asset-package sources, with the gates that
/// enumerated them, are quarantined in <c>experimental/</c> with the documents they read. Three private copies of the
/// walk could disagree about which documents each gate covers.</remarks>
internal static partial class ShippedWorlds {
    // A committed source is the largest thing the suite compiles and several gates judge the same compilation, so
    // each source compiles once per run.
    private static readonly ConcurrentDictionary<string, Lazy<WorldCompilation>> Compilations = new(comparer: StringComparer.Ordinal);

    private static IEnumerable<string> Enumerate(string pattern) {
        var worldsDirectory = FindDirectory();

        return Directory.GetFiles(
            path: worldsDirectory,
            searchOption: SearchOption.AllDirectories,
            searchPattern: pattern
        )
            .Select(selector: path => Path.GetRelativePath(
            path: path,
            relativeTo: worldsDirectory
        ).Replace(
            newChar: '/',
            oldChar: '\\'
        ))
            .Order(comparer: StringComparer.Ordinal);
    }

    /// <summary>Returns a committed source compiled as <c>puck compile</c> compiles it, from its own path, failing the
    /// test when it reports an error.</summary>
    /// <param name="relativePath">A forward-slashed source path relative to the worlds directory.</param>
    /// <returns>The compilation. Its document is the caller's own copy; its source map and diagnostics are shared
    /// by every caller and are read, never written.</returns>
    public static WorldCompilation Compile(string relativePath) {
        var shared = Compilations.GetOrAdd(
            key: relativePath,
            valueFactory: static path => new Lazy<WorldCompilation>(valueFactory: () => {
                var sourcePath = PathOf(relativePath: path);

                return WorldCompileSession.Shared.Compile(
                    source: File.ReadAllText(path: sourcePath),
                    sourcePath: sourcePath
                );
            })
        ).Value;

        Assert.False(
            condition: shared.Diagnostics.HasErrors,
            userMessage: $"{relativePath} does not compile:{Environment.NewLine}{shared.Diagnostics.FormatReport(File.ReadAllText(path: PathOf(relativePath: relativePath)))}"
        );

        return (shared with { Json = ((JsonObject?)shared.Json?.DeepClone()) });
    }
    /// <summary>Returns the absolute path of a file under the worlds directory.</summary>
    /// <param name="relativePath">A forward-slashed path relative to the worlds directory.</param>
    /// <returns>The absolute path.</returns>
    public static string PathOf(string relativePath) => Path.Combine(
        path1: FindDirectory(),
        path2: relativePath
    );
    /// <summary>Returns the absolute path of the repository's world packages, <c>worlds/</c>, walked up from the test
    /// runner's own directory.</summary>
    /// <returns>The worlds directory.</returns>
    public static string FindDirectory() {
        var dir = AppContext.BaseDirectory;

        while (dir is not null) {
            var candidate = Path.Combine(
                dir,
                "worlds",
                "debug"
            );

            if (Directory.Exists(path: candidate)) {
                return Path.GetDirectoryName(path: candidate)!;
            }

            dir = Path.GetDirectoryName(path: dir);
        }

        throw new DirectoryNotFoundException(message: "Could not locate the worlds/ package directory from test runner.");
    }
    /// <summary>Returns every <c>*.puck</c> world source under the worlds directory, recursively, as forward-slashed
    /// paths relative to it, in ordinal order. A source is selected by its <c>schema:</c>
    /// (<see cref="Composition.WorldSourceIndex.IsWorldSource"/>), so a cartridge source in a package is not one.</summary>
    /// <remarks>The debug world, and every test world whose <c>basis</c> is <c>"debug"</c>, are left out: the debug
    /// world is not validated while the gallery composition is the main test (AGENTS.md, "Puck's purpose"), and a gate that
    /// compiled one would compile it.</remarks>
    /// <returns>The committed source corpus.</returns>
    public static IEnumerable<string> SourcePaths() => Enumerate(pattern: "*.puck").Where(predicate: static path => (
        Composition.WorldSourceIndex.IsWorldSourceFile(path: PathOf(relativePath: path)) &&
        !IsDebugWorldSource(relativePath: path)
    ));
    private static bool IsDebugWorldSource(string relativePath) => (
        string.Equals(
            a: relativePath,
            b: "debug/debug.puck",
            comparisonType: StringComparison.Ordinal
        ) ||
        DebugBasis().IsMatch(input: File.ReadAllText(path: PathOf(relativePath: relativePath)))
    );
    [GeneratedRegex(options: RegexOptions.Multiline, pattern: "^basis:\\s*\"debug\"")]
    private static partial Regex DebugBasis();
    /// <summary>Returns the committed source corpus as xUnit theory data.</summary>
    /// <returns>The source corpus as xUnit theory data.</returns>
    public static TheoryData<string> Sources() => new(values: SourcePaths());
}
/// <summary>Structural JSON comparison that distinguishes a missing property from an extra one.</summary>
internal static class JsonMismatch {
    /// <summary>Returns the first structural difference between two JSON trees, or <see langword="null"/> when
    /// they are identical.</summary>
    /// <param name="expected">The reference tree.</param>
    /// <param name="actual">The tree under test.</param>
    /// <param name="path">The JSON-pointer prefix reported differences are rooted at.</param>
    /// <returns>A one-line description of the first difference, or <see langword="null"/>.</returns>
    public static string? Find(JsonNode? expected, JsonNode? actual, string path) {
        if (
            (expected is null) &&
            (actual is null)
        ) {
            return null;
        }
        if (expected is null) {
            return $"{path}: expected null, actual '{actual?.ToJsonString()}'";
        }
        if (actual is null) {
            return $"{path}: expected '{expected.ToJsonString()}', actual null";
        }
        if (expected.GetValueKind() != actual.GetValueKind()) {
            return $"{path}: kinds differ: expected {expected.GetValueKind()}, actual {actual.GetValueKind()}";
        }

        if (
            (expected is JsonObject expectedObject) &&
            (actual is JsonObject actualObject)
        ) {
            foreach (var (key, value) in expectedObject) {
                if (!actualObject.ContainsKey(propertyName: key)) {
                    return $"{path}/{key}: missing property";
                }
                var diff = Find(
                    value,
                    actualObject[key],
                    $"{path}/{key}"
                );

                if (diff is not null) {
                    return diff;
                }
            }
            foreach (var (key, _) in actualObject) {
                if (!expectedObject.ContainsKey(propertyName: key)) {
                    return $"{path}/{key}: unexpected extra property";
                }
            }
            return null;
        }

        if (
            (expected is JsonArray expectedArray) &&
            (actual is JsonArray actualArray)
        ) {
            if (expectedArray.Count != actualArray.Count) {
                return $"{path}: array length expected {expectedArray.Count}, actual {actualArray.Count}";
            }
            for (var i = 0; (i < expectedArray.Count); i++) {
                var diff = Find(
                    expectedArray[i],
                    actualArray[i],
                    $"{path}[{i}]"
                );

                if (diff is not null) {
                    return diff;
                }
            }
            return null;
        }

        if (
            (expected is JsonValue expectedValue) &&
            (actual is JsonValue actualValue)
        ) {
            return (JsonNode.DeepEquals(
                node1: expectedValue,
                node2: actualValue
            )
                ? null
                : $"{path}: value expected '{expectedValue.ToJsonString()}', actual '{actualValue.ToJsonString()}'"
            );
        }

        return $"{path}: kinds differ";
    }
}
