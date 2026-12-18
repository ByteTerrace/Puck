using System.Xml.Linq;

namespace Puck.Testing;

/// <summary>The repository's own answer to which assemblies declare the refusals <c>world.refusals</c> lists: the
/// <c>src/</c> projects in <c>Puck.World</c>'s project-reference closure, itself included, whose sources tag an enum member
/// with <c>[Refusal(…)]</c>. Both sides of the refusal census are held to it: the World's reflective scan
/// (<c>RefusalCatalog.AnchoredAssemblies</c>) and the CLI's source census (<c>RefusalCensus.Projects</c>).</summary>
internal static class RefusalDeclaringProjects {
    /// <summary>Lists the declaring projects by name, ordinally sorted.</summary>
    /// <param name="repositoryRoot">The repository root.</param>
    /// <returns>The project names and total number of tags.</returns>
    public static (IReadOnlyList<string> Projects, int Tags) Of(string repositoryRoot) {
        var closure = new SortedSet<string>(comparer: StringComparer.Ordinal);
        var pending = new Stack<string>();

        pending.Push(item: Path.Combine(path1: repositoryRoot, path2: "src", path3: "Puck.World", path4: "Puck.World.csproj"));
        while (pending.TryPop(result: out var project)) {
            if (!closure.Add(item: Path.GetFileNameWithoutExtension(path: project))) {
                continue;
            }
            foreach (var reference in XDocument.Load(uri: project).Descendants(name: "ProjectReference")) {
                pending.Push(item: Path.GetFullPath(path: Path.Combine(path1: Path.GetDirectoryName(path: project)!, path2: reference.Attribute(name: "Include")!.Value)));
            }
        }

        var projects = new List<string>();
        var tags = 0;
        var buffer = new char[8192];

        foreach (var name in closure) {
            var before = tags;
            var directory = Path.Combine(path1: repositoryRoot, path2: "src", path3: name);

            foreach (var file in Directory.EnumerateFiles(path: directory, searchOption: SearchOption.AllDirectories, searchPattern: "*.cs")) {
                var path = file.Replace(newChar: '/', oldChar: '\\');

                if (path.Contains(comparisonType: StringComparison.Ordinal, value: "/obj/") || path.Contains(comparisonType: StringComparison.Ordinal, value: "/bin/")) { continue; }
                tags += CountTags(buffer: buffer, file: file);
            }
            if (tags != before) { projects.Add(item: name); }
        }
        return (projects, tags);
    }

    // Match the literal at the first non-whitespace character of a line. Only the length of
    // a partial match crosses a read boundary, even for a source consisting of one long line.
    private static int CountTags(string file, Span<char> buffer) {
        const string Tag = "[Refusal(";
        using var reader = File.OpenText(path: file);
        var count = 0;
        var matched = 0;
        int read;

        while ((read = reader.Read(buffer: buffer)) > 0) {
            foreach (var c in buffer[..read]) {
                if (c == '\n') { matched = 0; continue; }
                if ((matched < 0) || ((matched == 0) && char.IsWhiteSpace(c: c))) { continue; }
                if (c != Tag[matched]) { matched = -1; continue; }
                if (++matched == Tag.Length) {
                    count++;
                    matched = -1;
                }
            }
        }
        return count;
    }
}
