using Puck.Confinement;

namespace Puck.Abstractions;

/// <summary>
/// The one place Puck decides whether two file-system paths name the same file, and the one place a full path is
/// normalized to Puck's on-disk and wire form.
/// <para>Two paths name the same file case-insensitively on Windows, where the file system itself ignores case, and
/// exactly (ordinally) everywhere else. This is a file-system rule, not a text rule: it says nothing about comparing
/// a document name, a URL, or any other string that happens to look like a path. <c>Puck.Assets.WorldDocumentName</c>
/// compares document names with its own comparer for exactly that reason — a document name is case-insensitive on
/// every platform, on purpose, because it is a name and not a file-system path.</para>
/// </summary>
public static class PuckPaths {
    /// <summary>Tests lexical containment after resolving full paths, including the root itself. This does not
    /// resolve symbolic links; callers requiring physical confinement use <c>ConfinedDirectory</c>.</summary>
    /// <param name="root">The containing directory.</param>
    /// <param name="path">The candidate file or directory.</param>
    /// <returns>Whether the candidate is the root or a descendant, under the host's path comparison.</returns>
    public static bool IsWithin(string root, string path) {
        root = Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: root));
        path = Path.GetFullPath(path: path);
        var prefix = (Path.EndsInDirectorySeparator(path: root) ? root : (root + Path.DirectorySeparatorChar));

        return (string.Equals(a: root, b: Path.TrimEndingDirectorySeparator(path: path), comparisonType: Comparison) ||
            path.StartsWith(value: prefix, comparisonType: Comparison));
    }

    /// <summary>Returns whether a path names another computer, or a device, rather than a file on one of this machine's
    /// drives: on Windows, any path that begins with two separators. Elsewhere no path does.</summary>
    /// <param name="path">The path as written, with either separator.</param>
    /// <returns><see langword="true"/> for a network or device path.</returns>
    public static bool IsNetwork(string path) {
        ArgumentNullException.ThrowIfNull(argument: path);

        return (OperatingSystem.IsWindows() && (path.TrimStart() is ['/' or '\\', '/' or '\\', ..]));
    }

    /// <summary>Gets whether this platform's file system ignores case in a path. <see langword="true"/> on Windows,
    /// <see langword="false"/> everywhere else.</summary>
    public static bool FoldsCase => FileSystemCase.Folds;
    /// <summary>Gets the comparer two file-system paths compare equal, distinct, or sorted under: case-insensitive
    /// where <see cref="FoldsCase"/>, ordinal otherwise.</summary>
    public static StringComparer Comparer => FileSystemCase.Comparer;
    /// <summary>Gets the <see cref="StringComparison"/> equivalent of <see cref="Comparer"/>, for
    /// <see cref="string.Equals(string?, string?, StringComparison)"/>, <see cref="string.StartsWith(string, StringComparison)"/>,
    /// and similar overloads that take a comparison rather than a comparer.</summary>
    public static StringComparison Comparison => FileSystemCase.Comparison;

    /// <summary>Returns <paramref name="path"/> resolved to a full path with <c>/</c> as its only separator, per
    /// Puck's file-path convention: authored paths, configuration, stored path identities, and path output spell a
    /// separator as <c>/</c> on every platform.</summary>
    /// <param name="path">A relative or full path, spelled with either separator.</param>
    /// <returns>The full path, resolved against the current directory when <paramref name="path"/> is relative, with
    /// every <see cref="Path.DirectorySeparatorChar"/> replaced by <c>/</c>.</returns>
    public static string Normalize(string path) => Path.GetFullPath(path: path).Replace(
        newChar: '/',
        oldChar: Path.DirectorySeparatorChar
    );
    /// <summary>Returns the one spelling every name of a file shares: <see cref="Normalize"/>'s full path, upper-cased
    /// where <see cref="FoldsCase"/>. Two paths have equal keys exactly when <see cref="Comparer"/> finds their
    /// normalized forms equal, so the key serves where a comparer cannot reach: a string compared ordinally, a key
    /// composed with other parts, or an identity hashed into a persisted name.</summary>
    /// <param name="path">A relative or full path, spelled with either separator.</param>
    /// <returns>The path's key.</returns>
    public static string Key(string path) {
        var normalized = Normalize(path: path);

        return (FoldsCase ? normalized.ToUpperInvariant() : normalized);
    }
    /// <summary>Returns <paramref name="path"/> with every backslash spelled as <c>/</c>, without resolving it: the form
    /// for a path that is already as relative or as full as the caller wants it (a relative path under a root, a path
    /// printed in output, a resource name, a path a report on another platform spelled with its own separator).
    /// Puck's wire form has <c>/</c> as its only separator, so a backslash is a separator wherever a path is spelled;
    /// <see cref="Normalize"/> is the form that also makes the path full.</summary>
    /// <param name="path">A path spelled with either separator.</param>
    /// <returns>The same path with <c>/</c> as its only separator.</returns>
    public static string Slashed(string path) => Puck.Confinement.PortablePath.Slashed(path: path);
    /// <summary>Returns <paramref name="path"/> relative to <paramref name="relativeTo"/>, spelled with <c>/</c>:
    /// <see cref="Path.GetRelativePath(string, string)"/> in Puck's path form. Either path may be relative to the
    /// current directory; a path on another root or volume stays full.</summary>
    /// <param name="relativeTo">The directory the result is relative to.</param>
    /// <param name="path">The file or directory to name.</param>
    /// <returns>The relative path with <c>/</c> as its only separator.</returns>
    public static string Relative(string relativeTo, string path) => Slashed(path: Path.GetRelativePath(
        path: path,
        relativeTo: relativeTo
    ));
    /// <summary>Returns the full path of a file this build ships beside the executable: the one resolver for the
    /// engine's own content (the default world, the shipped fonts, shaders and probe kinds), which the build copies
    /// under <see cref="AppContext.BaseDirectory"/>. A path a document authors never resolves here; it resolves beside
    /// the document that authored it.</summary>
    /// <param name="relativePath">The path relative to the executable's directory, spelled with <c>/</c>.</param>
    /// <returns>The full, forward-slashed path.</returns>
    public static string Shipped(string relativePath) => Normalize(path: Path.Combine(
        path1: AppContext.BaseDirectory,
        path2: relativePath
    ));
}
