using System.Text.Json;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>
/// Answers questions about one target. It keeps what it compiled, so the next question costs what changed since; a fresh
/// one gives the same answer for the same state, later. <see cref="CodeQueries"/> is the way to ask.
/// </summary>
/// <param name="target">The solution or project semantic questions are answered from.</param>
public sealed class CodeAnalysis(CodeTarget target) : IDisposable {
    // Answers kept for a state nothing changed since: enough for a session's repeated questions, few enough to cost nothing.
    private const int KeptAnswers = 64;
    private const int KeptLines = 20_000;

    private readonly Dictionary<string, CodeAnswer> m_answers = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<string, CodeAnswer> m_declAnswers = new(comparer: StringComparer.Ordinal);
    private readonly Lock m_lock = new();

    private CodeTree? m_files;
    private string? m_declState;
    private string? m_state;
    private CodeTree? m_tree;

    private CodeWorkspace m_workspace = new(target: target);

    /// <summary>Gets what semantic questions are answered from.</summary>
    public CodeTarget Target { get; } = target;

    /// <summary>Answers one question. Questions may be asked at once.</summary>
    /// <param name="query">The question.</param>
    /// <param name="mayBuild">Whether the checkout's build may run to read its projects.</param>
    /// <param name="cancellationToken">Cancels the answer.</param>
    /// <returns>The answer, a refusal included.</returns>
    /// <exception cref="CodeBuildNeededException">The answer needs a build and <paramref name="mayBuild"/> is off.</exception>
    public async Task<CodeAnswer> AnswerAsync(CodeQuery query, bool mayBuild, CancellationToken cancellationToken) {
        try {
            if (query.Declarations is { } declarations) { return await DeclarationsAsync(cancellationToken: cancellationToken, declarations: declarations, query: query).ConfigureAwait(continueOnCapturedContext: false); }
            var workspace = m_workspace;
            var neededProjects = ((query.Project is { } scoped) ? new HashSet<string>(comparer: PuckPaths.Comparer) { scoped } : null);
            var snapshot = await workspace.MoveAsync(cancellationToken: cancellationToken, mayBuild: mayBuild, neededProjects: neededProjects, requireWhole: !query.AllowPartial).ConfigureAwait(continueOnCapturedContext: false);

            m_tree = snapshot.Tree;
            if (Kept(query: query, state: snapshot.Tree.State) is { Coverage: { } prior } kept) {
                return kept with { Coverage = prior with { Commit = snapshot.Tree.Commit } };
            }
            var (solution, coverage) = snapshot.Confine(project: query.Project);

            if (!coverage.Whole && !query.AllowPartial) { return new CodeAnswer(Coverage: coverage, ExitCode: CliExit.Refused, Messages: [Incomplete(coverage: coverage)], Output: []); }
            var answer = ((query.References is { } references)
                ? await ReferencesAsync(cancellationToken: cancellationToken, coverage: coverage, query: query, references: references, snapshot: snapshot, solution: solution).ConfigureAwait(continueOnCapturedContext: false)
                : await AnatomyAsync(anatomy: query.Anatomy!, cancellationToken: cancellationToken, coverage: coverage, query: query, snapshot: snapshot, solution: solution).ConfigureAwait(continueOnCapturedContext: false));

            return Keep(answer: answer, query: query, state: snapshot.Tree.State);
        } catch (Exception exception) when ((exception is CodeTreeChangingException or ProjectLoadException or UnauthorizedAccessException)) {
            return CodeAnswer.Refuse(message: exception.Message);
        }
    }
    /// <summary>Compiles what no question has needed yet, for the next one.</summary>
    public Task WarmAsync(int jobs, CancellationToken cancellationToken, Func<bool>? mayContinue = null) =>
        m_workspace.WarmAsync(cancellationToken: cancellationToken, jobs: jobs, mayContinue: mayContinue);
    /// <summary>Lets go of everything but the facts and what generators made. The next question reads the sources again.</summary>
    public void Release() {
        // A question still being answered keeps the snapshot it has.
        m_workspace = new CodeWorkspace(earlier: m_workspace, target: Target);
        m_files = null;
        m_tree = null;
        lock (m_lock) {
            m_answers.Clear();
            m_declAnswers.Clear();
            m_declState = null;
        }
    }
    public void Dispose() => m_workspace.Dispose();

    private static string Incomplete(CodeCoverage coverage) => (coverage.Gaps.Any(predicate: static gap => (gap.EndsWith(comparisonType: StringComparison.Ordinal, value: CodeWorkspace.NotRestored) || gap.Contains(comparisonType: StringComparison.Ordinal, value: "NETSDK1004")))
        ? "this tree is not restored, so the answer would be incomplete. Run `dotnet restore` at its root and ask again; --allow-partial accepts an incomplete answer instead."
        : "some projects did not load whole, so the answer would be incomplete. Fix what is missing and ask again, or pass --allow-partial to accept an incomplete answer.");
    private CodeAnswer? Kept(CodeQuery query, string state) {
        lock (m_lock) {
            if (m_state != state) {
                m_answers.Clear();
                m_state = state;
            }
            return m_answers.GetValueOrDefault(key: JsonSerializer.Serialize(value: query));
        }
    }
    private CodeAnswer Keep(CodeQuery query, string state, CodeAnswer answer) {
        lock (m_lock) {
            // What a gap left out can come back where no file shows it.
            if ((m_state == state) && (answer.Coverage?.Whole is true) && ((answer.Output.Count + (answer.Document?.Count ?? 0)) <= KeptLines)) {
                if (m_answers.Count == KeptAnswers) { m_answers.Clear(); }
                m_answers[JsonSerializer.Serialize(value: query)] = answer;
            }
        }
        return answer;
    }
    private async Task<CodeAnswer> DeclarationsAsync(CodeQuery query, DeclarationsQuery declarations, CancellationToken cancellationToken) {
        var files = m_files;
        var sources = m_tree;
        var tree = await CodeTree.ReadAsync(
            cancellationToken: cancellationToken,
            named: declarations.Files,
            previous: path => (files?.Files.GetValueOrDefault(key: path) ?? sources?.Files.GetValueOrDefault(key: path)),
            previousCommit: (files?.Commit ?? sources?.Commit),
            root: query.Base,
            walk: false
        ).ConfigureAwait(continueOnCapturedContext: false);

        m_files = tree;
        var key = JsonSerializer.Serialize(value: query);

        lock (m_lock) {
            if (m_declState != tree.State) {
                m_declAnswers.Clear();
                m_declState = tree.State;
            }
            if (m_declAnswers.GetValueOrDefault(key: key) is { Coverage: { } prior } kept) {
                return kept with { Coverage = prior with { Commit = tree.Commit } };
            }
        }
        var coverage = new CodeCoverage(
            Commit: tree.Commit,
            Files: tree.Files.Count,
            Gaps: [.. declarations.Files.Where(predicate: path => !tree.Files.ContainsKey(key: path)).Select(selector: path => $"{CliPaths.ToDisplay(fullPath: path, relativeTo: query.Base)} no longer exists")],
            Loaded: 0,
            Notices: [],
            Projects: 0,
            State: tree.State
        );
        var records = DeclarationsSearch.Find(files: tree.Files.Values, query: declarations, relativeTo: query.Base);
        var answer = new CodeAnswer(
            Coverage: coverage,
            ExitCode: ((records.Count > 0) ? CliExit.Success : CliExit.Failed),
            Messages: (((records.Count == 0) && (declarations.Name is { } name)) ? Nothing(files: [.. tree.Files.Values], kinds: declarations.Kinds, left: "another option", name: name, relativeTo: query.Base, where: "the files read") : []),
            Output: [.. AnalysisEmitter.Lines(json: declarations.Json, records: records)]
        );

        lock (m_lock) {
            if ((m_declState == tree.State) && (answer.Output.Count <= KeptLines)) {
                if (m_declAnswers.Count == KeptAnswers) { m_declAnswers.Clear(); }
                m_declAnswers[key] = answer;
            }
        }
        return answer;
    }
    private static async Task<CodeAnswer> ReferencesAsync(CodeQuery query, ReferencesQuery references, CodeSnapshot snapshot, Microsoft.CodeAnalysis.Solution solution, CodeCoverage coverage, CancellationToken cancellationToken) {
        var records = await ReferencesSearch.FindAsync(cancellationToken: cancellationToken, query: references, relativeTo: query.Base, solution: solution, texts: snapshot.Texts).ConfigureAwait(continueOnCapturedContext: false);

        return new CodeAnswer(
            Coverage: coverage,
            ExitCode: ((records.Count > 0) ? CliExit.Success : CliExit.Failed),
            Messages: ((records.Count > 0) ? [] : Nothing(files: Sources(tree: snapshot.Tree), kinds: references.Kinds, left: "--containing, or no project here compiling that file,", name: references.Name, relativeTo: query.Base, where: $"the {coverage.Projects} projects searched")),
            Output: [.. AnalysisEmitter.Lines(json: references.Json, records: records)]
        );
    }
    private static async Task<CodeAnswer> AnatomyAsync(CodeQuery query, AnatomyQuery anatomy, CodeSnapshot snapshot, Microsoft.CodeAnalysis.Solution solution, CodeCoverage coverage, CancellationToken cancellationToken) {
        // Types are described with paths from the project's directory, or from the checkout's, whose src holds the engine.
        var root = (((query.Project ?? (snapshot.Facts.Target.IsProject ? query.Solution : null)) is { } project) ? Path.GetDirectoryName(path: project)! : snapshot.Tree.Root);
        var under = ((PuckPaths.Comparer.Equals(x: root, y: snapshot.Tree.Root) && !snapshot.Facts.Target.IsProject) ? "src/" : string.Empty);
        var index = await AnatomyIndex.ReadAsync(cache: snapshot.AnatomyFiles, cancellationToken: cancellationToken, names: (anatomy.Every ? null : anatomy.Names), root: root, solution: solution, tree: snapshot.Tree, under: under).ConfigureAwait(continueOnCapturedContext: false);
        var output = new StringWriter { NewLine = "\n" };
        var messages = new List<string>();
        var missing = 0;

        foreach (var name in anatomy.Names) {
            var found = index.Types.Values.Where(predicate: type => AnatomyIndex.IsNamed(name: name, type: type)).OrderByDescending(keySelector: static type => type.State.Count).ThenBy(comparer: StringComparer.Ordinal, keySelector: static type => type.Id).ToList();

            if (found.Count == 0) {
                messages.AddRange(collection: Nothing(files: Sources(tree: snapshot.Tree), kinds: AnalysisKinds.TypeKinds, left: $"being an enum or a delegate, or lying outside {((under.Length == 0) ? "the projects read" : under)},", name: name, relativeTo: query.Base, where: $"the {coverage.Projects} projects read"));
                missing++;
            }
            foreach (var type in found) { AnatomyReport.Describe(output: output, type: type); }
        }
        if (index.Ambiguous > 0) { messages.Add(item: $"{index.Ambiguous} uses name several members the compiler cannot choose between; each counts for the type that declares them, and for none of its members."); }
        return new CodeAnswer(
            Coverage: coverage,
            ExitCode: ((missing == 0) ? CliExit.Success : CliExit.Failed),
            Messages: messages,
            Output: ((output.ToString() is { Length: > 0 } text) ? text.TrimEnd(trimChar: '\n').Split(separator: '\n') : [])
        ) { Document = (anatomy.Every ? [.. AnatomyReport.Every(detail: anatomy.Detail, index: index)] : null) };
    }
    private static IReadOnlyList<CodeFile> Sources(CodeTree tree) => [.. tree.Files.Values.Where(predicate: static file => file.Path.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".cs"))];
    // Why a name found nothing: it is declared but something else leaves it out, or it is not declared and a near one is.
    private static IReadOnlyList<string> Nothing(string name, IReadOnlyList<CodeFile> files, IReadOnlySet<string> kinds, string where, string left, string relativeTo) {
        var simple = name.Split(separator: '.')[^1].Trim();
        var declared = files.Where(predicate: file => CodeText.Spells(file: file, text: simple)).OrderBy(comparer: StringComparer.Ordinal, keySelector: static file => file.Path)
            .SelectMany(selector: file => DeclarationsSearch.Of(file: file).Where(predicate: declaration => (declaration.SimpleName == simple)).Select(selector: declaration => (declaration, Place: $"{declaration.Kind} {declaration.Name}, {CliPaths.ToDisplay(fullPath: file.Path, relativeTo: relativeTo)}:{declaration.Line}"))).ToList();

        if (declared.Count > 0) {
            if (simple != name) { return [$"nothing is named {name}: a name here is a simple one. {simple} is declared ({declared[0].Place}); ask for {simple}, and narrow it with --containing {name[..name.LastIndexOf(value: '.')]}."]; }
            return [((declared.Find(match: pair => kinds.Contains(item: pair.declaration.Kind)) is { Place: { } place })
                ? $"{name} is declared ({place}), but {left} leaves it out."
                : $"{name} is declared ({declared[0].Place}), but not as a kind asked for ({string.Join(separator: ", ", values: kinds.Order(comparer: StringComparer.Ordinal))}).")];
        }
        var nearest = NearbyNames.To(files: files, name: simple, relativeTo: relativeTo);

        return [((nearest.Count > 0)
            ? $"nothing in {where} is named {name}. The nearest declared: {string.Join(separator: "; ", values: nearest.Select(selector: static near => $"{near.Name} ({near.Where})"))}."
            : $"nothing in {where} is named {name}, and no declared name is near it.")];
    }
}
