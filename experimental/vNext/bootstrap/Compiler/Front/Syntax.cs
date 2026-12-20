using System.Runtime.InteropServices;

namespace Puck.Compiler;

public enum SyntaxKind : byte {
    File, Module, Raw, Takes, Import, Input, State, Field, Lineage, Retired, Constant, Struct, Member, Enum, EnumValue, Dotted, Begin, Tick, Migrate,
    Function, Parameters, Parameter, Foreign, ForeignFunction, Cell, Entry,
    Pass, Vertex, Fragment, Draw,
    World, Rate, Seat, Port, Export, Instance, Budget, BudgetItem, Node, Platform, Limit, NodeEntry,
    Interface, InterfaceFunction, Where,
    Example, Block, Let, Var, Bindings, Assign, If, For, While, Match, Arm, Otherwise, Return, Break, Continue, Discard, Call, Value,
    Name, Number, Text, Unary, Binary, Conditional, Instead, Invoke, Arguments, Argument, Select, Element, Part, Group, List,
    NamedType, RangedType, ArrayType, ViewType, ReferenceType, MaybeType,
    Missing, Error,
}

/// <summary>
/// A lossless syntax tree as flat arrays (choice 19): the tokens, the nodes, and one child list. A child at or above
/// zero is a token's index; below zero it is <c>~node</c>. Every token is under exactly one node, so the tokens' texts
/// with their trivia give the file back.
/// </summary>
public sealed class Tree(Source source, Token[] tokens) {
    internal record struct Node(SyntaxKind Kind, int Children, int Count, int First, int End);
    internal readonly List<Node> Nodes = [];
    internal readonly List<int> Children = [];

    public Source Source { get; } = source;
    /// <summary>Where the parser lost its way, each from the statement or the item that a syntax error is in to the place where it went on surely.</summary>
    internal readonly List<Span> Lost = [];
    /// <summary>The words that misspelt ones were meant to be and are read as, by where they begin.</summary>
    internal readonly Dictionary<int, string> Meant = [];
    /// <summary>Where code stands that cannot be meant as it is written: of what is wrong in one of these only the first is told.</summary>
    internal readonly List<Span> Muddled = [];
    /// <summary>The tokens that are there twice: a node has them in its text and says nothing of them.</summary>
    internal readonly HashSet<int> Doubled = [];
    public IReadOnlyList<Token> Tokens => tokens;
    internal Token TokenAt(int i) => tokens[i];
    public Syntax Root => new(this, Nodes.Count - 1);
    public int NodeCount => Nodes.Count;

    /// <summary>The file's text, rebuilt by walking the tree.</summary>
    public string ToText() {
        var sb = new System.Text.StringBuilder();
        void Walk(int node) {
            var n = Nodes[node];
            for (var i = 0; i < n.Count; i++) {
                var c = Children[n.Children + i];
                if (c < 0) {
                    Walk(~c);
                } else {
                    var t = tokens[c];
                    sb.Append(Source.Text, t.Start - t.Trivia, t.Trivia + t.Length);
                }
            }
        }
        Walk(Nodes.Count - 1);
        return sb.ToString();
    }
}

/// <summary>A node of a tree, read by the kinds of its children.</summary>
public readonly record struct Syntax(Tree Tree, int Id) {
    Tree.Node Node => Tree.Nodes[Id];
    public SyntaxKind Kind => Node.Kind;
    /// <summary>Its first token, and the one after its last.</summary>
    internal int First => Node.First;
    internal int End => Node.End;
    internal ReadOnlySpan<int> ChildIds => CollectionsMarshal.AsSpan(Tree.Children).Slice(Node.Children, Node.Count);

    /// <summary>From its first token to its last, without the trivia before it; empty for a missing node.</summary>
    public Span Span => Node.First == Node.End
        ? Span.At(Node.First == 0 ? 0 : Tree.TokenAt(Node.First - 1).End)
        : new Span(Tree.TokenAt(Node.First).Start, Tree.TokenAt(Node.End - 1).End);

    public string Text => Tree.Source.Slice(Span);

    /// <summary>The child nodes, in order.</summary>
    public List<Syntax> Nodes {
        get {
            var list = new List<Syntax>();
            foreach (var c in ChildIds) {
                if (c < 0) {
                    list.Add(new Syntax(Tree, ~c));
                }
            }
            return list;
        }
    }

    public IEnumerable<Syntax> All(SyntaxKind kind) => Nodes.Where(n => n.Kind == kind);

    public Syntax? Child(SyntaxKind kind) {
        foreach (var c in ChildIds) {
            if (c < 0 && Tree.Nodes[~c].Kind == kind) {
                return new Syntax(Tree, ~c);
            }
        }
        return null;
    }

    /// <summary>The <paramref name="nth"/> token of a kind among the direct children.</summary>
    public Token? Token(TokenKind kind, int nth = 0) {
        foreach (var c in ChildIds) {
            if (c >= 0 && Tree.TokenAt(c).Kind == kind && !Tree.Doubled.Contains(c) && nth-- == 0) {
                return Tree.TokenAt(c);
            }
        }
        return null;
    }

    /// <summary>The first direct token: an operator's, in a unary or binary node.</summary>
    public Token? Operator {
        get {
            foreach (var c in ChildIds) {
                if (c >= 0 && !Tree.Doubled.Contains(c)) {
                    return Tree.TokenAt(c);
                }
            }
            return null;
        }
    }

    public string TextOf(Token t) => Tree.Meant.Count > 0 && Tree.Meant.TryGetValue(t.Start, out var meant) ? meant : Tree.Source.Slice(t.Span);

    /// <summary>Whether it is written with <c>export</c> before it.</summary>
    public bool Exported => Operator is { Kind: TokenKind.Name } first && TextOf(first) == "export";

    /// <summary>The name a module's item declares: the one after its word.</summary>
    public Token? Declared => Token(TokenKind.Name, (Exported ? 2 : 1) + (Positional ? 1 : 0));

    /// <summary>Whether a function takes its arguments by their places: <c>positional fn max(...)</c>.</summary>
    public bool Positional => Token(TokenKind.Name, Exported ? 1 : 0) is { } t && TextOf(t) == "positional";

    /// <summary>Whether a direct child is the word <paramref name="word"/>.</summary>
    public bool Has(string word) {
        foreach (var c in ChildIds) {
            if (c >= 0 && Tree.TokenAt(c) is { Kind: TokenKind.Name } t && TextOf(t) == word) {
                return true;
            }
        }
        return false;
    }
}
