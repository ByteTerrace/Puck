using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using Puck.Abstractions;
using Puck.Confinement;

namespace Puck.Cli.Analysis;

/// <summary>What a project's generators made, and what it was made from.</summary>
/// <param name="Own">Names the project's own command line, files and generators.</param>
/// <param name="Whole">Names those and everything it references, byte for byte.</param>
/// <param name="Seen">Names those and what it can see of everything it references: their declarations.</param>
/// <param name="Surface">Names what projects that reference it can see of it.</param>
/// <param name="Files">The generated files, by the path they are shown under.</param>
/// <param name="Problems">What went wrong.</param>
public sealed record GeneratedProject(string Own, string Whole, string Seen, string Surface, IReadOnlyList<CodeFile> Files, IReadOnlyList<string> Problems);
/// <summary>
/// Runs the source generators of a target's projects and keeps what they made, in memory and in the checkout's store. A
/// generator is most of what a compilation costs, and an edit seldom changes what one makes: it runs again only when its
/// project's own files, the generator, or something visible that a project it references declares changed. An edit to a
/// body or to a private member is none of these for the projects that reference it, as their builds, which are given the
/// other project's reference assembly, could not tell.
/// <para>What was made is handed on as ordinary sources, so a search reads it like any other file.</para>
/// </summary>
/// <param name="directory">The directory kept results are in.</param>
public sealed class SourceGeneration(string directory) {
    private const int Format = 2;
    // An edit that is undone, or a branch switched back to, finds its result again.
    private const int KeptPerProject = 3;

    /// <summary>The folder of a project that generated files are shown in. No file is there.</summary>
    public const string Folder = "obj/generated";

    private static readonly CodeDerivedTable<CodeFile, System.Collections.Concurrent.ConcurrentDictionary<string, string>> Shapes = new();

    private readonly Lock m_lock = new();
    private readonly Dictionary<string, List<Named>> m_names = new(comparer: PuckPaths.Comparer);
    private readonly Dictionary<string, IReadOnlyList<CodeFile>> m_files = new(comparer: StringComparer.Ordinal);

    private bool m_opened;
    private bool m_unsaved;

    // A result as the store names it: what it was made from, and the content it made.
    private sealed record Named(string Own, string Whole, string Seen, string Surface, string Made);

    private string FilesFolder => Path.Combine(path1: directory, path2: "generated");
    private string NamesPath => Path.Combine(path1: FilesFolder, path2: "names");

    /// <summary>Finds an earlier result for a project, from this process or the store.</summary>
    /// <param name="project">The project.</param>
    /// <param name="whole">What <see cref="GeneratedProject.Whole"/> must be, or <see langword="null"/>.</param>
    /// <param name="seen">What <see cref="GeneratedProject.Seen"/> must be, or <see langword="null"/>. With neither, the
    /// latest result is found, whatever it was made from.</param>
    /// <returns>The result, or <see langword="null"/>.</returns>
    public GeneratedProject? Find(ProjectFacts project, string? whole = null, string? seen = null) {
        Named? named;

        lock (m_lock) {
            Open();
            named = m_names.GetValueOrDefault(key: KeyOf(project: project))?.Find(match: candidate => (((whole is null) && (seen is null)) || (candidate.Whole == whole) || (candidate.Seen == seen)));
        }
        return (((named is not null) && (FilesOf(made: named.Made) is { } files)) ? new GeneratedProject(Files: files, Own: named.Own, Problems: [], Seen: named.Seen, Surface: named.Surface, Whole: named.Whole) : null);
    }
    /// <summary>Replaces each file a project's last result already holds with that one, so that what was read of it stays
    /// known.</summary>
    public IReadOnlyList<CodeFile> Reuse(ProjectFacts project, IReadOnlyList<CodeFile> files) {
        IReadOnlyList<CodeFile>? last;

        lock (m_lock) { last = ((m_names.GetValueOrDefault(key: KeyOf(project: project)) is [var named, ..]) ? m_files.GetValueOrDefault(key: named.Made) : null); }
        if (last is null) { return files; }
        var held = last.ToDictionary(comparer: PuckPaths.Comparer, keySelector: static file => file.Path);

        return [.. files.Select(selector: file => ((held.TryGetValue(key: file.Path, value: out var same) && (same.Digest == file.Digest)) ? same : file))];
    }
    /// <summary>Keeps a project's result. <see cref="Save"/> writes it to the store.</summary>
    public void Keep(ProjectFacts project, GeneratedProject result) {
        // What went wrong is tried again, so it is no result to start from.
        if (result.Problems.Count > 0) { return; }
        var made = ((result.Files.Count == 0) ? string.Empty : Join(names: result.Files.Select(selector: static file => $"{file.Path}\n{SourceGenerators.VersionOf(file: file)}")));

        lock (m_lock) {
            var key = KeyOf(project: project);
            var results = (m_names.GetValueOrDefault(key: key) ?? (m_names[key] = []));

            _ = results.RemoveAll(match: candidate => ((candidate.Whole == result.Whole) || (candidate.Seen == result.Seen)));
            results.Insert(index: 0, item: new Named(Made: made, Own: result.Own, Seen: result.Seen, Surface: result.Surface, Whole: result.Whole));
            if (results.Count > KeptPerProject) { results.RemoveRange(count: (results.Count - KeptPerProject), index: KeptPerProject); }
            if (made.Length > 0) { _ = m_files.TryAdd(key: made, value: result.Files); }
            m_unsaved = true;
        }
    }
    /// <summary>Writes what was kept since the last time to the store, and removes what no result names any more.</summary>
    public void Save() {
        Dictionary<string, List<Named>> names;
        Dictionary<string, IReadOnlyList<CodeFile>> files;

        lock (m_lock) {
            if (!m_unsaved) { return; }
            m_unsaved = false;
            names = m_names.ToDictionary(comparer: PuckPaths.Comparer, elementSelector: static pair => pair.Value.ToList(), keySelector: static pair => pair.Key);
            var live = names.Values.SelectMany(selector: static results => results).Select(selector: static named => named.Made).ToHashSet(comparer: StringComparer.Ordinal);

            foreach (var gone in m_files.Keys.Where(predicate: made => !live.Contains(item: made)).ToList()) { _ = m_files.Remove(key: gone); }
            files = new Dictionary<string, IReadOnlyList<CodeFile>>(collection: m_files, comparer: StringComparer.Ordinal);
        }
        try {
            _ = System.IO.Directory.CreateDirectory(path: FilesFolder);
            _ = Parallel.ForEach(body: pair => {
                if (!File.Exists(path: Path.Combine(path1: FilesFolder, path2: pair.Key))) { WriteFiles(files: pair.Value, path: Path.Combine(path1: FilesFolder, path2: pair.Key)); }
            }, source: files);
            WriteSealed(path: NamesPath, write: writer => {
                writer.Write(value: names.Count);
                foreach (var (key, results) in names) {
                    writer.Write(value: key);
                    writer.Write(value: results.Count);
                    foreach (var named in results) { foreach (var name in new[] { named.Own, named.Whole, named.Seen, named.Surface, named.Made }) { writer.Write(value: name); } }
                }
            });
            var kept = names.Values.SelectMany(selector: static results => results).Select(selector: static named => named.Made).Append(element: "names").ToHashSet(comparer: StringComparer.Ordinal);

            foreach (var file in System.IO.Directory.EnumerateFiles(path: FilesFolder).Where(predicate: file => (!kept.Contains(item: Path.GetFileName(path: file)) && !AtomicFile.IsTemporary(path: file)))) { _ = FileRemoval.TryDelete(path: file); }
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or AggregateException)) {
            // A session that cannot write the store runs the generators again next time.
        }
    }
    /// <summary>Names what two or more names name together.</summary>
    public static string Join(IEnumerable<string> names) => Convert.ToHexStringLower(inArray: SHA256.HashData(source: Encoding.UTF8.GetBytes(s: string.Join(separator: '\n', values: names))))[..32];
    /// <summary>Runs a project's generators.</summary>
    /// <param name="project">The project, its references compiled with what their generators made.</param>
    /// <param name="facts">The project's facts.</param>
    /// <param name="generators">The generators.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>The files made, and what went wrong.</returns>
    public static async Task<(IReadOnlyList<CodeFile> Files, IReadOnlyList<string> Problems)> RunAsync(Project project, ProjectFacts facts, IReadOnlyList<ISourceGenerator> generators, CancellationToken cancellationToken) {
        if ((generators.Count == 0) || (await project.GetCompilationAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false) is not { } compilation)) { return ([], []); }
        var options = project.AnalyzerOptions;
        var results = CSharpGeneratorDriver.Create(additionalTexts: options.AdditionalFiles, generators: generators, optionsProvider: options.AnalyzerConfigOptionsProvider, parseOptions: ((CSharpParseOptions)project.ParseOptions!))
            .RunGenerators(cancellationToken: cancellationToken, compilation: compilation).GetRunResult().Results;
        var files = new List<CodeFile>();
        var problems = new List<string>();

        foreach (var result in results) {
            var name = result.Generator.GetGeneratorType().Name;

            if (result.Exception is { } exception) { problems.Add(item: $"{facts.Title}: {name} failed, so what it generates is missing: {exception.Message}"); }
            if (result.GeneratedSources.IsDefaultOrEmpty) { continue; }
            foreach (var source in result.GeneratedSources) {
                var content = Encoding.UTF8.GetBytes(s: source.SourceText.ToString());

                files.Add(item: new CodeFile(Content: content, Digest: Sha256Digest.Compute(content: content), Path: Path.GetFullPath(basePath: facts.Directory, path: $"{Folder}/{name}/{source.HintName}")));
            }
        }
        return ([.. files.OrderBy(comparer: StringComparer.Ordinal, keySelector: static file => file.Path)], problems);
    }
    /// <summary>Names what other projects can see of a project: what its reference assembly would show. The insides of
    /// bodies are no part of it, nor are private and internal members unless it makes them visible to a friend, nor the
    /// values its generated code holds (a digest of its sources, say), which name nothing.</summary>
    /// <param name="project">The project, without what its generators made.</param>
    /// <param name="texts">Its source files, by full path.</param>
    /// <param name="generated">What its generators made.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    public static async Task<string> SurfaceOfAsync(Project project, IReadOnlyDictionary<string, CodeFile> texts, IReadOnlyList<CodeFile> generated, CancellationToken cancellationToken) {
        var options = ((CSharpParseOptions)project.ParseOptions!);
        var documents = project.Documents.ToArray();
        var hasFriends = documents.AsParallel().Any(predicate: document => CodeText.Spells(file: texts[document.FilePath!], text: "InternalsVisibleTo"));
        var context = $"{hasFriends} {options.LanguageVersion} {string.Join(separator: ' ', values: options.PreprocessorSymbolNames)}";
        var shapes = new string?[(documents.Length + generated.Count)];

        await Parallel.ForAsync(body: async (index, token) => {
            var isGenerated = (index >= documents.Length);
            var file = (isGenerated ? generated[(index - documents.Length)] : texts[documents[index].FilePath!]);
            var known = Shapes.GetValue(derive: static _ => new(comparer: StringComparer.Ordinal), key: file);

            // A file reads the same wherever the same symbols are defined, and most files do not change between two states.
            if (!known.TryGetValue(key: context, value: out var shape)) {
                var root = (isGenerated
                    ? await CSharpSyntaxTree.ParseText(cancellationToken: token, options: options, text: CodeText.Of(file: file)).GetRootAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false)
                    : (await documents[index].GetSyntaxRootAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false))!);

                known[context] = (shape = (ShapeOf(hasFriends: hasFriends, root: root, values: !isGenerated) ?? string.Empty));
            }
            shapes[index] = shape;
        }, cancellationToken: cancellationToken, fromInclusive: 0, toExclusive: shapes.Length).ConfigureAwait(continueOnCapturedContext: false);
        // In no file's order: a file added or renamed shows only what it declares.
        return Join(names: [project.AssemblyName, .. shapes.OfType<string>().Where(predicate: static shape => (shape.Length > 0)).Order(comparer: StringComparer.Ordinal)]);
    }
    /// <summary>Names the declarations of a file that other projects can see: their tokens, in the file's own usings and
    /// nullable context. Comments and layout are no part of it.</summary>
    /// <param name="root">The file's syntax.</param>
    /// <param name="hasFriends">Whether internal members are visible to another project.</param>
    /// <param name="values">Whether the values of constants and the arguments of attributes count.</param>
    /// <returns>The name, or <see langword="null"/> when the file shows other projects nothing.</returns>
    public static string? ShapeOf(SyntaxNode root, bool hasFriends, bool values) {
        var buffer = new StringBuilder();
        var shows = false;

        foreach (var token in root.DescendantTokens(descendIntoChildren: node => !IsHidden(hasFriends: hasFriends, node: node, values: values))) {
            // A usings-only file shows nothing, unless it is every file's usings, or speaks for the assembly.
            shows |= ((token.Parent is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax or AttributeTargetSpecifierSyntax or GlobalStatementSyntax) || token.IsKind(kind: SyntaxKind.GlobalKeyword));
            if (token.HasLeadingTrivia && token.ContainsDirectives) {
                foreach (var trivia in token.LeadingTrivia.Where(predicate: static trivia => trivia.IsKind(kind: SyntaxKind.NullableDirectiveTrivia))) { _ = buffer.Append(value: trivia.ToString()).Append(value: '\n'); }
            }
            _ = buffer.Append(value: token.Text).Append(value: '\n');
        }
        return (shows ? Join(names: [buffer.ToString()]) : null);
    }

    // What no reference assembly would carry.
    private static bool IsHidden(SyntaxNode node, bool hasFriends, bool values) => node switch {
        BlockSyntax => (node.Parent is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax),
        ArrowExpressionClauseSyntax => (node.Parent is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or BasePropertyDeclarationSyntax),
        AttributeArgumentListSyntax => !values,
        EqualsValueClauseSyntax { Parent.Parent.Parent: FieldDeclarationSyntax } => !values,
        // A structure's fields decide how it is laid out and used, whoever may name them.
        FieldDeclarationSyntax { Parent: StructDeclarationSyntax or RecordDeclarationSyntax { RawKind: ((int)SyntaxKind.RecordStructDeclaration) } } => false,
        MemberDeclarationSyntax member and not (BaseNamespaceDeclarationSyntax or EnumMemberDeclarationSyntax or GlobalStatementSyntax) => IsUnseen(hasFriends: hasFriends, member: member),
        _ => false,
    };
    private static bool IsUnseen(MemberDeclarationSyntax member, bool hasFriends) {
        var modifiers = member.Modifiers;

        if (modifiers.Any(kind: SyntaxKind.PublicKeyword) || modifiers.Any(kind: SyntaxKind.ProtectedKeyword)) { return false; }
        if (modifiers.Any(kind: SyntaxKind.InternalKeyword)) { return !hasFriends; }
        if (modifiers.Any(kind: SyntaxKind.PrivateKeyword)) { return true; }
        // Another part of a partial declaration can say who sees it, and an interface's members are public unsaid.
        if (modifiers.Any(kind: SyntaxKind.PartialKeyword) || (member.Parent is InterfaceDeclarationSyntax)) { return false; }
        // Unsaid, a type outside any other is internal and a member is private, but for an explicit implementation.
        return (((member is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax) && (member.Parent is not TypeDeclarationSyntax))
            ? !hasFriends
            : (member is not (MethodDeclarationSyntax { ExplicitInterfaceSpecifier: not null } or BasePropertyDeclarationSyntax { ExplicitInterfaceSpecifier: not null } or DestructorDeclarationSyntax)));
    }
    private static string KeyOf(ProjectFacts project) => $"{project.Path}|{project.Framework}";
    private IReadOnlyList<CodeFile>? FilesOf(string made) {
        if (made.Length == 0) { return []; }
        lock (m_lock) { if (m_files.TryGetValue(key: made, value: out var held)) { return held; } }
        using var reader = ReadSealed(path: Path.Combine(path1: FilesFolder, path2: made));

        if (reader is null) { return null; }
        var files = new CodeFile[reader.ReadInt32()];

        for (var index = 0; (index < files.Length); index++) {
            var name = reader.ReadString();
            var text = reader.ReadBytes(count: reader.ReadInt32());

            files[index] = new CodeFile(Content: text, Digest: Sha256Digest.Compute(content: text), Path: name);
        }
        lock (m_lock) { return (m_files.TryAdd(key: made, value: files) ? files : m_files[made]); }
    }
    // Reads what earlier processes kept, once. The caller holds the lock.
    private void Open() {
        if (m_opened) { return; }
        m_opened = true;
        using var reader = ReadSealed(path: NamesPath);

        if (reader is null) { return; }
        for (var count = reader.ReadInt32(); (count > 0); count--) {
            var results = new List<Named>();

            _ = m_names.TryAdd(key: reader.ReadString(), value: results);
            for (var index = reader.ReadInt32(); (index > 0); index--) { results.Add(item: new Named(Own: reader.ReadString(), Whole: reader.ReadString(), Seen: reader.ReadString(), Surface: reader.ReadString(), Made: reader.ReadString())); }
        }
    }
    private static void WriteFiles(string path, IReadOnlyList<CodeFile> files) => WriteSealed(path: path, write: writer => {
        writer.Write(value: files.Count);
        foreach (var file in files) {
            writer.Write(value: file.Path);
            writer.Write(value: file.Content.Length);
            writer.Write(buffer: file.Content);
        }
    });
    // A digest opens each file, so a damaged one reads as none.
    private static void WriteSealed(string path, Action<BinaryWriter> write) {
        using var buffer = new MemoryStream();

        using (var packed = new BrotliStream(compressionLevel: CompressionLevel.Fastest, leaveOpen: true, stream: buffer))
        using (var writer = new BinaryWriter(encoding: Encoding.UTF8, output: packed)) {
            writer.Write(value: Format);
            write(obj: writer);
        }
        var content = buffer.ToArray();

        AtomicFile.WriteAllBytes(bytes: [.. SHA256.HashData(source: content), .. content], path: path);
    }
    private static BinaryReader? ReadSealed(string path) {
        try {
            var content = File.ReadAllBytes(path: path);

            if ((content.Length <= Sha256Digest.SizeInBytes) || (Sha256Digest.Compute(content: content.AsSpan(start: Sha256Digest.SizeInBytes)) != Sha256Digest.Of(digest: content.AsSpan(length: Sha256Digest.SizeInBytes, start: 0)))) { return null; }
            var reader = new BinaryReader(encoding: Encoding.UTF8, input: new BrotliStream(mode: CompressionMode.Decompress, stream: new MemoryStream(buffer: content, count: (content.Length - Sha256Digest.SizeInBytes), index: Sha256Digest.SizeInBytes)));

            if (reader.ReadInt32() == Format) { return reader; }
            reader.Dispose();
            return null;
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return null;
        }
    }
}
