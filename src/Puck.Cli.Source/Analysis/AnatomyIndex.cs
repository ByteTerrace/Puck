using System.Collections.Concurrent;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>How a member uses a piece of state: the bits of one entry of <see cref="AnatomyMember.Touches"/>.</summary>
[Flags]
internal enum AnatomyUse {
    None = 0,
    Read = 1,
    Write = 2,
    Lock = 4,
}
/// <summary>A piece of state a type holds: a field or an automatic property, unless it is a constant or set once for the
/// whole process.</summary>
/// <param name="Name">The simple name.</param>
/// <param name="Type">The declared type as the source would spell it.</param>
/// <param name="Path">The declaring file.</param>
/// <param name="Line">The 1-based line of the declaration.</param>
/// <param name="Fixed">Whether only a constructor or an initializer may set it.</param>
/// <param name="Static">Whether the type holds it and not an instance.</param>
internal sealed record AnatomyState(string Name, string Type, string Path, int Line, bool Fixed, bool Static);
/// <summary>A member with a body, and what that body reaches.</summary>
internal sealed class AnatomyMember(string id, string name, string path, int line, int lines, bool construction, bool exposed) {
    /// <summary>Gets whether the member is a constructor or an initializer, whose writes set state up and say nothing
    /// about which state works together.</summary>
    public bool Construction { get; } = construction;
    /// <summary>Gets whether code outside the type can name the member.</summary>
    public bool Exposed { get; } = exposed;
    public string Id { get; } = id;
    public int Line { get; } = line;
    /// <summary>Gets the lines that hold code.</summary>
    public int Lines { get; } = lines;
    public string Name { get; } = name;
    public string Path { get; } = path;
    /// <summary>Gets the members of the same type its body calls.</summary>
    public HashSet<string> Calls { get; } = new(comparer: StringComparer.Ordinal);
    /// <summary>Gets the state of its own type its body uses, by name.</summary>
    public SortedDictionary<string, AnatomyUse> Touches { get; } = new(comparer: StringComparer.Ordinal);
}
/// <summary>A member, of any type, that uses some of a type's state: how much of it says whether the member handles the type
/// whole, so that state added to the type belongs in the member too.</summary>
internal sealed record AnatomyHandler(string Name, string Path, int Line, SortedSet<string> State);
/// <summary>A type measured whole, whatever number of files declares it.</summary>
internal sealed class AnatomyType(string id, string name, string kind, string? outer) {
    public SortedSet<string> Files { get; } = new(comparer: StringComparer.Ordinal);
    /// <summary>Gets the members that use its state, by identity.</summary>
    public SortedDictionary<string, AnatomyHandler> Handlers { get; } = new(comparer: StringComparer.Ordinal);
    public string Id { get; } = id;
    public string Kind { get; } = kind;

    /// <summary>Gets or sets the lines that hold code, its nested types' included.</summary>
    public int Lines { get; set; }

    public List<AnatomyMember> Members { get; private set; } = [];
    public string Name { get; } = name;
    /// <summary>Gets the outermost type that declares it, or <see langword="null"/> when none does.</summary>
    public string? Outer { get; } = outer;
    /// <summary>Gets or sets the project that declares it, empty until a declaration is read.</summary>
    public string Project { get; set; } = string.Empty;
    public List<AnatomyState> State { get; private set; } = [];
    /// <summary>Gets the members of this type that other types reach, each with the types that reach it.</summary>
    public SortedDictionary<string, SortedSet<string>> ReachedBy { get; } = new(comparer: StringComparer.Ordinal);
    /// <summary>Gets the state of this type that other types reach directly, each with the types that do.</summary>
    public SortedDictionary<string, SortedSet<string>> StateReachedBy { get; } = new(comparer: StringComparer.Ordinal);
    /// <summary>Gets the source types its bodies and signatures name.</summary>
    public SortedSet<string> Uses { get; } = new(comparer: StringComparer.Ordinal);
    /// <summary>Gets the source types that name it.</summary>
    public SortedSet<string> UsedBy { get; } = new(comparer: StringComparer.Ordinal);

    /// <summary>Puts what parallel readers added in source order, so a type reads the same whichever finished first.</summary>
    public void Settle() {
        Members = [.. Members.OrderBy(comparer: StringComparer.Ordinal, keySelector: static member => member.Path).ThenBy(keySelector: static member => member.Line).ThenBy(comparer: StringComparer.Ordinal, keySelector: static member => member.Id)];
        State = [.. State.OrderBy(comparer: StringComparer.Ordinal, keySelector: static state => state.Path).ThenBy(keySelector: static state => state.Line).ThenBy(comparer: StringComparer.Ordinal, keySelector: static state => state.Name)];
    }
}
/// <summary>
/// Reads, with the compiler, what types hold and which member uses what: every type of a solution, or the ones named.
/// <para>
/// Each file is read once, however many projects compile it and by however many paths they reach it. A name counts as a use
/// of what the compiler resolves it to. Where it resolves to several symbols and picks none (a method group in
/// <c>nameof</c>, a call no overload fits), only what all of them share is counted: the type that declares them, or nothing.
/// </para>
/// </summary>
internal sealed class AnatomyIndex {
    private readonly ConcurrentDictionary<string, AnatomyType> m_types = new(comparer: StringComparer.Ordinal);

    private int m_ambiguous;

    /// <summary>Gets how many names resolved to no one symbol, so that a use of some member went uncounted.</summary>
    public int Ambiguous => m_ambiguous;
    public IReadOnlyDictionary<string, AnatomyType> Types => m_types;

    internal static string IdOf(ISymbol symbol) =>
        (symbol.OriginalDefinition.GetDocumentationCommentId() ?? symbol.OriginalDefinition.ToDisplayString());
    internal static INamedTypeSymbol Outermost(INamedTypeSymbol type) {
        while (type.ContainingType is { } outer) { type = outer; }

        return type.OriginalDefinition;
    }

    private static bool InSource(ISymbol symbol) =>
        symbol.Locations.Any(predicate: static location => location.IsInSource);
    private static int CodeLines(SyntaxNode node) {
        var lines = new HashSet<int>();
        var tree = node.SyntaxTree;

        foreach (var token in node.DescendantTokens()) {
            var span = tree.GetLineSpan(span: token.Span);

            for (var line = span.StartLinePosition.Line; (line <= span.EndLinePosition.Line); line++) { _ = lines.Add(item: line); }
        }

        return lines.Count;
    }

    internal static bool IsState(ISymbol symbol) => symbol switch {
        IFieldSymbol field => (!field.IsConst && !(field.IsStatic && field.IsReadOnly) && !field.IsImplicitlyDeclared && (field.ContainingType?.TypeKind != TypeKind.Enum)),
        IPropertySymbol property => (!(property.IsStatic && (property.SetMethod is null)) && (property.ContainingType is { } type) && type.GetMembers().OfType<IFieldSymbol>().Any(predicate: field => SymbolEqualityComparer.Default.Equals(x: field.AssociatedSymbol, y: property))),
        _ => false,
    };

    // The use one name makes of the state it names. An element or a member of it that is assigned counts as a write of it:
    // the state is what changed, whichever part was named.
    private static AnatomyUse UseOf(SimpleNameSyntax name) {
        ExpressionSyntax expression = name;

        if ((name.Parent is MemberAccessExpressionSyntax access) && (access.Name == name)) { expression = access; }
        while (true) {
            if ((expression.Parent is ElementAccessExpressionSyntax element) && (element.Expression == expression)) { expression = element; continue; }
            if ((expression.Parent is ParenthesizedExpressionSyntax) || (expression.Parent is PostfixUnaryExpressionSyntax { RawKind: ((int)SyntaxKind.SuppressNullableWarningExpression) })) {
                expression = ((ExpressionSyntax)expression.Parent);

                continue;
            }

            break;
        }

        // `m_region.Count = 1` writes into a struct the field holds.
        var target = expression;

        while ((target.Parent is MemberAccessExpressionSyntax member) && (member.Expression == target)) { target = member; }

        switch (target.Parent) {
            case AssignmentExpressionSyntax assignment when (assignment.Left == target):
                return (assignment.IsKind(kind: SyntaxKind.SimpleAssignmentExpression) ? AnatomyUse.Write : AnatomyUse.Read | AnatomyUse.Write);
            case PrefixUnaryExpressionSyntax prefix when (prefix.IsKind(kind: SyntaxKind.PreIncrementExpression) || prefix.IsKind(kind: SyntaxKind.PreDecrementExpression)):
            case PostfixUnaryExpressionSyntax postfix when (postfix.IsKind(kind: SyntaxKind.PostIncrementExpression) || postfix.IsKind(kind: SyntaxKind.PostDecrementExpression)):
                return AnatomyUse.Read | AnatomyUse.Write;
            case ArgumentSyntax argument when argument.RefKindKeyword.IsKind(kind: SyntaxKind.OutKeyword):
                return AnatomyUse.Write;
            case ArgumentSyntax argument when argument.RefKindKeyword.IsKind(kind: SyntaxKind.RefKeyword):
            case RefExpressionSyntax:
                return AnatomyUse.Read | AnatomyUse.Write;
            case ArgumentSyntax { Parent: TupleExpressionSyntax { Parent: AssignmentExpressionSyntax deconstruction } tuple } when (deconstruction.Left == tuple):
                return AnatomyUse.Write;
            case LockStatementSyntax:
                return AnatomyUse.Lock;
            default:
                return AnatomyUse.Read;
        }
    }
    private AnatomyType TypeOf(INamedTypeSymbol type) {
        type = type.OriginalDefinition;

        return m_types.GetOrAdd(key: IdOf(symbol: type), valueFactory: id => new AnatomyType(
            id: id,
            kind: (type.IsRecord ? "record" : type.TypeKind.ToString().ToLowerInvariant()),
            name: type.ToDisplayString(format: SymbolDisplayFormat.CSharpShortErrorMessageFormat),
            outer: ((type.ContainingType is null) ? null : IdOf(symbol: Outermost(type: type)))
        ));
    }
    private void ReadType(TypeDeclarationSyntax node, SemanticModel model, string project, string path, AnatomyScope? scope) {
        if (model.GetDeclaredSymbol(declaration: node) is not INamedTypeSymbol symbol) { return; }

        // A type of a family asked about is read whole; any other only where it spells a name of that family.
        if (scope?.Families.Contains(item: IdOf(symbol: Outermost(type: symbol))) is true) { scope = null; }
        if (scope is not null) {
            // A caller contributes only inbound edges. Avoid constructing its state, formatting its
            // member types, or asking the compiler for declarations with no possible use.
            foreach (var member in node.Members) {
                if (member is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax) { continue; }
                if (member is BaseFieldDeclarationSyntax field) {
                    foreach (var variable in field.Declaration.Variables) {
                        if (variable.Initializer is { } initializer) { ReadCaller(body: initializer, declaration: variable); }
                    }
                } else {
                    ReadCaller(body: member, declaration: member);
                }
            }
            return;

            void ReadCaller(SyntaxNode body, SyntaxNode declaration) {
                if (body.DescendantNodes().Any(predicate: scope.MayUse) && (model.GetDeclaredSymbol(declaration: declaration) is { } caller)) {
                    _ = ReadMember(body: body, construction: false, model: model, path: path, scope: scope, symbol: caller, type: symbol);
                }
            }
        }

        var type = TypeOf(type: symbol);
        var state = new List<AnatomyState>();
        var members = new List<AnatomyMember>();

        foreach (var member in node.Members) {
            switch (member) {
                case BaseTypeDeclarationSyntax or DelegateDeclarationSyntax:
                    break;
                case BaseFieldDeclarationSyntax field:
                    foreach (var variable in field.Declaration.Variables) {
                        if (model.GetDeclaredSymbol(declaration: variable) is not { } declared) { continue; }
                        if ((declared is IFieldSymbol held) && IsState(symbol: held)) {
                            state.Add(item: new AnatomyState(
                                Fixed: held.IsReadOnly,
                                Line: (variable.GetLocation().GetLineSpan().StartLinePosition.Line + 1),
                                Name: held.Name,
                                Path: path,
                                Static: held.IsStatic,
                                Type: held.Type.ToDisplayString(format: SymbolDisplayFormat.MinimallyQualifiedFormat)
                            ));
                        }
                        if (variable.Initializer is { } initializer) {
                            members.Add(item: ReadMember(body: initializer, construction: true, model: model, path: path, scope: scope, symbol: declared, type: symbol));
                        }
                    }

                    break;
                default:
                    if (model.GetDeclaredSymbol(declaration: member) is not { } named) { break; }
                    if ((named is IPropertySymbol property) && IsState(symbol: property)) {
                        state.Add(item: new AnatomyState(
                            Fixed: ((property.SetMethod is null) || property.SetMethod.IsInitOnly),
                            Line: (member.GetLocation().GetLineSpan().StartLinePosition.Line + 1),
                            Name: property.Name,
                            Path: path,
                            Static: property.IsStatic,
                            Type: property.Type.ToDisplayString(format: SymbolDisplayFormat.MinimallyQualifiedFormat)
                        ));
                    }

                    members.Add(item: ReadMember(
                        body: member,
                        construction: (member is ConstructorDeclarationSyntax),
                        model: model,
                        path: path,
                        scope: scope,
                        symbol: named,
                        type: symbol
                    ));

                    break;
            }
        }

        // A record's positional members are state that no member declaration spells.
        foreach (var parameter in (node.ParameterList?.Parameters ?? [])) {
            if (symbol.GetMembers(name: parameter.Identifier.ValueText).OfType<IPropertySymbol>().FirstOrDefault(predicate: IsState) is not { } property) { continue; }

            state.Add(item: new AnatomyState(
                Fixed: ((property.SetMethod is null) || property.SetMethod.IsInitOnly),
                Line: (parameter.GetLocation().GetLineSpan().StartLinePosition.Line + 1),
                Name: property.Name,
                Path: path,
                Static: false,
                Type: property.Type.ToDisplayString(format: SymbolDisplayFormat.MinimallyQualifiedFormat)
            ));
        }

        lock (type) {
            // Two projects can each declare a type by one name; the one whose file sorts first names it.
            if ((type.Files.Count == 0) || (string.CompareOrdinal(strA: path, strB: type.Files.Min) < 0)) { type.Project = project; }
            _ = type.Files.Add(item: path);
            type.Lines += CodeLines(node: node);
            type.State.AddRange(collection: state);
            type.Members.AddRange(collection: members);
        }
    }
    private AnatomyMember ReadMember(SyntaxNode body, ISymbol symbol, INamedTypeSymbol type, SemanticModel model, string path, bool construction, AnatomyScope? scope) {
        var line = (body.GetLocation().GetLineSpan().StartLinePosition.Line + 1);

        if (body is MethodDeclarationSyntax method) { line = (method.Identifier.GetLocation().GetLineSpan().StartLinePosition.Line + 1); }

        var result = new AnatomyMember(
            construction: construction,
            exposed: (symbol.DeclaredAccessibility is (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal)),
            id: IdOf(symbol: symbol),
            line: line,
            // Only a type read whole is measured.
            lines: ((scope is null) ? CodeLines(node: body) : 0),
            name: symbol.Name,
            path: path
        );
        var own = type.OriginalDefinition;

        foreach (var name in body.DescendantNodes().OfType<SimpleNameSyntax>()) {
            if ((scope?.Names.Contains(item: name.Identifier.ValueText) is false) || (name is IdentifierNameSyntax { IsVar: true })) { continue; }
            if (Resolve(info: model.GetSymbolInfo(expression: name), sharedType: out var shared) is not { } used) {
                // Whichever member was meant, its type was named.
                if (shared is not null) { Link(used: shared, user: own); }

                continue;
            }
            if (used is INamedTypeSymbol namedType) {
                Link(used: namedType, user: own);

                continue;
            }
            if (used.ContainingType is not { } container) { continue; }

            container = container.OriginalDefinition;
            used = ((used is IMethodSymbol { ReducedFrom: { } reduced }) ? reduced : used).OriginalDefinition;
            if (!InSource(symbol: container)) { continue; }

            var same = SymbolEqualityComparer.Default.Equals(x: container, y: own);

            if (IsState(symbol: used)) {
                var use = UseOf(name: name);

                Handle(container: container, member: result, names: [used.Name], user: own);

                if (same) {
                    result.Touches[used.Name] = result.Touches.GetValueOrDefault(key: used.Name) | use;
                } else {
                    Reach(container: container, member: used.Name, state: true, user: own);
                }
            } else if (same) {
                _ = result.Calls.Add(item: IdOf(symbol: used));
            } else {
                Reach(container: container, member: IdOf(symbol: used), state: false, user: own);
            }
            if (!same) { Link(used: container, user: own); }
        }
        // A construction names every piece of state it passes, whether or not the arguments are spelled by name.
        foreach (var creation in body.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>()) {
            if ((scope?.MayCreate(creation: creation) is false) || (model.GetSymbolInfo(expression: creation).Symbol is not IMethodSymbol { ContainingType: { } made } constructor) || !InSource(symbol: made)) { continue; }

            var given = constructor.Parameters.Take(count: (creation.ArgumentList?.Arguments.Count ?? 0)).Select(selector: static parameter => parameter.Name);

            if (creation.ArgumentList?.Arguments.Any(predicate: static argument => (argument.NameColon is not null)) is true) {
                given = creation.ArgumentList.Arguments.Select(selector: static argument => argument.NameColon?.Name.Identifier.ValueText).OfType<string>();
            }

            var held = made.OriginalDefinition.GetMembers().Where(predicate: IsState).Select(selector: static member => member.Name).ToHashSet(comparer: StringComparer.OrdinalIgnoreCase);

            Handle(container: made.OriginalDefinition, member: result, names: [.. given.Where(predicate: held.Contains)], user: own);
        }

        return result;
    }
    // The one symbol a name means. Candidates are what the compiler considered and could not choose between: a lone one is
    // what was meant (it is inaccessible, or misused), and several say only what they have in common.
    private ISymbol? Resolve(SymbolInfo info, out INamedTypeSymbol? sharedType) {
        sharedType = null;
        if (info.Symbol is { } symbol) { return symbol; }
        if (info.CandidateSymbols.IsEmpty) { return null; }
        var first = info.CandidateSymbols[0];

        if (info.CandidateSymbols.All(predicate: candidate => SymbolEqualityComparer.Default.Equals(x: candidate.OriginalDefinition, y: first.OriginalDefinition))) { return first; }
        _ = Interlocked.Increment(location: ref m_ambiguous);
        if ((first.ContainingType is { } container) && info.CandidateSymbols.All(predicate: candidate => SymbolEqualityComparer.Default.Equals(x: candidate.ContainingType?.OriginalDefinition, y: container.OriginalDefinition))) { sharedType = container.OriginalDefinition; }
        return null;
    }
    private void Handle(INamedTypeSymbol container, AnatomyMember member, string[] names, INamedTypeSymbol user) {
        if (names.Length == 0) { return; }

        var type = TypeOf(type: container);

        lock (type) {
            var known = type.Handlers.TryGetValue(key: member.Id, value: out var handler);

            // Overloads share no identity, but a member can be spelled in two projects; the first place in path order names it.
            if (!known || ((string.CompareOrdinal(strA: member.Path, strB: handler!.Path) is var order) && ((order < 0) || ((order == 0) && (member.Line < handler.Line))))) {
                type.Handlers[member.Id] = (handler = new AnatomyHandler(Line: member.Line, Name: $"{user.Name}.{member.Name}", Path: member.Path, State: (handler?.State ?? new SortedSet<string>(comparer: StringComparer.OrdinalIgnoreCase))));
            }

            handler.State.UnionWith(other: names);
        }
    }
    private void Reach(INamedTypeSymbol container, string member, INamedTypeSymbol user, bool state) {
        // A nested type and the type around it are one family: a call between them crosses no boundary, but state one reads
        // in the other still ties the two together, so that is kept under the nested type's own name.
        var family = SymbolEqualityComparer.Default.Equals(x: Outermost(type: container), y: Outermost(type: user));

        if (family && !state) { return; }

        var type = TypeOf(type: container);
        var name = (family ? user.Name : Outermost(type: user).Name);

        lock (type) {
            var map = (state ? type.StateReachedBy : type.ReachedBy);

            if (!map.TryGetValue(key: member, value: out var users)) { map[member] = (users = new SortedSet<string>(comparer: StringComparer.Ordinal)); }
            _ = users.Add(item: name);
        }
    }
    private void Link(INamedTypeSymbol used, INamedTypeSymbol user) {
        if (!InSource(symbol: used) || (used.TypeKind == TypeKind.Error)) { return; }

        var from = Outermost(type: user);
        var to = Outermost(type: used);

        if (SymbolEqualityComparer.Default.Equals(x: from, y: to)) { return; }

        var source = TypeOf(type: from);
        var target = TypeOf(type: to);

        lock (source) { _ = source.Uses.Add(item: target.Id); }
        lock (target) { _ = target.UsedBy.Add(item: source.Id); }
    }

    /// <summary>Whether a type is the one a name asks for: its own name or the end of its dotted one, with or without type
    /// parameters.</summary>
    public static bool IsNamed(AnatomyType type, string name) {
        return (Ends(candidate: type.Name) || Ends(candidate: Plain(text: type.Name)));

        bool Ends(string candidate) => ((candidate == name) || candidate.EndsWith(comparisonType: StringComparison.Ordinal, value: $".{name}"));
        static string Plain(string text) {
            var plain = new System.Text.StringBuilder();
            var depth = 0;

            foreach (var character in text) {
                if (character == '<') { depth++; } else if (character == '>') { depth--; } else if (depth == 0) { _ = plain.Append(value: character); }
            }
            return plain.ToString();
        }
    }
    /// <summary>Reads the source files of a solution that lie under one folder.</summary>
    /// <param name="solution">The solution.</param>
    /// <param name="tree">The state it was built from.</param>
    /// <param name="root">The directory paths are shown relative to.</param>
    /// <param name="under">What a file's shown path starts with to be read.</param>
    /// <param name="names">The types asked about, whose entries alone are then whole; <see langword="null"/> for every type.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <param name="cache">Optional per-snapshot cache of deduplicated file paths for <paramref name="root"/> and <paramref name="under"/>.</param>
    public static async Task<AnatomyIndex> ReadAsync(Solution solution, CodeTree tree, string root, string under, IReadOnlyCollection<string>? names, CancellationToken cancellationToken, ConcurrentDictionary<(string Root, string Under), IReadOnlyList<(DocumentId DocumentId, string Path)>>? cache = null) {
        var index = new AnatomyIndex();
        var files = FilesOf(cache: cache, root: root, solution: solution, under: under);
        var scope = ((names is null) ? null : await AnatomyScope.OfAsync(cancellationToken: cancellationToken, files: files, names: names, solution: solution, tree: tree).ConfigureAwait(continueOnCapturedContext: false));

        await Parallel.ForEachAsync(
            body: async (file, token) => {
                if (scope?.MayConcern(document: file.Document, file: tree.Files[file.Document.FilePath!]) is false) { return; }
                if ((await file.Document.GetSyntaxRootAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false) is not { } syntax) ||
                    (await file.Document.GetSemanticModelAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false) is not { } model)) { return; }

                foreach (var node in syntax.DescendantNodes(descendIntoChildren: static node => (node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax)).OfType<TypeDeclarationSyntax>()) {
                    index.ReadType(model: model, node: node, path: file.Path, project: file.Document.Project.Name, scope: scope);
                }
            },
            parallelOptions: new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(val1: 2, val2: (Environment.ProcessorCount / 2)) },
            source: files
        ).ConfigureAwait(continueOnCapturedContext: false);

        // A type first met as someone's dependency was made without its project or its files; one never declared under the
        // folder has neither, and is not part of the answer. Nor is one only partly read.
        foreach (var (id, type) in index.m_types) {
            if ((type.Files.Count == 0) || (scope?.Families.Contains(item: (type.Outer ?? id)) is false)) { _ = index.m_types.TryRemove(key: id, value: out _); } else { type.Settle(); }
        }

        return index;
    }

    // Each C# file once, by the path it really has, read in one project: the one whose directory holds it most closely,
    // then the first in path order.
    private static IReadOnlyList<AnatomyFile> FilesOf(Solution solution, string root, string under, ConcurrentDictionary<(string Root, string Under), IReadOnlyList<(DocumentId DocumentId, string Path)>>? cache) {
        var entries = ((cache is not null)
            ? cache.GetOrAdd(key: (root, under), valueFactory: _ => ComputeFiles(root: root, solution: solution, under: under))
            : ComputeFiles(root: root, solution: solution, under: under));

        return [.. entries.Select(selector: entry => new AnatomyFile(Document: solution.GetDocument(documentId: entry.DocumentId)!, Path: entry.Path))];

        static IReadOnlyList<(DocumentId DocumentId, string Path)> ComputeFiles(Solution solution, string root, string under) {
            var real = new CodeTree.RealPaths();

            return [.. solution.Projects.Where(predicate: static project => (project.Language == LanguageNames.CSharp))
                .SelectMany(selector: static project => project.Documents).Where(predicate: static document => (document.FilePath is not null))
                .AsParallel()
                .Select(selector: document => (Document: document, File: real.Of(path: document.FilePath!)))
                .Select(selector: pair => (pair.Document, pair.File, Path: CliPaths.ToDisplay(fullPath: pair.File, relativeTo: root)))
                .Where(predicate: pair => (pair.Path.StartsWith(comparisonType: StringComparison.Ordinal, value: under) && !$"/{pair.Path}".Contains(comparisonType: StringComparison.Ordinal, value: "/obj/")))
                .GroupBy(comparer: PuckPaths.Comparer, keySelector: static pair => pair.File)
                .Select(selector: static same => same
                    .OrderByDescending(keySelector: static pair => (((Path.GetDirectoryName(path: pair.Document.Project.FilePath) is { } directory) && PuckPaths.IsWithin(path: pair.File, root: directory)) ? directory.Length : 0))
                    .ThenBy(comparer: StringComparer.Ordinal, keySelector: static pair => pair.Document.Project.FilePath)
                    .ThenBy(comparer: StringComparer.Ordinal, keySelector: static pair => pair.Document.FilePath)
                    .First())
                .OrderBy(comparer: StringComparer.Ordinal, keySelector: static pair => pair.Path)
                .Select(selector: static pair => (pair.Document.Id, pair.Path))];
        }
    }
}
/// <summary>One file to read and the document that stands for it.</summary>
internal sealed record AnatomyFile(Document Document, string Path);
/// <summary>
/// What reading only some types takes. A use of a type spells its name, a nested type's or a member's, or constructs it
/// with a bare <c>new(…)</c>, so a file that does none of these says nothing about it.
/// </summary>
internal sealed class AnatomyScope {
    private readonly HashSet<ProjectId> m_projects = [];
    private readonly HashSet<string> m_types = new(comparer: StringComparer.Ordinal);

    private int m_arguments;
    private TypeReach? m_reach;

    private AnatomyScope() { }

    /// <summary>Gets the identities of the outermost types asked about, and of those around a nested one.</summary>
    public HashSet<string> Families { get; } = new(comparer: StringComparer.Ordinal);
    /// <summary>Gets every name a use of them can spell.</summary>
    public HashSet<string> Names { get; } = new(comparer: StringComparer.Ordinal);

    /// <summary>Finds the types names ask for, and what their uses spell.</summary>
    public static async Task<AnatomyScope> OfAsync(Solution solution, IReadOnlyList<AnatomyFile> files, CodeTree tree, IReadOnlyCollection<string> names, CancellationToken cancellationToken) {
        var scope = new AnatomyScope();
        var simple = names.Select(selector: static name => name.Split(separator: '<')[0].Split(separator: '.')[^1]).Where(predicate: static name => (name.Length > 0)).ToHashSet(comparer: StringComparer.Ordinal);
        var families = new HashSet<INamedTypeSymbol>(comparer: SymbolEqualityComparer.Default);

        foreach (var file in files.Where(predicate: file => simple.Any(predicate: name => CodeText.Spells(file: tree.Files[file.Document.FilePath!], text: name)))) {
            var declared = (await file.Document.GetSyntaxRootAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false))!.DescendantNodes(descendIntoChildren: static node => (node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax))
                .OfType<TypeDeclarationSyntax>().Where(predicate: node => simple.Contains(item: node.Identifier.ValueText)).ToList();

            if (declared.Count == 0) { continue; }
            var graph = solution.GetProjectDependencyGraph();

            // The same file may be compiled into several assemblies. Each has its own callers.
            foreach (var document in solution.GetDocumentIdsWithFilePath(filePath: file.Document.FilePath!)) {
                if (scope.m_projects.Add(item: document.ProjectId)) {
                    scope.m_projects.UnionWith(other: graph.GetProjectsThatTransitivelyDependOnThisProject(projectId: document.ProjectId));
                }
            }
            var model = await file.Document.GetSemanticModelAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

            foreach (var node in declared) {
                if (model!.GetDeclaredSymbol(cancellationToken: cancellationToken, declaration: node) is INamedTypeSymbol symbol) { _ = families.Add(item: AnatomyIndex.Outermost(type: symbol)); }
            }
        }
        foreach (var family in families) {
            _ = scope.Families.Add(item: AnatomyIndex.IdOf(symbol: family));
            scope.AddNames(type: family);
        }
        var staticOnly = ((families.Count > 0) && families.All(predicate: IsAllStatic));

        scope.m_reach = await TypeReach.ComputeAsync(
            cancellationToken: cancellationToken,
            projects: scope.m_projects,
            seedTypeNames: scope.m_types,
            solution: solution,
            staticOnly: staticOnly,
            texts: tree.Files
        ).ConfigureAwait(continueOnCapturedContext: false);
        return scope;
    }
    /// <summary>Whether a file can use or declare one of the types.</summary>
    public bool MayConcern(Document document, CodeFile file) =>
        (m_projects.Contains(item: document.Project.Id) &&
         (m_reach?.MayReach(
             file: file,
             projectId: document.Project.Id,
             usesCarrier: f => (((m_arguments > 0) && CodeText.Spells(file: f, text: "new")) || Names.Any(predicate: name => CodeText.Spells(file: f, text: name)))
         ) is not false));
    public bool MayUse(SyntaxNode node) => node switch {
        SimpleNameSyntax name => Names.Contains(item: name.Identifier.ValueText),
        BaseObjectCreationExpressionSyntax creation => MayCreate(creation: creation),
        _ => false,
    };
    /// <summary>Whether a construction can make one of the types and pass its state.</summary>
    public bool MayCreate(BaseObjectCreationExpressionSyntax creation) =>
        (((creation.ArgumentList?.Arguments.Count ?? 0) is var count and > 0) && (count <= m_arguments) && (creation switch {
            ObjectCreationExpressionSyntax { Type: var type } => type.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(predicate: name => m_types.Contains(item: name.Identifier.ValueText)),
            _ => true,
        }));

    private static bool IsAllStatic(INamedTypeSymbol type) =>
        (type.IsStatic && type.GetTypeMembers().Where(predicate: static nested => (nested.DeclaredAccessibility != Accessibility.Private)).All(predicate: IsAllStatic));
    private void AddNames(INamedTypeSymbol type) {
        _ = m_types.Add(item: type.Name);
        _ = Names.Add(item: type.Name);
        if (type.Name.EndsWith(comparisonType: StringComparison.Ordinal, value: "Attribute")) { _ = Names.Add(item: type.Name[..^"Attribute".Length]); }
        var held = type.GetMembers().Where(predicate: AnatomyIndex.IsState).Select(selector: static member => member.Name).ToHashSet(comparer: StringComparer.OrdinalIgnoreCase);

        foreach (var member in type.GetMembers()) {
            // Callers outside the family cannot name private members or private nested types; the family itself reads whole.
            if (member.DeclaredAccessibility == Accessibility.Private) { continue; }
            if (member is INamedTypeSymbol nested) { AddNames(type: nested); continue; }
            if (member is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor) {
                // A construction contributes only the parameters matching state, never a call edge.
                if (constructor.Parameters.Any(predicate: parameter => held.Contains(item: parameter.Name))) {
                    m_arguments = Math.Max(val1: m_arguments, val2: constructor.Parameters.Length);
                }
                continue;
            }
            // An explicit implementation is named through its interface's member.
            if (!member.IsImplicitlyDeclared || (member is IPropertySymbol)) { _ = Names.Add(item: member.Name[(member.Name.LastIndexOf(value: '.') + 1)..]); }
        }
    }
}
