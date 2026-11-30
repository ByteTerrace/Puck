namespace Puck.Shaders;

/// <summary>
/// Where each file of a compile's closure lies in its snapshot: the snapshot mirrors the closure's own trees below short
/// roots, so every path handed to native tools stays short however deep the sources lie and wherever they lie (a checkout,
/// a scratch copy, another volume), and a relative include resolves as written.
/// <para>
/// The usual layout is one root, <c>src</c>, at the deepest directory holding every file and include directory, which
/// keeps the layout paths the cache keys hash independent of where a checkout lies. When no such directory exists (the
/// closure spans volumes) or it leaves a file's layout path longer than <see cref="ShaderCompiler.SnapshotLayoutBudget"/> (trees far apart, such
/// as a scratch copy of the kernels resolving through the application's own headers), each include directory becomes a root
/// of its own, <c>i0</c>, <c>i1</c> in search order, holding the files below it, and the files below none become
/// <c>main</c>, <c>main1</c> and so on, one root for each volume. A directive that reaches from one root into another by
/// its relative spelling no longer resolves as written, so the snapshot names that include by its layout path instead
/// (<see cref="ShaderCompiler"/>'s snapshot text).
/// </para>
/// </summary>
internal sealed class SnapshotRoots {
    private readonly (string Base, string Name)[] m_roots;

    private SnapshotRoots((string Base, string Name)[] roots) {
        m_roots = roots;
    }

    /// <summary>Chooses the roots of a closure.</summary>
    /// <param name="files">The full paths of the stage's source and every include of its closure.</param>
    /// <param name="includeDirectories">The include directories the closure resolved through, as full paths in search
    /// order.</param>
    /// <returns>The roots.</returns>
    public static SnapshotRoots Of(IReadOnlyList<string> files, IReadOnlyList<string> includeDirectories) {
        var common = CommonBase(directories: files.Select(selector: static file => (Path.GetDirectoryName(path: file) ?? string.Empty)).Concat(second: includeDirectories));

        if (common is not null) {
            var single = new SnapshotRoots(roots: [(common, "src")]);

            if (files.All(predicate: file => (single.LayoutOf(path: file).Length <= ShaderCompiler.SnapshotLayoutBudget))) { return single; }
        }

        var roots = new List<(string Base, string Name)>();

        for (var index = 0; (index < includeDirectories.Count); index++) {
            roots.Add(item: (includeDirectories[index], $"i{index}"));
        }

        var main = new List<(string Volume, List<string> Directories)>();

        foreach (var file in files) {
            if (includeDirectories.Any(predicate: directory => ShaderSourceClosure.IsWithin(directory: directory, path: file))) { continue; }

            var volume = (Path.GetPathRoot(path: file) ?? string.Empty);
            var group = main.FindIndex(match: entry => string.Equals(a: entry.Volume, b: volume, comparisonType: StringComparison.OrdinalIgnoreCase));

            if (group < 0) {
                main.Add(item: (volume, []));
                group = (main.Count - 1);
            }
            main[group].Directories.Add(item: (Path.GetDirectoryName(path: file) ?? volume));
        }
        for (var index = 0; (index < main.Count); index++) {
            roots.Add(item: (CommonBase(directories: main[index].Directories)!, ((index == 0) ? "main" : $"main{index}")));
        }
        return new SnapshotRoots(roots: [.. roots]);
    }

    /// <summary>Returns where a file lies in the snapshot: its root's name and its path below the root's directory, spelled
    /// with <c>/</c>, relative to the snapshot's directory.</summary>
    /// <param name="path">The full path of a file of the closure, or of one of its include directories.</param>
    /// <returns>The layout path.</returns>
    /// <exception cref="InvalidDataException">No root holds <paramref name="path"/>.</exception>
    public string LayoutOf(string path) {
        for (var index = 0; (index < m_roots.Length); index++) {
            var (directory, name) = m_roots[index];

            // The include directories' roots come first, in search order, so a file below one lies in it.
            if (!ShaderSourceClosure.IsWithin(directory: directory, path: path)) { continue; }

            var relative = Path.GetRelativePath(path: path, relativeTo: directory).Replace(oldChar: '\\', newChar: '/');

            return ((relative == ".") ? name : $"{name}/{relative}");
        }
        throw new InvalidDataException(message: $"Shader source path '{path}' cannot be represented in a compile snapshot.");
    }

    // The deepest directory holding every directory, or null when they span volumes.
    private static string? CommonBase(IEnumerable<string> directories) {
        string? common = null;

        foreach (var directory in directories) {
            if (common is null) {
                common = directory;
                continue;
            }
            while (!ShaderSourceClosure.IsWithin(directory: common, path: directory)) {
                common = Path.GetDirectoryName(path: common);
                if (common is null) { return null; }
            }
        }
        return common;
    }
}
