using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Compiler;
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
    internal static long O(string name) => Offsets.Value.TryGetValue(name, out var v) ? v : throw new LawFailure($"gpu.puck has no constant {name}");

    static readonly Lazy<MappedModules> Code = new(() => new MappedModules(MappedModules.Node.Value, OperatingSystem.IsWindows() ? "Win" : "Linux", "Gpu"));
    const ulong Base = 1_000_000_000;      // now_ns is never near 0

    /// <summary>A gpu block with one display and up to four swapchains, as build leaves them, and the calls the law makes.</summary>
    sealed class Block : IDisposable {
        readonly Room room = new(65536);
        readonly ulong cycle;
        readonly ulong interval;
        readonly bool timing;
        readonly StringBuilder decided = new();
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
            // build's settle: the new swapchain's first frames are not judged
            *(ulong*)(At + O("pacer") + O("p_judge")) = *(ulong*)(At + O("present_id")) + (ulong)O("settle_frames");
            Wrote($"swapchain {k}");
        }

        /// <summary>Adds what was done, what it gave, and everything the pacer then holds, to the law's record of its decisions.</summary>
        ulong Wrote(string what, ulong gave = 0) {
            ulong P(string name) => *(ulong*)(At + O("pacer") + O(name));
            uint W(string name) => *(uint*)(At + O("pacer") + O(name));
            decided.Append(CultureInfo.InvariantCulture, $"{what} = {gave}; clock {Clock} cycle {Cycle} anchor {Anchor} target {P("p_target")} start {P("p_start")} lead {P("p_lead")} goal {P("p_goal")} extra {P("p_extra")} judge {P("p_judge")} ")
                .Append(CultureInfo.InvariantCulture, $"done {P("p_done")} behind {W("p_behind")} drained {W("p_drained")} failed {W("p_failed")} clear {W("p_clear")} late {W("p_late")} locked {W("p_locked")} trust {Trust(Current):x}\n");
            return gave;
        }

        public string Decisions => decided.ToString();
        public void Decided(string recorded) => Recorded(recorded, Decisions);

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
            // begin_frame's lead: the pacer's, where a clock placed the start, else 0
            var pacer = At + O("pacer");
            *(uint*)(row + O("k_lead")) = *(uint*)(pacer + O("p_locked")) == 0 ? 0 : (uint)Math.Min(*(ulong*)(pacer + O("p_lead")), uint.MaxValue);
            *(ulong*)(At + O("present_id")) = id;
            var ring = At + O("pacing") + (long)(id & 15) * 16;
            *(ulong*)ring = id;
            *(uint*)(ring + 8) = Current;
            Wrote($"present {id} {start}");
        }

        public uint Scanned(uint k, ulong id, ulong seen) => (uint)Wrote($"first pixel {k} {id} {seen}", (uint)Code.Value.Call("Gpu", "first_pixel", (long)At, Chain(k), (long)id, (long)seen));
        public uint Completed(uint k, ulong id, ulong at) => (uint)Wrote($"took effect {k} {id} {at}", (uint)Code.Value.Call("Gpu", "took_effect", (long)At, Chain(k), (long)id, (long)at));
        public ulong Anchor => Code.Value.Call("Gpu", "refresh_anchor", (long)At);
        public ulong Cycle => Code.Value.Call("Gpu", "paced_cycle", (long)At);
        public uint Clock => (uint)Code.Value.Call("Gpu", "clock_source", (long)At);
        public ulong Start(ulong now) => Wrote($"next start {now}", Code.Value.Call("Gpu", "next_start", (long)At, (long)now));
        public void ModeCycle(ulong cycle) {
            Code.Value.Call("Gpu", "mode_cycle", (long)At, (long)cycle);
            Wrote($"mode cycle {cycle}");
        }
        public void Dispose() => room.Dispose();
    }

    /// <summary>The pacer's decisions over a law's inputs, all of them, are the recorded ones: an edit that should change none changes no digest.</summary>
    static void Recorded(string recorded, string decisions) {
        var digest = Digest.Of(Encoding.UTF8.GetBytes(decisions)).ToString()[..16];
        if (Environment.GetEnvironmentVariable("PUCK_PACER") is { Length: > 0 } directory) {
            File.WriteAllText(Path.Combine(directory, digest + ".txt"), decisions);
        }
        Assert.Equal(recorded, digest, "the digest of the pacer's decisions (PUCK_PACER=<directory> writes them there, to compare with another revision's)");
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
        b.Decided("3777b0ad28428114");
        Console.WriteLine($"scanout-trust: trusted presents {string.Join(" ", used)}; untrusted from {string.Join(", ", expected.Select(e => $"{e.Key} ({e.Value})"))}; the anchor then follows present_wait2");
    }

    /// <summary>
    /// The check passes what a good surface reports: a fixed 60 Hz display whose reports are its refreshes, each within
    /// 0.25 ms (the RTX 4070's spread, spec/frame.md §6), with a refresh missed every 50th present; and a variable display,
    /// where reports are never on a grid. Neither is ever given to present_wait2: its returns do not move the anchor.
    /// </summary>
    [Law("gpu/scanout-good")]
    public static void ScanoutGood() {
        const ulong Cycle = 16_666_667;
        var random = new Random(7);
        using (var b = new Block(Cycle, Cycle, timing: true)) {
            ulong refresh = Base;
            for (var id = 1UL; id <= 300; id++) {
                refresh += id % 50 == 0 ? 2 * Cycle : Cycle;
                b.Present(id, refresh - 4_000_000 + (ulong)random.Next(0, 300_000));
                var seen = refresh + (ulong)random.Next(-250_000, 250_000);
                Assert.Equal(0u, b.Scanned(0, id, seen), $"fixed display: present {id}'s report is trusted");
                Assert.Equal(seen, b.Anchor, $"fixed display: present {id}'s report is the anchor");
            }
            var anchor = b.Anchor;
            b.Present(301, refresh + Cycle - 4_000_000);
            Assert.Equal(254u, b.Completed(0, 301, refresh + Cycle), "a return is not used while the first pixels are trusted");
            Assert.Equal((anchor, 1u), (b.Anchor, b.Clock), "nor does it move the anchor: the clock is the first pixels'");
            b.Decided("a26e59b8ce09e97f");
        }
        using (var b = new Block(6_944_444, ulong.MaxValue, timing: true)) {
            ulong at = Base;
            for (var id = 1UL; id <= 300; id++) {
                b.Present(id, at);
                at += 6_944_444 + 300_000 + (ulong)random.Next(0, 9_000_000);
                Assert.Equal(0u, b.Scanned(0, id, at - 2_000_000), $"variable display: present {id}'s report is trusted, though off any grid");
            }
            b.Decided("d23294f823e8d3f0");
        }
    }

    /// <summary>
    /// present_wait2's returns that are not the display's refreshes (an RTX 2060's under DWM came 1 to 10 ms after their frames'
    /// starts, as each was handed over): they fail the same check, and frames then start a cycle apart with no clock, the phase
    /// free, whatever the anchor last was.
    /// </summary>
    [Law("gpu/completions-off-grid")]
    public static void CompletionsOffGrid() {
        const ulong Cycle = 16_666_667;
        var random = new Random(17);
        using var b = new Block(Cycle, Cycle, timing: false);
        Assert.Equal(2u, b.Clock, "with no first pixels the clock is present_wait2's");
        ulong failed = 0;
        for (var id = 1UL; id <= 40 && failed == 0; id++) {
            var start = Base + id * Cycle;
            b.Present(id, start);
            var why = b.Completed(0, id, start + (ulong)random.Next(1_000_000, 10_000_000));
            if (why != 0) {
                Assert.Equal(3u, why, $"present {id}'s return is off the refresh grid");
                failed = id;
            }
        }
        Assert.True(failed > 1, "the returns fail the check");
        Assert.Equal(0u, b.Clock, "and the pacer has no clock");
        Assert.Equal(255u, b.Completed(0, failed + 1, Base + (failed + 1) * Cycle + 4_000_000), "later returns are not used");
        var at = b.Start(Base + (failed + 2) * Cycle);
        var next = b.Start(at + 1_000_000);
        Assert.Equal(at + Cycle, next, "frames start a cycle apart, the phase free");
        b.Decided("497f535981a4e587");
    }

    /// <summary>
    /// No clock (Intel's Windows driver: no present_wait2 and no present timing): frames start the display mode's cycle apart by
    /// the processor's clock, phase free, never closer even after a late one, and acquire under FIFO is the only bound on the
    /// queue: with a panel slower than the mode says, the queue fills to the swapchain's images and acquire then holds the frames.
    /// With no cycle known at all, frames start at once.
    /// </summary>
    [Law("gpu/no-clock-pace")]
    public static void NoClockPace() {
        const ulong Mode = 16_949_152;        // the Surface's Dell at 59 Hz
        const ulong Panel = 17_100_000;       // a panel a little slower than its mode, so the queue fills
        const int Images = 3;
        var random = new Random(13);
        using var b = new Block(0, 0, timing: false, wait2: false);
        Assert.Equal((0u, 0UL), (b.Clock, b.Cycle), "no clock and no cycle");
        Assert.Equal(Base + 5, b.Start(Base + 5), "with no cycle known a frame starts at once");
        b.ModeCycle(Mode);
        Assert.Equal(Mode, b.Cycle, "the display mode's cycle");
        ulong now = Base + 10_000_000, flipped = Base;
        int queued = 0, most = 0, held = 0;
        ulong last = 0;
        var gaps = new List<ulong>();
        for (var id = 1UL; id <= 600; id++) {
            var at = b.Start(now);
            Assert.True(at >= now, $"frame {id} starts no earlier than now");
            if (last != 0) {
                gaps.Add(at - last);
            }
            last = at;
            now = at;
            // acquire: an image is free while fewer than Images - 1 wait behind the one on screen
            void Flip(ulong until) {
                while (flipped + Panel <= until) {
                    flipped += Panel;
                    queued = Math.Max(queued - 1, 0);
                }
            }
            Flip(now);
            if (queued >= Images - 1) {
                held++;
                now = flipped + Panel;
                Flip(now);
            }
            b.Present(id, at);
            now += (ulong)(id % 97 == 0 ? 30_000_000 : random.Next(1_000_000, 6_000_000));
            Flip(now);
            queued++;
            most = Math.Max(most, queued);
        }
        Assert.True(gaps.All(g => g >= Mode), $"no two starts closer than the mode's cycle: the least {gaps.Min()} ns");
        Assert.True(gaps.Count(g => g == Mode) > 500, $"starts a cycle apart but after a late frame or a held acquire: {gaps.Count(g => g == Mode)} of {gaps.Count}");
        Assert.True(most <= Images - 1, $"the queue stays within the swapchain's images: at most {most} waiting");
        Assert.True(held > 0, "acquire held frames, the queue's only bound");
        b.Decided("d6b636e73dd92869");
        Console.WriteLine($"no-clock-pace: starts {gaps.Min() / 1e6:F3} to {gaps.Max() / 1e6:F3} ms apart, {gaps.Count(g => g == Mode)} of {gaps.Count} exactly the mode's cycle; at most {most} waiting, acquire held {held} frames");
    }

    /// <summary>
    /// A display that says nothing (KWin's XWayland: no present timing): present_wait2's returns of consecutive presents
    /// measure its cycle and place its refreshes, and both carry over a swapchain's replacement until the new one's returns come.
    /// </summary>
    [Law("gpu/completions-pace")]
    public static void CompletionsPace() {
        const ulong Cycle = 16_666_667;
        var random = new Random(11);
        using var b = new Block(0, 0, timing: false);
        Assert.Equal((0UL, 2u), (b.Cycle, b.Clock), "before any return no cycle is known, and the clock is present_wait2's");
        ulong refresh = Base;
        for (var id = 1UL; id <= 40; id++) {
            refresh += Cycle;
            b.Present(id, refresh - 3 * Cycle);
            Assert.Equal(0u, b.Completed(0, id, refresh + (ulong)random.Next(0, 200_000)), $"present {id}'s return is used");
        }
        Assert.True(Math.Abs((double)b.Cycle - Cycle) < 100_000, $"the returns measure the cycle: {b.Cycle} ns");
        var (cycle, anchor) = (b.Cycle, b.Anchor);
        b.Swap(1);
        b.Present(41, refresh + Cycle - 4_000_000);
        Assert.Equal((cycle, anchor), (b.Cycle, b.Anchor), "a new swapchain keeps the cycle and the anchor until its own returns come");
        Assert.Equal(0u, b.Completed(1, 41, refresh + Cycle + 50_000), "the new swapchain's first return is used");
        Assert.Equal(refresh + Cycle + 50_000, b.Anchor, "and places the refreshes");
        b.Decided("65bbae701532110c");
    }
    /// <summary>
    /// A new swapchain from its first frame on a display that says nothing (KWin's XWayland: no present timing): a FIFO queue
    /// that flips one present a refresh, present n - 2 waited on (its return the pacer's clock once it waited), and pace's own
    /// wait for the oldest present (observe), frames that cost 1 to 3 ms. The pacer never starts frames faster than the best cycle it knows, from frame 1: the display mode's
    /// (Os) where it is given, else a provisional one from the first two returns, so the queue never fills before the first
    /// target and no start is skipped to drain it; once a clock places the refreshes, the first start on their grid may come
    /// early. Both ways, over 300 frames: from the first flip on every refresh shows a new frame (none twice, which a player sees
    /// as a hitch) and never more than one present waits behind the one on screen; and no two starts are more than 1.5
    /// refreshes apart, after the first two with the mode's cycle, and from the settled cycle with none.
    /// </summary>
    [Law("gpu/startup-paced")]
    public static void StartupPaced() => Startup(16_683_350);

    /// <summary>gpu/startup-paced with the display mode's cycle (Os) given, or with none (0).</summary>
    static void Startup(ulong given) {
        const ulong Refresh = 16_684_000;      // this Steam Machine's HDMI at 59.94 Hz, as present_wait2 measures it
        foreach (var mode in new[] { given }) {
            var random = new Random(17);
            using var b = new Block(0, 0, timing: false);
            if (mode != 0) {
                b.ModeCycle(mode);
            }
            ulong phase = Base + 7_300_000;    // the first refresh after now: an arbitrary phase
            ulong now = Base;
            var flips = new Dictionary<ulong, ulong>();
            ulong lastFlip = 0;
            ulong done = 0;
            int most = 0;
            var settled = mode != 0 ? 2 : -1;          // the start from which the start-gap criterion holds
            var starts = new List<ulong>();
            for (var id = 1UL; id <= 300; id++) {
                var at = b.Start(now);
                // pace's observe: while it waits for the start it waits for its oldest present not known to have taken effect,
                // until a little before the start; one that flips in that window returns then (a time for the clock), one that
                // already had is done with no time
                for (var round = 0; round < 4 && done + 1 < id; round++) {
                    var next = done + 1;
                    if (flips[next] <= now) {
                        done = next;
                        continue;
                    }
                    if (flips[next] + 2_000_000 >= at) {
                        break;
                    }
                    b.Completed(0, next, flips[next] + (ulong)random.Next(50_000, 400_000));
                    done = next;
                }
                starts.Add(at);
                if (settled < 0 && b.Cycle != 0) {
                    settled = starts.Count;              // the first start the settled cycle placed, and the gaps after it
                }
                now = at;
                b.Present(id, at);
                // 1 to 3 ms: within the 4 ms margin, all a pacer can plan for where the surface reports no QUEUE_OPERATIONS_END
                // (KWin's XWayland: no present timing, so no frame's cost is known and the lead is the margin alone)
                now += (ulong)random.Next(1_000_000, 3_000_000);
                // FIFO: the present flips at the first refresh after it is queued and after the one before it flipped
                var earliest = Math.Max(now, lastFlip + 1);
                var flip = phase + (earliest > phase ? (earliest - phase + Refresh - 1) / Refresh * Refresh : 0);
                flips[id] = flip;
                lastFlip = flip;
                most = Math.Max(most, flips.Count(f => f.Key < id && f.Value > now) );
                // present_wait2 for n - 2 (n - 1 while the pacer knows no cycle, as present_frame waits): the frame thread waits
                // until it flipped; that return is the clock when it waited
                var ago = b.Cycle == 0 || *(uint*)(b.At + O("pacer") + O("p_locked")) == 0 ? 1UL : 2UL;
                if (id > ago && flips[id - ago] > now) {
                    now = flips[id - ago] + (ulong)random.Next(50_000, 400_000);
                    b.Completed(0, id - ago, now);
                    done = Math.Max(done, id - ago);
                }
            }
            var gaps = starts.Zip(starts.Skip(1)).Select(p => p.Second - p.First).ToList();
            var shown = flips.OrderBy(f => f.Key).Select(f => f.Value).ToList();
            var held = shown.Zip(shown.Skip(1)).Select((p, i) => (Refreshes: (p.Second - p.First) / Refresh, Frame: i + 2)).Where(x => x.Refreshes > 1).ToList();
            var name = mode == 0 ? "no cycle known, n - 1 until it settles" : $"mode cycle {mode / 1e6:F3} ms";
            Console.WriteLine($"startup-paced ({name}): first starts apart {string.Join(" ", gaps.Take(6).Select(g => $"{g / 1e6:F2}"))} ms; {held.Count} refreshes repeated a frame{(held.Count == 0 ? "" : $" (before frame {held[0].Frame}, {held[0].Refreshes} refreshes)")}; starts then {gaps.Skip(4).Min() / 1e6:F3} to {gaps.Skip(4).Max() / 1e6:F3} ms apart, at most {most} waiting behind the screen, paced cycle {b.Cycle / 1e6:F3} ms, clock {b.Clock}");
            Assert.True(settled > 0, $"{name}: the cycle settles ({b.Cycle} ns at the end)");
            var worst = gaps.Skip(settled).Select((g, i) => (g, i: i + settled + 2)).OrderByDescending(x => x.g).First();
            Console.WriteLine($"startup-paced ({name}): the start-gap criterion from frame {settled + 1}; the longest gap after it {worst.g / 1e6:F3} ms, before frame {worst.i}");
            Assert.True(worst.g < Refresh * 3 / 2, $"{name}: no start skipped to drain a queue: {worst.g / 1e6:F3} ms before frame {worst.i}");
            Assert.True(held.Count == 0, $"{name}: no refresh shows a frame twice; before frame {(held.Count == 0 ? 0 : held[0].Frame)} one was shown for {(held.Count == 0 ? 0 : held[0].Refreshes)} refreshes");
            Assert.True(most <= 1, $"{name}: at most one present waits behind the one on screen ({most})");
            b.Decided("05006e03d0444801");
        }
    }

    /// <summary>
    /// Anything at all, in any order: presents, first pixels and returns that keep to a display's refreshes, miss some, come twice, late, out of
    /// order or from before their frames, new swapchains, cycles the display mode gives and no display has. Only that the decisions are the
    /// recorded ones: what an edit changes that no other law looks at, this says.
    /// </summary>
    [Law("gpu/pace-decisions")]
    public static void Decisions() {
        ulong[][] displays = [[16_666_667, 16_666_667], [6_944_444, ulong.MaxValue], [0, 0], [10_000_000_000, 10_000_000_000]];
        var all = new StringBuilder();
        for (var run = 0; run < 8; run++) {
            var (random, display) = (new Random(100 + run), displays[run % 4]);
            using var b = new Block(display[0], display[1], timing: run is 0 or 1 or 3 or 7, wait2: run != 6);
            var (period, now, id, k) = (run % 4 == 1 ? 6_944_444UL : 16_666_667UL, Base, 0UL, 0u);
            for (var step = 0; step < 1500; step++) {
                ulong Seen(ulong of) => (Base + (of * period) + (ulong)random.Next(-4, 60) / 50 * period + (ulong)random.Next(0, 400_000)) + (random.Next(40) == 0 ? period / 3 : 0);
                switch (random.Next(step < 40 ? 6 : 12)) {
                    case 0 or 1 or 6 or 7 or 8: now = Math.Max(b.Start(now), now); b.Present(++id, now); now += (ulong)random.Next(500_000, random.Next(30) == 0 ? 40_000_000 : 9_000_000); break;
                    case 2 or 9 when id > 0: b.Scanned(k, id - (ulong)random.Next(0, (int)Math.Min(id, 3)), Seen(id)); break;
                    case 3 or 10 when id > 0: b.Completed(k, id - (ulong)random.Next(0, (int)Math.Min(id, 3)), Seen(id)); break;
                    case 4 when random.Next(12) == 0: b.Swap(k = (k + 1) & 3); break;
                    case 5 when random.Next(8) == 0: b.ModeCycle((ulong)random.Next(0, 4) * 8_341_675); break;
                    case 11 when random.Next(8) == 0: now += (ulong)random.Next(0, 300_000_000); break;
                }
            }
            all.Append(b.Decisions);
        }
        Recorded("793aeac68e9ef7cf", all.ToString());
    }

    // The pacer's start arithmetic with no GPU: Gpu.pace on a block a probe node fills, in virtual time (os.win's).
    const long Ms = 1_000_000, Cycle = 16_668_000;

    /// <summary>What pace finds: the display, the last start and the newest first pixel, both from now, and the frames to skip.</summary>
    sealed record Case(string Name, ulong Cycle, ulong Interval, long Last, long? Anchor, uint Behind, long Most);

    /// <summary>
    /// However wrong a report, a clock or a count is, a frame waits for its start no longer than its display's cycles account
    /// for: two, and the starts it skips. A display whose cycle is no display's is taken to have said nothing.
    /// </summary>
    [Law("gpu/pace-bounds")]
    public static void Bounds() {
        const long Year = 365L * 86_400 * 1_000_000_000;
        Case[] cases = [
            new("a frame on time", Cycle, Cycle, -2 * Ms, 8 * Ms, 0, 2 * Cycle),
            new("no report yet", Cycle, Cycle, -2 * Ms, null, 0, 2 * Cycle),
            new("two starts to skip", Cycle, Cycle, -2 * Ms, 8 * Ms, 2, 4 * Cycle),
            new("more to skip than there are", Cycle, Cycle, -2 * Ms, 8 * Ms, 4_000_000_000, 10 * Cycle),
            new("a last start five seconds ahead", Cycle, Cycle, 5000 * Ms, 8 * Ms, 0, 2 * Cycle),
            new("a last start a year ahead", Cycle, Cycle, Year, null, 0, 2 * Cycle),
            new("a first pixel a year ahead", Cycle, Cycle, -2 * Ms, Year, 0, 2 * Cycle),
            new("a variable display", 6_944_000, ulong.MaxValue, -2 * Ms, null, 0, 2 * 7_244_000),
            new("a variable display, a last start five seconds ahead", 6_944_000, ulong.MaxValue, 5000 * Ms, null, 0, 2 * 7_244_000),
            new("a cycle of ten seconds", 10_000_000_000, 10_000_000_000, -2 * Ms, 8 * Ms, 0, 0),
            new("a cycle of a nanosecond", 1, 1, -2 * Ms, 8 * Ms, 0, 0),
            new("a variable cycle near 2^64", ulong.MaxValue - 5, ulong.MaxValue, -2 * Ms, null, 0, 0),
        ];
        string Numbers(Func<Case, ulong> of) => string.Join(", ", cases.Select(c => of(c).ToString(CultureInfo.InvariantCulture)));
        // The host's clock starts at a second; a moment before it wraps as the block's would.
        var source = $$"""
            module Paced
            import Gpu
            import Bytes
            const cycles: [u64; {{cases.Length}}] = ({{Numbers(c => c.Cycle)}})
            const intervals: [u64; {{cases.Length}}] = ({{Numbers(c => c.Interval)}})
            const lasts: [u64; {{cases.Length}}] = ({{Numbers(c => (ulong)c.Last)}})
            const anchors: [u64; {{cases.Length}}] = ({{Numbers(c => (ulong)(c.Anchor ?? 0))}})
            const skips: [u64; {{cases.Length}}] = ({{Numbers(c => c.Behind)}})
            export fn run(host: Host, arena: ptr, boot: ptr) -> u32 {
              let gpu = host.reserve(2, 4194304)      // scratch, after code and gpu
              if gpu == null or host.commit(gpu, 65536) != 0 { return 0 }
              host.seal()
              for i in 0..{{cases.Length}} {
                Bytes.fill(gpu, 0, 65536)
                let now = host.now_ns()
                store(u64, gpu + 136, 1)
                store(u64, gpu + 30208, cycles[i])
                store(u64, gpu + 30216, intervals[i])
                store(u64, gpu + 30464, wrap(now + lasts[i]))
                store(u64, gpu + 30480, if anchors[i] == 0 then 0 else wrap(now + anchors[i]))
                store(u32, gpu + 30500, wrap(u32(skips[i])))
                let at = Gpu.pace(host, gpu)
                let line = stack(64)
                host.log(line, Bytes.decimal(line, wrap(host.now_ns() - now)))
                host.log(line, Bytes.decimal(line, if at > now then wrap(at - now) else 0))
              }
              return 0
            }

            """ + string.Concat(new[] { "Windows", "Linux" }.Select(os => $$"""
            node {{os}} {
              os {{os.ToLowerInvariant()}}
              rate 60
              worlds 1
              retiring 1
              entry Paced()
              Headless()
              budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }
            }

            """));
        var node = new Session().Compile([.. MappedModules.Sources("src/gpu", "src/std").Append(Files.Read(Paths.Root, Path.Combine(Paths.Root, "src", "os", "os.puck")))
            .Append(Files.Read(Paths.Root, Path.Combine(Paths.Root, "src", "os", "headless.puck"))), new Source("paced.puck", source.ReplaceLineEndings("\n"))], true);
        Assert.True(node.Succeeded, string.Join("\n", node.Diagnostics));
        using var h = new NodeHost(node.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux")), node.Products);
        h.Start(new Boot(BootReason.Fresh, 0, 1, default, default, Seq<BootWorld>.Empty));
        Assert.Equal(0u, h.Finish(), "the probe's end");
        Assert.Equal(cases.Length * 2, h.Log.Count, "a wait and a start for each case");
        var wrong = new List<string>();
        for (var i = 0; i < cases.Length; i++) {
            var (waited, start) = (long.Parse(h.Log[i * 2], CultureInfo.InvariantCulture), long.Parse(h.Log[(i * 2) + 1], CultureInfo.InvariantCulture));
            if (waited > cases[i].Most || start > cases[i].Most) {
                wrong.Add($"{cases[i].Name}: waited {waited / 1e6:F1} ms for a start {start / 1e6:F1} ms away, of {cases[i].Most / 1e6:F1} at most");
            }
        }
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
        Recorded("f17577989899856d", string.Join(' ', h.Log));
    }
}
