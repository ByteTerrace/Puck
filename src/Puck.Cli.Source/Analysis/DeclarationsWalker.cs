using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using Puck.Cli.Source;

namespace Puck.Cli.Analysis;

/// <summary>One declaration as its file spells it.</summary>
/// <param name="Line">The 1-based line of its name.</param>
/// <param name="Column">The 1-based column of its name.</param>
/// <param name="Kind">Its kind, one of <see cref="AnalysisKinds"/>.</param>
/// <param name="SimpleName">Its simple name.</param>
/// <param name="Name">Its dotted path, with type parameters and parameter types.</param>
/// <param name="Bases">The base list, or <see langword="null"/>.</param>
/// <param name="Attributes">The names of its attributes.</param>
internal sealed record Declaration(int Line, int Column, string Kind, string SimpleName, string Name, string? Bases, IReadOnlyList<string> Attributes);
// The syntax tier of the analysis verbs: what a parsed file declares, read straight off the tree with no
// compilation, no project load and no restore. It therefore sees every .cs file on disk — including the ones
// no project compiles, which the semantic tier is blind to — and in exchange it knows names, not symbols.
internal static class DeclarationsWalker {
    private static void Add(SyntaxNode node, string kind, SyntaxToken identifier, string simpleName, List<Declaration> declarations) {
        var position = identifier.GetLocation().GetLineSpan().StartLinePosition;

        declarations.Add(item: new Declaration(
            Attributes: ((node is MemberDeclarationSyntax member) ? [.. member.AttributeLists.SelectMany(selector: static list => list.Attributes).Select(selector: static attribute => attribute.Name.ToString())] : []),
            Bases: Bases(node: node),
            Column: (position.Character + 1),
            Kind: kind,
            Line: (position.Line + 1),
            Name: QualifiedName(
                node: node,
                simpleName: (simpleName + Signature(node: node))
            ),
            SimpleName: simpleName
        ));
    }
    // The base list a type declares, each entry flattened and joined canonically — the emitter supplies
    // the leading colon. Null when the declaration has no base list.
    private static string? Bases(SyntaxNode node) =>
        (((node as BaseTypeDeclarationSyntax)?.BaseList is { } list)
            ? string.Join(
                separator: ", ",
                values: list.Types.Select(selector: static type => Flatten(node: type))
            )
            : null
        );
    private static void CollectDeclarations(SyntaxNode node, List<Declaration> declarations) {
        switch (node) {
            // An extension block is a type declaration that names nothing, so there is no declaration to
            // report; its members are attributed to the enclosing static class (see QualifiedName).
            case BaseTypeDeclarationSyntax or DelegateDeclarationSyntax when (Identifier(node: node).ValueText.Length == 0):
                break;
            case BaseTypeDeclarationSyntax or DelegateDeclarationSyntax:
                Add(
                    node: node,
                    kind: TypeKind(node: node),
                    identifier: Identifier(node: node),
                    simpleName: SimpleName(node: node),
                    declarations: declarations
                );

                break;
            // An enum member is a constant field of its enum, and a positional record parameter declares a property:
            // both are members a caller names, though neither is spelled as a field or property declaration.
            case EnumMemberDeclarationSyntax member:
                Add(
                    node: member,
                    kind: "field",
                    identifier: member.Identifier,
                    simpleName: member.Identifier.ValueText,
                    declarations: declarations
                );

                break;
            case ParameterSyntax { Parent.Parent: RecordDeclarationSyntax } parameter:
                Add(
                    node: parameter,
                    kind: "property",
                    identifier: parameter.Identifier,
                    simpleName: parameter.Identifier.ValueText,
                    declarations: declarations
                );

                break;
            case BaseFieldDeclarationSyntax field:
                // One record per declarator: `int a, b;` declares two fields, and the attributes and any
                // filter apply to the whole declaration.
                foreach (var declarator in field.Declaration.Variables) {
                    Add(
                        node: field,
                        kind: ((field is EventFieldDeclarationSyntax)
                        ? "event"
                        : "field"),
                        identifier: declarator.Identifier,
                        simpleName: declarator.Identifier.ValueText,
                    declarations: declarations
                    );
                }

                break;
            case BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax:
                Add(
                    node: node,
                    kind: MemberKind(node: node),
                    identifier: Identifier(node: node),
                    simpleName: SimpleName(node: node),
                    declarations: declarations
                );

                break;
            default:
                break;
        }
    }
    private static int Compare(AnalysisRecord left, AnalysisRecord right) {
        var byPath = string.CompareOrdinal(
            strA: left.Path,
            strB: right.Path
        );

        if (byPath != 0) {
            return byPath;
        }

        if (left.Line != right.Line) {
            return left.Line.CompareTo(value: right.Line);
        }

        if (left.Column != right.Column) {
            return left.Column.CompareTo(value: right.Column);
        }

        var byRelation = string.CompareOrdinal(
            strA: left.Relation,
            strB: right.Relation
        );

        return ((byRelation != 0)
            ? byRelation
            : string.CompareOrdinal(
                strA: left.Name,
                strB: right.Name
            )
        );
    }
    private static bool Continues(SyntaxTriviaList trivia) =>
        trivia.Any(predicate: static item => item.IsKind(kind: SyntaxKind.DocumentationCommentExteriorTrivia));
    // A record is one line; the syntax it renders (a base list, parameter list, or cref) may span several
    // source lines with comments between tokens. Flatten renders tokens only, collapsing any original
    // separation to exactly one space, so `--name`/`--base` filtering matches what a record actually prints.
    private static string Flatten(SyntaxNode node) {
        var builder = new StringBuilder();
        var tokens = node.DescendantTokens().ToList();

        for (var index = 0; (index < tokens.Count); index++) {
            if (
                (index > 0) &&
                Separates(
                left: tokens[(index - 1)].TrailingTrivia,
                right: tokens[index].LeadingTrivia
            )
            ) {
                _ = builder.Append(value: ' ');
            }

            _ = builder.Append(value: tokens[index].Text);
        }

        return string.Join(
            separator: ' ',
            values: builder.ToString().Split(
                options: StringSplitOptions.RemoveEmptyEntries,
                separator: default(char[])
            )
        );
    }
    // The token a record's line and column point at — the name, not the modifiers or the doc comment.
    private static SyntaxToken Identifier(SyntaxNode node) =>
        node switch {
            BaseTypeDeclarationSyntax type => type.Identifier,
            DelegateDeclarationSyntax d => d.Identifier,
            MethodDeclarationSyntax method => method.Identifier,
            ConstructorDeclarationSyntax constructor => constructor.Identifier,
            DestructorDeclarationSyntax destructor => destructor.Identifier,
            OperatorDeclarationSyntax op => op.OperatorToken,
            ConversionOperatorDeclarationSyntax conversion => conversion.OperatorKeyword,
            PropertyDeclarationSyntax property => property.Identifier,
            EventDeclarationSyntax @event => @event.Identifier,
            IndexerDeclarationSyntax indexer => indexer.ThisKeyword,
            _ => node.GetFirstToken(),
        };
    private static string MemberKind(SyntaxNode node) =>
        node switch {
            ConstructorDeclarationSyntax => "ctor",
            EventDeclarationSyntax => "event",
            PropertyDeclarationSyntax or IndexerDeclarationSyntax => "property",
            _ => "method",
        };
    // The declaration's dotted path: enclosing namespaces, then enclosing types, then the name itself.
    private static string QualifiedName(SyntaxNode node, string simpleName) {
        var parts = new List<string> { simpleName };

        for (var current = node.Parent; (current is not null); current = current.Parent) {
            switch (current) {
                // A nameless enclosing type — an extension block — contributes no segment, so its members
                // read as members of the static class holding it rather than picking up an empty one.
                case TypeDeclarationSyntax { Identifier.ValueText.Length: 0 }:
                    break;
                case TypeDeclarationSyntax type:
                    parts.Add(item: (type.Identifier.ValueText + (TypeParameters(list: type.TypeParameterList) ?? string.Empty)));

                    break;
                case EnumDeclarationSyntax @enum:
                    parts.Add(item: @enum.Identifier.ValueText);

                    break;
                case BaseNamespaceDeclarationSyntax @namespace:
                    parts.Add(item: Flatten(node: @namespace.Name));

                    break;
                default:
                    break;
            }
        }

        parts.Reverse();

        return string.Join(
            separator: '.',
            values: parts
        );
    }
    // Whether the trivia between two tokens stands for a space. An empty gap does not. Neither does one
    // holding the `///` exterior of a documentation comment: that marker opens a CONTINUED line, so a cref
    // broken across two of them names one dotted path, not two words.
    private static bool Separates(SyntaxTriviaList left, SyntaxTriviaList right) =>
        (((left.Count > 0) || (right.Count > 0)) && !Continues(trivia: left) && !Continues(trivia: right));
    // Type parameters and, for the callable forms, the parameter types as written — enough to tell two
    // overloads apart without a semantic model.
    private static string Signature(SyntaxNode node) {
        var typeParameters = node switch {
            TypeDeclarationSyntax type => TypeParameters(list: type.TypeParameterList),
            DelegateDeclarationSyntax d => TypeParameters(list: d.TypeParameterList),
            MethodDeclarationSyntax method => TypeParameters(list: method.TypeParameterList),
            _ => null,
        };

        var parameters = node switch {
            BaseMethodDeclarationSyntax callable => callable.ParameterList,
            DelegateDeclarationSyntax d => d.ParameterList,
            IndexerDeclarationSyntax indexer => (indexer.ParameterList as BaseParameterListSyntax),
            _ => null,
        };

        var rendered = ((parameters is null)
            ? string.Empty
            : $"({string.Join(
                separator: ", ",
                values: parameters.Parameters.Select(selector: static parameter => ((parameter.Type is { } type)
                ? Flatten(node: type)
                : string.Empty))
            )})"
        );

        return ((typeParameters ?? string.Empty) + rendered);
    }
    // The declared simple name, spelled the way the declaration does: an operator keeps its keyword, an
    // indexer is `this`, a finalizer keeps its tilde.
    private static string SimpleName(SyntaxNode node) =>
        node switch {
            OperatorDeclarationSyntax op => $"operator {op.OperatorToken.Text}",
            ConversionOperatorDeclarationSyntax conversion => $"operator {Flatten(node: conversion.Type)}",
            IndexerDeclarationSyntax => "this",
            DestructorDeclarationSyntax destructor => $"~{destructor.Identifier.ValueText}",
            _ => Identifier(node: node).ValueText,
        };
    private static string TypeKind(SyntaxNode node) =>
        node switch {
            RecordDeclarationSyntax => "record",
            ClassDeclarationSyntax => "class",
            StructDeclarationSyntax => "struct",
            InterfaceDeclarationSyntax => "interface",
            EnumDeclarationSyntax => "enum",
            _ => "delegate",
        };
    // `<T, U>` as written, flattened. Null when the declaration takes no type parameters.
    private static string? TypeParameters(TypeParameterListSyntax? list) =>
        ((list is null)
            ? null
            : Flatten(node: list)
        );

    /// <summary>Reads everything a file declares.</summary>
    /// <param name="root">The file's syntax.</param>
    /// <returns>The declarations, in source order.</returns>
    public static IReadOnlyList<Declaration> Read(SyntaxNode root) {
        var declarations = new List<Declaration>();

        foreach (var node in root.DescendantNodes()) { CollectDeclarations(declarations: declarations, node: node); }
        return [.. declarations];
    }
    // Every record the query selects, ordered by (path, line, column, relation, name) — a total order,
    // so two runs over an unchanged tree emit byte-identical bytes.
    // Files are walked in parallel, each into its own list; the total order makes the merged result independent of
    // which walk finished first.
    public static List<AnalysisRecord> Collect(SourceCorpus corpus, DeclarationsQuery query) =>
        Collect(files: corpus.Files, query: query, read: static file => (file.Relative, Read(root: file.Root)));
    /// <summary>Collects the records a query selects.</summary>
    /// <param name="files">The files to read.</param>
    /// <param name="query">The query.</param>
    /// <param name="read">A file's display path and declarations.</param>
    /// <returns>The records, in path then position order.</returns>
    public static List<AnalysisRecord> Collect<T>(IReadOnlyList<T> files, DeclarationsQuery query, Func<T, (string Path, IReadOnlyList<Declaration> Declarations)> read) {
        var perFile = new List<AnalysisRecord>[files.Count];

        _ = Parallel.For(
            body: index => {
                var (path, declarations) = read(arg: files[index]);

                perFile[index] = [.. declarations.Where(predicate: query.Selects).Select(selector: declaration => new AnalysisRecord(
                    Column: declaration.Column,
                    Detail: declaration.Bases,
                    Kind: declaration.Kind,
                    Line: declaration.Line,
                    Name: declaration.Name,
                    Path: path,
                    Relation: "decl",
                    SimpleName: declaration.SimpleName
                ))];
            },
            fromInclusive: 0,
            toExclusive: files.Count
        );

        var merged = new List<AnalysisRecord>(capacity: perFile.Sum(selector: static records => records.Count));

        foreach (var records in perFile) {
            merged.AddRange(collection: records);
        }

        merged.Sort(comparison: Compare);

        return merged;
    }
}
