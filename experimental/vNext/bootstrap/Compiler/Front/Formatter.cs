using System.Text;

namespace Puck.Compiler;

/// <summary>
/// Formats Puck syntax according to <c>spec/lang.md</c>, "Form".
/// </summary>
/// <remarks>
/// Adjusts whitespace and trailing commas, reflows doc comments and reindents multiline strings.
/// Breaks outer groups first (Wadler, "A prettier printer", 1998), retaining block, member and blank line breaks where possible for idempotence.
/// </remarks>
public sealed class Formatter {
    const int Width = 120;

    /// <summary>Returns the canonical formatted text for a syntax tree without syntax errors.</summary>
    public static string Format(Tree tree) => new Page(new Formatter(tree).Of(tree.Root)).Text;

    // ---- layout document IR

    abstract record Doc;
    sealed record Word(string Text) : Doc;
    sealed record BlockText(string Value) : Doc;
    /// <summary>Trailing comma emitted only when the enclosing group breaks across lines.</summary>
    sealed record LastComma : Doc;
    sealed record Run(IReadOnlyList<Doc> Parts) : Doc;
    sealed record Inner(int By, Doc Of) : Doc;
    /// <summary>Renders flat on one line if it fits, or breaks at each <see cref="Break"/> outside nested groups. Forced open when <paramref name="Open"/> is true.</summary>
    sealed record Group(Doc Of, bool Open, bool Shared = false) : Doc;
    /// <summary>Renders <paramref name="First"/> if its line fits up to its first break, or else <paramref name="Other"/>.</summary>
    sealed record Either(Doc First, Doc Other) : Doc;
    sealed record Break(string Flat) : Doc;
    sealed record Line(bool Blank) : Doc;
    /// <summary>End-of-line comment with a gap of at least two spaces and the start index of any item ending here.</summary>
    sealed record Note(string Text, int Gap, int? First) : Doc;
    /// <summary>Marks the start token index of a member, statement, or function.</summary>
    sealed record Item(int First) : Doc;
    /// <summary>Standalone comment lines preceding the next element.</summary>
    sealed record Above(IReadOnlyList<(string Text, bool Blank)> Lines, bool Blank) : Doc;

    static readonly Doc Space = new Word(" "), Comma = new Word(","), End = new Break(""), Between = new Break(" ");
    static Run Join(params IReadOnlyList<Doc> parts) => new(parts);

    // ---- tree to layout conversion

    readonly Tree tree;
    /// <summary>Count of open blocks emitted so far; enclosing blocks become open when this increases.</summary>
    int opened;
    /// <summary>Start token index keyed by the last token index of each item being built.</summary>
    readonly Dictionary<int, int> ends = [];

    Formatter(Tree tree) => this.tree = tree;

    /// <summary>A syntax child: either a single token or a non-empty child node.</summary>
    readonly record struct Part(int First, int Last, Syntax? Node);

    List<Part> Parts(Syntax s) {
        var parts = new List<Part>();
        foreach (var c in s.ChildIds) {
            if (c >= 0) {
                parts.Add(new(c, c, null));
            } else if (tree.Nodes[~c] is var n && n.First < n.End) {
                parts.Add(new(n.First, n.End - 1, new Syntax(tree, ~c)));
            }
        }
        return parts;
    }

    TokenKind Kind(int token) => tree.TokenAt(token).Kind;
    ReadOnlySpan<char> Trivia(int token) => tree.TokenAt(token) is var t ? tree.Source.Text.AsSpan(t.Start - t.Trivia, t.Trivia) : default;
    bool OnNewLine(int token) => Trivia(token).Contains('\n');
    /// <summary>Returns whether <paramref name="spaces"/> contains a blank line (at least two newlines).</summary>
    static bool Blank(ReadOnlySpan<char> spaces) => spaces.IndexOf('\n') is >= 0 and var i && spaces[(i + 1)..].Contains('\n');

    /// <summary>Returns whether any token trivia from <paramref name="first"/> + 1 through <paramref name="last"/> contains a comment.</summary>
    bool Commented(int first, int last) {
        for (var i = first + 1; i <= last; i++) {
            if (Trivia(i).Contains("//", StringComparison.Ordinal)) {
                return true;
            }
        }
        return false;
    }

    /// <summary>Returns standalone comment lines before <paramref name="token"/>, or null if none exist.</summary>
    Above? Over(int token) {
        var rest = Trivia(token);
        if (token > 0) {
            rest = rest.IndexOf('\n') is >= 0 and var end ? rest[end..] : default;
        }
        var lines = new List<(string, bool)>();
        while (rest.IndexOf("//", StringComparison.Ordinal) is >= 0 and var at) {
            var blank = Blank(rest[..at]);
            rest = rest[at..];
            var length = rest.IndexOf('\n') is >= 0 and var n ? n : rest.Length;
            lines.Add((rest[..length].TrimEnd().ToString(), blank));
            rest = rest[length..];
        }
        return lines.Count == 0 ? null : new Above(lines, Blank(rest));
    }

    /// <summary>Returns the trailing comment on <paramref name="token"/>'s line, or null if absent.</summary>
    Note? After(int token) {
        if (token + 1 >= tree.Tokens.Count) {
            return null;
        }
        var line = Trivia(token + 1);
        line = line.IndexOf('\n') is >= 0 and var end ? line[..end] : line;
        return line.IndexOf("//", StringComparison.Ordinal) is >= 0 and var at ? new Note(line[at..].TrimEnd().ToString(), Math.Max(2, at), ends.TryGetValue(token, out var first) ? first : null) : null;
    }

    /// <summary>Keeps a dropped comma’s trailing comment inline unless comments above the comma move it above the closing delimiter.</summary>
    Doc[] Dropped(int comma) => After(comma) is { } note && Over(comma) is null ? [note] : [];

    /// <summary>Collects standalone comments above a closing delimiter, including comments attached to a dropped final comma.</summary>
    Above? Over(int? comma, int close) {
        var before = comma is { } c && Over(c) is { } own ? After(c) is { } note ? own.Lines.Append((note.Text, false)) : own.Lines : [];
        var lines = before.Concat(Over(close)?.Lines ?? []).ToList();
        return lines.Count == 0 ? null : new Above(lines, false);
    }

    Doc Of(int token, bool above = true) {
        var parts = new List<Doc>();
        if (above && Over(token) is { } over) {
            parts.Add(over);
        }
        var t = tree.TokenAt(token);
        parts.Add(t.Value is { } value && tree.Source.Text.AsSpan(t.Start, t.Length).StartsWith(Lexer.Quotes, StringComparison.Ordinal)
            ? new BlockText(value) : new Word(tree.Source.Slice(t.Span)));
        if (After(token) is { } note) {
            parts.Add(note);
        }
        return parts.Count == 1 ? parts[0] : new Run(parts);
    }

    Doc Of(Part p) => p.Node is { } n ? Of(n) : Of(p.First);

    /// <summary>Returns the spacing document between adjacent parts, or null when they are joined without a space.</summary>
    Doc? Gap(SyntaxKind within, Part a, Part b) =>
        within == SyntaxKind.RangedType && Kind(a.Last) == TokenKind.Name && a.Node is null ? Space :
        a.Node is null && Kind(a.First) == TokenKind.Semicolon ? Space :  // Also before the end of `[T; ..=8]`.
        Kind(b.First) is TokenKind.Comma or TokenKind.Colon or TokenKind.Semicolon or TokenKind.Question or TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.Range or TokenKind.Inclusive
        || a.Node is null && Kind(a.First) is TokenKind.OpenParen or TokenKind.OpenBracket or TokenKind.Dot or TokenKind.Range or TokenKind.Inclusive
        || Kind(b.First) == TokenKind.Dot && b.Node is null  // Keep member access dot tight (`.shelf` is a separate node).
        || b.Node?.Kind is SyntaxKind.Arguments or SyntaxKind.Parameters
        || within is SyntaxKind.EnumValue or SyntaxKind.Lineage or SyntaxKind.Arm && Kind(b.First) == TokenKind.OpenParen
        || within == SyntaxKind.Assign && Kind(b.First) == TokenKind.Assign && a.Node is null  // Keep `+=` tight.
        || within is SyntaxKind.ReferenceType or SyntaxKind.Element or SyntaxKind.Part || within == SyntaxKind.Unary && Kind(a.First) != TokenKind.Name
        || within == SyntaxKind.NamedType ? null : Space;

    /// <summary>Concatenates <paramref name="parts"/> with spacing determined by <see cref="Gap"/>.</summary>
    Doc Words(SyntaxKind within, IReadOnlyList<Part> parts) {
        var docs = new List<Doc>();
        for (var i = 0; i < parts.Count; i++) {
            if (i > 0 && Gap(within, parts[i - 1], parts[i]) is { } gap) {
                docs.Add(gap);
            }
            docs.Add(Of(parts[i]));
        }
        return new Run(docs);
    }

    Doc Of(Syntax s) {
        var parts = Parts(s);
        switch (s.Kind) {
            case SyntaxKind.File:
                return Lines(parts);
            case SyntaxKind.Module:
                var items = parts.FindIndex(p => p.Node is { Kind: not (SyntaxKind.Raw or SyntaxKind.Takes) }) is >= 0 and var first ? first : parts.Count;
                ends[parts[items - 1].Last] = s.First;
                return items == parts.Count ? Words(s.Kind, parts) : Join(Words(s.Kind, parts[..items]), Next(parts[items].First), Lines(parts[items..]));
            case SyntaxKind.If: {
                var before = opened;
                var chain = Chain(parts);
                return new Group(chain, opened > before);
            }
            case SyntaxKind.Binary: return new Group(Operators(s), Commented(parts[0].First, parts[^1].Last));
            case SyntaxKind.Conditional: return new Group(Join(Of(parts[0]), Space, Of(parts[1]), new Inner(4, Choice(parts))), Commented(parts[0].First, parts[^1].Last));
            case SyntaxKind.Instead: return new Group(Join(Of(parts[0]), new Inner(4, Join(Between, Of(parts[1]), Space, Of(parts[2])))), Commented(parts[0].First, parts[^1].Last));
            case SyntaxKind.Arguments when parts.Count == 3 && parts[1].Node is { Nodes.Count: 1 } only && only.Token(TokenKind.Assign) is null:
                return Join(Of(parts[0]), Of(parts[1]), Of(parts[2]));  // Avoid breaks just inside parentheses around one positional argument, as in `wrap(x)`.
            // A block handed over last opens at the end of the line, as the block of a loop does.
            case SyntaxKind.Arguments when s.Nodes.Any(n => n.Nodes is [.., { Kind: SyntaxKind.Handed }]): {
                var before = opened;
                var each = Several(parts, true, false);
                if (opened == before) return each;
                each = each with { Open = true };
                var last = parts.FindLastIndex(p => p.Node is not null);
                before = opened;
                var head = Words(s.Kind, parts[..last]);
                return opened > before || parts[last].Node!.Value.Nodes[^1].Kind != SyntaxKind.Handed ? each : new Either(Join(head, last > 1 ? Space : End, Of(parts[last]), Of(parts[^1])), each);
            }
            case SyntaxKind.Arguments or SyntaxKind.Parameters: return Several(parts, true, false);
            // Keep trailing comma on a singleton list so it is not parsed as a view type in `view_from_pointer`.
            case SyntaxKind.List when parts.Count == 4 && Kind(parts[2].First) == TokenKind.Comma:
                return new Group(Join(Of(parts[0]), new Inner(2, Join(End, Of(parts[1]), Of(parts[2]))), End, Of(parts[3])), Commented(parts[0].First, parts[3].First));
            // Rows, as text or as lists, stand one below the other, and stay so where the author wrote them so: a drawn map is read by eye.
            case SyntaxKind.List when s.Nodes.Count > 1 && s.Nodes.All(n => n.Kind is SyntaxKind.Text or SyntaxKind.List):
                return Several(parts, true, false) is var rows ? rows with { Open = rows.Open || Trivia(parts[1].First).Contains('\n') } : null!;
            case SyntaxKind.List: return Several(parts, false, !s.Nodes.Any(n => n.Kind == SyntaxKind.Invoke));  // Pack broken lists unless an element is an invocation, such as a struct constructor.
            case SyntaxKind.Group: return parts.Count == 3 ? Join(Of(parts[0]), Of(parts[1]), Of(parts[2])) : Several(parts, false, false);
        }
        if (parts.FindIndex(p => p.Node is null && Kind(p.First) == TokenKind.OpenBrace) is >= 0 and var open) {
            var before = opened;
            // A struct can end with `where` clauses (such as `struct Box { ... } where N in 2..=3`).
            var after = parts.FindIndex(open, p => p.Node is { Kind: SyntaxKind.Where or SyntaxKind.Fact });
            var ends = after > open ? after : parts.Count;
            var body = Body(s.Kind, parts[open..ends]);
            Doc whole = open == 0 ? new Group(body, opened > before) : Join(Words(s.Kind, parts[..open]), Space, new Group(body, opened > before));
            return ends == parts.Count ? whole : Join(whole, Space, Words(s.Kind, parts[ends..]));
        }
        return Words(s.Kind, parts);
    }

    /// <summary>Returns a line break before <paramref name="token"/>, preserving a blank line if present.</summary>
    Line Next(int token) {
        var spaces = Trivia(token);
        spaces = spaces.IndexOf('\n') is >= 0 and var end ? spaces[end..] : default;
        return new(Blank(spaces.IndexOf("//", StringComparison.Ordinal) is >= 0 and var at ? spaces[..at] : spaces));
    }

    Doc Lines(List<Part> parts) => new Run([.. parts.SelectMany((p, i) => i == 0 ? (Doc[])[ItemOf(p)] : [Next(p.First), ItemOf(p)])]);

    Doc ItemOf(Part p) {
        ends[p.Last] = p.First;
        return Join(new Item(p.First), Of(p));
    }

    /// <summary>Formats an <c>if ... else if ... else</c> chain so its blocks open together.</summary>
    Doc Chain(List<Part> parts) => new Run([.. parts.SelectMany((p, i) => (Doc[])[.. i == 0 ? (Doc[])[] : [Space],
        p.Node is { Kind: SyntaxKind.Block } b ? Body(b.Kind, Parts(b)) : i > 0 && p.Node is { Kind: SyntaxKind.If } n ? Chain(Parts(n)) : Of(p)])]);

    /// <summary>Formats a brace-delimited body, preserving author line breaks for struct, enum, and state members.</summary>
    Run Body(SyntaxKind kind, List<Part> parts) {
        var (first, last, close) = (parts[0].First, parts[^1].Last, parts[^1]);
        var items = parts[1..^1];
        var open = items.Append(close).Any(p => OnNewLine(p.First)) || Commented(first, last);
        var before = opened;
        var docs = new List<Doc>();
        var shared = kind is SyntaxKind.Struct or SyntaxKind.Enum or SyntaxKind.State;
        var comma = kind is SyntaxKind.Budget;
        var final = items.FindLastIndex(p => p.Node is not null);
        for (var i = 0; i < items.Count; i++) {
            if (items[i].Node is null) {
                docs.AddRange(i < final ? [Of(items[i].First)] : Dropped(items[i].First));
                continue;
            }
            Doc gap = i > 0 && OnNewLine(items[i].First) ? Next(items[i].First) : Between;
            var item = Join(gap, ItemOf(items[i]));
            docs.Add(shared && i > 0 && gap is Break ? new Group(item, false, Shared: true) : item);
            if (comma && i == final) {
                docs.Add(new LastComma());
            }
        }
        if (Over(final + 1 < items.Count ? items[^1].First : null, close.First) is { } over) {
            docs.Add(Join(new Line(over.Lines[0].Blank), over));
        }
        if (open || opened > before) {
            opened++;
        }
        return Join(Of(first), new Inner(2, new Run(docs)), Between, Of(close.First, false));
    }

    /// <summary>Formats a comma-separated list inside delimiters, either one item per line or packed when <paramref name="fill"/> is true.</summary>
    Group Several(List<Part> parts, bool comma, bool fill) {
        var (docs, items) = (new List<Doc>(), parts[1..^1]);
        bool Separates(Part p) => p.Node is null && Kind(p.First) == TokenKind.Comma;
        var final = items.FindLastIndex(p => !Separates(p));
        for (var i = 0; i < items.Count; i++) {
            if (Separates(items[i])) {
                docs.AddRange(i < final ? [Of(items[i].First)] : Dropped(items[i].First));
                continue;
            }
            var item = Join(i == 0 ? End : Between, Of(items[i]));
            docs.Add(fill && i > 0 ? new Group(item, Trivia(items[i].First).Contains("//", StringComparison.Ordinal)) : item);
            if (comma && i == final && Kind(items[i].First) != TokenKind.Ellipsis) {
                docs.Add(new LastComma());
            }
        }
        var close = parts[^1].First;
        if (Over(final + 1 < items.Count ? items[^1].First : null, close) is { } over) {
            docs.Add(Join(new Line(false), over));
        }
        return new Group(docs.Count == 0 ? Join(Of(parts[0]), Of(close, false)) : Join(Of(parts[0]), new Inner(2, new Run(docs)), End, Of(close, false)), Commented(parts[0].First, close));
    }

    static int Level(Syntax s) => s.Operator is { } op ? Parser.Precedence(op.Kind, s.TextOf(op)) : 0;

    /// <summary>Formats a left-associative chain of same-precedence binary operators, keeping comparison operands together.</summary>
    Run Operators(Syntax s) {
        var (docs, level) = (new List<Doc>(), Level(s));
        var parts = Parts(s);
        while (true) {
            docs.AddRange([Of(parts[2]), Space, Of(parts[1]), level == Parser.Compares ? Space : Between]);
            if (parts[0].Node is not { Kind: SyntaxKind.Binary } left || Level(left) != level) {
                break;
            }
            parts = Parts(left);
        }
        docs.Reverse();
        return Join(Of(parts[0]), new Inner(4, new Run(docs)));
    }

    /// <summary>Formats the tail of an <c>if ... then ... else</c> expression chain from its first <c>then</c>.</summary>
    Run Choice(List<Part> parts) => Join(new Group(Join(Between, Of(parts[2]), Space, Of(parts[3])), false), Between, Of(parts[4]), Space,
        parts[5].Node is { Kind: SyntaxKind.Conditional } n && Parts(n) is var inner ? Join(Of(inner[0]), Space, Of(inner[1]), Choice(inner)) : Of(parts[5]));

    // ---- rendering

    sealed class Page {
        readonly StringBuilder made = new();
        readonly List<(int Indent, bool Flat, Doc Of)> rest = [];
        /// <summary>Pending trailing comment for the current line.</summary>
        Note? note;
        int line, column;
        // A trailing /// after a function's closing brace belongs above the function if it overflows, not above its last statement.
        readonly Dictionary<int, (int Line, int Indent)> starts = [];
        int? begins;
        bool written;

        public string Text { get; }

        public Page(Doc of) {
            rest.Add((0, false, of));
            while (rest.Count > 0) {
                var (by, flat, doc) = rest[^1];
                rest.RemoveAt(rest.Count - 1);
                switch (doc) {
                    case Word w: Write(w.Text, by); break;
                    case BlockText block:
                        Write(Lexer.Quotes, by);
                        foreach (var range in block.Value.AsSpan().Split('\n')) {
                            var part = block.Value.AsSpan(range);
                            made.Append('\n');
                            if (!part.IsEmpty) { made.Append(' ', by).Append(part); }
                            if (part.EndsWith('\r')) { made.Append('\r'); } // Preserve a literal CR before the line end.
                        }
                        made.Append('\n');
                        (line, column, written) = (made.Length, 0, false);
                        Write(Lexer.Quotes, by);
                        break;
                    case LastComma when !flat: Write(",", by); break;
                    case Run r:
                        for (var i = r.Parts.Count - 1; i >= 0; i--) { rest.Add((by, flat, r.Parts[i])); }
                        break;
                    case Inner i: rest.Add((by + i.By, flat, i.Of)); break;
                    case Group g: rest.Add((by, !g.Open && (flat || Fits(g.Of, by, g.Shared)), g.Of)); break;
                    case Either e: rest.Add((by, flat, Fits(e.First, by, false) ? e.First : e.Other)); break;
                    case Break b when flat: Write(b.Flat, by); break;
                    case Break: NewLine(); break;
                    case Line l:
                        NewLine();
                        if (l.Blank) { made.Append('\n'); line = made.Length; }
                        break;
                    case Note n when note is null: note = n; break;
                    // Emit a second trailing comment (for example after a comma moved past it) on its own line.
                    case Note n: Comments(new Above([(n.Text, false)], false), by); break;
                    case Item i: begins = i.First; break;
                    case Above a: Comments(a, by); break;
                }
            }
            NewLine();
            Text = made.ToString().TrimEnd('\n') + "\n";
        }

        void Write(string text, int by) {
            if (note is not null && text != ",") {
                NewLine();  // Nothing may follow a line comment on the same line.
            }
            if (!written && text.Trim().Length == 0) { return; }
            if (begins is { } first) {
                if (!written) { starts[first] = (line, by); }
                begins = null;
            }
            if (!written) {
                (column, written) = (by, true);
                made.Append(' ', by);
            }
            made.Append(text);
            column += text.Length;
        }

        void NewLine() {
            if (!written && note is null) { return; }
            while (made.Length > line && made[^1] == ' ') { made.Length--; column--; }
            if (note is { } n) {
                if (n.First is not { } first || !starts.TryGetValue(first, out var start) || !n.Text.StartsWith("///", StringComparison.Ordinal) || column + n.Gap + n.Text.Length <= Width) {
                    made.Append(' ', n.Gap).Append(n.Text);
                    column += n.Gap + n.Text.Length;
                } else {
                    // Move an overflowing trailing doc comment above the item, separating it from an existing doc comment.
                    var margin = new string(' ', start.Indent);
                    var own = made.ToString(0, start.Line).TrimEnd('\n').Split('\n')[^1].TrimStart().StartsWith("///", StringComparison.Ordinal) ? margin + "///\n" : "";
                    made.Insert(start.Line, own + string.Concat(Filled([n.Text], start.Indent).Select(l => margin + l + "\n")));
                }
            }
            note = null;
            made.Append('\n');
            (line, column, written) = (made.Length, 0, false);
        }

        void Comments(Above a, int by) {
            NewLine();
            for (var i = 0; i < a.Lines.Count;) {
                if (a.Lines[i].Blank && i > 0) { made.Append('\n'); }
                var end = i + 1;
                var words = a.Lines[i].Text.StartsWith("///", StringComparison.Ordinal);
                while (words && end < a.Lines.Count && !a.Lines[end].Blank && a.Lines[end].Text.StartsWith("///", StringComparison.Ordinal)) { end++; }
                foreach (var l in words ? Filled(a.Lines.Skip(i).Take(end - i).Select(l => l.Text), by) : [a.Lines[i].Text]) {
                    made.Append(' ', by).Append(l).Append('\n');
                }
                i = end;
            }
            if (a.Blank) { made.Append('\n'); }
            line = made.Length;
        }

        /// <summary>Reflows <c>///</c> doc comment lines to <see cref="Width"/>, preserving blank paragraph breaks and 4-space indented code blocks.</summary>
        static IEnumerable<string> Filled(IEnumerable<string> comment, int by) {
            var now = new StringBuilder();
            foreach (var l in comment.Select(l => l[3..])) {
                var kept = l.Length == 0 || l.StartsWith("    ", StringComparison.Ordinal);
                foreach (var word in kept ? [] : l.Split(' ', StringSplitOptions.RemoveEmptyEntries)) {
                    if (now.Length > 0 && by + now.Length + 1 + word.Length > Width) {
                        yield return now.ToString();
                        now.Clear();
                    }
                    now.Append(now.Length == 0 ? "/// " : " ").Append(word);
                }
                if (kept) {
                    if (now.Length > 0) { yield return now.ToString(); }
                    now.Clear();
                    yield return "///" + l;
                }
            }
            if (now.Length > 0) { yield return now.ToString(); }
        }

        /// <summary>Returns whether <paramref name="of"/> fits on the current line through the next break point.</summary>
        bool Fits(Doc of, int by, bool shared) {
            var (left, ended) = (Width - (written ? column : by), false);
            var next = new Stack<(bool Flat, Doc Of)>([(true, of)]);
            for (var i = rest.Count - 1; left >= 0; ) {
                if (next.Count == 0) {
                    if (i < 0) { return true; }
                    next.Push((rest[i].Flat, rest[i--].Of));
                }
                var (flat, doc) = next.Pop();
                switch (doc) {
                    case Word w when ended && w.Text != ",": return true;
                    case Word w: left -= w.Text.Length; break;
                    case BlockText: return false;
                    case Note n when shared && n.Text.StartsWith("///", StringComparison.Ordinal): return left >= n.Gap + n.Text.Length;
                    case Note: ended = true; break;  // Only a comma can still fit before the pending comment.
                    case LastComma when !flat: left--; break;
                    case Run r:
                        for (var k = r.Parts.Count - 1; k >= 0; k--) { next.Push((flat, r.Parts[k])); }
                        break;
                    case Inner n: next.Push((flat, n.Of)); break;
                    case Group g: next.Push((flat && !g.Open, g.Of)); break;
                    case Either e: next.Push((flat, e.First)); break;
                    case Break b when flat: left -= b.Flat.Length; break;
                    case Above when i == rest.Count - 1: break;  // Appears above the item rather than on this line.
                    case Break or Line or Above: return true;
                }
            }
            return false;
        }
    }
}
