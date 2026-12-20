using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Puck.Laws;

/// <summary>The slice as a player runs it, judged by what is seen from outside: its window's pixels, the display's refreshes (<see cref="Screen"/>) and its log.</summary>
public static class PlayedLaws {
    const string Report = @"^frames: 300 in .*; shown tick \d+ pos (-?\d+) (-?\d+); .*; display (\w+) ", Saved = @": checkpoint [0-9a-f]+ after tick (\d+)";

    /// <summary>
    /// The real stub starts the slice from a release's store, the stick moves the shape and is let go, and the window shows the shape where the node
    /// has it. 300 frames take 300 refreshes of the display. The window is asked to close, and the node saves the world and ends well; started
    /// again, it goes on from that tick, and the window shows the shape where it was.
    /// </summary>
    public static void Played() {
        using var screen = Screen.Here();
        using var store = new StoreDirectory();
        store.Put(screen.Node.Products.Concat(Slices.First.Products));
        StubLaws.Install(store.Path, screen.Node.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux")).Plan, Slices.First.Worlds.Single().Plan);
        double x, y;
        long tick;
        using (var run = new Run(screen, store)) {
            (double X, double Y) at = default, start = default;
            bool Seen() => screen.Look()?.Shape is { } seen && (at = seen) == seen;
            run.Until(Seen, "the window shows the shape");
            start = at;
            screen.Stick(0.25, 0);
            run.Until(() => Seen() && at.X > start.X + 40, "the stick moves the shape right");
            Assert.True(Math.Abs(at.Y - start.Y) < 2, $"and no way else: from {start} to {at}");
            screen.Stick(0, 0.25);
            run.Until(() => Seen() && at.Y > start.Y + 40, "the stick moves the shape down");
            screen.Stick(0, 0);
            Thread.Sleep(1500);         // the drag brings it to rest
            run.Skip();
            var (from, before) = run.Next(Report);
            (x, y) = (Run.Number(from, 1) / 65536.0, Run.Number(from, 2) / 65536.0);
            Shows(screen.Look(), x, y, "let go");
            // Another program may hold a frame now and then, and a pacer that is wrong is wrong each time: one of three stretches has to be clean.
            var took = new List<uint>();
            do {
                var (to, now) = run.Next(Report);
                took.Add(now - before);
                before = now;
                Assert.Equal((from.Groups[1].Value, from.Groups[2].Value), (to.Groups[1].Value, to.Groups[2].Value), "the shape stays at rest");
            } while (took[^1] is < 299 or > 301 && took.Count < 3 && from.Groups[3].Value != "variable");
            Console.WriteLine($"300 frames took {string.Join(", then ", took)} refreshes of a {from.Groups[3].Value} display");
            Assert.True(took[^1] is >= 299 and <= 301 || from.Groups[3].Value == "variable", $"every refresh shows a new frame: 300 took {string.Join(", then ", took)}");
            tick = run.Ends(screen);
        }
        using (var run = new Run(screen, store)) {
            run.Next($": resumes after tick {tick} ");
            Thread.Sleep(500);
            Shows(screen.Look(), x, y, $"resumed after tick {tick}");
            var end = run.Ends(screen);
            Assert.True(end > tick, $"and it plays on: tick {tick}, then {end}");
        }
    }

    static void Shows(Picture? picture, double x, double y, string when) {
        Assert.True(picture?.Shape is not null, $"{when}: the window shows the shape");
        var (at, node) = (picture!.Shape!.Value, Picture.Drawn(x, y, picture.Width, picture.Height)!.Value);
        Console.WriteLine($"{when}: the shape is at pixel {at.X:F1} {at.Y:F1} of {picture.Width}x{picture.Height}, for the node's {node.X:F1} {node.Y:F1}");
        Assert.True(Math.Abs(at.X - node.X) <= 1.5 && Math.Abs(at.Y - node.Y) <= 1.5, $"{when}: the window shows the shape at pixel {at.X:F1} {at.Y:F1}, and the node has it at {node.X:F1} {node.Y:F1}");
    }

    /// <summary>The stub over the store, with its window, and what it says: each line with the display's refreshes when it came.</summary>
    sealed class Run : IDisposable {
        readonly Process p;
        readonly List<(string Text, uint Refreshes)> lines = [];
        int read;

        public Run(Screen screen, StoreDirectory store) {
            p = StubLaws.Start("run", store.Path);
            p.OutputDataReceived += (_, e) => {
                lock (lines) {
                    lines.Add((e.Data ?? "", screen.Refreshes()));
                }
            };
            p.BeginOutputReadLine();
            try {
                Until(() => screen.Find(p), "the window opens");
            } catch {
                Dispose();
                throw;
            }
        }

        public void Until(Func<bool> done, string what) {
            for (var since = Stopwatch.StartNew(); !done(); Thread.Sleep(5)) {
                lock (lines) {
                    Assert.True(!p.HasExited && since.ElapsedMilliseconds < 20_000, $"{what}, within 20 s; the log: {string.Join(" | ", lines.Select(l => l.Text).TakeLast(8))}");
                }
            }
        }

        /// <summary>What has been said until now is not looked at by what asks next.</summary>
        public void Skip() {
            lock (lines) {
                read = lines.Count;
            }
        }

        /// <summary>The next line of the pattern, which may be there already.</summary>
        public (Match Line, uint Refreshes) Next(string pattern) {
            (Match Line, uint Refreshes) found = default;
            Until(() => {
                lock (lines) {
                    for (; read < lines.Count; read++) {
                        if (Regex.Match(lines[read].Text, pattern) is { Success: true } m) {
                            found = (m, lines[read++].Refreshes);
                            return true;
                        }
                    }
                }
                return false;
            }, $"a line like '{pattern}'");
            return found;
        }

        public static long Number(Match line, int group) => long.Parse(line.Groups[group].Value, CultureInfo.InvariantCulture);

        /// <summary>The window is asked to close: the node ends by itself, and well, and the tick after which it saved the world.</summary>
        public long Ends(Screen screen) {
            screen.Close();
            Assert.True(p.WaitForExit(10_000), "the node ends within 10 s of its window's close");
            p.WaitForExit();            // its output too
            Assert.Equal(0, p.ExitCode, "the node's exit code");
            var saved = lines.Select(l => Regex.Match(l.Text, Saved)).LastOrDefault(m => m.Success);
            Assert.True(saved is not null, $"the node says after which tick it saved the world; the log: {string.Join(" | ", lines.Select(l => l.Text).TakeLast(8))}");
            return Number(saved!, 1);
        }

        public void Dispose() {
            if (!p.HasExited) {
                p.Kill(true);
                p.WaitForExit();            // its files are free then, and what went wrong before is what is told
            }
            p.Dispose();
        }
    }
}
