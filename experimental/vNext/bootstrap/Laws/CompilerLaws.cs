using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>The compiler's modules in Puck (<c>src/compiler</c>) give what the C# front end gives: the same formatted text, and the same messages at the same places.</summary>
static class CompilerLaws {
    /// <summary>Lexes, parses and, where asked, formats one text. The table at <c>t</c> holds the sizes, the addresses of the buffers and the counts that come back.</summary>
    const string Entered = """
        raw module Try
        import Words
        import Grammar
        import Form
        export fn go(t: ptr) -> i64 {
          let n = load(u32, t)
          let m = load(u32, t + 4)
          if m > 3000000 or n > 100000000 { return -1 }
          let source = view_from_pointer([u8], load(ptr, t + 8), n)
          let tokens = view_from_pointer(&[Words.Token], load(ptr, t + 16), m)
          let values = view_from_pointer(&[u8], load(ptr, t + 24), m)
          let ldiags = view_from_pointer(&[Words.Diag], load(ptr, t + 32), 200)
          let lexed = Words.scan(source = source, tokens = tokens, values = values, diags = ldiags)
          let toks = tokens[0..lexed.tokens] else { return -2 }
          let lds = ldiags[0..lexed.diags] else { return -2 }
          let nodes = view_from_pointer(&[Grammar.Node], load(ptr, t + 40), m)
          let children = view_from_pointer(&[i32], load(ptr, t + 48), m)
          let gdiags = view_from_pointer(&[Words.Diag], load(ptr, t + 56), 200)
          let g = Grammar.parse(
            source = source, tokens = toks, lex_diags = lds, nodes = nodes, children = children, pending = view_from_pointer(&[i32], load(ptr, t + 64), m),
            compounds = view_from_pointer(&[Grammar.Compound], load(ptr, t + 72), m), doubled = view_from_pointer(&[u32], load(ptr, t + 80), m), lost = view_from_pointer(&[Grammar.Span], load(ptr, t + 88), m), diags = gdiags,
          )
          store(u32, t + 200, g.diags)
          store(u32, t + 204, lexed.diags)
          if g.overflow or lexed.overflow { return -3 }
          let ns = nodes[0..g.nodes] else { return -2 }
          let cs = children[0..g.children] else { return -2 }
          let vs = values[0..lexed.values] else { return -2 }
          if load(u32, t + 208) == 0 { return 0 }
          let f = Form.format(
            source = source, tokens = toks, values = vs, nodes = ns, children = cs, out = view_from_pointer(&[u8], load(ptr, t + 96), m), docs = view_from_pointer(&[Form.Doc], load(ptr, t + 104), m),
            doc_parts = view_from_pointer(&[u32], load(ptr, t + 112), m), comments = view_from_pointer(&[Form.CommentLine], load(ptr, t + 120), m), work = view_from_pointer(&[Form.Work], load(ptr, t + 128), m),
            fit_stack = view_from_pointer(&[Form.FitWork], load(ptr, t + 136), m), ends = view_from_pointer(&[i32], load(ptr, t + 144), m), starts = view_from_pointer(&[Form.LineStart], load(ptr, t + 152), m),
          )
          if f.overflow { return -4 }
          return i64(f.written)
        }
        """;

    /// <summary>The bytes of one element in each buffer of the table, in its order, or more.</summary>
    static readonly int[] Strides = [28, 1, 12, 20, 4, 12, 4, 8, 4, 8, 1, 48, 4, 48, 48, 48, 4, 48];
    static readonly string[] Codes = ["L001", "L002", "L003", "L004", "L005", "L006", "L007", "L008", "L009", "L010", "L011", "S001", "S002", "S003", "S004", "S005", "S006", "S007", "S008", "S010"];
    /// <summary>What is put into a text to break it.</summary>
    static readonly string[] Odd = ["(", ")", "{", "}", "[", "]", ",", "if", "else", "fn", "let", " = ", ":", "->", "..", "// a\n", "\n", "\n\n\n", "state", "tick", "export", "+", "not", "'", "\"", "1", "x", ".", "&", "?", "match", "for", "in", "script", "wait", "é"];

    public static void Same() => Same(1);

    public static void Same(int seed) {
        static IEnumerable<string> Under(string folder) => Directory.GetFiles(Path.Combine(Paths.Root, folder), "*.puck", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
        var made = new Session().Compile([new Source("entered.puck", Entered), .. Under("src/std").Concat(Under("src/compiler")).Select(f => new Source(f, File.ReadAllText(f)))], false);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics.Take(5)));
        var name = made.Modules["Try"].Pir!.Functions.First(f => f.Name.EndsWith("go", StringComparison.Ordinal)).Name;
        using var native = Native.Enter([made.Modules["Try"].Pir!, .. made.Modules.Values.Where(m => m.Name != "Try" && m.Pir is not null).Select(m => m.Pir!)], [name]);
        var texts = Under("src").Concat(Under("worlds")).Select(f => (Path: f, Text: File.ReadAllText(f))).ToArray();
        foreach (var (path, text) in texts) {
            Assert.True(Differs(native, name, text) is not { } wrong, $"{Path.GetFileName(path)}: {Differs(native, name, text)}");
        }
        for (var depth = 165; depth <= 201; depth++) {
            foreach (var (what, text) in Nested(depth)) {
                var differs = Differs(native, name, text, formats: false);
                Assert.True(differs is null, $"{depth} nested {what}: {differs}");
            }
        }
        var random = new Random(seed);
        var small = texts.Where(t => t.Text.Length < 9000).ToArray();
        for (var k = 0; k < 1500; k++) {
            var (_, text) = small[random.Next(small.Length)];
            var drawn = k % 2 == 0 ? Spaced(text, random) : Broken(text, random);
            Assert.True(Differs(native, name, drawn) is not { } wrong, $"seed {seed}, text {k}: {Differs(native, name, drawn)}");
        }
    }

    /// <summary>Texts nested <paramref name="depth"/> deep in each way that the grammar nests: some are the deepest that it takes, and the others get a message.</summary>
    static IEnumerable<(string What, string Text)> Nested(int depth) {
        static string Many(int n, string of) => string.Concat(Enumerable.Repeat(of, n));
        static string Returns(string value) => $"module A\nfn f(x: i32) -> i32 {{\n  return {value}\n}}\n";
        yield return ("brackets", Returns(Many(depth, "(") + "x" + Many(depth, ")")));
        yield return ("calls", Returns(Many(depth, "f(x = ") + "x" + Many(depth, ")")));
        yield return ("products of sums in brackets", Returns(Many(depth, "x + x * (") + "x" + Many(depth, ")")));
        yield return ("signs", Returns(Many(depth, "~") + "x"));
        yield return ("choices", Returns(Many(depth, "if x == 0 then x else ") + "x"));
        yield return ("types", $"module A\nfn f(x: {Many(depth, "[")}u8{Many(depth, "]")}) {{\n}}\n");
        yield return ("blocks", $"module A\nfn f(x: i32) {{\n{Many(depth, "if x == 0 {\n")}{Many(depth, "}\n")}}}\n");
        yield return ("`else if`", $"module A\nfn f(x: i32) {{\n  if x == 0 {{\n  }}{Many(depth, " else if x == 0 {\n  }")}\n}}\n");
        yield return ("lines with a mistake", $"module A\nfn f(x: i32) {{\n{Many(depth, "x ) {\n")}{Many(depth, "}\n")}}}\n");
    }

    /// <summary>The same tokens with other spaces and lines between them, for the formatter.</summary>
    static string Spaced(string text, Random random) => Regex.Replace(text, @"(?<=[,({\[]) ?(?=[a-z0-9])| (?=[a-z(])",
        x => random.Next(12) switch { 0 => "  ", 1 when x.Value == "" => "\n", 2 when x.Value == "" => " ", _ => x.Value });

    /// <summary>A text with up to three places cut out or written into, for the messages.</summary>
    static string Broken(string text, Random random) {
        var made = new StringBuilder(text);
        for (var n = random.Next(1, 4); n > 0; n--) {
            var at = random.Next(made.Length);
            if (random.Next(2) == 0) made.Remove(at, Math.Min(random.Next(1, 8), made.Length - at));
            else made.Insert(at, Odd[random.Next(Odd.Length)]);
        }
        return made.ToString();
    }

    /// <summary>The first difference between the two front ends on a text, or null. Offsets are in bytes of UTF-8.</summary>
    /// <param name="formats">Whether to compare the formatted text too. The formatters take less nesting than the parsers.</param>
    static unsafe string? Differs(Native native, string name, string text, bool formats = true) {
        var source = Encoding.UTF8.GetBytes(text);
        var room = source.Length * 3 + 4096;
        var bytes = new int[text.Length + 1];
        for (var i = 0; i < text.Length; i++) {
            bytes[i + 1] = bytes[i] + (char.IsHighSurrogate(text[i]) ? 4 : char.IsLowSurrogate(text[i]) ? 0 : text[i] < 0x80 ? 1 : text[i] < 0x800 ? 2 : 3);
        }
        var said = new Diagnostics();
        var tree = Parser.Parse(new Source("x.puck", text), said);
        var wanted = said.Any || !formats ? null : Formatter.Format(tree);
        var held = new List<nint>();
        nint Buffer(int stride) {
            held.Add((nint)NativeMemory.AllocZeroed((nuint)((long)room * stride + 64)));
            return held[^1];
        }
        try {
            var table = (byte*)Buffer(1);
            *(uint*)table = (uint)source.Length;
            *(uint*)(table + 4) = (uint)room;
            var text8 = Buffer(1);
            Marshal.Copy(source, 0, text8, source.Length);
            *(nint*)(table + 8) = text8;
            for (var k = 0; k < Strides.Length; k++) *(nint*)(table + 16 + 8 * k) = Buffer(Strides[k]);
            *(uint*)(table + 208) = wanted is null ? 0u : 1u;
            var answer = native.Call(name, (long)table);
            if (answer < 0) return $"answer {answer}: a buffer is too short";
            List<string> Told(int slot, int count) {
                var all = new List<string>();
                for (var i = 0; i < *(uint*)(table + count); i++) {
                    var one = *(uint**)(table + 8 * slot) + 3 * i;
                    all.Add($"{Codes[(byte)one[0]]} {one[1]}..{one[2]}");
                }
                return all;
            }
            var (told, own) = (Told(4, 204).Concat(Told(7, 200)).Distinct().Order(StringComparer.Ordinal).ToList(),
                said.All.Select(x => $"{x.Code} {bytes[x.Span.Start]}..{bytes[x.Span.End]}").Distinct().Order(StringComparer.Ordinal).ToList());
            if (!told.SequenceEqual(own)) {
                var differing = told.Except(own).Concat(own.Except(told)).ToList();
                var place = differing.Count == 0 ? 0 : int.Parse(differing[0].Split(' ')[1].Split("..")[0], System.Globalization.CultureInfo.InvariantCulture);
                var around = Encoding.UTF8.GetString(source, Math.Max(0, place - 100), Math.Min(source.Length, place + 100) - Math.Max(0, place - 100)).ReplaceLineEndings("\\n");
                return $"messages {string.Join(", ", told.Except(own).Take(3))}, and in C# {string.Join(", ", own.Except(told).Take(3))}, around `{around}`";
            }
            if (wanted is null) return null;
            var (lines, right) = (Encoding.UTF8.GetString((byte*)*(nint*)(table + 96), (int)answer).Split('\n'), wanted.Split('\n'));
            var at = Enumerable.Range(0, Math.Max(lines.Length, right.Length)).FirstOrDefault(i => lines.ElementAtOrDefault(i) != right.ElementAtOrDefault(i), -1);
            return at < 0 ? null : $"line {at + 1} is `{lines.ElementAtOrDefault(at)}`, and in C# `{right.ElementAtOrDefault(at)}`";
        } finally {
            foreach (var p in held) NativeMemory.Free((void*)p);
        }
    }
}
