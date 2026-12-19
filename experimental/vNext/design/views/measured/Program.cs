// What views cost: dotnet run --project design/views/measured -c Release, from experimental/vNext, on an idle machine.
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Compiler;
using Puck.Formats;
using Puck.Laws;

static unsafe partial class Program {
    static void Main() {
        var heads = File.ReadAllText(Path.Combine(Here(), "heads.puck"));
        Heads("cut's loop ends by its condition", heads);
        Heads("cut's loop is left by return", Cut().Replace(heads, "cut_exit("));

        var today = File.ReadAllText(Path.Combine(Paths.Root, "src", "std", "xxh3.puck"));
        var view = Swap(today, today[today.IndexOf("fn accumulate(", StringComparison.Ordinal)..today.IndexOf("fn scramble(", StringComparison.Ordinal)], File.ReadAllText(Path.Combine(Here(), "accumulate.puck")) + "\n");
        view = Swap(view, "accumulate(lanes, at, address(secret) + taken * 8, now)", "accumulate(lanes, at, now, taken, 0)");
        view = Swap(view, "accumulate(lanes, stripe, address(secret) + 121, 1)", "accumulate(lanes, stripe, 1, 15, 1)");
        Hash("Xxh3.hash, today", today);
        Hash("Xxh3.hash, as views", view);
    }

    // A call of cut, and not the function itself.
    [GeneratedRegex(@"(?<!fn )\bcut\(")]
    private static partial Regex Cut();

    static string Here() => Path.Combine(Paths.Root, "design", "views", "measured");

    static string Swap(string text, string old, string now) =>
        text.Split(old).Length == 2 ? text.Replace(old, now, StringComparison.Ordinal) : throw new InvalidOperationException($"the source no longer says once: {old}");

    static Native Compiled(string text, params string[] called) {
        var c = new Session().Compile([new Source("measured.puck", text)], false);
        return c.Succeeded ? Native.Enter([c.Modules.Values.Single().Pir!], called) : throw new InvalidOperationException(string.Join("\n", c.Diagnostics));
    }

    // The median of 61 trials, and the trials a tenth from each end, in nanoseconds a call.
    static string Time(int calls, Action call) {
        for (var i = 0; i < 10 * calls; i++) {
            call();
        }
        var t = Enumerable.Range(0, 61).Select(_ => {
            var began = Stopwatch.GetTimestamp();
            for (var i = 0; i < calls; i++) {
                call();
            }
            return Stopwatch.GetElapsedTime(began).TotalNanoseconds / calls;
        }).Order().ToArray();
        return $"{t[30]:0} ns ({t[6]:0} to {t[54]:0})";
    }

    static void Heads(string what, string text) {
        using var native = Compiled(text, "today_head", "view_head");
        var good = Encoding.ASCII.GetBytes($"HTTP/1.1 206 Partial Content\r\nContent-Type: application/octet-stream\r\nContent-Length: 65536\r\nContent-Range: bytes 131072-196607/184832000\r\nETag: \"{new string('a', 64)}\"\r\nCache-Control: public, max-age=31536000, immutable\r\nConnection: close\r\n\r\n");
        uint Ask(string f, byte[] head, byte[] info) {
            fixed (byte* h = head, i = info) {
                return (uint)native.Call(f, (nint)h, head.Length, (nint)i);
            }
        }
        // Both answer alike: the head, and 200,000 of it with one to three bytes changed.
        var rng = new Random(3);
        var differ = 0;
        for (var k = 0; k <= 200_000; k++) {
            var head = (byte[])good.Clone();
            for (var n = k == 0 ? 0 : rng.Next(1, 4); n > 0; n--) {
                head[rng.Next(head.Length - 4)] = (byte)" \r\n:-/\"09zA"[rng.Next(11)];
            }
            var (x, y) = (new byte[128], new byte[128]);
            var (a, b) = (Ask("today_head", head, x), Ask("view_head", head, y));
            if (a != b || (a == 0 && !x.AsSpan().SequenceEqual(y))) {
                differ++;
            }
        }
        Console.WriteLine($"{what}: {differ} of 200,001 heads answered differently");
        fixed (byte* h = good, i = new byte[128]) {
            var (head, info) = ((nint)h, (nint)i);
            foreach (var f in new[] { "today_head", "view_head" }) {
                var entry = (delegate* unmanaged<nint, ulong, nint, uint>)native.Entry(f);
                Console.WriteLine($"  {f,-11} {Time(2000, () => entry(head, (ulong)good.Length, info))}, {good.Length} bytes");
            }
        }
    }

    static void Hash(string what, string text) {
        using var native = Compiled(text, "hash");
        var hash = (delegate* unmanaged<nint, ulong, nint, void>)native.Entry("hash");
        var data = new byte[100_001];
        new Random(5).NextBytes(data);
        fixed (byte* d = data, r = new byte[16]) {
            var (from, to) = ((nint)d, (nint)r);
            foreach (var n in new[] { 0, 241, 1024, 1025, 4096, 100_001 }) {
                hash(from, (ulong)n, to);
                if (Xxh3.Of(data.AsSpan(0, n)) != Fingerprint.Read(new ReadOnlySpan<byte>((void*)to, 16))) {
                    throw new InvalidOperationException($"{what} gives another hash of {n} bytes");
                }
            }
            Console.WriteLine($"{what}: {Time(2000, () => hash(from, 4096, to))}, 4 KiB");
        }
    }
}
