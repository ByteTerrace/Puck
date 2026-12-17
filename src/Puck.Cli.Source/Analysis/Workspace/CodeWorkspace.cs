using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Host.Mef;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>A session that may not run the checkout's build found that the answer needs one.</summary>
public sealed class CodeBuildNeededException(string message) : InvalidOperationException(message: message);

/// <summary>A target's projects compiled from one state of its tree.</summary>
/// <param name="Commit">The commit checked out, or <see langword="null"/>.</param>
/// <param name="Facts">The projects' facts.</param>
/// <param name="Gaps">What each project lacks, by project file; what belongs to no one project is under the empty name.</param>
/// <param name="Links">The projects whose assemblies each project compiles against, by project file.</param>
/// <param name="MissingAnalyzers">The analyzers that do not exist, each with the projects that name it.</param>
/// <param name="Solution">The projects and documents, each document holding the state's text.</param>
/// <param name="Tree">The state.</param>
public sealed record CodeSnapshot(
    CodeTree Tree,
    ProjectFactsSet Facts,
    Solution Solution,
    string? Commit,
    ILookup<string, string> Gaps,
    ILookup<string, string> Links,
    ILookup<string, string> MissingAnalyzers
) {
    /// <summary>Confines the snapshot to one project and the projects it compiles against.</summary>
    /// <param name="project">The project file, or <see langword="null"/> for every project.</param>
    /// <returns>The solution holding them alone, with what it covers.</returns>
    public (Solution Solution, CodeCoverage Coverage) Confine(string? project) {
        var all = Facts.Projects.Select(selector: static facts => facts.Path).Concat(second: Facts.Listed).ToHashSet(comparer: PuckPaths.Comparer);
        var within = all;
        var solution = Solution;

        if (project is not null) {
            var pending = new Queue<string>(collection: [project]);

            within = new HashSet<string>(comparer: PuckPaths.Comparer);
            while (pending.TryDequeue(result: out var next)) {
                if (within.Add(item: next)) { foreach (var link in Links[next]) { pending.Enqueue(item: link); } }
            }
            foreach (var outside in solution.Projects.Where(predicate: candidate => !within.Contains(item: candidate.FilePath!)).Select(selector: static candidate => candidate.Id).ToList()) { solution = solution.RemoveProject(projectId: outside); }
        }
        return (solution, new CodeCoverage(
            Commit: Commit,
            Files: 0,
            Gaps: [.. within.Append(element: string.Empty).SelectMany(selector: path => Gaps[path]).Distinct().Order(comparer: StringComparer.Ordinal)],
            Loaded: solution.Projects.Select(selector: static loaded => loaded.FilePath!).Distinct(comparer: PuckPaths.Comparer).Count(),
            Notices: [.. MissingAnalyzers.Select(selector: missing => (missing.Key, Count: missing.Count(predicate: within.Contains))).Where(predicate: static missing => (missing.Count > 0)).OrderBy(comparer: StringComparer.Ordinal, keySelector: static missing => missing.Key)
                .Select(selector: missing => $"skipping analyzer {CliPaths.ToDisplay(fullPath: missing.Key, relativeTo: Tree.Root)} in {missing.Count} project(s): the file does not exist; build it to include what it generates.")],
            Projects: within.Count,
            State: Tree.State
        ));
    }
}

/// <summary>
/// The compiler's view of a target, moved from one state of its tree to the next. A new instance and one that has followed
/// the tree through any number of edits hold the same projects, documents and options for the same state, so an answer does
/// not depend on which gave it. What an edit leaves alone stays compiled.
/// </summary>
public sealed class CodeWorkspace : IDisposable {
    // Facts are read again when the tree changed while a build read them; a tree edited through this many builds in a row
    // is still being written.
    private const int LoadAttempts = 5;
    /// <summary>What a project lacks whose packages were never resolved.</summary>
    public const string NotRestored = "it is not restored";

    private readonly Dictionary<(string Path, string Framework), ProjectId> m_ids = [];
    private readonly Dictionary<(string Path, string Framework), IReadOnlyList<string>> m_gaps = [];
    private readonly Dictionary<(string Path, string Framework), IReadOnlyList<ProjectId>> m_links = [];
    private readonly Dictionary<string, (Sha256Digest? Digest, MetadataReference Reference)> m_metadata = new(comparer: PuckPaths.Comparer);
    private readonly SemaphoreSlim m_gate = new(initialCount: 1);
    private readonly string m_factsPath;
    private readonly AdhocWorkspace m_host = new(host: MefHostServices.DefaultHost);
    private readonly bool m_keeps;

    private Dictionary<(string Path, string Framework), ProjectFacts> m_built = [];
    private CodeSnapshot? m_current;

    /// <summary>Initializes the view of a target. Nothing is read until <see cref="MoveAsync"/>.</summary>
    /// <param name="target">The solution or project.</param>
    /// <param name="generators">The generators an earlier view of the target loaded, or <see langword="null"/>. What a
    /// generator keeps in its own statics stays for the life of the process, so a process loads each once.</param>
    public CodeWorkspace(CodeTarget target, SourceGenerators? generators = null) {
        Target = target;
        Directory = StoreOf(root: target.Root);
        m_factsPath = Path.Combine(path1: Directory, path2: $"{Convert.ToHexStringLower(inArray: System.Security.Cryptography.SHA256.HashData(source: System.Text.Encoding.UTF8.GetBytes(s: $"{PuckPaths.Key(path: target.Path)}|{target.Configuration}")))[..16]}.facts");
        // Only a checkout keeps facts: its git directory goes when the checkout does.
        m_keeps = (CodeTree.GitDirectory(start: target.Root) is not null);
        Generators = (generators ?? new SourceGenerators(directory: Directory));
    }

    /// <summary>Gets the directory a target's facts and compiled generators are kept in.</summary>
    public string Directory { get; }
    /// <summary>Gets the source generators loaded so far.</summary>
    public SourceGenerators Generators { get; }
    /// <summary>Gets the solution or project.</summary>
    public CodeTarget Target { get; }

    /// <summary>The directory a checkout's analysis keeps its files in: inside the git directory that is the checkout's own,
    /// so it is never part of the tree and goes when the worktree is removed.</summary>
    /// <param name="root">The checkout's root.</param>
    /// <returns>The directory's full path.</returns>
    public static string StoreOf(string root) => Path.Combine(path1: (CodeTree.GitDirectory(start: root) ?? Path.Combine(path1: Path.GetTempPath(), path2: "puck-analysis-unkept")), path2: "puck-analysis");

    /// <summary>Moves to the state the tree is in now.</summary>
    /// <param name="mayBuild">Whether the checkout's build may run, which executes what its project files say.</param>
    /// <param name="cancellationToken">Cancels the move; the workspace then stays where it was.</param>
    /// <returns>The state's snapshot, which later moves leave as it is.</returns>
    /// <exception cref="CodeTreeChangingException">The tree kept changing.</exception>
    /// <exception cref="ProjectLoadException">No project could be read.</exception>
    /// <exception cref="CodeBuildNeededException">The state needs a build and <paramref name="mayBuild"/> is off.</exception>
    public async Task<CodeSnapshot> MoveAsync(bool mayBuild, CancellationToken cancellationToken) {
        await m_gate.WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        try {
            var kept = (m_current?.Facts ?? (m_keeps ? ProjectFactsSet.Open(path: m_factsPath, target: Target) : null));
            var facts = kept;
            var tree = m_current?.Tree;

            for (var attempt = 0; ; attempt++) {
                var known = tree;

                tree = await CodeTree.ReadAsync(cancellationToken: cancellationToken, named: (facts?.Named() ?? [Target.Path]), previous: path => known?.Files.GetValueOrDefault(key: path), root: Target.Root, walk: true).ConfigureAwait(continueOnCapturedContext: false);
                // What went wrong when the projects were last read may have been put right where no file here shows it.
                var stale = facts?.Stale(retry: ((attempt == 0) && mayBuild), tree: tree);

                if (stale is { None: true }) { break; }
                if (!mayBuild) { throw new CodeBuildNeededException(message: ((stale is null) ? "this checkout's projects have not been read yet" : $"{CliPaths.ToDisplay(fullPath: stale.Why, relativeTo: Target.Root)} changed since this checkout's projects were read")); }
                if (attempt == LoadAttempts) { throw new CodeTreeChangingException(message: $"{CliPaths.ToDisplay(fullPath: stale!.Why, relativeTo: Target.Root)} changed again each time the projects were read. Run the command again once it stands still."); }
                facts = ((facts is null)
                    ? await ProjectFactsSet.LoadAsync(cancellationToken: cancellationToken, target: Target, tree: tree).ConfigureAwait(continueOnCapturedContext: false)
                    : await facts.UpdateAsync(cancellationToken: cancellationToken, stale: stale!, tree: tree).ConfigureAwait(continueOnCapturedContext: false));
            }
            if (!ReferenceEquals(objA: facts, objB: kept) && m_keeps) { Keep(facts: facts!); }
            if ((m_current is null) || !ReferenceEquals(objA: facts, objB: m_current.Facts) || (tree.State != m_current.Tree.State) || (m_current.Gaps.Count > 0)) {
                m_current = await BuildAsync(cancellationToken: cancellationToken, facts: facts!, mayBuild: mayBuild, tree: tree).ConfigureAwait(continueOnCapturedContext: false);
            }
            return m_current;
        } finally {
            _ = m_gate.Release();
        }
    }
    public void Dispose() {
        m_host.Dispose();
        m_gate.Dispose();
    }

    private void Keep(ProjectFactsSet facts) {
        try {
            facts.Save(path: m_factsPath);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            // A session that cannot write the git directory answers all the same; the next one reads the projects again.
        }
    }

    private async Task<CodeSnapshot> BuildAsync(CodeTree tree, ProjectFactsSet facts, bool mayBuild, CancellationToken cancellationToken) {
        var gaps = new List<(string Project, string Gap)>();
        var missing = new List<(string Analyzer, string Project)>();
        var solution = (m_current?.Solution ?? m_host.CurrentSolution);
        var before = m_current?.Tree;
        var outputs = new Dictionary<string, ProjectFacts>(comparer: PuckPaths.Comparer);

        foreach (var project in facts.Projects) {
            foreach (var output in new[] { project.Output, project.ReferenceOutput }) { if (output.Length > 0) { outputs[output] = project; } }
        }
        foreach (var problem in facts.Problems) { gaps.Add(item: (problem.Project, $"{((problem.Project.Length > 0) ? CliPaths.ToDisplay(fullPath: problem.Project, relativeTo: tree.Root) : "the build")}: {problem.Message}")); }

        // Projects whose command line changed, whose files or references came or went, or that lacked something are made
        // anew; the rest keep what is compiled and take the texts that changed. An interrupted move leaves the last one's
        // solution, so what must go is read off it rather than remembered.
        var built = facts.Projects.ToDictionary(keySelector: static project => (project.Path, project.Framework));

        foreach (var key in built.Keys) { _ = m_ids.TryAdd(key: key, value: ProjectId.CreateNewId(debugName: Path.GetFileNameWithoutExtension(path: key.Path))); }
        var renewed = facts.Projects.Where(predicate: project => {
            var key = (project.Path, project.Framework);
            var command = ProjectCommandLine.Of(project: project);

            return (!solution.ContainsProject(projectId: m_ids[key]) || !m_built.TryGetValue(key: key, value: out var old) || !(ReferenceEquals(objA: old, objB: project) || old.SameAs(other: project)) ||
                (m_gaps[key].Count > 0) || !m_links[key].SequenceEqual(second: LinksOf(command: command, outputs: outputs, project: project)) ||
                command.Files.Any(predicate: path => (tree.Files.ContainsKey(key: path) != before!.Files.ContainsKey(key: path))) ||
                command.References.Any(predicate: reference => (tree.Files.GetValueOrDefault(key: reference.Path)?.Digest != before!.Files.GetValueOrDefault(key: reference.Path)?.Digest)));
        }).ToList();
        var kept = built.Values.Except(second: renewed).Select(selector: project => m_ids[(project.Path, project.Framework)]).ToHashSet();

        foreach (var id in solution.ProjectIds.Where(predicate: id => !kept.Contains(item: id)).ToList()) { solution = solution.RemoveProject(projectId: id); }
        foreach (var project in renewed) { solution = solution.AddProject(projectInfo: Describe(outputs: outputs, project: project, tree: tree)); }
        if (before is not null) {
            foreach (var file in tree.Files.Values) {
                if (before.Files.TryGetValue(key: file.Path, value: out var old) && (old.Digest != file.Digest)) { solution = WithText(file: file, solution: solution); }
            }
        }
        foreach (var key in built.Keys) { gaps.AddRange(collection: m_gaps[key].Select(selector: gap => (key.Path, gap))); }
        solution = await WithGeneratorsAsync(cancellationToken: cancellationToken, facts: facts, gaps: gaps, mayBuild: mayBuild, missing: missing, outputs: outputs, solution: solution, tree: tree).ConfigureAwait(continueOnCapturedContext: false);
        m_built = built;
        return new CodeSnapshot(
            Commit: GitHead.Of(start: tree.Root),
            Facts: facts,
            Gaps: gaps.ToLookup(comparer: PuckPaths.Comparer, elementSelector: static pair => pair.Gap, keySelector: static pair => pair.Project),
            Links: facts.Projects.SelectMany(selector: project => ProjectCommandLine.Of(project: project).References.Where(predicate: reference => outputs.ContainsKey(key: reference.Path)).Select(selector: reference => (From: project.Path, To: outputs[reference.Path].Path)))
                .ToLookup(comparer: PuckPaths.Comparer, elementSelector: static link => link.To, keySelector: static link => link.From),
            MissingAnalyzers: missing.ToLookup(comparer: PuckPaths.Comparer, elementSelector: static pair => pair.Project, keySelector: static pair => pair.Analyzer),
            Solution: solution,
            Tree: tree
        );
    }
    // The projects whose assemblies a project compiles against, in the order it names them.
    private IEnumerable<ProjectId> LinksOf(ProjectFacts project, ProjectCommandLine command, IReadOnlyDictionary<string, ProjectFacts> outputs) => command.References
        .Select(selector: reference => outputs.GetValueOrDefault(key: reference.Path)).OfType<ProjectFacts>()
        .Where(predicate: referenced => !ReferenceEquals(objA: referenced, objB: project)).Select(selector: referenced => m_ids[(referenced.Path, referenced.Framework)]);
    private static Solution WithText(Solution solution, CodeFile file) {
        foreach (var id in solution.GetDocumentIdsWithFilePath(filePath: file.Path)) {
            var text = CodeText.Of(file: file);

            solution = ((solution.GetDocument(documentId: id) is not null)
                ? solution.WithDocumentText(documentId: id, text: text)
                : ((solution.GetAdditionalDocument(documentId: id) is not null)
                    ? solution.WithAdditionalDocumentText(documentId: id, text: text)
                    : solution.WithAnalyzerConfigDocumentText(documentId: id, text: text)));
        }
        return solution;
    }
    private ProjectInfo Describe(ProjectFacts project, IReadOnlyDictionary<string, ProjectFacts> outputs, CodeTree tree) {
        var gaps = new List<string>();
        var command = ProjectCommandLine.Of(project: project);
        var id = m_ids[(project.Path, project.Framework)];
        var references = new List<ProjectReference>();
        var metadata = new List<MetadataReference>();

        // A build read for its command line alone does not mind a missing restore, and leaves every package out.
        if ((project.Restored.Length > 0) && !tree.Files.ContainsKey(key: project.Restored)) { gaps.Add(item: $"{CliPaths.ToDisplay(fullPath: project.Path, relativeTo: tree.Root)}: {NotRestored}"); }
        foreach (var error in command.Arguments.Errors) { gaps.Add(item: $"{project.Title}: {error.GetMessage()}"); }
        foreach (var (path, properties) in command.References) {
            if (outputs.TryGetValue(key: path, value: out var referenced) && !ReferenceEquals(objA: referenced, objB: project)) {
                references.Add(item: new ProjectReference(aliases: properties.Aliases, embedInteropTypes: properties.EmbedInteropTypes, projectId: m_ids[(referenced.Path, referenced.Framework)]));
            } else if (Metadata(path: path, tree: tree) is { } reference) {
                metadata.Add(item: reference.WithProperties(properties: properties));
            } else {
                gaps.Add(item: $"{project.Title}: the referenced assembly {CliPaths.ToDisplay(fullPath: path, relativeTo: tree.Root)} does not exist");
            }
        }
        var info = ProjectInfo.Create(
            additionalDocuments: Documents(paths: command.Additional),
            assemblyName: project.Name,
            compilationOptions: command.Arguments.CompilationOptions.WithAssemblyIdentityComparer(comparer: DesktopAssemblyIdentityComparer.Default),
            documents: Documents(paths: command.Sources),
            filePath: project.Path,
            id: id,
            language: LanguageNames.CSharp,
            metadataReferences: metadata,
            name: project.Title,
            outputFilePath: project.Output,
            parseOptions: command.Arguments.ParseOptions,
            projectReferences: references.DistinctBy(keySelector: static reference => reference.ProjectId),
            version: VersionStamp.Create()
        ).WithAnalyzerConfigDocuments(analyzerConfigDocuments: Documents(paths: command.Configurations));

        m_gaps[(project.Path, project.Framework)] = gaps;
        m_links[(project.Path, project.Framework)] = [.. LinksOf(command: command, outputs: outputs, project: project)];
        return info;

        List<DocumentInfo> Documents(IReadOnlyList<string> paths) {
            var documents = new List<DocumentInfo>(capacity: paths.Count);

            foreach (var path in paths) {
                if (!tree.Files.TryGetValue(key: path, value: out var file)) {
                    gaps.Add(item: $"{project.Title}: {CliPaths.ToDisplay(fullPath: path, relativeTo: tree.Root)} does not exist");
                    continue;
                }
                documents.Add(item: DocumentInfo.Create(
                    filePath: path,
                    id: DocumentId.CreateNewId(debugName: path, projectId: id),
                    loader: TextLoader.From(textAndVersion: TextAndVersion.Create(filePath: path, text: CodeText.Of(file: file), version: VersionStamp.Create())),
                    name: Path.GetFileName(path: path)
                ));
            }
            return documents;
        }
    }

    // A package's or the SDK's assembly never changes in place. One under the checkout does when it is built, so the state
    // holds its bytes, and a reference made from them holds no file the next build replaces.
    private MetadataReference? Metadata(string path, CodeTree tree) {
        var file = tree.Files.GetValueOrDefault(key: path);

        if (m_metadata.TryGetValue(key: path, value: out var known) && (known.Digest == file?.Digest)) { return known.Reference; }
        if ((file is null) && !File.Exists(path: path)) { return null; }
        MetadataReference reference = ((file is null)
            ? MetadataReference.CreateFromFile(path: path)
            : MetadataReference.CreateFromImage(filePath: path, peImage: file.Content));

        m_metadata[path] = (file?.Digest, reference);
        return reference;
    }

    // The generators each project compiles with. A generator another project builds is compiled from that project first; a
    // changed one replaces what it generated everywhere.
    private async Task<Solution> WithGeneratorsAsync(Solution solution, CodeTree tree, ProjectFactsSet facts, IReadOnlyDictionary<string, ProjectFacts> outputs, List<(string Project, string Gap)> gaps, List<(string Analyzer, string Project)> missing, bool mayBuild, CancellationToken cancellationToken) {
        var compiled = new Dictionary<string, AnalyzerFileReference?>(comparer: PuckPaths.Comparer);

        foreach (var path in facts.Projects.SelectMany(selector: static project => ProjectCommandLine.Of(project: project).Analyzers).Distinct(comparer: PuckPaths.Comparer)) {
            if (!outputs.TryGetValue(key: path, value: out var source)) { continue; }
            var version = KeyOf(facts: facts, outputs: outputs, project: source, tree: tree);

            // A generator runs here, with this process's rights, as a build does.
            if (!mayBuild && !Generators.Holds(version: version)) { throw new CodeBuildNeededException(message: $"the generator {source.Title} changed since it was last compiled"); }
            var (reference, problem) = await Generators.CompileAsync(cancellationToken: cancellationToken, key: version, project: solution.GetProject(projectId: m_ids[(source.Path, source.Framework)])!).ConfigureAwait(continueOnCapturedContext: false);

            compiled[path] = reference;
            if (problem is not null) {
                foreach (var user in facts.Projects.Where(predicate: project => ProjectCommandLine.Of(project: project).Analyzers.Contains(comparer: PuckPaths.Comparer, value: path))) { gaps.Add(item: (user.Path, $"{source.Title} does not compile, so what it generates is missing: {problem}")); }
            }
        }
        foreach (var project in facts.Projects) {
            var id = m_ids[(project.Path, project.Framework)];
            var paths = ProjectCommandLine.Of(project: project).Analyzers;
            var generators = new List<AnalyzerReference>();

            foreach (var path in paths) {
                if (compiled.TryGetValue(key: path, value: out var own)) {
                    if (own is not null) { generators.Add(item: own); }
                } else if (!File.Exists(path: path)) {
                    missing.Add(item: (path, project.Path));
                } else {
                    if (!mayBuild && tree.Files.TryGetValue(key: path, value: out var file) && !Generators.Holds(version: SourceGenerators.VersionOf(file: file))) { throw new CodeBuildNeededException(message: $"the analyzer {CliPaths.ToDisplay(fullPath: path, relativeTo: tree.Root)} has not been loaded yet"); }
                    if (Generators.Of(file: tree.Files.GetValueOrDefault(key: path), path: path, problem: out var problem) is { } reference) { generators.Add(item: reference); }
                    if (problem is not null) { gaps.Add(item: (project.Path, $"the generator {CliPaths.ToDisplay(fullPath: path, relativeTo: tree.Root)} did not load: {problem}")); }
                }
            }
            if (!solution.GetProject(projectId: id)!.AnalyzerReferences.SequenceEqual(comparer: ReferenceEqualityComparer.Instance, second: generators)) {
                solution = solution.WithProjectAnalyzerReferences(analyzerReferences: generators, projectId: id);
            }
        }
        return solution;
    }
    // Everything a generator's own compilation reads: its command line and texts, and those of the projects it references.
    private static string KeyOf(ProjectFacts project, ProjectFactsSet facts, IReadOnlyDictionary<string, ProjectFacts> outputs, CodeTree tree) {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(hashAlgorithm: System.Security.Cryptography.HashAlgorithmName.SHA256);
        var digest = new byte[Sha256Digest.SizeInBytes];
        var seen = new HashSet<string>(comparer: PuckPaths.Comparer);
        var pending = new Queue<ProjectFacts>(collection: [project]);

        while (pending.TryDequeue(result: out var next)) {
            if (!seen.Add(item: next.Path)) { continue; }
            var command = ProjectCommandLine.Of(project: next);

            foreach (var argument in next.Arguments) { hash.AppendData(data: System.Text.Encoding.UTF8.GetBytes(s: $"{argument}\0")); }
            foreach (var path in command.Files) {
                if (!tree.Files.TryGetValue(key: path, value: out var file)) { continue; }
                file.Digest.CopyTo(destination: digest);
                hash.AppendData(data: digest);
            }
            foreach (var (path, _) in command.References) { if (outputs.TryGetValue(key: path, value: out var referenced)) { pending.Enqueue(item: referenced); } }
        }
        return Convert.ToHexStringLower(inArray: hash.GetHashAndReset())[..32];
    }
}
