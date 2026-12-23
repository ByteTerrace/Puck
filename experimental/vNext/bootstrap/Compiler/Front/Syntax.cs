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
/// The tokens and the tree of a source, read in place in the memory where the front end in Puck made them: a <c>Files.File</c> of
/// <c>src/compiler/files.puck</c>, whose <c>Grammar.Tree</c> says how the nodes lie.
/// </summary>
/// <remarks>
/// This object owns that memory. It goes back to the system with <see cref="Dispose"/>, or when nothing holds the tree any more: the session, or
/// a product that it keeps, whose symbols point at its syntax.
/// </remarks>
public sealed unsafe class Tree : IDisposable {
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct View(void* at, long length) {
        public readonly void* At = at;
        readonly long length = length;
        public long Length => length;
        public ReadOnlySpan<T> Of<T>() where T : unmanaged => new(At, checked((int)length));
    }
    /// <summary><c>Arenas.Arena</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Arena { readonly nint take, resize, of; readonly ulong secret; readonly nint by, start; readonly long used; public readonly long Ready; readonly long most, peak; }
    /// <summary><c>Files.File</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    readonly struct Kept {
        public readonly Arena Arena;
        public readonly View Text, TokenKinds, Places, Values, Pool, Kinds, Nodes, Doubled, Lost, Muddled, Meant, Mistakes, Edits, Words, Formatted;
    }
    internal readonly record struct Node(int Next, int First, int End);
    internal readonly record struct Place(int Start, int Length) { public int End => Start + Length; }
    readonly record struct Value(int Token, int Start, int Length);
    readonly record struct Range(int Start, int End);
    readonly record struct Meaning(int Start, Place Word);

    readonly Kept* file;
    /// <summary>The place in <see cref="Source"/> of each byte of its UTF-8, or null where the two count alike.</summary>
    readonly int[]? places;
    readonly long held;

    internal Tree(Source source, nint file, int[]? places) {
        this.file = (Kept*)file;
        (Source, this.places, TokenCount, NodeCount) = (source, places, this.file->Places.Of<Place>().Length, this.file->Kinds.Of<SyntaxKind>().Length);
        GC.AddMemoryPressure(held = this.file->Arena.Ready);
        foreach (var token in this.file->Doubled.Of<int>()) Doubled.Add(token);
        foreach (var span in this.file->Lost.Of<Range>()) Lost.Add(new(At(span.Start), At(span.End)));
        foreach (var span in this.file->Muddled.Of<Range>()) Muddled.Add(new(At(span.Start), At(span.End)));
        foreach (var (start, word) in this.file->Meant.Of<Meaning>()) Meant[At(start)] = Words(word);
    }

    ~Tree() => Close();
    public void Dispose() {
        Close();
        GC.SuppressFinalize(this);
    }
    void Close() {
        Front.Close((nint)file);
        GC.RemoveMemoryPressure(held);
    }

    /// <summary>The address of the <c>Files.File</c>.</summary>
    internal nint File => (nint)file;

    /// <summary><c>Said.Code</c>, by the number of each.</summary>
    static readonly string[] Codes = ["L001", "L002", "L003", "L004", "L005", "L006", "L007", "L008", "L009", "L010", "L011", "S001", "S002", "S003", "S004", "S005", "S006", "S007", "S008", "S010",
        "F001", "N001", "N002", "N003", "N004", "N010", "T009", "T021", "T035", "T048", .. Enumerable.Range(1, 17).Select(n => $"W{n:000}"), "LAY07", "BUD01", "BUD02",
        "A001", "A002", "A003", "A004", "A005", "A006", "A007", "A008", "A010", "A011", "A012", "A013",
        "D001", "D002", "D003", "E001", "E002", "E003", "E004", "E005", "E006", "E007", "E008", "E009", "E010", "E011", "E012", "E013", "E014", "E015", "E016", "E017", "E018",
        "F002", "F003", "F004", "F005", "N005", "N006", "N007", "N008", "N009", "N011", "N012", "N013", "N014", "N015",
        "R001", "R002", "R003", "R004", "R005", "R006", "R007", "R008", "R009", "R011", "R012", "R013", "R014", "R015", "R016", "R017", "R018", "R019", "R020", "R021", "S009",
        "T001", "T002", "T003", "T004", "T005", "T006", "T007", "T008", "T010", "T011", "T012", "T014", "T015", "T016", "T017", "T018", "T019", "T020",
        "T022", "T024", "T025", "T026", "T027", "T028", "T029", "T030", "T031", "T032", "T033", "T034", "T036", "T037", "T038", "T039", "T040", "T041", "T042", "T043",
        "T044", "T045", "T046", "T047", "T049", "T050", "X001", "X002", "X003", "X004", "X005", "X007", "X008", "X009", "X010"];
    /// <summary><c>Said.Mistake</c> and <c>Said.Edit</c>.</summary>
    internal readonly record struct Mistake(int Start, int End, Place Problem, Place Note, Place Help, Place Name, Place Edits, byte Code);
    internal readonly record struct Mend(int Start, int End, Place Text, byte Trust);

    string Words(Place at) => System.Text.Encoding.UTF8.GetString(file->Words.Of<byte>().Slice(at.Start, at.Length));

    /// <summary>Tells the mistakes of the source to <paramref name="diagnostics"/>, in the words that the front end has for them.</summary>
    internal void Tell(Diagnostics diagnostics) => Tell(diagnostics, file->Mistakes, file->Edits, file->Words);
    internal void Tell(Diagnostics diagnostics, View mistakes, View edits, View words) {
        string? Said(Place at) => at.Length > 0 ? System.Text.Encoding.UTF8.GetString(words.Of<byte>().Slice(at.Start, at.Length)) : null;
        foreach (var m in mistakes.Of<Mistake>()) {
            var (fix, places) = (new List<Edit>(), new List<(Span, string)>());
            foreach (var e in edits.Of<Mend>().Slice(m.Edits.Start, m.Edits.Length)) {
                var (at, text) = (new Span(At(e.Start), At(e.End)), Said(e.Text) ?? "");
                if (e.Trust > (byte)Trust.Fix) places.Add((at, text)); else fix.Add(new(at, text, (Trust)e.Trust));
            }
            var message = new Message(Said(m.Problem)!) { Note = Said(m.Note), Help = Said(m.Help), Name = Said(m.Name), Places = places };
            var span = new Span(At(m.Start), At(m.End));
            if (Codes[m.Code] is Puck.Compiler.Words.Unstarted or "T043" or "X005") diagnostics.Remark(Codes[m.Code], Source, span, message, [.. fix]);
            else diagnostics.Add(Codes[m.Code], Source, span, message, [.. fix]);
        }
    }

    /// <summary>The text of the source as it should be written, or null where it has a mistake.</summary>
    internal string? Formatted => file->Mistakes.Of<Mistake>().Length == 0 ? System.Text.Encoding.UTF8.GetString(file->Formatted.Of<byte>()) : null;

    public Source Source { get; }
    /// <summary>Spans affected by parser recovery, including individual malformed numeric tokens.</summary>
    internal readonly List<Span> Lost = [];
    /// <summary>Corrected keywords substituted for misspelled tokens, keyed by token start offset.</summary>
    internal readonly Dictionary<int, string> Meant = [];
    /// <summary>Spans of malformed code where only the first diagnostic is reported.</summary>
    internal readonly List<Span> Muddled = [];
    /// <summary>Token indices skipped by <see cref="Syntax.Token"/> and <see cref="Syntax.Operator"/> but retained in the source.</summary>
    internal readonly HashSet<int> Doubled = [];

    /// <summary>The place in <see cref="Source"/> of the byte <paramref name="offset"/> of its UTF-8.</summary>
    internal int At(int offset) => places is null ? offset : places[offset];

    public int TokenCount { get; }
    public IEnumerable<Token> Tokens => Enumerable.Range(0, TokenCount).Select(TokenAt);
    internal Token TokenAt(int i) {
        var all = file->Places.Of<Place>();
        var (start, end, before) = (At(all[i].Start), At(all[i].End), i == 0 ? 0 : At(all[i - 1].End));
        var token = new Token(file->TokenKinds.Of<TokenKind>()[i], start, end - start, start - before);
        GC.KeepAlive(this);
        return token;
    }
    internal TokenKind TokenKindAt(int i) {
        var kind = file->TokenKinds.Of<TokenKind>()[i];
        GC.KeepAlive(this);
        return kind;
    }
    /// <summary>What the string or the letter that is token <paramref name="i"/> is worth, a letter as the decimal digits of its byte, or null for any other token.</summary>
    internal string? ValueAt(int i) {
        var values = file->Values.Of<Value>();
        var (low, high) = (0, values.Length - 1);
        while (low < high) {
            var middle = (low + high) / 2;
            if (values[middle].Token < i) low = middle + 1; else high = middle;
        }
        var value = low <= high && values[low].Token == i ? System.Text.Encoding.UTF8.GetString(file->Pool.Of<byte>().Slice(values[low].Start, values[low].Length)) : null;
        GC.KeepAlive(this);
        return value;
    }

    public Syntax Root => new(this, 0);
    public int NodeCount { get; }
    internal Node NodeAt(int id) {
        var node = file->Nodes.Of<Node>()[id];
        GC.KeepAlive(this);
        return node;
    }
    internal SyntaxKind KindOf(int id) {
        var kind = file->Kinds.Of<SyntaxKind>()[id];
        GC.KeepAlive(this);
        return kind;
    }
    /// <summary>Returns whether one of the nodes from <paramref name="id"/> to before <paramref name="next"/> is of <paramref name="kind"/>.</summary>
    internal bool Holds(int id, int next, SyntaxKind kind) {
        var holds = file->Kinds.Of<SyntaxKind>()[id..next].Contains(kind);
        GC.KeepAlive(this);
        return holds;
    }

    /// <summary>Reconstructs the original source text by walking the tree.</summary>
    public string ToText() {
        var sb = new System.Text.StringBuilder();
        void Walk(int id) {
            var (node, at) = (NodeAt(id), NodeAt(id).First);
            void Own(int end) {
                for (; at < end; at++) sb.Append(Source.Text, TokenAt(at).Start - TokenAt(at).Trivia, TokenAt(at).Trivia + TokenAt(at).Length);
            }
            for (var part = id + 1; part < node.Next; part = NodeAt(part).Next) {
                Own(NodeAt(part).First);
                Walk(part);
                at = NodeAt(part).End;
            }
            Own(node.End);
        }
        Walk(0);
        return sb.ToString();
    }
}

/// <summary>Lightweight handle to a node inside a <see cref="Compiler.Tree"/>.</summary>
public readonly record struct Syntax(Tree Tree, int Id) {
    Dictionary<int, int>? Replacements { get; init; }
    /// <summary>For a call <c>x.f(...)</c>, whether <c>x</c> is its first argument. No part of it is told.</summary>
    internal bool Leads { get; init; }
    Syntax At(int id) => this with { Id = Replacements?.GetValueOrDefault(id, id) ?? id, Leads = false };

    /// <summary>Replaces calls from the inside out. Each block has its own scope, so its statements are separate inputs.</summary>
    internal Syntax RewriteCalls(Func<Syntax, Syntax> rewrite) {
        var view = this with { Replacements = null };
        void Visit(int id) {
            var s = view.At(id);
            if (s.Kind == SyntaxKind.Block) return;
            for (int part = s.Id + 1, next = s.Next; part < next; part = s.Tree.NodeAt(part).Next) Visit(part);
            if (s.Kind != SyntaxKind.Invoke) return;
            var value = rewrite(view.At(id));
            if (value.Id == id) return;
            if (view.Replacements is null) view = view with { Replacements = [] };
            view.Replacements[id] = value.Id;
        }
        Visit(Id);
        return view.At(Id);
    }
    public SyntaxKind Kind => Tree.KindOf(Id);
    /// <summary>First token index and exclusive end token index.</summary>
    internal int First => Tree.NodeAt(Id).First;
    internal int End => Tree.NodeAt(Id).End;
    /// <summary>The number of the node after this one and all that lie in it.</summary>
    int Next => Tree.NodeAt(Id).Next;

    /// <summary>Span from the first token to the last, excluding leading trivia; empty for missing nodes.</summary>
    public Span Span => Tree.NodeAt(Id) is var (_, first, end) && first == end
        ? Span.At(first == 0 ? 0 : Tree.TokenAt(first - 1).End)
        : new Span(Tree.TokenAt(first).Start, Tree.TokenAt(end - 1).End);

    public string Text => Tree.Source.Slice(Span);
    internal string? Letter => Kind == SyntaxKind.Number ? Tree.ValueAt(First) : null;
    internal bool TakesSuffix => Kind == SyntaxKind.Number && Letter is null;

    /// <summary>
    /// Gets direct child nodes in source order. An assignment such as <c>x += e</c>, which has the whole sum as its first part, gives <c>x</c> and then
    /// that sum, as <c>x = x + e</c> does, and <c>wrap(x += e)</c> gives <c>x</c> and then the call, as <c>x = wrap(x + e)</c> does.
    /// </summary>
    public List<Syntax> Nodes {
        get {
            var (sum, next, count) = (Sum, Next, 1);
            // Counted first: a table has thousands of parts, and a list that grows copies them again and again.
            for (var part = Id + 1; part < next; part = Tree.NodeAt(part).Next) count++;
            var list = new List<Syntax>(count);
            if (sum is { } whole) list.Add(At(whole.Id + 1));
            for (var part = Id + 1; part < next; part = Tree.NodeAt(part).Next) list.Add(At(part));
            return list;
        }
    }

    /// <summary>Returns whether this node or one below it is of <paramref name="kind"/>.</summary>
    public bool Holds(SyntaxKind kind) => Replacements is null ? Tree.Holds(Id, Next, kind) : Kind == kind || Nodes.Exists(n => n.Holds(kind));

    public IEnumerable<Syntax> All(SyntaxKind kind) => Nodes.Where(n => n.Kind == kind);

    public Syntax? Child(SyntaxKind kind) {
        for (int part = Id + 1, next = Next; part < next; part = Tree.NodeAt(part).Next) {
            if (At(part) is var child && child.Kind == kind) return child;
        }
        return null;
    }

    /// <summary>The tokens that lie in this node and in none of its parts, by number.</summary>
    struct Own(Syntax of) {
        readonly int next = of.Next, end = of.End;
        int part = of.Id + 1, at = of.First - 1;
        public readonly int Token => at;
        public bool Move() {
            at++;
            while (part < next && of.Tree.NodeAt(part) is var inner && inner.First <= at) (at, part) = (inner.End, inner.Next);
            return at < end;
        }
    }

    /// <summary>Returns the <paramref name="nth"/> direct token child of <paramref name="kind"/>, skipping duplicates.</summary>
    public Token? Token(TokenKind kind, int nth = 0) => Numbered(kind, nth) is { } i ? Tree.TokenAt(i) : null;
    /// <summary>Returns the text of the <paramref name="nth"/> name token directly owned by this node, or null.</summary>
    public string? Name(int nth = 0) => Token(TokenKind.Name, nth) is { } t ? TextOf(t) : null;
    int? Numbered(TokenKind kind, int nth) {
        for (var own = new Own(this); own.Move();) {
            if (Tree.TokenKindAt(own.Token) == kind && !Tree.Doubled.Contains(own.Token) && nth-- == 0) return own.Token;
        }
        return null;
    }

    /// <summary>What the <paramref name="nth"/> string among the direct token children says, or null without one.</summary>
    internal string? Quoted(int nth = 0) => Numbered(TokenKind.String, nth) is { } i ? Tree.ValueAt(i) : null;

    /// <summary>Gets the first non-duplicate direct token child, such as an operator in a unary or binary node.</summary>
    public Token? Operator {
        get {
            for (var own = new Own(this); own.Move();) {
                if (!Tree.Doubled.Contains(own.Token)) return Tree.TokenAt(own.Token);
            }
            return null;
        }
    }

    /// <summary>For a compound assignment such as <c>x += e</c> or <c>wrap(x += e)</c>, gets the binary expression <c>x + e</c>, whose sign has the <c>=</c> after it.</summary>
    internal Syntax? Sum {
        get {
            if (Kind != SyntaxKind.Assign) return null;
            // The sum in `wrap(x += e)` comes after the call, its name, its arguments and the one argument.
            var sum = Tree.KindOf(Id + 1) == SyntaxKind.Invoke ? Id + 5 : Id + 1;
            return sum + 1 < Next && Tree.KindOf(sum) == SyntaxKind.Binary && Tree.NodeAt(sum + 1).End + 1 is var sign && sign < Tree.NodeAt(sum).End && Tree.TokenKindAt(sign) == TokenKind.Assign ? At(sum) : null;
        }
    }
    /// <summary>For a compound assignment, gets the value that it assigns: its <see cref="Sum"/>, or the call that cuts it.</summary>
    public Syntax? Compound => Sum is null ? null : At(Id + 1);

    public string TextOf(Token t) => Tree.Meant.Count > 0 && Tree.Meant.TryGetValue(t.Start, out var meant) ? meant : Tree.Source.Slice(t.Span);

    /// <summary>Gets whether this declaration begins with <c>export</c>.</summary>
    public bool Exported => Operator is { Kind: TokenKind.Name } first && TextOf(first) == "export";

    /// <summary>Gets the name token declared by this module item.</summary>
    public Token? Declared => Token(TokenKind.Name, (Exported ? 2 : 1) + (Positional ? 1 : 0));

    /// <summary>Gets whether this function or struct is declared <c>positional</c>.</summary>
    public bool Positional => Token(TokenKind.Name, Exported ? 1 : 0) is { } t && TextOf(t) == "positional";

    /// <summary>Gets the name of this module item as <see cref="Reference.Owner"/> records it.</summary>
    internal string Titled => Kind switch {
        SyntaxKind.Begin => "begin", SyntaxKind.Tick => "tick", SyntaxKind.Migrate => "migrate", SyntaxKind.Entry => "entry", SyntaxKind.State => "state",
        _ => Declared is { } d ? TextOf(d) : "",
    };

    /// <summary>For a script of a struct, returns its owner parameter name, target struct name, and optional population id parameter.</summary>
    internal (string Name, string Of, Syntax? Id)? ScriptOwner() {
        var all = Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter).Take(2).ToList() ?? [];
        Syntax? id = all is [{ Nodes: [.., { Kind: SyntaxKind.NamedType } named] } first, _] && named.Token(TokenKind.Dot) is not null && first.Token(TokenKind.Name) is not null ? first : null;
        return all.Skip(id is null ? 0 : 1).FirstOrDefault() is { Tree: not null } p && p.Token(TokenKind.Name) is { } n && p.Nodes is [.., { Kind: SyntaxKind.ReferenceType, Nodes: [var to] }] ? (p.TextOf(n), to.Text, id) : null;
    }

    /// <summary>Returns whether a direct name token spells <paramref name="word"/> after keyword correction.</summary>
    public bool Has(string word) {
        for (var own = new Own(this); own.Move();) {
            if (Tree.TokenKindAt(own.Token) == TokenKind.Name && TextOf(Tree.TokenAt(own.Token)) == word) return true;
        }
        return false;
    }
}
