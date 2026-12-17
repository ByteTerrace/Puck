using System.Text;
using System.Text.RegularExpressions;

using Puck.Abstractions;
using Puck.Confinement;

namespace Puck.Cli.Analysis;

/// <summary>
/// The facts of a target's projects, with everything they were read from: which MSBuild files held which bytes, and which
/// source files existed. From those it says which projects another state of the tree may hand other facts, so that only
/// they are read again. It errs towards reading one too many: a project is left alone only when nothing its build evaluates
/// changed.
/// </summary>
public sealed partial class ProjectFactsSet {
    private const int Format = 1;

    private readonly Dictionary<string, Sha256Digest> m_inputs;
    private readonly HashSet<string> m_sources;

    private ProjectFactsSet(CodeTarget target, IReadOnlyList<ProjectFacts> projects, IReadOnlyList<ProjectProblem> problems, IReadOnlyList<string> listed, Dictionary<string, Sha256Digest> inputs, HashSet<string> sources, string toolchain) {
        Listed = listed;
        m_inputs = inputs;
        m_sources = sources;
        Problems = problems;
        Projects = projects;
        Target = target;
        Toolchain = toolchain;
    }

    /// <summary>Gets the project files the target holds, loaded or not.</summary>
    public IReadOnlyList<string> Listed { get; }
    /// <summary>Gets what went wrong while the projects were read.</summary>
    public IReadOnlyList<ProjectProblem> Problems { get; }
    /// <summary>Gets the facts, in project then framework order.</summary>
    public IReadOnlyList<ProjectFacts> Projects { get; }
    /// <summary>Gets what the facts were read for.</summary>
    public CodeTarget Target { get; }
    /// <summary>Gets the SDKs the facts were read with.</summary>
    public string Toolchain { get; }

    // `Include="…*…"` and its relatives, wherever an MSBuild file writes one.
    [GeneratedRegex(pattern: """\b(?:Include|Exclude|Remove|Update)\s*=\s*"(?<value>[^"]*[*?][^"]*)""")]
    private static partial Regex Pattern();

    /// <summary>The files a state of the tree must hold for these facts to be judged and compiled: every file a project's
    /// command line or restore names that a walk may leave out, and the assemblies under the tree that no project here
    /// builds, which a build replaces in place.</summary>
    public IReadOnlyCollection<string> Named() {
        var named = new HashSet<string>(comparer: PuckPaths.Comparer);
        var built = Projects.SelectMany(selector: static project => new[] { project.Output, project.ReferenceOutput }).ToHashSet(comparer: PuckPaths.Comparer);
        var root = Target.Root;

        foreach (var project in Projects) {
            var command = ProjectCommandLine.Of(project: project);

            named.UnionWith(other: RestoredFiles(project: project));
            named.UnionWith(other: command.Files);
            named.UnionWith(other: command.References.Select(selector: static reference => reference.Path).Concat(second: command.Analyzers).Where(predicate: path => (!built.Contains(item: path) && PuckPaths.IsWithin(path: path, root: root))));
        }
        named.UnionWith(other: Projects.Select(selector: static project => project.Path));
        named.UnionWith(other: Listed);
        _ = named.Add(item: Target.Path);
        return named;
    }
    /// <summary>Reads every project of a target.</summary>
    public static async Task<ProjectFactsSet> LoadAsync(CodeTarget target, CodeTree tree, CancellationToken cancellationToken) =>
        await ReadAsync(cancellationToken: cancellationToken, previous: null, projects: null, target: target, tree: tree).ConfigureAwait(continueOnCapturedContext: false);
    /// <summary>Reads again the projects a state of the tree may have changed, and the projects that reference one whose
    /// assembly moved with it.</summary>
    /// <param name="stale">The project files from <see cref="Stale"/>.</param>
    /// <param name="tree">The state.</param>
    /// <param name="cancellationToken">Ends the build.</param>
    public async Task<ProjectFactsSet> UpdateAsync(StaleProjects stale, CodeTree tree, CancellationToken cancellationToken) =>
        await ReadAsync(cancellationToken: cancellationToken, previous: this, projects: (stale.Every ? null : stale.Projects), target: Target, tree: tree).ConfigureAwait(continueOnCapturedContext: false);

    private static async Task<ProjectFactsSet> ReadAsync(CodeTarget target, CodeTree tree, ProjectFactsSet? previous, IReadOnlyCollection<string>? projects, CancellationToken cancellationToken) {
        var listed = (target.IsProject ? [target.Path] : ProjectFactsLoader.ProjectsOf(solution: target.Path));
        var pending = (projects ?? listed).ToHashSet(comparer: PuckPaths.Comparer);
        var read = new HashSet<string>(comparer: PuckPaths.Comparer);
        // Only a whole reading drops what the last one knew; a partial one replaces the projects it reads.
        var facts = ((projects is null) ? [] : previous!.Projects.ToList());
        var problems = ((projects is null) ? [] : previous!.Problems.ToList());
        // What each project's own files held before its build read them: a change made while it ran shows as one after.
        var held = new Dictionary<string, Sha256Digest>(comparer: PuckPaths.Comparer);

        while (pending.Count > 0) {
            foreach (var project in pending) {
                foreach (var file in OwnFiles(path: project, restored: Path.Combine(path1: Path.GetDirectoryName(path: project)!, path2: "obj", path3: "project.assets.json"))) { Hold(file: file); }
            }
            var (loaded, failed) = await ProjectFactsLoader.LoadAsync(cancellationToken: cancellationToken, configuration: target.Configuration, directory: Path.GetDirectoryName(path: target.Path)!, projects: pending).ConfigureAwait(continueOnCapturedContext: false);
            var before = facts.Where(predicate: project => pending.Contains(item: project.Path)).ToList();

            _ = facts.RemoveAll(match: project => pending.Contains(item: project.Path));
            _ = problems.RemoveAll(match: problem => pending.Contains(item: problem.Project));
            facts.AddRange(collection: loaded);
            problems.AddRange(collection: failed);
            read.UnionWith(other: pending);

            var moved = before.Where(predicate: old => !loaded.Any(predicate: now => (PuckPaths.Comparer.Equals(x: now.Path, y: old.Path) && now.ReferencedAlike(other: old)))).Select(selector: static project => project.Path).ToHashSet(comparer: PuckPaths.Comparer);

            // A project whose assembly moved, or that came or went, hands other facts to the projects that reference it, and
            // a project newly referenced has none yet.
            pending = [.. facts.Where(predicate: project => project.References.Any(predicate: moved.Contains)).Select(selector: static project => project.Path)
                .Concat(second: facts.SelectMany(selector: static project => project.References).Where(predicate: reference => !facts.Any(predicate: project => PuckPaths.Comparer.Equals(x: project.Path, y: reference))))
                .Where(predicate: path => !read.Contains(item: path))];
            pending = pending.ToHashSet(comparer: PuckPaths.Comparer);
        }

        var inputs = InputsOf(projects: [], tree: tree);

        foreach (var project in facts) {
            foreach (var file in OwnFiles(path: project.Path, restored: project.Restored)) {
                if (!read.Contains(item: project.Path) && previous!.m_inputs.TryGetValue(key: file, value: out var known)) { inputs[file] = known; continue; }
                Hold(file: file);
                if (held.TryGetValue(key: file, value: out var digest)) { inputs[file] = digest; }
            }
        }

        return new ProjectFactsSet(
            inputs: inputs,
            listed: listed,
            problems: [.. problems.Distinct().OrderBy(comparer: StringComparer.Ordinal, keySelector: static problem => problem.Project).ThenBy(comparer: StringComparer.Ordinal, keySelector: static problem => problem.Message)],
            projects: [.. facts.OrderBy(comparer: StringComparer.Ordinal, keySelector: static project => project.Path).ThenBy(comparer: StringComparer.Ordinal, keySelector: static project => project.Framework)],
            sources: SourcesOf(tree: tree),
            target: target,
            toolchain: ToolchainOf()
        );

        void Hold(string file) {
            if (held.ContainsKey(key: file)) { return; }
            try {
                held[file] = Sha256Digest.Compute(content: File.ReadAllBytes(path: file));
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                // Absent, or being written: the next state shows it, and the project is read again.
            }
        }
    }

    /// <summary>The projects that must be read again before a state of the tree can be answered for.</summary>
    /// <param name="tree">The state.</param>
    /// <param name="retry">Whether a project that did not load is to be tried again although no file of it changed.</param>
    /// <returns>The projects, each with the file that made it stale.</returns>
    public StaleProjects Stale(CodeTree tree, bool retry) {
        var stale = new StaleProjects();

        if (retry) {
            foreach (var problem in Problems) { if (problem.Project.Length > 0) { stale.Add(project: problem.Project, why: problem.Project); } else { stale.All(why: Target.Path); } }
        }
        var inputs = InputsOf(projects: Projects, tree: tree);
        var known = Projects.Select(selector: static project => project.Path).Concat(second: Listed).ToHashSet(comparer: PuckPaths.Comparer);
        var restored = Projects.SelectMany(selector: static project => RestoredFiles(project: project).Select(selector: file => (File: file, Project: project.Path)))
            .ToLookup(comparer: PuckPaths.Comparer, elementSelector: static pair => pair.Project, keySelector: static pair => pair.File);

        if (Toolchain != ToolchainOf()) { stale.All(why: "the .NET SDK or the CLI"); }
        foreach (var path in inputs.Keys.Union(comparer: PuckPaths.Comparer, second: m_inputs.Keys)) {
            if (inputs.TryGetValue(key: path, value: out var now) && m_inputs.TryGetValue(key: path, value: out var then) && (now == then)) { continue; }
            if (restored.Contains(key: path)) {
                foreach (var project in restored[path]) { stale.Add(project: project, why: path); }
            } else if (Path.GetExtension(path: path).Equals(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".csproj")) {
                // A project file outside the target changes nothing until something references it, which changes that file.
                if (known.Contains(item: path)) { stale.Add(project: path, why: path); }
            } else {
                stale.All(why: path);
            }
        }

        var sources = SourcesOf(tree: tree);
        var moved = sources.Except(comparer: PuckPaths.Comparer, second: m_sources).Concat(second: m_sources.Except(comparer: PuckPaths.Comparer, second: sources)).ToList();

        if (moved.Count > 0) {
            var globs = GlobsOf(tree: tree);

            foreach (var path in moved) {
                if (Path.GetExtension(path: path).Equals(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".cs")) {
                    foreach (var project in Projects.Where(predicate: project => PuckPaths.IsWithin(path: path, root: project.Directory))) { stale.Add(project: project.Path, why: path); }
                    foreach (var glob in globs.Where(predicate: glob => glob.MayMatch(path: path))) {
                        if (glob.Project is { } project) { stale.Add(project: project, why: path); } else { stale.All(why: path); }
                    }
                } else {
                    // An editor configuration reaches every directory beneath it.
                    stale.All(why: path);
                }
            }
        }
        // The build wrote these beside the command line; a cleaned tree lost them.
        foreach (var project in Projects) {
            if (ProjectCommandLine.Of(project: project).Files.FirstOrDefault(predicate: file => (ProjectFactsLoader.Wrote(path: file) && !tree.Files.ContainsKey(key: file))) is { } lost) { stale.Add(project: project.Path, why: lost); }
        }
        return stale;
    }

    private static IEnumerable<string> RestoredFiles(ProjectFacts project) => OwnFiles(path: project.Path, restored: project.Restored).Skip(count: 1);
    // A project file and what its restore wrote.
    private static IEnumerable<string> OwnFiles(string path, string restored) {
        yield return path;
        if (restored.Length == 0) { yield break; }
        yield return restored;
        foreach (var extension in new[] { "props", "targets" }) {
            yield return Path.Combine(path1: Path.GetDirectoryName(path: restored)!, path2: $"{Path.GetFileName(path: path)}.nuget.g.{extension}");
        }
    }
    private static Dictionary<string, Sha256Digest> InputsOf(CodeTree tree, IReadOnlyList<ProjectFacts> projects) {
        var inputs = new Dictionary<string, Sha256Digest>(comparer: PuckPaths.Comparer);
        var restored = projects.SelectMany(selector: RestoredFiles).ToHashSet(comparer: PuckPaths.Comparer);

        foreach (var file in tree.Files.Values) {
            if (restored.Contains(item: file.Path) || (Path.GetExtension(path: file.Path).ToLowerInvariant() is ".csproj" or ".props" or ".rsp" or ".sln" or ".slnx" or ".targets" or ".json" or ".config")) { inputs[file.Path] = file.Digest; }
        }
        return inputs;
    }
    // What is named beside the tree (the SDK's own configuration files) was found by evaluating, not by being there.
    private static HashSet<string> SourcesOf(CodeTree tree) => tree.Files.Keys
        .Where(predicate: path => ((Path.GetExtension(path: path).ToLowerInvariant() is ".cs" or ".editorconfig" or ".globalconfig") && !ProjectFactsLoader.Wrote(path: path) && PuckPaths.IsWithin(path: path, root: tree.Root)))
        .ToHashSet(comparer: PuckPaths.Comparer);
    // What the facts were read with: this loader, and the SDKs a build could pick, which are the ones installed beside the host that runs it. global.json, an input, picks among them.
    private static string ToolchainOf() {
        try {
            var host = ChildProcess.FindExecutable(name: "dotnet");
            var sdks = Path.Combine(path1: Path.GetDirectoryName(path: (new FileInfo(fileName: host).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? host))!, path2: "sdk");

            return $"{ProjectFactsLoader.Version} {sdks}: {string.Join(separator: ' ', values: Directory.EnumerateDirectories(path: sdks).Select(selector: static path => Path.GetFileName(path: path)).Order(comparer: StringComparer.Ordinal))}";
        } catch (IOException exception) {
            return exception.GetType().Name;
        }
    }
    // The wildcards that can pull a file from outside a project's own directory into it. A project's own file speaks for it
    // alone; any other MSBuild file can speak for every project.
    private List<Glob> GlobsOf(CodeTree tree) {
        var globs = new List<Glob>();
        var known = Projects.Select(selector: static project => project.Path).ToHashSet(comparer: PuckPaths.Comparer);

        foreach (var file in tree.Files.Values.Where(predicate: static file => (Path.GetExtension(path: file.Path).ToLowerInvariant() is ".csproj" or ".props" or ".targets"))) {
            var directory = Path.GetDirectoryName(path: file.Path)!;
            var project = (known.Contains(item: file.Path) ? file.Path : null);

            if ((project is null) && file.Path.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".csproj")) { continue; }
            // MSBuild imports these into the projects beneath them alone.
            if (Path.GetFileName(path: file.Path).StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: "Directory.Build.") && !Projects.Any(predicate: candidate => PuckPaths.IsWithin(path: candidate.Path, root: directory))) { continue; }
            foreach (Match match in Pattern().Matches(input: CodeText.Of(file: file).ToString())) {
                foreach (var part in match.Groups["value"].Value.Split(options: StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries, separator: ';')) {
                    var wildcard = part.IndexOfAny(anyOf: ['*', '?']);

                    if (wildcard < 0) { continue; }
                    var stem = PuckPaths.Slashed(path: part[..wildcard]).Replace(newValue: (PuckPaths.Slashed(path: directory) + "/"), oldValue: "$(MSBuildThisFileDirectory)");
                    var based = stem[..(stem.LastIndexOf(value: '/') + 1)];
                    var leaf = part[(part.LastIndexOfAny(anyOf: ['/', '\\']) + 1)..];
                    // A pattern spelled with a property or an item could start anywhere.
                    var anywhere = (stem.Contains(value: "$(") || stem.Contains(value: "@(") || stem.Contains(value: "%("));

                    // A shared file's own relative pattern starts at each project that imports it, inside the project or
                    // climbing out of it to somewhere no one directory names.
                    if (!anywhere && (project is null) && !Path.IsPathRooted(path: stem)) {
                        if (!stem.StartsWith(comparisonType: StringComparison.Ordinal, value: "..")) { continue; }
                        anywhere = true;
                    }
                    globs.Add(item: new Glob(
                        Leaf: LeafPattern(leaf: leaf),
                        Project: project,
                        Under: (anywhere ? null : Path.GetFullPath(basePath: directory, path: ((based.Length == 0) ? "." : based)))
                    ));
                }
            }
        }
        return globs;
    }

    private static Regex? LeafPattern(string leaf) {
        var prefixed = false;

        if (leaf.Contains(value: "$(") || leaf.Contains(value: "@(") || leaf.Contains(value: "%(")) {
            var close = leaf.LastIndexOf(value: ')');

            if (close < 0) { return null; }
            leaf = leaf[(close + 1)..];
            prefixed = true;
        }
        if ((leaf.Length == 0) || (leaf.IndexOfAny(anyOf: ['$', '@', '%']) >= 0)) { return null; }
        var body = Regex.Escape(str: leaf).Replace(newValue: ".*", oldValue: @"\*").Replace(newValue: ".", oldValue: @"\?");

        return new Regex(options: RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, pattern: $"^{(prefixed ? ".*" : "")}{body}$");
    }

    private sealed record Glob(string? Project, string? Under, Regex? Leaf) {
        public bool MayMatch(string path) =>
            (((Under is null) || PuckPaths.IsWithin(path: path, root: Under)) && ((Leaf is null) || Leaf.IsMatch(input: Path.GetFileName(path: path))));
    }

    /// <summary>Writes the facts to a file, whole.</summary>
    public void Save(string path) {
        using var buffer = new MemoryStream();

        using (var writer = new BinaryWriter(encoding: Encoding.UTF8, leaveOpen: true, output: buffer)) {
            var strings = new Dictionary<string, int>(comparer: StringComparer.Ordinal);
            using var body = new MemoryStream();

            using (var fields = new BinaryWriter(encoding: Encoding.UTF8, leaveOpen: true, output: body)) {
                Text(text: Target.Path);
                Text(text: Target.Configuration);
                Text(text: Toolchain);
                Texts(values: Listed);
                fields.Write(value: Projects.Count);
                foreach (var project in Projects) {
                    foreach (var text in new[] { project.Path, project.Framework, project.Name, project.Output, project.ReferenceOutput, project.Restored }) { Text(text: text); }
                    Texts(values: project.References);
                    Texts(values: project.Arguments);
                }
                fields.Write(value: Problems.Count);
                foreach (var problem in Problems) { Text(text: problem.Project); Text(text: problem.Message); }
                fields.Write(value: m_inputs.Count);
                foreach (var (input, digest) in m_inputs) {
                    Text(text: input);
                    foreach (var word in new[] { digest.A, digest.B, digest.C, digest.D }) { fields.Write(value: word); }
                }
                Texts(values: m_sources);

                void Text(string text) {
                    if (!strings.TryGetValue(key: text, value: out var ordinal)) { strings[text] = (ordinal = strings.Count); }
                    fields.Write7BitEncodedInt(value: ordinal);
                }
                void Texts(IReadOnlyCollection<string> values) {
                    fields.Write(value: values.Count);
                    foreach (var value in values) { Text(text: value); }
                }
            }
            writer.Write(value: Format);
            writer.Write(value: strings.Count);
            foreach (var text in strings.Keys) { writer.Write(value: text); }
            writer.Write(buffer: body.GetBuffer(), count: ((int)body.Length), index: 0);
        }
        var content = buffer.ToArray();

        // The digest closes the file, so a damaged one reads as none.
        _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: path)!);
        AtomicFile.WriteAllBytes(bytes: [.. content, .. System.Security.Cryptography.SHA256.HashData(source: content)], path: path);
    }
    /// <summary>Reads facts a process kept.</summary>
    /// <param name="path">The file.</param>
    /// <param name="target">What they must have been read for.</param>
    /// <returns>The facts, or <see langword="null"/> when none were kept, another build kept them or the file is damaged.</returns>
    public static ProjectFactsSet? Open(string path, CodeTarget target) {
        byte[] content;

        try {
            content = File.ReadAllBytes(path: path);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return null;
        }
        if ((content.Length <= Sha256Digest.SizeInBytes) || (Sha256Digest.Compute(content: content.AsSpan(length: (content.Length - Sha256Digest.SizeInBytes), start: 0)) != Sha256Digest.Of(digest: content.AsSpan(start: (content.Length - Sha256Digest.SizeInBytes))))) { return null; }
        using var reader = new BinaryReader(encoding: Encoding.UTF8, input: new MemoryStream(buffer: content));

        if (reader.ReadInt32() != Format) { return null; }
        var strings = new string[reader.ReadInt32()];

        for (var index = 0; (index < strings.Length); index++) { strings[index] = reader.ReadString(); }
        var kept = new CodeTarget(Path: Text(), Configuration: Text());

        if (!PuckPaths.Comparer.Equals(x: kept.Path, y: target.Path) || (kept.Configuration != target.Configuration)) { return null; }
        var toolchain = Text();
        var listed = Texts();
        var projects = new ProjectFacts[reader.ReadInt32()];

        for (var index = 0; (index < projects.Length); index++) {
            projects[index] = new ProjectFacts(Path: Text(), Framework: Text(), Name: Text(), Output: Text(), ReferenceOutput: Text(), Restored: Text(), References: Texts(), Arguments: Texts());
        }
        var problems = new ProjectProblem[reader.ReadInt32()];

        for (var index = 0; (index < problems.Length); index++) { problems[index] = new ProjectProblem(Project: Text(), Message: Text()); }
        var inputs = new Dictionary<string, Sha256Digest>(comparer: PuckPaths.Comparer);

        for (var count = reader.ReadInt32(); (count > 0); count--) { inputs[Text()] = new Sha256Digest(A: reader.ReadUInt64(), B: reader.ReadUInt64(), C: reader.ReadUInt64(), D: reader.ReadUInt64()); }
        return new ProjectFactsSet(inputs: inputs, listed: listed, problems: problems, projects: projects, sources: Texts().ToHashSet(comparer: PuckPaths.Comparer), target: target, toolchain: toolchain);

        string Text() => strings[reader.Read7BitEncodedInt()];
        string[] Texts() {
            var values = new string[reader.ReadInt32()];

            for (var index = 0; (index < values.Length); index++) { values[index] = Text(); }
            return values;
        }
    }
}
/// <summary>The projects whose facts a state of the tree may have changed, and the file that says so.</summary>
public sealed class StaleProjects {
    private readonly SortedDictionary<string, string> m_projects = new(comparer: PuckPaths.Comparer);

    /// <summary>Gets whether every project is stale.</summary>
    public bool Every { get; private set; }
    /// <summary>Gets whether none is.</summary>
    public bool None => (!Every && (m_projects.Count == 0));
    /// <summary>Gets the stale project files, when not <see cref="Every"/>.</summary>
    public IReadOnlyCollection<string> Projects => m_projects.Keys;

    /// <summary>Gets a file that made a project stale, for a message.</summary>
    public string Why { get; private set; } = string.Empty;

    /// <summary>Marks one project.</summary>
    public void Add(string project, string why) {
        if (Why.Length == 0) { Why = why; }
        _ = m_projects.TryAdd(key: project, value: why);
    }
    /// <summary>Marks every project.</summary>
    public void All(string why) {
        if (!Every) { Why = why; }
        Every = true;
    }
}
