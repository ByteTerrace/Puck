using System.Collections.Concurrent;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>
/// Finds every file in a project set that can name or reach a target type through declarations, inheritance,
/// partial parts, <c>global using</c> directives, or carrier members without spelling the target type's name directly.
/// </summary>
internal sealed class TypeReach {
    private const int MaxCarrierTypes = 256;

    // Members C# invokes structurally from a receiver type without naming the member itself.
    private static readonly HashSet<string> ProtocolMethods = new(collection: [
        "Add", "Deconstruct", "GetAsyncEnumerator", "GetAwaiter", "GetEnumerator", "GetResult", "Invoke",
    ], comparer: StringComparer.Ordinal);

    private readonly HashSet<string> m_carrierNames;
    private readonly HashSet<string> m_directPaths;
    private readonly HashSet<ProjectId> m_fallbackProjects;

    private TypeReach(bool fellBack, HashSet<string> directPaths, HashSet<string> carrierNames, HashSet<ProjectId> fallbackProjects) {
        CarrierNames = carrierNames;
        DirectPaths = directPaths;
        FallbackProjects = fallbackProjects;
        FellBack = fellBack;
        m_carrierNames = carrierNames;
        m_directPaths = directPaths;
        m_fallbackProjects = fallbackProjects;
    }

    public IReadOnlySet<string> CarrierNames { get; }
    public IReadOnlySet<string> DirectPaths { get; }
    public IReadOnlySet<ProjectId> FallbackProjects { get; }
    public bool FellBack { get; }

    public static async Task<TypeReach> ComputeAsync(
        Solution solution,
        IReadOnlyDictionary<string, CodeFile> texts,
        IReadOnlySet<ProjectId> projects,
        IEnumerable<string> seedTypeNames,
        bool staticOnly,
        CancellationToken cancellationToken) {
        var carrierTypes = new HashSet<string>(comparer: StringComparer.Ordinal);
        var frontier = new List<string>();

        foreach (var raw in seedTypeNames) {
            AddCarrierType(name: raw);
        }
        var directPaths = new HashSet<string>(comparer: PuckPaths.Comparer);
        var carrierNames = new HashSet<string>(comparer: StringComparer.Ordinal);
        var fallbackProjects = new HashSet<ProjectId>();
        var documentsByPath = new Dictionary<string, List<Document>>(comparer: PuckPaths.Comparer);

        foreach (var projectId in projects) {
            if (solution.GetProject(projectId: projectId) is not { Language: LanguageNames.CSharp } project) { continue; }
            foreach (var document in project.Documents) {
                if ((document.FilePath is not { } path) || !texts.ContainsKey(key: path)) { continue; }
                if (!documentsByPath.TryGetValue(key: path, value: out var list)) { documentsByPath[path] = (list = []); }
                list.Add(item: document);
            }
        }

        var fellBack = false;
        var current = new HashSet<string>(collection: carrierTypes, comparer: StringComparer.Ordinal);

        while (frontier.Count > 0) {
            var candidates = documentsByPath.Keys.AsParallel()
                .Where(predicate: path => frontier.Any(predicate: name => CodeText.Spells(file: texts[path], text: name)))
                .ToList();

            if (candidates.Count == 0) { break; }
            foreach (var path in candidates) { _ = directPaths.Add(item: path); }

            var nextTypes = new ConcurrentDictionary<string, byte>(comparer: StringComparer.Ordinal);
            var nextMembers = new ConcurrentDictionary<string, byte>(comparer: StringComparer.Ordinal);
            var nextFallbacks = new ConcurrentDictionary<ProjectId, byte>();

            await Parallel.ForEachAsync(
                body: async (path, token) => {
                    var variants = DistinctVariants(docs: documentsByPath[path]);

                    foreach (var (doc, variantProjects) in variants) {
                        if (await doc.GetSyntaxRootAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false) is not { } root) { continue; }
                        InspectRoot(
                            carrierTypes: current,
                            nextFallbacks: nextFallbacks,
                            nextMembers: nextMembers,
                            nextTypes: nextTypes,
                            root: root,
                            staticOnly: staticOnly,
                            variantProjects: variantProjects
                        );
                    }
                },
                parallelOptions: new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(val1: 2, val2: (Environment.ProcessorCount / 2)) },
                source: candidates
            ).ConfigureAwait(continueOnCapturedContext: false);

            foreach (var id in nextFallbacks.Keys) { _ = fallbackProjects.Add(item: id); }
            foreach (var member in nextMembers.Keys) { _ = carrierNames.Add(item: member); }
            frontier.Clear();
            foreach (var typeName in nextTypes.Keys) { AddCarrierType(name: typeName); }
            if (carrierTypes.Count > MaxCarrierTypes) {
                fellBack = true;
                break;
            }
            current = new HashSet<string>(collection: carrierTypes, comparer: StringComparer.Ordinal);
        }

        return new TypeReach(carrierNames: carrierNames, directPaths: directPaths, fallbackProjects: fallbackProjects, fellBack: fellBack);

        void AddCarrierType(string name) {
            if (string.IsNullOrEmpty(value: name)) { return; }
            if (carrierTypes.Add(item: name)) { frontier.Add(item: name); }
            if (name.EndsWith(comparisonType: StringComparison.Ordinal, value: "Attribute") && (name.Length > "Attribute".Length)) {
                var shortName = name[..^"Attribute".Length];

                if (carrierTypes.Add(item: shortName)) { frontier.Add(item: shortName); }
            }
        }
    }
    public bool MayReach(ProjectId projectId, CodeFile file, Func<CodeFile, bool> usesCarrier) {
        if (FellBack || m_fallbackProjects.Contains(item: projectId) || m_directPaths.Contains(item: file.Path)) { return true; }
        if (m_carrierNames.Count == 0) { return false; }
        return (m_carrierNames.Any(predicate: name => CodeText.Spells(file: file, text: name)) && usesCarrier(arg: file));
    }

    private static IReadOnlyList<(Document Doc, List<ProjectId> Projects)> DistinctVariants(List<Document> docs) {
        if (docs.Count == 1) { return [(docs[0], [docs[0].Project.Id])]; }
        var seen = new List<(HashSet<string> Symbols, Document Doc, List<ProjectId> Projects)>();

        foreach (var doc in docs) {
            var symbols = ((doc.Project.ParseOptions as CSharpParseOptions)?.PreprocessorSymbolNames ?? []);
            var match = seen.Find(match: entry => entry.Symbols.SetEquals(other: symbols));

            if (match.Doc is not null) {
                match.Projects.Add(item: doc.Project.Id);
            } else {
                seen.Add(item: (new HashSet<string>(collection: symbols, comparer: StringComparer.Ordinal), doc, [doc.Project.Id]));
            }
        }
        return [.. seen.Select(selector: static entry => (entry.Doc, entry.Projects))];
    }
    private static void InspectRoot(
        SyntaxNode root,
        HashSet<string> carrierTypes,
        bool staticOnly,
        List<ProjectId> variantProjects,
        ConcurrentDictionary<string, byte> nextTypes,
        ConcurrentDictionary<string, byte> nextMembers,
        ConcurrentDictionary<ProjectId, byte> nextFallbacks) {
        HashSet<string>? localCarrierTypes = null;

        foreach (var directive in root.DescendantNodes(descendIntoChildren: static node => (node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)).OfType<UsingDirectiveSyntax>()) {
            var target = (((SyntaxNode?)directive.NamespaceOrType) ?? directive.Name);

            if (!SpellsAny(names: carrierTypes, node: target)) { continue; }
            if (directive.GlobalKeyword.IsKind(kind: SyntaxKind.GlobalKeyword)) {
                if (directive.StaticKeyword.IsKind(kind: SyntaxKind.StaticKeyword)) {
                    foreach (var id in variantProjects) { _ = nextFallbacks.TryAdd(key: id, value: 0); }
                } else if ((directive.Alias is { Name.Identifier.ValueText: { } alias }) && !carrierTypes.Contains(item: alias)) {
                    _ = nextTypes.TryAdd(key: alias, value: 0);
                }
            } else if (!staticOnly && (directive.Alias is { Name.Identifier.ValueText: { } localAlias }) && !carrierTypes.Contains(item: localAlias)) {
                localCarrierTypes ??= new HashSet<string>(collection: carrierTypes, comparer: StringComparer.Ordinal);
                _ = localCarrierTypes.Add(item: localAlias);
            }
        }
        if (staticOnly) { return; }
        var effectiveTypes = (localCarrierTypes ?? carrierTypes);

        foreach (var node in root.DescendantNodes(descendIntoChildren: static node => (node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax))) {
            if (node is DelegateDeclarationSyntax del) {
                if (SpellsAny(node: del.ReturnType, names: effectiveTypes) ||
                    SpellsAny(node: del.ParameterList, names: effectiveTypes) ||
                    del.ConstraintClauses.Any(predicate: clause => SpellsAny(names: effectiveTypes, node: clause))) {
                    _ = nextTypes.TryAdd(key: del.Identifier.ValueText, value: 0);
                }
                continue;
            }
            if (node is not BaseTypeDeclarationSyntax typeDecl) { continue; }
            var isPartial = ((typeDecl is TypeDeclarationSyntax partialCheck) && partialCheck.Modifiers.Any(kind: SyntaxKind.PartialKeyword));
            var typeMatches = (SpellsAny(node: typeDecl.BaseList, names: effectiveTypes) ||
                ((typeDecl is TypeDeclarationSyntax td) && (SpellsAny(node: td.ParameterList, names: effectiveTypes) || td.ConstraintClauses.Any(predicate: clause => SpellsAny(names: effectiveTypes, node: clause)))) ||
                (isPartial && SpellsAny(names: effectiveTypes, node: typeDecl)));

            if (typeMatches) { _ = nextTypes.TryAdd(key: typeDecl.Identifier.ValueText, value: 0); }
            if ((typeDecl is RecordDeclarationSyntax { ParameterList: { } recParams }) && !IsPrivateType(type: typeDecl)) {
                foreach (var parameter in recParams.Parameters) {
                    if (SpellsAny(node: parameter.Type, names: effectiveTypes)) { _ = nextMembers.TryAdd(key: parameter.Identifier.ValueText, value: 0); }
                }
            }
            if (typeDecl is not TypeDeclarationSyntax bodyDecl) { continue; }
            foreach (var member in bodyDecl.Members) {
                if (member is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax) { continue; }
                if (IsPrivateMember(member: member)) { continue; }
                switch (member) {
                    case IndexerDeclarationSyntax:
                    case OperatorDeclarationSyntax:
                    case ConversionOperatorDeclarationSyntax:
                    case ConstructorDeclarationSyntax:
                        if (SignatureHasType(member: member, names: effectiveTypes)) { _ = nextTypes.TryAdd(key: bodyDecl.Identifier.ValueText, value: 0); }
                        break;
                    case MethodDeclarationSyntax method:
                        if (SignatureHasType(member: method, names: effectiveTypes)) {
                            if (ProtocolMethods.Contains(item: method.Identifier.ValueText)) {
                                _ = nextTypes.TryAdd(key: bodyDecl.Identifier.ValueText, value: 0);
                            } else {
                                _ = nextMembers.TryAdd(key: method.Identifier.ValueText, value: 0);
                            }
                        }
                        break;
                    case PropertyDeclarationSyntax property:
                        if (SignatureHasType(member: property, names: effectiveTypes)) { _ = nextMembers.TryAdd(key: property.Identifier.ValueText, value: 0); }
                        break;
                    case EventDeclarationSyntax evt:
                        if (SignatureHasType(member: evt, names: effectiveTypes)) { _ = nextMembers.TryAdd(key: evt.Identifier.ValueText, value: 0); }
                        break;
                    case BaseFieldDeclarationSyntax field:
                        if (SpellsAny(node: field.Declaration.Type, names: effectiveTypes)) {
                            foreach (var variable in field.Declaration.Variables) { _ = nextMembers.TryAdd(key: variable.Identifier.ValueText, value: 0); }
                        }
                        break;
                    default:
                        break;
                }
            }
        }
    }
    private static bool SpellsAny(SyntaxNode? node, HashSet<string> names) =>
        ((node is not null) && node.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(predicate: name => names.Contains(item: name.Identifier.ValueText)));
    private static bool SignatureHasType(MemberDeclarationSyntax member, HashSet<string> names) => member
        .DescendantNodes(descendIntoChildren: static node => (node is not (BlockSyntax or ArrowExpressionClauseSyntax or AccessorListSyntax or EqualsValueClauseSyntax)))
        .OfType<SimpleNameSyntax>()
        .Any(predicate: name => names.Contains(item: name.Identifier.ValueText));
    private static bool IsPrivateType(BaseTypeDeclarationSyntax type) =>
        (type.Modifiers.Any(kind: SyntaxKind.PrivateKeyword) && !type.Modifiers.Any(kind: SyntaxKind.ProtectedKeyword));
    private static bool IsPrivateMember(MemberDeclarationSyntax member) {
        var modifiers = member.Modifiers;

        if (modifiers.Any(kind: SyntaxKind.PublicKeyword) || modifiers.Any(kind: SyntaxKind.InternalKeyword) || modifiers.Any(kind: SyntaxKind.ProtectedKeyword)) { return false; }
        if (modifiers.Any(kind: SyntaxKind.PrivateKeyword)) { return true; }
        if (member.Parent is InterfaceDeclarationSyntax) { return false; }
        return member switch {
            MethodDeclarationSyntax method => (method.ExplicitInterfaceSpecifier is null),
            BasePropertyDeclarationSyntax property => (property.ExplicitInterfaceSpecifier is null),
            _ => true,
        };
    }
}
