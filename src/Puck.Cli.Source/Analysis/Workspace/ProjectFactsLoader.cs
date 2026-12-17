using System.Text.RegularExpressions;
using System.Xml.Linq;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>
/// Reads how each project calls the compiler: one MSBuild run evaluates every project asked for as a build would, stops
/// short of compiling, and writes down the command line. Its intermediate files go into an <c>obj</c> folder of its own, so
/// it neither waits for a build of the checkout nor disturbs one.
/// </summary>
public static partial class ProjectFactsLoader {
    private const char Separator = '\t';
    private const string Intermediate = "obj/puck-analysis";
    // The architecture gate judges a build; here it would only take an answer away from a tree that fails it. A project
    // that targets several frameworks answers once for each. CsWin32 copies the Windows documentation into the comments it
    // generates from a database that takes hundreds of megabytes for each project, and no question here is about it.
    private const string Targets = """
        <Project>
          <Target Name="PuckWithoutInteropDocumentation" BeforeTargets="AssembleCsWin32InputPaths">
            <ItemGroup><ProjectionDocs Remove="@(ProjectionDocs)" /></ItemGroup>
          </Target>
          <Target Name="PuckProjectFacts" Condition="'$(IsCrossTargetingBuild)' != 'true'" DependsOnTargets="Compile;CoreCompile">
            <ItemGroup>
              <_PuckFact Include="path&#9;$(MSBuildProjectFullPath)" />
              <_PuckFact Include="framework&#9;$(TargetFramework)" />
              <_PuckFact Include="name&#9;$(AssemblyName)" />
              <_PuckFact Include="output&#9;$(TargetPath)" />
              <_PuckFact Include="referenced&#9;$(TargetRefPath)" />
              <_PuckFact Include="restored&#9;$(ProjectAssetsFile)" />
              <_PuckFact Include="@(_ResolvedProjectReferencePaths->'reference&#9;%(MSBuildSourceProjectFile)')" />
              <_PuckFact Include="@(ProjectReference->WithMetadataValue('OutputItemType', 'Analyzer')->'reference&#9;%(FullPath)')" />
              <_PuckFact Include="@(CscCommandLineArgs->'argument&#9;%(Identity)')" />
            </ItemGroup>
            <WriteLinesToFile File="$(PuckFactsDirectory)/$([System.Guid]::NewGuid().ToString('N')).facts" Lines="@(_PuckFact)" Overwrite="true" />
          </Target>
        </Project>
        """;
    private const string CrossTargets = """
        <Project>
          <Target Name="PuckProjectFacts">
            <ItemGroup><_PuckFramework Include="$(TargetFrameworks)" /></ItemGroup>
            <MSBuild Projects="$(MSBuildProjectFullPath)" Targets="PuckProjectFacts" Properties="TargetFramework=%(_PuckFramework.Identity);IntermediateOutputPath=$(IntermediateOutputPath)%(_PuckFramework.Identity)/" />
          </Target>
        </Project>
        """;

    // `path(line,column): error CODE: text [project]`, the project the build was in when it failed.
    [GeneratedRegex(pattern: @"^(?:(?<where>.+?)(?:\([\d,-]+\))?\s*:\s*)?(?:\w+ )?error(?: (?<code>\w+))?\s*:\s*(?<text>.*?)(?:\s*\[(?<project>[^\[\]]+?)(?:::[^\]]*)?\])?$")]
    private static partial Regex ErrorLine();
    [GeneratedRegex(pattern: """^Project\("[^"]*"\)\s*=\s*"[^"]*",\s*"(?<path>[^"]+)""", options: RegexOptions.Multiline)]
    private static partial Regex SolutionProject();

    /// <summary>Gets what tells facts read this way from facts another version of this loader read.</summary>
    public static string Version { get; } = Convert.ToHexStringLower(inArray: System.Security.Cryptography.SHA256.HashData(source: System.Text.Encoding.UTF8.GetBytes(s: $"{Targets}{CrossTargets}{string.Join(separator: ';', values: Properties(configuration: "", cross: "", output: "", targets: ""))}")))[..16];

    /// <summary>Whether a file is one this run's build writes beside a project.</summary>
    /// <param name="path">The file's full path.</param>
    public static bool Wrote(string path) => PuckPaths.Slashed(path: path).Contains(comparisonType: StringComparison.OrdinalIgnoreCase, value: $"/{Intermediate}/");
    /// <summary>The C# projects a solution lists.</summary>
    /// <param name="solution">The solution file's full path, <c>.slnx</c> or <c>.sln</c>.</param>
    /// <returns>Their full paths, in order.</returns>
    /// <exception cref="ProjectLoadException">The file is no solution.</exception>
    public static IReadOnlyList<string> ProjectsOf(string solution) {
        try {
            var text = File.ReadAllText(path: solution);
            var listed = (Path.GetExtension(path: solution).Equals(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".slnx")
                ? XDocument.Parse(text: text).Descendants(name: "Project").Select(selector: static project => project.Attribute(name: "Path")?.Value)
                : SolutionProject().Matches(input: text).Select(selector: static match => match.Groups["path"].Value));

            return [.. listed.OfType<string>()
                .Where(predicate: static path => path.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".csproj"))
                .Select(selector: path => Path.GetFullPath(basePath: Path.GetDirectoryName(path: solution)!, path: path.Replace(newChar: '/', oldChar: '\\')))
                .Distinct(comparer: PuckPaths.Comparer)
                .Order(comparer: StringComparer.Ordinal)];
        } catch (Exception exception) when ((exception is System.Xml.XmlException or IOException or UnauthorizedAccessException)) {
            throw new ProjectLoadException(message: $"cannot read {CliPaths.ToDisplay(fullPath: solution)}: {exception.Message}");
        }
    }
    /// <summary>Reads the facts of projects.</summary>
    /// <param name="projects">The project files' full paths.</param>
    /// <param name="configuration">The configuration to read them under.</param>
    /// <param name="directory">The directory the build runs in, whose <c>global.json</c> chooses the SDK.</param>
    /// <param name="cancellationToken">Ends the build.</param>
    /// <returns>What each project's build handed over, and what went wrong.</returns>
    /// <exception cref="ProjectLoadException">The build did not start, or said nothing about any project.</exception>
    public static async Task<(IReadOnlyList<ProjectFacts> Facts, IReadOnlyList<ProjectProblem> Problems)> LoadAsync(IReadOnlyCollection<string> projects, string configuration, string directory, CancellationToken cancellationToken) {
        using var run = RunDirectory.Create(keepOnFailure: false, prefix: "puck-analysis-");
        var targets = Path.Combine(path1: run.Path, path2: "facts.targets");
        var cross = Path.Combine(path1: run.Path, path2: "cross.targets");
        var traversal = Path.Combine(path1: run.Path, path2: "facts.proj");
        var output = Directory.CreateDirectory(path: Path.Combine(path1: run.Path, path2: "facts")).FullName;

        await File.WriteAllTextAsync(cancellationToken: cancellationToken, contents: Targets, path: targets).ConfigureAwait(continueOnCapturedContext: false);
        await File.WriteAllTextAsync(cancellationToken: cancellationToken, contents: CrossTargets, path: cross).ConfigureAwait(continueOnCapturedContext: false);
        new XDocument(content: new XElement(content: [
            new XElement(content: projects.Select(selector: static project => new XElement(content: new XAttribute(name: "Include", value: Escape(text: project)), name: "Each")), name: "ItemGroup"),
            new XElement(content: [
                new XAttribute(name: "Name", value: "Facts"),
                new XElement(content: [new XAttribute(name: "Projects", value: "@(Each)"), new XAttribute(name: "Targets", value: "PuckProjectFacts"), new XAttribute(name: "BuildInParallel", value: "true"), new XAttribute(name: "ContinueOnError", value: "true")], name: "MSBuild"),
            ], name: "Target"),
        ], name: "Project")).Save(fileName: traversal);

        var nodes = Math.Clamp(max: 4, min: 1, value: Math.Min(val1: (Environment.ProcessorCount / 2), val2: projects.Count));
        ChildProcessResult build;

        try {
            build = await ChildProcess.RunAsync(
                arguments: [
                    "msbuild", traversal, "-nologo", "-verbosity:quiet", "-consoleLoggerParameters:ErrorsOnly;NoSummary", $"-maxCpuCount:{nodes}", "-nodeReuse:false", "-target:Facts",
                    .. Properties(configuration: configuration, cross: cross, output: output, targets: targets).Select(selector: static property => $"-property:{property.Name}={Escape(text: property.Value)}"),
                ],
                cancellationToken: cancellationToken,
                environment: new Dictionary<string, string?> { ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1", ["DOTNET_CLI_UI_LANGUAGE"] = "en", ["DOTNET_NOLOGO"] = "1" },
                fileName: "dotnet",
                input: string.Empty,
                workingDirectory: directory
            ).ConfigureAwait(continueOnCapturedContext: false);
        } catch (Exception exception) when ((exception is System.ComponentModel.Win32Exception or InvalidOperationException)) {
            throw new ProjectLoadException(message: $"dotnet did not start: {exception.Message}");
        }

        var facts = Directory.EnumerateFiles(path: output, searchPattern: "*.facts").Select(selector: Parse)
            .OrderBy(comparer: StringComparer.Ordinal, keySelector: static project => project.Path).ThenBy(comparer: StringComparer.Ordinal, keySelector: static project => project.Framework).ToList();
        var problems = Problems(projects: projects, text: $"{build.Stdout}\n{build.Stderr}");

        foreach (var project in projects.Where(predicate: project => !facts.Any(predicate: read => PuckPaths.Comparer.Equals(x: read.Path, y: project)))) {
            if (!problems.Any(predicate: problem => PuckPaths.Comparer.Equals(x: problem.Project, y: project))) {
                problems.Add(item: new ProjectProblem(Message: (File.Exists(path: project) ? "its build ended without calling the compiler" : "the project file does not exist"), Project: project));
            }
        }
        if ((facts.Count == 0) && (build.ExitCode != 0) && (problems.Count == 0)) {
            throw new ProjectLoadException(message: $"dotnet msbuild exited {build.ExitCode}: {Clip(text: $"{build.Stderr}{build.Stdout}")}");
        }
        return (facts, problems);
    }

    // The properties a design-time build is made of: every target a compile needs runs, the compiler itself does not, and no
    // referenced project is built.
    private static IEnumerable<(string Name, string Value)> Properties(string configuration, string output, string targets, string cross) {
        yield return ("Configuration", configuration);
        yield return ("DesignTimeBuild", "true");
        yield return ("BuildingProject", "false");
        yield return ("BuildProjectReferences", "false");
        yield return ("ContinueOnError", "ErrorAndContinue");
        yield return ("ProvideCommandLineArgs", "true");
        yield return ("SkipCompilerExecution", "true");
        yield return ("ShouldUnsetParentConfigurationAndPlatform", "false");
        // An output that never exists, so the compile target is never up to date and always hands its command line over.
        yield return ("NonExistentFile", "__NonExistentSubDir__/__NonExistentFile__");
        yield return ("IntermediateOutputPath", $"{Intermediate}/{configuration}/");
        yield return ("PuckArchitectureGateEnabled", "false");
        yield return ("CustomAfterMicrosoftCommonTargets", targets);
        yield return ("CustomAfterMicrosoftCommonCrossTargetingTargets", cross);
        yield return ("PuckFactsDirectory", output);
        if (OperatingSystem.IsWindows()) {
            var sdk = Path.Combine(path1: Environment.GetFolderPath(folder: Environment.SpecialFolder.ProgramFilesX86), path2: "Windows Kits", path3: "10");

            if (Directory.Exists(path: sdk)) {
                // Use the installed machine SDK without probing unrelated per-user SDK registrations.
                yield return ("TargetPlatformDisplayName", "Windows");
                yield return ("TargetPlatformSdkPath", (PuckPaths.Slashed(path: sdk) + "/"));
            }
        }
    }
    // MSBuild reads these characters of a property or an item as its own syntax.
    private static string Escape(string text) => text.Replace(newValue: "%25", oldValue: "%").Replace(newValue: "%3B", oldValue: ";").Replace(newValue: "%2C", oldValue: ",")
        .Replace(newValue: "%24", oldValue: "$").Replace(newValue: "%40", oldValue: "@").Replace(newValue: "%28", oldValue: "(").Replace(newValue: "%29", oldValue: ")")
        .Replace(newValue: "%2A", oldValue: "*").Replace(newValue: "%3F", oldValue: "?");
    private static ProjectFacts Parse(string file) {
        var lines = File.ReadLines(path: file).Select(selector: static line => line.Split(count: 2, separator: Separator)).Where(predicate: static line => (line.Length == 2)).ToLookup(
            comparer: StringComparer.Ordinal,
            elementSelector: static line => line[1],
            keySelector: static line => line[0]
        );

        return new ProjectFacts(
            Arguments: [.. lines["argument"]],
            Framework: One(key: "framework"),
            Name: One(key: "name"),
            Output: Full(path: One(key: "output")),
            Path: Path.GetFullPath(path: One(key: "path")),
            ReferenceOutput: Full(path: One(key: "referenced")),
            References: [.. lines["reference"].Where(predicate: static path => (path.Length > 0)).Select(selector: Path.GetFullPath).Distinct(comparer: PuckPaths.Comparer)],
            Restored: Full(path: One(key: "restored"))
        );

        string One(string key) => (lines[key].FirstOrDefault() ?? string.Empty);
        static string Full(string path) => ((path.Length == 0) ? string.Empty : Path.GetFullPath(path: path));
    }
    private static List<ProjectProblem> Problems(string text, IReadOnlyCollection<string> projects) {
        var problems = new List<ProjectProblem>();

        foreach (var line in text.Split(options: StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries, separator: '\n')) {
            if (ErrorLine().Match(input: line) is not { Success: true } match) { continue; }
            var code = match.Groups["code"].Value;
            var named = (match.Groups["project"].Success ? match.Groups["project"].Value : match.Groups["where"].Value);
            var project = (projects.FirstOrDefault(predicate: project => PuckPaths.Comparer.Equals(x: project, y: named)) ?? (named.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".csproj") ? named : string.Empty));

            problems.Add(item: new ProjectProblem(Message: $"{((code.Length > 0) ? $"{code}: " : "")}{match.Groups["text"].Value}", Project: project));
        }
        return [.. problems.Distinct()];
    }
    private static string Clip(string text) => ((text.Trim() is { Length: > 600 } trimmed) ? trimmed[..600] : text.Trim());
}
