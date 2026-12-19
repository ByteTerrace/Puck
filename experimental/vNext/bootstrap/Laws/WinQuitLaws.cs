using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Puck.Formats;

namespace Puck.Laws;

public static partial class StubLaws {
    [DllImport("kernel32.dll")]
    static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    /// <summary>Interrupt the actual store writes, with no probe in the writer. After its acceptance report, the only
    /// temporary files this offline slice creates are the snapshot, checkpoint and install record, in that order.</summary>
    [Law("stub/kill-write-win", Slow = true, Most = 112, Keeps = 32)] // cold link and composition of node and slice
    public static void KillWrite() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Windows TerminateProcess required");
        }
        using var turn = Desktop.Turn();
        var (root, _, _) = NodeStore("kill-write");
        var random = new Random(2060);
        Digest? world = null;
        InstalledCheckpoint? last = null;
        const int killed = 2060;

        bool Run(int write) {
            using var p = Start("run", root);
            try {
                var lines = Said(p, l => l.Contains(": accepted ", StringComparison.Ordinal));
                var record = RecordOf(root);
                world ??= record.Worlds.Single().World;
                Assert.Equal(world.Value, record.Worlds.Single().World, "the identity survived");
                var prefix = $"world slice {Hex(world.Value)[..8]}: ";
                if (last is null) {
                    Assert.True(lines.Contains(prefix + "accepted 0"), "genesis before the first checkpoint");
                } else {
                    var c = Checkpoint.Decode(File.ReadAllBytes(Path.Combine(root, "objects", Hex(last.Checkpoint))));
                    Assert.True(lines.Contains($"{prefix}resumes after tick {c.Tick} from checkpoint {last.Checkpoint}")
                        && lines.Contains($"{prefix}accepted {c.Tick}"), $"the last whole checkpoint resumes; it said:\n{string.Join('\n', lines)}");
                }
                Thread.Sleep(random.Next(1, 120));
                if (write < 0) {
                    var kept = KeptBy(Quit(p), Hex(world.Value)[..8]);
                    last = new InstalledCheckpoint(world.Value, kept.Name);
                    Assert.Equal(last, RecordOf(root).Checkpoints.Single(), "clean quit advances the checkpoint");
                    return true;
                }
                if (write == 0) {
                    Assert.True(TerminateProcess(p.SafeHandle, killed) && p.WaitForExit(10_000) && p.ExitCode == killed, "TerminateProcess during play");
                    Assert.Equal(record.Text, RecordOf(root).Text, "a kill during play leaves the record alone");
                    return true;
                }
                var tmp = Path.Combine(root, "tmp");
                var prior = Directory.GetFiles(tmp).ToHashSet();
                using var watch = new FileSystemWatcher(tmp) { NotifyFilter = NotifyFilters.FileName };
                var handle = p.SafeHandle;
                var created = 0;
                watch.Created += (_, _) => {
                    if (Interlocked.Increment(ref created) == write) {
                        TerminateProcess(handle, killed);
                    }
                };
                watch.EnableRaisingEvents = true;
                RequestQuit(p.Id);
                Assert.True(p.WaitForExit(20_000) && p.ExitCode is killed or 0, "quit or TerminateProcess during storage");
                var after = RecordOf(root);
                last = after.Checkpoints.Single();
                Assert.Equal(world.Value, last.World, "the checkpoint still belongs to this world");
                var left = Directory.GetFiles(tmp).Except(prior).SingleOrDefault();
                if (left is null) {
                    return false; // the rename won, so the next launch checks the winner before trying again
                }
                Assert.Equal(killed, p.ExitCode, "the writer was terminated");
                Assert.Equal(record.Text, after.Text, "before rename, the old record stands");
                var bytes = File.ReadAllBytes(left);
                return write == 2 ? bytes.Length == 191 && Checkpoint.Decode(bytes).World == world
                    : bytes.Length == record.Text.Length && InstallRecord.Parse(System.Text.Encoding.ASCII.GetString(bytes)).Checkpoints.Single().World == world;
            } finally {
                Killed(p);
            }
        }
        Run(0);
        Run(-1);
        Run(0);
        Run(0);
        foreach (var write in new[] { 2, 3 }) {
            Assert.True(Enumerable.Range(0, 10).Any(_ => Run(write)), $"caught temporary file {write} before rename");
        }
        Run(-1);
        Run(0);
    }

    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    [DllImport("kernel32.dll")]
    static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);

    // The selector started the child, so keep its handle and read its exit status as Os.run_program does.
    // Only signal the stub installed in this law's private directory.
    static void QuitSelected(string exe) {
        var found = false;
        foreach (var p in Process.GetProcessesByName("puck")) {
            using (p) {
                try {
                    if (!string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) {
                        continue;
                    }
                } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) {
                    // A different checkout's stub may exit or be inaccessible.
                    continue;
                }
                found = true;
                var handle = p.SafeHandle;
                RequestQuit(p.Id);
                Assert.Equal(0u, WaitForSingleObject(handle, 20_000), $"the selected {exe} exits");
                Assert.True(GetExitCodeProcess(handle, out var code), $"read the selected {exe}'s exit code");
                Assert.Equal(0u, code, $"the selected {exe} exits cleanly even if it never became ready");
            }
        }
        Assert.True(found, $"the selector is running {exe}");
    }

    /// <summary>The real selector, trial and node. Withhold the plan from the trial to prevent even the first tick,
    /// release it before quitting, then see the active stub start. A healthy trial must instead stay promoted.</summary>
    [Law("stub/quit-trial-win", Slow = true, Most = 128, Keeps = 32)] // cold links of the selector and stub plus node and slice
    public static void QuitTrial() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Windows quit event required");
        }
        using var turn = Desktop.Turn();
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
            if (!healthy) {
                File.Move(path, path + ".withheld");
            }
            using var selector = Process.Start(new ProcessStartInfo(Selector) {
                ArgumentList = { root }, UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
            })!;
            try {
                var mark = healthy ? ": accepted 0" : ": refused prepare NOD05 ";
                var lines = Said(selector, l => l.Contains(mark, StringComparison.Ordinal));
                Assert.True(lines.Any(l => l.Contains(mark, StringComparison.Ordinal)), $"the trial reaches {mark}; it said:\n{string.Join('\n', lines)}");
                if (!healthy) {
                    File.Move(path + ".withheld", path);
                }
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
    /// <summary>
    /// The install record held open by another reader while the trial promotes itself (spec/release.md §4): an indexer, an
    /// antivirus scan, the selector's own read. Windows refuses to rename over an open file, even one shared for delete, so
    /// host.ready's one replacement of install fails while it is held. The healthy trial must still be promoted once the
    /// reader lets go, not rolled back at the next launch.
    /// </summary>
    [Law("stub/install-held-win", Slow = true, Most = 128, Keeps = 32)] // cold links of the selector and stub plus node and slice
    public static void InstallHeld() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Windows refuses a rename over an open file, and Linux does not");
        }
        using var turn = Desktop.Turn();
        var (a, b) = (StubA, StubB);
        var (root, _, _) = NodeStore("install-held");
        string Exe(string stub) => Path.Combine(root, "stubs", stub, "puck.exe");
        foreach (var (hex, bytes) in new[] { a, b }) {
            Directory.CreateDirectory(Path.GetDirectoryName(Exe(hex))!);
            File.WriteAllBytes(Exe(hex), bytes);
        }
        // The world's line is there already, so the trial's first write of install is ready's.
        var owner = Digest.Of(Convert.FromHexString(Releases.Root));
        var world = new InstalledWorld("slice", new string('0', 32), WorldId.Make(owner, "slice", new byte[16]));
        var trial = RecordOf(root) with { Active = Digest.Of(a.Bytes), Trial = Digest.Of(b.Bytes), Worlds = new[] { world } };
        File.WriteAllText(Path.Combine(root, "install"), trial.Text);
        using var selector = Process.Start(new ProcessStartInfo(Selector) {
            ArgumentList = { root }, UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
        })!;
        try {
            Assert.True(SpinWait.SpinUntil(() => Running(Exe(b.Hex)), 20_000), "the selector starts the trial");
            var held = File.Open(Path.Combine(root, "install"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            try {
                var lines = Said(selector, l => l.Contains(": accepted ", StringComparison.Ordinal));
                Assert.True(lines.Contains($"world slice {Hex(world.World)[..8]}: accepted 0"), $"the trial ticks its world; it said:\n{string.Join('\n', lines)}");
                Thread.Sleep(50);
            } finally {
                held.Dispose();
            }
            var promoted = false;
            for (var i = 0; i < 50 && !promoted; i++) {
                Thread.Sleep(100);
                promoted = RecordOf(root).Active == trial.Trial;
            }
            Assert.True(promoted, "the healthy trial is promoted once the reader lets go of install");
            QuitSelected(Exe(b.Hex));
            Exited(selector);
        } finally {
            Killed(selector);
        }
    }

    static bool Running(string exe) => Process.GetProcessesByName("puck").Any(p => {
        using (p) {
            try {
                return string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase);
            } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) {
                return false;
            }
        }
    });
}
