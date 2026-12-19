using System.Diagnostics;

using Puck.Formats;

namespace Puck.Laws;

/// <summary>src/os/win used as a person uses it: real mouse, keys and text, a pad plugged in and out, and the window dragged.</summary>
public static class WinDeskLaws {
    // Kinds and codes of spec/input.md §7, without the pointer's moves and the window's sizes.
    static string Seen(WinDesk desk, int from = 0) => string.Join(" ", desk.Events.Skip(from).Where(e => e is not { Kind: 5, Code: 0 } and not { Kind: 7 }));
    static string Last(WinDesk desk) => string.Join(" | ", desk.Log.TakeLast(8));

    [Law("os-win/pad", Slow = true)]
    public static void Pad() {
        using var desk = WinDesk.Watch();
        for (var round = 0; round < 2; round++) {
            var from = desk.Events.Length;
            uint device;
            using (var pad = new WinDesk.Pad()) {
                pad.Set(0x1001, left: 255, lx: 32767, ly: 32767);
                Assert.True(desk.Wait(() => desk.Events.Skip(from).Any(e => e is { Kind: 2, Code: 0x130 }), 5000), $"a pad plugged in is heard from; the log: {Last(desk)}");
                device = desk.Events[^1].Device;
                Assert.Equal($"1:0@{device}=32767 1:1@{device}=-32767 1:2@{device}=32767 2:544@{device}=1 2:304@{device}=1", Seen(desk, from), "the held pad");
                from = desk.Events.Length;
                pad.Set(0x8000, right: 255, rx: -32768, ry: -32768);
                Assert.True(desk.Wait(() => desk.Events.Skip(from).Any(e => e is { Kind: 2, Code: 0x134 }), 1000), "the pad changes");
                Assert.Equal($"1:0@{device}=0 1:1@{device}=0 1:3@{device}=-32767 1:4@{device}=32767 1:2@{device}=0 1:5@{device}=32767 2:544@{device}=0 2:304@{device}=0 2:308@{device}=1",
                    Seen(desk, from), "the pad's next state");
                from = desk.Events.Length;
            }
            Assert.True(desk.Wait(() => desk.Events.Skip(from).Any(e => e is { Kind: 2, Code: 0x134, Value: 0 }), 5000), "unplugging is noticed");
            Assert.Equal($"1:3@{device}=0 1:4@{device}=0 1:5@{device}=0 2:308@{device}=0", Seen(desk, from), "an unplugged pad lets go of what it held");
        }
        desk.Close();
    }

    [Law("os-win/keys", Slow = true)]
    public static void Keys() {
        using var desk = WinDesk.Watch();
        desk.Activate();
        var from = desk.Events.Length;
        desk.Key('W', true);
        desk.Key('W', false);
        desk.Type("é🙂");
        WinDesk.Mouse(0x800, data: unchecked((uint)-120));
        Assert.True(desk.Wait(() => desk.Events.Skip(from).Any(e => e is { Kind: 5, Code: 1 }), 2000), $"the wheel arrives; the log: {Last(desk)}");
        // VK_PACKET (231) is how SendInput carries the text; a person's keyboard has no such key.
        var seen = string.Join(" ", Seen(desk, from).Split(' ').Where(e => !e.StartsWith("3:231@", StringComparison.Ordinal)));
        Assert.Equal("3:87@0=1 4:1@0=119 3:87@0=0 4:2@0=43459 4:4@0=-2103861264 5:1@0=-120", seen.Replace("4:1@0=87 ", "4:1@0=119 ", StringComparison.Ordinal),
            "a key with its text (Caps Lock or not), two scalars beyond ASCII, then the wheel");
        desk.Close();
    }

    // spec/input.md §7 times events in milliseconds. GetTickCount64 moves in steps of 10 to 16.
    [Law("os-win/times", Slow = true)]
    public static void Times() {
        using var desk = WinDesk.Watch();
        desk.Activate();
        var from = desk.Events.Length;
        for (var i = 0; i < 20; i++) {
            desk.Key('W', i % 2 == 0);
            for (var until = Stopwatch.GetTimestamp() + (Stopwatch.Frequency * 6 / 1000); Stopwatch.GetTimestamp() < until;) {
            }
        }
        Assert.True(desk.Wait(() => desk.Events.Skip(from).Count(e => e.Kind == 3) == 20, 2000), $"twenty key events; the log: {Last(desk)}");
        var times = desk.Events.Skip(from).Where(e => e.Kind == 3).Select(e => e.Ms).ToArray();
        Console.WriteLine($"twenty events at {string.Join(" ", times.Select(t => t - times[0]))} ms");
        Assert.True(times.Distinct().Count() >= 15, $"events some 6 ms apart have times of their own: {times.Distinct().Count()} of 20");
        desk.Close();
    }

    /// <summary>
    /// The refresh of the display the window is on, from Windows, for the drivers whose Vulkan surface says nothing of it (Intel's).
    /// DWM's own rate is the other witness, where the desk has one monitor. Windows has no call that says whether variable refresh
    /// is on, so the mode is not known.
    /// </summary>
    [Law("os-win/display", Slow = true)]
    public static void Display() {
        using var desk = WinDesk.Watch();
        Assert.True(desk.Wait(() => desk.Log.Any(l => l.StartsWith("display ", StringComparison.Ordinal)), 5000), $"Os answers; the log: {Last(desk)}");
        var said = desk.Log.First(l => l.StartsWith("display ", StringComparison.Ordinal)).Split(' ');
        double Number(int i) => double.Parse(said[i], System.Globalization.CultureInfo.InvariantCulture);
        var cycle = 1000 * Number(2) / Number(1);
        var dwm = WinDesk.Composition();
        Console.WriteLine($"display: {said[1]}/{said[2]} a second, {cycle:F4} ms, variable {said[3]}; DWM composes every {dwm:F4} ms; {WinDesk.Monitors} monitor(s)");
        Assert.True(cycle is > 1 and < 100, $"a cycle a display can have: {cycle} ms");
        Assert.Equal("0", said[3], "Windows does not say whether variable refresh is on");
        if (WinDesk.Monitors == 1) {
            Assert.True(Math.Abs(cycle - dwm) < dwm / 500, $"the cycle is the desktop's to a fifth of a percent: {cycle} ms, and DWM's {dwm} ms");
        }
        desk.Close();
    }

    // Windows gives a thread with a window others of its own, for input methods, and posts to them. A pump that asks for its own
    // window's messages alone leaves theirs in the queue, which holds 10,000: then nothing more can be posted to the thread.
    [Law("os-win/companions", Slow = true)]
    public static void Companions() {
        using var desk = WinDesk.Watch();
        var others = desk.Companions;
        if (others.Length == 0) {
            throw new LawFailure("not run: Windows made this thread no other window");
        }
        var posted = 0;
        for (; posted < 12_000 && WinDesk.Post(others[0].Window, 0); posted++) {
            if (posted % 200 == 0) {
                Thread.Sleep(10);
            }
        }
        Assert.Equal(12_000, posted, $"messages posted to {others[0].Class} are dispatched; the companions: {string.Join(" ", others.Select(o => o.Class))}");
        desk.Close();
    }

    // A wait of 4 ms between pumps, as frames.puck's platform thread makes it. Windows' timer runs at 64 Hz until a program asks
    // for more, and from Windows 11 on it is slowed again for a program whose window is minimized.
    [Law("os-win/waits", Slow = true)]
    public static void Waits() {
        using var desk = WinDesk.Watch();
        int[] Pumps() => [.. desk.Log.Where(l => l.StartsWith("pumps ", StringComparison.Ordinal)).Select(l => int.Parse(l.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture))];
        Assert.True(desk.Wait(() => Pumps().Length >= 3, 8000), "three seconds pass");
        // The best second of three: a busy machine can take some from any, and a timer left at 64 Hz gives 64 in every one.
        var shown = Pumps()[1..].Max();
        desk.Show(6);
        var from = Pumps().Length;
        Assert.True(desk.Wait(() => Pumps().Length >= from + 3, 8000), "three more pass");
        var minimized = Pumps()[(from + 1)..].Max();
        Console.WriteLine($"pumps a second with 4 ms waits: {shown} shown, {minimized} minimized");
        Assert.True(shown > 150 && minimized > 150, $"a wait of 4 ms ends within about a millisecond of it: {shown} a second shown, {minimized} minimized");
        desk.Show(9);
        desk.Close();
    }

    [Law("os-win/focus", Slow = true)]
    public static void Focus() {
        using var desk = WinDesk.Watch();
        using var other = WinDesk.Watch();
        other.Place(900, 120);
        desk.Activate();
        desk.Key('W', true);
        Assert.True(desk.Wait(() => Seen(desk).Contains("3:87@0=1", StringComparison.Ordinal), 2000), "W goes down");
        other.Activate();
        other.Key('W', false);
        Assert.True(desk.Wait(() => Seen(desk).Contains("3:87@0=0", StringComparison.Ordinal), 1000), $"a window that loses the keyboard lets go of its keys; events: {Seen(desk)}");
        other.Close();
        desk.Close();
    }

    [Law("os-win/buttons", Slow = true)]
    public static void Buttons() {
        using var desk = WinDesk.Watch();
        desk.Activate();
        var from = desk.Events.Length;
        desk.Move(desk.Middle);
        WinDesk.Mouse(2);
        desk.Move(desk.Caption);
        WinDesk.Mouse(4);
        Assert.True(desk.Wait(() => Seen(desk, from).Contains("6:1@0=0", StringComparison.Ordinal), 1000), $"a button released outside the client is released; events: {Seen(desk, from)}");
        desk.Close();
    }

    // DefWindowProc answers Alt and F10 with the window menu's own message loop, which returns only at the next key or click.
    [Law("os-win/alt", Slow = true)]
    public static void Alt() {
        foreach (var key in new ushort[] { 0x12, 0x79 }) {
            using var desk = WinDesk.Watch();
            desk.Activate();
            desk.Key(key, true);
            desk.Key(key, false);
            int Seconds() => desk.Log.Count(l => l.StartsWith("pumps ", StringComparison.Ordinal));
            var from = Seconds();
            Assert.True(desk.Wait(() => Seconds() >= from + 2, 4000), $"the window is pumped on after key 0x{key:x}; the log: {Last(desk)}");
            var longest = desk.Log.Last(l => l.StartsWith("pumps ", StringComparison.Ordinal)).Split(' ')[^1];
            Assert.True(int.Parse(longest, System.Globalization.CultureInfo.InvariantCulture) < 200_000, $"and without a stop: the longest was {longest} us");
            desk.Close();
        }
    }

    // And a drag of the frame with the mover's loop, until the button is released.
    [Law("os-win/drag", Slow = true)]
    public static void Drag() {
        using var desk = WinDesk.Watch();
        using var pad = new WinDesk.Pad();
        pad.Set(0x1000);
        Assert.True(desk.Wait(() => desk.Events.Any(e => e is { Kind: 2, Code: 0x130 }), 5000), "the pad is heard from");
        desk.Activate();
        desk.Move(desk.Caption);
        WinDesk.Mouse(2);
        for (var i = 0; i < 20; i++) {
            WinDesk.Mouse(1, 4, 2);
            Thread.Sleep(16);
        }
        pad.Set(0x2000);
        var heard = desk.Wait(() => desk.Events.Any(e => e is { Kind: 2, Code: 0x131 }), 1000);
        WinDesk.Mouse(4);
        Assert.True(heard, $"the pad is read while the window is dragged; the log: {string.Join(" | ", desk.Log.TakeLast(8))}");
        desk.Close();
    }

    /// <summary>
    /// A world of 40 ticks a second on this display, so that no frame falls where a tick does. Between two frames the world must
    /// move as far as the time between them, within a millisecond in each of a report's 300 frames (frames.puck). One report of five is
    /// enough, since a busy machine may wake the tick thread late. Before ticks had due times the worst was 8.4 ms in every report
    /// and 200 frames in each were over a millisecond out, and while a frame could read the newest slot only, 2.5 ms and 108.
    /// </summary>
    [Law("os-win/motion", Slow = true, Most = 128)]  // the node, the stub and two slices compiled
    public static void Motion() {
        using var desk = WinDesk.Slice(Slices.Edit("  rate 60\n", "  rate 40\n"));
        string[] Reports() => [.. desk.Log.Where(l => l.StartsWith("frames: 300 ", StringComparison.Ordinal))];
        bool Even(string report) {
            const string Before = "world uneven by ";
            var at = report.IndexOf(Before, StringComparison.Ordinal) + Before.Length;
            return int.Parse(report[at..report.IndexOf(' ', at)], System.Globalization.CultureInfo.InvariantCulture) < 1000;
        }
        desk.Wait(() => Reports().Any(Even) || Reports().Length >= 5, 60_000);
        foreach (var l in Reports()) {
            Console.WriteLine(l);
        }
        Assert.True(Reports().Any(Even), $"the world moves evenly on the screen; the log: {Last(desk)}");
        desk.Close();
    }

    /// <summary>
    /// Slice step 4 on Windows: the installed slice through the real stub, moved by a seat's stick and seen on the screen. The
    /// stick comes as raw events in the node's ring, after the arrow keys the law holds (Win/Driven.puck, added to Win), so it needs
    /// no pad; step4/windows-pad is the same with one that XInput reads, through Win as it is.
    /// </summary>
    [Law("step4/windows", Slow = true, Most = 144)]  // two nodes, the stub and the slice compiled
    public static void Step4() {
        using var desk = WinDesk.Slice(through: Driven());
        Moves(desk, () => desk.Key(0x27, true), () => desk.Key(0x27, false));
    }

    /// <summary>
    /// The live input path and the deterministic one are the same world. The slice runs with --record while the stick moves it
    /// (raw ring events, as in step4/windows) and is closed as a person closes it. Its checkpoint then holds the chain and state hash
    /// of the last tick, and its recording what the seat did in each. The model plays the recording to that very chain and state,
    /// and so does the stub: 'puck run --play' logs every tick, and each is the model's.
    /// </summary>
    [Law("step4/windows-live", Slow = true, Most = 144)]  // two nodes, the stub and the slice compiled
    public static void Live() {
        var node = Driven();
        using var desk = WinDesk.Slice(through: node, more: "--record");
        Assert.True(desk.Wait(() => desk.Log.Any(l => l.EndsWith(": accepted 0", StringComparison.Ordinal)), 10_000), $"the slice starts; the log: {Last(desk)}");
        desk.Activate();
        foreach (var (key, ms) in new (ushort, int)[] { (0x27, 900), (0x26, 500), (0x25, 300) }) {
            desk.Key(key, true);
            Thread.Sleep(ms);
            desk.Key(key, false);
        }
        desk.Close();
        Digest Named(string before) => Digest.Parse(desk.Log.Single(l => l.Contains(before, StringComparison.Ordinal)).Split(before)[1][..64], "PKM01", "a name in the log");
        Assert.True(desk.Log.Any(l => l.Contains(" ticks as ", StringComparison.Ordinal)), $"the node says the recording it kept; the log: {Last(desk)}");
        var (tape, checkpoint) = (desk.Store.Get(Named(" ticks as ")), desk.Store.Get(Named(": checkpoint ")));
        var recording = Recording.Decode(tape);
        var world = new Digest(checkpoint.AsSpan(19, 32).ToArray());
        var (ticks, chain, state) = (BitConverter.ToUInt64(checkpoint, 55), new Digest(checkpoint.AsSpan(63, 32).ToArray()), new Digest(checkpoint.AsSpan(127, 32).ToArray()));
        var moved = recording.Inputs.Count(i => i.Commands.Count > 0);
        Assert.Equal(world, recording.World, "the recording is of the world that ran");
        Assert.Equal((int)ticks, recording.Inputs.Count, "a record for every tick, from 1 to the checkpoint's");
        Assert.True(moved > 60, $"the stick is in it: {moved} of {ticks} ticks have a command");
        var model = NodeLaws.Model(world, recording, new NodeLaws.Leg(0, Slices.First.Worlds.Single(), "0.004"));
        Assert.Equal((ticks, chain, state), (model[^1].Tick, model[^1].Chain, model[^1].State), "the live session ended on the model's tick, chain and state");
        using var replay = StubLaws.Start("run", desk.Store.Path, "--play", "slice", Digest.Of(tape).ToString());
        var said = new List<string>();
        try {
            while (said.Count < (int)ticks + 50 && replay.StandardOutput.ReadLine() is { } line) {
                said.Add(line);
                if (line.Contains("its recording is played", StringComparison.Ordinal)) {
                    break;
                }
            }
        } finally {
            replay.Kill(true);
            replay.WaitForExit(10_000);
        }
        var id = world.ToString()[..8];
        Assert.Equal(string.Join('\n', model.Skip(1).Select(s => $"world slice {id}: tick {s.Tick} chain {s.Chain} state {s.State}")),
            string.Join('\n', said.Where(l => l.StartsWith($"world slice {id}: tick ", StringComparison.Ordinal))), "every tick of the replay is the model's");
        Console.WriteLine($"live: {ticks} ticks, {moved} with the stick, recorded in {tape.Length} bytes; the session, the model and the replay agree on every tick (state {state.ToString()[..16]})");
    }

    /// <summary>The node with Win/Driven.puck added to its Win, and nothing else changed.</summary>
    static Compiler.Compiled Driven() {
        const string Polled = "  poll_pads(os)\n", After = "  store(ptr, os + events, null)\n";
        var added = File.ReadAllText(Path.Combine(Paths.Root, "bootstrap", "Laws", "Win", "Driven.puck")).ReplaceLineEndings("\n");
        var node = new Compiler.Session().Compile([.. MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu")
            .Select(s => s.Path.EndsWith("win.puck", StringComparison.Ordinal) ? new Compiler.Source(s.Path, s.Text.Replace(Polled + After, Polled + "  driven(os, before)\n" + After, StringComparison.Ordinal) + added) : s)], true);
        Assert.True(node.Succeeded, string.Join("\n", node.Diagnostics));
        Assert.True(node.Modules["Win"].Image != MappedModules.Node.Value.Modules["Win"].Image && node.Modules["Gpu"].Image == MappedModules.Node.Value.Modules["Gpu"].Image,
            "only Win is the law's own");
        return node;
    }

    static void Moves(WinDesk desk, Action right, Action let) {
        (long X, long Y)[] Seen() => [.. desk.Log.Where(l => l.StartsWith("frames: 300 ", StringComparison.Ordinal))
            .Select(l => l[(l.IndexOf(" pos ", StringComparison.Ordinal) + 5)..l.IndexOf(';', l.IndexOf(" pos ", StringComparison.Ordinal))].Split(' '))
            .Select(p => (long.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), long.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture)))];
        bool Next(int more) {
            var from = Seen().Length;
            return desk.Wait(() => Seen().Length >= from + more, 20_000);
        }
        Assert.True(Next(1), $"the slice presents; the log: {Last(desk)}");
        desk.Activate();
        var still = Seen()[^1];
        right();
        Assert.True(Next(2), "frames keep coming");
        var moved = Seen()[^1];
        let();
        Assert.True(Next(3), "and after the stick is let go");
        var (rest, end) = (Seen()[^2], Seen()[^1]);
        Console.WriteLine($"pos {string.Join(", ", Seen().Select(p => $"{p.X / 65536.0:F3} {p.Y / 65536.0:F3}"))}");
        Assert.Equal((0L, 0L), still, "at rest before the stick moves");
        // a push of 1000 / 32767 moves it 0.0012 a tick, 0.37 between two reports
        Assert.True(moved.X is > 16384 and < 65536 && moved.Y == 0, $"the shape goes right with the stick: {moved.X / 65536.0:F3} {moved.Y / 65536.0:F3}");
        Assert.Equal(rest, end, "and it comes to rest once the stick is let go");
        desk.Close();
    }

    /// <summary>step4/windows with a pad plugged in, read by XInput, and unplugged with its stick held.</summary>
    [Law("step4/windows-pad", Slow = true, Most = 128)]  // the node, the stub and the slice compiled
    public static void Step4Pad() {
        using var desk = WinDesk.Slice();
        WinDesk.Pad? pad = null;
        try {
            Moves(desk, () => (pad = new WinDesk.Pad()).Set(lx: 1000), () => pad!.Dispose());
        } finally {
            pad?.Dispose();
        }
    }

    /// <summary>The slice's frame dragged by its corner for two seconds: the window follows and frames keep coming.</summary>
    [Law("os-win/resizing", Slow = true, Most = 128)]  // the node, the stub and the slice compiled
    public static void Resizing() {
        using var desk = WinDesk.Slice();
        string[] Reports() => [.. desk.Log.Where(l => l.StartsWith("frames: 300 ", StringComparison.Ordinal))];
        Assert.True(desk.Wait(() => Reports().Length > 0, 20_000), "the slice presents");
        desk.Activate();
        var (width, height) = desk.Client;
        var from = Reports().Length;
        desk.Move(desk.Corner);
        WinDesk.Mouse(2);
        // Windows ends a drag, and puts the window back, when another window takes the foreground, for however short a time.
        string? thief = null;
        for (var i = 0; i < 120 && thief is null; i++) {
            WinDesk.Mouse(1, i < 60 ? -4 : 2, i < 60 ? -2 : 1);
            for (var k = 0; k < 4 && thief is null; k++) {
                Thread.Sleep(4);
                thief = desk.Foreground ? null : WinDesk.Foremost;
            }
        }
        var answers = desk.Answers;
        WinDesk.Mouse(4);
        if (thief is not null) {
            throw new LawFailure($"not run: the foreground went to {thief} during the drag, which ends it");
        }
        Assert.True(desk.Wait(() => Reports().Length >= from + 2, 20_000), $"frames keep coming; the log: {Last(desk)}");
        var now = desk.Client;
        foreach (var l in Reports()) {
            Console.WriteLine(l);
        }
        Console.WriteLine($"client {width}x{height}, then {now.Width}x{now.Height}");
        Assert.True(answers, "the window answers while it is dragged");
        Assert.True(now.Width < width - 50 && now.Height < height - 20, $"the window followed the drag: {width}x{height}, then {now.Width}x{now.Height}");
        Assert.True(Reports()[^1].Contains($"extent {now.Width}x{now.Height} ", StringComparison.Ordinal), $"the swapchain has the window's size: {Reports()[^1]}");
        desk.Close();
    }

    /// <summary>A report's longest interval, the tries in it that had no image to draw, and what no part accounts for (frames.puck).</summary>
    static (long Us, int Tries, long Elsewhere) Longest(string report) {
        long Number(string before, string after) {
            var end = report.IndexOf(after, report.IndexOf(before, StringComparison.Ordinal) + before.Length, StringComparison.Ordinal);
            return long.Parse(report[(report.LastIndexOf(' ', end - 1) + 1)..end], System.Globalization.CultureInfo.InvariantCulture);
        }
        return (Number(" us, longest ", " us, "), (int)Number(" waiting for ", " starts, ") - 1, Number(" tries with no image, ", " elsewhere"));
    }

    /// <summary>
    /// The node on a gpu without present timing or present_wait2, as Intel's Windows driver leaves it: the pacer has the display
    /// mode's cycle from Os and no clock. With mute Os says nothing either, and the pacer has no target.
    /// </summary>
    internal static Compiler.Compiled Silent(bool mute = false) {
        const string Features = "  store(u32, gpu + features, feats)\n", Told = "  Gpu.mode_cycle(gpu(area), ";
        var node = new Compiler.Session().Compile([.. MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu")
            .Select(s => s.Path.EndsWith("gpu.puck", StringComparison.Ordinal) ? new Compiler.Source(s.Path, s.Text.Replace(Features, "  feats = feats & 0xFFFFFFEE\n" + Features, StringComparison.Ordinal))
                : mute && s.Path.EndsWith("frames.puck", StringComparison.Ordinal) ? new Compiler.Source(s.Path, s.Text.Replace(Told, "  let untold = max(u64(0), ", StringComparison.Ordinal)) : s)], true);
        Assert.True(node.Succeeded, string.Join("\n", node.Diagnostics));
        Assert.True(node.Modules["Gpu"].Image != MappedModules.Node.Value.Modules["Gpu"].Image, "gpu is the law's own");
        Assert.Equal(mute, node.Modules["Frames"].Image != MappedModules.Node.Value.Modules["Frames"].Image, "and Frames where Os is silent too");
        return node;
    }

    [Law("os-win/minimized", Slow = true, Most = 128)]  // the node, the stub and the slice compiled
    public static void Minimized() => Minimized(null);

    /// <summary>os-win/minimized where neither Vulkan nor Os says anything of the display, so no target spaces the tries.</summary>
    [Law("os-win/minimized-silent", Slow = true, Most = 144)]  // two nodes, the stub and the slice compiled
    public static void MinimizedSilent() => Minimized(Silent(mute: true));

    static void Minimized(Compiler.Compiled? node) {
        using var desk = WinDesk.Slice(through: node);
        int Reports() => desk.Log.Count(l => l.StartsWith("frames: 300 ", StringComparison.Ordinal));
        double Cores(int ms) {
            var before = desk.Cpu;
            Thread.Sleep(ms);
            return (desk.Cpu - before).TotalMilliseconds / ms;
        }
        Assert.True(desk.Wait(() => Reports() > 0, 20_000), "the slice presents");
        var shown = Cores(3000);
        desk.Show(6);
        Thread.Sleep(500);
        var hidden = Cores(3000);
        desk.Show(9);
        var from = Reports();
        var back = desk.Wait(() => Reports() >= from + 2, 15_000);
        Console.WriteLine($"cores: shown {shown:F3}, minimized {hidden:F3}; {string.Join(" | ", desk.Log.Where(l => l.StartsWith("frames", StringComparison.Ordinal)))}");
        Assert.True(back, "a restored window presents again");
        // Whether a minimized window still gets images is the driver's choice. Either way its longest interval is accounted for, and
        // no single wait in it is long.
        var gap = desk.Log.Where(l => l.StartsWith("frames: 300 ", StringComparison.Ordinal)).Skip(1).Select(Longest).MaxBy(g => g.Us);
        Console.WriteLine(gap.Tries > 10 ? $"the driver gave the minimized window no image: {gap.Tries} tries in {gap.Us / 1000} ms" : $"the driver went on giving the minimized window images: {gap.Us / 1000} ms at most between two");
        Assert.True(gap.Us / (gap.Tries + 1) < 150_000, $"nothing stalls while it is minimized: {gap}");
        Assert.True(gap.Elsewhere < 5000, $"and the report leaves nothing of it unnamed: {gap}");
        Assert.True(hidden < 0.1, $"a minimized window costs {hidden:F2} of a core, and {shown:F2} when shown");
        desk.Close();
    }
}
