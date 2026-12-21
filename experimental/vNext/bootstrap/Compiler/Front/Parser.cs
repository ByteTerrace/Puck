namespace Puck.Compiler;

/// <summary>
/// Recursive-descent parser for Puck (<c>spec/lang.md</c>) using precedence climbing for expressions (Clarke 1986).
/// </summary>
/// <remarks>
/// Recovers by inserting or deleting one token or skipping to the next item. Recovery loops must consume a token or exit.
/// </remarks>
public sealed class Parser {
    /// <summary>Keywords forbidden as declaration names because expressions or statements begin or continue with them.</summary>
    public static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) {
        "let", "var", "if", "then", "else", "for", "in", "while", "bound", "unbounded", "return", "break", "continue",
        "true", "false", "null", "not", "and", "or", "old", "match",
    };

    internal static readonly string[] Items = ["import", "input", "state", "random", "const", "struct", "enum", "flags", "begin", "tick", "migrate", "script", "fn", "positional", "export", "foreign", "cell", "entry", "pass", "example", "property", "workload"];
    /// <summary>Keywords that authors commonly write instead of <c>workload</c>.</summary>
    static readonly string[] Usuals = ["bench", "benchmark", "usual", "typical", "profile"];
    static readonly string[] Tops = ["module", "interface", "world", "node"];
    static readonly string[] WorldItems = ["rate", "seat", "port", "export", "budget"];
    static readonly string[] NodeItems = ["os", "rate", "worlds", "retiring", "entry", "budget"];
    const int MaxDepth = 200;

    readonly Source source;
    readonly Diagnostics diagnostics;
    readonly Token[] tokens;
    readonly Tree tree;
    readonly List<int> pending = [];
    int at;
    int depth;
    /// <summary>Start token index of the item or statement currently being parsed.</summary>
    int unit;
    /// <summary>Start offset of the region affected by the current syntax error while <see cref="Lost"/> is true.</summary>
    int lostFrom;
    /// <summary>Gets whether the parser is recovering from a syntax error and suppressing follow-on errors until resynchronized.</summary>
    bool Lost => lostFrom >= 0;
    /// <summary>Expected indentation column for statements in the current block.</summary>
    int column;
    /// <summary>Opening minus closing braces for the item, adjusted during recovery. Positive values enable indentation checks.</summary>
    int skew;

    Parser(Source source, Diagnostics diagnostics) {
        this.source = source;
        this.diagnostics = diagnostics;
        tokens = Lexer.Scan(source, diagnostics);
        foreach (var d in diagnostics.All) {
            if (d.Source == source && d.Code is "L001" or "L002" or "L003") wrong.Add(d.Span.Start);
        }
        tree = new Tree(source, tokens);
        lostFrom = -1;
    }

    public static Tree Parse(Source source, Diagnostics diagnostics) {
        var p = new Parser(source, diagnostics);
        p.File();
        p.Clear();
        p.Regain(true);
        return p.tree;
    }

    // ---- error recovery

    int Column(int token) => tokens[token].Start - (source.Text.LastIndexOf('\n', Math.Max(0, tokens[token].Start - 1), Math.Max(0, tokens[token].Start)) + 1);

    /// <summary>Tries to resume at a name starting a line at the expected indentation.</summary>
    void Resume(int column) {
        Clear();
        (unit, this.column) = (at, column);
        if (Lost && (hushed == 0 || lostUnit != item) && Kind == TokenKind.Name) {
            Regain(BeginsLine(at) && Column(at) == column);
        }
    }
    /// <summary>Start token of the open item, start token of the failing unit, and suppressed error count since losing sync.</summary>
    int item, lostUnit, hushed;

    void Regain(bool sure) {
        if (Lost && sure) {
            tree.Lost.Add(new Span(lostFrom, Math.Max(AfterPrevious, lostFrom)));
            lostFrom = -1;
        }
    }

    void Item() {
        Clear();
        unit = item = at;
        if (Lost) {
            Regain(!BeginsLine(at) || Column(at) == 0);
        }
        (column, skew) = (0, 0);
        for (var i = at; i < tokens.Length && (i == at || !BeginsItem(i)); i++) {
            skew += tokens[i].Kind == TokenKind.OpenBrace ? 1 : tokens[i].Kind == TokenKind.CloseBrace ? -1 : 0;
        }
    }

    /// <summary>Returns whether a top-level declaration or module item starts at column 0 at token <paramref name="i"/>.</summary>
    bool BeginsItem(int i) => tokens[i].Kind == TokenKind.Name && BeginsLine(i) && Column(i) == 0 && source.Slice(tokens[i].Span) is var word && i + 1 < tokens.Length
        && (Items.Contains(word) || Tops.Contains(word) || word == "raw") && (tokens[i + 1].Kind is TokenKind.Name or TokenKind.OpenBrace || word is "property" or "entry" && tokens[i + 1].Kind == TokenKind.OpenParen);

    /// <summary>Gets whether indentation indicates the open block ended without a closing brace.</summary>
    bool Outdented => skew > 0 && BeginsLine(at) && (Kind == TokenKind.CloseBrace ? Column(at) < column - 2 : Column(at) < column);

    // ---- tokens and nodes

    TokenKind Kind => tokens[at].Kind;
    TokenKind KindAt(int ahead) => at + ahead < tokens.Length ? tokens[at + ahead].Kind : TokenKind.End;
    string Word => tokens[at].Kind != TokenKind.Name ? "" : tree.Meant.Count > 0 && tree.Meant.TryGetValue(tokens[at].Start, out var meant) ? meant : source.Slice(tokens[at].Span);
    bool Is(string word) => Word == word;
    /// <summary>Gets whether <c>raw module</c> begins here.</summary>
    bool StartsRaw => Is("raw") && KindAt(1) == TokenKind.Name && source.Slice(tokens[at + 1].Span) == "module";
    bool StartsTop => StartsRaw || Tops.Contains(Word);

    int Mark() => pending.Count;

    /// <summary>Start offsets of tokens flagged by the lexer with <c>L001</c>–<c>L003</c>.</summary>
    readonly HashSet<int> wrong = [];

    /// <summary>Returns the start token of the statement or line potentially tainted by a syntax error.</summary>
    int Questioned() {
        // Walk back over more deeply indented lines, stopping at the current item's start or an inline block opener.
        var first = unit;
        while (first > item && !(BeginsLine(first) && Column(first) <= column) && (BeginsLine(unit) || tokens[first - 1].Kind != TokenKind.OpenBrace)) {
            first--;
        }
        return first;
    }

    /// <summary>Checks for a lexer error from token <paramref name="first"/> through the end of the current line.</summary>
    bool Wrong(int first) {
        if (wrong.Count == 0) {
            return false;
        }
        for (var i = first; i < tokens.Length && (i <= at || !BeginsLine(i)); i++) {
            if (wrong.Contains(tokens[i].Start)) {
                return true;
            }
        }
        return false;
    }

    void Lose(int first) => (lostUnit, hushed, lostFrom) = (unit, 0, tokens[first].Start);

    bool Again(int i) => i > 0 && i < tokens.Length && tokens[i].Kind == tokens[i - 1].Kind && !BeginsLine(i) && source.Slice(tokens[i].Span) == source.Slice(tokens[i - 1].Span);

    /// <summary>Consumes a duplicate token and ignores it semantically. Duplicate closing delimiters may mean an opener is missing.</summary>
    void Drop(bool sure = false) {
        Action<string, Span, Message, Edit[]> tell = !sure && Kind is TokenKind.CloseParen or TokenKind.CloseBracket ? Report : Tell;
        tell("S002", tokens[at].Span, $"Duplicate token {(Kind == TokenKind.End ? "at end of file" : $"`{source.Slice(tokens[at].Span)}`")}", [new Edit(tokens[at].Span, "")]);
        tree.Doubled.Add(at);
        Take();
    }

    /// <summary>Skips the first of two identical names on a line if reserved or followed by likely declaration or statement syntax.</summary>
    void Once() {
        if (Kind == TokenKind.Name && Again(at + 1) && Reserved.Contains(Word)) {
            Drop();
            unit = at;
        } else if (Kind == TokenKind.Name && Again(at + 1) && KindAt(2) != TokenKind.End && !BeginsLine(at + 2) && KindAt(2) is TokenKind.Name or TokenKind.OpenBrace or TokenKind.OpenParen or TokenKind.Number) {
            Drop();
            unit = at;
        }
    }

    /// <summary>Corrects a misspelled keyword from <paramref name="words"/> once and substitutes it via <see cref="Tree.Meant"/>.</summary>
    bool Slip(string expected, params string[] words) {
        if (Kind != TokenKind.Name || Nearest.To(Word, words) is not { } near) {
            return false;
        }
        if (near != Word) {
            Tell("S004", tokens[at].Span, new($"Expected {expected}, found `{source.Slice(tokens[at].Span)}`") { Help = $"Did you mean `{near}`?" }, new Edit(tokens[at].Span, near));
            tree.Meant[tokens[at].Start] = near;
        }
        return true;
    }

    void Take() {
        // Lexer failures invalidate nearby syntax recovery.
        if (wrong.Count > 0 && !Lost && (Kind is TokenKind.Unknown or TokenKind.String || tokens[at].Value == "") && wrong.Contains(tokens[at].Start)) {
            Lose(Questioned());
        }
        if (Kind == TokenKind.Number && (tokens[at].Value == "" || wrong.Contains(tokens[at].Start))) {
            tree.Lost.Add(tokens[at].Span);
        }
        if (Kind != TokenKind.End) {
            pending.Add(at++);
        }
    }

    /// <summary>Groups all pending children since <paramref name="mark"/> into a node of <paramref name="kind"/>.</summary>
    void Close(int mark, SyntaxKind kind) {
        var first = -1;
        var end = -1;
        for (var i = mark; i < pending.Count; i++) {
            var (f, e) = pending[i] >= 0 ? (pending[i], pending[i] + 1) : (tree.Nodes[~pending[i]].First, tree.Nodes[~pending[i]].End);
            if (f != e) {
                first = first < 0 ? f : first;
                end = e;
            }
        }
        var start = tree.Children.Count;
        for (var i = mark; i < pending.Count; i++) {
            tree.Children.Add(pending[i]);
        }
        tree.Nodes.Add(first < 0 ? new Tree.Node(kind, start, pending.Count - mark, at, at) : new Tree.Node(kind, start, pending.Count - mark, first, end));
        pending.RemoveRange(mark, pending.Count - mark);
        pending.Add(~(tree.Nodes.Count - 1));
    }

    int AfterPrevious => at == 0 ? 0 : tokens[at - 1].End;

    /// <summary>Rejects a type annotation on a world seat, port, or export whose type is inferred from bound inputs.</summary>
    void Untyped(string what) {
        if (Kind != TokenKind.Colon) {
            return;
        }
        var from = tokens[at].Start;
        Take();
        Type();
        var said = new Span(from, tokens[at - 1].End);
        Tell("S002", said, new($"{char.ToUpper(what[0])}{what[1..]} cannot have a type annotation") { Note = "Its type is inferred from the bound input.", Help = "Remove the type annotation." }, new Edit(said, ""));
    }

    /// <summary>Reports a recoverable syntax error without entering lost-sync mode.</summary>
    void Tell(string code, Span span, Message problem, params Edit[] fix) {
        if (!Lost) {
            diagnostics.Add(code, source, span, problem, fix);
        }
    }

    /// <summary>Reports a syntax error and suppresses subsequent errors until resynchronization.</summary>
    void Report(string code, Span span, Message problem, params Edit[] fix) {
        if (Lost) {
            hushed++;
            return;
        }
        var first = Questioned();
        if (!Wrong(first)) {
            diagnostics.Add(code, source, span, problem, fix);
        }
        Lose(first);
    }

    string Found => Kind == TokenKind.End ? "the end of the file" : $"'{source.Slice(tokens[at].Span)}'";

    /// <summary>Reports a missing expected token with an insertion edit.</summary>
    void Missing(string expected, string insert) {
        var tight = insert is ")" or "]" or "," or ":" or ">" or ".";
        var place = AfterPrevious;
        // Cannot determine which operand a missing `)` should follow.
        var open = insert == ")" ? at - 1 : -1;
        for (var level = 0; open >= 0 && (level > 0 || tokens[open].Kind is not (TokenKind.OpenParen or TokenKind.OpenBracket or TokenKind.OpenBrace)); open--) {
            level += tokens[open].Kind is TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.CloseBrace ? 1 : tokens[open].Kind is TokenKind.OpenParen or TokenKind.OpenBracket or TokenKind.OpenBrace ? -1 : 0;
        }
        var unsure = open >= 0 && Enumerable.Range(open, at - open).Any(i => Precedence(tokens[i].Kind, source.Slice(tokens[i].Span)) > 0);
        Report("S001", Kind == TokenKind.End ? Span.At(place) : tokens[at].Span, $"Expected {(expected.StartsWith('\'') && expected.EndsWith('\'') ? $"`{expected[1..^1]}`" : expected)}, found {(Kind == TokenKind.End ? "end of file" : $"`{source.Slice(tokens[at].Span)}`")}",
            new Edit(Span.At(place), tight ? insert : " " + insert, Trust: unsure || !(tight || insert is "(" or "[" or "{" or "}" or "=" or "->" or ";") ? Trust.Suggestion : Trust.Fix));
    }

    bool Expect(TokenKind kind, string text) {
        if (Kind == kind) {
            // Numbers read directly by Expect (rates, node limits and budgets) forbid type suffixes.
            if (kind == TokenKind.Number && tokens[at].Value is null && source.Slice(tokens[at].Span) is var number && Lexer.DigitsOf(number) is var digits && digits < number.Length) {
                var behind = new Span(tokens[at].Span.Start + digits, tokens[at].Span.End);
                Tell("L002", behind, new($"Type suffix `{number[digits..]}` is not allowed on this integer") { Help = "Remove the type suffix." }, new Edit(behind, ""));
            }
            Take();
            if (kind == TokenKind.OpenBrace && Kind == kind && Again(at)) {
                Drop();
                skew--;
            }
            return true;
        }
        // Delete a single stray token immediately before the expected one.
        if (KindAt(1) == kind && Again(at) && Kind is not (TokenKind.Name or TokenKind.Number)) {
            Drop();
            Take();
            return true;
        }
        if (KindAt(1) == kind && Kind is not (TokenKind.End or TokenKind.CloseBrace or TokenKind.Name or TokenKind.Number)) {
            Report("S002", tokens[at].Span, $"Unexpected token {(Kind == TokenKind.End ? "at end of file" : $"`{source.Slice(tokens[at].Span)}`")} before `{text}`", new Edit(tokens[at].Span, ""));
            var m = Mark();
            Take();
            Close(m, SyntaxKind.Error);
            Take();
            return true;
        }
        Missing($"'{text}'", text);
        return false;
    }

    bool Accept(TokenKind kind) {
        if (Kind != kind) {
            return false;
        }
        Take();
        return true;
    }

    void Keyword(string word) {
        if (Is(word)) {
            Take();
        } else {
            Missing($"'{word}'", word);
        }
    }

    /// <summary>Reads a declared identifier token, dropping an immediate duplicate.</summary>
    void DeclaredName(string what, string example) {
        OneName(what, example);
        if (Kind == TokenKind.Name && Again(at)) {
            Drop();
        }
    }

    void OneName(string what, string example) {
        if (Again(at) && KindAt(1) == TokenKind.Name && !BeginsLine(at + 1)) {
            Drop();
        }
        if (Kind != TokenKind.Name) {
            Missing($"a name for {what}", example);
            return;
        }
        if (Reserved.Contains(Word)) {
            Report("S003", tokens[at].Span, $"Keyword `{Word}` cannot name {what}", new Edit(tokens[at].Span, Word + "_"));
        }
        Take();
    }

    /// <summary>Parses <c>: type</c>. When a value follows instead, reports the missing type once and suggests one from the literal.</summary>
    void Typed(string what) {
        var colon = Kind == TokenKind.Colon ? 1 : 0;
        if (KindAt(colon) != TokenKind.Assign || at == 0) {
            Expect(TokenKind.Colon, ":");
            Type();
            return;
        }
        var name = source.Slice(tokens[at - 1].Span);
        if (colon > 0) {
            Take();
        }
        var minus = KindAt(1) == TokenKind.Minus;
        var value = at + (minus ? 2 : 1) is var i && i < tokens.Length ? tokens[i].Value ?? source.Slice(tokens[i].Span) : "";
        var type = KindAt(minus ? 2 : 1) == TokenKind.Number ? (value.Contains('.') ? "fixed64" : minus ? "i32" : "u32") : value is "true" or "false" ? "bool" : null;
        Tell("S001", tokens[at].Span, new($"Expected a type for {what} `{name}`, found `=`") {
            Help = $"Write the type between the name and the value, as in `{name}: {type ?? "type"} = ...`.",
        }, new Edit(Span.At(AfterPrevious), (colon > 0 ? " " : ": ") + (type ?? "fixed64"), type is null ? Trust.Placeholder : Trust.Suggestion));
        Close(Mark(), SyntaxKind.Missing);
    }

    // ---- files, modules and worlds

    void File() {
        while (Kind != TokenKind.End) {
            Resume(0);
            if (!StartsTop && !Items.Contains(Word) && KindAt(1) == TokenKind.Name && !BeginsLine(at + 1)) {
                Slip("`module`, `interface`, `world`, or `node`", [.. Tops, .. source.Slice(tokens[at + 1].Span) == "module" ? new[] { "raw" } : []]);
            }
            Once();
            if (Is("module") || StartsRaw) {
                Module();
            } else if (Is("world") || Is("node")) {
                Plan(Is("node"));
            } else if (Is("interface")) {
                Interface();
            } else if (Items.Contains(Word)) {
                Report("S004", tokens[at].Span, $"Declaration `{Word}` must appear inside a `module`", new Edit(Span.At(tokens[at].Start), "module Main\n"));
                var m = Mark();
                ModuleItems();
                Close(m, SyntaxKind.Error);
            } else {
                Skip("`module`, `interface`, `world`, or `node`", Tops, () => StartsTop || Items.Contains(Word));
            }
        }
        pending.Add(at);  // Trailing end token carries final file trivia.
        var start = tree.Children.Count;
        tree.Children.AddRange(pending);
        tree.Nodes.Add(new Tree.Node(SyntaxKind.File, start, pending.Count, 0, tokens.Length));
    }

    /// <summary>Skips to an item, EOF, or a stop token or closing brace at depth zero. Suggests a keyword or marks the span for deletion.</summary>
    void Skip(string expected, string[] words, Func<bool> stop) {
        var m = Mark();
        var first = tokens[at].Span;
        var found = Found;
        var near = Kind == TokenKind.Name ? Nearest.To(Word, words) : null;
        var lost = Lost;
        var level = 0;
        do {
            if (Kind == TokenKind.OpenBrace) {
                level++;
            } else if (Kind == TokenKind.CloseBrace && level > 0) {
                level--;
            }
            Take();
        } while (Kind != TokenKind.End && !BeginsItem(at) && (level > 0 || !(stop() || Kind == TokenKind.CloseBrace)));
        if (!lost) {
            (lostUnit, hushed, lostFrom) = (at, 0, first.Start);
            var all = new Span(first.Start, AfterPrevious);
            diagnostics.Add("S004", source, first, new($"Expected {expected}, found {(found == "the end of the file" ? "end of file" : $"`{found[1..^1]}`")}") { Help = near is null ? null : $"Did you mean `{near}`?" },
                near is null ? new Edit(all, "", Trust.Placeholder) : new Edit(first, near));
        }
        Close(m, SyntaxKind.Error);
    }

    void Module() {
        var m = Mark();
        if (Is("raw")) {
            Take();
            Close(m, SyntaxKind.Raw);
        }
        Take();
        DeclaredName("the module", "Main");
        if (Is("implements")) {
            Take();
            DeclaredName("the interface", "Os");
        }
        if (Is("takes")) {
            var list = Mark();
            Take();
            NameList("a raw module");
            Close(list, SyntaxKind.Takes);
        }
        ModuleItems();
        Close(m, SyntaxKind.Module);
    }

    /// <summary>Parses a declared interface (<c>interface Os platform { fn name(...) -> type node }</c>).</summary>
    void Interface() {
        var m = Mark();
        Take();
        DeclaredName("the interface", "Os");
        if (Is("platform")) {
            Take();
        }
        Expect(TokenKind.OpenBrace, "{");
        while (Kind is not (TokenKind.End or TokenKind.CloseBrace) && !StartsTop) {
            var f = Mark();
            Resume(2);
            if (Is("fn") || Is("positional")) {
                Fn("the function", "f");
                Parameters();
                Result();
                if (Is("node") || Is("pure")) {
                    Take();
                }
                Close(f, SyntaxKind.InterfaceFunction);
            } else {
                Stray("a function declaration (`fn name(...) -> type`)");
                Close(f, SyntaxKind.Error);
            }
        }
        Expect(TokenKind.CloseBrace, "}");
        Close(m, SyntaxKind.Interface);
    }

    void ModuleItems() {
        while (Kind != TokenKind.End && !StartsTop) {
            if (Usuals.Contains(Word) && BeginsLine(at) && Column(at) == 0 && (KindAt(1) == TokenKind.OpenParen || KindAt(1) == TokenKind.Name && KindAt(2) == TokenKind.OpenParen)) {
                Tell("S004", tokens[at].Span, new($"Expected a module item, found `{Word}`") { Help = "Did you mean `workload`?" }, new Edit(tokens[at].Span, "workload"));
                tree.Meant[tokens[at].Start] = "workload";
            }
            if (!Items.Contains(Word) && BeginsLine(at) && Column(at) == 0 && (KindAt(1) is TokenKind.Name or TokenKind.OpenBrace || KindAt(1) == TokenKind.OpenParen && Nearest.To(Word, ["property"]) is not null) && !BeginsLine(at + 1)) {
                // Disambiguate misspelled `export` vs `import` from the following keyword.
                var exports = source.Slice(tokens[at + 1].Span) is "const" or "struct" or "enum" or "flags" or "state" or "fn" or "positional";
                Slip("a module item or top-level declaration", [.. Items.Where(i => i != (exports ? "import" : "export")), .. Tops]);
                if (StartsTop) {
                    break;
                }
            }
            Once();
            var m = Mark();
            if (Items.Contains(Word)) {
                Item();
            }
            switch (Word) {
                case "import":
                    Take();
                    DeclaredName("the imported module", "Other");
                    Close(m, SyntaxKind.Import);
                    break;
                case "input":
                    Take();
                    DeclaredName("the input", "stick");
                    Expect(TokenKind.Colon, ":");
                    Type();
                    if (Accept(TokenKind.Assign)) Expression();
                    Close(m, SyntaxKind.Input);
                    break;
                case "state":
                    Fields(m, state: true);
                    break;
                case "const" or "struct" or "enum" or "flags" or "fn" or "positional" or "export":
                    Exportable(m);
                    break;
                case "begin" or "tick" or "migrate" or "example" or "property" or "workload":
                    var block = Is("begin") ? SyntaxKind.Begin : Is("tick") ? SyntaxKind.Tick : Is("migrate") ? SyntaxKind.Migrate : SyntaxKind.Example;
                    var (every, usual) = (Is("property"), Is("workload"));
                    Take();
                    if (usual && Kind == TokenKind.Name) {
                        DeclaredName("the `workload` block", "walking");
                    }
                    if (every || usual) {
                        Parameters();
                    }
                    Block();
                    Close(m, block);
                    break;
                case "script":
                    Take();
                    DeclaredName("the script", "knock");
                    Parameters();
                    Lineage("the script's earlier name");
                    Facts();
                    scripted = true;
                    Block();
                    scripted = false;
                    Close(m, SyntaxKind.Script);
                    break;
                case "foreign":
                    Foreign();
                    break;
                case "cell":
                    Take();
                    DeclaredName("the cell", "context");
                    Close(m, SyntaxKind.Cell);
                    break;
                case "random":
                    // `random sea`, `random land timeless`, `random spray from foam` (spec/lang.md §4).
                    Take();
                    DeclaredName("the random source", "sea");
                    if (Is("timeless") && !BeginsLine(at)) {
                        Take();
                    }
                    Lineage("the source's earlier name");
                    Close(m, SyntaxKind.Random);
                    break;
                case "entry":
                    Take();
                    Parameters();
                    Result();
                    Block();
                    Close(m, SyntaxKind.Entry);
                    break;
                case "pass":
                    Pass();
                    break;
                default:
                    // Tokens remaining on the line of an item without braces likely belonged to it.
                    var goes = !Lost && at > 0 && !BeginsLine(at) && tokens[at - 1].Kind != TokenKind.CloseBrace;
                    Skip("a module item or top-level declaration", [.. Items, .. Tops], () => Items.Contains(Word) || StartsTop);
                    if (goes) {
                        lostFrom = Math.Min(lostFrom, tokens[item].Start);
                    }
                    if (Kind == TokenKind.CloseBrace) {
                        Stray("a module item");
                    }
                    break;
            }
        }
    }

    /// <summary>Parses an exportable declaration: constant, struct, enum, flag set, state, or function.</summary>
    void Exportable(int m) {
        if (Is("export")) {
            Take();
            if (KindAt(1) == TokenKind.Name && !BeginsLine(at + 1) && Word is not ("const" or "struct" or "enum" or "flags" or "state" or "fn" or "positional") && !Again(at)) {
                Slip("an exportable declaration", "const", "struct", "enum", "flags", "state", "fn", "positional");
            }
        }
        switch (Word) {
            case "const":
                Take();
                DeclaredName("the constant", "value");
                if (Kind != TokenKind.Assign) {
                    Expect(TokenKind.Colon, ":");
                    Type();
                }
                Expect(TokenKind.Assign, "=");
                Expression();
                Close(m, SyntaxKind.Constant);
                break;
            case "struct":
                Fields(m, state: false);
                break;
            case "enum" or "flags":
                Enum(m);
                break;
            case "state":
                Fields(m, state: true);
                break;
            default:
                Fn("the function", "f");
                Parameters();
                Result();
                Limits();
                Wheres();
                Block();
                Close(m, SyntaxKind.Function);
                break;
        }
    }

    /// <summary>Parses the limits of a function that calls itself: <c>depth N</c>, the most of its calls open at once, and <c>bound N</c>, the most calls in all.</summary>
    void Limits() {
        foreach (var (word, kind) in new[] { ("depth", SyntaxKind.Depth), ("bound", SyntaxKind.Bound) }) {
            if (!Is(word)) continue;
            var m = Mark();
            Take();
            Expression();
            Close(m, kind);
        }
    }

    /// <summary>Parses the clauses after a header: one for the type and the lanes, then one that says facts, such as <c>where taken &lt;= bag and result &lt; n</c>.</summary>
    void Wheres() {
        if (Is("where") && KindAt(1) == TokenKind.Name && (KindAt(2) == TokenKind.Name && source.Slice(tokens[at + 2].Span) == "in" || KindAt(2) is TokenKind.OpenBrace or TokenKind.End)) Where();
        Facts();
    }

    /// <summary>Parses the clause that says facts, if there is one.</summary>
    void Facts() {
        if (Is("where")) {
            var m = Mark();
            Take();
            Expression();
            Close(m, SyntaxKind.Fact);
        }
    }

    /// <summary>Parses the constraints of a generic function, such as <c>where T in integer</c>, <c>where T in u32, u64</c> or <c>where T in fractional, N in 1..=4</c>.</summary>
    void Where() {
        do {
            var m = Mark();
            Take();  // `where`, or the comma before another parameter.
            DeclaredName("the type parameter", "T");
            Keyword("in");
            if (Kind is TokenKind.Number) {
                Expression();
                if (!Accept(TokenKind.Inclusive)) Expect(TokenKind.Range, "..=");
                Expression();
            } else {
                NameList("a type or type group", ends: () => Constrains);
            }
            Close(m, SyntaxKind.Where);
        } while (Constrains);
    }

    /// <summary>Recognizes a comma that begins the constraint of another parameter.</summary>
    bool Constrains => Kind == TokenKind.Comma && KindAt(1) == TokenKind.Name && KindAt(2) == TokenKind.Name && source.Slice(tokens[at + 2].Span) == "in";

    /// <summary>Parses a function header, optionally preceded by <c>positional</c>.</summary>
    void Fn(string what, string example) {
        if (Is("positional")) {
            Take();
        }
        Keyword("fn");
        DeclaredName(what, example);
    }

    /// <summary>Parses a <c>retired</c> declaration reserving former field or member names against reuse.</summary>
    bool Retired(string what) {
        if (!Is("retired") || KindAt(1) != TokenKind.Name) {
            return false;
        }
        var f = Mark();
        Take();
        NameList(what);
        Close(f, SyntaxKind.Retired);
        return true;
    }

    /// <summary>Parses a <c>from</c> lineage clause unless <c>from</c> itself is followed by <c>:</c> or <c>=</c>.</summary>
    void Lineage(string what, bool brackets = false) {
        if (!Is("from") || KindAt(1) is TokenKind.Colon or TokenKind.Assign) {
            return;
        }
        var l = Mark();
        Take();
        NameList(what, brackets);
        Close(l, SyntaxKind.Lineage);
    }

    /// <summary>Parses a comma-separated list of names; allows trailing <c>()</c> for discarded enum variant payloads.</summary>
    void NameList(string what, bool brackets = false, Func<bool>? ends = null) {
        do {
            var n = Mark();
            OneName(what, "name");
            Close(n, SyntaxKind.Name);
            if (Kind == TokenKind.Name && Again(at)) {
                Drop();
            }
            if (brackets && Kind == TokenKind.OpenParen && !OnNewLine) {
                Take();
                Expect(TokenKind.CloseParen, ")");
            }
        } while (ends?.Invoke() != true && Accept(TokenKind.Comma));
    }

    /// <summary>Reports and wraps a single unexpected token in an error node.</summary>
    void Stray(string expected) {
        Report("S002", tokens[at].Span, $"Expected {expected}, found {(Kind == TokenKind.End ? "end of file" : $"`{source.Slice(tokens[at].Span)}`")}", new Edit(tokens[at].Span, ""));
        var m = Mark();
        Take();
        Close(m, SyntaxKind.Error);
    }

    /// <summary>Detects a possible module item or top-level declaration where a closing brace may be missing.</summary>
    bool StartsItem() => Kind == TokenKind.Name && (Items.Contains(Word) || StartsTop)
        && (KindAt(1) == TokenKind.Name && Word is not ("example" or "property" or "workload") || KindAt(1) == TokenKind.OpenBrace && Word is "state" or "begin" or "tick" or "migrate" or "example") || BeginsItem(at);

    void Fields(int m, bool state) {
        Take();
        if (!state) DeclaredName("the struct", "Record");
        var what = state ? "field" : "member";
        Expect(TokenKind.OpenBrace, "{");
        while (Kind is not (TokenKind.End or TokenKind.CloseBrace) && !(OnNewLine && StartsItem())) {
            Resume(2);
            if (Retired($"a retired {what}")) continue;
            if (Kind != TokenKind.Name) {
                Stray(state ? "a state field (`name: type = default`)" : "a struct member (`name: type` or `name: type = default`)");
                continue;
            }
            var f = Mark();
            DeclaredName($"the {what}", what);
            Typed(what);
            if (Accept(TokenKind.Assign)) Expression();
            Lineage($"the {what}'s earlier name");
            Close(f, state ? SyntaxKind.Field : SyntaxKind.Member);
        }
        Expect(TokenKind.CloseBrace, "}");
        if (!state) Wheres();  // `struct Box { least: fixed64xN greatest: fixed64xN } where N in 2..=3`, `struct Span { low: i32 high: i32 } where low <= high`.
        Close(m, state ? SyntaxKind.State : SyntaxKind.Struct);
    }

    /// <summary>Parses an enum or flag set (<c>enum Phase: u32 { idle = 0 busy = 1 from active retired gone = 2 }</c>).</summary>
    void Enum(int m) {
        var set = Is("flags");
        Take();
        DeclaredName("the enum", "Kind");
        if (set ? Expect(TokenKind.Colon, ":") : Accept(TokenKind.Colon)) {
            Type();
        }
        Expect(TokenKind.OpenBrace, "{");
        // Allow variant names matching module-item keywords unless they start a new line and continue there.
        while (Kind is not (TokenKind.End or TokenKind.CloseBrace) && !(OnNewLine && StartsItem() && !BeginsLine(at + 1))) {
            if (Kind != TokenKind.Name) {
                Stray("an enum variant (`name` or `name = number`)");
                continue;
            }
            Resume(2);
            var f = Mark();
            var retired = Is("retired") && KindAt(1) == TokenKind.Name;
            if (retired) {
                Take();
            }
            DeclaredName("the value", "value");
            if (!retired && Kind == TokenKind.OpenParen) {
                Take();
                Type();
                if (Accept(TokenKind.Assign)) {
                    Expression();
                }
                Expect(TokenKind.CloseParen, ")");
            }
            if (Accept(TokenKind.Assign)) {
                Expression();
            }
            Lineage("the value's earlier name", brackets: true);
            Close(f, retired ? SyntaxKind.Retired : SyntaxKind.EnumValue);
        }
        Expect(TokenKind.CloseBrace, "}");
        Close(m, SyntaxKind.Enum);
    }

    /// <param name="within">Whether they stand in the type of a parameter, whose own list may close right after.</param>
    void Parameters(bool within = false) {
        var m = Mark();
        if (!Expect(TokenKind.OpenParen, "(")) {
            if (Kind != TokenKind.Colon) {
                Close(m, SyntaxKind.Parameters);
                return;
            }
            // Recover when the opening '(' was dropped and the first parameter name merged into the function name.
            Take();
            Type();
            Accept(TokenKind.Comma);
        }
        while (Kind is not (TokenKind.End or TokenKind.CloseParen or TokenKind.OpenBrace)) {
            if (Accept(TokenKind.Ellipsis)) {
                break;
            }
            if (Kind != TokenKind.Name) {
                Stray("a parameter (`name: type`)");
                continue;
            }
            var p = Mark();
            DeclaredName("the parameter", "x");
            Expect(TokenKind.Colon, ":");
            Type();
            Close(p, SyntaxKind.Parameter);
            if (Kind is not (TokenKind.CloseParen or TokenKind.OpenBrace or TokenKind.End)) {
                Expect(TokenKind.Comma, ",");
            }
        }
        Expect(TokenKind.CloseParen, ")");
        if (!within && Kind == TokenKind.CloseParen && Again(at)) {
            Drop(sure: true);
        }
        Close(m, SyntaxKind.Parameters);
    }

    void Result() {
        if (Accept(TokenKind.Arrow)) {
            Type();
        }
    }

    void Foreign() {
        var m = Mark();
        Take();
        DeclaredName("the calling convention (`c`, `win64`, `sysv`, or `puck`)", "win64");
        Accept(TokenKind.String);
        Expect(TokenKind.OpenBrace, "{");
        while (Kind != TokenKind.End && (Kind != TokenKind.CloseBrace || Lost && Column(at) > 0)) {
            if (!Is("fn") && !Is("positional")) {
                if (StartsItem()) {
                    break;
                }
                if (KindAt(1) == TokenKind.Name && Slip("a foreign function (`fn Name(...) -> type`)", "fn", "positional")) {
                    continue;
                }
                Stray("a foreign function (`fn Name(...) -> type`)");
                continue;
            }
            var f = Mark();
            Resume(2);
            Fn("the foreign function", "Function");
            Parameters();
            Result();
            if (Is("as")) {
                Take();
                Expect(TokenKind.String, "\"symbol\"");
            }
            if (Is("version")) {
                Take();
                Expect(TokenKind.String, "\"GLIBC_2.34\"");
            }
            if (Kind == TokenKind.OpenBrace) {
                Block();
            }
            Close(f, SyntaxKind.ForeignFunction);
            Extra();
        }
        column = 0;
        Expect(TokenKind.CloseBrace, "}");
        Close(m, SyntaxKind.Foreign);
    }

    void Pass() {
        var m = Mark();
        Take();
        DeclaredName("the pass", "draw");
        Expect(TokenKind.Colon, ":");
        DeclaredName("the pass kind", "graphics");
        Arguments();
        Expect(TokenKind.OpenBrace, "{");
        while (Kind is not (TokenKind.End or TokenKind.CloseBrace) && !StartsItem()) {
            var p = Mark();
            Resume(column = 2);
            Once();
            if (Word is not ("vertex" or "fragment" or "draw" or "kernel") && KindAt(1) is TokenKind.OpenParen or TokenKind.Arrow or TokenKind.Number) {
                Slip("`vertex`, `fragment`, `kernel` or `draw`", "vertex", "fragment", "kernel", "draw");
            }
            switch (Word) {
                case "kernel":
                    Take();
                    Parameters();
                    Expect(TokenKind.Arrow, "->");
                    Type();
                    Block();
                    Close(p, SyntaxKind.Kernel);
                    Extra();
                    break;
                case "vertex" or "fragment":
                    var kind = Is("vertex") ? SyntaxKind.Vertex : SyntaxKind.Fragment;
                    Take();
                    if (Kind == TokenKind.OpenParen || kind == SyntaxKind.Vertex) {
                        Parameters();
                    }
                    Expect(TokenKind.Arrow, "->");
                    if (kind == SyntaxKind.Vertex && Accept(TokenKind.OpenParen)) {
                        DeclaredName("the vertex position output", "position");
                        while (Accept(TokenKind.Comma) && Kind != TokenKind.CloseParen) {
                            var given = Mark();
                            DeclaredName("the interpolated output", "ink");
                            Expect(TokenKind.Colon, ":");
                            Type();
                            Close(given, SyntaxKind.Parameter);
                        }
                        Expect(TokenKind.CloseParen, ")");
                    } else if (Accept(TokenKind.OpenParen)) {
                        DeclaredName("the fragment color output", "color0");
                        Expect(TokenKind.Comma, ",");
                        DeclaredName("the fragment position output", "position");
                        Expect(TokenKind.CloseParen, ")");
                    } else {
                        DeclaredName("the stage output", kind == SyntaxKind.Vertex ? "position" : "color0");
                    }
                    Block();
                    Close(p, kind);
                    Extra();
                    break;
                case "draw":
                    Take();
                    Expression();
                    if (Accept(TokenKind.Comma)) {
                        DeclaredName("the instance count label", "instances");
                        Expect(TokenKind.Assign, "=");
                        Expression();
                    }
                    Close(p, SyntaxKind.Draw);
                    break;
                default:
                    Skip("`vertex`, `fragment`, `kernel` or `draw`", ["vertex", "fragment", "kernel", "draw"], () => Word is "vertex" or "fragment" or "draw" or "kernel" || StartsItem());
                    break;
            }
        }
        Expect(TokenKind.CloseBrace, "}");
        Close(m, SyntaxKind.Pass);
    }

    void Plan(bool node) {
        var m = Mark();
        var items = node ? NodeItems : WorldItems;
        Take();
        DeclaredName(node ? "the node" : "the world", "Main");
        Expect(TokenKind.OpenBrace, "{");
        while (Kind is not (TokenKind.End or TokenKind.CloseBrace) && !StartsTop) {
            Resume(2);
            Once();
            if (!items.Contains(Word) && !StartsInstance && KindAt(1) is TokenKind.Name or TokenKind.Number or TokenKind.OpenBrace && !BeginsLine(at + 1)) {
                Slip("a declaration or instance", items);
            }
            var p = Mark();
            switch (Word) {
                case "rate":
                    Take();
                    Expect(TokenKind.Number, "60");
                    Close(p, SyntaxKind.Rate);
                    break;
                case "os" when node && !StartsInstance:
                    Take();
                    DeclaredName("the platform", "windows");
                    Close(p, SyntaxKind.Platform);
                    break;
                case "worlds" or "retiring" when node && !StartsInstance:
                    Take();
                    Expect(TokenKind.Number, "4");
                    Close(p, SyntaxKind.Limit);
                    break;
                case "entry" when node:
                    Take();
                    Instance();
                    Close(p, SyntaxKind.NodeEntry);
                    break;
                case "seat" when !node:
                    Take();
                    DeclaredName("the seat", "pad");
                    Untyped("a seat");
                    Close(p, SyntaxKind.Seat);
                    break;
                case "port" when !node:
                    Take();
                    DeclaredName("the port", "link");
                    Untyped("a port");
                    Keyword("from");
                    DeclaredName("the sending world", "World");
                    Expect(TokenKind.Dot, ".");
                    DeclaredName("its export", "intent");
                    Close(p, SyntaxKind.Port);
                    break;
                case "export" when !node:
                    Take();
                    DeclaredName("the export", "drive");
                    Untyped("an export");
                    Expect(TokenKind.Assign, "=");
                    Expression();
                    if (Is("from")) {
                        Lineage("the export's earlier name");
                    }
                    Close(p, SyntaxKind.Export);
                    break;
                case "budget":
                    Budget();
                    break;
                default:
                    if (StartsInstance) {
                        Instance();
                    } else {
                        Skip($"`{string.Join("`, `", items)}` or an instance", items, () => items.Contains(Word) || StartsTop || StartsInstance);
                    }
                    break;
            }
        }
        Expect(TokenKind.CloseBrace, "}");
        Close(m, node ? SyntaxKind.Node : SyntaxKind.World);
    }

    bool StartsInstance => Kind == TokenKind.Name && KindAt(1) is TokenKind.OpenParen or TokenKind.Colon;

    void Instance() {
        var m = Mark();
        DeclaredName("the instance", "Module");
        if (Accept(TokenKind.Colon)) {
            DeclaredName("the module", "Module");
        }
        Arguments();
        if (Is("from")) {
            var l = Mark();
            Take();
            NameList("the instance's earlier name");
            Close(l, SyntaxKind.Lineage);
        }
        Close(m, SyntaxKind.Instance);
    }

    void Budget() {
        var m = Mark();
        Take();
        Expect(TokenKind.OpenBrace, "{");
        while (Kind is not (TokenKind.End or TokenKind.CloseBrace) && !StartsTop) {
            if (Kind != TokenKind.Name) {
                Stray("a budget entry (`name amount unit`)");
                continue;
            }
            var b = Mark();
            DeclaredName("the budget name", "cpu");
            Expect(TokenKind.Number, "1");
            if (Kind == TokenKind.Name) {
                Take();
            }
            if (Accept(TokenKind.At)) {
                DeclaredName("the device profile", "deck");
            }
            Close(b, SyntaxKind.BudgetItem);
            if (Kind is not (TokenKind.CloseBrace or TokenKind.End)) {
                Expect(TokenKind.Comma, ",");
            }
        }
        Expect(TokenKind.CloseBrace, "}");
        Close(m, SyntaxKind.Budget);
    }

    // ---- types

    void Type(bool counter = false) {
        var m = Mark();
        if (++depth > MaxDepth) {
            TooDeep();
            depth--;
            return;
        }
        if (Accept(TokenKind.OpenBracket)) {
            Type();
            if (Accept(TokenKind.CloseBracket)) {
                Close(m, SyntaxKind.ViewType);
            } else {
                Expect(TokenKind.Semicolon, ";");
                // `..=N` says how many members a population has at most.
                if (Kind is TokenKind.Range or TokenKind.Inclusive) Take();
                Expression();
                Expect(TokenKind.CloseBracket, "]");
                Close(m, SyntaxKind.ArrayType);
            }
        } else if (Accept(TokenKind.Ampersand)) {
            Type();
            Close(m, SyntaxKind.ReferenceType);
        } else if (Is("fn") && KindAt(1) == TokenKind.OpenParen) {
            Take();
            Parameters(within: true);
            if (Accept(TokenKind.Arrow)) {
                Type();
            }
            Close(m, SyntaxKind.BehaviourType);
            depth--;
            return;
        } else if (Kind != TokenKind.Name || Reserved.Contains(Word)) {
            Missing("a type", "fixed64");
            Close(m, SyntaxKind.Missing);
        } else {
            var beside = Checker.Beside.Contains(Word);
            Take();
            if (beside && Accept(TokenKind.OpenParen)) {
                // Type-level operator such as `unit(T)x2` (vector of companion type).
                Type();
                Expect(TokenKind.CloseParen, ")");
                if (Kind == TokenKind.Name && Word is ['x', _, ..] && tokens[at].Start == tokens[at - 1].End) {
                    Take();
                }
            } else {
                if (Accept(TokenKind.Dot)) {
                    DeclaredName("the module's type", "Type");
                    // `Pond.fish.Id`, and `Kinds.Camp.army.Id` for one in a struct.
                    for (var more = 0; more < 2 && Accept(TokenKind.Dot); more++) DeclaredName("the type of a member's name", "Id");
                }
                Laned();
            }
            Close(m, SyntaxKind.NamedType);
            if (!counter && Is("in")) {
                Take();
                var lower = Kind is not (TokenKind.Range or TokenKind.Inclusive);
                if (lower) Expression();
                var inclusive = Accept(TokenKind.Inclusive);
                if (!inclusive) Expect(TokenKind.Range, "..");
                // An open end can stand before a `where`, a `depth` or the next parameter.
                if (!lower || inclusive || StartsExpression && !Is("where") && !(Is("depth") && KindAt(1) is TokenKind.Name or TokenKind.Number or TokenKind.OpenParen) && !(Kind == TokenKind.Name && KindAt(1) == TokenKind.Colon)) Expression();
                Close(m, SyntaxKind.RangedType);
            }
        }
        if (Accept(TokenKind.Question)) {
            Close(m, SyntaxKind.MaybeType);
        }
        depth--;
    }

    /// <summary>Parses a struct lane-count argument such as <c>Box(3)</c> or <c>Box(N)</c> when written immediately after the name.</summary>
    void Laned() {
        if (Kind != TokenKind.OpenParen || tokens[at].Start != tokens[at - 1].End) {
            return;
        }
        Take();
        Expression();
        Expect(TokenKind.CloseParen, ")");
    }

    // ---- statements

    /// <summary>Parses a loop iteration limit (<c>bound N</c>) and its optional <c>else</c> handler block.</summary>
    void Bound() {
        Take();
        Expression();
        if (Is("else")) {
            Take();
            Block();
        }
    }

    void Block() {
        var m = Mark();
        var (open, told) = (Kind == TokenKind.OpenBrace ? at : -1, Lost);
        if (!Expect(TokenKind.OpenBrace, "{")) {
            if (!told && BeginsLine(at)) {
                lostFrom = AfterPrevious;  // Preceding line parsed cleanly.
            }
            if (skew >= 0 || StartsItem()) {
                Close(m, SyntaxKind.Block);
                return;
            }
            skew++;
        }
        var line = !BeginsLine(open < 0 ? at : open + 1);
        column += 2;
        while (Kind != TokenKind.End && (Kind != TokenKind.CloseBrace || Astray(line)) && !StartsItem() && !Outdented && !(line && Lost && BeginsLine(at))) {
            if (Astray(line)) {
                Rest();
                continue;
            }
            Resume(column);
            Statement();
            Extra();
        }
        EndBlock();
        column -= 2;
        Close(m, SyntaxKind.Block);
    }

    /// <summary>Reports an extra closing brace when indentation shows the enclosing block continues.</summary>
    void Extra() {
        if (Kind == TokenKind.CloseBrace && skew < 0 && column > 0 && KindAt(1) is not (TokenKind.End or TokenKind.CloseBrace) && BeginsLine(at + 1) && Column(at + 1) >= column && !BeginsItem(at + 1)) {
            skew++;
            Report("S002", tokens[at].Span, "Unexpected `}` before the next indented line", new Edit(tokens[at].Span, ""));
            var m = Mark();
            Take();
            Close(m, SyntaxKind.Error);
        }
    }

    /// <summary>Returns whether the identifier at <paramref name="token"/> appears only once in the file.</summary>
    bool IsAlone(int token) {
        var name = source.Text.AsSpan(tokens[token].Start, tokens[token].Length);
        foreach (var t in tokens) {
            if (t.Kind == TokenKind.Name && t.Start != tokens[token].Start && t.Length == name.Length && source.Text.AsSpan(t.Start, t.Length).SequenceEqual(name)) {
                return false;
            }
        }
        return true;
    }

    /// <summary>Detects misspelled statement keywords (such as <c>llet</c> or <c>retrun</c>) from surrounding token patterns.</summary>
    void Misspelt() {
        if (Kind != TokenKind.Name || Reserved.Contains(Word)) {
            return;
        }
        if (KindAt(1) is TokenKind.CloseBrace or TokenKind.End || BeginsLine(at + 1)) {
            if (Nearest.To(Word, ["return", "break", "continue"]) is not null && IsAlone(at)) {
                Slip("a statement", "return", "break", "continue");
            }
            return;
        }
        if (KindAt(1) == TokenKind.Name && Precedence(TokenKind.Name, source.Slice(tokens[at + 1].Span)) > 0) {
            return;
        }
        var apart = tokens[at + 1].Trivia > 0;
        string[] words = [];
        if (KindAt(1) == TokenKind.Name && !Again(at + 1)) {
            var counts = KindAt(2) == TokenKind.Name && source.Slice(tokens[at + 2].Span) == "in";
            words = KindAt(2) is TokenKind.Assign or TokenKind.Colon ? ["let", "var"] : counts ? ["for", "return", "if", "while"] : ["return", "if", "while", "match"];
        } else if (KindAt(1) is TokenKind.Number or TokenKind.String) {
            words = ["return"];
        } else if (apart && KindAt(1) == TokenKind.OpenParen && Nearest.To(Word, ["let", "var", "return", "if", "while", "match"]) is not null && IsAlone(at)) {
            words = ["let", "var", "return", "if", "while", "match"];
        } else if (apart && (KindAt(1) is TokenKind.Dot or TokenKind.OpenBracket || KindAt(1) is TokenKind.Minus or TokenKind.Tilde or TokenKind.Ampersand && tokens[at + 2].Trivia == 0) && Nearest.To(Word, ["return"]) is not null && IsAlone(at)) {
            words = ["return"];
        }
        if (words.Length > 0) {
            Slip("a statement", words);
        }
    }

    /// <summary>Checks for recovery mid-line unless the block body started on the opening line (<paramref name="line"/>).</summary>
    bool Astray(bool line) => Lost && !line && !BeginsLine(at);

    /// <summary>Skips the remainder of an erroneous line while still parsing any trailing block so errors inside it are reported.</summary>
    void Rest() {
        var m = Mark();
        // A line with a mistake can open a block with the next one, so this nests as statements do.
        if (++depth > MaxDepth) {
            TooDeep();
            depth--;
            return;
        }
        var arms = false;
        do {
            for (; Kind != TokenKind.End && !BeginsLine(at) && !(Kind == TokenKind.OpenBrace && BeginsLine(at + 1)); Take()) {
                arms |= Is("match");
            }
            if (Kind != TokenKind.OpenBrace || BeginsLine(at)) {
                break;
            }
            if (arms) {
                Arms();
            } else {
                Block();
            }
        } while (Is("else"));
        Close(m, SyntaxKind.Error);
        depth--;
    }

    void EndBlock() {
        if (!Outdented) {
            Expect(TokenKind.CloseBrace, "}");
            return;
        }
        var lost = Lost;
        Missing("'}'", "}");
        if (!lost) {
            lostFrom = AfterPrevious;  // Block contents parsed cleanly.
        }
        skew--;
    }

    void Statement() {
        var m = Mark();
        if (++depth > MaxDepth) {
            TooDeep();
            depth--;
            return;
        }
        Once();
        Misspelt();
        m = Mark();
        var began = at;
        switch (Word) {
            case "let" or "var":
                Local(m, true);
                break;
            case "if":
                If(m);
                break;
            case "for":
                Counted();
                if (Is("bound")) {
                    Bound();
                }
                Block();
                Close(m, SyntaxKind.For);
                break;
            case "while":
                Take();
                Expression();
                if (Is("bound")) {
                    Bound();
                } else if (Is("unbounded")) {
                    var word = Mark();
                    Take();
                    Close(word, SyntaxKind.Name);
                } else if (WaitsWithin()) {
                    Close(Mark(), SyntaxKind.Missing);  // A turn that waits needs no bound (spec/lang.md §8). The checker looks at each path.
                } else {
                    Report("S005", tokens[at].Span, "`while` loop requires `bound N` (or `unbounded` in node code)", new Edit(Span.At(AfterPrevious), " bound 64"));
                    Close(Mark(), SyntaxKind.Missing);
                }
                Block();
                Close(m, SyntaxKind.While);
                break;
            case "match":
                Match(m);
                break;
            case "return":
                Take();
                if (Kind is not (TokenKind.CloseBrace or TokenKind.End)) {
                    var given = Mark();
                    Given();
                    Grouped(given, began + 1);
                }
                Close(m, SyntaxKind.Return);
                if (Kind is not (TokenKind.CloseBrace or TokenKind.End) && !BeginsLine(at)) {
                    Muddle(began);
                }
                break;
            // Only standalone `discard` is a statement; `discard(...)` can call a function.
            case "discard" when KindAt(1) != TokenKind.OpenParen:
                Take();
                Close(m, SyntaxKind.Discard);
                break;
            case "wait" when StartsWait:
                Take();
                if (Is("until")) {
                    Take();
                    Expression();
                } else {
                    Expression();
                    if (!BeginsLine(at) && Word is "second" or "seconds" or "tick" or "ticks") {
                        Take();
                    }
                }
                Close(m, SyntaxKind.Wait);
                break;
            case "break" or "continue":
                var kind = Is("break") ? SyntaxKind.Break : SyntaxKind.Continue;
                Take();
                Close(m, kind);
                break;
            default:
                if (!StartsExpression) {
                    Stray("a statement");
                    break;
                }
                var twice = Again(at) && tokens[at].Kind == TokenKind.Name;
                Expression();
                Grouped(m, began);
                EndStatement(m);
                // Group errors on a line with a repeated name or extra tokens after a non-call expression.
                if (twice || Valued(pending[^1]) && !(BeginsLine(at) || Kind is TokenKind.CloseBrace or TokenKind.End)) {
                    Muddle(began);
                }
                break;
        }
        if (Again(at) && Kind == TokenKind.Name) {
            Muddle(began);
        }
        depth--;
    }

    /// <summary>True inside the block of a <c>script</c>.</summary>
    bool scripted;

    /// <summary>
    /// Recognizes <c>wait</c> as a statement by what follows it, since fields and functions may have that name too. In a script,
    /// <c>wait (a + b) seconds</c> waits; elsewhere <c>wait (</c> calls a function.
    /// </summary>
    bool StartsWait => Is("wait") && !BeginsLine(at + 1) && (KindAt(1) is TokenKind.Name or TokenKind.Number || scripted && KindAt(1) == TokenKind.OpenParen);

    /// <summary>Returns whether the block that begins here holds a <c>wait</c>.</summary>
    bool WaitsWithin() {
        if (!scripted || Kind != TokenKind.OpenBrace) {
            return false;
        }
        for (var (i, depth) = (at, 0); i + 1 < tokens.Length; i++) {
            depth += tokens[i].Kind == TokenKind.OpenBrace ? 1 : tokens[i].Kind == TokenKind.CloseBrace ? -1 : 0;
            if (depth == 0) {
                return false;
            }
            if (tokens[i].Kind == TokenKind.Name && source.Slice(tokens[i].Span) == "wait" && !BeginsLine(i + 1) && tokens[i + 1].Kind is TokenKind.Name or TokenKind.Number or TokenKind.OpenParen) {
                return true;
            }
        }
        return false;
    }

    /// <summary>Parses a comma-separated sequence <c>a, b</c> to end of line as a tuple and reports missing parentheses.</summary>
    void Grouped(int m, int began) {
        if (Kind != TokenKind.Comma || BeginsLine(at)) {
            return;
        }
        var (end, level) = (at, 0);
        for (; tokens[end].Kind != TokenKind.End && !BeginsLine(end) && (level > 0 || tokens[end].Kind != TokenKind.CloseBrace); end++) {
            level += tokens[end].Kind is TokenKind.OpenParen or TokenKind.OpenBracket or TokenKind.OpenBrace ? 1 : tokens[end].Kind is TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.CloseBrace ? -1 : 0;
            if (level < 0 || level == 0 && (tokens[end].Kind == TokenKind.Assign || tokens[end].Kind == TokenKind.Comma && (tokens[end + 1].Kind is TokenKind.Comma or TokenKind.End || BeginsLine(end + 1)))) {
                return;
            }
        }
        if (level != 0) {
            return;
        }
        Tell("S002", Span.Between(tokens[began].Span, tokens[end - 1].Span), new("Values separated by commas need parentheses") {
            Help = "Enclose all of them in one pair of parentheses.",
        }, new Edit(Span.At(tokens[began].Start), "(", Trust.Suggestion), new Edit(Span.At(tokens[end - 1].End), ")", Trust.Suggestion));
        while (Accept(TokenKind.Comma)) {
            Expression();
        }
        Close(m, SyntaxKind.Group);
    }

    /// <summary>Returns whether <paramref name="node"/> is an expression statement that is not a call.</summary>
    bool Valued(int node) => node < 0 && tree.Nodes[~node] is { Kind: SyntaxKind.Call } n && tree.Children[n.Children] is < 0 and var of && tree.Nodes[~of].Kind != SyntaxKind.Invoke;

    void Muddle(int began) {
        var (from, to) = (began, at);
        while (from > 0 && !BeginsLine(from)) { from--; }
        while (to + 1 < tokens.Length && !BeginsLine(to + 1)) { to++; }
        var place = new Span(tokens[from].Start, tokens[to].End);
        if (!tree.Muddled.Contains(place)) {
            tree.Muddled.Add(place);
        }
    }

    /// <summary>Parses a <c>let</c> or <c>var</c> binding and its optional fallback <c>else</c> block.</summary>
    void Local(int m, bool answers) {
        var isLet = Is("let");
        Take();
        var names = Mark();
        var split = Accept(TokenKind.OpenParen);
        if (split) {
            NameList("a lane");
            Expect(TokenKind.CloseParen, ")");
            Close(names, SyntaxKind.Bindings);
        } else {
            DeclaredName("the value", "x");
        }
        if (Accept(TokenKind.Colon)) {
            Type();
            if (Kind == TokenKind.Name && Again(at)) {
                Drop();
            }
        }
        if (isLet || split || !BeginsLine(at) && Kind is TokenKind.Number or TokenKind.String or TokenKind.Minus or TokenKind.Dot ? Expect(TokenKind.Assign, "=") | true : Accept(TokenKind.Assign)) {
            if (answers) {
                Given();
                Failing();
            } else {
                Expression();
            }
        }
        Close(m, isLet ? SyntaxKind.Let : SyntaxKind.Var);
    }

    /// <summary>Parses a value expression with optional inline <c>else</c> fallbacks (such as <c>below(at) else above(at)</c>).</summary>
    void Given() {
        var m = Mark();
        Expression();
        if (Is("else") && Again(at + 1)) {
            Drop();
        }
        while (Is("else") && KindAt(1) != TokenKind.OpenBrace && !(KindAt(1) == TokenKind.Name && source.Slice(tokens[at + 1].Span) is "return" or "break" or "continue")) {
            Take();
            Expression();
            Close(m, SyntaxKind.Instead);
        }
    }

    void Counted() {
        Take();
        // `(id, moth)` names a member of a population and the member.
        var pair = Accept(TokenKind.OpenParen);
        DeclaredName(pair ? "the member's name" : "the loop's counter", pair ? "id" : "i");
        if (pair) {
            Expect(TokenKind.Comma, ",");
            DeclaredName("the member", "member");
            Expect(TokenKind.CloseParen, ")");
        } else if (Accept(TokenKind.Colon)) {
            Type(counter: true);
        }
        Keyword("in");
        var all = Kind == TokenKind.Ampersand;
        Expression();
        // A loop over the members of a population has no end to say. Whether this is one, the checker knows.
        if ((pair || all || Kind == TokenKind.OpenBrace) && Kind is not (TokenKind.Range or TokenKind.Inclusive)) return;
        if (!Accept(TokenKind.Inclusive)) Expect(TokenKind.Range, "..");
        Expression();
    }

    /// <summary>Returns whether a token and the <c>=</c> directly after it are a compound assignment operator.</summary>
    bool Compounds(int token) => tokens[token].Kind is TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent
            or TokenKind.Ampersand or TokenKind.Pipe or TokenKind.Caret or TokenKind.ShiftLeft or TokenKind.ShiftRight
        && token + 1 < tokens.Length && tokens[token + 1] is { Kind: TokenKind.Assign, Trivia: 0 };

    /// <summary>Returns whether <c>++</c> or <c>--</c> appears here without a following operand (<c>a--b</c> subtracts a negated value).</summary>
    bool Steps(int token) => tokens[token].Kind is TokenKind.Plus or TokenKind.Minus && token + 2 < tokens.Length && tokens[token + 1].Kind == tokens[token].Kind && tokens[token + 1].Trivia == 0
        && (BeginsLine(token + 2) || tokens[token + 2].Kind is not (TokenKind.Name or TokenKind.Number or TokenKind.OpenParen or TokenKind.Minus or TokenKind.Tilde or TokenKind.Dot));

    /// <summary>Parses compound assignment <c>x += e</c>, storing both the source syntax and a synthesized <c>x + e</c> node.</summary>
    void Compound(int m) {
        var (place, sign) = (new Span(tokens[unit].Start, AfterPrevious), at);
        var both = Span.Between(tokens[at].Span, tokens[at + 1].Span);
        Take();
        Take();
        var operand = Mark();
        var start = tokens[at].Start;
        Expression();
        var (target, by, right) = (source.Slice(place), source.Slice(tokens[sign].Span), source.Slice(new Span(Math.Min(start, AfterPrevious), AfterPrevious)));
        var isNode = pending.Count == operand + 1 && pending[operand] < 0 && pending[m] < 0;
        var grouped = isNode && tree.Nodes[~pending[operand]].Kind is SyntaxKind.Binary or SyntaxKind.Conditional ? $"({right})" : right;
        if (tokens[sign].Kind is not (TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash)) {
            // The long form names the place twice, so a call in it would run twice.
            var once = new Syntax(tree, isNode ? ~pending[m] : 0).Holds(SyntaxKind.Invoke);
            Tell("S002", both, new($"Compound assignment `{source.Slice(both)}` is not supported") { Help = $"Write `{target} = {target} {by} {grouped}`." },
                new Edit(new Span(place.Start, AfterPrevious), $"{target} = {target} {by} {grouped}", once ? Trust.Suggestion : Trust.Fix));
        }
        if (Is("else") && KindAt(1) != TokenKind.OpenBrace) {
            var word = tokens[at].Span;
            Take();
            start = tokens[at].Start;
            Expression();
            var other = source.Slice(new Span(Math.Min(start, AfterPrevious), AfterPrevious));
            Report("S010", word, new($"`else` after `{source.Slice(both)}` can be read in two ways") {
                Help = $"Write `{target} = ({target} {by} {grouped}) else {other}` or `{target} = {target} {by} ({right} else {other})`.",
            });
            Close(operand, SyntaxKind.Instead);
        }
        Failing();
        if (isNode) {
            var (from, to) = (tree.Nodes[~pending[m]], tree.Nodes[~pending[operand]]);
            tree.Children.AddRange([pending[m], sign, pending[operand]]);
            tree.Nodes.Add(new Tree.Node(SyntaxKind.Binary, tree.Children.Count - 3, 3, from.First, to.End));
        }
        var sum = tree.Nodes.Count - 1;
        Close(m, SyntaxKind.Assign);
        if (isNode) {
            tree.Compounds.Add(tree.Nodes.Count - 1, sum);
        }
    }

    /// <summary>Parses an assignment or expression statement after its leading expression.</summary>
    void EndStatement(int m) {
        if (Compounds(at)) {
            Compound(m);
        } else if (Steps(at)) {
            var both = Span.Between(tokens[at].Span, tokens[at + 1].Span);
            var by = source.Slice(tokens[at].Span);
            Report("S002", both, new($"There is no operator `{source.Slice(both)}`") { Help = $"Write `{source.Slice(new Span(tokens[unit].Start, AfterPrevious))} {by}= 1`." }, new Edit(new Span(AfterPrevious, both.End), $" {by}= 1", Trust.Fix));
            Close(m, SyntaxKind.Call);
        } else if (Accept(TokenKind.Assign)) {
            Given();
            Failing();
            Close(m, SyntaxKind.Assign);
        } else if (Is("else") && KindAt(1) == TokenKind.OpenBrace && pending.Count == m + 1 && pending[m] < 0 && tree.Nodes[~pending[m]].Kind == SyntaxKind.Invoke) {
            Failing();
            Close(m, SyntaxKind.Call);
        } else {
            Close(m, Kind == TokenKind.CloseBrace ? SyntaxKind.Value : SyntaxKind.Call);
        }
    }

    /// <summary>Parses the optional <c>else</c> handler block on a <c>let</c>, <c>var</c>, assignment, or call (<c>spec/lang.md §11</c>).</summary>
    void Failing() {
        if (Is("else")) {
            Take();
            Block();
        }
    }

    void If(int m) {
        Take();
        if (Is("let")) {
            Local(Mark(), false);
        } else {
            Expression();
        }
        if (Is("then")) {
            ThenElse(m);
            EndStatement(m);
            return;
        }
        Block();
        if (Is("else")) {
            Take();
            if (Is("if")) {
                var nested = Mark();
                if (++depth > MaxDepth) {
                    TooDeep();
                } else {
                    If(nested);
                }
                depth--;
            } else {
                Block();
            }
        }
        Close(m, SyntaxKind.If);
    }

    /// <summary>Parses a <c>match</c> statement with unqualified variants, as in <c>match x { a, b { ... } c(v) { ... } }</c>.</summary>
    /// <remarks>The parser accepts an <c>else</c> arm so the checker can report <c>A012</c>.</remarks>
    void Match(int m) {
        Take();
        Expression();
        Arms();
        Close(m, SyntaxKind.Match);
    }

    void Arms() {
        if (Expect(TokenKind.OpenBrace, "{")) {
            column += 2;
            while (Kind is not (TokenKind.End or TokenKind.CloseBrace) && !(StartsItem() && KindAt(1) == TokenKind.Name) && !BeginsItem(at) && !Outdented) {
                var a = Mark();
                Resume(column);
                if (Is("else")) {
                    Take();
                    Block();
                    Close(a, SyntaxKind.Otherwise);
                } else if (Kind == TokenKind.Name && !Reserved.Contains(Word)) {
                    NameList("an enum variant");
                    if (Kind == TokenKind.OpenParen) {
                        // Optional binding name for the variant payload.
                        var b = Mark();
                        Take();
                        DeclaredName("the payload binding", "value");
                        Expect(TokenKind.CloseParen, ")");
                        Close(b, SyntaxKind.Bindings);
                    }
                    Block();
                    Close(a, SyntaxKind.Arm);
                    Extra();
                } else {
                    Stray("a variant name or `else`");
                }
            }
            EndBlock();
            column -= 2;
        }
    }

    // ---- expressions

    bool StartsExpression => Kind switch {
        TokenKind.Name => !Reserved.Contains(Word) && !BeginsItem(at) || Word is "if" or "true" or "false" or "null" or "not" or "old",
        TokenKind.Dot => KindAt(1) == TokenKind.Name,
        TokenKind.Number or TokenKind.String or TokenKind.OpenParen or TokenKind.OpenBracket or TokenKind.Minus or TokenKind.Tilde or TokenKind.Ampersand => true,
        _ => false,
    };

    /// <summary>Start token index of the outermost expression currently being parsed, or -1 outside an expression.</summary>
    int expressionStart = -1;

    /// <summary>Reports excessive nesting and proposes skipping to a delimiter, starting at the outer expression if known.</summary>
    void TooDeep() {
        var m = Mark();
        var from = expressionStart < 0 ? at : expressionStart;
        int End(int i) {
            var level = 0;
            if (tokens[i].Kind == TokenKind.End) return i;
            do {
                level += tokens[i].Kind is TokenKind.OpenParen or TokenKind.OpenBrace or TokenKind.OpenBracket ? 1 : tokens[i].Kind is TokenKind.CloseParen or TokenKind.CloseBrace or TokenKind.CloseBracket ? -1 : 0;
                i++;
            } while (tokens[i].Kind != TokenKind.End && (level > 0 || tokens[i].Kind is not (TokenKind.CloseParen or TokenKind.CloseBrace or TokenKind.CloseBracket or TokenKind.Comma)));
            return i;
        }
        var span = new Span(tokens[from].Start, tokens[End(from) - 1].End);
        Report("S006", tokens[at].Span, $"Type, expression or statement nesting exceeds the limit of `{MaxDepth}` levels", new Edit(span, expressionStart < 0 ? "" : "0"));
        for (var end = End(at); at < end;) {
            Take();
        }
        Close(m, SyntaxKind.Error);
    }

    /// <summary>Skips a repeated token before an operand unless it can start an expression or delimit a block or list.</summary>
    void Twice() {
        if (Again(at) && !StartsExpression && Kind is not (TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.CloseBrace or TokenKind.OpenBrace)) {
            Drop();
        }
    }

    void Expression() {
        Twice();
        var outermost = expressionStart < 0;
        if (outermost) {
            expressionStart = at;
        }
        if (++depth > MaxDepth) {
            TooDeep();
        } else if (Is("if")) {
            var m = Mark();
            Take();
            Expression();
            ThenElse(m);
        } else {
            Climb(1);
        }
        depth--;
        if (outermost) {
            expressionStart = -1;
        }
    }

    void ThenElse(int m) {
        Keyword("then");
        Expression();
        Keyword("else");
        Expression();
        Close(m, SyntaxKind.Conditional);
    }

    /// <summary>Precedence level for comparison operators.</summary>
    internal const int Compares = 4;

    internal static int Precedence(TokenKind kind, string word) => kind switch {
        TokenKind.Name => word switch { "or" => 1, "and" => 2, _ => 0 },
        TokenKind.Equal or TokenKind.NotEqual or TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual => Compares,
        TokenKind.Pipe => 5,
        TokenKind.Caret => 6,
        TokenKind.Ampersand => 7,
        TokenKind.ShiftLeft or TokenKind.ShiftRight => 8,
        TokenKind.Plus or TokenKind.Minus => 9,
        TokenKind.Star or TokenKind.Slash or TokenKind.Percent => 10,
        _ => 0,
    };

    /// <summary>Returns whether mixing <paramref name="op"/> and unparenthesized <paramref name="operand"/> requires explicit parentheses.</summary>
    /// <remarks>Precedence varies across languages. Flag <c>and</c> inside <c>or</c> and mixed operands of bitwise operators or shifts.</remarks>
    static bool Unclear(int op, int operand) => operand != 0 && operand != op && (op >> 8) switch { 1 => operand >> 8 == 2, >= 5 and <= 8 => operand >> 8 >= 5, _ => false };

    /// <summary>Spans needing parentheses, reported at a line boundary or EOF and discarded during recovery.</summary>
    readonly List<Span> unclear = [];
    void Parenthesized(Span operand) => unclear.Add(operand);
    void Clear() {
        if (!Lost && Kind != TokenKind.End && !BeginsLine(at)) {
            return;  // Wait until end of line or EOF in case a later token triggers recovery.
        }
        if (!Lost) unclear.ForEach(Told);
        unclear.Clear();
    }
    void Told(Span operand) =>
        diagnostics.Fix("S010", source, operand, new("Parentheses are required to clarify operator precedence") { Help = "Parenthesize the subexpression you intend to evaluate first." }, new Edit(Span.At(operand.Start), "("), new Edit(Span.At(operand.End), ")"));

    /// <summary>Parses binary operators with precedence at least <paramref name="minimum"/> and returns the top operator's encoded precedence and token kind, or 0 for none.</summary>
    int Climb(int minimum) {
        var m = Mark();
        var (begin, top) = (tokens[at].Start, 0);
        Prefix();
        var compared = false;
        var right = Span.At(AfterPrevious);
        while (true) {
            if (Kind == TokenKind.Name && !Reserved.Contains(Word) && (!BeginsLine(at) || Column(at) > column) && !BeginsLine(at + 1) && KindAt(1) is TokenKind.Name or TokenKind.Number or TokenKind.OpenParen
                && tokens[at + 1].Trivia > 0 && Nearest.To(Word, ["and", "or"]) is not null && IsAlone(at)) {
                Slip("an operator", "and", "or");
            }
            if (Compounds(at) || Steps(at)) {
                // At statement start this ends the assignment target; EndStatement handles the compound operator.
                if (begin != tokens[unit].Start) {
                    var both = Span.Between(tokens[at].Span, tokens[at + 1].Span);
                    Report("S001", both, Steps(at) ? new($"There is no operator `{source.Slice(both)}`") { Note = "Changing a variable gives no value." }
                        : new($"`{source.Slice(both)}` is a statement and has no value") { Help = $"Assign on its own line, then use `{source.Slice(new Span(begin, AfterPrevious))}`." });
                }
                return top;
            }
            var p = Precedence(Kind, Word);
            var doubled = Kind is TokenKind.Ampersand or TokenKind.Pipe && KindAt(1) == Kind && tokens[at + 1].Trivia == 0;
            if (doubled) {
                p = Kind == TokenKind.Ampersand ? 2 : 1;
            }
            if (p == 0 || p < minimum) {
                return top;
            }
            var op = p << 8 | (int)Kind;
            if (Unclear(op, top)) {
                Parenthesized(new Span(begin, AfterPrevious));
            }
            if (doubled) {
                var word = Kind == TokenKind.Ampersand ? "and" : "or";
                var both = Span.Between(tokens[at].Span, tokens[at + 1].Span);
                Tell("S007", both, new($"Use `{word}` instead of `{source.Slice(both)}`") { Help = $"Replace `{source.Slice(both)}` with `{word}`." }, new Edit(both, $" {word} ", Trust: Trust.Fix));
                Take();
            }
            if (p == Compares) {
                if (compared) {
                    Report("S008", tokens[at].Span, "Chained comparisons are not allowed; join separate comparisons with `and`", new Edit(Span.At(tokens[at].Start), $"and {source.Slice(right)} "));
                }
                compared = true;
            }
            Take();
            Twice();
            var start = tokens[at].Start;
            var operand = Climb(p + 1);
            right = new Span(Math.Min(start, AfterPrevious), AfterPrevious);
            if (Unclear(op, operand)) {
                Parenthesized(right);
            }
            top = op;
            Close(m, SyntaxKind.Binary);
        }
    }

    void Prefix() {
        if (Kind is not (TokenKind.Minus or TokenKind.Tilde or TokenKind.Ampersand) && !Is("not")) {
            Postfix();
            return;
        }
        var m = Mark();
        var word = Is("not");
        Take();
        if (++depth > MaxDepth) {
            TooDeep();
        } else if (word) {
            Climb(3);
        } else {
            Prefix();
        }
        depth--;
        Close(m, SyntaxKind.Unary);
    }

    /// <summary>Gets whether the current token starts on a new line.</summary>
    bool OnNewLine => BeginsLine(at);
    bool BeginsLine(int token) => source.Text.AsSpan(tokens[token].Start - tokens[token].Trivia, tokens[token].Trivia).Contains('\n');

    /// <summary>Only claim takes a view type as its first argument. Other calls can begin with a singleton list.</summary>
    int viewArgument = -1;

    /// <summary>A ';' at this level makes an array type. Only a view type or a type application can omit it.</summary>
    bool StartsType {
        get {
            var (i, level) = (at, 0);
            do {
                level += tokens[i].Kind is TokenKind.OpenParen or TokenKind.OpenBracket ? 1 : tokens[i].Kind is TokenKind.CloseParen or TokenKind.CloseBracket ? -1 : 0;
                if (level == 1 && tokens[i].Kind is TokenKind.Semicolon or TokenKind.Comma) {
                    return tokens[i].Kind == TokenKind.Semicolon;
                }
            } while (level > 0 && tokens[++i].Kind is not (TokenKind.End or TokenKind.OpenBrace or TokenKind.CloseBrace));
            return level == 0 && (at == viewArgument || (tokens[i + 1].Kind == TokenKind.OpenParen && !BeginsLine(i + 1)));
        }
    }

    /// <summary>Parses a primary expression and its postfixes. A new line before <c>(</c> can start a value such as a vertex result.</summary>
    void Postfix() {
        var m = Mark();
        var callable = Kind == TokenKind.Name;
        var beside = false;
        var claim = Is("view_from_pointer");
        switch (Kind) {
            case TokenKind.Number:
                Take();
                Close(m, SyntaxKind.Number);
                break;
            case TokenKind.String:
                Take();
                Close(m, SyntaxKind.Text);
                break;
            case TokenKind.Dot when StartsExpression:
                // Shorthand enum variant (such as `.shelf`), resolved from context.
                Take();
                Take();
                callable = true;
                Close(m, SyntaxKind.Dotted);
                break;
            case TokenKind.Name when StartsExpression && !Is("if"):
                beside = Checker.Beside.Contains(Word);
                Take();
                Close(m, SyntaxKind.Name);
                break;
            case TokenKind.OpenParen:
                Take();
                if (Kind != TokenKind.CloseParen) {
                    do {
                        Given();
                    } while (Accept(TokenKind.Comma) && Kind != TokenKind.CloseParen);
                }
                Expect(TokenKind.CloseParen, ")");
                Close(m, SyntaxKind.Group);
                break;
            case TokenKind.OpenBracket when StartsType:
                // Type expression in value position, such as `[Pair; n](v)` or `stack([u8; 64])`.
                Type();
                callable = true;
                break;
            case TokenKind.OpenBracket:
                Take();
                if (Is("for")) {
                    var each = Mark();
                    Counted();
                    Block();
                    Close(each, SyntaxKind.For);
                }
                while (Kind is not (TokenKind.CloseBracket or TokenKind.End)) {
                    Expression();
                    if (!Accept(TokenKind.Comma)) {
                        break;
                    }
                }
                Expect(TokenKind.CloseBracket, "]");
                Close(m, SyntaxKind.List);
                break;
            case TokenKind.Name when Is("match") && !OnNewLine:
                Tell("S002", tokens[at].Span, new("`match` is a statement and has no value") { Help = "Declare a `var` before the `match` and assign it in each match arm." },
                    new Edit(tokens[at].Span, "0", Trust.Placeholder));
                Match(m);
                Close(m, SyntaxKind.Missing);
                return;
            default:
                Missing("a value", "0");
                Close(m, SyntaxKind.Missing);
                return;
        }
        while (true) {
            if (Kind == TokenKind.Dot) {
                claim = false;
                Take();
                if (Kind == TokenKind.Name) {
                    Take();
                } else {
                    Missing("a member name", "x");
                }
                callable = true;
                Close(m, SyntaxKind.Select);
            } else if (Kind == TokenKind.OpenParen && callable && !OnNewLine) {
                Arguments(claim);
                Close(m, SyntaxKind.Invoke);
                // Allow chained conversion calls such as `wide(T)(x)`.
                (callable, beside) = (beside, false);
            } else if (Kind == TokenKind.OpenBracket && !OnNewLine) {
                Take();
                if (Kind != TokenKind.Range || KindAt(1) != TokenKind.CloseBracket) {
                    Expression();
                }
                var inclusive = Accept(TokenKind.Inclusive);
                if (inclusive || Accept(TokenKind.Range)) {
                    if (inclusive || Kind != TokenKind.CloseBracket) {
                        Expression();
                    }
                    Expect(TokenKind.CloseBracket, "]");
                    Close(m, SyntaxKind.Part);
                } else {
                    Expect(TokenKind.CloseBracket, "]");
                    Close(m, SyntaxKind.Element);
                }
            } else {
                return;
            }
        }
    }

    /// <summary>Whether a block for a parameter of type <c>fn(...)</c> follows: names in brackets, and a brace.</summary>
    bool StartsHanded {
        get {
            var i = 0;
            if (KindAt(i++) != TokenKind.OpenParen) return false;
            while (KindAt(i) == TokenKind.Name && KindAt(i + 1) == TokenKind.Comma) i += 2;
            if (KindAt(i) == TokenKind.Name) i++;
            return KindAt(i) == TokenKind.CloseParen && KindAt(i + 1) == TokenKind.OpenBrace;
        }
    }

    /// <summary>Parses the block given for a parameter of type <c>fn(...)</c>, as in <c>before = (a, b) { a &lt; b }</c>.</summary>
    void Handed() {
        var m = Mark();
        while (Kind != TokenKind.OpenBrace) {
            Take();
        }
        Block();
        Close(m, SyntaxKind.Handed);
    }

    /// <summary>Parses an argument list <c>(a, name = b)</c> for calls, struct literals, instances, and pass settings.</summary>
    void Arguments(bool claim = false) {
        var m = Mark();
        if (!Expect(TokenKind.OpenParen, "(")) {
            Close(m, SyntaxKind.Arguments);
            return;
        }
        if (claim) {
            viewArgument = Kind == TokenKind.Ampersand ? at + 1 : at;
        }
        while (Kind is not (TokenKind.End or TokenKind.CloseParen or TokenKind.CloseBrace or TokenKind.OpenBrace)) {
            var a = Mark();
            if (Kind == TokenKind.Name && KindAt(1) == TokenKind.Assign) {
                Take();
                Take();
            } else if (Kind == TokenKind.Name && Again(at + 1)) {
                Take();
                Expect(TokenKind.Assign, "=");
            }
            if (!StartsExpression) {
                Stray("a value");
                Close(a, SyntaxKind.Error);
                continue;
            }
            if (KindAt(-1) == TokenKind.Assign && StartsHanded) {
                Handed();
            } else {
                Expression();
            }
            Close(a, SyntaxKind.Argument);
            if (Kind is TokenKind.CloseParen or TokenKind.CloseBrace or TokenKind.OpenBrace or TokenKind.End) {
                break;
            }
            if (Kind == TokenKind.Comma || StartsExpression) {
                Expect(TokenKind.Comma, ",");
            } else {
                break;
            }
        }
        Expect(TokenKind.CloseParen, ")");
        Close(m, SyntaxKind.Arguments);
    }
}
