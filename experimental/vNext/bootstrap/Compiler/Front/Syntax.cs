using System.Runtime.InteropServices;

namespace Puck.Compiler;

public enum SyntaxKind : byte {
    File, Module, Raw, Takes, Import, Input, State, Field, Lineage, Retired, Constant, Struct, Member, Enum, EnumValue, Dotted, Begin, Tick, Migrate, Script,
    Function, Parameters, Parameter, Foreign, ForeignFunction, Cell, Entry, Random,
    Pass, Vertex, Fragment, Draw, Kernel,
    World, Rate, Seat, Port, Export, Instance, Budget, BudgetItem, Node, Platform, Limit, NodeEntry,
    Interface, InterfaceFunction, Where, Fact, Depth, Bound,
    Example, Block, Let, Var, Bindings, Assign, If, For, While, Match, Arm, Otherwise, Return, Break, Continue, Discard, Wait, Call, Value,
    Name, Number, Text, Unary, Binary, Conditional, Instead, Invoke, Arguments, Argument, Select, Element, Part, Group, List, Handed,
    NamedType, RangedType, ArrayType, ViewType, ReferenceType, MaybeType, BehaviourType,
    Missing, Error, Until,
}

/// <summary>
/// Lossless syntax tree stored as flat arrays: tokens, nodes, and one child list.
/// </summary>
/// <remarks>
/// A non-negative child entry is a token index; a negative entry is <c>~nodeIndex</c>. Every token belongs to exactly
/// one node, so concatenating tokens with their leading trivia reconstructs the source file.
/// </remarks>
public sealed class Tree(Source source, Token[] tokens) {
    internal record struct Node(SyntaxKind Kind, int Children, int Count, int First, int End);
    internal readonly List<Node> Nodes = [];
    internal readonly List<int> Children = [];

    public Source Source { get; } = source;
    /// <summary>Spans affected by parser recovery, including individual malformed numeric tokens.</summary>
    internal readonly List<Span> Lost = [];
    /// <summary>Corrected keywords substituted for misspelled tokens, keyed by token start offset.</summary>
    internal readonly Dictionary<int, string> Meant = [];
    /// <summary>Spans of malformed code where only the first diagnostic is reported.</summary>
    internal readonly List<Span> Muddled = [];
    /// <summary>Token indices skipped by <see cref="Syntax.Token"/> and <see cref="Syntax.Operator"/> but retained in the source.</summary>
    internal readonly HashSet<int> Doubled = [];
    /// <summary>Synthesized binary expression (<c>x + e</c>) for each compound assignment (<c>x += e</c>), keyed by assignment node ID.</summary>
    internal readonly Dictionary<int, int> Compounds = [];
    public IReadOnlyList<Token> Tokens => tokens;
    internal Token TokenAt(int i) => tokens[i];
    public Syntax Root => new(this, Nodes.Count - 1);
    public int NodeCount => Nodes.Count;

    /// <summary>Reconstructs the original source text by walking the tree.</summary>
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

/// <summary>Lightweight handle to a node inside a <see cref="Compiler.Tree"/>.</summary>
public readonly record struct Syntax(Tree Tree, int Id) {
    Tree.Node Node => Tree.Nodes[Id];
    Dictionary<int, int>? Replacements { get; init; }
    Syntax At(int id) => this with { Id = Replacements?.GetValueOrDefault(id, id) ?? id };

    /// <summary>Replaces calls from the inside out. Each block has its own scope, so its statements are separate inputs.</summary>
    internal Syntax RewriteCalls(Func<Syntax, Syntax> rewrite) {
        var view = this with { Replacements = null };
        void Visit(int id) {
            var s = view.At(id);
            if (s.Kind == SyntaxKind.Block) return;
            foreach (var child in s.ChildIds) {
                if (child < 0) Visit(~child);
            }
            if (s.Kind != SyntaxKind.Invoke) return;
            var value = rewrite(view.At(id));
            if (value.Id == id) return;
            if (view.Replacements is null) view = view with { Replacements = [] };
            view.Replacements[id] = value.Id;
        }
        Visit(Id);
        return view.At(Id);
    }
    public SyntaxKind Kind => Node.Kind;
    /// <summary>First token index and exclusive end token index.</summary>
    internal int First => Node.First;
    internal int End => Node.End;
    internal ReadOnlySpan<int> ChildIds => CollectionsMarshal.AsSpan(Tree.Children).Slice(Node.Children, Node.Count);

    /// <summary>Span from the first token to the last, excluding leading trivia; empty for missing nodes.</summary>
    public Span Span => Node.First == Node.End
        ? Span.At(Node.First == 0 ? 0 : Tree.TokenAt(Node.First - 1).End)
        : new Span(Tree.TokenAt(Node.First).Start, Tree.TokenAt(Node.End - 1).End);

    public string Text => Tree.Source.Slice(Span);
    internal string? Letter => Kind == SyntaxKind.Number ? Tree.TokenAt(First).Value : null;
    internal bool TakesSuffix => Kind == SyntaxKind.Number && Letter is null;

    /// <summary>Gets direct child nodes in source order, replacing the right-hand side of a compound assignment (<c>x += e</c>) with its synthesized binary node (<c>x + e</c>).</summary>
    public List<Syntax> Nodes {
        get {
            var list = new List<Syntax>();
            foreach (var c in ChildIds) {
                if (c < 0) {
                    list.Add(At(~c));
                }
            }
            if (Compound is { } value) {
                list[1] = value;
            }
            return list;
        }
    }

    /// <summary>Returns whether this node or one below it is of <paramref name="kind"/>.</summary>
    public bool Holds(SyntaxKind kind) => Kind == kind || Nodes.Exists(n => n.Holds(kind));

    public IEnumerable<Syntax> All(SyntaxKind kind) => Nodes.Where(n => n.Kind == kind);

    public Syntax? Child(SyntaxKind kind) {
        foreach (var c in ChildIds) {
            if (c < 0 && At(~c) is var child && child.Kind == kind) {
                return child;
            }
        }
        return null;
    }

    /// <summary>Returns the <paramref name="nth"/> direct token child of <paramref name="kind"/>, skipping duplicates.</summary>
    public Token? Token(TokenKind kind, int nth = 0) {
        foreach (var c in ChildIds) {
            if (c >= 0 && Tree.TokenAt(c).Kind == kind && !Tree.Doubled.Contains(c) && nth-- == 0) {
                return Tree.TokenAt(c);
            }
        }
        return null;
    }

    /// <summary>Gets the first non-duplicate direct token child, such as an operator in a unary or binary node.</summary>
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

    /// <summary>For a compound assignment such as <c>x += e</c>, gets the binary expression <c>x + e</c> that it assigns.</summary>
    public Syntax? Compound => Tree.Compounds.TryGetValue(Id, out var value) ? At(value) : null;

    public string TextOf(Token t) => Tree.Meant.Count > 0 && Tree.Meant.TryGetValue(t.Start, out var meant) ? meant : Tree.Source.Slice(t.Span);

    /// <summary>Gets whether this declaration begins with <c>export</c>.</summary>
    public bool Exported => Operator is { Kind: TokenKind.Name } first && TextOf(first) == "export";

    /// <summary>Gets the name token declared by this module item.</summary>
    public Token? Declared => Token(TokenKind.Name, (Exported ? 2 : 1) + (Positional ? 1 : 0));

    /// <summary>Gets whether this function is declared <c>positional</c>.</summary>
    public bool Positional => Token(TokenKind.Name, Exported ? 1 : 0) is { } t && TextOf(t) == "positional";

    /// <summary>Returns whether a direct name token spells <paramref name="word"/> after keyword correction.</summary>
    public bool Has(string word) {
        foreach (var c in ChildIds) {
            if (c >= 0 && Tree.TokenAt(c) is { Kind: TokenKind.Name } t && TextOf(t) == word) {
                return true;
            }
        }
        return false;
    }
}
