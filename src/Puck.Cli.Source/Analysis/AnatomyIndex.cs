using System.Collections.Concurrent;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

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
    public List<AnatomyMember> Members { get; } = [];
    public string Name { get; } = name;
    /// <summary>Gets the outermost type that declares it, or <see langword="null"/> when none does.</summary>
    public string? Outer { get; } = outer;
    /// <summary>Gets or sets the project that declares it, empty until a declaration is read.</summary>
    public string Project { get; set; } = string.Empty;
    public List<AnatomyState> State { get; } = [];
    /// <summary>Gets the members of this type that other types reach, each with the types that reach it.</summary>
    public SortedDictionary<string, SortedSet<string>> ReachedBy { get; } = new(comparer: StringComparer.Ordinal);
    /// <summary>Gets the state of this type that other types reach directly, each with the types that do.</summary>
    public SortedDictionary<string, SortedSet<string>> StateReachedBy { get; } = new(comparer: StringComparer.Ordinal);
    /// <summary>Gets the source types its bodies and signatures name.</summary>
    public SortedSet<string> Uses { get; } = new(comparer: StringComparer.Ordinal);
    /// <summary>Gets the source types that name it.</summary>
    public SortedSet<string> UsedBy { get; } = new(comparer: StringComparer.Ordinal);
}

/// <summary>Reads, with the compiler, what every type in a solution holds and which member uses what.</summary>
internal sealed class AnatomyIndex {
    private readonly ConcurrentDictionary<string, AnatomyType> m_types = new(comparer: StringComparer.Ordinal);

    public IReadOnlyDictionary<string, AnatomyType> Types => m_types;

    private static string IdOf(ISymbol symbol) =>
        (symbol.OriginalDefinition.GetDocumentationCommentId() ?? symbol.OriginalDefinition.ToDisplayString());
    private static INamedTypeSymbol Outermost(INamedTypeSymbol type) {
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
    private static bool IsState(ISymbol symbol) => symbol switch {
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
            if ((expression.Parent is ParenthesizedExpressionSyntax) || (expression.Parent is PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })) {
                expression = (ExpressionSyntax)expression.Parent;

                continue;
            }

            break;
        }

        // `m_region.Count = 1` writes into a struct the field holds.
        var target = expression;

        while ((target.Parent is MemberAccessExpressionSyntax member) && (member.Expression == target)) { target = member; }

        switch (target.Parent) {
            case AssignmentExpressionSyntax assignment when (assignment.Left == target):
                return (assignment.IsKind(kind: SyntaxKind.SimpleAssignmentExpression) ? AnatomyUse.Write : (AnatomyUse.Read | AnatomyUse.Write));
            case PrefixUnaryExpressionSyntax prefix when (prefix.IsKind(kind: SyntaxKind.PreIncrementExpression) || prefix.IsKind(kind: SyntaxKind.PreDecrementExpression)):
            case PostfixUnaryExpressionSyntax postfix when (postfix.IsKind(kind: SyntaxKind.PostIncrementExpression) || postfix.IsKind(kind: SyntaxKind.PostDecrementExpression)):
                return (AnatomyUse.Read | AnatomyUse.Write);
            case ArgumentSyntax argument when argument.RefKindKeyword.IsKind(kind: SyntaxKind.OutKeyword):
                return AnatomyUse.Write;
            case ArgumentSyntax argument when argument.RefKindKeyword.IsKind(kind: SyntaxKind.RefKeyword):
            case RefExpressionSyntax:
                return (AnatomyUse.Read | AnatomyUse.Write);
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
    private void ReadType(TypeDeclarationSyntax node, SemanticModel model, string project, string path) {
        if (model.GetDeclaredSymbol(declaration: node) is not INamedTypeSymbol symbol) { return; }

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
                            members.Add(item: ReadMember(body: initializer, construction: true, model: model, path: path, symbol: declared, type: symbol));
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
            _ = type.Files.Add(item: path);
            type.Project = project;
            type.Lines += CodeLines(node: node);
            type.State.AddRange(collection: state);
            type.Members.AddRange(collection: members);
        }
    }
    private AnatomyMember ReadMember(SyntaxNode body, ISymbol symbol, INamedTypeSymbol type, SemanticModel model, string path, bool construction) {
        var line = (body.GetLocation().GetLineSpan().StartLinePosition.Line + 1);

        if (body is MethodDeclarationSyntax method) { line = (method.Identifier.GetLocation().GetLineSpan().StartLinePosition.Line + 1); }

        var result = new AnatomyMember(
            construction: construction,
            exposed: (symbol.DeclaredAccessibility is (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal)),
            id: IdOf(symbol: symbol),
            line: line,
            lines: CodeLines(node: body),
            name: symbol.Name,
            path: path
        );
        var own = type.OriginalDefinition;

        foreach (var name in body.DescendantNodes().OfType<SimpleNameSyntax>()) {
            var info = model.GetSymbolInfo(expression: name);

            if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is not { } used) { continue; }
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
                    result.Touches[used.Name] = (result.Touches.GetValueOrDefault(key: used.Name) | use);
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
            if ((model.GetSymbolInfo(expression: creation).Symbol is not IMethodSymbol { ContainingType: { } made } constructor) || !InSource(symbol: made)) { continue; }

            var given = constructor.Parameters.Take(count: (creation.ArgumentList?.Arguments.Count ?? 0)).Select(selector: static parameter => parameter.Name);

            if (creation.ArgumentList?.Arguments.Any(predicate: static argument => (argument.NameColon is not null)) is true) {
                given = creation.ArgumentList.Arguments.Select(selector: static argument => argument.NameColon?.Name.Identifier.ValueText).OfType<string>();
            }

            var held = made.OriginalDefinition.GetMembers().Where(predicate: IsState).Select(selector: static member => member.Name).ToHashSet(comparer: StringComparer.OrdinalIgnoreCase);

            Handle(container: made.OriginalDefinition, member: result, names: [.. given.Where(predicate: held.Contains)], user: own);
        }

        return result;
    }
    private void Handle(INamedTypeSymbol container, AnatomyMember member, string[] names, INamedTypeSymbol user) {
        if (names.Length == 0) { return; }

        var type = TypeOf(type: container);

        lock (type) {
            if (!type.Handlers.TryGetValue(key: member.Id, value: out var handler)) {
                type.Handlers[member.Id] = (handler = new AnatomyHandler(Line: member.Line, Name: $"{user.Name}.{member.Name}", Path: member.Path, State: new SortedSet<string>(comparer: StringComparer.OrdinalIgnoreCase)));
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

    /// <summary>Reads every source file of a solution that lies under one folder.</summary>
    public static async Task<AnatomyIndex> ReadAsync(Solution solution, string root, string under, int workers, CancellationToken cancellationToken) {
        var index = new AnatomyIndex();
        var seen = new ConcurrentDictionary<string, byte>(comparer: StringComparer.OrdinalIgnoreCase);

        await Parallel.ForEachAsync(
            body: async (project, token) => {
                if (await project.GetCompilationAsync(cancellationToken: token) is not { } compilation) { return; }

                foreach (var document in project.Documents) {
                    if (document.FilePath is not { } file) { continue; }

                    var path = CliPaths.ToDisplay(fullPath: file, relativeTo: root);

                    if (
                        !path.StartsWith(comparisonType: StringComparison.Ordinal, value: under) ||
                        path.Contains(comparisonType: StringComparison.Ordinal, value: "/obj/") ||
                        !seen.TryAdd(key: file, value: 0)
                    ) { continue; }

                    if (await document.GetSyntaxTreeAsync(cancellationToken: token) is not { } tree) { continue; }

                    var model = compilation.GetSemanticModel(syntaxTree: tree);

                    foreach (var node in (await tree.GetRootAsync(cancellationToken: token)).DescendantNodes(descendIntoChildren: static node => (node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax)).OfType<TypeDeclarationSyntax>()) {
                        index.ReadType(model: model, node: node, path: path, project: project.Name);
                    }
                }
            },
            parallelOptions: new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = workers },
            source: solution.Projects.Where(predicate: static project => (project.Language == LanguageNames.CSharp))
        );

        // A type first met as someone's dependency was made without its project or its files; one never declared under the
        // folder has neither, and is not part of the answer.
        foreach (var (id, type) in index.m_types) {
            if (type.Files.Count == 0) { _ = index.m_types.TryRemove(key: id, value: out _); }
        }

        return index;
    }
}
