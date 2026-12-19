using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Compiler;
using Puck.Executables;

namespace Puck.Laws;

/// <summary>
/// The programs of design/views/wrong, each of which would reach memory that is not its own, or have a tick answer by an address. The first line of
/// each says what becomes of it: refused, by its code and no other, or run, with an answer that only a check can give.
/// </summary>
public static unsafe partial class ViewLaws {
    static string Wrong => Path.Combine(Paths.Root, "design", "views", "wrong");

    [GeneratedRegex(@"^// (?:refused (?<code>[A-Z]\d{3})(?:, [^:]*)?|gives 0: wrong\((?<args>[^)]*)\)): \S")]
    private static partial Regex Verdict();

    [LawSource]
    public static IEnumerable<Law> WrongViews() =>
        Directory.GetFiles(Wrong, "*.puck").Order(StringComparer.Ordinal).Select(f => new Law($"front/wrong-views/{Path.GetFileNameWithoutExtension(f)}", () => Hold(f)));

    static void Hold(string file) {
        var text = File.ReadAllText(file).ReplaceLineEndings("\n");
        var verdict = Verdict().Match(text);
        Assert.True(verdict.Success, $"{Path.GetFileName(file)} begins with '// refused <code>: why' or '// gives 0: wrong(<arguments>): why'");
        var c = new Session().Compile([new Source(Path.GetFileName(file), text)], false);
        var said = string.Join("\n", c.Diagnostics);
        if (verdict.Groups["code"] is { Success: true } code) {
            Assert.True(!c.Succeeded, $"it checks, and it is wrong:\n{text}");
            Assert.True(c.Diagnostics.All(d => d.Code == code.Value), $"it is refused as {code.Value} and nothing else, and the compiler says:\n{said}");
            return;
        }
        Assert.True(c.Succeeded, $"it checks, and its check answers when it runs:\n{said}");
        using var native = Native.Load(c.Modules["Wrong"].Pir!, ["wrong"]);
        // An argument is a number, or 'bytes n' or 'bytes n at k': a view of n bytes that begins k past a multiple of 16.
        var room = stackalloc ulong[8];
        var at = ((nint)room + 15) / 16 * 16;
        new Span<byte>((void*)at, 40).Fill(0xFF);
        var given = verdict.Groups["args"].Value.Split(", ", StringSplitOptions.RemoveEmptyEntries).SelectMany(a => a.Split(' ') switch {
            ["bytes", var n] => new[] { (long)at, long.Parse(n, CultureInfo.InvariantCulture) },
            ["bytes", var n, "at", var k] => [at + int.Parse(k, CultureInfo.InvariantCulture), long.Parse(n, CultureInfo.InvariantCulture)],
            _ => [(long)ulong.Parse(a, CultureInfo.InvariantCulture)],
        }).ToArray();
        Assert.Equal(0L, native.Call("wrong", given), $"what it gives:\n{text}");
    }

    // ---- what is proved though nobody names it

    /// <summary>A least or a greatest number proves by what it is made of where it stands, as it does once it has a name.</summary>
    [Law("front/min-proves-in-place")]
    public static void MinInPlace() {
        static string Codes(string body) => string.Join(' ', new Session().Check([new Source("least.puck", $"module Least\nexport fn f(v: [u8], n: u64, m: u64) -> u64 {{\n{body}\n}}\n")]).Diagnostics.Select(d => d.Code));
        foreach (var good in new[] {
            "let w = v[0..min(length(v), n)]\nreturn length(w)", "let w = v[0..min(n, length(v))]\nreturn length(w)", "if length(v) == 0 { return 0 }\nreturn u64(v[min(n, length(v) - 1)])",
            "if n > length(v) or m > length(v) { return 0 }\nlet w = v[max(n, m)..]\nreturn length(w)",
        }) {
            Assert.Equal("", Codes(good), good);
        }
        foreach (var bad in new[] { "let w = v[0..max(length(v), n)]\nreturn length(w)", "if n > length(v) { return 0 }\nlet w = v[max(n, m)..]\nreturn length(w)", "if length(v) == 0 { return 0 }\nreturn u64(v[min(n, length(v))])", "let w = v[0..min(n, m)]\nreturn length(w)" }) {
            Assert.Equal("R011", Codes(bad), bad);
        }
    }

    // ---- what nobody checks

    /// <summary>Each module of the stub that gives its word for a view, or gives a view or a table up for its address, and how often: the numbers only fall.</summary>
    static readonly (string Module, int Claims, int Addresses)[] Unchecked = [("Http", 3, 3), ("Os", 0, 2), /* Windows's */ ("P384", 0, 28), ("Root", 0, 1), ("Sha256", 0, 1), ("Stub", 0, 1), ("Xxh3", 0, 10)];

    /// <summary>A <c>claim</c> is what the checker cannot ask, so each stands where code that has no views yet gives an address, and goes when that code has them.</summary>
    [Law("front/claims-only-fall")]
    public static void Claims() {
        var read = new HashSet<string>(StringComparer.Ordinal);
        foreach (var platform in new[] { ExecutablePlatform.Windows, ExecutablePlatform.Linux }) {
            var sources = StubLaws.StubFiles(platform).SelectMany(p => Directory.Exists(p) ? Directory.GetFiles(p, "*.puck", SearchOption.AllDirectories) : [p]).Select(Path.GetFullPath).Distinct().ToArray();
            read.UnionWith(sources);
            var c = new Session().Compile([.. sources.Select(f => new Source(f, File.ReadAllText(f).ReplaceLineEndings("\n")))], false);
            Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
            Assert.Equal(string.Join("\n", Unchecked.Where(u => u.Module != "Os" || platform == ExecutablePlatform.Windows)), string.Join("\n", c.Modules.Values.Select(m => (Module: m.Name, Claims: m.Symbol!.Claims.Count, Addresses: m.Symbol.Bared.Count)).Where(m => m.Claims + m.Addresses > 0).OrderBy(m => m.Module, StringComparer.Ordinal)),
                $"what each module claims and gives up on {platform}; write a number that fell into the table, and say at the claim why one had to rise");
        }
        var elsewhere = Directory.GetFiles(Path.Combine(Paths.Root, "src"), "*.puck", SearchOption.AllDirectories).Select(Path.GetFullPath).Except(read).Where(f => File.ReadAllText(f).Contains("claim(", StringComparison.Ordinal));
        Assert.Equal("", string.Join(' ', elsewhere), "modules with claims that this law does not read; give it their sources");
    }

    // ---- what must pass: the pieces of design/views, whole, as programs

    static readonly Shared<Native> Pieces = new("the pieces of design/views, linked", () => {
        var dir = Path.Combine(Paths.Root, "bootstrap", "Laws", "Views");
        var c = new Session().Compile([.. Directory.GetFiles(dir, "*.puck").Append(Path.Combine(Paths.Root, "src", "std", "texts.puck")).Order(StringComparer.Ordinal).Select(f => new Source(Path.GetFileName(f), File.ReadAllText(f)))], false);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        return Native.Enter([c.Modules["Pieces"].Pir!, c.Modules["Texts"].Pir!], ["head", "known", "measured", "judged", "events"]);
    });

    static long Ask(Native n, string function, byte[] given, params long[] more) {
        fixed (byte* p = (byte[])[.. given, 0xCC]) {
            return n.Call(function, [(nint)p, given.Length, .. more]);
        }
    }

    /// <summary>A response's head, by views and by the parser of src/stub/http.puck as design/views/measured has it: over the good head and damaged ones.</summary>
    [Law("views/head")]
    public static void Heads() {
        var c = new Session().Compile([new Source("heads.puck", File.ReadAllText(Path.Combine(Paths.Root, "design", "views", "measured", "heads.puck")))], false);
        using var today = Native.Load(c.Modules["Heads"].Pir!, ["today_head"]);
        var good = Encoding.ASCII.GetBytes($"HTTP/1.1 206 Partial Content\r\nContent-Length: 65536\r\nContent-Range: bytes 131072-196607/184832000\r\nETag: \"{new string('a', 64)}\"\r\nConnection: close\r\n\r\n");
        var (rng, agreed, read) = (new Random(5), new Dictionary<long, int>(), 0);
        for (var k = 0; k < 20_000; k++) {
            var head = (byte[])good.Clone();
            for (var n = k == 0 ? 0 : rng.Next(1, 4); n > 0; n--) {
                head[rng.Next(head.Length - 4)] = (byte)" \r\n:-/\"09zA"[rng.Next(11)];
            }
            var (x, y) = (new byte[128], new byte[128]);
            long a, b;
            fixed (byte* p = x, q = y) {
                (a, b) = (Ask(today, "today_head", head, (nint)p), Ask(Pieces.Value, "head", head, (nint)q));
            }
            Assert.Equal(a, b, $"head {k}: what today's parser says of it, and views\n{Encoding.Latin1.GetString(head)}");
            agreed[a] = agreed.GetValueOrDefault(a) + 1;
            if (a == 0) {
                Assert.Bytes(x[..108], y[..108], $"head {k}: what each found in it\n{Encoding.Latin1.GetString(head)}");
                read++;
            }
        }
        Assert.True(read > 1000 && agreed.Keys.Count >= 4, $"{read} heads were read, and {agreed.Keys.Count} answers given");
    }

    /// <summary>264 characters of a known name do not fit the 256 bytes they go to, and nothing is written: what <c>puck head</c> overran (stub/head-arguments).</summary>
    [Law("views/writer-says-it-is-full")]
    public static void Writer() {
        foreach (var count in new[] { 0, 64, 237, 238, 239, 264, 5000 }) {
            var tag = Enumerable.Repeat((byte)'f', count).ToArray();
            var out_ = new byte[512];
            long wrote;
            fixed (byte* to = out_) {
                wrote = Ask(Pieces.Value, "known", tag, (nint)to, 256);
            }
            var want = Encoding.ASCII.GetBytes($"If-None-Match: \"{new string('f', count)}\"\r\n");
            Assert.Equal(want.Length <= 256 ? want.Length : 0L, wrote, $"what is written of {count} characters");
            Assert.Bytes([.. want.Length <= 256 ? want : [], .. new byte[512 - wrote]], out_, $"the buffer after {count} characters");
        }
    }

    [Law("views/lines")]
    public static void Lines() {
        foreach (var (text, want) in new (string, long)[] { ("", 0), ("a\n", 1001), ("ab\nc\n", 2002001), ("a", -1), ("a\nb", -1), ("a \n", -1), ("\n", -1), ("a\na\na\na\na\na\n", 6001001001001001001), ("a\na\na\na\na\na\na\n", -1) }) {
            Assert.Equal(want, Ask(Pieces.Value, "measured", Encoding.ASCII.GetBytes(text)), $"the lines of '{text}'");
        }
    }

    /// <summary>An image's tables are had only where they lie in it whole, and begin where their records may.</summary>
    [Law("views/tables")]
    public static void Tables() {
        byte[] Image(uint imports, uint exports, int given) {
            var b = new List<byte>(new byte[8]);
            b.AddRange(BitConverter.GetBytes(imports));
            b.AddRange(BitConverter.GetBytes(exports));
            for (var i = 0; i < given; i++) {
                b.AddRange(BitConverter.GetBytes((ulong)(i + 1)));
                b.AddRange(BitConverter.GetBytes(i < 2 ? 0u : 7u));
                b.AddRange(new byte[4]);
            }
            return [.. b];
        }
        long Of(byte[] image, int past) {
            var room = stackalloc byte[256];
            var at = (byte*)(((nint)room + 15) / 16 * 16) + past;
            image.CopyTo(new Span<byte>(at, image.Length));
            return Pieces.Value.Call("judged", (nint)at, image.Length);
        }
        Assert.Equal(1000L, Of(Image(0, 0, 0), 0), "no tables");
        Assert.Equal(1003L, Of(Image(2, 0, 2), 0), "two imports");
        Assert.Equal(1003L + (3 * 7), Of(Image(2, 1, 3), 0), "two imports and an export");
        Assert.Equal(2L, Of(Image(3, 0, 2), 0), "an import past the end");
        Assert.Equal(3L, Of(Image(2, 1, 2), 0), "an export past the end");
        Assert.Equal(2L, Of(Image(uint.MaxValue, 0, 3), 0), "more imports than memory has");
        Assert.Equal(1L, Of(Image(0, 0, 0)[..15], 0), "no whole header");
        Assert.Equal(2L, Of(Image(2, 1, 3), 4), "an image whose imports begin between two places of theirs");
        Assert.Equal(1L, Of(Image(2, 1, 3), 2), "an image whose header does");
    }

    /// <summary>Records of a length each says itself, from an address of any kind: each is inside, or the reading says that one is not.</summary>
    [Law("views/events")]
    public static void Events() {
        var rng = new Random(8);
        for (var k = 0; k < 2000; k++) {
            var bytes = new List<byte>();
            ulong sum = 0;
            var count = rng.Next(0, 5);
            for (var i = 0; i < count; i++) {
                var (port, sequence, body) = ((ushort)rng.Next(65536), (ulong)rng.NextInt64(), new byte[rng.Next(0, 9)]);
                rng.NextBytes(body);
                bytes.AddRange([.. BitConverter.GetBytes(port), .. new byte[32], .. BitConverter.GetBytes(sequence), .. BitConverter.GetBytes(body.Length), .. body]);
                sum = body.Aggregate(sum + (sequence * port), (s, b) => (s * 31) + b);
            }
            var cut = k % 3 == 0 && bytes.Count > 0 ? rng.Next(1, 47) : 0;
            var given = bytes.Take(Math.Max(0, bytes.Count - cut)).ToArray();
            Assert.Equal(cut > 0 ? -1L : (long)((sum * 31) + 0), Ask(Pieces.Value, "events", given, count), $"{count} events, {cut} bytes short");
        }
    }

    /// <summary>std.Xxh3's lanes after some stripes, by views and by the reference's own step (XXH3_accumulate_512).</summary>
    [Law("views/lanes")]
    public static void Lanes() {
        var c = new Session().Compile([new Source("Lanes.puck", File.ReadAllText(Path.Combine(Paths.Root, "bootstrap", "Laws", "Views", "Lanes.puck")))], false);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        using var native = Native.Enter([c.Modules["Lanes"].Pir!], ["add"]);
        var rng = new Random(9);
        for (var k = 0; k < 400; k++) {
            var (lanes, secret, data) = (new ulong[8], new byte[192], new byte[rng.Next(0, 20 * 64)]);
            rng.NextBytes(MemoryMarshal.AsBytes(lanes.AsSpan()));
            rng.NextBytes(secret);
            rng.NextBytes(data);
            var (from, odd) = (rng.Next(0, 17), rng.Next(0, 2));
            var want = (ulong[])lanes.Clone();
            var (n, at) = (from, 0);
            for (; n < 16 && data.Length - at >= 64; n++, at += 64) {
                for (var i = 0; i < 8; i++) {
                    var (value, key) = (BitConverter.ToUInt64(data, at + (8 * i)), BitConverter.ToUInt64(secret, (8 * n) + odd + (8 * i)));
                    want[i ^ 1] += value;
                    want[i] += (uint)(value ^ key) * ((value ^ key) >> 32);
                }
            }
            fixed (ulong* l = lanes)
            fixed (byte* s = secret, d = (byte[])[.. data, 0]) {
                Assert.Equal((long)(data.Length - at), native.Call("add", (nint)l, (nint)s, (nint)d, data.Length, from, odd), $"case {k}: the bytes left");
            }
            Assert.Equal(string.Join(' ', want), string.Join(' ', lanes), $"case {k}: the lanes after {at / 64} stripes from {from}");
        }
    }
}
