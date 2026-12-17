using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>A project's command line as the compiler reads it.</summary>
public sealed class ProjectCommandLine {
    private static readonly CodeDerivedTable<ProjectFacts, ProjectCommandLine> Parsed = new();

    private ProjectCommandLine(ProjectFacts project) {
        // The language of the compiler's messages decides nothing here, and this process knows no cultures to name one by.
        var given = project.Arguments.Where(predicate: static argument => !argument.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: "/preferreduilang:"));
        var arguments = CSharpCommandLineParser.Default.Parse(additionalReferenceDirectories: null, args: given, baseDirectory: project.Directory, sdkDirectory: null);

        Arguments = arguments;
        Additional = Full(paths: arguments.AdditionalFiles.Select(selector: static file => file.Path));
        Analyzers = Full(paths: arguments.AnalyzerReferences.Select(selector: static reference => reference.FilePath));
        Configurations = Full(paths: arguments.AnalyzerConfigPaths);
        Sources = Full(paths: arguments.SourceFiles.Select(selector: static file => file.Path));
        References = [.. arguments.MetadataReferences.Select(selector: reference => (Path.GetFullPath(basePath: project.Directory, path: reference.Reference), reference.Properties)).DistinctBy(keySelector: static reference => reference.Item1, comparer: PuckPaths.Comparer)];
        Files = [.. Sources, .. Additional, .. Configurations];

        // One file the project reaches by two spellings of its path is still one file to the compiler.
        List<string> Full(IEnumerable<string> paths) => [.. paths.Select(selector: path => Path.GetFullPath(basePath: project.Directory, path: path)).Distinct(comparer: PuckPaths.Comparer)];
    }

    /// <summary>Gets the files the compiler is handed beside the sources.</summary>
    public IReadOnlyList<string> Additional { get; }
    /// <summary>Gets the analyzer assemblies, some of which generate sources.</summary>
    public IReadOnlyList<string> Analyzers { get; }
    /// <summary>Gets the parsed arguments.</summary>
    public CSharpCommandLineArguments Arguments { get; }
    /// <summary>Gets the analyzer configuration files.</summary>
    public IReadOnlyList<string> Configurations { get; }
    /// <summary>Gets every file whose text reaches the compilation.</summary>
    public IReadOnlyList<string> Files { get; }
    /// <summary>Gets the referenced assemblies, each by its full path.</summary>
    public IReadOnlyList<(string Path, MetadataReferenceProperties Properties)> References { get; }
    /// <summary>Gets the source files, in the order the compiler takes them.</summary>
    public IReadOnlyList<string> Sources { get; }

    /// <summary>Parses a project's command line, once for each reading of the project.</summary>
    public static ProjectCommandLine Of(ProjectFacts project) => Parsed.GetValue(derive: static project => new ProjectCommandLine(project: project), key: project);
}
