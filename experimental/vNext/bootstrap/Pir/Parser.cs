using System.Globalization;
using Puck.Formats;

namespace Puck.Pir;

/// <summary>Parses PIR text format into IR records. Comments start with <c>#</c> and run to end of line.</summary>
public sealed class Parser {
    enum T { Word, Value, Func, Number, Punct, Text, End }

    readonly record struct Token(T Kind, string Text, int Line, int Column);

    readonly List<Token> tokens = [];
    int at;
    // Active SSA value scopes (innermost region last) for use validation (PIR03).
    readonly List<Dictionary<string, Value>> scopes = [];
    readonly HashSet<string> defined = new(StringComparer.Ordinal);
    readonly Dictionary<string, PushBlock> pushBlocks = new(StringComparer.Ordinal);
    readonly Dictionary<string, (Seq<PType> Params, Seq<PType> Results)> signatures = new(StringComparer.Ordinal);
    string? currentPush;

    Parser(string text) => Lex(text);

    public static Module Parse(string text) => new Parser(text).Module();

    void Lex(string s) {
        int line = 1, col = 1, i = 0;
        while (i < s.Length) {
            var c = s[i];
            if (c == '\n') { line++; col = 1; i++; continue; }
            if (c is ' ' or '\t' or '\r') { i++; col++; continue; }
            if (c == '#') { while (i < s.Length && s[i] != '\n') { i++; } continue; }
            var start = i;
            var startCol = col;
            T kind;
            if (c is '%' or '@') {
                i++;
                while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] is '_' or '.' or '\'')) { i++; }
                kind = c == '%' ? T.Value : T.Func;
            } else if (char.IsAsciiDigit(c) || (c == '-' && i + 1 < s.Length && (char.IsAsciiDigit(s[i + 1]) || s[i + 1] == 'i'))) {
                i++;
                if (c == '-' && s[i] == 'i') {
                    while (i < s.Length && char.IsAsciiLetter(s[i])) { i++; }
                } else {
                    while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] == '.' || s[i] is 'e' or 'E' || ((s[i] is '+' or '-') && s[i - 1] is 'e' or 'E'))) { i++; }
                }
                kind = T.Number;
            } else if (char.IsAsciiLetter(c) || c == '_') {
                while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] == '_')) { i++; }
                kind = T.Word;
            } else if (c == '"') {
                i++;
                while (i < s.Length && s[i] is not ('"' or '\n')) { i++; }
                if (i == s.Length || s[i] == '\n') {
                    throw Bad(line, col, "a closing `\"`", "end of line");
                }
                i++;
                kind = T.Text;
            } else if (c == '-' && i + 1 < s.Length && s[i + 1] == '>') {
                i += 2;
                kind = T.Punct;
            } else if (c == '.' && i + 2 < s.Length && s[i + 1] == '.' && s[i + 2] == '.') {
                i += 3;
                kind = T.Punct;
            } else if ("(){}<>[],:=+.".Contains(c)) {
                i++;
                kind = T.Punct;
            } else {
                throw Bad(line, col, "a token", c.ToString());
            }
            tokens.Add(new Token(kind, s[start..i], line, startCol));
            col += i - start;
        }
        tokens.Add(new Token(T.End, "end of text", line, col));
    }

    static Refusal Bad(int line, int col, string expected, string found) =>
        new("PIR01", $"Line {line}, column {col} in PIR expected {expected}, found `{found}`");

    Token Peek => tokens[at];
    Refusal Expected(string what) => Bad(Peek.Line, Peek.Column, what, Peek.Text);

    Token Take(T kind, string what) {
        if (Peek.Kind != kind) {
            throw Expected(what);
        }
        return tokens[at++];
    }

    void Expect(string text) {
        if (Peek.Text != text || Peek.Kind is T.Value or T.Func or T.Number) {
            throw Expected($"'{text}'");
        }
        at++;
    }

    bool Accept(string text) {
        if (Peek.Text == text && Peek.Kind is T.Word or T.Punct) {
            at++;
            return true;
        }
        return false;
    }

    int Int(string what) {
        var t = Take(T.Number, what);
        if (!int.TryParse(t.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)) {
            throw Bad(t.Line, t.Column, what, t.Text);
        }
        return n;
    }

    /// <summary>Takes the bytes that a parameter says lie behind its pointer, or the shape of what lies there while a type of it is open, or gives 0.</summary>
    (int Bytes, Shape? Of) Held(PType of) => of != PType.Ptr ? (0, null) : Accept("of") ? (0, Shape()) : (Peek.Kind == T.Number ? Int("the bytes behind it") : 0, null);

    /// <summary>Takes the length that the bytes behind a pointer count for, if one is named.</summary>
    Token? Times() => Accept("by") ? Take(T.Value, "a length, %name") : null;

    Module Module() {
        Expect("module");
        var name = Take(T.Word, "the module's name").Text;
        var pushes = new List<PushBlock>();
        var functions = new List<Function>();
        var tables = new List<Table>();
        var cells = new List<string>();
        var externals = new List<External>();
        // Pre-scan signatures and tables so instructions can reference forward declarations.
        var save = at;
        while (Peek.Kind != T.End) {
            if (Peek is { Kind: T.Word, Text: "table" } && tokens[at + 1].Kind == T.Func) {
                at++;
                var t = Table();
                tableTypes.TryAdd(t.Name, t.Element);
                continue;
            }
            if (Peek is { Kind: T.Word, Text: "fn" }) {
                at++;
                var fname = Take(T.Func, "a function name, @name").Text[1..];
                Expect("(");
                var ps = new List<PType>();
                while (!Accept(")")) {
                    if (ps.Count > 0) { Expect(","); }
                    Take(T.Value, "a parameter, %name");
                    Expect(":");
                    ps.Add(Type());
                    Held(ps[^1]);
                    Times();
                    SkipBinding();
                }
                Expect("->");
                var rs = ResultTypes(out _);
                signatures.TryAdd(fname, (ps.ToArray(), rs.ToArray()));
            }
            at++;
        }
        at = save;
        while (Peek.Kind != T.End) {
            if (Peek.Text == "push") {
                var p = Push();
                pushBlocks[p.Name] = p;
                pushes.Add(p);
            } else if (Peek.Text == "fn") {
                functions.Add(Function());
            } else if (Accept("table")) {
                tables.Add(Table());
            } else if (Accept("cell")) {
                cells.Add(Take(T.Func, "a cell's name, @name").Text[1..]);
            } else if (Accept("extern")) {
                externals.Add(External());
            } else {
                throw Expected("`push`, `table`, `cell`, `extern` or `fn`");
            }
        }
        return new Module(name, pushes.ToArray(), functions.ToArray()) { Tables = tables.ToArray(), Cells = cells.ToArray(), Externals = externals.ToArray() };
    }

    /// <summary>Maps each table name to its element type for typing <c>lookup</c> results.</summary>
    readonly Dictionary<string, PType> tableTypes = new(StringComparer.Ordinal);

    Table Table() {
        var name = Take(T.Func, "a table's name, @name").Text[1..];
        var element = Type();
        Expect("[");
        var values = new List<UInt128>();
        while (!Accept("]")) {
            if (values.Count > 0) { Expect(","); }
            values.Add(Literal(element));
        }
        return new Table(name, element, values.ToArray());
    }

    Convention Convention() {
        var t = Take(T.Word, "a convention (puck, win64, sysv, c)");
        return t.Text switch { "puck" => Formats.Convention.Puck, "win64" => Formats.Convention.Win64, "sysv" => Formats.Convention.SysV, "c" => Formats.Convention.C, _ => throw Bad(t.Line, t.Column, "a calling convention (`puck`, `win64`, `sysv` or `c`)", t.Text) };
    }

    Effect EffectName() {
        var et = Take(T.Word, "an effect (pure, sim, floats, present, gpu, node)");
        return Enum.TryParse<Effect>(et.Text, true, out var e) && e.ToString().ToLowerInvariant() == et.Text ? e : throw Bad(et.Line, et.Column, "an effect (`pure`, `sim`, `floats`, `present`, `gpu` or `node`)", et.Text);
    }

    External External() {
        var name = Take(T.Func, "an external's name, @name").Text[1..];
        var convention = Convention();
        var library = Take(T.Text, "a library or module, in quotes").Text[1..^1];
        var symbol = Take(T.Text, "a symbol or export, in quotes").Text[1..^1];
        var version = Accept("version") ? Take(T.Text, "a symbol version, in quotes").Text[1..^1] : null;
        Expect("(");
        var ps = new List<PType>();
        var variadic = false;
        while (!Accept(")")) {
            if (ps.Count > 0) { Expect(","); }
            if (Accept("...")) {
                variadic = true;
                Expect(")");
                break;
            }
            ps.Add(Type());
        }
        Expect("->");
        var rs = ResultTypes(out _);
        Expect("effect");
        return new External(name, convention, library, symbol, version, ps.ToArray(), rs.ToArray(), variadic, EffectName());
    }

    void SkipBinding() {
        if (Peek.Kind == T.Func) {
            at++;
            if (Accept("(")) {
                Int("a location");
                Expect(")");
            }
        }
    }

    Binding? Binding() {
        if (Peek.Kind != T.Func) {
            return null;
        }
        var name = tokens[at++].Text[1..];
        if (Accept("(")) {
            var n = Int("a location number");
            Expect(")");
            return new Binding(name, n);
        }
        return new Binding(name);
    }

    List<PType> ResultTypes(out List<Binding?> bindings) {
        Expect("(");
        var rs = new List<PType>();
        bindings = [];
        while (!Accept(")")) {
            if (rs.Count > 0) { Expect(","); }
            rs.Add(Type());
            bindings.Add(Binding());
        }
        return rs;
    }

    PType Type() {
        var t = Take(T.Word, "a type");
        if (t.Text is "u8x32" or "u16x16" or "u32x8") {
            return PType.Full(t.Text switch { "u8x32" => Kind.U8, "u16x16" => Kind.U16, _ => Kind.U32 });
        }
        if (t.Text.StartsWith("open", StringComparison.Ordinal) && int.TryParse(t.Text.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var open)) return PType.Open(open);
        return Kinds.Parse(t.Text) is ({ IsWide: false } kind, var lanes) ? new PType(kind, lanes) : throw Bad(t.Line, t.Column, $"a scalar ({string.Join(", ", Enum.GetValues<Kind>().Where(k => !k.IsWide).Select(k => k.Name))}) or a non-pointer vector (`x2`, `x3`, `x4`)", t.Text);
    }

    /// <summary>Parses a shape: <c>u32</c>, <c>[open0, 4]</c> or <c>{open0, u32}</c>, which may say its least alignment.</summary>
    Shape Shape() {
        if (Accept("[")) {
            var each = Shape();
            Expect(",");
            var count = Int("a number of elements");
            Expect("]");
            return new Shape.Many(each, count);
        }
        if (!Accept("{")) return new Shape.Leaf(Type());
        var parts = new List<Shape>();
        while (!Accept("}")) {
            if (parts.Count > 0) { Expect(","); }
            parts.Add(Shape());
        }
        return new Shape.Parts(parts.ToArray(), Accept("align") ? Int("an alignment in bytes") : 1);
    }

    Seq<Distance> Past() {
        var steps = new List<Distance>();
        while (Accept("past")) {
            var part = Accept("part");
            var nth = Int("a number of parts or elements");
            Expect("of");
            steps.Add(new Distance(Shape(), nth, part));
        }
        return steps.ToArray();
    }

    PushBlock Push() {
        Expect("push");
        var name = Take(T.Word, "the push block's name").Text;
        Expect("size");
        var size = Int("the push block's size");
        Expect("{");
        var members = new List<PushMember>();
        while (!Accept("}")) {
            var off = Int("a member's offset");
            var m = Take(T.Word, "a member's name").Text;
            Expect(":");
            members.Add(new PushMember(off, m, Type()));
        }
        return new PushBlock(name, size, members.ToArray());
    }

    Function Function() {
        Expect("fn");
        var name = Take(T.Func, "a function name, @name").Text[1..];
        defined.Clear();
        scopes.Clear();
        scopes.Add([]);
        Expect("(");
        var ps = new List<Value>();
        var pb = new List<Binding?>();
        var holds = new List<(int Bytes, Shape? Of, Token? Times)>();
        while (!Accept(")")) {
            if (ps.Count > 0) { Expect(","); }
            var v = Take(T.Value, "a parameter, %name");
            Expect(":");
            var value = Define(v, Type());
            ps.Add(value);
            var (bytes, of) = Held(value.Type);
            holds.Add((bytes, of, Times()));
            pb.Add(Binding());
        }
        Expect("->");
        var rs = ResultTypes(out var rb);
        Expect("effect");
        var effect = EffectName();
        var stage = Stage.None;
        var local = new List<int>();
        if (Accept("stage")) {
            var st = Take(T.Word, "a stage (vertex, fragment, compute)");
            stage = st.Text switch { "vertex" => Stage.Vertex, "fragment" => Stage.Fragment, "compute" => Stage.Compute, _ => throw Bad(st.Line, st.Column, "a stage (vertex, fragment, compute)", st.Text) };
            if (stage == Stage.Compute) {
                Expect("local");
                Expect("(");
                local.Add(Int("a workgroup size"));
                Expect(",");
                local.Add(Int("a workgroup size"));
                Expect(",");
                local.Add(Int("a workgroup size"));
                Expect(")");
            }
        }
        string? push = null;
        if (Accept("push")) {
            push = Take(T.Word, "a push block's name").Text;
        }
        currentPush = push;
        var inbound = Accept("inbound") ? Convention() : Formats.Convention.Puck;
        var depth = Accept("depth") ? (uint)Math.Max(1, Int("the most calls open at once")) : 0;
        var counted = depth > 0 && Accept("counted");
        var calls = 0UL;
        if (depth > 0) {
            Expect("calls");
            var most = Take(T.Number, "the most calls in all");
            if (!ulong.TryParse(most.Text, NumberStyles.None, CultureInfo.InvariantCulture, out calls) || calls == 0) throw Bad(most.Line, most.Column, "the most calls in all", most.Text);
        }
        var takes = new List<Opening>();
        if (Accept("takes")) {
            do {
                if (Accept("type")) {
                    takes.Add(new AnyType(Take(T.Func, "a type left open, @name").Text[1..]));
                    continue;
                }
                Expect("call");
                var called = Take(T.Func, "a behaviour, @name").Text[1..];
                Expect("(");
                var types = new List<PType>();
                while (!Accept(")")) {
                    if (types.Count > 0) { Expect(","); }
                    types.Add(Type());
                }
                Expect("->");
                takes.Add(new Behaviour(called, types.ToArray(), ResultTypes(out _).ToArray()));
            } while (Accept(","));
        }
        Expect("{");
        var body = Body();
        return new Function(name, pb.ToArray(), rs.ToArray(), rb.ToArray(), effect, stage, push, new Region(ps.ToArray(), body), local.ToArray()) { Inbound = inbound, Depth = depth, Counted = counted, Calls = calls, Takes = takes.ToArray(), Holds = holds.Exists(h => h.Bytes > 0 || h.Times is not null) ? holds.Select(h => new Extent(h.Bytes, h.Times is { } n ? ps.Find(p => p.Name == n.Text[1..]) ?? throw Bad(n.Line, n.Column, "a parameter of this function", n.Text) : null)).ToArray() : [], Behind = holds.Exists(h => h.Of is not null) ? holds.Select(h => h.Of).ToArray() : [] };
    }

    Value Define(Token t, PType type) {
        var name = t.Text[1..];
        if (!defined.Add(name)) {
            throw new Refusal("PIR02", $"Line {t.Line}: SSA value `%{name}` is defined more than once in this function. Rename one definition.");
        }
        var v = new Value(name, type);
        scopes[^1][name] = v;
        return v;
    }

    Value Use(string what = "a value, %name") {
        var t = Take(T.Value, what);
        var name = t.Text[1..];
        for (var i = scopes.Count - 1; i >= 0; i--) {
            if (scopes[i].TryGetValue(name, out var v)) {
                return v;
            }
        }
        throw new Refusal("PIR03", $"Line {t.Line}: SSA value `%{name}` is not defined on any enclosing path. Define it before use in this or an enclosing region.");
    }

    /// <summary>Parses region instructions up to and including the closing <c>}</c>.</summary>
    Seq<Instr> Body() {
        var body = new List<Instr>();
        while (!Accept("}")) {
            body.Add(Instr());
        }
        return body.ToArray();
    }

    Seq<Instr> Region(IEnumerable<(Token Name, PType Type)> parameters, out Seq<Value> values) {
        scopes.Add([]);
        values = parameters.Select(p => Define(p.Name, p.Type)).ToArray();
        Expect("{");
        var body = Body();
        scopes.RemoveAt(scopes.Count - 1);
        return body;
    }

    Instr Instr() {
        var results = new List<Token>();
        if (Peek.Kind == T.Value) {
            results.Add(tokens[at++]);
            while (Accept(",")) {
                results.Add(Take(T.Value, "a result, %name"));
            }
            Expect("=");
        }
        var op = Take(T.Word, "an operation");
        var r = results.Count > 0 ? results[0] : default;
        Value One(PType type) {
            if (results.Count != 1) {
                throw Bad(op.Line, op.Column, $"one result for `{op.Text}`", $"result count `{results.Count}`");
            }
            return Define(r, type);
        }
        void None() {
            if (results.Count != 0) {
                throw Bad(op.Line, op.Column, $"no result for `{op.Text}`", $"result count `{results.Count}`");
            }
        }
        switch (op.Text) {
            case "const": {
                var type = Type();
                var lanes = new List<UInt128>();
                if (type.IsVector) {
                    Expect("(");
                    for (var i = 0; i < type.Lanes; i++) {
                        if (i > 0) { Expect(","); }
                        lanes.Add(Literal(type.Element));
                    }
                    Expect(")");
                } else {
                    lanes.Add(Literal(type));
                }
                return new Const(One(type), lanes.ToArray());
            }
            case "lanes": {
                Expect(".");
                var m = Take(T.Word, "an operation on lanes");
                if (m.Text is not ("eq" or "blend" or "sum" or "bits" or "least")) {
                    throw Bad(m.Line, m.Column, "`eq`, `blend`, `sum`, `bits` or `least`", m.Text);
                }
                var x = Use();
                if (m.Text is "sum" or "bits" or "least") {
                    var how = m.Text switch { "sum" => Gather.Sum, "bits" => Gather.Bits, _ => Gather.Least };
                    return new GatherLanes(One(GatherLanes.Of(how, x.Type)), how, x);
                }
                Expect(",");
                var y = Use();
                if (m.Text == "eq") {
                    return new MatchLanes(One(x.Type), x, y);
                }
                Expect(",");
                return new BlendLanes(One(y.Type), x, y, Use());
            }
            case "disjoint": {
                var (a, before) = (Use(), Sized());
                Expect(",");
                return new Disjoint(One(PType.Bool), a, before, Use(), Sized());
                Value Sized() {
                    Expect(",");
                    return Use();
                }
            }
            case "clmul" or "crc32": {
                var x = Use();
                Expect(",");
                var y = Use();
                return op.Text == "clmul" ? new MultiplyWide(One(PType.Of(Kind.U128)), x, y, true) : new Checksum(One(PType.Of(Kind.U32)), x, y);
            }
            case "add" or "sub" or "mul" or "div" or "rem" or "min" or "max" or "and" or "or" or "xor" or "shl" or "shr" or "rotl" or "rotr": {
                var mode = Mode.Proved;
                if (Accept(".")) {
                    var m = Take(T.Word, "'wrap' or 'sat'");
                    switch (op.Text, m.Text) {
                        case ("mul", "wide"): {
                            var x = Use();
                            Expect(",");
                            var y = Use();
                            return new MultiplyWide(One(PType.Of(x.Type.IsSigned ? Kind.I128 : Kind.U128)), x, y);
                        }
                        case ("add", "carry") or ("sub", "borrow"): {
                            var x = Use();
                            Expect(",");
                            var y = Use();
                            Expect(",");
                            var into = Use();
                            if (results.Count != 2) {
                                throw Bad(op.Line, op.Column, $"a word and carry or borrow flag for `{op.Text}.{m.Text}`", $"result count `{results.Count}`");
                            }
                            return new Carry(Define(results[0], PType.Of(Kind.U64)), Define(results[1], PType.Bool), op.Text == "sub", x, y, into);
                        }
                    }
                    mode = m.Text switch { "wrap" => Mode.Wrap, "sat" => Mode.Sat, _ => throw Bad(m.Line, m.Column, "`wrap` or `sat`", m.Text) };
                }
                var a = Use();
                Expect(",");
                var b = Use();
                return new Binary(One(Types.Broadcast(a.Type, b.Type)), Enum.Parse<Arith>(op.Text, true), mode, a, b);
            }
            case "neg" or "abs" or "sqrt" or "isqrt" or "direction" or "not" or "bswap" or "popcount" or "lzcnt" or "tzcnt": {
                var a = Use();
                var kind = Enum.Parse<UnaryOp>(op.Text, true);
                return new Unary(One(kind == UnaryOp.Sqrt && a.Type.Kind == Kind.U128 ? PType.Of(Kind.I64) : a.Type), kind, a);
            }
            case "bits": {
                Expect(".");
                var m = Take(T.Word, "'deposit' or 'extract'");
                if (m.Text is not ("deposit" or "extract")) {
                    throw Bad(m.Line, m.Column, "`deposit` or `extract`", m.Text);
                }
                var x = Use();
                Expect(",");
                var y = Use();
                return new Deposit(One(x.Type), x, y, m.Text == "extract");
            }
            case "sha256": {
                Expect(".");
                var m = Take(T.Word, "'rnds2', 'msg1' or 'msg2'");
                if (!Enum.TryParse<Sha256Op>(m.Text, true, out var step)) {
                    throw Bad(m.Line, m.Column, "`rnds2`, `msg1`, or `msg2`", m.Text);
                }
                var words = new List<Value> { Use() };
                while (words.Count < Sha256Step.Takes(step)) {
                    Expect(",");
                    words.Add(Use());
                }
                return new Sha256Step(One(PType.Vec(Kind.U32, 4)), step, words.ToArray());
            }
            case "xcr0": return new Xcr0(One(PType.Of(Kind.U64)));
            case "cpuid": {
                var leaf = Use();
                Expect(",");
                return new CpuId(One(PType.Vec(Kind.U32, 4)), leaf, Use());
            }
            case "eq" or "ne" or "lt" or "le" or "gt" or "ge": {
                var a = Use();
                Expect(",");
                var b = Use();
                return new Compare(One(PType.Bool), Enum.Parse<Cmp>(op.Text, true), a, b);
            }
            case "hash": {
                var of = new List<Value> { Use() };
                while (Accept(",")) {
                    of.Add(Use());
                }
                var seed = Accept("from") ? Use() : null;
                return new HashValues(One(PType.Of(Kind.U64)), of.ToArray(), seed);
            }
            case "select": {
                var c = Use();
                Expect(",");
                var a = Use();
                Expect(",");
                var b = Use();
                return new Select(One(a.Type), c, a, b);
            }
            case "shade": {
                var word = Take(T.Word, "what it computes");
                var shade = Enum.TryParse<ShadeOp>(word.Text, true, out var known) ? known : throw Bad(word.Line, word.Column, "a shader math operation", word.Text);
                Expect(":");
                var type = Type();
                var of = new List<Value> { Use() };
                while (Accept(",")) {
                    of.Add(Use());
                }
                return new Shade(One(type), shade, of.ToArray());
            }
            case "clamp": {
                var x = Use();
                Expect(",");
                var lo = Use();
                Expect(",");
                var hi = Use();
                return new Clamp(One(x.Type), x, lo, hi);
            }
            case "raw" or "convert" or "round" or "floor" or "narrow" or "wrap": {
                var type = Type();
                Expect(",");
                var a = Use();
                return new Conversion(One(type), Enum.Parse<ConvertOp>(op.Text, true), a);
            }
            case "prove": {
                var a = Use();
                if (!a.Type.IsInt && !a.Type.IsFixed) {
                    throw Bad(op.Line, op.Column, "an integer or fixed-point number for `prove`", a.Type.ToString());
                }
                Expect(",");
                var low = Literals.Value(a.Type.Element, Literal(a.Type.Element));
                Expect(",");
                var high = Literals.Value(a.Type.Element, Literal(a.Type.Element));
                var nonzero = Accept(",");
                if (nonzero) {
                    Expect("nonzero");
                }
                return new Prove(One(a.Type), a, low, high, nonzero);
            }
            case "vec": {
                var type = Type();
                var parts = new List<Value>();
                while (Accept(",")) {
                    parts.Add(Use());
                }
                return new Construct(One(type), parts.ToArray());
            }
            case "extract": {
                var v = Use();
                Expect(",");
                var lane = Int("a lane");
                return new Extract(One(v.Type.Element), v, lane);
            }
            case "insert": {
                var v = Use();
                Expect(",");
                var lane = Int("a lane");
                Expect(",");
                var x = Use();
                return new Insert(One(v.Type), v, lane, x);
            }
            case "load": {
                var type = Type();
                var holds = Held(type);
                var buffer = type == PType.Ptr && Accept("buffer") ? Int("the number of a buffer") : 0;
                Expect(",");
                var a = Use();
                Expect("+");
                return new Load(One(type), a, Int("a byte offset")) { Past = Past(), Holds = holds.Bytes, Buffer = buffer };
            }
            case "discard":
                return new Discard();
            case "store": {
                None();
                var v = Use();
                Expect(",");
                var a = Use();
                Expect("+");
                return new Store(v, a, Int("a byte offset")) { Past = Past() };
            }
            case "atomic": {
                Expect(".");
                var name = Take(T.Word, "'exchange', 'add' or 'swap_if'");
                var which = name.Text switch { "exchange" => AtomicOp.Exchange, "add" => AtomicOp.Add, "swap_if" => AtomicOp.SwapIf, _ => throw Bad(name.Line, name.Column, "`exchange`, `add`, or `swap_if`", name.Text) };
                var type = Type();
                Expect(",");
                var a = Use();
                Expect("+");
                var offset = Int("a byte offset");
                Expect(",");
                Value? expected = null;
                if (which == AtomicOp.SwapIf) {
                    expected = Use("the expected word");
                    Expect(",");
                }
                return new Atomic(One(type), which, a, offset, expected, Use());
            }
            case "offset": {
                var a = Use();
                Expect("+");
                return new Offset(One(PType.Ptr), a, Int("a byte offset")) { Past = Past(), Holds = Accept("holds") ? new(Int("the bytes behind it"), Accept("by") ? Use("a length") : null) : default };
            }
            case "push": {
                var block = Take(T.Word, "a push block's name").Text;
                Expect(".");
                var member = Take(T.Word, "a push member's name").Text;
                Expect(":");
                return new PushLoad(One(Type()), block, member);
            }
            case "computed": {
                var type = Type();
                Expect(",");
                return new ShownLoad(One(type), Use(), true);
            }
            case "shown":
                return new ShownLoad(One(PType.U32), Use());
            case "lookup": {
                var type = Type();
                Expect(",");
                var table = Take(T.Func, "a table, @name").Text[1..];
                Expect(",");
                return new Lookup(One(type), table, Use());
            }
            case "address":
                return new AddressOf(One(PType.Ptr), Take(T.Func, "a table, cell or CPU function, @name").Text[1..]);
            case "stack":
                return new Stack(One(PType.Ptr), Int("a number of bytes"), Accept(",") ? Use() : null);
            case "index": {
                var a = Use();
                Expect(",");
                var n = Use();
                Expect(",");
                return Accept("of") ? new Indexed(One(PType.Ptr), a, n, 1) { Of = Shape() } : new Indexed(One(PType.Ptr), a, n, Int("a stride in bytes"));
            }
            case "callptr": {
                var convention = Convention();
                var variadic = Accept("variadic");
                var target = Use();
                Expect("(");
                var args = new List<Value>();
                while (!Accept(")")) {
                    if (args.Count > 0) { Expect(","); }
                    args.Add(Use());
                }
                var types = Peek.Text == "->" ? Arrow() : [];
                if (types.Count != results.Count) {
                    throw Bad(op.Line, op.Column, $"{results.Count} result types after the call", $"{types.Count}");
                }
                return new CallPointer(results.Select((t, i) => Define(t, types[i])).ToArray(), convention, variadic, target, args.ToArray());
            }
            case "call": {
                var callee = Take(T.Func, "a function, @name");
                var name = callee.Text[1..];
                Expect("(");
                var args = new List<Value>();
                while (!Accept(")")) {
                    if (args.Count > 0) { Expect(","); }
                    args.Add(Use());
                }
                var with = new List<Filler>();
                Value[] carried = [], shared = [];
                Value[] Listed(string word) {
                    Expect(word);
                    Expect("(");
                    var list = new List<Value>();
                    while (!Accept(")")) {
                        if (list.Count > 0) { Expect(","); }
                        list.Add(Use());
                    }
                    return [.. list];
                }
                if (Accept("with")) {
                    do {
                        if (Accept("type")) {
                            with.Add(new Filler.Type(Shape()));
                            continue;
                        }
                        Expect("call");
                        with.Add(new Filler.Function(Take(T.Func, "a function, @name").Text[1..]));
                    } while (Accept(","));
                    (carried, shared) = (Listed("carried"), Listed("shared"));
                }
                var types = new List<PType>();
                if (Accept("->")) {
                    types = ResultTypes(out _);
                }
                if (types.Count != results.Count) {
                    throw Bad(callee.Line, callee.Column, $"{results.Count} result types after the call", $"{types.Count}");
                }
                return new Call(results.Select((t, i) => Define(t, types[i])).ToArray(), name, args.ToArray()) { With = with.ToArray(), Carried = carried, Shared = shared };
            }
            case "split": {
                var body = Take(T.Func, "a function, @name").Text[1..];
                Expect(",");
                var context = Use();
                Expect(",");
                var count = Use();
                Expect(",");
                return new Split(One(PType.U32), body, context, count, Int("the steps in a range"));
            }
            case "if": {
                var answers = Accept("guessed") ? Answers.Guessed : Accept("mostly") ? Answers.Mostly : Answers.Learnt;
                var c = Use();
                var types = Peek.Text == "->" ? Arrow() : [];
                var then = Region([], out _);
                Seq<Instr>? els = null;
                if (Accept("else")) {
                    els = Region([], out _);
                }
                if (types.Count != results.Count) {
                    throw Bad(op.Line, op.Column, $"{results.Count} result types after the if", $"{types.Count}");
                }
                var defs = results.Select((t, i) => Define(t, types[i])).ToArray();
                return new If(defs, c, new Region(Seq<Value>.Empty, then), els is null ? null : new Region(Seq<Value>.Empty, els)) { Answers = answers };
            }
            case "loop": {
                Token? index = null;
                if (Peek.Kind == T.Value) {
                    index = tokens[at++];
                }
                var ends = Accept("unbounded");
                var bound = 0L;
                if (!ends) {
                    Expect("bound");
                    var boundTok = Take(T.Number, "an iteration limit");
                    if (!long.TryParse(boundTok.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out bound)) {
                        throw Bad(boundTok.Line, boundTok.Column, "an integer iteration limit that fits `i64`", boundTok.Text);
                    }
                    ends = Accept("ends");
                }
                var carried = new List<(Token, PType)>();
                var inits = new List<Value>();
                if (Accept("carry")) {
                    Expect("(");
                    while (!Accept(")")) {
                        if (carried.Count > 0) { Expect(","); }
                        var v = Take(T.Value, "a carried value, %name");
                        Expect(":");
                        var type = Type();
                        Expect("=");
                        inits.Add(Use("its initial value"));
                        carried.Add((v, type));
                    }
                }
                var types = Peek.Text == "->" ? Arrow() : [];
                var ps = new List<(Token, PType)>();
                if (index is { } ix) {
                    ps.Add((ix, PType.U32));
                }
                ps.AddRange(carried);
                var body = Region(ps, out var values);
                if (types.Count != results.Count) {
                    throw Bad(op.Line, op.Column, $"{results.Count} result types after the loop", $"{types.Count}");
                }
                var defs = results.Select((t, i) => Define(t, types[i])).ToArray();
                return new Loop(defs, index is not null, bound, inits.ToArray(), new Region(values, body), ends);
            }
            case "fault":
                None();
                return new Fault(Use());
            case "yield":
                None();
                return new Yield(Values());
            case "return":
                None();
                return new Return(Values());
            case "next": {
                None();
                var vs = Values();
                Value? w = Accept("while") ? Use("the loop's condition") : null;
                return new Next(vs, w);
            }
            default:
                throw Bad(op.Line, op.Column, "a PIR operation", op.Text);
        }
    }

    List<PType> Arrow() {
        Expect("->");
        return ResultTypes(out _);
    }

    Seq<Value> Values() {
        var vs = new List<Value>();
        if (Peek.Kind == T.Value) {
            vs.Add(Use());
            while (Accept(",")) {
                vs.Add(Use());
            }
        }
        return vs.ToArray();
    }

    UInt128 Literal(PType type) {
        var t = Peek;
        if (t.Kind is not (T.Number or T.Word)) {
            throw Expected($"a {type} literal");
        }
        at++;
        try {
            return Literals.Parse(type, t.Text) ?? throw Bad(t.Line, t.Column, $"a {type} literal", t.Text);
        } catch (Refusal r) when (r.Code == "FIX03") {
            throw Bad(t.Line, t.Column, $"a {type} literal in range ({r.Text})", t.Text);
        }
    }
}

/// <summary>Type helpers shared by the PIR parser and verifier.</summary>
public static class Types {
    /// <summary>Returns whether the operands pair <c>unit64</c> with <c>fixed64</c> in either order.</summary>
    public static bool Mixed(PType a, PType b) => (a.Kind, b.Kind) is (Kind.Unit64, Kind.Fixed64) or (Kind.Fixed64, Kind.Unit64);
    public static PType Broadcast(PType a, PType b) => Mixed(a, b) ? new(Kind.Fixed64, Math.Max(a.Lanes, b.Lanes)) : a.IsVector ? a : b;
}
