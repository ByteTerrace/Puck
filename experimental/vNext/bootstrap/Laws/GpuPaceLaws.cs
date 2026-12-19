using System.Globalization;
using System.Text.RegularExpressions;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The pacer's clock (spec/frame.md §6), fed through the gpu module's own code with no device: the first pixels a surface
/// reports (IMAGE_FIRST_PIXEL_OUT) while they pass the check, else present_wait2's returns. Deterministic on any machine.
/// </summary>
public static unsafe class GpuPaceLaws {
    // The gpu block's layout is gpu.puck's constants, read from the source so the law follows them.
    static readonly Lazy<Dictionary<string, long>> Offsets = new(() => Regex.Matches(File.ReadAllText(Path.Combine(Paths.Root, "src", "gpu", "gpu.puck")),
        @"^const (\w+): u(?:64|32) = (\d+)", RegexOptions.Multiline).ToDictionary(m => m.Groups[1].Value, m => long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)));
    static long O(string name) => Offsets.Value.TryGetValue(name, out var v) ? v : throw new LawFailure($"gpu.puck has no constant {name}");

    static readonly Lazy<MappedModules> Code = new(() => new MappedModules(MappedModules.Node.Value, OperatingSystem.IsWindows() ? "Win" : "Linux", "Gpu"));
    const ulong Base = 1_000_000_000;      // now_ns is never near 0

    /// <summary>A gpu block with one display and up to four swapchains, as build leaves them, and the calls the law makes.</summary>
    sealed class Block : IDisposable {
        readonly Room room = new(65536);
        readonly ulong cycle;
        readonly ulong interval;
        readonly bool timing;
        public byte* At => room.At;
        public uint Current => *(uint*)(At + O("current"));
        public nint Chain(uint k) => (nint)(At + O("chains") + (k & 3) * 256);
        byte* Display(uint k) => At + O("displays") + (k & 3) * 64;

        public Block(ulong cycle, ulong interval, bool timing, bool wait2 = true) {
            (this.cycle, this.interval, this.timing) = (cycle, interval, timing);
            *(uint*)(At + O("features")) = (wait2 ? 1u : 0) | (timing ? 16u : 0);
            Swap(0);
        }

        /// <summary>A new swapchain k becomes the current one, its display what the last one's was (gpu.puck, build).</summary>
        public void Swap(uint k) {
            new Span<byte>(Display(k), 64).Clear();
            *(ulong*)(Display(k) + O("d_cycle")) = cycle;
            *(ulong*)(Display(k) + O("d_interval")) = interval;
            *(uint*)(Chain(k) + O("c_state")) = 1;
            *(uint*)(Chain(k) + O("c_clock")) = timing ? 1000208000u : 0;
            *(uint*)(At + O("current")) = k;
        }

        public uint Trust(uint k) => *(uint*)(Display(k) + O("d_trust"));
        byte* Row(ulong id) => At + O("costs") + (long)(id & 63) * 128;
        public ulong Seen(ulong id) => *(ulong*)(Row(id) + O("k_seen"));
        public uint Source(ulong id) => *(uint*)(Row(id) + O("k_source"));

        /// <summary>Present id, due to start at start, as present_frame leaves its record and the pacing ring.</summary>
        public void Present(ulong id, ulong start) {
            var row = Row(id);
            new Span<byte>(row, 128).Clear();
            *(ulong*)(row + O("k_id")) = id;
            *(ulong*)(row + O("k_start")) = start;
            *(ulong*)(At + O("present_id")) = id;
            var ring = At + O("pacing") + (long)(id & 15) * 16;
            *(ulong*)ring = id;
            *(uint*)(ring + 8) = Current;
        }

        public uint Scanned(uint k, ulong id, ulong seen) => (uint)Code.Value.Call("Gpu", "first_pixel", (long)At, Chain(k), (long)id, (long)seen);
        public uint Completed(uint k, ulong id, ulong at) => (uint)Code.Value.Call("Gpu", "took_effect", (long)At, Chain(k), (long)id, (long)at);
        public ulong Anchor => Code.Value.Call("Gpu", "refresh_anchor", (long)At);
        public ulong Cycle => Code.Value.Call("Gpu", "paced_cycle", (long)At);
        public uint Clock => (uint)Code.Value.Call("Gpu", "clock_source", (long)At);
        public ulong Start(ulong now) => Code.Value.Call("Gpu", "next_start", (long)At, (long)now);
        public void ModeCycle(ulong cycle) => Code.Value.Call("Gpu", "mode_cycle", (long)At, (long)cycle);
        public void Dispose() => room.Dispose();
    }

    static readonly string[] Why = ["", "before-start", "not-later", "off-grid"];

    /// <summary>
    /// spec/vectors/scanout/turing-dwm.txt, the reports an RTX 2060 gave: on each swapchain the pacer trusts them until the
    /// first that fails the check, and from there reads nothing of them: no record's first pixel, no move of the anchor. The
    /// anchor ends at the newest report it trusted, and the clock is present_wait2's, whose returns then place the refreshes.
    /// </summary>
    [Law("gpu/scanout-trust")]
    public static void ScanoutTrust() {
        var lines = File.ReadAllLines(Path.Combine(Paths.Vectors, "scanout", "turing-dwm.txt")).Where(l => l.Length > 0 && l[0] != '#').ToList();
        var cycle = ulong.Parse(lines.Single(l => l.StartsWith("display fixed ", StringComparison.Ordinal))[14..], CultureInfo.InvariantCulture);
        var expected = lines.Where(l => l.StartsWith("expect untrusted ", StringComparison.Ordinal)).Select(l => l.Split(' ')).ToDictionary(w => ulong.Parse(w[2], CultureInfo.InvariantCulture), w => w[3]);
        using var b = new Block(cycle, cycle, timing: true);
        uint k = 0;
        var failed = new HashSet<uint>();
        ulong newest = 0;
        ulong last = 0;
        var used = new List<ulong>();
        foreach (var l in lines.Where(l => l == "swapchain" || l.StartsWith("present ", StringComparison.Ordinal))) {
            if (l == "swapchain") {
                b.Swap(++k);
                continue;
            }
            var w = l.Split(' ');
            var id = ulong.Parse(w[1], CultureInfo.InvariantCulture);
            b.Present(id, Base + ulong.Parse(w[3], CultureInfo.InvariantCulture));
            last = id;
            if (w.Length < 6) {
                continue;
            }
            var seen = Base + ulong.Parse(w[5], CultureInfo.InvariantCulture);
            var got = b.Scanned(k, id, seen);
            var want = failed.Contains(k) ? 255u : expected.TryGetValue(id, out var why) ? (uint)Array.IndexOf(Why, why) : 0u;
            Assert.Equal(want, got, $"swapchain {k}, present {id}'s report ({(want == 0 ? "trusted" : want == 255 ? "after its swapchain's reports failed" : expected[id])})");
            if (want == 0) {
                newest = Math.Max(newest, seen);
                used.Add(id);
                Assert.Equal((seen, 1u), (b.Seen(id), b.Source(id)), $"present {id}: its record's first pixel is the trusted report");
            } else {
                failed.Add(k);
                Assert.Equal((0UL, 0u), (b.Seen(id), b.Source(id)), $"present {id}: an untrusted report is in no record");
            }
            Assert.Equal(newest, b.Anchor, $"after present {id}'s report the anchor is the newest trusted one");
        }
        Assert.Equal(3, failed.Count, "each of the three swapchains failed the check");
        Assert.Equal(Why[(int)b.Trust(k)], expected.Where(e => e.Key > 180).Single().Value, "the last swapchain says why");
        Assert.Equal(2u, b.Clock, "the clock is present_wait2's once the first pixels are not trusted");
        // present_wait2's returns now place the refreshes and fill the records.
        for (var i = 1UL; i <= 4; i++) {
            var start = Base + (last + i) * cycle;
            b.Present(last + i, start);
            Assert.Equal(0u, b.Completed(k, last + i, start + 4_200_000), $"present {last + i}'s return is used");
            Assert.Equal((start + 4_200_000, 2u), (b.Seen(last + i), b.Source(last + i)), $"present {last + i}: its record has present_wait2's return");
            Assert.Equal(start + 4_200_000, b.Anchor, "the anchor follows present_wait2's returns");
        }
        Console.WriteLine($"scanout-trust: trusted presents {string.Join(" ", used)}; untrusted from {string.Join(", ", expected.Select(e => $"{e.Key} ({e.Value})"))}; the anchor then follows present_wait2");
    }
}
