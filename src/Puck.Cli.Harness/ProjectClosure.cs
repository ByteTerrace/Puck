using System.Text.RegularExpressions;
using System.Xml.Linq;
using Puck.Confinement;

namespace Puck.Cli;

/// <summary>
/// The paths a Release build of one project reads from the checkout, found by reading the project files themselves
/// without asking MSBuild for an evaluation. Both the World and CLI build keys walk the live project graph.
/// <para>
/// The walk starts at the project and follows every <c>ProjectReference</c>, including the ones that carry no assembly
/// (the analyzers). For each project it
/// reads the project file, the nearest <c>Directory.Build.props</c> and <c>Directory.Build.targets</c> above it, and
/// every file those import from inside the checkout. A project contributes its whole directory. Any other path a
/// walked file names through <c>$(MSBuildThisFileDirectory)</c> or <c>$(MSBuildProjectDirectory)</c>, or through a
/// plain relative item <c>Include</c>, contributes itself: the linked analyzer ledgers, the mimalloc binaries under
/// <c>lib/</c>, the package icon under <c>branding/</c>. Every file directly in the repository root is added as well,
/// because the compiler also reads files no project names, such as <c>.editorconfig</c>.
/// </para>
/// <para>
/// Conditions are ignored, so the set can only be wider than what one build reads. A path spelled through any
/// other property is not followed, so a new kind of reference must extend the walk.
/// </para>
/// </summary>
public static partial class ProjectClosure {
    /// <summary>The project whose build the closure describes, relative to the repository root.</summary>
    public const string WorldProject = "src/Puck.World/Puck.World.csproj";
    /// <summary>The checkout's generated list of the shader declarations its model owns, beside every
    /// <see cref="InterfaceSuffix"/> file (<c>ShaderDeclarations.ListPath</c>). Reading the list keeps the model, and so
    /// the engine, out of the process that asks for a build.</summary>
    public const string DeclarationList = "src/Puck.SdfVm.Model/ShaderDeclarations.generated.txt";
    private const string InterfaceSuffix = ".interface.hlsli";

    /// <summary>Returns the test for a file an engine build rewrites in the checkout before it compiles: a declaration
    /// generated from model sources the closure already holds. Its drift is output, not an edit, so no build key covers
    /// it. The build fails on an interface no generator owns, so the suffix names outputs alone.</summary>
    /// <param name="repositoryRoot">The checkout.</param>
    /// <returns>The test, over repository-relative paths with forward slashes.</returns>
    public static Predicate<string> Regenerated(string repositoryRoot) {
        var listed = new HashSet<string>(collection: (Puck.Hosting.LiveFiles.ReadLines(path: Path.Combine(path1: repositoryRoot, path2: DeclarationList)) ?? []), comparer: StringComparer.Ordinal) { DeclarationList };

        return path => (listed.Contains(item: path) || path.EndsWith(comparisonType: StringComparison.Ordinal, value: InterfaceSuffix));
    }

    // A path rooted at one of the two directory properties whose value the walk knows without evaluating anything:
    // everything up to the first delimiter, wildcard, or further property, item, or metadata reference.
    [GeneratedRegex(pattern: @"\$\((?<property>MSBuildThisFileDirectory|MSBuildProjectDirectory)\)(?<path>[^;""'\s$@%*?]*)")]
    private static partial Regex AnchoredPath();
    private static string? Canonical(string repositoryRoot, string fullPath) {
        // A project file may spell a path in a different case from the one git stores, and git compares paths by
        // exact case even where the file system does not, so each segment takes the spelling the directory holds.
        var relative = Path.GetRelativePath(
            path: fullPath,
            relativeTo: repositoryRoot
        );

        if (
            relative.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: ".."
        ) ||
            Path.IsPathRooted(path: relative)
        ) {
            return null;
        }
        if (relative == ".") {
            return string.Empty;
        }

        var current = repositoryRoot;
        var segments = new List<string>();

        foreach (var segment in relative.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar])) {
            string? actual = null;

            try {
                actual = Directory.EnumerateFileSystemEntries(
                    path: current,
                    searchPattern: segment
                ).Select(selector: Path.GetFileName).FirstOrDefault(predicate: name => string.Equals(
                    a: name,
                    b: segment,
                    comparisonType: StringComparison.OrdinalIgnoreCase
                ));
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                // An unreadable directory keeps the spelling as written.
            }

            actual ??= segment;
            segments.Add(item: actual);
            current = Path.Combine(
                path1: current,
                path2: actual
            );
        }

        return string.Join(
            separator: '/',
            values: segments
        );
    }
    private static string? Nearest(string repositoryRoot, string projectDirectory, string fileName) {
        for (var directory = projectDirectory; ; directory = Path.GetDirectoryName(path: directory)!) {
            var candidate = Path.Combine(
                path1: directory,
                path2: fileName
            );

            if (File.Exists(path: candidate)) {
                return candidate;
            }
            if (
                string.Equals(
                a: Path.TrimEndingDirectorySeparator(path: directory),
                b: Path.TrimEndingDirectorySeparator(path: repositoryRoot),
                comparisonType: StringComparison.OrdinalIgnoreCase
            ) ||
                (Path.GetDirectoryName(path: directory) is null)
            ) {
                return null;
            }
        }
    }
    private enum Kind { Input, Project, Import }

    // Imports are shared by many projects. Parse each file once per walk, resolving paths anchored at the
    // file immediately and keeping project-relative paths for the project that imports them.
    private readonly record struct Reference(Kind Kind, string Path, bool ProjectRelative);

    private static Reference[] Read(string file) {
        var directory = Path.GetDirectoryName(path: file)!;
        var references = new List<Reference>();

        void Add(string text, Kind kind, bool include) {
            if (!include && !text.Contains(value: "$(", comparisonType: StringComparison.Ordinal)) { return; }
            text = PortablePath.Slashed(path: text);
            var anchored = false;

            foreach (Match match in AnchoredPath().Matches(input: text)) {
                anchored = true;
                var path = match.Groups["path"].Value.TrimStart(trimChar: '/');
                var relative = match.Groups["property"].Value == "MSBuildProjectDirectory";

                references.Add(item: new Reference(Kind: kind, Path: relative ? path : Path.GetFullPath(path: Path.Combine(path1: directory, path2: path)), ProjectRelative: relative));
            }
            if (anchored || !include) { return; }
            foreach (var token in text.Split(options: StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries, separator: ';')) {
                if (token.IndexOfAny(anyOf: ['$', '@', '%']) >= 0) { continue; }
                var wildcard = token.IndexOfAny(anyOf: ['*', '?']);
                var literal = (wildcard < 0) ? token : token[..wildcard];

                if (literal.Length != 0) { references.Add(item: new Reference(Kind: kind, Path: literal, ProjectRelative: true)); }
            }
        }

        XDocument document;

        try {
            using var stream = File.OpenRead(path: file);

            document = XDocument.Load(stream: stream);
        } catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or System.Xml.XmlException) {
            // A conditional import may not exist. A malformed project's own bytes still enter the key.
            return [];
        }

        foreach (var element in document.Descendants()) {
            foreach (var attribute in element.Attributes()) {
                var include = attribute.Name.LocalName == "Include";
                var import = (element.Name.LocalName == "Import") && (attribute.Name.LocalName == "Project");
                var kind = import ? Kind.Import : (include && (element.Name.LocalName == "ProjectReference")) ? Kind.Project : Kind.Input;

                Add(text: (import && !attribute.Value.Contains(value: '$')) ? $"$(MSBuildThisFileDirectory){attribute.Value}" : attribute.Value, kind: kind, include: include);
            }
            foreach (var text in element.Nodes().OfType<XText>()) {
                Add(text: text.Value, kind: Kind.Input, include: false);
            }
        }
        return [.. references];
    }

    private static (HashSet<string> Paths, HashSet<string> Projects) Collect(string repositoryRoot, string start) {
        var found = new HashSet<string>(comparer: FileSystemCase.Comparer);
        var projects = new HashSet<string>(comparer: FileSystemCase.Comparer);
        var parsed = new Dictionary<string, Reference[]>(comparer: FileSystemCase.Comparer);
        var pending = new Queue<string>();
        var prefix = Path.TrimEndingDirectorySeparator(path: repositoryRoot) + Path.DirectorySeparatorChar;

        pending.Enqueue(item: Path.GetFullPath(path: start, basePath: repositoryRoot));
        while (pending.TryDequeue(result: out var project)) {
            if (!project.StartsWith(value: prefix, comparisonType: FileSystemCase.Comparison) ||
                projects.Contains(item: project) || !File.Exists(path: project)) { continue; }
            _ = projects.Add(item: project);
            var projectDirectory = Path.GetDirectoryName(path: project)!;

            _ = found.Add(item: projectDirectory);
            var files = new Queue<string>();
            var visitedFiles = new HashSet<string>(comparer: FileSystemCase.Comparer);

            foreach (var automatic in ((string?[])[
                Nearest(fileName: "Directory.Build.props", projectDirectory: projectDirectory, repositoryRoot: repositoryRoot),
                project,
                Nearest(fileName: "Directory.Build.targets", projectDirectory: projectDirectory, repositoryRoot: repositoryRoot),
            ])) {
                if (automatic is not null) { files.Enqueue(item: automatic); }
            }

            while (files.TryDequeue(result: out var file)) {
                if (!file.StartsWith(value: prefix, comparisonType: FileSystemCase.Comparison) || !visitedFiles.Add(item: file)) { continue; }
                _ = found.Add(item: file);
                if (!parsed.TryGetValue(key: file, value: out var references)) {
                    parsed[file] = references = Read(file: file);
                }
                foreach (var reference in references) {
                    var path = reference.ProjectRelative
                        ? Path.GetFullPath(path: Path.Combine(path1: projectDirectory, path2: reference.Path))
                        : reference.Path;

                    switch (reference.Kind) {
                        case Kind.Project: pending.Enqueue(item: path); break;
                        case Kind.Import: files.Enqueue(item: path); break;
                        default: _ = found.Add(item: path); break;
                    }
                }
            }
        }

        foreach (var file in Directory.EnumerateFiles(path: repositoryRoot)) { _ = found.Add(item: file); }
        return (found, projects);
    }

    // The index supplies actual casing and existence. Avoid probing every segment of every candidate on startup.
    internal static IEnumerable<string> IndexRoots(string repositoryRoot, string start) {
        var prefix = Path.TrimEndingDirectorySeparator(path: repositoryRoot) + Path.DirectorySeparatorChar;

        foreach (var path in Collect(repositoryRoot: repositoryRoot, start: start).Paths) {
            if (path.StartsWith(value: prefix, comparisonType: FileSystemCase.Comparison)) {
                yield return PortablePath.Slashed(path: path[prefix.Length..]);
            }
        }
    }

    /// <summary>Walks a project's graph and returns every path its build reads.</summary>
    /// <param name="repositoryRoot">The checkout the walk reads.</param>
    /// <param name="start">The project the walk starts at, relative to the repository root.</param>
    /// <returns>The roots, as repository-relative paths with forward slashes, sorted ordinally, none inside
    /// another; and the project files the walk reached.</returns>
    public static (IReadOnlyList<string> Roots, IReadOnlyList<string> Projects) Walk(string repositoryRoot, string start = WorldProject) {
        repositoryRoot = Path.GetFullPath(path: repositoryRoot);

        var (found, reached) = Collect(repositoryRoot: repositoryRoot, start: start);
        var projects = new SortedSet<string>(comparer: StringComparer.Ordinal);

        foreach (var project in reached) {
            if (Canonical(fullPath: project, repositoryRoot: repositoryRoot) is { } relative) { _ = projects.Add(item: relative); }
        }

        var roots = new SortedSet<string>(comparer: StringComparer.Ordinal);

        foreach (var path in found) {
            if (
                (File.Exists(path: path) || Directory.Exists(path: path)) &&
                (Canonical(
                    fullPath: Path.TrimEndingDirectorySeparator(path: path),
                    repositoryRoot: repositoryRoot
                ) is { Length: > 0 } relative)
            ) {
                _ = roots.Add(item: relative);
            }
        }

        // A path inside a directory already listed adds nothing a git query over the directory does not already cover.
        var minimal = new List<string>(capacity: roots.Count);

        foreach (var root in roots) {
            if (!minimal.Any(predicate: kept => root.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: $"{kept}/"
            ))) {
                minimal.Add(item: root);
            }
        }

        return (minimal, [.. projects]);
    }
}
