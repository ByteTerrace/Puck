using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The slice as a player runs it: the real stub over a release's store, the node's window on this machine's desktop and graphics card, and nobody
/// inside it. It is judged by what is seen from outside: the window's pixels, the kernel's count of refreshes (<see cref="Screen"/>), the log and the store.
/// </summary>
public static partial class PlayedLaws {
    [GeneratedRegex(@"^frames: 300 in \d+ ms, call-to-call mean (\d+) us, longest (\d+) us, (\d+) refreshes; shown tick \d+ pos \S+ \S+; extent (\d+)x(\d+) builds (\d+); display (?<display>\w+) (\d+) us, .* world uneven by (\d+) us, (\d+) by over 1 ms")]
    internal static partial Regex Reported();

    /// <summary>The node's report of 300 frames, its numbers in their order, and the kernel's last refresh when it came.</summary>
    sealed record Report(int[] N, string Display, (uint Count, ulong At) Kernel) {
        public (int Width, int Height, int Builds) Chain => (N[3], N[4], N[5]);
    }

    /// <summary>
    /// Three runs of one world. The first is recorded: the stick moves the shape and is let go, the window is given two sizes and is closed. What the
    /// node saved is the model's after the recording, and the window showed the shape where the model has it. The second resumes after that tick
    /// and shows it there still. The third plays the recording with an update on the way that gives the shape another colour, so the device
    /// draws another program: every tick is the model's, and at the end the shape stands there in its new colour.
    /// </summary>
    [Law("played/run", Alone = true, Slow = true, Within = 120)]
    public static void Played() {
        using var turn = Desktop.Turn();
        using var screen = Screen.Here();
        var (first, blue) = (Slices.First.Worlds.Single(), Slices.Edit("(1, 0.6, 0.1, 1)", "(0.1, 0.6, 1, 1)"));
        var update = blue.Worlds.Single();
        using var store = new StoreDirectory();
        store.Put(screen.Node.Products.Concat(Slices.First.Products).Concat(blue.Products));
        store.Put(update.Plan.Encode());
        StubLaws.Install(store.Path, screen.Node.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux")).Plan, first.Plan);
        var runs = new List<Run>();

        // A run from its start to its window's close, with what is done meanwhile; what the window showed last.
        Picture? Runs(Action<Run> meanwhile, params string[] more) {
            using var run = new Run(screen, store, more);
            runs.Add(run);
            meanwhile(run);
            Thread.Sleep(300);          // the last tick is on the screen
            var picture = screen.Look();
            screen.Close();
            run.Ends();
            return picture;
        }

        var live = Runs(run => {
            run.Until(() => run.Reports.Count >= 1);
            foreach (var (right, down, ms) in new[] { (0.25, 0.0, 900), (0, 0.25, 700), (-0.25, 0.125, 400), (0.0, 0, 0) }) {
                screen.Stick(right, down);
                Thread.Sleep(ms);
            }
            run.Until(() => run.Reports.Count >= 2);
            screen.Resize(800, 450);
            Thread.Sleep(500);
            screen.Resize(960, 540);
            run.Until(() => run.Reports[^1].Chain is { Width: 960, Height: 540 });
        }, "--record");
        Digest Named(string before) => Digest.Parse(runs[0].Lines.Single(l => l.Contains(before, StringComparison.Ordinal)).Split(before)[1][..64], "PKM01", "a name in the log");
        var tape = Named(" ticks as ");
        var recording = Recording.Decode(store.Get(tape));
        var (world, _, tick, chain, _, state, _) = Checkpoint.Decode(store.Get(Named(": checkpoint ")));
        var model = NodeLaws.Model(world, recording, new NodeLaws.Leg(0, first, "0.004"));
        var rest = model[^1].Values;
        Assert.Equal((tick, chain, state), (model[^1].Tick, model[^1].Chain, model[^1].State), "the node saved the model's tick, chain and state");
        Assert.True(rest is [not 0, not 0, 0, 0, ..], $"the stick moved the shape both ways, and it came to rest: {string.Join(" ", rest)}");
        Shows(live, false, rest, "the live run");
        Assert.True(runs[0].Reports[^1].Chain.Builds is >= 3 and <= 5, $"each of two sizes takes one swapchain or two: {runs[0].Reports[^1].Chain.Builds} built");

        var resumed = Runs(run => run.Until(() => run.Lines.Any(l => l.Contains($": resumes after tick {tick} ", StringComparison.Ordinal))));
        Shows(resumed, false, rest, "the resumed run");

        var id = $"world slice {world.ToString()[..8]}: tick ";
        var played = Runs(run => run.Until(() => run.Lines.Any(l => l.Contains("its recording is played", StringComparison.Ordinal))),
            "--play", "slice", tape.ToString(), "--switch", $"{tick / 2}", update.Plan.Hash.ToString());
        M2Replay.Same([.. NodeLaws.Model(world, recording, new NodeLaws.Leg(0, first, "0.004"), new NodeLaws.Leg(tick / 2, update, "0.004")).Skip(1).Select(s => $"{id}{s.Tick} chain {s.Chain} state {s.State}")],
            [.. runs[2].Lines.Where(l => l.StartsWith(id, StringComparison.Ordinal))], string.Join(" | ", runs[2].Lines.Where(l => !l.StartsWith(id, StringComparison.Ordinal)).Take(8)));
        Shows(played, true, rest, "the replay, after its update");
        Console.WriteLine($"played: {tick} ticks live, resumed and played again, all the model's");
        Paced(runs);
    }

    /// <summary>A picture shows the shape in its first colour or its other, and not in both, within a pixel and a half of where the state has it.</summary>
    static void Shows(Picture? picture, bool other, long[] state, string what) {
        Assert.True(picture is not null && picture.Shape(other) is not null && picture.Shape(!other) is null, $"{what}: the window shows the shape, in its {(other ? "new" : "first")} colour");
        var (x, y) = picture!.Shape(other)!.Value;
        var model = Picture.Drawn(state[0] / 65536.0, state[1] / 65536.0, picture.Width, picture.Height)!.Value;
        Console.WriteLine($"{what}: the shape is at pixel {x:F1} {y:F1} of {picture.Width}x{picture.Height}, and the model's at {model.X:F1} {model.Y:F1}");
        Assert.True(Math.Max(Math.Abs(x - model.X), Math.Abs(y - model.Y)) <= 1.5, $"{what}: the shape is at pixel {x:F1} {y:F1}, where the model has it at {model.X:F1} {model.Y:F1}");
    }

    /// <summary>
    /// The pace, by the kernel: from one report to the next 300 frames take 300 refreshes, as the node itself counts them, each a cycle as the
    /// node was told it. Another program may hold a frame for some milliseconds, and what paces wrongly does so always: one stretch with one
    /// swapchain has to be clean. Every stretch is printed, and the worst again in the last line.
    /// </summary>
    static void Paced(List<Run> runs) {
        var stretches = new List<(int Off, int Uneven, string Says)>();
        foreach (var (before, r) in runs.SelectMany(run => run.Reports.Zip(run.Reports.Skip(1)))) {
            var took = (int)(r.Kernel.Count - before.Kernel.Count);
            var cycle = (r.Kernel.At - before.Kernel.At) / 1e3 / took;
            var says = $"300 frames in {took} refreshes of {cycle:F1} us by the kernel, {r.N[2]} of {r.N[6]} by the node ({r.Display}); mean {r.N[0]} us, longest {r.N[1]}; uneven by {r.N[7]} us, {r.N[8]} by over 1 ms; {r.N[3]}x{r.N[4]}";
            Console.WriteLine($"pace: {says}{(before.Chain == r.Chain ? "" : ", a new swapchain")}");
            Assert.True(Math.Abs(took - r.N[2]) <= 2 && (r.Display != "fixed" || Math.Abs(cycle - r.N[6]) < 1 + (cycle / 1000)), $"the node knows the display's refreshes as the kernel does: {says}");
            Assert.True(r.N[1] < 150_000, $"no frame stalls past its bounds: {says}");
            if (before.Chain == r.Chain) {
                stretches.Add((r.Display == "variable" ? 0 : Math.Abs(took - 300), r.N[8], says));
            }
        }
        var worst = stretches.Max();
        var clean = stretches.Count(s => s is { Off: <= 1, Uneven: 0 });
        Console.WriteLine($"{clean} of {stretches.Count} stretches clean; the worst: {worst.Says}");
        Assert.True(clean > 0, $"in one stretch every refresh shows a new frame; the worst: {worst.Says}");
    }

    /// <summary>The stub over the store, and what it says.</summary>
    sealed class Run : IDisposable {
        readonly Process p;
        readonly List<string> lines = [];
        readonly List<Report> reports = [];

        public Run(Screen screen, StoreDirectory store, string[] more) {
            p = StubLaws.Start(["run", store.Path, .. more]);
            p.OutputDataReceived += (_, e) => {
                var m = Reported().Match(e.Data ?? "");
                var now = m.Success ? new Report([.. Enumerable.Range(1, 9).Select(i => int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture))], m.Groups["display"].Value, screen.Refreshes()) : null;
                lock (lines) {
                    lines.Add(e.Data ?? "");
                    reports.AddRange(now is null ? [] : [now]);
                }
            };
            p.BeginOutputReadLine();
            try {
                screen.Open(p);
            } catch {
                Dispose();
                throw;
            }
        }

        public List<string> Lines { get { lock (lines) { return [.. lines]; } } }
        public List<Report> Reports { get { lock (lines) { return [.. reports]; } } }

        public void Until(Func<bool> done) {
            var until = Environment.TickCount64 + 40_000;
            while (!done()) {
                Assert.True(!p.HasExited && Environment.TickCount64 < until, $"the run goes on as it should; its log: {string.Join(" | ", Lines.TakeLast(12))}");
                Thread.Sleep(5);
            }
        }

        /// <summary>The node ends by itself, and well.</summary>
        public void Ends() {
            Assert.True(p.WaitForExit(10_000), $"the node ends within 10 s of its window's close; its log: {string.Join(" | ", Lines.TakeLast(12))}");
            p.WaitForExit();
            Assert.Equal(0, p.ExitCode, "the node's exit code");
        }

        public void Dispose() {
            if (!p.HasExited) {
                p.Kill(true);
            }
            p.WaitForExit(10_000);
        }
    }
}
