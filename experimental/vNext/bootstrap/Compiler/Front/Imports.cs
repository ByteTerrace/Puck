namespace Puck.Compiler;

/// <summary>Which modules a module sees.</summary>
public static class Imports {
    /// <summary>The standard modules that the language calls without an import: for populations, and for `==` of views.</summary>
    internal const string Places = "Populations", Views = "Views";

    /// <summary>Returns the modules imported by <paramref name="syntax"/> (including owner inputs) in source order.</summary>
    public static IEnumerable<(string Name, Span Span)> Of(Syntax syntax) =>
        syntax.Nodes.Where(n => n.Kind is SyntaxKind.Import or SyntaxKind.Input).Select(i => i.Kind == SyntaxKind.Input ? OwnerOf(syntax, i) : i.Token(TokenKind.Name, 1) is { } t ? (syntax.TextOf(t), t.Span) : null)
            .OfType<(string, Span)>().Concat(PopulationsOf(syntax).Take(1).Select(x => (Places, x.Field.Nodes[0].Span)))
            .Concat(LocalPopulations(syntax).Take(1).Select(t => (Places, t.Span))).DistinctBy(i => i.Item1);

    /// <summary>The types of the populations that the bodies of a module declare as locals, as `var units: [Unit; ..=8]`.</summary>
    static IEnumerable<Syntax> LocalPopulations(Syntax s) => s.Nodes.SelectMany(n => n.Kind is SyntaxKind.Var or SyntaxKind.Let ? n.Nodes.Where(IsPopulation) : LocalPopulations(n));

    /// <summary>Returns a candidate owner module for an unqualified input type not defined locally or by the language.</summary>
    static (string Name, Span Span)? OwnerOf(Syntax module, Syntax input) =>
        input.Nodes.Count > 0 && input.Nodes[0] is { Kind: SyntaxKind.NamedType } t && t.Token(TokenKind.Dot) is null && t.Text is var name && !Tokens.Language.Contains(name)
            && !module.Nodes.Any(n => n.Kind is SyntaxKind.Struct or SyntaxKind.Enum or SyntaxKind.Function or SyntaxKind.Script && n.Declared is { } own && n.TextOf(own) == name) ? (name, t.Span) : null;

    /// <summary>What a module writes as populations: each with its name, `flock` for a field of `state` and `Camp.army` for a member of a struct.</summary>
    static IEnumerable<(string Name, Syntax Field)> PopulationsOf(Syntax module) => module.All(SyntaxKind.State).SelectMany(s => s.All(SyntaxKind.Field).Select(f => (f.Name() ?? "", f)))
        .Concat(module.All(SyntaxKind.Struct).SelectMany(s => s.All(SyntaxKind.Member).Select(m => ($"{(s.Declared is { } n ? s.TextOf(n) : "")}.{m.Name()}", m)))).Where(x => x.Item2.Nodes is [var type, ..] && IsPopulation(type));

    /// <summary>Whether a type is written as a population's: <c>[T; ..=N]</c>, or with the end that would leave N out.</summary>
    static bool IsPopulation(Syntax type) => type.Kind == SyntaxKind.ArrayType && (type.Token(TokenKind.Inclusive) ?? type.Token(TokenKind.Range)) is not null;
}
