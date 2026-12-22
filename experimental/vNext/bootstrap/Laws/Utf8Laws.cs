using System.Buffers;
using System.Text;
using System.Text.Unicode;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// std/utf8: <c>Utf8</c> says of a text what .NET says of it (whether it is well formed, where it first is not, and the scalar at each place), and the
/// lexer tells each ill-formed byte and each mark that turns the direction of text as reading one scalar after the other finds them.
/// </summary>
static unsafe class Utf8Laws {
    const string Entered = """
        raw module Try
        import Utf8
        import Words
        // Writes what `decode` reads at each place, and returns where the first fault is, -1 for none and -2 if `valid` says something else.
        export fn read(text: ptr, n: u32, out: ptr) -> i64 {
          if n > 65536 { return -3 }
          let bytes = view_from_pointer([u8], text, n)
          for i in 0..n {
            let one = Utf8.decode(bytes = bytes, at = i)
            store(u32, out + 4 * i, wrap(one.scalar << 4) | (one.length << 1) | (if one.valid then 1 else 0))
          }
          let valid = Utf8.valid(bytes = bytes)
          let found = Utf8.fault(bytes = bytes) else { return if valid then -1 else -2 }
          return if valid then -2 else i64(found)
        }
        // Writes the place, the end and the kind (5 or 7) of each L005 and L007 that the lexer tells, and returns how many there are.
        export fn told(text: ptr, n: u32, out: ptr, tokens: ptr, values: ptr) -> i64 {
          if n > 65536 { return -3 }
          let diags = stack([Words.Diag; 200])
          let lexed = Words.scan(
            source = view_from_pointer([u8], text, n),
            tokens = view_from_pointer(&[Words.Token], tokens, n + 2),
            values = view_from_pointer(&[u8], values, n + 2),
            diags = diags,
          )
          var count: u32 in 0..=200 = 0
          for i in 0..min(lexed.diags, 200) {
            let one = diags[i]
            if one.code != .L005 and one.code != .L007 { continue }
            store(u32, out + 12 * count, one.start)
            store(u32, out + 12 * count + 4, one.end)
            store(u32, out + 12 * count + 8, if one.code == .L005 then 5 else 7)
            count = min(count + 1, 200)
          }
          return i64(count)
        }
        """;

    const int Longest = 2048, MostTold = 200;
    // Both ends of every range that RFC 3629 gives a byte of a sequence, and what lies beside them.
    static readonly byte[] Edges = [0x00, 0x7F, 0x80, 0x8F, 0x90, 0x9F, 0xA0, 0xBF, 0xC0, 0xC1, 0xC2, 0xDF, 0xE0, 0xE1, 0xEC, 0xED, 0xEE, 0xEF, 0xF0, 0xF1, 0xF3, 0xF4, 0xF5, 0xFF];
    // What is put into a text to break it: too long a form, a surrogate, a scalar past U+10FFFF, a byte that begins nothing, a tail alone, and sequences cut short.
    static readonly byte[][] Bad = [[0xC0, 0x80], [0xE0, 0x9F, 0xBF], [0xF0, 0x8F, 0xBF, 0xBF], [0xED, 0xA0, 0x80], [0xF4, 0x90, 0x80, 0x80], [0xFF], [0x80], [0xC3], [0xE2, 0x80], [0xF1, 0x80, 0x80]];

    public static void Hold() => Hold(1);

    public static void Hold(int seed) {
        var wrong = Wrong(seed, true, "utf8", "", "");
        Assert.True(wrong is null, $"seed {seed}: {wrong}");
        foreach (var (file, from, to) in new[] {
            ("utf8", "          or rejected(state = ends.z)\n", ""),  // a fault in the third of four streams is passed over
            ("words", "let from: u32 = at - Utf8.begun(state = state) else 0", "let from: u32 = at"),  // a block is read again from its own start, inside a scalar
        }) {
            Assert.True(Wrong(seed, false, file, from, to) is not null, $"seed {seed}: `{from.Trim()}` made `{to}` in {file}.puck is not noticed");
        }
    }

    /// <summary>The first text about which the modules, with <paramref name="from"/> made <paramref name="to"/> in one file, say something wrong, or null.</summary>
    static string? Wrong(int seed, bool all, string file, string from, string to) {
        Source Read(string path) {
            var text = File.ReadAllText(Path.Combine(Paths.Root, "src", path));
            if (from == "" || !path.EndsWith($"/{file}.puck", StringComparison.Ordinal)) return new Source(path, text);
            Assert.True(text.Contains(from, StringComparison.Ordinal), $"{path} no longer holds `{from}`");
            return new Source(path, text.Replace(from, to, StringComparison.Ordinal));
        }
        var made = new Session().Compile([new Source("try.puck", Entered), Read("std/automata.puck"), Read("std/utf8.puck"), Read("std/views.puck"), Read("compiler/words.puck")], false);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics.Take(5)));
        using var native = Native.Enter([made.Modules["Try"].Pir!, .. made.Modules.Values.Where(m => m.Name != "Try" && m.Pir is not null).Select(m => m.Pir!)], ["read", "told"]);
        var read = (delegate* unmanaged<byte*, long, uint*, long>)native.Entry("read");
        var told = (delegate* unmanaged<byte*, long, uint*, byte*, byte*, long>)native.Entry("told");
        var (saidRoom, readRoom, marks) = (new uint[Math.Max(Longest, 3 * MostTold)], new uint[Longest], new List<uint>());
        var (tokens, values) = (new byte[32 * (Longest + 2)], new byte[Longest + 2]);

        string? About(ReadOnlySpan<byte> text, bool lexed) {
            for (var at = 0; at < text.Length; at++) {
                var done = Rune.DecodeFromUtf8(text[at..], out var rune, out var length) == OperationStatus.Done;
                readRoom[at] = done ? ((uint)rune.Value << 4) | ((uint)length << 1) | 1 : 1 << 1;
            }
            marks.Clear();
            var fault = -1;
            for (var at = 0; at < text.Length;) {
                var (scalar, length, valid) = (readRoom[at] >> 4, (int)(readRoom[at] >> 1) & 7, (readRoom[at] & 1) != 0);
                if (!valid && fault < 0) fault = at;
                var turns = scalar is 0x061C or 0x200E or 0x200F or (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069);
                if ((!valid || turns) && marks.Count < 3 * MostTold) marks.AddRange([(uint)at, (uint)(at + length), valid ? 5u : 7u]);
                at += length;
            }
            fixed (uint* said = saidRoom)
            fixed (byte* bytes = text, token = tokens, value = values) {
                var found = read(bytes, text.Length, said);
                if (found != fault || fault < 0 != Utf8.IsValid(text)) return $"the first fault is at {fault} and not at {found} in {Convert.ToHexString(text)}";
                var differs = saidRoom.AsSpan(0, text.Length).CommonPrefixLength(readRoom);
                if (differs < text.Length) return $"`decode` reads {saidRoom[differs]:X} at {differs} and not {readRoom[differs]:X} in {Convert.ToHexString(text)}";
                if (!lexed) return null;
                var count = (int)told(bytes, text.Length, said, token, value);
                return count >= 0 && saidRoom.AsSpan(0, 3 * count).SequenceEqual(marks.ToArray()) ? null : $"the lexer tells {count} ill-formed bytes and marks and not {marks.Count / 3}, or others, in {Convert.ToHexString(text)}";
            }
        }

        var random = new Random(seed);
        for (var k = 0; k < 4000; k++) {
            if (About(Drawn(random), true) is { } wrong) return $"text {k}: {wrong}";
        }
        Span<byte> four = stackalloc byte[4];
        for (var n = 1; all && n <= 3; n++) {
            for (var number = 0; number < 1 << (8 * n); number++) {
                (four[0], four[1], four[2]) = ((byte)number, (byte)(number >> 8), (byte)(number >> 16));
                if (About(four[..n], false) is { } wrong) return wrong;
            }
        }
        for (var number = 0; all && number < Edges.Length * Edges.Length * Edges.Length * Edges.Length; number++) {
            for (var (i, rest) = (0, number); i < 4; i++, rest /= Edges.Length) four[i] = Edges[rest % Edges.Length];
            if (About(four, false) is { } wrong) return wrong;
        }
        return null;
    }

    /// <summary>A text of up to 1,600 bytes, from nearly all ASCII to hardly any, with marks that turn its direction and their neighbours, and up to two faults.</summary>
    static byte[] Drawn(Random random) {
        var (text, length, ascii) = (new List<byte>(), random.Next(1600), random.Next(1, 100));
        Span<byte> scalar = stackalloc byte[4];
        while (text.Count < length) {
            if (random.Next(100) < ascii) {
                for (var run = random.Next(1, ascii); run > 0; run--) text.Add((byte)random.Next(0x20, 0x7F));
                continue;
            }
            var rune = random.Next(20) == 0 ? new Rune(0x2008 + random.Next(100)) : random.Next(4) switch {
                0 => new Rune(random.Next(0x80, 0x800)),
                1 => new Rune(random.Next(0x10000, 0x110000)),
                _ => new Rune(random.Next(0x800, 0xD800)),
            };
            text.AddRange(scalar[..rune.EncodeToUtf8(scalar)]);
        }
        for (var faults = random.Next(3); faults > 0; faults--) text.InsertRange(random.Next(text.Count + 1), Bad[random.Next(Bad.Length)]);
        return [.. text];
    }
}
