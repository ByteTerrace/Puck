using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>What a query reads: a solution, or one project with everything it references, in one build configuration.</summary>
/// <param name="Path">The full path of the solution or project file.</param>
/// <param name="Configuration">The configuration its projects are read under.</param>
public sealed record CodeTarget(string Path, string Configuration) {
    /// <summary>Gets whether the target is one project rather than a solution.</summary>
    public bool IsProject => Path.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".csproj");
    /// <summary>Gets the directory whose files are the target's tree: its checkout, or its own directory outside one, and
    /// where a walk of the checkout would leave the target out.</summary>
    public string Root {
        get {
            var directory = System.IO.Path.GetDirectoryName(path: Path)!;

            return (((CodeTree.CheckoutOf(start: directory) is { } checkout) && !System.IO.Path.GetRelativePath(path: directory, relativeTo: checkout)
                .Split(separator: System.IO.Path.DirectorySeparatorChar).Any(predicate: static segment => ((segment != ".") && CodeTree.Skips(directory: segment))))
                ? checkout
                : directory);
        }
    }
}

/// <summary>One project as its build hands it to the compiler.</summary>
/// <param name="Path">The project file's full path.</param>
/// <param name="Framework">The target framework.</param>
/// <param name="Name">The assembly name.</param>
/// <param name="Output">The assembly's full path.</param>
/// <param name="ReferenceOutput">The path by which other projects reference the assembly.</param>
/// <param name="Restored">The full path of the restore output its package references come from.</param>
/// <param name="References">The project files it references.</param>
/// <param name="Arguments">The compiler's command line.</param>
public sealed record ProjectFacts(
    string Path,
    string Framework,
    string Name,
    string Output,
    string ReferenceOutput,
    string Restored,
    IReadOnlyList<string> References,
    IReadOnlyList<string> Arguments
) {
    /// <summary>Gets the project file's directory, which the command line's relative paths start from.</summary>
    public string Directory => System.IO.Path.GetDirectoryName(path: Path)!;
    /// <summary>Gets the project file's name without its extension.</summary>
    public string Title => System.IO.Path.GetFileNameWithoutExtension(path: Path);

    /// <summary>Whether another project referencing this one is handed the same facts by <paramref name="other"/>: what a
    /// project's build asks of the projects it references is where their assemblies are.</summary>
    public bool ReferencedAlike(ProjectFacts other) => (
        PuckPaths.Comparer.Equals(x: Output, y: other.Output) &&
        PuckPaths.Comparer.Equals(x: ReferenceOutput, y: other.ReferenceOutput) &&
        (Framework == other.Framework) &&
        References.ToHashSet(comparer: PuckPaths.Comparer).SetEquals(other: other.References)
    );
    /// <summary>Whether two readings of a project are the same.</summary>
    public bool SameAs(ProjectFacts other) => (
        ReferencedAlike(other: other) && (Name == other.Name) && PuckPaths.Comparer.Equals(x: Restored, y: other.Restored) &&
        Arguments.SequenceEqual(second: other.Arguments)
    );
}

/// <summary>Why a project did not load, or did not load whole.</summary>
/// <param name="Project">The project file's full path.</param>
/// <param name="Message">What the build said.</param>
public sealed record ProjectProblem(string Project, string Message);

/// <summary>No project could be read at all: a target that is no solution or project, or a build that does not start.</summary>
public sealed class ProjectLoadException(string message) : IOException(message: message);
