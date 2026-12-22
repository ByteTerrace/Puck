using System.Text.RegularExpressions;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Bindings;

/// <summary>A foreign function of ours, with the official names that its calls look up.</summary>
/// <param name="Real">Each name that it stands for, with the library that it is asked of, or null where our code does not show it.</param>
/// <param name="Called">Whether the system calls it, and not we the system.</param>
public sealed record OurFunction(Function Said, IReadOnlyList<(string Name, string? Library)> Real, bool Called, int Line);

/// <summary>What one <c>.puck</c> file declares for calls of an operating system, read with the parser of puckc.</summary>
public sealed partial class Ours {
    [GeneratedRegex(@"<(-?(?:0x)?[0-9A-Fa-f]+)>")] internal static partial Regex Marked();

    readonly Dictionary<string, Syntax> types = new(StringComparer.Ordinal), functions = new(StringComparer.Ordinal);
    /// <summary>What each member is given anywhere in the file, by its own name, and each local value, by its function's name and its own.</summary>
    readonly Dictionary<string, List<Syntax>> given = new(StringComparer.Ordinal);
    readonly Source source;
    readonly string flat;
    readonly List<int> places = [];

    public string Path { get; }
    public List<OurFunction> Functions { get; } = [];

    public Ours(string root, string path) {
        Path = path;
        source = new(path, File.ReadAllText(System.IO.Path.Combine(root, path)));
        var diagnostics = new Diagnostics();
        var module = Front.Parse(source, diagnostics).Root.Child(SyntaxKind.Module) ?? throw new BindingFailure($"`{path}` holds no module");
        foreach (var item in module.Nodes) {
            if (item.Declared is { } name && item.Kind is SyntaxKind.Struct or SyntaxKind.Enum or SyntaxKind.Function) {
                (item.Kind == SyntaxKind.Function ? functions : types)[item.TextOf(item.Declared!.Value)] = item;
            }
        }
        foreach (var item in module.Nodes) {
            Gather(item, item.Declared is { } name ? item.TextOf(name) : "");
        }
        foreach (var block in module.All(SyntaxKind.Foreign).Where(b => b.TextOf(b.Token(TokenKind.Name, 1)!.Value) != "puck")) {
            var library = block.Token(TokenKind.String) is { } l ? Quoted(block.TextOf(l)) : null;
            foreach (var f in block.All(SyntaxKind.ForeignFunction)) {
                var said = Read(f, library);
                var called = f.Child(SyntaxKind.Block) is not null;
                var renamed = f.Has("as") ? Quoted(f.TextOf(f.Token(TokenKind.String)!.Value)) : said.Name;
                Functions.Add(new(said, called ? [] : library is not null ? [(renamed, library)] : LookedUp(module, said.Name), called, Line(f)));
            }
        }
        // The text with every run of blanks as one, to find a piece of code in it however it is broken into lines.
        var to = new System.Text.StringBuilder();
        for (var i = 0; i < source.Text.Length; i++) {
            var c = char.IsWhiteSpace(source.Text[i]) ? ' ' : source.Text[i];
            if (c != ' ' || to.Length > 0 && to[^1] != ' ') {
                to.Append(c);
                places.Add(i);
            }
        }
        flat = to.ToString();
    }

    int Line(Syntax s) => source.Position(s.Span.Start).Line;
    static string Quoted(string text) => text[1..^1];

    Function Read(Syntax f, string? library) {
        var all = f.Child(SyntaxKind.Parameters);
        var result = f.Nodes.FirstOrDefault(n => n.Kind is SyntaxKind.NamedType or SyntaxKind.RangedType);
        return new(f.TextOf(f.Declared!.Value), library,
            [.. (all?.All(SyntaxKind.Parameter) ?? []).Select(p => new Parameter(p.TextOf(p.Token(TokenKind.Name)!.Value), Scalar(p.Nodes[0])))],
            result.Tree is null ? Bindings.Kind.None : Scalar(result), all?.Token(TokenKind.Ellipsis) is not null);
    }

    static Kind Scalar(Syntax type) => type.Text switch {
        "ptr" => Bindings.Kind.Pointer("ptr"),
        "bool" => new(Shape.Integer, 1, false, "bool"),
        "float32" => new(Shape.Real, 4, true, "float32"),
        var t when t[0] is 'u' or 'i' && int.TryParse(t[1..], out var bits) => new(Shape.Integer, bits / 8, t[0] == 'i', t),
        var t => throw new BindingFailure($"`{t}` is no type of a foreign function that this tool knows"),
    };

    /// <summary>The place of each member of a struct of ours, by the rules that the compiler lays them out with.</summary>
    public (int Bytes, Dictionary<string, (int Offset, int Bytes, bool Whole)> Members, int Line)? Struct(string name) {
        if (!types.TryGetValue(name, out var s) || s.Kind != SyntaxKind.Struct) {
            return null;
        }
        var type = Record(s);
        var (bytes, _, offsets) = Measure.Struct(type, LayoutRule.State);
        return (bytes, type.Fields.Select((f, i) => (f, i)).ToDictionary(x => x.f.Name, x => (offsets[x.i], Measure.Of(x.f.Type, LayoutRule.State).Size, x.f.Type is ScalarType)), Line(s));
    }

    StructType Record(Syntax s) => new(s.All(SyntaxKind.Member).Select(m => new Field(m.TextOf(m.Token(TokenKind.Name)!.Value), Type(m.Nodes[0]))).ToArray());

    LType Type(Syntax s) => s.Kind switch {
        SyntaxKind.ArrayType => new ArrayType(Type(s.Nodes[0]), int.Parse(s.Nodes[1].Text)),
        SyntaxKind.RangedType => Type(s.Nodes[0]),
        _ when Kinds.Named(s.Text) is { } k => LType.Of(k),
        _ when types.TryGetValue(s.Text, out var t) && t.Kind == SyntaxKind.Struct => Record(t),
        _ => throw new BindingFailure($"{Path}: `{s.Text}` is no type that this tool lays out"),
    };

    /// <summary>The number that a piece of our code marks, as <c>kind = &lt;0x3000&gt;</c>, with its line, or null where the file does not have that piece.</summary>
    public (string Number, int Line)? Written(string piece) {
        var mark = Marked().Match(piece);
        var (before, after) = (piece[..mark.Index], piece[(mark.Index + mark.Length)..]);
        var known = flat.IndexOf(before + mark.Groups[1].Value + after, StringComparison.Ordinal);
        if (known >= 0) {
            return (mark.Groups[1].Value, source.Position(places[known + before.Length]).Line);
        }
        // Otherwise it is looked for by what stands around it, so that a changed number is a difference and not a lost piece.
        for (var at = flat.IndexOf(before, StringComparison.Ordinal); at >= 0; at = flat.IndexOf(before, at + 1, StringComparison.Ordinal)) {
            var (from, to) = (at + before.Length, at + before.Length);
            while (to < flat.Length && (char.IsAsciiLetterOrDigit(flat[to]) || flat[to] == '-' && to == from)) {
                to++;
            }
            if (to > from && Wanted.Number(flat[from..to]) is not null && flat.AsSpan(to).StartsWith(after, StringComparison.Ordinal)) {
                return (flat[from..to], source.Position(places[from]).Line);
            }
        }
        return null;
    }

    void Gather(Syntax s, string within) {
        void Give(string name, Syntax value) {
            if (!given.TryGetValue(name, out var all)) {
                given[name] = all = [];
            }
            all.Add(value);
        }
        switch (s.Kind) {
            case SyntaxKind.Let when s.Nodes.Count > 0 && s.Token(TokenKind.Name, 1) is { } name: Give($"{within}:{s.TextOf(name)}", s.Nodes[^1]); break;
            case SyntaxKind.Assign when s.Nodes.Count == 2 && Key(s.Nodes[0], within) is { } name: Give(name, s.Nodes[1]); break;
        }
        s.Nodes.ForEach(n => Gather(n, within));
    }

    static string? Key(Syntax s, string within) => s.Kind switch { SyntaxKind.Name => $"{within}:{s.Text}", SyntaxKind.Select => s.Text.Split('.')[^1], _ => null };

    /// <summary>The names that the first argument of the calls of <paramref name="function"/>, <c>at = p</c>, is looked up by.</summary>
    List<(string, string?)> LookedUp(Syntax module, string function) {
        var found = new List<(string, string?)>();
        void Visit(Syntax s, string within) {
            if (s.Kind == SyntaxKind.Invoke && s.Nodes[0].Text == function && s.Child(SyntaxKind.Arguments)?.Nodes.FirstOrDefault() is { Tree: not null } first) {
                Follow(first.Nodes[^1], within, 4);
            }
            s.Nodes.ForEach(n => Visit(n, within));
        }
        void Follow(Syntax value, string within, int steps) {
            if (value.Kind == SyntaxKind.Invoke) {
                var said = Texts(value).ToList();
                if (functions.TryGetValue(value.Nodes[0].Text, out var helper)) {
                    said.AddRange(Texts(helper));
                }
                static bool IsFile(string t) => t.Contains(".dll", StringComparison.Ordinal) || t.Contains(".so", StringComparison.Ordinal);
                if (said.Find(t => !IsFile(t)) is { } name && !found.Exists(f => f.Item1 == name)) {
                    found.Add((name, said.Find(IsFile)));
                }
            } else if (steps > 0 && Key(value, within) is { } name && given.TryGetValue(name, out var values)) {
                values.ForEach(v => Follow(v, within, steps - 1));
            }
        }
        foreach (var item in module.Nodes) {
            Visit(item, item.Declared is { } name ? item.TextOf(name) : "");
        }
        return found;
    }

    static IEnumerable<string> Texts(Syntax s) => s.Kind == SyntaxKind.Text ? [Quoted(s.Text)] : s.Nodes.SelectMany(Texts);
}
