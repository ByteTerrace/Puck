// The C# side of the comparison with Puck and C++. The rules and the commands are in ../README.md.
//
//     rivals [--quick] [--clock] [--only <start of a workload's name>]

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

internal static class Rivals
{
    // ---- What every row shares, the same in all three programs

    private static readonly int[] Sizes = [1 << 14, 1 << 20, 1 << 26];
    private static readonly string[] SizeNames = ["16KiB", "1MiB", "64MiB"];
    private static readonly int[] MapEntries = [512, 32768, 2097152];
    private static readonly string[] MapNames = ["512", "32768", "2097152"];

    private const long Second = 1_000_000_000;
    private const long LeastRepeat = Second / 5;
    // Longer than in the other two, so that the tiered JIT has replaced its first code before anything is timed.
    private const long LeastWarm = Second / 2;
    private const int Repeats = 7;

    private const ulong DigestStart = 0xcbf29ce484222325;
    private const ulong DigestPrime = 0x100000001b3;

    private static ulong Folded(ulong digest, ulong value) => unchecked((digest ^ value) * DigestPrime);

    private static ulong FoldedAll(ulong digest, IEnumerable<ulong> of)
    {
        foreach (var x in of) digest = Folded(digest, x);
        return digest;
    }

    private static ulong FoldedBytes(ulong digest, ReadOnlySpan<byte> of)
    {
        foreach (var x in of) digest = Folded(digest, x);
        return digest;
    }

    // SplitMix64. Each set of inputs has a stream of its own, a number that is the state before the first draw.
    private struct Draw(ulong state)
    {
        private ulong _state = state;

        public ulong Next()
        {
            unchecked
            {
                _state += 0x9E3779B97F4A7C15;
                var z = _state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
                return z ^ (z >> 31);
            }
        }
    }

    // ---- Measuring

    private static bool _quick;
    private static bool _clock;
    private static readonly Func<ulong> Nothing = () => 0;
    private static string _only = "";

    private static long Now() => Stopwatch.GetTimestamp();

    private static long Nanoseconds(long ticks) => (long)((Int128)ticks * Second / Stopwatch.Frequency);

    private static bool Wanted(string group) =>
        group.StartsWith(_only, StringComparison.Ordinal) || _only.StartsWith(group, StringComparison.Ordinal);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Offer(string name, string size, long operations, Func<ulong> run, Func<ulong, ulong> digest,
        Action? restore = null)
    {
        if (!name.StartsWith(_only, StringComparison.Ordinal)) return;
        // What the rows before left behind is collected here and not in the time of this one.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        ulong last = 0;
        long warm = _quick ? 0 : LeastWarm;
        long warmed = 0;
        var begun = Now();
        while (warmed == 0 || Nanoseconds(Now() - begun) < warm)
        {
            restore?.Invoke();
            last = run();
            warmed++;
        }
        long chunk = _quick ? 1 : warmed / 500 + 1;
        long least = _quick ? 0 : LeastRepeat;
        var count = _quick ? 1 : Repeats;
        var samples = new long[count];
        var calls = new long[count];
        for (var r = 0; r < count; r++)
        {
            long total = 0, done = 0;
            while (done == 0 || Nanoseconds(total) < least)
            {
                if (restore is not null)
                {
                    restore();
                    var from = Now();
                    last = run();
                    total += Now() - from;
                    done++;
                }
                else
                {
                    var from = Now();
                    for (long i = 0; i < chunk; i++) last = run();
                    total += Now() - from;
                    done += chunk;
                }
            }
            // In ten-thousandths of a nanosecond for each operation.
            samples[r] = (long)((Int128)Nanoseconds(total) * 10000 / ((Int128)done * operations));
            calls[r] = done;
        }
        PrintRow(name, size, samples, digest(last));
        if (!_clock || restore is null) return;
        // The same calls again with an operation that does nothing.
        for (var r = 0; r < count; r++)
        {
            long total = 0;
            for (long i = 0; i < calls[r]; i++)
            {
                restore();
                var from = Now();
                last = Nothing();
                total += Now() - from;
            }
            samples[r] = (long)((Int128)Nanoseconds(total) * 10000 / ((Int128)calls[r] * operations));
        }
        PrintRow(name + "_clock", size, samples, Folded(DigestStart, last));
    }

    private static void PrintRow(string name, string size, long[] samples, ulong digest)
    {
        Array.Sort(samples);
        Console.WriteLine($"{name} {size} {Time(samples[0])} {Time(samples[samples.Length / 2])} {digest:x16}");
    }

    private static string Time(long tenths) =>
        string.Create(CultureInfo.InvariantCulture, $"{tenths / 10000}.{tenths % 10000:0000}");

    // ---- SHA-256, written here as in the C++ program: the plain algorithm of FIPS 180-4, without the SHA instructions

    private static readonly uint[] RoundConstants =
    [
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
        0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
        0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
        0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
        0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
        0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
    ];

    private static void Compress(Span<uint> state, ReadOnlySpan<byte> block)
    {
        Span<uint> w = stackalloc uint[64];
        for (var i = 0; i < 16; i++)
            w[i] = (uint)block[4 * i] << 24 | (uint)block[4 * i + 1] << 16 | (uint)block[4 * i + 2] << 8 |
                   block[4 * i + 3];
        for (var i = 16; i < 64; i++)
        {
            var early = uint.RotateRight(w[i - 15], 7) ^ uint.RotateRight(w[i - 15], 18) ^ (w[i - 15] >> 3);
            var late = uint.RotateRight(w[i - 2], 17) ^ uint.RotateRight(w[i - 2], 19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16] + early + w[i - 7] + late;
        }
        uint a = state[0], b = state[1], c = state[2], d = state[3];
        uint e = state[4], f = state[5], g = state[6], h = state[7];
        var k = RoundConstants;
        for (var i = 0; i < 64; i++)
        {
            var t1 = h + (uint.RotateRight(e, 6) ^ uint.RotateRight(e, 11) ^ uint.RotateRight(e, 25)) +
                     ((e & f) ^ (~e & g)) + k[i] + w[i];
            var t2 = (uint.RotateRight(a, 2) ^ uint.RotateRight(a, 13) ^ uint.RotateRight(a, 22)) +
                     ((a & b) ^ (a & c) ^ (b & c));
            h = g;
            g = f;
            f = e;
            e = d + t1;
            d = c;
            c = b;
            b = a;
            a = t1 + t2;
        }
        state[0] += a;
        state[1] += b;
        state[2] += c;
        state[3] += d;
        state[4] += e;
        state[5] += f;
        state[6] += g;
        state[7] += h;
    }

    private static void Sha256Here(ReadOnlySpan<byte> data, Span<byte> output)
    {
        Span<uint> state =
            [0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19];
        var at = 0;
        for (; data.Length - at >= 64; at += 64) Compress(state, data.Slice(at, 64));
        Span<byte> last = stackalloc byte[128];
        last.Clear();
        var left = data.Length - at;
        data[at..].CopyTo(last);
        last[left] = 0x80;
        var end = left < 56 ? 64 : 128;
        var bits = (ulong)data.Length * 8;
        for (var i = 0; i < 8; i++) last[end - 1 - i] = (byte)(bits >> (8 * i));
        for (var i = 0; i < end; i += 64) Compress(state, last.Slice(i, 64));
        for (var i = 0; i < 8; i++)
            for (var j = 0; j < 4; j++) output[4 * i + j] = (byte)(state[i] >> (24 - 8 * j));
    }

    // ---- CRC-32 of IEEE 802.3, written here: System.IO.Hashing is a package of its own and not part of the SDK

    private static readonly uint[] CrcRows = MakeCrcRows();

    private static uint[] MakeCrcRows()
    {
        var rows = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var crc = i;
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xEDB88320u : 0);
            rows[i] = crc;
        }
        return rows;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var rows = CrcRows;
        var crc = 0xFFFFFFFFu;
        foreach (var x in data) crc = (crc >> 8) ^ rows[(byte)(crc ^ x)];
        return ~crc;
    }

    // ---- Rows

    private static void BytesRows(string name, ulong stream)
    {
        if (!Wanted(name)) return;
        for (var s = 0; s < 3; s++)
        {
            var data = new byte[Sizes[s]];
            var pattern = new byte[8];
            if (name == "find")
            {
                var d = new Draw(stream);
                for (var i = 0; i < data.Length; i++) data[i] = (byte)('a' + d.Next() % 16);
                var p = new Draw(stream + 1);
                for (var i = 0; i < 8; i++) pattern[i] = (byte)('a' + p.Next() % 16);
                pattern.CopyTo(data, data.Length - 8);
            }
            else
            {
                var d = new Draw(stream);
                ulong word = 0;
                for (var i = 0; i < data.Length; i++)
                {
                    if (i % 8 == 0) word = d.Next();
                    data[i] = (byte)(word >> (8 * (i % 8)));
                }
            }
            Func<ulong, ulong> lastAlone = last => Folded(DigestStart, last);
            if (name is "sha256" or "sha256_software")
            {
                var output = new byte[32];
                Func<ulong> run = name == "sha256"
                    ? () =>
                    {
                        SHA256.HashData(data, output);
                        return BitConverter.ToUInt64(output);
                    }
                    : () =>
                    {
                        Sha256Here(data, output);
                        return BitConverter.ToUInt64(output);
                    };
                Offer(name, SizeNames[s], data.Length, run, _ => FoldedBytes(DigestStart, output));
            }
            else if (name == "crc32_textbook")
            {
                Offer(name, SizeNames[s], data.Length, () => Crc32(data), lastAlone);
            }
            else
            {
                // -1, which says that the pattern is nowhere, becomes the number with all bits set.
                Offer(name, SizeNames[s], data.Length, () => unchecked((ulong)(long)data.AsSpan().IndexOf(pattern)),
                    lastAlone);
            }
        }
    }

    private enum Big { Product, Divide, ToText, FromText }

    // The words of a number that is not negative, in as many places as [to] has.
    private static void Words(BigInteger of, Span<ulong> to)
    {
        for (var i = 0; i < to.Length; i++)
        {
            to[i] = (ulong)(of & ulong.MaxValue);
            of >>= 64;
        }
    }

    private static ulong FoldedNumbers(ulong digest, BigInteger[] numbers, int words)
    {
        var to = new ulong[words];
        foreach (var number in numbers)
        {
            Words(number, to);
            digest = FoldedAll(digest, to);
        }
        return digest;
    }

    private static BigInteger[] Numbers(int count, int words, ulong stream, int top)
    {
        var d = new Draw(stream);
        var all = new BigInteger[count];
        var bytes = new byte[words * 8];
        var drawn = new ulong[count * words];
        for (var i = 0; i < drawn.Length; i++)
        {
            var x = d.Next();
            drawn[i] = (i + 1) % words == 0 ? x | 1UL << 63 : x;
        }
        // A number of fewer words than the pool's, which is a divisor, has its highest bit set too.
        for (var i = 0; i < count; i++)
        {
            drawn[i * words + top - 1] |= 1UL << 63;
            Buffer.BlockCopy(drawn, i * words * 8, bytes, 0, top * 8);
            all[i] = new BigInteger(bytes.AsSpan(0, top * 8), isUnsigned: true, isBigEndian: false);
        }
        return all;
    }

    private static void BigRow(string name, string size, int words, int count, Big kind)
    {
        var half = words / 2;
        var a = Numbers(count, words, (ulong)(100 + words), words);
        var b = Numbers(count, words, (ulong)(200 + words), kind == Big.Divide ? half : words);
        var results = new BigInteger[count];
        var remainders = new BigInteger[count];
        var texts = new string[count];
        ulong Write()
        {
            ulong total = 0;
            for (var i = 0; i < count; i++)
            {
                texts[i] = a[i].ToString(CultureInfo.InvariantCulture);
                total += (ulong)texts[i].Length;
            }
            return total;
        }
        switch (kind)
        {
            case Big.Product:
                Offer(name, size, count, () =>
                {
                    for (var i = 0; i < count; i++) results[i] = a[i] * b[i];
                    return (ulong)count;
                }, last => FoldedNumbers(Folded(DigestStart, last), results, 2 * words));
                break;
            case Big.Divide:
                Offer(name, size, count, () =>
                {
                    for (var i = 0; i < count; i++) (results[i], remainders[i]) = BigInteger.DivRem(a[i], b[i]);
                    return (ulong)count;
                }, last => FoldedNumbers(FoldedNumbers(Folded(DigestStart, last), results, half + 1), remainders, words));
                break;
            case Big.ToText:
                Offer(name, size, count, Write, last =>
                {
                    var digest = Folded(DigestStart, last);
                    foreach (var text in texts)
                        foreach (var c in text) digest = Folded(digest, c);
                    return digest;
                });
                break;
            case Big.FromText:
                Write();
                Offer(name, size, count, () =>
                {
                    for (var i = 0; i < count; i++)
                        results[i] = BigInteger.Parse(texts[i], NumberStyles.None, CultureInfo.InvariantCulture);
                    return (ulong)count;
                }, last => FoldedNumbers(Folded(DigestStart, last), results, words));
                break;
        }
    }

    private static void BigRows()
    {
        int[] widths = [4, 64, 256];
        int[] counts = [64, 16, 4];
        string[] widthNames = ["256bit", "4096bit", "16384bit"];
        // The largest product is the largest that Puck's library takes.
        if (Wanted("big_product"))
        {
            BigRow("big_product", "256bit", 4, 64, Big.Product);
            BigRow("big_product", "4096bit", 64, 16, Big.Product);
            BigRow("big_product", "8192bit", 128, 8, Big.Product);
        }
        (string Name, Big Kind)[] rest =
            [("big_divide", Big.Divide), ("big_to_text", Big.ToText), ("big_from_text", Big.FromText)];
        foreach (var (name, kind) in rest)
        {
            if (!Wanted(name)) continue;
            for (var s = 0; s < 3; s++) BigRow(name, widthNames[s], widths[s], counts[s], kind);
        }
    }

    // The kinds of keys: drawn, in order already, and of 16 values.
    private static void SortRows<T>(string[] names, int kind, ulong stream, Func<int, ulong> stepOf,
        Func<ulong, ulong, ulong, T> key) where T : unmanaged, IBinaryInteger<T>
    {
        var name = names[kind];
        if (!Wanted(name)) return;
        for (var s = 0; s < 3; s++)
        {
            var n = Sizes[s] / Unsafe.SizeOf<T>();
            var input = new T[n];
            var keys = new T[n];
            var d = new Draw(stream + (ulong)kind);
            var step = stepOf(n);
            for (var i = 0; i < n; i++) input[i] = key(d.Next(), (ulong)i, step);
            Offer(name, SizeNames[s], n, () =>
                {
                    keys.AsSpan().Sort();
                    return 1;
                },
                last =>
                {
                    var digest = Folded(DigestStart, last);
                    foreach (var x in keys) digest = Folded(digest, ulong.CreateTruncating(x));
                    return digest;
                },
                () => input.CopyTo(keys.AsSpan()));
        }
    }

    private static void ListRows()
    {
        if (!Wanted("list_")) return;
        // A list of one value, whose only push has to get room first.
        var few = new ulong[] { 500 };
        var first = new List<ulong>();
        Offer("list_first", "8B", 1, () =>
        {
            first = new List<ulong>();
            foreach (var x in few) first.Add(x);
            return (ulong)first.Count;
        }, last => FoldedAll(Folded(DigestStart, last), first));
        for (var s = 0; s < 3; s++)
        {
            var n = Sizes[s] / 8;
            var values = new ulong[n];
            var d = new Draw(500);
            for (var i = 0; i < n; i++) values[i] = d.Next();
            var list = new List<ulong>();
            ulong Append()
            {
                list = new List<ulong>();
                foreach (var x in values) list.Add(x);
                return (ulong)list.Count;
            }
            Offer("list_append", SizeNames[s], n, Append, last => FoldedAll(Folded(DigestStart, last), list));
            Append();
            Offer("list_sum", SizeNames[s], n, () =>
            {
                ulong total = 0;
                foreach (var x in list) total += x;
                return total;
            }, last => Folded(DigestStart, last));
            Offer("list_pop", SizeNames[s], n, () =>
                {
                    ulong total = 0;
                    while (list.Count > 0)
                    {
                        total += list[^1];
                        list.RemoveAt(list.Count - 1);
                    }
                    return total;
                },
                last => Folded(Folded(DigestStart, last), (ulong)list.Count),
                () =>
                {
                    list.Clear();
                    list.AddRange(values);
                });
        }
    }

    private static void Shuffle(ulong[] of, ulong stream)
    {
        var d = new Draw(stream);
        for (var i = of.Length - 1; i >= 1; i--)
        {
            var j = (int)(d.Next() % (ulong)(i + 1));
            (of[i], of[j]) = (of[j], of[i]);
        }
    }

    private static void MapRows()
    {
        if (!Wanted("map_")) return;
        for (var s = 0; s < 3; s++)
        {
            var n = MapEntries[s];
            var keys = new ulong[n];
            var values = new ulong[n];
            var absent = new ulong[n];
            var key = new Draw(600);
            var value = new Draw(601);
            var other = new Draw(602);
            for (var i = 0; i < n; i++)
            {
                keys[i] = key.Next();
                values[i] = value.Next();
                absent[i] = other.Next();
            }
            var lookups = (ulong[])keys.Clone();
            var shuffled = (ulong[])keys.Clone();
            Shuffle(lookups, 603);
            Shuffle(shuffled, 604);
            var victims = shuffled[..(n / 2)];
            var map = new Dictionary<ulong, ulong>();
            void Fill()
            {
                for (var i = 0; i < n; i++) map[keys[i]] = values[i];
            }
            ulong Insert()
            {
                map = new Dictionary<ulong, ulong>();
                Fill();
                return (ulong)map.Count;
            }
            ulong Table(ulong last)
            {
                ulong total = 0;
                foreach (var (k, v) in map) total = unchecked(total + Folded(Folded(DigestStart, k), v));
                return Folded(Folded(Folded(DigestStart, last), (ulong)map.Count), total);
            }
            Offer("map_insert", MapNames[s], n, Insert, Table);
            Insert();
            Offer("map_find", MapNames[s], n, () =>
            {
                ulong total = 0;
                foreach (var k in lookups)
                    if (map.TryGetValue(k, out var v)) total += v;
                return total;
            }, last => Folded(DigestStart, last));
            Offer("map_miss", MapNames[s], n, () =>
            {
                ulong missed = 0;
                foreach (var k in absent)
                    if (!map.ContainsKey(k)) missed++;
                return missed;
            }, last => Folded(DigestStart, last));
            Offer("map_remove", MapNames[s], n / 2, () =>
                {
                    ulong removed = 0;
                    foreach (var k in victims)
                        if (map.Remove(k)) removed++;
                    return removed;
                },
                Table,
                () =>
                {
                    map.Clear();
                    Fill();
                });
        }
    }

    private static int Main(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--quick") _quick = true;
            else if (args[i] == "--clock") _clock = true;
            else if (args[i] == "--only" && i + 1 < args.Length) _only = args[++i];
            else
            {
                Console.Error.WriteLine("rivals [--quick] [--clock] [--only <start of a name>]");
                return 2;
            }
        }
        // Not a row: which runtime ran, and whether it was compiled ahead of time.
        Console.Error.WriteLine($".NET {Environment.Version}, " +
                                (RuntimeFeature.IsDynamicCodeSupported ? "JIT" : "Native AOT"));
        BytesRows("sha256", 1);
        BytesRows("sha256_software", 1);
        BytesRows("crc32_textbook", 2);
        BytesRows("find", 3);
        BigRows();
        string[] names32 = ["sort_u32_random", "sort_u32_sorted", "sort_u32_equal"];
        string[] names64 = ["sort_u64_random", "sort_u64_sorted", "sort_u64_equal"];
        for (var kind = 0; kind < 3; kind++)
        {
            var k = kind;
            // As many keys as each size has, and the step between two keys that are in order already.
            SortRows(names32, k, 300, (n) => (1UL << 32) / (ulong)n,
                (x, i, step) => (uint)(k == 0 ? x >> 32 : k == 1 ? i * step + x % step : x % 16));
        }
        for (var kind = 0; kind < 3; kind++)
        {
            var k = kind;
            SortRows(names64, k, 400, (n) => ulong.MaxValue / (ulong)n,
                (x, i, step) => k == 0 ? x : k == 1 ? i * step + x % step : x % 16);
        }
        ListRows();
        MapRows();
        return 0;
    }
}
