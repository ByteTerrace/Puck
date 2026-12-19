using System.Diagnostics;
using System.Globalization;
using Puck.Formats;

namespace Puck.Laws;

public static partial class StubLaws {
    // The selector waits on its child. Only signal the stub installed in this law's private directory.
    static void QuitSelected(string exe) {
        int? pid = null;
        foreach (var p in Process.GetProcessesByName("puck")) {
            using (p) {
                try {
                    if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) {
                        pid = p.Id;
                    }
                } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) {
                    // A different checkout's stub may exit or be inaccessible.
                }
            }
        }
        RequestQuit(pid ?? throw new LawFailure($"the selector is running {exe}"));
    }

    /// <summary>The real selector, trial and node. Withhold the plan from the trial to prevent even the first tick,
    /// release it before quitting, then see the active stub start. A healthy trial must instead stay promoted.</summary>
    [Law("stub/quit-trial-win", Slow = true, Most = 128, Keeps = 32)] // cold links of the selector and stub plus node and slice
    public static void QuitTrial() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Windows quit event required");
        }
        using var turn = WinDesk.Turn();
        var (a, b) = (StubA, StubB);
        foreach (var healthy in new[] { false, true }) {
            var (root, _, _) = NodeStore("quit-trial-" + healthy);
            string Exe(string stub) => Path.Combine(root, "stubs", stub, "puck.exe");
            foreach (var (hex, bytes) in new[] { a, b }) {
                Directory.CreateDirectory(Path.GetDirectoryName(Exe(hex))!);
                File.WriteAllBytes(Exe(hex), bytes);
            }
            // Also exercise the selector's record rewrites with the stub's full identity table.
            var owner = Digest.Of(Convert.FromHexString(Releases.Root));
            var old = Enumerable.Range(0, 119).Select(i => {
                var family = "a" + i.ToString("D3", CultureInfo.InvariantCulture).PadLeft(63, '0');
                return new InstalledWorld(family, new string('0', 32), WorldId.Make(owner, family, new byte[16]));
            }).ToArray();
            var trial = RecordOf(root) with { Active = Digest.Of(a.Bytes), Trial = Digest.Of(b.Bytes), Worlds = old };
            File.WriteAllText(Path.Combine(root, "install"), trial.Text);
            var path = Path.Combine(root, "objects", Hex(Slices.First.Worlds.Single().Plan.Hash));
            using var withheld = healthy ? null : File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            using var selector = Process.Start(new ProcessStartInfo(Selector.Value) {
                ArgumentList = { root }, UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
            })!;
            try {
                var mark = healthy ? ": accepted 0" : ": refused prepare NOD05 ";
                var lines = Said(selector, l => l.Contains(mark, StringComparison.Ordinal));
                Assert.True(lines.Any(l => l.Contains(mark, StringComparison.Ordinal)), $"the trial reaches {mark}; it said:\n{string.Join('\n', lines)}");
                withheld?.Dispose();
                if (healthy) {
                    // The worker can report activation before the tick thread calls ready. Observe promotion before quit.
                    Assert.True(SpinWait.SpinUntil(() => {
                        using var file = File.Open(Path.Combine(root, "install"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var reader = new StreamReader(file);
                        return InstallRecord.Parse(reader.ReadToEnd()).Active == trial.Trial;
                    }, 10_000), "host.ready promotes the ticking trial");
                }
                var running = RecordOf(root);
                var world = running.Worlds.Last();
                Assert.True(world.Family == "slice" && running.Worlds.Take(old.Length).SequenceEqual(old), "every identity survived staging");
                var expected = (healthy ? trial.Healthy() : trial.Select().Next) with { Worlds = running.Worlds };
                Assert.Equal(expected.Text, running.Text, "record at quit");
                QuitSelected(Exe(b.Hex));
                if (!healthy) {
                    lines.AddRange(Said(selector, l => l.EndsWith(": accepted 0", StringComparison.Ordinal)));
                    Assert.True(lines.Contains($"rolled back the trial stub {b.Hex}") && lines.Contains($"world slice {Hex(world.World)[..8]}: accepted 0"),
                        $"the active stub runs the same world after rollback; it said:\n{string.Join('\n', lines)}");
                    expected = expected.Select().Next;
                    Assert.Equal(expected.Text, RecordOf(root).Text, "no promotion or checkpoint before a tick");
                    QuitSelected(Exe(a.Hex));
                }
                lines.AddRange(Exited(selector));
                var kept = KeptBy(lines, Hex(world.World)[..8]);
                Assert.Equal((expected with { Checkpoints = new[] { new InstalledCheckpoint(world.World, kept.Name) } }).Text, RecordOf(root).Text,
                    "the stub that ticked kept its checkpoint and stayed active");
            } finally {
                Killed(selector);
            }
        }
    }
}
