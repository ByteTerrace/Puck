using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// The pacer (src/gpu/pacer.puck, spec/frame.md §6) compiled and run alone beside a model of a display that knows nothing of it: presents are
/// shown in their order, one a refresh, each at the first refresh after it is ready, and a wait for one returns some time after that refresh.
/// The laws judge what the model showed, never what the pacer believes.
/// </summary>
public static unsafe class GpuPaceLaws {
    static readonly Lazy<Compiled> Alone = new(() => {
        var c = new Session().Compile([Files.Read(Paths.Root, Path.Combine(Paths.Root, "src", "gpu", "pacer.puck"))], false);
        Assert.True(c.Succeeded, $"the pacer compiles with no other module:\n{string.Join("\n", c.Diagnostics)}");
        return c;
    });
    static readonly Lazy<MappedModules> Code = new(() => new(Alone.Value, "Pacer"));

    /// <param name="Cycle">ns between refreshes.</param>
    /// <param name="Deadline">How long before a refresh a present must be ready to be shown there.</param>
    /// <param name="Cost">What a frame takes from its start until it is ready, at most; half of it at least.</param>
    /// <param name="Lag">How long after its refresh a wait for a present returns, at least (before it where negative), and by how much that varies.</param>
    /// <param name="Misses">Of 10,000 frames, how many take up to three cycles more.</param>
    /// <param name="Swaps">After how many frames each swapchain is replaced, 0 for never.</param>
    /// <param name="First">How many of the first frames miss.</param>
    /// <param name="Blank">Of 10,000 tries at a frame, how many get no image.</param>
    /// <param name="Hands">Whether returns say for some frames on end that a present was handed over, at once, and not that it was seen.</param>
    /// <param name="Later">How much longer the returns take from the middle of a run on.</param>
    readonly record struct Display(double Cycle, double Deadline, double Cost, double Lag, double Jitter, int Misses, int Swaps = 0, int First = 0, bool Known = true, bool Varies = false, bool Waits = true, double Later = 0, int Blank = 0, bool Hands = false);

    /// <summary>What a model display showed: how many refreshes each miss cost beyond its own frame, at most, and what else a player sees.</summary>
    readonly record struct Shown(int Frames, int Missed, long Excused, long Refreshes, int Queued, int Longest, double Lead, double ClosestStarts);

    static Shown Run(Display d, int frames, int seed) {
        var layout = new Layouts(Alone.Value, "Pacer", "Block");
        using var room = new Room(layout.Size);
        var p = new Places((nint)room.At, layout);
        ulong* Word(string path) => (ulong*)p.At(path);
        var (known, starts, refresh, shortest, varies) = ((nint)Word("seen"), (nint)Word("start"), (nint)Word("display.at"), (nint)Word("display.cycle"), (nint)Word("display.varies"));
        long Call(string export, params long[] args) => (long)Code.Value.Call("Pacer", export, [room, .. args]);
        var random = new Random(seed);
        double Some(double least, double most) => least + (random.NextDouble() * (most - least));
        const double Origin = 1e9;
        var (seen, shown) = (new double[frames + 1], new long[frames + 1]);
        double now = Origin + Some(0, d.Cycle), last = 0, tried = 0, closest = double.MaxValue;
        int missed = 0, queued = 0, run = 0, longest = 0, first = 1;
        long excused = 0;
        var hands = false;
        p["waits"] = d.Waits ? 1u : 0;
        Call("switch_to");
        long Refresh(double at) => (long)Math.Floor((at - Origin) / d.Cycle);
        // Waits for a present as the frame thread does, until a moment at most, and tells the pacer.
        bool Wait(int id, double until) {
            var (from, done) = (now, seen[id] <= Math.Max(now, until));
            now = Math.Max(now, done ? seen[id] : until);
            if (id > *(long*)known) {
                Call("waited", id, (long)from, (long)now, done ? 1 : 0);
            }
            return done;
        }
        for (var n = 1; n <= frames; n++) {
            if (d.Swaps != 0 && n % d.Swaps == 0 && tried == 0) {
                Call("switch_to");
                first = n;
            }
            (*(ulong*)refresh, *(ulong*)shortest, *(ulong*)varies) = ((ulong)(Origin + (Refresh(now) * d.Cycle) + Some(-10_000, 10_000)), d.Known ? (ulong)d.Cycle : 0, d.Varies ? 1UL : 0);
            var start = Call("next_start", (long)now);
            bool Next(double until) => d.Known && d.Waits && *(long*)known + 1 < n && Wait((int)*(long*)known + 1, until);
            if (start < (long)now || start > now + (2 * d.Cycle)) {
                throw new LawFailure($"{d}: frame {n} starts {(start - now) / 1e6:F3} ms from now: no earlier, and within two cycles");
            }
            // as Gpu.pace
            for (var i = 0; i < 3 && Next(start - Math.Min(2_000_000, d.Cycle / 8)); i++) {
            }
            now = Math.Max(now, start - Some(0, 1_000_000));        // Pacer.sleep returns up to a millisecond early
            Next(now);
            if (d.Known && start < tried + (0.9 * d.Cycle)) {
                throw new LawFailure($"{d}: frame {n} starts {(start - tried) / 1e6:F3} ms after a start that got no image, and not a refresh");
            }
            Call("begin_record", (long)now);
            tried = 0;
            if (random.Next(10_000) < d.Blank) {
                Call("no_image", (long)now, (long)now + 50_000);
                (tried, now) = (start, now + 50_000);
                n--;
                continue;
            }
            closest = n > 1 ? Math.Min(closest, start - last) : closest;
            last = start;
            *Word($"records[{n & 63}].id") = (ulong)n;
            now += Some(d.Cost / 2, d.Cost);
            var miss = n <= d.First || random.Next(10_000) < d.Misses;
            var ready = now + (miss ? Some(0.5, 3) * d.Cycle : 0);
            missed += miss ? 1 : 0;
            now = random.Next(2) == 0 ? ready : now;      // late on the processor, or on the GPU, which no one tells the pacer
            var can = Refresh(ready + d.Deadline) + 1;
            shown[n] = Math.Max(can, shown[n - 1] + 1);
            excused += miss ? shown[n] - shown[n - 1] : 0;
            run = shown[n] > can ? run + 1 : 0;
            queued += run > 0 ? 1 : 0;
            longest = Math.Max(longest, run);
            seen[n] = Math.Max(Origin + (shown[n] * d.Cycle) + d.Lag + (n > frames / 2 ? d.Later : 0) + Some(0, d.Jitter), seen[n - 1]);
            hands = d.Hands && hands == (random.Next(20) != 0);
            seen[n] = hands ? Math.Max(now + 20_000, seen[n - 1]) : seen[n];
            Call("presented", n, (long)now);
            var earlier = (int)Call("waits_for");
            var most = d.Waits ? n < first + 4 ? n : d.Known ? n - 2 : n - 1 : 0;
            if (earlier != (most < first ? 0 : most) && (!d.Known || n < first + 4 || earlier > most || (earlier != 0 && earlier < Math.Max(first, most - 4)))) {
                throw new LawFailure($"{d}: the present waited for after {n} is {earlier}, the swapchain's first being {first}");
            }
            Assert.True(earlier == 0 || Wait(earlier, double.MaxValue), "it is waited for");
            // With no wait, acquire holds the frames once three images are in use.
            now = !d.Waits && n > 2 ? Math.Max(now, Origin + (shown[n - 2] * d.Cycle)) : now;
        }
        return new(frames, missed, excused, shown[frames] - shown[1] + 1 - frames, queued, longest, *Word("lead") / d.Cycle, closest / d.Cycle);
    }

    /// <summary>
    /// On displays of 24 to 360 Hz whose returns come up to two cycles after their refresh, and vary by three fifths of one: with
    /// no frame late every refresh shows a new one; a late frame costs the refreshes it took and no more than one besides, a new swapchain some
    /// ten, and what queued behind it is soon gone; and frames that need more than half a cycle soon have it. The first frames may all be late.
    /// </summary>
    [Law("gpu/pace")]
    public static void Pace() {
        var random = new Random(20261219);
        var (longest, share, again) = (0, 0.0, 0L);
        for (var i = 0; i < 60; i++) {
            var cycle = 1e9 / random.Next(24, 361);
            var d = new Display(cycle, 0.2 * cycle, 0.25 * cycle, random.NextDouble() * 2 * cycle, random.NextDouble() * 0.6 * cycle, 0, First: random.Next(4));
            var what = $"{1e9 / cycle:F0} Hz, returns {d.Lag / cycle:F2} cycles after their refresh and up to {d.Jitter / cycle:F2} more, {d.First} late at first (display {i})";
            var quiet = Run(d, 600, i);
            Assert.True(quiet.Refreshes <= quiet.Excused + 10 && quiet.Queued <= 2, $"{what}: no frame late, and {quiet.Refreshes} refreshes showed an image again where {quiet.Excused} are excused, and {quiet.Queued} frames waited behind another");
            var busy = Run(d with { Misses = 100, Swaps = i % 2 * 400 }, 2000, i);
            Assert.True(busy.Refreshes <= busy.Excused + busy.Missed + (i % 2 * 50), $"{what}: {busy.Missed} late frames took {busy.Excused} refreshes, and {busy.Refreshes} showed an image again");
            Assert.True(busy.Longest <= 20 && busy.Queued <= 5 * busy.Missed, $"{what}: {busy.Queued} frames waited behind another, {busy.Longest} in a row, for {busy.Missed} late ones");
            var heavy = Run(d with { Cost = 0.6 * cycle }, 2000, i);
            Assert.True(heavy.Refreshes <= 40, $"{what}: where frames need up to 0.8 of a cycle {heavy.Refreshes} refreshes showed an image again in {heavy.Frames} frames, and the lead is {heavy.Lead:F2}");
            (longest, share, again) = (Math.Max(longest, busy.Longest), Math.Max(share, (double)busy.Queued / Math.Max(busy.Missed, 1)), Math.Max(again, heavy.Refreshes));
        }
        Console.WriteLine($"pace: at worst a queue stood {longest} frames, {share:F1} frames waited for each late one, and {again} refreshes in 2,000 showed an image again while the lead grew");
    }

    /// <summary>
    /// Where the display varies, frames start its shortest cycle and 0.3 ms apart or more; where the system says nothing, at once, and the wait
    /// for the present before paces them one a refresh; a start that got no image is not given again; where nothing can be waited for either, acquire alone does. What late frames added to the
    /// lead goes again, and a compositor whose returns come a cycle later than they did is known for it some hundred frames later.
    /// </summary>
    [Law("gpu/pace-otherwise")]
    public static void Otherwise() {
        var d = new Display(1e9 / 144, 1e6, 2e6, 1e6, 1e6, 50);
        var varies = Run(d with { Varies = true }, 2000, 1);
        Assert.True(varies.ClosestStarts * d.Cycle >= d.Cycle + 299_998, $"a variable display's frames start {varies.ClosestStarts:F3} of its shortest cycle apart at least");
        foreach (var unknown in new[] { d with { Known = false }, d with { Known = false, Waits = false }, d with { Waits = false, Misses = 0 } }) {
            var shown = Run(unknown, 2000, 2);
            Assert.True(shown.Refreshes <= shown.Excused + 2, $"{unknown}: a new frame every refresh: {shown.Refreshes} showed an image again, {shown.Excused} excused");
        }
        // KWin at 90 Hz, as bad as it gets: returns that vary by 8 ms or say nothing, a new swapchain now and then, and no frame late. Nothing is made up for.
        var loose = Run(new Display(1e9 / 90, 2e6, 3e6, 2e6, 8e6, 0, Swaps: 90, Hands: true), 3000, 5);
        Assert.True(loose.Lead < 0.51 && loose.Refreshes <= 3000 / 90 * 4, $"no frame was late, and the lead is {loose.Lead:F2} cycles and {loose.Refreshes} refreshes showed an image again");
        var lead = (Soon: Run(d with { Misses = 0, First = 8 }, 100, 3).Lead, Late: Run(d with { Misses = 0, First = 8 }, 12_000, 3).Lead);
        Assert.True(lead.Soon > 0.6 && lead.Late < 0.55, $"eight late frames make the lead {lead.Soon:F2} cycles, and 12,000 frames later it is {lead.Late:F2}");
        foreach (var varying in new[] { false, true }) {
            Run(d with { Misses = 0, Blank = 6000, Varies = varying }, 1000, 5);
        }
        foreach (var later in new[] { 0.6, 1, 1.4, 2.4 }) {
            var slower = Run(d with { Misses = 0, Later = later * d.Cycle }, 4000, 4);
            Assert.True(slower.Refreshes <= 150, $"returns {later} cycles later than they were: {slower.Refreshes} refreshes showed an image again in 4,000 frames");
        }
    }

    /// <summary>However wrong what the pacer is told, and whatever it holds, a frame starts no earlier than now and no more than two cycles later.</summary>
    [Law("gpu/pace-bounds")]
    public static void Bounds() {
        var layout = new Layouts(Alone.Value, "Pacer", "Block");
        using var room = new Room(layout.Size);
        var p = new Places((nint)room.At, layout);
        var random = new Random(39);
        ulong Any() => random.Next(4) switch { 0 => 0, 1 => ulong.MaxValue - (ulong)random.Next(1000), 2 => (ulong)random.NextInt64(), _ => 5_000_000_000 + (ulong)random.Next() };
        for (var i = 1; i <= 20_000; i++) {
            var (now, cycle) = (5_000_000_000 + ((ulong)i * 1_000_000), (ulong)random.Next(1_000_000, 100_000_000));
            (p["display.at"], p["display.cycle"], p["display.varies"], p["lead"], p["least"]) = (Any(), cycle, (uint)random.Next(2), Any(), Any());
            (p["presented"], p["first"]) = ((ulong)i, (ulong)random.Next(1, i + 1));
            (p[$"records[{i & 63}].id"], p[$"records[{i & 63}].holds"], p[$"records[{i & 63}].start"]) = ((ulong)i, Any(), Any());
            Code.Value.Call("Pacer", "waited", room, i, 0, (long)Any(), 1);
            var start = (ulong)Code.Value.Call("Pacer", "next_start", room, (long)now);
            Assert.True(start >= now && start <= now + (2 * cycle), $"try {i}: {start - (double)now} ns from now on a display of {cycle} ns");
        }
    }
}
