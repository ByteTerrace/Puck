namespace Puck.Compiler;

/// <summary>
/// The parser: recursive descent over spec/lang.md's grammar, precedence climbing for expressions (Clarke 1986), and
/// recovery by single-token insertion and deletion, then by skipping to the next item. It never throws and always
/// ends: every loop takes a token or leaves.
/// </summary>
public sealed class Parser {
    /// <summary>Words no declaration may take, since an expression or statement starts or continues with them.</summary>
    public static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) {
        "let", "var", "if", "then", "else", "for", "in", "while", "bound", "unbounded", "return", "break", "continue",
        "true", "false", "null", "not", "and", "or", "old", "match",
    };

    internal static readonly string[] Items = ["import", "input", "state", "const", "struct", "enum", "set", "begin", "tick", "migrate", "fn", "positional", "export", "foreign", "cell", "entry", "pass", "example", "every"];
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
    /// <summary>The token that the item or the statement being read begins with.</summary>
    int unit;
    /// <summary>Where what a syntax error spoils begins, while the parser is <see cref="Lost"/>.</summary>
    int lostFrom;
    /// <summary>Whether a syntax error was told and nothing has shown yet that what follows is read as it is meant: until then no other is told.</summary>
    bool Lost => lostFrom >= 0;
    /// <summary>The column that the statements of the open block begin at, where they are laid out as the formatter lays them out.</summary>
    int column;
    /// <summary>How many more braces the item opens than it closes. Only then does the layout say where one is missing.</summary>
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

    // ---- one mistake says one thing

    int Column(int token) => tokens[token].Start - (source.Text.LastIndexOf('\n', Math.Max(0, tokens[token].Start - 1), Math.Max(0, tokens[token].Start)) + 1);

    /// <summary>The way is found again where a line begins at the column that it should.</summary>
    void Resume(int column) {
        Clear();
        (unit, this.column) = (at, column);
        if (Lost && (hushed == 0 || lostUnit != item) && Kind == TokenKind.Name) {
            Regain(BeginsLine(at) && Column(at) == column);
        }
    }
    /// <summary>The token that the open item begins with, that which the parser was lost in, and how many errors were not told since.</summary>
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

    /// <summary>Whether an item, or a module, begins at the first column: whatever is open has ended.</summary>
    bool BeginsItem(int i) => tokens[i].Kind == TokenKind.Name && BeginsLine(i) && Column(i) == 0 && source.Slice(tokens[i].Span) is var word && i + 1 < tokens.Length
        && (Items.Contains(word) || Tops.Contains(word) || word == "raw") && (tokens[i + 1].Kind is TokenKind.Name or TokenKind.OpenBrace || word is "every" or "entry" && tokens[i + 1].Kind == TokenKind.OpenParen);

    /// <summary>Whether the open block ends here by its layout, though its brace is missing.</summary>
    bool Outdented => skew > 0 && BeginsLine(at) && (Kind == TokenKind.CloseBrace ? Column(at) < column - 2 : Column(at) < column);

    // ---- tokens and nodes

    TokenKind Kind => tokens[at].Kind;
    TokenKind KindAt(int ahead) => at + ahead < tokens.Length ? tokens[at + ahead].Kind : TokenKind.End;
    string Word => tokens[at].Kind != TokenKind.Name ? "" : tree.Meant.Count > 0 && tree.Meant.TryGetValue(tokens[at].Start, out var meant) ? meant : source.Slice(tokens[at].Span);
    bool Is(string word) => Word == word;
    /// <summary>A module, interface, world or node begins here, so whatever is open has ended.</summary>
    bool StartsRaw => Is("raw") && KindAt(1) == TokenKind.Name && source.Slice(tokens[at + 1].Span) == "module";
    bool StartsTop => StartsRaw || Tops.Contains(Word);

    int Mark() => pending.Count;

    /// <summary>Where the tokens begin that the lexer has refused.</summary>
    readonly HashSet<int> wrong = [];

    /// <summary>The token where what is being read begins to be in question: that of its statement, or of the line that the statement stands in.</summary>
    int Questioned() {
        // A line that stands further in goes on from the one before it. Within a line only what the block has that is open there is in question.
        var first = unit;
        while (first > item && !(BeginsLine(first) && Column(first) <= column) && (BeginsLine(unit) || tokens[first - 1].Kind != TokenKind.OpenBrace)) {
            first--;
        }
        return first;
    }

    /// <summary>Whether the lexer has refused something in what is being read, or behind it in the line: what does not fit there is that mistake.</summary>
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

    /// <summary>Passes over the token here, which is there twice. Of two that close something the opening one may be missing, so what they close is in question.</summary>
    void Drop(bool sure = false) {
        Action<string, Span, string, Edit[]> tell = !sure && Kind is TokenKind.CloseParen or TokenKind.CloseBracket ? Report : Tell;
        tell("S002", tokens[at].Span, $"{Found} is written twice", [new Edit(tokens[at].Span, "")]);
        tree.Doubled.Add(at);
        Take();
    }

    /// <summary>Where a word of the language is written twice, passes over the first.</summary>
    void Once() {
        if (Kind == TokenKind.Name && Again(at + 1) && Reserved.Contains(Word)) {
            Drop();
            unit = at;
        } else if (Kind == TokenKind.Name && Again(at + 1) && KindAt(2) != TokenKind.End && !BeginsLine(at + 2) && KindAt(2) is TokenKind.Name or TokenKind.OpenBrace or TokenKind.OpenParen or TokenKind.Number) {
            Drop();
            unit = at;
        }
    }

    /// <summary>A misspelt word where only some can stand: told once, and read as the nearest of them.</summary>
    bool Slip(string expected, params string[] words) {
        if (Kind != TokenKind.Name || Nearest.To(Word, words) is not { } near) {
            return false;
        }
        if (near != Word) {
            Tell("S004", tokens[at].Span, $"expected {expected} but found {Found}; did you mean '{near}'?", new Edit(tokens[at].Span, near));
            tree.Meant[tokens[at].Start] = near;
        }
        return true;
    }

    void Take() {
        // What the lexer could not read says nothing of what stands beside it.
        if (wrong.Count > 0 && !Lost && (Kind == TokenKind.Unknown || Kind == TokenKind.String) && wrong.Contains(tokens[at].Start)) {
            Lose(Questioned());
        }
        if (wrong.Count > 0 && Kind == TokenKind.Number && wrong.Contains(tokens[at].Start)) {
            tree.Lost.Add(tokens[at].Span);
        }
        if (Kind != TokenKind.End) {
            pending.Add(at++);
        }
    }

    /// <summary>Makes a node of everything since <paramref name="mark"/>.</summary>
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

    /// <summary>What a world's seat gives is said by the input that it is bound to, and nowhere else.</summary>
    void Untyped(string what) {
        if (Kind != TokenKind.Colon) {
            return;
        }
        var from = tokens[at].Start;
        Take();
        Type();
        var said = new Span(from, tokens[at - 1].End);
        Tell("S002", said, $"{what} has no type here: it gives what the input takes that it is bound to", new Edit(said, ""));
    }

    /// <summary>Tells a syntax error after which the parser goes on as surely as before.</summary>
    void Tell(string code, Span span, string problem, params Edit[] fix) {
        if (!Lost) {
            diagnostics.Add(code, source, span, problem, fix);
        }
    }

    /// <summary>Tells a syntax error, and no other until the way is found again.</summary>
    void Report(string code, Span span, string problem, params Edit[] fix) {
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

    /// <summary>The expected token is absent: report it with the insertion that supplies it.</summary>
    void Missing(string expected, string insert) {
        var tight = insert is ")" or "]" or "," or ":" or ">" or ".";
        var place = AfterPrevious;
        Report("S001", Kind == TokenKind.End ? Span.At(place) : tokens[at].Span, $"expected {expected} but found {Found}",
            new Edit(Span.At(place), tight ? insert : " " + insert, Trust: !(tight || insert is "(" or "[" or "{" or "}" or "=" or "->" or ";") ? Trust.Suggestion : Trust.Fix));
    }

    bool Expect(TokenKind kind, string text) {
        if (Kind == kind) {
            // What is no expression has numbers without a type: a rate, a bound, bytes of a budget.
            if (kind == TokenKind.Number && source.Slice(tokens[at].Span) is var number && Lexer.DigitsOf(number) is var digits && digits < number.Length) {
                var behind = new Span(tokens[at].Span.Start + digits, tokens[at].Span.End);
                Tell("L002", behind, $"this number has no type; '{number[digits..]}' goes", new Edit(behind, ""));
            }
            Take();
            if (kind == TokenKind.OpenBrace && Kind == kind && Again(at)) {
                Drop();
                skew--;
            }
            return true;
        }
        // One stray token before the expected one: delete it.
        if (KindAt(1) == kind && Again(at) && Kind is not (TokenKind.Name or TokenKind.Number)) {
            Drop();
            Take();
            return true;
        }
        if (KindAt(1) == kind && Kind is not (TokenKind.End or TokenKind.CloseBrace or TokenKind.Name or TokenKind.Number)) {
            Report("S002", tokens[at].Span, $"{Found} does not belong before '{text}'", new Edit(tokens[at].Span, ""));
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

    /// <summary>A declared name: a direct token of the declaration.</summary>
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
            Report("S003", tokens[at].Span, $"'{Word}' is a word of the language and cannot name {what}", new Edit(tokens[at].Span, Word + "_"));
        }
        Take();
    }

    // ---- files, modules and worlds

    void File() {
        while (Kind != TokenKind.End) {
            Resume(0);
            if (!StartsTop && !Items.Contains(Word) && KindAt(1) == TokenKind.Name && !BeginsLine(at + 1)) {
                Slip("'module', 'interface', 'world' or 'node'", [.. Tops, .. source.Slice(tokens[at + 1].Span) == "module" ? new[] { "raw" } : []]);
            }
            Once();
            if (Is("module") || StartsRaw) {
                Module();
            } else if (Is("world") || Is("node")) {
                Plan(Is("node"));
            } else if (Is("interface")) {
                Interface();
            } else if (Items.Contains(Word)) {
                Report("S004", tokens[at].Span, $"'{Word}' is outside a module", new Edit(Span.At(tokens[at].Start), "module Main\n"));
                var m = Mark();
                ModuleItems();
                Close(m, SyntaxKind.Error);
            } else {
                Skip("'module', 'interface', 'world' or 'node'", Tops, () => StartsTop || Items.Contains(Word));
            }
        }
        pending.Add(at);  // the end token, which holds the last trivia
        var start = tree.Children.Count;
        tree.Children.AddRange(pending);
        tree.Nodes.Add(new Tree.Node(SyntaxKind.File, start, pending.Count, 0, tokens.Length));
    }

    /// <summary>
    /// Skips what starts no item, to the next place <paramref name="stop"/> holds, matching braces. A misspelt word is
    /// replaced by the nearest; anything else is removed.
    /// </summary>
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
            diagnostics.Add("S004", source, first, $"expected {expected} but found {found}" + (near is null ? "" : $"; did you mean '{near}'?"),
                near is null ? new Edit(all, "") : new Edit(first, near));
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

    /// <summary>
    /// <c>interface Os platform { fn name(params) -> type node }</c>: the functions a module that implements it exports, in order.
    /// </summary>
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
                Stray("a function (fn name(...) -> type)");
                Close(f, SyntaxKind.Error);
            }
        }
        Expect(TokenKind.CloseBrace, "}");
        Close(m, SyntaxKind.Interface);
    }

    void ModuleItems() {
        while (Kind != TokenKind.End && !StartsTop) {
            if (!Items.Contains(Word) && BeginsLine(at) && Column(at) == 0 && (KindAt(1) is TokenKind.Name or TokenKind.OpenBrace || KindAt(1) == TokenKind.OpenParen && Nearest.To(Word, ["every"]) is not null) && !BeginsLine(at + 1)) {
                // An export and an import are near to each other, and what follows says which it is.
                var exports = source.Slice(tokens[at + 1].Span) is "const" or "struct" or "enum" or "set" or "state" or "fn" or "positional";
                Slip("an item (input, state, const, tick, pass, fn, ...)", [.. Items.Where(i => i != (exports ? "import" : "export")), .. Tops]);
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
                case "const" or "struct" or "enum" or "set" or "fn" or "positional" or "export":
                    Exportable(m);
                    break;
                case "begin" or "tick" or "migrate" or "example" or "every":
                    var block = Is("begin") ? SyntaxKind.Begin : Is("tick") ? SyntaxKind.Tick : Is("migrate") ? SyntaxKind.Migrate : SyntaxKind.Example;
                    var every = Is("every");
                    Take();
                    if (every) {
                        Parameters();
                    }
                    Block();
                    Close(m, block);
                    break;
                case "foreign":
                    Foreign();
                    break;
                case "cell":
                    Take();
                    DeclaredName("the cell", "context");
                    Close(m, SyntaxKind.Cell);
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
                    // What goes on in the line of an item that ends without a brace was to be a part of it.
                    var goes = !Lost && at > 0 && !BeginsLine(at) && tokens[at - 1].Kind != TokenKind.CloseBrace;
                    Skip("an item (input, state, const, tick, pass, fn, ...)", [.. Items, .. Tops], () => Items.Contains(Word) || StartsTop);
                    if (goes) {
                        lostFrom = Math.Min(lostFrom, tokens[item].Start);
                    }
                    if (Kind == TokenKind.CloseBrace) {
                        Stray("an item");
                    }
                    break;
            }
        }
    }

    /// <summary>What another module may name, when <c>export</c> stands before it: a constant, a struct, an enum, a set or a function.</summary>
    void Exportable(int m) {
        if (Is("export")) {
            Take();
            if (KindAt(1) == TokenKind.Name && !BeginsLine(at + 1) && Word is not ("const" or "struct" or "enum" or "set" or "state" or "fn" or "positional") && !Again(at)) {
                Slip("what is exported", "const", "struct", "enum", "set", "state", "fn", "positional");
            }
        }
        switch (Word) {
            case "const":
                Take();
                DeclaredName("the constant", "value");
                Expect(TokenKind.Colon, ":");
                Type();
                Expect(TokenKind.Assign, "=");
                Expression();
                Close(m, SyntaxKind.Constant);
                break;
            case "struct":
                Fields(m, state: false);
                break;
            case "enum" or "set":
                Enum(m);
                break;
            case "state":
                Fields(m, state: true);
                break;
            default:
                Fn("the function", "f");
                Parameters();
                Result();
                if (StartsWhere) {
                    Where();
                }
                Block();
                Close(m, SyntaxKind.Function);
                break;
        }
    }

    /// <summary>Not a word that is reserved: only where a function's result has ended, and before a name, is it this.</summary>
    bool StartsWhere => Is("where") && KindAt(1) == TokenKind.Name;

    /// <summary><c>where T in whole</c>, or <c>where T in u32, u64</c>: the types that a call may choose for T.</summary>
    void Where() {
        var m = Mark();
        Take();
        DeclaredName("the type", "T");
        Keyword("in");
        NameList("a type or a group of them");
        Close(m, SyntaxKind.Where);
    }

    /// <summary><c>fn name</c>, or <c>positional fn name</c> of one that is called by its arguments' places.</summary>
    void Fn(string what, string example) {
        if (Is("positional")) {
            Take();
        }
        Keyword("fn");
        DeclaredName(what, example);
    }

    /// <summary><c>retired a, b</c>: names that were fields or members here and are never used again.</summary>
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

    /// <summary><c>from a, b</c>: the earlier names of what stands before it. What is itself named <c>from</c> has a colon or a number after it.</summary>
    void Lineage(string what, bool brackets = false) {
        if (!Is("from") || KindAt(1) is TokenKind.Colon or TokenKind.Assign) {
            return;
        }
        var l = Mark();
        Take();
        NameList(what, brackets);
        Close(l, SyntaxKind.Lineage);
    }

    /// <summary>Names with commas between; where an enum's values go, each may have empty brackets: the name without what it held.</summary>
    void NameList(string what, bool brackets = false) {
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
        } while (Accept(TokenKind.Comma));
    }

    /// <summary>One token that starts nothing here: remove it.</summary>
    void Stray(string expected) {
        Report("S002", tokens[at].Span, $"expected {expected} but found {Found}", new Edit(tokens[at].Span, ""));
        var m = Mark();
        Take();
        Close(m, SyntaxKind.Error);
    }

    /// <summary>An item's word where a block continues: the block's closing brace is missing.</summary>
    bool StartsItem() => Kind == TokenKind.Name && (Items.Contains(Word) || StartsTop)
        && (KindAt(1) == TokenKind.Name && Word is not ("example" or "every") || KindAt(1) == TokenKind.OpenBrace && Word is "state" or "begin" or "tick" or "migrate" or "example") || BeginsItem(at);

    void Fields(int m, bool state) {
        Take();
        if (!state) DeclaredName("the struct", "Record");
        var what = state ? "field" : "member";
        Expect(TokenKind.OpenBrace, "{");
        while (Kind is not (TokenKind.End or TokenKind.CloseBrace) && !(OnNewLine && StartsItem())) {
            Resume(2);
            if (Retired($"a retired {what}")) continue;
            if (Kind != TokenKind.Name) {
                Stray(state ? "a field (name: type = default)" : "a member (name: type, or name: type = default)");
                continue;
            }
            var f = Mark();
            DeclaredName($"the {what}", what);
            Expect(TokenKind.Colon, ":");
            Type();
            if (Accept(TokenKind.Assign)) Expression();
            Lineage($"the {what}'s earlier name");
            Close(f, state ? SyntaxKind.Field : SyntaxKind.Member);
        }
        Expect(TokenKind.CloseBrace, "}");
        Close(m, state ? SyntaxKind.State : SyntaxKind.Struct);
    }

    /// <summary><c>enum Phase: u32 { idle = 0 busy = 1 from active retired gone = 2 }</c>, and a <c>set</c> of bits the same way.</summary>
    void Enum(int m) {
        var set = Is("set");
        Take();
        DeclaredName("the enum", "Kind");
        if (set ? Expect(TokenKind.Colon, ":") : Accept(TokenKind.Colon)) {
            Type();
        }
        Expect(TokenKind.OpenBrace, "{");
        // A name may be an item's word, and another name follows it: an item begins a line, and goes on in it.
        while (Kind is not (TokenKind.End or TokenKind.CloseBrace) && !(OnNewLine && StartsItem() && !BeginsLine(at + 1))) {
            if (Kind != TokenKind.Name) {
                Stray("a value (name = number)");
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

    void Parameters() {
        var m = Mark();
        if (!Expect(TokenKind.OpenParen, "(")) {
            if (Kind != TokenKind.Colon) {
                Close(m, SyntaxKind.Parameters);
                return;
            }
            // The first parameter's name has become a part of the function's.
            Take();
            Type();
            Accept(TokenKind.Comma);
        }
        while (Kind is not (TokenKind.End or TokenKind.CloseParen or TokenKind.OpenBrace)) {
            if (Accept(TokenKind.Ellipsis)) {
                break;
            }
            if (Kind != TokenKind.Name) {
                Stray("a parameter (name: type)");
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
        if (Kind == TokenKind.CloseParen && Again(at)) {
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
        DeclaredName("the calling convention (win64, sysv or puck)", "win64");
        Accept(TokenKind.String);
        Expect(TokenKind.OpenBrace, "{");
        while (Kind != TokenKind.End && (Kind != TokenKind.CloseBrace || Lost && Column(at) > 0)) {
            if (!Is("fn") && !Is("positional")) {
                if (StartsItem()) {
                    break;
                }
                if (KindAt(1) == TokenKind.Name && Slip("a foreign function (fn Name(...) -> type)", "fn", "positional")) {
                    continue;
                }
                Stray("a foreign function (fn Name(...) -> type)");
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
        DeclaredName("the pass's kind", "graphics");
        Arguments();
        Expect(TokenKind.OpenBrace, "{");
        while (Kind is not (TokenKind.End or TokenKind.CloseBrace) && !StartsItem()) {
            var p = Mark();
            Resume(column = 2);
            Once();
            if (Word is not ("vertex" or "fragment" or "draw") && KindAt(1) is TokenKind.OpenParen or TokenKind.Arrow or TokenKind.Number) {
                Slip("vertex, fragment or draw", "vertex", "fragment", "draw");
            }
            switch (Word) {
                case "vertex" or "fragment":
                    var kind = Is("vertex") ? SyntaxKind.Vertex : SyntaxKind.Fragment;
                    Take();
                    if (Kind == TokenKind.OpenParen || kind == SyntaxKind.Vertex) {
                        Parameters();
                    }
                    Expect(TokenKind.Arrow, "->");
                    if (kind == SyntaxKind.Vertex && Accept(TokenKind.OpenParen)) {
                        DeclaredName("the vertex's place", "position");
                        while (Accept(TokenKind.Comma) && Kind != TokenKind.CloseParen) {
                            var given = Mark();
                            DeclaredName("what the fragment takes", "ink");
                            Expect(TokenKind.Colon, ":");
                            Type();
                            Close(given, SyntaxKind.Parameter);
                        }
                        Expect(TokenKind.CloseParen, ")");
                    } else if (Accept(TokenKind.OpenParen)) {
                        DeclaredName("the fragment's colour", "color0");
                        Expect(TokenKind.Comma, ",");
                        DeclaredName("the fragment's place", "position");
                        Expect(TokenKind.CloseParen, ")");
                    } else {
                        DeclaredName("the stage's output", kind == SyntaxKind.Vertex ? "position" : "color0");
                    }
                    Block();
                    Close(p, kind);
                    Extra();
                    break;
                case "draw":
                    Take();
                    Expression();
                    if (Accept(TokenKind.Comma)) {
                        DeclaredName("how many of it", "instances");
                        Expect(TokenKind.Assign, "=");
                        Expression();
                    }
                    Close(p, SyntaxKind.Draw);
                    break;
                default:
                    Skip("vertex, fragment or draw", ["vertex", "fragment", "draw"], () => Word is "vertex" or "fragment" or "draw" || StartsItem());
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
                Slip($"{string.Join(", ", items)} or an instance", items);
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
                    Close(p, SyntaxKind.Export);
                    break;
                case "budget":
                    Budget();
                    break;
                default:
                    if (StartsInstance) {
                        Instance();
                    } else {
                        Skip($"{string.Join(", ", items)} or an instance", items, () => items.Contains(Word) || StartsTop || StartsInstance);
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
                Stray("a budget (name amount unit)");
                continue;
            }
            var b = Mark();
            DeclaredName("the budget", "cpu");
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
                Expression();
                Expect(TokenKind.CloseBracket, "]");
                Close(m, SyntaxKind.ArrayType);
            }
        } else if (Accept(TokenKind.Ampersand)) {
            Type();
            Close(m, SyntaxKind.ReferenceType);
        } else if (Kind != TokenKind.Name || Reserved.Contains(Word)) {
            Missing("a type", "fixed64");
            Close(m, SyntaxKind.Missing);
        } else {
            var beside = Checker.Beside.Contains(Word);
            Take();
            if (beside && Accept(TokenKind.OpenParen)) {
                // unit(T)x2: a type that stands beside another, and a vector of it.
                Type();
                Expect(TokenKind.CloseParen, ")");
                if (Kind == TokenKind.Name && Word is "x2" or "x3" or "x4") {
                    Take();
                }
            } else if (Accept(TokenKind.Dot)) {
                DeclaredName("the module's type", "Type");
            } else if (Accept(TokenKind.Less)) {
                do {
                    if (Kind == TokenKind.Number) {
                        var n = Mark();
                        Take();
                        Close(n, SyntaxKind.Number);
                    } else {
                        Type();
                    }
                } while (Accept(TokenKind.Comma));
                Expect(TokenKind.Greater, ">");
            }
            Close(m, SyntaxKind.NamedType);
            if (!counter && Is("in")) {
                Take();
                var lower = Kind is not (TokenKind.Range or TokenKind.Inclusive);
                if (lower) Expression();
                var inclusive = Accept(TokenKind.Inclusive);
                if (!inclusive) Expect(TokenKind.Range, "..");
                if (!lower || inclusive || StartsExpression && !StartsWhere && !(Kind == TokenKind.Name && KindAt(1) == TokenKind.Colon)) Expression();
                Close(m, SyntaxKind.RangedType);
            }
        }
        if (Accept(TokenKind.Question)) {
            Close(m, SyntaxKind.MaybeType);
        }
        depth--;
    }

    // ---- statements

    /// <summary><c>bound N</c>, and what happens where that is not enough.</summary>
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
                lostFrom = AfterPrevious;  // the line before it was read as it stands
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

    /// <summary>A brace too many, after which the block goes on by its layout, closes nothing.</summary>
    void Extra() {
        if (Kind == TokenKind.CloseBrace && skew < 0 && column > 0 && KindAt(1) is not (TokenKind.End or TokenKind.CloseBrace) && BeginsLine(at + 1) && Column(at + 1) >= column && !BeginsItem(at + 1)) {
            skew++;
            Report("S002", tokens[at].Span, "this brace closes a block that goes on", new Edit(tokens[at].Span, ""));
            var m = Mark();
            Take();
            Close(m, SyntaxKind.Error);
        }
    }

    /// <summary>Whether a name stands once in the source: one that something has stands where it is declared and where it is used.</summary>
    bool IsAlone(int token) {
        var name = source.Text.AsSpan(tokens[token].Start, tokens[token].Length);
        foreach (var t in tokens) {
            if (t.Kind == TokenKind.Name && t.Start != tokens[token].Start && t.Length == name.Length && source.Text.AsSpan(t.Start, t.Length).SequenceEqual(name)) {
                return false;
            }
        }
        return true;
    }

    /// <summary>The word that a statement here was meant to begin with, by what stands after it: <c>llet x = 1</c>, <c>retrun x</c>.</summary>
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

    /// <summary>Whether the parser was lost in the line that it stands in, so that nothing in it, a brace neither, means what it says. <paramref name="line"/>: the block stands in it whole.</summary>
    bool Astray(bool line) => Lost && !line && !BeginsLine(at);

    /// <summary>Passes over the rest of a line. What it opens at its end is read as the block that it is, so that a mistake in it is told.</summary>
    void Rest() {
        var m = Mark();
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
    }

    void EndBlock() {
        if (!Outdented) {
            Expect(TokenKind.CloseBrace, "}");
            return;
        }
        var lost = Lost;
        Missing("'}'", "}");
        if (!lost) {
            lostFrom = AfterPrevious;  // all in it was read as it stands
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
                } else {
                    Report("S005", tokens[at].Span, "a while loop states the most times it runs, with 'bound'; one that runs as long as the program is 'unbounded'", new Edit(Span.At(AfterPrevious), " bound 64"));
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
                    Given();
                }
                Close(m, SyntaxKind.Return);
                if (Kind is not (TokenKind.CloseBrace or TokenKind.End) && !BeginsLine(at)) {
                    Muddle(began);
                }
                break;
            // A function may have this name, so the word alone is the statement.
            case "discard" when KindAt(1) != TokenKind.OpenParen:
                Take();
                Close(m, SyntaxKind.Discard);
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
                EndStatement(m);
                // A value that nothing takes, with more in its line before or behind it, is a part of what was meant there.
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

    /// <summary>Whether a statement is a value alone, and no call.</summary>
    bool Valued(int node) => node < 0 && tree.Nodes[~node] is { Kind: SyntaxKind.Call } n && tree.Children[n.Children + n.Count - 1] is < 0 and var of && tree.Nodes[~of].Kind != SyntaxKind.Invoke;

    void Muddle(int began) {
        var (from, to) = (began, at);
        while (from > 0 && !BeginsLine(from)) { from--; }
        while (to + 1 < tokens.Length && !BeginsLine(to + 1)) { to++; }
        var place = new Span(tokens[from].Start, tokens[to].End);
        if (!tree.Muddled.Contains(place)) {
            tree.Muddled.Add(place);
        }
    }

    /// <summary><c>let x = value</c> or <c>var x = value</c>; what it does where the value is not there follows unless an <c>if</c> asks that.</summary>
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

    /// <summary>A value, and what is taken where a call gives none: <c>below(at) else above(at)</c>.</summary>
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

    /// <summary><c>for i in a..b</c>.</summary>
    void Counted() {
        Take();
        DeclaredName("the loop's counter", "i");
        if (Accept(TokenKind.Colon)) {
            Type(counter: true);
        }
        Keyword("in");
        Expression();
        if (!Accept(TokenKind.Inclusive)) Expect(TokenKind.Range, "..");
        Expression();
    }

    /// <summary>After an expression at a statement's start: an assignment, a block's value, or a call.</summary>
    void EndStatement(int m) {
        if (Accept(TokenKind.Assign)) {
            Given();
            Failing();
            Close(m, SyntaxKind.Assign);
        } else {
            Close(m, Kind == TokenKind.CloseBrace ? SyntaxKind.Value : SyntaxKind.Call);
        }
    }

    /// <summary>What a <c>let</c>, a <c>var</c> or an assignment does where its value is not there: <c>else { return none }</c> (spec/lang.md §11).</summary>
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

    /// <summary><c>match x { a, b { ... } c { ... } else { ... } }</c>: an arm begins with names of the enum, bare as a struct's members are.</summary>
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
                    NameList("a value of the enum");
                    if (Kind == TokenKind.OpenParen) {
                        // What the name holds, under a name that the arm gives it.
                        var b = Mark();
                        Take();
                        DeclaredName("what it holds", "value");
                        Expect(TokenKind.CloseParen, ")");
                        Close(b, SyntaxKind.Bindings);
                    }
                    Block();
                    Close(a, SyntaxKind.Arm);
                    Extra();
                } else {
                    Stray("a name of the enum, or else");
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

    /// <summary>The token the outermost expression being read began at, or -1 outside one.</summary>
    int expressionStart = -1;

    /// <summary>Refuses nesting no stack should follow; the fix cuts the whole expression (or statement) that holds it.</summary>
    void TooDeep() {
        var m = Mark();
        var from = expressionStart < 0 ? at : expressionStart;
        int End(int i) {
            var level = 0;
            do {
                level += tokens[i].Kind is TokenKind.OpenParen or TokenKind.OpenBrace or TokenKind.OpenBracket ? 1 : tokens[i].Kind is TokenKind.CloseParen or TokenKind.CloseBrace or TokenKind.CloseBracket ? -1 : 0;
                i++;
            } while (tokens[i].Kind != TokenKind.End && (level > 0 || tokens[i].Kind is not (TokenKind.CloseParen or TokenKind.CloseBrace or TokenKind.CloseBracket or TokenKind.Comma)));
            return i;
        }
        var span = new Span(tokens[from].Start, tokens[End(from) - 1].End);
        Report("S006", tokens[at].Span, $"this is nested more than {MaxDepth} deep; name a part with 'let'", new Edit(span, expressionStart < 0 ? "" : "0"));
        for (var end = End(at); at < end;) {
            Take();
        }
        Close(m, SyntaxKind.Error);
    }

    /// <summary>Passes over a sign before a value that is there twice.</summary>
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

    /// <summary>The precedence of the comparisons.</summary>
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

    /// <summary>
    /// Whether an operand of one operator has another at its top and no parentheses: <c>and</c> in <c>or</c>, and arithmetic or another of them in the
    /// bitwise operators and the shifts. Languages read these in different orders, and readers with them.
    /// </summary>
    static bool Unclear(int op, int operand) => operand != 0 && operand != op && (op >> 8) switch { 1 => operand >> 8 == 2, >= 5 and <= 8 => operand >> 8 >= 5, _ => false };

    /// <summary>The operands without parentheses in the statement being read. They are told once it is read, unless it has an error.</summary>
    readonly List<Span> unclear = [];
    void Parenthesized(Span operand) => unclear.Add(operand);
    void Clear() {
        if (!Lost && Kind != TokenKind.End && !BeginsLine(at)) {
            return;  // what follows in the line may say that it was read wrong
        }
        if (!Lost) unclear.ForEach(Told);
        unclear.Clear();
    }
    void Told(Span operand) =>
        diagnostics.Rewrite("S010", source, operand, "parentheses say which of two operators comes first", new Edit(Span.At(operand.Start), "("), new Edit(Span.At(operand.End), ")"));

    /// <summary>Reads operators of at least this precedence, and gives the last one it took, which is at the top: its precedence and its token; 0 for a value without one.</summary>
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
                Tell("S007", both, $"write '{word}', not '{source.Slice(both)}'", new Edit(both, $" {word} ", Trust: Trust.Fix));
                Take();
            }
            if (p == Compares) {
                if (compared) {
                    Report("S008", tokens[at].Span, "comparisons do not chain; join two with 'and'", new Edit(Span.At(tokens[at].Start), $"and {source.Slice(right)} "));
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

    /// <summary>Whether the token stands on a later line than the one before it.</summary>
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

    /// <summary>
    /// A value and what follows it. Only a name is called, and its '(' stands on its line: a '(' on the next line begins
    /// the next value, as a vertex block's last line does.
    /// </summary>
    void Postfix() {
        var m = Mark();
        var callable = Kind == TokenKind.Name;
        var beside = false;
        var claim = Is("claim");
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
                // .shelf: a name of the enum that is known here.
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
                        Expression();
                    } while (Accept(TokenKind.Comma) && Kind != TokenKind.CloseParen);
                }
                Expect(TokenKind.CloseParen, ")");
                Close(m, SyntaxKind.Group);
                break;
            case TokenKind.OpenBracket when StartsType:
                // [Pair; n](v), and stack([u8; 64]): a type where a value stands, to make one or to be named.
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
                    Missing("a member's name", "x");
                }
                callable = true;
                Close(m, SyntaxKind.Select);
            } else if (Kind == TokenKind.OpenParen && callable && !OnNewLine) {
                Arguments(claim);
                Close(m, SyntaxKind.Invoke);
                // wide(T)(x): the type that a name gives converts as a type's name does.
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

    /// <summary><c>(a, name = b)</c>, for calls, struct values, instances and a pass's settings.</summary>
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
            Expression();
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
