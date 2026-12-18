using System.Globalization;
using Puck.Assets.Documents;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Rewriting;
using Operand = Puck.State.ExpressionSpelling;

namespace Puck.Transpiler.Modules;

/// <summary>Resolves a source's import graph: each import names a module library, whose <c>let</c> and template
/// declarations it brings into the importer's compile, or a document, which the importer's document composes at load
/// (<see cref="IDocumentVocabulary.TryResolveImport"/>). The walk reports a name that resolves to nothing, a cycle
/// among libraries, and a library importing a document, which would compose nowhere.</summary>
public static class ModuleResolver {
    private sealed class ImportContext(PuckSourceTable sources, IDocumentVocabulary? vocabulary, CancellationToken cancellationToken) {
        private readonly Dictionary<(string Directory, string Name), (bool Found, string? Path, bool Library, string Reason)> m_resolved = [];
        private readonly Dictionary<string, HashSet<ImportNode>> m_rejected = new(comparer: Puck.Abstractions.PuckPaths.Comparer);
        private readonly HashSet<string> m_reportedSources = new(comparer: Puck.Abstractions.PuckPaths.Comparer);
        // Each library this walk read, by full path: a walk reads one file's bytes once, so an edit made while it runs
        // cannot hand two of its steps different trees.
        private readonly Dictionary<string, PuckSourceTable.Parsed> m_read = new(comparer: Puck.Abstractions.PuckPaths.Comparer);

        public IDocumentVocabulary? Vocabulary { get; } = vocabulary;
        public CancellationToken CancellationToken { get; } = cancellationToken;

        // The libraries this walk parsed rather than found held in the table.
        public int Parsed { get; private set; }

        // Resolves a name once per walk; library is the library's full path, or null for a document.
        public (bool Found, string? Path, bool Library, string Reason) Resolve(string directory, string name) {
            if (!m_resolved.TryGetValue(key: (directory, name), value: out var resolution)) {
                var found = (Vocabulary ?? FileDocuments.Instance).TryResolveImport(directory: directory, library: out var library, name: name, path: out var path, reason: out var reason);

                resolution = (found, ((path is null) ? null : Path.GetFullPath(path: path)), library, reason);
                m_resolved.Add(key: (directory, name), value: resolution);
            }
            return resolution;
        }

        private static string DirectoryOf(string source) => (Path.GetDirectoryName(path: source) ?? "");

        public void Reject(string source, ImportNode import) {
            if (!m_rejected.TryGetValue(key: source, value: out var edges)) {
                m_rejected.Add(key: source, value: (edges = new(comparer: ReferenceEqualityComparer.Instance)));
            }
            edges.Add(item: import);
        }
        public bool Rejected(string source, ImportNode import) => (m_rejected.TryGetValue(key: source, value: out var edges) && edges.Contains(item: import));
        public bool FirstReport(string? path) => ((path is null) || m_reportedSources.Add(item: path));
        public string? Library(string source, ImportNode import) {
            if (import.NamesFile || Rejected(import: import, source: source)) { return null; }
            var resolved = Resolve(directory: DirectoryOf(source: source), name: import.Path);

            return ((resolved.Found && resolved.Library) ? resolved.Path : null);
        }
        public DocumentNode Read(string path) => ReadParsed(path: path).Document;
        public int SourceLength(string path) => ReadParsed(path: path).SourceLength;

        private PuckSourceTable.Parsed ReadParsed(string path) {
            CancellationToken.ThrowIfCancellationRequested();
            if (!m_read.TryGetValue(key: path, value: out var read)) {
                read = sources.Read(parsed: out var parsed, path: path, vocabulary: Vocabulary);
                m_read.Add(key: path, value: read);
                if (parsed) { Parsed++; }
            }
            return read;
        }
    }
    // What the loads a walk makes cost: the work charged, and the part of it that rewrote declarations, which an alias
    // over them rewrites again.
    private readonly record struct ImportCost(long RewriteWork, long Work);
    // A library loaded under one namespace and selection, its path spelled as its key (PuckPaths.Key), so two
    // spellings of one file with the same selection are one load.
    private readonly record struct ModuleImportIdentity(string PathKey, string Namespace, string Selection) {
        public static ModuleImportIdentity Of(string path, string @namespace, IReadOnlyList<string> selected) => new(
            Namespace: @namespace,
            PathKey: Puck.Abstractions.PuckPaths.Key(path: path),
            Selection: ((selected.Count == 0)
                ? string.Empty
                : string.Join(separator: ",", values: selected.Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal)))
        );
    }
    // The vocabulary-free reading of an import: the name is a library beside the importer.
    private sealed class FileDocuments : IDocumentVocabulary {
        public static FileDocuments Instance { get; } = new();

        public string? NameCallArgument(string callName, int positionalIndex) => null;
    }

    private static long AddBounded(long left, long right) => Math.Min(
        val1: (DocumentEvaluationBudget.WorkLimit + 1L),
        val2: (left + right)
    );
    private static string? DeclarationName(StatementNode statement) => (statement switch {
        LetNode let => let.Name,
        TemplateNode template => template.Name,
        _ => null,
    });
    // Renames the chosen top-level `let` and template declarations, and every read of them, through the one rewriter.
    private static IReadOnlyList<StatementNode> RenameModuleSymbols(IReadOnlyList<StatementNode> statements, Dictionary<string, string> symbols, IDocumentVocabulary? vocabulary) {
        if (symbols.Count == 0) {
            return statements;
        }

        return [.. new ImportedSymbolRewriter(symbols: symbols, vocabulary: vocabulary).Rewrite(document: new DocumentNode(null, statements)).Statements.Select(selector: statement => (statement switch {
            LetNode let when symbols.TryGetValue(key: let.Name, value: out var renamed) => let with { Name = renamed },
            TemplateNode template when symbols.TryGetValue(key: template.Name, value: out var renamed) => template with { Name = renamed },
            _ => statement,
        }))];
    }
    // Renames a module's public declarations (skipping already-private generated symbols) to the aliased names its
    // importer sees.
    private static IReadOnlyList<StatementNode> PrefixModuleSymbols(IReadOnlyList<StatementNode> statements, string alias, IDocumentVocabulary? vocabulary) {
        var symbols = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        foreach (var statement in statements) {
            var name = DeclarationName(statement: statement);

            if ((name is not null) && !GeneratedName.IsGenerated(name: name)) {
                symbols.TryAdd(key: name, value: QualifiedName.Parse(text: alias).Append(member: name).ToString());
            }
        }

        return RenameModuleSymbols(statements: statements, symbols: symbols, vocabulary: vocabulary);
    }
    private static bool HasExplicitExports(DocumentNode document, out HashSet<string> exported) {
        exported = new HashSet<string>(comparer: StringComparer.Ordinal);
        var found = false;

        foreach (var export in document.Statements.OfType<ExportNode>()) {
            if (export.FacetExplicit) { continue; }
            found = true;
            exported.UnionWith(other: export.Names);
        }

        return found;
    }
    private static HashSet<string> DeclaredNames(DocumentNode document) {
        var declared = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var statement in document.Statements) {
            if (DeclarationName(statement: statement) is { } name) {
                declared.Add(item: name);
            }
        }

        return declared;
    }
    // Computes the names visible inside `document` (its own declarations plus what its library imports bring in) and
    // the surface it exports to its importers (explicit `export` declarations when present, otherwise all visible names).
    private static (HashSet<string> Visible, HashSet<string> Exported, bool Explicit) LibrarySurface(
        DocumentNode document,
        string source,
        ImportContext context,
        HashSet<string> active
    ) {
        var visible = DeclaredNames(document: document);

        foreach (var import in document.Statements.OfType<ImportNode>()) {
            if (context.Library(import: import, source: source) is not { } childPath) { continue; }
            if (!active.Add(item: childPath)) { continue; }
            try {
                var childDoc = context.Read(path: childPath);

                var (_, childExported, _) = LibrarySurface(
                    active: active,
                    context: context,
                    document: childDoc,
                    source: childPath
                );
                var brought = ((import.Names.Count > 0)
                    ? childExported.Where(predicate: name => import.Names.Contains(value: name, comparer: StringComparer.Ordinal))
                    : childExported);

                if (import.Alias is { } alias) {
                    var prefix = QualifiedName.Parse(text: alias);

                    foreach (var name in brought) {
                        visible.Add(item: prefix.Append(member: name).ToString());
                    }
                } else {
                    visible.UnionWith(other: brought);
                }
            } catch (Exception ex) when ((ex is not OperationCanceledException)) {
                // Parse failures are reported by TraverseImports.
            } finally {
                active.Remove(item: childPath);
            }
        }

        if (HasExplicitExports(document: document, exported: out var explicitSet)) {
            return (visible, explicitSet, true);
        }

        return (visible, visible, false);
    }

    // Rewrites each read of a module declaration to its imported name. A name a node binds for a child
    // (SyntaxScopes.Binds) is that binding there, as it is when lowered, so the child is rewritten without it. A
    // qualified binder (a shade input such as `ink.under`) shields the reads it covers, so a hidden `ink` declaration is
    // renamed while the body's `ink.under` stays the input it reads.
    private sealed class ImportedSymbolRewriter(IReadOnlyDictionary<string, string> symbols, IDocumentVocabulary? vocabulary, IReadOnlySet<string>? shielded = null) : PuckSyntaxRewriter {
        private ImportedSymbolRewriter Without(IEnumerable<string> names) {
            Dictionary<string, string>? visible = null;
            HashSet<string>? covered = null;

            foreach (var name in names) {
                if (name.Contains(value: QualifiedName.Separator)) {
                    covered ??= ((shielded is null) ? new HashSet<string>(comparer: StringComparer.Ordinal) : new HashSet<string>(collection: shielded, comparer: StringComparer.Ordinal));
                    covered.Add(item: name);
                    continue;
                }
                foreach (var symbol in symbols.Keys) {
                    if (SyntaxScopes.Covers(binder: name, name: symbol)) {
                        visible ??= new Dictionary<string, string>(collection: symbols, comparer: StringComparer.Ordinal);
                        visible.Remove(key: symbol);
                    }
                }
            }

            return (((visible is null) && (covered is null)) ? this : new ImportedSymbolRewriter(shielded: (covered ?? shielded), symbols: (visible ?? symbols), vocabulary: vocabulary));
        }

        protected override PuckSyntaxRewriter Within(SyntaxNode parent, SyntaxNode child) =>
            Without(names: SyntaxScopes.Binds(child: child, node: parent, vocabulary: vocabulary).Select(selector: static binder => binder.Name));

        private bool TryRewriteName(QualifiedName name, out string replacement, out IReadOnlyList<string> members, bool skipIdentity = false) {
            var prefix = name.ToString();
            var count = name.Segments.Count;

            while (!symbols.TryGetValue(key: prefix, value: out replacement!)) {
                if ((count == 1) || ((shielded is not null) && shielded.Contains(item: prefix))) {
                    members = [];
                    return false;
                }
                prefix = prefix[..prefix.LastIndexOf(value: QualifiedName.Separator)];
                count--;
            }
            members = ((count == name.Segments.Count) ? [] : [.. name.Segments.Skip(count: count)]);
            return (!skipIdentity || (replacement != prefix));
        }

        protected override Puck.State.ExpressionSpelling.SyntaxNode RewriteOperandSyntax(Puck.State.ExpressionSpelling.SyntaxNode node, DocumentValueForm form) {
            if (node is Puck.State.ExpressionSpelling.SourceLambda lambda) {
                return lambda with { Body = Without(names: [lambda.Binder, .. lambda.AdditionalParameters]).RewriteOperandSyntax(lambda.Body, DocumentValueForm.Expression) };
            }
            if (node is Puck.State.ExpressionSpelling.SourceLet let) {
                return let with {
                    Value = RewriteOperandSyntax(let.Value, DocumentValueForm.Expression),
                    Body = Without(names: [let.Name]).RewriteOperandSyntax(let.Body, DocumentValueForm.Expression),
                };
            }
            // An already-qualified operand binds through its parsed access chain.
            if ((form != DocumentValueForm.Key) && (QualifiedName.From(syntax: node) is { } name) &&
                TryRewriteName(members: out var members, name: name, replacement: out var replacement, skipIdentity: true)) {
                return ReplacePrefix(current: node, tail: members.Count);

                Operand.SyntaxNode ReplacePrefix(Operand.SyntaxNode current, int tail) {
                    if ((tail > 0) && (current is Operand.SourceAccess access)) {
                        return access with { Target = ReplacePrefix(current: access.Target, tail: (tail - 1)) };
                    }
                    Operand.SyntaxNode reference = new Operand.SourceName(replacement).WithLocationOf(source: ((Operand.NamedSourceNode)current));

                    for (var index = 0; (index < tail); index++) {
                        reference = new Operand.SourceAccess(reference, members[index]);
                    }
                    return reference;
                }
            }
            var rewritten = base.RewriteOperandSyntax(form: form, node: node);

            return (((rewritten is Operand.SourceCall call) && symbols.TryGetValue(key: call.Name, value: out var callable))
                ? call with { Name = callable } : rewritten);
        }
        protected override ExpressionNode RewriteExpression(ExpressionNode expression) {
            if ((QualifiedName.From(expression: expression) is { } name) &&
                TryRewriteName(name: name, replacement: out var replacement, members: out var members)) {
                return ReplacePrefix(current: expression, tail: members.Count) with { Parenthesized = expression.Parenthesized, Trivia = expression.Trivia };

                ExpressionNode ReplacePrefix(ExpressionNode current, int tail) {
                    if ((tail > 0) && (current is MemberAccessExpressionNode access)) {
                        return new MemberAccessExpressionNode(ReplacePrefix(current: access.Target, tail: (tail - 1)), access.Member,
                            expression.Offset, expression.Length, expression.Line, expression.Column) { NameSpan = access.NameSpan };
                    }
                    ExpressionNode reference = new IdentifierExpressionNode(replacement, expression.Offset, expression.Length, expression.Line, expression.Column) {
                        NameSpan = current switch {
                            MemberAccessExpressionNode member => member.NameSpan,
                            IdentifierExpressionNode identifier => (identifier.NameSpan ?? identifier.Span),
                            _ => null,
                        },
                    };

                    for (var index = 0; (index < tail); index++) {
                        reference = new MemberAccessExpressionNode(reference, members[index], expression.Offset, expression.Length, expression.Line, expression.Column);
                    }
                    return reference;
                }
            }
            var rewritten = base.RewriteExpression(expression: expression);

            return (((rewritten is CallExpressionNode call) && symbols.TryGetValue(key: call.Name, value: out var callable))
                ? call with { Name = callable } : rewritten);
        }
    }

    private static bool TraverseImports(
        DocumentNode doc,
        string currentPath,
        Dictionary<string, bool> visited,
        List<string> activeChain,
        DiagnosticBag diagnostics,
        ImportContext context,
        DiagnosticRelated? importedFrom = null
    ) {
        context.CancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(path: currentPath);
        var currentDir = (Path.GetDirectoryName(path: fullPath) ?? "");

        if (visited.TryGetValue(key: fullPath, value: out var valid)) {
            return valid;
        }

        activeChain.Add(item: fullPath);

        var success = true;

        // Every source the walk reads past the root is a library: a document import is never walked here.
        var inLibrary = (activeChain.Count > 1);
        var currentSourcePath = (inLibrary ? fullPath : null);
        using var sourceScope = diagnostics.PushSource(related: importedFrom, sourcePath: currentSourcePath);
        var aliases = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var importNode in doc.Statements.OfType<ImportNode>()) {
            // The parser refuses a file spelling wherever it reads one: into the root's diagnostics, and as a parse
            // failure of the library that holds it.
            if (importNode.NamesFile) {
                continue;
            }

            if ((importNode.Alias is { } alias) && !aliases.Add(item: alias)) {
                diagnostics.ReportError(code: PuckDiagnosticCodes.ImportGraph, message: $"Import alias '{alias}' is used more than once in this source.", span: importNode.Span);
                context.Reject(import: importNode, source: fullPath);
                diagnostics.NoteFailedImport(sourcePath: currentSourcePath, alias: alias, names: importNode.Names);
                success = false;
                continue;
            }

            var resolved = context.Resolve(directory: currentDir, name: importNode.Path);

            if (!resolved.Found) {
                if (context.FirstReport(path: resolved.Path)) {
                    diagnostics.ReportError(code: PuckDiagnosticCodes.ImportTargetMissing, message: resolved.Reason, span: importNode.Span);
                }
                context.Reject(import: importNode, source: fullPath);
                diagnostics.NoteFailedImport(sourcePath: currentSourcePath, alias: importNode.Alias, names: importNode.Names);
                success = false;
                continue;
            }

            if (!resolved.Library) {
                if (inLibrary) {
                    diagnostics.ReportError(
                        code: PuckDiagnosticCodes.ImportGraph,
                        message: DiagnosticText.Compose(
                            fix: $"Import '{importNode.Path}' from the document that composes it",
                            problem: $"The module library '{Path.GetFileName(path: fullPath)}' imports the document '{importNode.Path}', and a library emits no document, so the document would compose into nothing"
                        ),
                        span: importNode.Span
                    );
                    context.Reject(import: importNode, source: fullPath);
                    success = false;
                } else if (importNode.Names.Count > 0) {
                    diagnostics.ReportError(
                        code: PuckDiagnosticCodes.ImportGraph,
                        message: DiagnosticText.Compose(
                            fix: $"Write 'import \"{importNode.Path}\"' without '{{ ... }}' to compose the document",
                            problem: $"Selective import '{{ {string.Join(separator: ", ", values: importNode.Names)} }}' targets document '{importNode.Path}', and selective imports apply only to module libraries"
                        ),
                        span: importNode.Span
                    );
                    context.Reject(import: importNode, source: fullPath);
                    success = false;
                }

                continue;
            }

            var library = resolved.Path!;

            if (importNode.Defaults) {
                diagnostics.ReportError(
                    code: PuckDiagnosticCodes.ImportGraph,
                    message: $"'{importNode.Path}' is a library. Only a document import can supply defaults.",
                    span: importNode.Span
                );
                context.Reject(import: importNode, source: fullPath);
                success = false;
                continue;
            }

            if (activeChain.Contains(
                library,
                Puck.Abstractions.PuckPaths.Comparer
            )) {
                var cycle = string.Join(
                    separator: " -> ",
                    values: activeChain.Concat(second: [library]).Select(selector: Path.GetFileName)
                );

                diagnostics.ReportError(
                    code: PuckDiagnosticCodes.ImportGraph,
                    message: DiagnosticText.Compose(
                        fix: "Move what the sources share into a third library that both import",
                        problem: $"The imports form a cycle: {cycle}"
                    ),
                    span: importNode.Span
                );
                context.Reject(import: importNode, source: fullPath);
                success = false;

                continue;
            }

            if (activeChain.Count >= DocumentEvaluationBudget.DepthLimit) {
                diagnostics.ReportError(
                    code: PuckDiagnosticCodes.EvaluationLimit,
                    message: DiagnosticText.Compose(
                        fix: "Flatten the imports: have the top-level source import the libraries directly",
                        problem: $"The imports nest more than {DocumentEvaluationBudget.DepthLimit.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)} source documents deep, which is the most a compile follows"
                    ),
                    span: importNode.Span
                );
                context.Reject(import: importNode, source: fullPath);
                success = false;

                continue;
            }

            try {
                var subDoc = context.Read(path: library);
                var nextRelated = new DiagnosticRelated(
                    Message: $"Imported '{importNode.Path}' here.",
                    SourcePath: currentSourcePath,
                    Span: importNode.Span
                );

                if (!TraverseImports(
                    activeChain: activeChain,
                    context: context,
                    currentPath: library,
                    diagnostics: diagnostics,
                    doc: subDoc,
                    importedFrom: nextRelated,
                    visited: visited
                )) {
                    diagnostics.NoteFailedImport(sourcePath: currentSourcePath, alias: importNode.Alias, names: importNode.Names);
                    success = false;
                }
                if (importNode.Names.Count > 0) {
                    var (_, childExported, childExplicit) = LibrarySurface(
                        active: new HashSet<string>(comparer: Puck.Abstractions.PuckPaths.Comparer) { library },
                        context: context,
                        document: subDoc,
                        source: library
                    );
                    var childDeclared = DeclaredNames(document: subDoc);
                    var available = ((childExported.Count == 0)
                        ? "none"
                        : string.Join(separator: ", ", values: childExported.Order(comparer: StringComparer.Ordinal)));

                    foreach (var requested in importNode.Names) {
                        if (childExported.Contains(item: requested)) { continue; }
                        if (childExplicit && childDeclared.Contains(item: requested)) {
                            diagnostics.ReportError(
                                code: PuckDiagnosticCodes.ImportTargetMissing,
                                message: DiagnosticText.Compose(
                                    fix: $"Add 'export {requested}' in '{importNode.Path}', or import one of its exports: {available}",
                                    problem: $"'{requested}' is private in library '{importNode.Path}'"
                                ),
                                span: importNode.Span
                            );
                        } else {
                            var suggestion = DocumentNearestNames.Suggestion(candidates: childExported, name: requested);

                            diagnostics.ReportError(
                                code: PuckDiagnosticCodes.ImportTargetMissing,
                                message: $"{DiagnosticText.Compose(problem: $"Library '{importNode.Path}' does not export '{requested}'")}{suggestion} {DiagnosticText.Compose(problem: $"Its exports are: {available}")}",
                                span: importNode.Span
                            );
                        }
                        success = false;
                    }
                }
            } catch (Exception ex) when ((ex is not OperationCanceledException)) {
                if (context.FirstReport(path: library)) {
                    diagnostics.ReportError(
                        code: PuckDiagnosticCodes.ImportGraph,
                        message: DiagnosticText.Compose(
                            fix: $"Fix the error in '{importNode.Path}' and compile again",
                            problem: $"The imported module '{importNode.Path}' could not be read: {ex.Message}"
                        ),
                        span: importNode.Span
                    );
                }
                context.Reject(import: importNode, source: fullPath);
                diagnostics.NoteFailedImport(sourcePath: currentSourcePath, alias: importNode.Alias, names: importNode.Names);
                success = false;
            }
        }

        if (inLibrary && success && HasExplicitExports(document: doc, exported: out _)) {
            var (visible, _, _) = LibrarySurface(
                active: new HashSet<string>(comparer: Puck.Abstractions.PuckPaths.Comparer) { fullPath },
                context: context,
                document: doc,
                source: fullPath
            );

            foreach (var export in doc.Statements.OfType<ExportNode>()) {
                if (export.FacetExplicit) { continue; }
                foreach (var exportName in export.Names) {
                    if (visible.Contains(item: exportName)) { continue; }
                    var suggestion = DocumentNearestNames.Suggestion(candidates: visible, name: exportName);

                    diagnostics.ReportError(
                        code: PuckDiagnosticCodes.ImportGraph,
                        message: $"{DiagnosticText.Compose(problem: $"Library '{Path.GetFileName(path: fullPath)}' exports '{exportName}', which it does not declare")}{suggestion}",
                        span: export.Span
                    );
                    success = false;
                }
            }
        }

        activeChain.RemoveAt(index: (activeChain.Count - 1));
        visited.Add(key: fullPath, value: success);
        return success;
    }

    /// <summary>Walks the root's import graph and brings every module library's <c>let</c> and template
    /// declarations into the root, ahead of its own statements, each under its import's alias when it has one, and
    /// removes the library's import. A library's other statements stay where they are written, and a document import
    /// stays in the root for the vocabulary to lower as a composition entry.</summary>
    /// <param name="rootDoc">The root source's parsed tree.</param>
    /// <param name="rootPath">The root source's path; its imports resolve beside it.</param>
    /// <param name="diagnostics">The bag the walk reports into.</param>
    /// <param name="budget">The compile's one evaluation budget, which the walk charges for the declarations it brings
    /// in and the lowering that follows goes on charging; its cancellation token stops the walk.</param>
    /// <param name="sources">The compile session's parses, which every library the walk reads comes through.</param>
    /// <param name="parsed">The number of libraries the walk parsed rather than found held in
    /// <paramref name="sources"/>.</param>
    /// <param name="vocabulary">The vocabulary that resolves an import's name; names are libraries when omitted.</param>
    /// <returns>The root with the available imported declarations, or <see langword="null"/> when their cost
    /// exceeds the evaluation budget.</returns>
    public static DocumentNode? ImportModules(
        DocumentNode rootDoc,
        string rootPath,
        DiagnosticBag diagnostics,
        DocumentEvaluationBudget budget,
        PuckSourceTable sources,
        out int parsed,
        IDocumentVocabulary? vocabulary = null
    ) {
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(sources);

        var context = new ImportContext(cancellationToken: budget.CancellationToken, sources: sources, vocabulary: vocabulary);

        try {
            return Import(budget: budget, context: context, diagnostics: diagnostics, rootDoc: rootDoc, rootPath: rootPath);
        } finally {
            parsed = context.Parsed;
        }
    }

    private static DocumentNode? Import(DocumentNode rootDoc, string rootPath, DiagnosticBag diagnostics, DocumentEvaluationBudget budget, ImportContext context) {
        var fullPath = Path.GetFullPath(path: rootPath);

        _ = ValidateImportGraph(context: context, diagnostics: diagnostics, rootDoc: rootDoc, rootPath: fullPath);

        try {
            var cost = MeasureImportedModules(
                ceiling: (DocumentEvaluationBudget.WorkLimit - budget.Work),
                context: context,
                source: fullPath,
                depths: new(comparer: Puck.Abstractions.PuckPaths.Comparer),
                document: rootDoc,
                loaded: [],
                namespacePath: ""
            );

            budget.Spend(
                count: cost.Work,
                span: SourceSpan.None
            );
        } catch (DocumentEvaluationException ex) {
            diagnostics.Report(diagnostic: ex.ToDiagnostic());
            return null;
        }
        var imported = CollectModules(context: context, rootDoc: rootDoc, rootPath: rootPath);
        var qualified = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        foreach (var statement in imported) {
            if ((DeclarationName(statement: statement) is { } name) && name.Contains(value: QualifiedName.Separator)) {
                qualified.TryAdd(key: name, value: name);
            }
        }
        // A library's import is spent once its declarations are in, so the imports left each name a document.
        var root = ((qualified.Count == 0) ? rootDoc : new ImportedSymbolRewriter(symbols: qualified, vocabulary: context.Vocabulary).Rewrite(document: rootDoc));

        return root with {
            Statements = [
                .. imported,
                .. root.Statements.Where(predicate: statement => ((statement is not ImportNode import) ||
                    (!context.Rejected(import: import, source: fullPath) && (context.Library(import: import, source: fullPath) is null)))),
            ],
        };
    }
    // Charges the loads CollectModules makes, each once: a library under one namespace (the chain of aliases it was
    // imported through) is one load however many routes reach it, as CollectModules loads it, so a library many
    // libraries share costs its declarations once and a graph's charge grows with the libraries it holds, never with the
    // routes through it. A load costs one plus the source length of a library that declares anything (the rewrite its
    // declarations take), and an aliased import rewrites the declarations its load brought in once more. Aliases are
    // part of a load's namespace, so in a graph whose libraries import one library under two aliases every route is a
    // load of its own and the loads double with each level. The measure therefore stops once its charge passes
    // `ceiling`, the work the compile has left, as the budget charges work before making it: a refused graph costs the
    // loads up to the budget, never every route through it.
    private static ImportCost MeasureImportedModules(
        DocumentNode document,
        string source,
        string namespacePath,
        HashSet<ModuleImportIdentity> loaded,
        Dictionary<string, int> depths,
        ImportContext context,
        long ceiling,
        int traversalDepth = 1,
        string? currentSourcePath = null
    ) {
        if (traversalDepth > DocumentEvaluationBudget.DepthLimit) {
            throw new DocumentEvaluationException(
                $"An import graph nests at most {DocumentEvaluationBudget.DepthLimit} source documents.",
                document.Span
            ) {
                SourceAttributed = true,
                SourcePath = currentSourcePath,
            };
        }
        var rewriteWork = 0L;
        var work = 0L;

        foreach (var import in document.Statements.OfType<ImportNode>()) {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (context.Library(import: import, source: source) is not { } path) { continue; }
            if (((traversalDepth - 1) + ImportDepth(context: context, depths: depths, path: path, traversalDepth: (traversalDepth + 1))) >= DocumentEvaluationBudget.DepthLimit) {
                throw new DocumentEvaluationException(
                    $"An import graph nests at most {DocumentEvaluationBudget.DepthLimit} source documents.",
                    import.Span
                ) {
                    SourceAttributed = true,
                    SourcePath = currentSourcePath,
                };
            }
            var nextNamespace = ((import.Alias is not { } alias) ? namespacePath : ((namespacePath.Length == 0) ? alias : QualifiedName.Parse(text: namespacePath).Append(member: alias).ToString()));

            if (!loaded.Add(item: ModuleImportIdentity.Of(@namespace: nextNamespace, path: path, selected: import.Names))) { continue; }
            var imported = context.Read(path: path);
            var ownRewriteWork = (imported.Statements.Any(predicate: static statement => (statement is LetNode or TemplateNode))
                ? Math.Max(val1: 1, val2: context.SourceLength(path: path))
                : 0L
            );
            var descendants = MeasureImportedModules(imported, path, nextNamespace, loaded, depths, context, ceiling: (ceiling - work), traversalDepth: (traversalDepth + 1), currentSourcePath: path);
            var loadRewrite = AddBounded(left: ownRewriteWork, right: descendants.RewriteWork);

            rewriteWork = AddBounded(left: rewriteWork, right: loadRewrite);
            work = AddBounded(left: work, right: AddBounded(left: AddBounded(left: 1, right: ownRewriteWork), right: descendants.Work));
            if (import.Alias is not null) { work = AddBounded(left: work, right: loadRewrite); }
            if (work > ceiling) { break; }
        }
        return new ImportCost(RewriteWork: rewriteWork, Work: work);
    }
    // How many sources deep a library's imports nest, itself included, held once per library: the depth is the graph's,
    // whatever namespace a load brings it into.
    private static int ImportDepth(string path, Dictionary<string, int> depths, ImportContext context, int traversalDepth) {
        if (depths.TryGetValue(key: path, value: out var held)) { return held; }
        if (traversalDepth > DocumentEvaluationBudget.DepthLimit) { return traversalDepth; }
        var imported = context.Read(path: path);
        var depth = 1;

        foreach (var import in imported.Statements.OfType<ImportNode>()) {
            if (context.Library(import: import, source: path) is not { } child) { continue; }
            depth = Math.Max(val1: depth, val2: checked((ImportDepth(context: context, depths: depths, path: child, traversalDepth: (traversalDepth + 1)) + 1)));
        }
        depths.Add(key: path, value: depth);
        return depth;
    }

    /// <summary>Returns the <c>let</c> and template declarations the libraries <paramref name="rootDoc"/> imports hand
    /// it, named as its compile names them: each under the aliases it was imported through, and carrying the path of
    /// the library that declares it.</summary>
    /// <param name="rootDoc">The importing source's parsed tree.</param>
    /// <param name="rootPath">The importing source's path; its imports resolve beside it.</param>
    /// <param name="sources">The compile session's parses, which every library the walk reads comes through.</param>
    /// <param name="vocabulary">The vocabulary that resolves an import's name; names are libraries when omitted.</param>
    /// <param name="cancellationToken">Stops the walk.</param>
    /// <returns>The declarations, a library's own imports' ahead of its own. An import that names nothing, a library
    /// that does not parse and an import that would close a cycle hand over nothing, so an editor still reads the rest
    /// of a graph a compile refuses.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rootDoc"/>, <paramref name="rootPath"/> or
    /// <paramref name="sources"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<StatementNode> ImportedDeclarations(
        DocumentNode rootDoc,
        string rootPath,
        PuckSourceTable sources,
        IDocumentVocabulary? vocabulary = null,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(rootDoc);
        ArgumentNullException.ThrowIfNull(rootPath);
        ArgumentNullException.ThrowIfNull(sources);

        return CollectModules(context: new ImportContext(cancellationToken: cancellationToken, sources: sources, vocabulary: vocabulary), rootDoc: rootDoc, rootPath: rootPath);
    }

    private static List<StatementNode> CollectModules(DocumentNode rootDoc, string rootPath, ImportContext context) {
        var fullPath = Path.GetFullPath(path: rootPath);
        var collected = new List<StatementNode>();
        var emitted = new HashSet<(string PathKey, string Namespace, string Symbol)>();
        var privateCounter = 0;

        CollectModules(chain: [fullPath], context: context, document: rootDoc, emitted: emitted, loaded: [], namespacePath: "", output: collected, privateCounter: ref privateCounter, source: fullPath);

        return collected;
    }
    // A library is loaded once per namespace and selection: an import without an alias adds nothing to the namespace
    // chain, so two identical routes to one library are one load. When a library declares explicit `export` names or
    // an importer selects `{ a, b }`, unexported/unselected symbols stay privately renamed so internal helpers remain
    // reachable without leaking into or colliding with the importer's scope.
    private static void CollectModules(
        DocumentNode document,
        string source,
        string namespacePath,
        HashSet<ModuleImportIdentity> loaded,
        List<StatementNode> output,
        ImportContext context,
        List<string> chain,
        HashSet<(string PathKey, string Namespace, string Symbol)> emitted,
        ref int privateCounter
    ) {
        foreach (var import in document.Statements.OfType<ImportNode>()) {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (context.Library(import: import, source: source) is not { } path) { continue; }
            // A compile validates its graph first; an editor's walk of a refused one stops where it would recur.
            if ((chain.Count >= DocumentEvaluationBudget.DepthLimit) || chain.Contains(path, Puck.Abstractions.PuckPaths.Comparer)) { continue; }
            var nextNamespace = ((import.Alias is not { } alias) ? namespacePath : ((namespacePath.Length == 0) ? alias : QualifiedName.Parse(text: namespacePath).Append(member: alias).ToString()));

            if (!loaded.Add(item: ModuleImportIdentity.Of(@namespace: nextNamespace, path: path, selected: import.Names))) { continue; }
            DocumentNode imported;

            try {
                imported = context.Read(path: path);
            } catch (Exception exception) when ((exception is not OperationCanceledException)) {
                continue;
            }
            var hasExplicit = HasExplicitExports(document: imported, exported: out var explicitSet);
            var selective = (import.Names.Count > 0);
            var filtersSurface = (hasExplicit || selective);
            var childLoaded = (filtersSurface ? new HashSet<ModuleImportIdentity>() : loaded);
            var childEmitted = (filtersSurface ? new HashSet<(string PathKey, string Namespace, string Symbol)>() : emitted);
            var nested = new List<StatementNode>();

            chain.Add(item: path);
            CollectModules(chain: chain, context: context, document: imported, emitted: childEmitted, loaded: childLoaded, namespacePath: nextNamespace, output: nested, privateCounter: ref privateCounter, source: path);
            chain.RemoveAt(index: (chain.Count - 1));
            // A library's top-level enums travel with its templates and are never renamed or hidden: an enum is the composed
            // world's vocabulary (state.enums), which the importer registers before it lowers, whatever alias or selection
            // brought the library in.
            nested.AddRange(collection: imported.Statements.Where(predicate: static statement => (statement is LetNode or TemplateNode or EnumDeclarationNode { NameExpression: null }))
                .Select(selector: statement => (statement switch {
                    TemplateNode template => template with { DefinitionPath = path },
                    LetNode let => let with { DefinitionPath = path },
                    _ => statement,
                })));

            var pathKey = Puck.Abstractions.PuckPaths.Key(path: path);
            IReadOnlyList<StatementNode> prepared = nested;
            Dictionary<string, string>? privateRenames = null;
            string? privateTag = null;
            HashSet<string>? exposed = null;

            if (filtersSurface) {
                exposed = ((hasExplicit && selective)
                    ? new HashSet<string>(collection: import.Names.Where(predicate: explicitSet.Contains), comparer: StringComparer.Ordinal)
                    : (hasExplicit ? explicitSet : new HashSet<string>(collection: import.Names, comparer: StringComparer.Ordinal)));
            }

            // A name is judged once per load, so a library that declares one name twice keeps both declarations visible
            // and the scope reports the repeat under the name the author wrote.
            var judged = new HashSet<string>(comparer: StringComparer.Ordinal);

            foreach (var statement in nested) {
                if ((DeclarationName(statement: statement) is not { } name) || GeneratedName.IsGenerated(name: name) || !judged.Add(item: name)) { continue; }
                var hide = (((exposed is not null) && !exposed.Contains(item: name)) || !emitted.Add(item: (pathKey, nextNamespace, name)));

                if (hide) {
                    privateRenames ??= new Dictionary<string, string>(comparer: StringComparer.Ordinal);
                    privateTag ??= (++privateCounter).ToString(provider: CultureInfo.InvariantCulture);
                    privateRenames.TryAdd(key: name, value: GeneratedName.Join("mod", privateTag, name));
                }
            }
            if (privateRenames is not null) {
                prepared = RenameModuleSymbols(statements: prepared, symbols: privateRenames, vocabulary: context.Vocabulary);
            }
            output.AddRange(collection: ((import.Alias is null) ? prepared : PrefixModuleSymbols(alias: import.Alias, statements: prepared, vocabulary: context.Vocabulary)));
        }
    }

    /// <summary>Validates the import dependency graph starting from the root document.</summary>
    /// <param name="rootDoc">The parsed root document node.</param>
    /// <param name="rootPath">The filesystem path to the root document.</param>
    /// <param name="diagnostics">The DiagnosticBag to report resolution errors into.</param>
    /// <param name="sources">The compile session's parses, which every library the walk reads comes through.</param>
    /// <param name="vocabulary">Optional document vocabulary providing schema-specific lexical rules.</param>
    /// <param name="cancellationToken">Stops import traversal.</param>
    /// <returns>True if all imports resolve successfully without cycles.</returns>
    public static bool ValidateImportGraph(
        DocumentNode rootDoc,
        string rootPath,
        DiagnosticBag diagnostics,
        PuckSourceTable sources,
        IDocumentVocabulary? vocabulary = null,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(rootDoc);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(sources);

        var context = new ImportContext(cancellationToken: cancellationToken, sources: sources, vocabulary: vocabulary);

        return ValidateImportGraph(context: context, diagnostics: diagnostics, rootDoc: rootDoc, rootPath: rootPath);
    }

    private static bool ValidateImportGraph(DocumentNode rootDoc, string rootPath, DiagnosticBag diagnostics, ImportContext context) {
        var visited = new Dictionary<string, bool>(comparer: Puck.Abstractions.PuckPaths.Comparer);
        var activeChain = new List<string>();

        return TraverseImports(
            activeChain: activeChain,
            context: context,
            currentPath: rootPath,
            diagnostics: diagnostics,
            doc: rootDoc,
            visited: visited
        );
    }
}
