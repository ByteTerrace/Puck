using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Host.Mef;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>A session that may not run the checkout's build found that the answer needs one.</summary>
public sealed class CodeBuildNeededException(string message) : InvalidOperationException(message: message);
/// <summary>A target's projects compiled from one state of its tree.</summary>
/// <param name="Facts">The projects' facts.</param>
/// <param name="Gaps">What each project lacks, by project file; what belongs to no one project is under the empty name.</param>
/// <param name="Links">The projects whose assemblies each project compiles against, by project file.</param>
/// <param name="MissingAnalyzers">The analyzers that do not exist, each with the projects that name it.</param>
/// <param name="Solution">The projects and documents, each document holding the state's text. What generators made is among
/// them as ordinary documents.</param>
/// <param name="Texts">Every file the documents hold, by full path: the state's, and the generated ones.</param>
/// <param name="Tree">The state.</param>
public sealed record CodeSnapshot(
    CodeTree Tree,
    ProjectFactsSet Facts,
    Solution Solution,
    IReadOnlyDictionary<string, CodeFile> Texts,
    ILookup<string, string> Gaps,
    ILookup<string, string> Links,
    ILookup<string, string> MissingAnalyzers
) {
    internal System.Collections.Concurrent.ConcurrentDictionary<(string Root, string Under), IReadOnlyList<(DocumentId DocumentId, string Path)>> AnatomyFiles { get; } = new();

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
            Commit: Tree.Commit,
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
    private readonly Dictionary<ProjectId, IReadOnlyList<CodeFile>> m_attached = [];
    private readonly Dictionary<string, (Sha256Digest? Digest, MetadataReference Reference)> m_metadata = new(comparer: PuckPaths.Comparer);
    private readonly SemaphoreSlim m_gate = new(initialCount: 1);

    private readonly string m_factsPath;

    private readonly AdhocWorkspace m_host = new(host: MefHostServices.DefaultHost);

    private readonly bool m_keeps;

    private Dictionary<(string Path, string Framework), ProjectFacts> m_built = [];
    private readonly HashSet<(string Path, string Framework)> m_generated = [];
    private readonly Dictionary<(string Path, string Framework), GeneratedProject> m_made = [];

    private CodeSnapshot? m_current;

    /// <summary>Initializes the view of a target. Nothing is read until <see cref="MoveAsync"/>.</summary>
    /// <param name="target">The solution or project.</param>
    /// <param name="earlier">An earlier view of the target, whose generators and what they made this one takes over; or
    /// <see langword="null"/>. What a generator keeps in its own statics stays for the life of the process, so a process
    /// loads each once.</param>
    public CodeWorkspace(CodeTarget target, CodeWorkspace? earlier = null) {
        Target = target;
        Directory = StoreOf(root: target.Root);
        m_factsPath = Path.Combine(path1: Directory, path2: $"{Convert.ToHexStringLower(inArray: System.Security.Cryptography.SHA256.HashData(source: System.Text.Encoding.UTF8.GetBytes(s: $"{PuckPaths.Key(path: target.Path)}|{target.Configuration}")))[..16]}.facts");
        // Only a checkout keeps facts: its git directory goes when the checkout does.
        m_keeps = (CodeTree.GitDirectory(start: target.Root) is not null);
        Generation = (earlier?.Generation ?? new SourceGeneration(directory: Directory));
        Generators = (earlier?.Generators ?? new SourceGenerators(directory: Directory));
    }

    /// <summary>Gets the directory a target's facts and compiled generators are kept in.</summary>
    public string Directory { get; }
    /// <summary>Gets what the projects' generators made.</summary>
    public SourceGeneration Generation { get; }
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
    /// <param name="neededProjects">When non-null, generator misses are only run for these projects and their transitive
    /// dependencies; <see langword="null"/> covers every project in the target.</param>
    /// <param name="requireWhole">Skip generation when the caller will refuse a known gap in the whole target.</param>
    /// <returns>The state's snapshot, which later moves leave as it is.</returns>
    /// <exception cref="CodeTreeChangingException">The tree kept changing.</exception>
    /// <exception cref="ProjectLoadException">No project could be read.</exception>
    /// <exception cref="CodeBuildNeededException">The state needs a build and <paramref name="mayBuild"/> is off.</exception>
    public async Task<CodeSnapshot> MoveAsync(bool mayBuild, CancellationToken cancellationToken, IReadOnlySet<string>? neededProjects = null, bool requireWhole = false) {
        await m_gate.WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        try {
            var kept = (m_current?.Facts ?? (m_keeps ? ProjectFactsSet.Open(path: m_factsPath, target: Target) : null));
            var facts = kept;
            var tree = m_current?.Tree;

            for (var attempt = 0; ; attempt++) {
                var known = tree;

                tree = await CodeTree.ReadAsync(cancellationToken: cancellationToken, named: (facts?.Named() ?? [Target.Path]), previous: path => known?.Files.GetValueOrDefault(key: path), previousCommit: known?.Commit, root: Target.Root, walk: true).ConfigureAwait(continueOnCapturedContext: false);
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
                m_current = await BuildAsync(cancellationToken: cancellationToken, facts: facts!, mayBuild: mayBuild, neededProjects: neededProjects, requireWhole: requireWhole, tree: tree).ConfigureAwait(continueOnCapturedContext: false);
                // Finish writes under the same gate as the move. Once the caller has an answer
                // it can remove the checkout immediately, including the generator store.
                if (m_keeps) { Generation.Save(); }
            } else {
                if (NeedsGeneration(facts: facts!, neededProjects: neededProjects)) {
                    m_current = await CompleteGeneratedAsync(cancellationToken: cancellationToken, current: m_current, facts: facts!, mayBuild: mayBuild, neededProjects: neededProjects, tree: tree).ConfigureAwait(continueOnCapturedContext: false);
                    if (m_keeps) { Generation.Save(); }
                }
                if (tree.Commit != m_current.Tree.Commit) {
                    m_current = m_current with { Tree = tree };
                }
            }
            return m_current;
        } finally {
            _ = m_gate.Release();
        }
    }
    /// <summary>Compiles source projects of the last state that no question has needed yet, the ones most others
    /// reference first, so that the next question about a new name finds them ready.</summary>
    /// <param name="jobs">How many to compile at once.</param>
    /// <param name="cancellationToken">Stops it; what is compiled stays.</param>
    /// <param name="mayContinue">Optional predicate polled before compiling each project; returning <see langword="false"/> stops early.</param>
    public async Task WarmAsync(int jobs, CancellationToken cancellationToken, Func<bool>? mayContinue = null) {
        if ((m_current is not { } current) || (current.Gaps.Count != 0)) { return; }
        var production = Path.Combine(path1: Target.Root, path2: "src");
        var projects = current.Solution.GetProjectDependencyGraph().GetTopologicallySortedProjects(cancellationToken: cancellationToken);
        // Do not parse and bind every test just in case. A query still searches every project.
        if (System.IO.Directory.Exists(path: production)) {
            projects = projects.Where(predicate: id => PuckPaths.IsWithin(path: current.Solution.GetProject(projectId: id)!.FilePath!, root: production));
        }

        await Parallel.ForEachAsync(
            body: async (id, token) => {
                if (mayContinue?.Invoke() is false) { return; }
                _ = await current.Solution.GetProject(projectId: id)!.GetCompilationAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);
            },
            parallelOptions: new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = jobs },
            source: projects
        ).ConfigureAwait(continueOnCapturedContext: false);
    }
    public void Dispose() {
        m_host.Dispose();
        m_gate.Dispose();
    }

    private void Keep(ProjectFactsSet facts) {
        try {
            facts.Save(path: m_factsPath);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            // A session that cannot write the git directory answers all the same; the next one reads the projects again.
        }
    }
    private async Task<CodeSnapshot> BuildAsync(CodeTree tree, ProjectFactsSet facts, bool mayBuild, IReadOnlySet<string>? neededProjects, bool requireWhole, CancellationToken cancellationToken) {
        var gaps = new List<(string Project, string Gap)>();
        var missing = new List<(string Analyzer, string Project)>();
        var solution = (m_current?.Solution ?? m_host.CurrentSolution);
        var before = m_current?.Tree;
        var outputs = OutputsOf(facts: facts);

        m_generated.Clear();
        m_made.Clear();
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
        var texts = new Dictionary<string, CodeFile>(collection: tree.Files, comparer: PuckPaths.Comparer);

        // A scoped question may still have complete coverage. A snapshot with gaps always comes back
        // through BuildAsync, including when the next question explicitly accepts partial results.
        if (!requireWhole || (neededProjects is not null) || (gaps.Count == 0)) {
            solution = await WithGeneratedAsync(cancellationToken: cancellationToken, facts: facts, gaps: gaps, mayBuild: mayBuild, missing: missing, neededProjects: neededProjects, outputs: outputs, solution: solution, texts: texts, tree: tree).ConfigureAwait(continueOnCapturedContext: false);
        }
        m_built = built;
        return new CodeSnapshot(
            Facts: facts,
            Gaps: gaps.ToLookup(comparer: PuckPaths.Comparer, elementSelector: static pair => pair.Gap, keySelector: static pair => pair.Project),
            Links: facts.Projects.SelectMany(selector: project => ProjectCommandLine.Of(project: project).References.Where(predicate: reference => outputs.ContainsKey(key: reference.Path)).Select(selector: reference => (From: project.Path, To: outputs[reference.Path].Path)))
                .ToLookup(comparer: PuckPaths.Comparer, elementSelector: static link => link.To, keySelector: static link => link.From),
            MissingAnalyzers: missing.ToLookup(comparer: PuckPaths.Comparer, elementSelector: static pair => pair.Project, keySelector: static pair => pair.Analyzer),
            Solution: solution,
            Texts: texts,
            Tree: tree
        );
    }
    private bool NeedsGeneration(ProjectFactsSet facts, IReadOnlySet<string>? neededProjects) =>
        facts.Projects.Any(predicate: project => (!m_generated.Contains(item: (project.Path, project.Framework)) && ((neededProjects is null) || neededProjects.Contains(item: project.Path))));
    private async Task<CodeSnapshot> CompleteGeneratedAsync(CodeSnapshot current, CodeTree tree, ProjectFactsSet facts, bool mayBuild, IReadOnlySet<string>? neededProjects, CancellationToken cancellationToken) {
        var gaps = new List<(string Project, string Gap)>();
        var missing = new List<(string Analyzer, string Project)>();
        var outputs = OutputsOf(facts: facts);
        var texts = new Dictionary<string, CodeFile>(collection: current.Texts, comparer: PuckPaths.Comparer);
        var solution = await WithGeneratedAsync(cancellationToken: cancellationToken, facts: facts, gaps: gaps, mayBuild: mayBuild, missing: missing, neededProjects: neededProjects, outputs: outputs, solution: current.Solution, texts: texts, tree: tree).ConfigureAwait(continueOnCapturedContext: false);

        return current with {
            Gaps = current.Gaps.SelectMany(selector: group => group.Select(selector: gap => (Project: group.Key, Gap: gap))).Concat(second: gaps).Distinct()
                .ToLookup(comparer: PuckPaths.Comparer, elementSelector: static pair => pair.Gap, keySelector: static pair => pair.Project),
            MissingAnalyzers = current.MissingAnalyzers.SelectMany(selector: group => group.Select(selector: project => (Analyzer: group.Key, Project: project))).Concat(second: missing).Distinct()
                .ToLookup(comparer: PuckPaths.Comparer, elementSelector: static pair => pair.Project, keySelector: static pair => pair.Analyzer),
            Solution = solution,
            Texts = texts,
        };
    }
    // The assemblies the projects build, under each path another project can name them by.
    private static Dictionary<string, ProjectFacts> OutputsOf(ProjectFactsSet facts) {
        var outputs = new Dictionary<string, ProjectFacts>(comparer: PuckPaths.Comparer);

        foreach (var project in facts.Projects) {
            foreach (var output in new[] { project.Output, project.ReferenceOutput }) { if (output.Length > 0) { outputs[output] = project; } }
        }
        return outputs;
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
                    loader: new CodeFileTextLoader(file: file),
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
    // A generator can read generated declarations and constants in any referenced project. Run each
    // ready frontier together, and publish its outputs before deciding which dependents need a run.
    private async Task<Solution> WithGeneratedAsync(Solution solution, CodeTree tree, ProjectFactsSet facts, IReadOnlyDictionary<string, ProjectFacts> outputs, Dictionary<string, CodeFile> texts, List<(string Project, string Gap)> gaps, List<(string Analyzer, string Project)> missing, IReadOnlySet<string>? neededProjects, bool mayBuild, CancellationToken cancellationToken) {
        var made = new Dictionary<ProjectFacts, GeneratedProject>();
        var names = new Dictionary<ProjectFacts, (string Own, string Whole)>();
        var seen = new Dictionary<ProjectFacts, (IReadOnlyList<ProjectFacts> References, IReadOnlyList<ProjectFacts> Generators)>();

        foreach (var project in facts.Projects) {
            var command = ProjectCommandLine.Of(project: project);

            seen[project] = (
                [.. command.References.Select(selector: reference => outputs.GetValueOrDefault(key: reference.Path)).OfType<ProjectFacts>().Where(predicate: referenced => !ReferenceEquals(objA: referenced, objB: project)).Distinct()],
                [.. command.Analyzers.Select(selector: path => outputs.GetValueOrDefault(key: path)).OfType<ProjectFacts>()]
            );
            if (m_made.TryGetValue(key: (project.Path, project.Framework), value: out var prior)) { made[project] = prior; }
        }
        // Projects that reference each other in a ring never build either, and are compiled without generators.
        var order = InOrder(projects: facts.Projects, seen: seen);
        HashSet<ProjectFacts>? scope = null;

        if (neededProjects is not null) {
            scope = [];
            var pending = new Queue<ProjectFacts>(collection: order.Where(predicate: project => neededProjects.Contains(item: project.Path)));

            while (pending.TryDequeue(result: out var next)) {
                if (!scope.Add(item: next)) { continue; }
                foreach (var dependency in seen[next].References) { pending.Enqueue(item: dependency); }
                foreach (var generator in seen[next].Generators) { pending.Enqueue(item: generator); }
            }
        }
        var newlyMade = new List<ProjectFacts>();

        foreach (var project in order) { names[project] = NamesOf(names: names, outputs: outputs, project: project, references: seen[project].References, tree: tree); }
        while (true) {
            var running = new List<(ProjectFacts Project, string Seen)>();

            foreach (var project in order.Where(predicate: project => (!made.ContainsKey(key: project) && seen[project].References.All(predicate: made.ContainsKey) && seen[project].Generators.All(predicate: made.ContainsKey)))) {
                var own = names[project].Own;
                var key = SourceGeneration.Join(names: [own, .. seen[project].References.Select(selector: referenced => made[referenced].Surface)]);

                if (Generation.Find(project: project, seen: key) is { } known) {
                    made[project] = known;
                    newlyMade.Add(item: project);
                    continue;
                }
                if ((scope is null) || scope.Contains(item: project)) { running.Add(item: (project, key)); }
            }
            foreach (var (project, result) in made) { solution = Attach(files: result.Files, id: m_ids[(project.Path, project.Framework)], solution: solution); }
            if (running.Count == 0) { break; }
            var at = solution;
            var results = new System.Collections.Concurrent.ConcurrentDictionary<ProjectFacts, GeneratedProject>();

            await Parallel.ForEachAsync(body: async (run, token) => {
                results[run.Project] = await GenerateAsync(cancellationToken: token, mayBuild: mayBuild, names: names, outputs: outputs, project: run.Project, seen: run.Seen, solution: at, tree: tree).ConfigureAwait(continueOnCapturedContext: false);
            }, parallelOptions: new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(val1: 1, val2: (Environment.ProcessorCount / 4)) }, source: running).ConfigureAwait(continueOnCapturedContext: false);
            foreach (var (project, result) in results) {
                made[project] = result;
                newlyMade.Add(item: project);
            }
        }
        // Any cyclic project is also marked done so NeedsGeneration does not retry it on every query.
        var inOrder = order.ToHashSet();

        foreach (var project in facts.Projects.Where(predicate: project => !inOrder.Contains(item: project))) { _ = m_generated.Add(item: (project.Path, project.Framework)); }
        foreach (var project in newlyMade) {
            var key = (project.Path, project.Framework);
            var result = made[project];

            _ = m_generated.Add(item: key);
            m_made[key] = result;
            foreach (var file in result.Files) { texts[file.Path] = file; }
            foreach (var problem in result.Problems) { gaps.Add(item: (project.Path, problem)); }
            foreach (var path in ProjectCommandLine.Of(project: project).Analyzers.Where(predicate: path => (!outputs.ContainsKey(key: path) && !File.Exists(path: path)))) { missing.Add(item: (path, project.Path)); }
        }
        return solution;
    }
    private static List<ProjectFacts> InOrder(IReadOnlyList<ProjectFacts> projects, Dictionary<ProjectFacts, (IReadOnlyList<ProjectFacts> References, IReadOnlyList<ProjectFacts> Generators)> seen) {
        var order = new List<ProjectFacts>(capacity: projects.Count);
        var placed = new HashSet<ProjectFacts>();

        for (var waiting = projects.ToList(); (waiting.Count > 0);) {
            var ready = waiting.Where(predicate: project => (seen[project].References.All(predicate: placed.Contains) && seen[project].Generators.All(predicate: placed.Contains))).ToList();

            if (ready.Count == 0) { break; }
            order.AddRange(collection: ready);
            placed.UnionWith(other: ready);
            _ = waiting.RemoveAll(match: placed.Contains);
        }
        return order;
    }
    // What names a project's own files and generators, and those with everything it references. A generator built here is
    // what its sources are, one under the checkout what its bytes are, and a package's what its path says.
    private static (string Own, string Whole) NamesOf(ProjectFacts project, IReadOnlyDictionary<string, ProjectFacts> outputs, CodeTree tree, IReadOnlyList<ProjectFacts> references, Dictionary<ProjectFacts, (string Own, string Whole)> names) {
        var command = ProjectCommandLine.Of(project: project);
        var own = SourceGeneration.Join(names: [
            .. project.Arguments,
            .. command.Files.Select(selector: path => (tree.Files.TryGetValue(key: path, value: out var file) ? SourceGenerators.VersionOf(file: file) : "absent")),
            .. command.Analyzers.Select(selector: path => (outputs.TryGetValue(key: path, value: out var built)
                ? names[built].Whole
                : (tree.Files.TryGetValue(key: path, value: out var file) ? SourceGenerators.VersionOf(file: file) : (File.Exists(path: path) ? path : "absent")))),
        ]);

        return (own, SourceGeneration.Join(names: [own, .. references.Select(selector: reference => names[reference].Whole)]));
    }
    private async Task<GeneratedProject> GenerateAsync(Solution solution, ProjectFacts project, string seen, Dictionary<ProjectFacts, (string Own, string Whole)> names, IReadOnlyDictionary<string, ProjectFacts> outputs, CodeTree tree, bool mayBuild, CancellationToken cancellationToken) {
        var loaded = new List<ISourceGenerator>();
        var problems = new List<string>();

        foreach (var path in ProjectCommandLine.Of(project: project).Analyzers) {
            AnalyzerFileReference? reference;
            string? problem;

            if (outputs.TryGetValue(key: path, value: out var built)) {
                var version = names[built].Whole;

                // A generator runs here, with this process's rights, as a build does.
                if (!mayBuild && !Generators.Holds(version: version)) { throw new CodeBuildNeededException(message: $"the generator {built.Title} changed since it was last compiled"); }
                (reference, problem) = await Generators.CompileAsync(cancellationToken: cancellationToken, key: version, project: solution.GetProject(projectId: m_ids[(built.Path, built.Framework)])!).ConfigureAwait(continueOnCapturedContext: false);
                if (problem is not null) { problem = $"{built.Title} does not compile, so what it generates is missing: {problem}"; }
            } else if (!File.Exists(path: path)) {
                continue;
            } else {
                var file = tree.Files.GetValueOrDefault(key: path);

                if (!mayBuild && (file is not null) && !Generators.Holds(version: SourceGenerators.VersionOf(file: file))) { throw new CodeBuildNeededException(message: $"the analyzer {CliPaths.ToDisplay(fullPath: path, relativeTo: tree.Root)} has not been loaded yet"); }
                reference = Generators.Of(file: file, path: path, problem: out problem);
                if (problem is not null) { problem = $"the generator {CliPaths.ToDisplay(fullPath: path, relativeTo: tree.Root)} did not load: {problem}"; }
            }
            if (problem is not null) { problems.Add(item: problem); }
            if (reference is not null) { loaded.AddRange(collection: reference.GetGenerators(language: LanguageNames.CSharp)); }
        }
        var bare = Bare(id: m_ids[(project.Path, project.Framework)], solution: solution);

        var (files, failed) = await SourceGeneration.RunAsync(cancellationToken: cancellationToken, facts: project, generators: loaded, project: bare).ConfigureAwait(continueOnCapturedContext: false);

        files = Generation.Reuse(files: files, project: project);
        var result = new GeneratedProject(
            Files: files,
            Problems: [.. problems, .. failed],
            Seen: seen,
            Surface: await SourceGeneration.SurfaceOfAsync(cancellationToken: cancellationToken, generated: files, project: bare, texts: tree.Files).ConfigureAwait(continueOnCapturedContext: false)
        );

        Generation.Keep(project: project, result: result);
        return result;
    }
    // A project as its generators see it: without what an earlier run of them made.
    private static Project Bare(Solution solution, ProjectId id) {
        var held = GeneratedIn(project: solution.GetProject(projectId: id)!);

        return (held.IsEmpty ? solution : solution.RemoveDocuments(documentIds: held)).GetProject(projectId: id)!;
    }
    private static ImmutableArray<DocumentId> GeneratedIn(Project project) => project.Documents.Where(predicate: static document => IsGenerated(path: document.FilePath!)).Select(selector: static document => document.Id).ToImmutableArray();
    // Makes a project's generated documents the ones given, leaving it untouched when it has them already.
    private Solution Attach(Solution solution, ProjectId id, IReadOnlyList<CodeFile> files) {
        var held = GeneratedIn(project: solution.GetProject(projectId: id)!);

        // The same texts leave the project, and all that compiled against it, as they were.
        if ((held.Length == files.Count) && ((held.Length == 0) || ((m_attached.GetValueOrDefault(key: id) is { } attached) && (ReferenceEquals(objA: attached, objB: files) || attached.Select(selector: static file => (file.Path, file.Digest)).SequenceEqual(second: files.Select(selector: static file => (file.Path, file.Digest))))))) { return solution; }
        // At once: every change to a solution copies it, and a project can hold thousands of these.
        if (!held.IsEmpty) { solution = solution.RemoveDocuments(documentIds: held); }
        m_attached[id] = files;
        return ((files.Count == 0) ? solution : solution.AddDocuments(documentInfos: [.. files.Select(selector: file => DocumentInfo.Create(
            filePath: file.Path,
            id: DocumentId.CreateNewId(debugName: file.Path, projectId: id),
            isGenerated: true,
            loader: new CodeFileTextLoader(file: file),
            name: Path.GetFileName(path: file.Path)
        ))]));
    }
    private static bool IsGenerated(string path) => PuckPaths.Slashed(path: path).Contains(comparisonType: StringComparison.OrdinalIgnoreCase, value: $"/{SourceGeneration.Folder}/");

    private sealed class CodeFileTextLoader(CodeFile file) : TextLoader {
        public override Task<TextAndVersion> LoadTextAndVersionAsync(LoadTextOptions options, CancellationToken cancellationToken) =>
            Task.FromResult(result: TextAndVersion.Create(filePath: file.Path, text: CodeText.Of(file: file), version: VersionStamp.Create()));
    }
}
