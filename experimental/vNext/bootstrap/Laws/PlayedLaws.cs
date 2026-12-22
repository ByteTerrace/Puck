using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Puck.Laws;

/// <summary>End-to-end test of <c>worlds/slice</c> through the stub and windowed node, checking pixels, display refreshes (<see cref="Screen"/>), and log output.</summary>
public static class PlayedLaws {
    const string Report = @"^frames: 300 in .* (?<refreshes>\d+) refreshes; shown tick \d+ pos (-?\d+) (-?\d+); .*; display (\w+) ", Saved = @": checkpoint [0-9a-f]+ after tick (\d+)";

    /// <summary>Waits for the desktop, and makes the node, the world and the launcher, none of which is what <see cref="Played"/> is timed for.</summary>
    public static void Make() {
        using var screen = Screen.Here();
        _ = (screen.Node, Slices.First);
        StubLaws.Make();
    }

    /// <summary>
    /// Drive the stick, then check the triangle centroid against the logged position within 1.5 pixels per axis
    /// after release and restart. Check the resume tick and, on fixed refresh displays, 300-frame pacing and that the node
    /// counts as many refreshes as the display makes: presents alone hold a node to the display's pace that has its cycle wrong.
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
            Assert.True(Math.Abs(at.Y - start.Y) < 2, $"expected vertical drift under 2 px during rightward input: from {start} to {at}");
            screen.Stick(0, 0.25);
            run.Until(() => Seen() && at.Y > start.Y + 40, "the stick moves the shape down");
            screen.Stick(0, 0);
            Thread.Sleep(1500);         // allow drag to bring the shape to rest
            run.Skip();
            var (from, before) = run.Next(Report);
            (x, y) = (Run.Number(from, 1) / 65536.0, Run.Number(from, 2) / 65536.0);
            Shows(screen.Look(), x, y, "let go");
            // Allow desktop stalls. Require 299..=301 refreshes for one of up to eight intervals unless refresh is variable.
            var took = new List<uint>();
            long counted;
            do {
                var (to, now) = run.Next(Report);
                took.Add(now - before);
                counted = long.Parse(to.Groups["refreshes"].Value, CultureInfo.InvariantCulture);
                Console.WriteLine($"300 frames took {took[^1]} refreshes, and the node counted {counted} ({to.Groups[3].Value} display)");
                before = now;
                Assert.Equal((from.Groups[1].Value, from.Groups[2].Value), (to.Groups[1].Value, to.Groups[2].Value), "shape must stay at rest after stick release");
            } while (took[^1] is < 299 or > 301 && took.Count < 8 && from.Groups[3].Value != "variable");
            Assert.True(took[^1] is >= 299 and <= 301 || from.Groups[3].Value == "variable", $"expected 300 frames in 299..=301 refreshes, got {string.Join(", then ", took)}");
            // Linux may not tell which of several displays shows the window.
            Assert.True(Math.Abs(counted - took[^1]) <= 2 || from.Groups[3].Value == "variable" || from.Groups[3].Value == "unknown" && !OperatingSystem.IsWindows(),
                $"the display made {took[^1]} refreshes, and the node counted {counted} ({from.Groups[3].Value} display)");
            run.Next(@"^passes: \d+ frames of [0-9a-f]{8}, us middle/mean/longest: 0 [\d./]+ all [\d./]+$");
            tick = run.Ends(screen);
        }
        using (var run = new Run(screen, store)) {
            run.Next($": resumes after tick {tick} ");
            run.Until(() => screen.Look()?.Shape is not null, "the resumed window shows the shape");
            Shows(screen.Look(), x, y, $"resumed after tick {tick}");
            var end = run.Ends(screen);
            Assert.True(end > tick, $"resumed run did not advance past saved tick {tick} (ended at {end})");
        }
    }

    static void Shows(Picture? picture, double x, double y, string when) {
        Assert.True(picture?.Shape is not null, $"{when}: shape not visible in window capture");
        var (at, node) = (picture!.Shape!.Value, Picture.Drawn(x, y, picture.Width, picture.Height)!.Value);
        Console.WriteLine($"{when}: shape centroid ({at.X:F1}, {at.Y:F1}) in {picture.Width}x{picture.Height}; expected ({node.X:F1}, {node.Y:F1})");
        Assert.True(Math.Abs(at.X - node.X) <= 1.5 && Math.Abs(at.Y - node.Y) <= 1.5, $"{when}: shape centroid ({at.X:F1}, {at.Y:F1}) differs from expected ({node.X:F1}, {node.Y:F1}) by > 1.5 px");
    }

    /// <summary>Manages a running stub process, capturing stdout lines alongside the OS display refresh counter.</summary>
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
                    Assert.True(!p.HasExited && since.ElapsedMilliseconds < 20_000, $"process exited or 20 s elapsed while waiting for: {what}; log: {string.Join(" | ", lines.Select(l => l.Text).TakeLast(8))}");
                }
            }
        }

        /// <summary>Skips lines already received by the output callback in subsequent <see cref="Next"/> searches.</summary>
        public void Skip() {
            lock (lines) {
                read = lines.Count;
            }
        }

        /// <summary>Waits for and returns the next log line matching <paramref name="pattern"/>.</summary>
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

        /// <summary>Closes the window, waits for clean exit, and returns the saved checkpoint tick.</summary>
        public long Ends(Screen screen) {
            screen.Close();
            Assert.True(p.WaitForExit(10_000), "node did not exit within 10 s after window close");
            p.WaitForExit();            // flush async stdout callbacks
            Assert.Equal(0, p.ExitCode, "node exit code after close");
            var saved = lines.Select(l => Regex.Match(l.Text, Saved)).LastOrDefault(m => m.Success);
            Assert.True(saved is not null, $"node did not log a saved checkpoint tick on exit; log: {string.Join(" | ", lines.Select(l => l.Text).TakeLast(8))}");
            return Number(saved!, 1);
        }

        public void Dispose() {
            if (!p.HasExited) {
                p.Kill(true);
                p.WaitForExit();            // release open files before reporting any prior failure
            }
            p.Dispose();
        }
    }
}
