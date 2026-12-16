using Puck.Shaders;
using Puck.World;

namespace Puck.Cli.Assemble;

public static partial class WorldAssembly {
    /// <summary>Lays the tree out into a scratch directory (<see cref="LayTree"/>) and compares it with
    /// <paramref name="destination"/> instead of writing there.</summary>
    /// <param name="tree">The authored worlds directory.</param>
    /// <param name="destination">The laid-out directory to check.</param>
    /// <param name="paths">The sources the run compiles.</param>
    /// <param name="copy">The folders and files the run ships, or <see langword="null"/> for every other file.</param>
    /// <returns>0 the destination holds exactly what a fresh run writes; 1 it differs (each difference is named on standard
    /// error) or the fresh run failed a check; 2 the destination does not exist or the run was refused.</returns>
    // The tree run into a scratch directory, compared with the destination instead of written to it. The
    // output holds exactly what a fresh run writes when every file the run writes is present with the same bytes and no
    // file of a kind the run owns (documents, compiled worlds, stored packages) is present that the run
    // did not write. A shipped catalog built from the same sources is therefore a proof that the tree compile is
    // deterministic across processes, and a catalog that disagrees names every file that does.
    public static int CheckTree(string tree, string destination, IReadOnlyList<string> paths, IReadOnlyList<string>? copy = null) {
        var catalog = Path.GetFullPath(path: destination);

        if (!Directory.Exists(path: catalog)) {
            Console.Error.WriteLine(value: $"error: '{CliPaths.ToDisplay(fullPath: catalog)}' does not exist, so there is no output to check.");

            return 2;
        }

        // A check that fails keeps the fresh run it compared against, named.
        using var run = RunDirectory.Create(prefix: "puck-assemble-check-");
        var scratch = run.Path;

        var fresh = Path.Combine(path1: scratch, path2: "output");
        var report = Path.Combine(path1: scratch, path2: "written");
        var ran = LayTree(
            copy: copy,
            destination: fresh,
            paths: paths,
            report: report,
            tree: tree
        );

        if (ran != 0) {
            return ran;
        }

        var written = File.ReadAllLines(path: report).Where(predicate: static line => (line.Length > 0)).ToArray();
        var expected = new HashSet<string>(collection: written, comparer: StringComparer.Ordinal);
        var problems = new List<string>();

        foreach (var relative in written) {
            var shipped = Path.Combine(path1: catalog, path2: relative);

            if (!File.Exists(path: shipped)) {
                problems.Add(item: $"missing {relative}: a fresh run writes it and '{CliPaths.ToDisplay(fullPath: catalog)}' does not hold it.");
            } else if (!Puck.Confinement.FileContent.Equals(left: shipped, right: Path.Combine(path1: fresh, path2: relative))) {
                problems.Add(item: $"differs {relative}: its bytes are not what a fresh run writes.");
            }
        }

        var owned = ((string[])[WorldDocumentName.DocumentSuffix, CompiledWorld.Extension])
            .SelectMany(selector: suffix => Directory.EnumerateFiles(path: catalog, searchOption: SearchOption.AllDirectories, searchPattern: ("*" + suffix)))
            // A package's lock beside its directory coordinates writers and ships nothing.
            .Concat(second: (Directory.Exists(path: Path.Combine(path1: catalog, path2: ShaderPackager.StoreDirectoryName))
                ? Directory.EnumerateFiles(path: Path.Combine(path1: catalog, path2: ShaderPackager.StoreDirectoryName), searchOption: SearchOption.AllDirectories, searchPattern: "*")
                    .Where(predicate: file => !(file.EndsWith(comparisonType: StringComparison.Ordinal, value: ".lock") && string.Equals(a: Path.GetDirectoryName(path: file), b: Path.Combine(path1: catalog, path2: ShaderPackager.StoreDirectoryName), comparisonType: StringComparison.Ordinal)))
                : []
            ))
            .Select(selector: file => Puck.Abstractions.PuckPaths.Relative(path: file, relativeTo: catalog))
            .ToArray();

        foreach (var relative in owned.Where(predicate: relative => !expected.Contains(item: relative)).Order(comparer: StringComparer.Ordinal)) {
            problems.Add(item: $"stale {relative}: no source in the tree compiles to it.");
        }

        foreach (var group in owned.GroupBy(keySelector: static relative => relative, comparer: StringComparer.OrdinalIgnoreCase).Where(predicate: static group => (group.Count() > 1))) {
            problems.Add(item: $"repeated {group.Key}: the output holds it {group.Count()} times, ignoring case.");
        }

        if (problems.Count > 0) {
            foreach (var problem in problems) {
                Console.Error.WriteLine(value: $"assemble check: {problem}");
            }

            Console.Error.WriteLine(value: $"assemble check: '{CliPaths.ToDisplay(fullPath: catalog)}' is not what a fresh run of '{CliPaths.ToDisplay(fullPath: tree)}' writes ({problems.Count} problem(s)).");

            return 1;
        }

        Console.WriteLine(value: $"assemble check: '{CliPaths.ToDisplay(fullPath: catalog)}' holds exactly the {written.Length:N0} files a fresh run of '{CliPaths.ToDisplay(fullPath: tree)}' writes.");

        run.Conclude(passed: true);

        return 0;
    }
}
