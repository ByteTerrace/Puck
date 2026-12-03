namespace Puck.Testing;

/// <summary>The cartridge sources the world packages commit: every file under a package's <c>cartridges</c> folder
/// (<c>worlds/&lt;package&gt;/cartridges/&lt;target&gt;/</c>). A law names a cartridge by its file name and never by the
/// package that ships it, so moving a cartridge to the package that loads it changes no law.</summary>
internal static class CommittedCartridges {
    // The world packages' directory, the folder each package keeps its cartridges in, and the folder beneath that
    // holding the modules targets import.
    private const string WorldDirectory = "worlds";
    private const string FolderName = "cartridges";
    private const string SharedFolderName = "shared";

    /// <summary>Returns every committed target source (<c>*.puck</c> outside a <c>shared</c> folder) as full
    /// forward-slashed paths in ordinal order.</summary>
    /// <returns>The sources.</returns>
    public static IReadOnlyList<string> Sources() => [.. Files()
        .Where(predicate: static path => path.EndsWith(value: ".puck", comparisonType: StringComparison.Ordinal) &&
            (Path.GetFileName(path: Path.GetDirectoryName(path: path)) != SharedFolderName))];
    /// <summary>Returns the full path of the one committed cartridge file named <paramref name="fileName"/>.</summary>
    /// <param name="fileName">The file name, such as <c>tetromino.cgb.puck</c> or <c>colour-bars.deck</c>.</param>
    /// <returns>The file's full forward-slashed path.</returns>
    /// <exception cref="FileNotFoundException">No package commits the file, or more than one does.</exception>
    public static string Find(string fileName) {
        var matches = Files().Where(predicate: path => string.Equals(a: Path.GetFileName(path: path), b: fileName, comparisonType: StringComparison.Ordinal)).ToList();

        return ((matches.Count == 1)
            ? matches[0]
            : throw new FileNotFoundException(message: $"{matches.Count} committed cartridge folders hold '{fileName}'; exactly one must.", fileName: fileName));
    }

    private static IEnumerable<string> Files() => Directory.EnumerateDirectories(path: RepositoryPaths.Resolve(relativePath: WorldDirectory))
        .Select(selector: static package => Path.Combine(path1: package, path2: FolderName))
        .Where(predicate: Directory.Exists)
        .SelectMany(selector: static folder => Directory.EnumerateFiles(path: folder, searchPattern: "*", searchOption: SearchOption.AllDirectories))
        .Select(selector: static path => path.Replace(oldChar: '\\', newChar: '/'))
        .Order(comparer: StringComparer.Ordinal);
}
