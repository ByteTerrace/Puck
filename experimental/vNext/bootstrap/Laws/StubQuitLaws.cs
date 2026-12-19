using System.Diagnostics;
using System.Globalization;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// Quit and relaunch through the real stub (spec/abi.md §5 entry 28, spec/release.md §4): the stub turns the OS's ways of
/// asking a process to end (on Windows the event Local\puck-quit-&lt;pid&gt;, as a launcher sets it; on Linux SIGTERM) into
/// the node's quit, the node checkpoints its worlds and the stub exits 0; the next launch resumes them.
/// </summary>
public static partial class StubLaws {
    /// <summary>A store with this OS's node, the slice and an install record with no world yet; and the golden trace's recording.</summary>
    static (string Root, byte[] Tape, Recording Recording) NodeStore(string name) {
        var first = Slices.First.Worlds.Single();
        var root = Path.Combine(Fresh(name), "store");
        foreach (var (_, bytes) in MappedModules.Node.Value.Products.Concat(Slices.First.Products)) {
            Put(root, bytes);
        }
        Put(root, NodeLaws.Product.Plan.Encode());
        Put(root, first.Plan.Encode());
        var zero = new string('0', 64);
        var platform = Windows ? "win" : "linux";
        var manifest = Encoding.ASCII.GetBytes($"puck-release 1\nchannel test\nsequence 1\nparent {zero}\nstub linux {zero} 0\nstub win {zero} 0\nnode {platform} {NodeLaws.Product.Plan.Hash} {NodeLaws.Product.Plan.Encode().Length}\nworld slice {first.Plan.Hash} {first.Plan.Encode().Length}\nsigner {zero}\nsignature ecdsa-p384-sha384 {new string('0', 192)}\n");
        Put(root, manifest);
        File.WriteAllText(Path.Combine(root, "install"), $"puck-install 1\nchannel test\nactive {Hex(Digest.Of("the active stub"u8.ToArray()))}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {Hex(Digest.Of(manifest))}\nsequence 1\n");
        var recording = NodeLaws.Record(Slice.World, Trace.Ticks);
        var tape = recording.Encode();
        Put(root, tape);
        return (root, tape, recording);
    }

    /// <summary>The stub's lines until one says stop, or it ends, or a minute goes by.</summary>
    static List<string> Said(Process p, Func<string, bool> stop) {
        var lines = new List<string>();
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(60)) {
            var line = p.StandardOutput.ReadLineAsync();
            if (!line.Wait(TimeSpan.FromSeconds(20)) || line.Result is null) {
                break;
            }
            lines.Add(line.Result);
            if (stop(line.Result)) {
                break;
            }
        }
        return lines;
    }

    static void RequestQuit(int pid) {
        if (OperatingSystem.IsWindows()) {
            EventWaitHandle? quit = null;
            var watch = Stopwatch.StartNew();
            while (!EventWaitHandle.TryOpenExisting($"Local\\puck-quit-{pid}", out quit)) {
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"the stub {pid} makes its quit event");
                Thread.Sleep(20);
            }
            using (quit) {
                quit.Set();
            }
        } else {
            using var kill = Process.Start(new ProcessStartInfo("kill") { ArgumentList = { "-TERM", pid.ToString(CultureInfo.InvariantCulture) }, UseShellExecute = false })!;
            kill.WaitForExit();
            Assert.Equal(0, kill.ExitCode, "kill -TERM");
        }
    }

    /// <summary>Asks the stub to end as the OS or a launcher does, and gives what it says until it exits, with 0.</summary>
    static List<string> Quit(Process p) {
        RequestQuit(p.Id);
        return Exited(p);
    }

    static List<string> Exited(Process p) {
        var rest = Said(p, _ => false);
        Assert.True(p.WaitForExit(20_000), $"the stub exits within 20 s of the quit; it said:\n{string.Join('\n', rest)}");
        Assert.Equal(0, p.ExitCode, $"the stub exits 0 after the quit; it said:\n{string.Join('\n', rest)}");
        return rest;
    }

    static void Killed(Process p) {
        p.Kill(true);
        p.WaitForExit(10_000);
    }

    /// <summary>The checkpoint a line says the node kept: its name and tick.</summary>
    static (Digest Name, ulong Tick) KeptBy(IEnumerable<string> lines, string id) {
        var mark = $"world slice {id}: checkpoint ";
        var line = lines.Single(l => l.StartsWith(mark, StringComparison.Ordinal));
        var words = line[mark.Length..].Split(' ');
        return (Digest.Parse(words[0], "LAW", "checkpoint"), ulong.Parse(words[3].TrimEnd(','), CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// A replay quit at tick 200 and resumed: 'puck run &lt;store&gt; --play slice &lt;recording&gt;' quits after the tick in hand,
    /// saying its checkpoint and writing nothing in the install record; '--from &lt;checkpoint&gt;' resumes it, and every tick
    /// line from the next on is the uninterrupted run's (NodeLaws.Model over the real plans).
    /// </summary>
    [Law("stub/quit-resume", Slow = true)]
    public static void QuitResume() {
        var first = Slices.First.Worlds.Single();
        var (root, tape, recording) = NodeStore("quit-resume");
        var head = File.ReadAllText(Path.Combine(root, "install"));
        var id = Hex(Slice.World)[..8];
        var model = NodeLaws.Model(Slice.World, recording, new NodeLaws.Leg(0, first, "0.004")).Select(s => $"world slice {id}: tick {s.Tick} chain {s.Chain} state {s.State}").ToList();
        bool Ticked(string l) => l.StartsWith($"world slice {id}: tick ", StringComparison.Ordinal);
        List<string> before;
        using (var p = Start("run", root, "--play", "slice", Hex(Digest.Of(tape)))) {
            try {
                before = Said(p, l => l == model[200]);
                Assert.True(before.Contains(model[200]), $"the replay reaches tick 200; it said:\n{string.Join('\n', before.Take(8))}");
                before.AddRange(Quit(p));
            } finally {
                Killed(p);
            }
        }
        var (name, tick) = KeptBy(before, id);
        var ticks = before.Where(Ticked).ToList();
        Assert.Equal(string.Join('\n', model.Skip(1).Take((int)tick)), string.Join('\n', ticks), "before the quit, every tick the model's, the last the checkpoint's");
        Assert.Equal(head, File.ReadAllText(Path.Combine(root, "install")), "a replay's checkpoint is no line of the install record");
        using var q = Start("run", root, "--play", "slice", Hex(Digest.Of(tape)), "--from", Hex(name));
        try {
            var after = Said(q, l => l.Contains("its recording is played", StringComparison.Ordinal));
            Assert.True(after.Contains($"world slice {id}: resumes after tick {tick} from checkpoint {name}"), $"the relaunch resumes; it said:\n{string.Join('\n', after.Take(8))}");
            Assert.Equal(string.Join('\n', model.Skip((int)tick + 1)), string.Join('\n', after.Where(Ticked)), $"after tick {tick}, every tick the uninterrupted run's");
        } finally {
            Killed(q);
        }
    }

    /// <summary>Quit on both sides of a switch and while the replay has no tick due. Every relaunch reuses the full
    /// schedule, including the switch that must happen on the very first tick after a cut.</summary>
    [Law("stub/quit-switch", Slow = true, Most = 112, Keeps = 32)] // cold link of the stub and composition of the node and both releases
    public static void QuitSwitch() {
        using var turn = Desktop.Turn();
        var (root, _, _) = NodeStore("quit-switch");
        var first = Slices.First.Worlds.Single();
        var edit = Slices.Constant.Worlds.Single();
        foreach (var (_, bytes) in Slices.Constant.Products) {
            Put(root, bytes);
        }
        Put(root, edit.Plan.Encode());
        var recording = NodeLaws.Record(Slice.World, 40);
        var tape = recording.Encode();
        Put(root, tape);
        var head = RecordOf(root).Text;
        var id = Hex(Slice.World)[..8];
        var prefix = $"world slice {id}: ";
        var model = NodeLaws.Model(Slice.World, recording, new NodeLaws.Leg(0, first, "0.004"), new NodeLaws.Leg(25, edit, "0.006"));
        string Line(NodeLaws.Seen s) => $"{prefix}tick {s.Tick} chain {s.Chain} state {s.State}";
        string[] play = ["run", root, "--play", "slice", Hex(Digest.Of(tape)), "--switch", "25", Hex(edit.Plan.Hash)];
        string[] from = [];
        var start = 0;
        var late = new Random(25);    // a quit is asked up to 40 ms after the line that prompts it, as a person's comes
        foreach (var cut in new[] { 1, 24, 25, 40, 40 }) {
            // A late quit's tick in hand may have carried the last leg past this cut.
            if (cut != 40 && cut <= start) {
                continue;
            }
            var until = cut == 40 ? prefix + "its recording is played, and it is dormant" : Line(model[cut]);
            using var p = Start([.. play, .. from]);
            try {
                var lines = Said(p, l => l == until || l.Contains("NOD15", StringComparison.Ordinal));
                Assert.True(lines.Contains(until), $"the replay reaches {until}; it said:\n{string.Join('\n', lines.TakeLast(5))}");
                if (cut == 40) {
                    Thread.Sleep(50); // let the tick thread enter the indefinite wait
                } else {
                    Thread.Sleep(late.Next(0, 40));
                }
                lines.AddRange(Quit(p));
                if (start > 0) {
                    Assert.True(lines.Contains($"{prefix}resumes after tick {start} from checkpoint {from[1]}"), $"the replay resumes at {start}");
                }
                var ticks = lines.Where(l => l.StartsWith(prefix + "tick ", StringComparison.Ordinal));
                Assert.Equal(head, RecordOf(root).Text, "replays leave the install record alone");
                if (start == cut) {
                    Assert.Equal("", string.Join('\n', ticks), "nothing is due after the recording's end");
                    Assert.True(!lines.Any(l => l.StartsWith(prefix + "checkpoint ", StringComparison.Ordinal)), "no new tick, no new checkpoint");
                    continue;
                }
                // The quit ends the node after the tick in hand: the checkpoint names it, at the cut or a little after
                // (spec/input.md §4); at the recording's end nothing more is due.
                var kept = KeptBy(lines, id);
                var end = (int)kept.Tick;
                Assert.True(end >= cut && (cut != 40 || end == 40), $"the checkpoint is at the cut or a tick in hand after it: {end} for {cut}");
                Assert.Equal(string.Join('\n', model.Skip(start + 1).Take(end - start).Select(Line)), string.Join('\n', ticks), $"every tick from {start + 1} through {end}, the checkpoint's");
                var c = Checkpoint.Decode(File.ReadAllBytes(Path.Combine(root, "objects", Hex(kept.Name))));
                Assert.Equal((model[end].Plan, model[end].Chain, model[end].State), (c.Plan, c.Chain, c.State), $"checkpoint after {end}");
                from = ["--from", Hex(kept.Name)];
                start = end;
            } finally {
                Killed(p);
            }
        }
    }

    /// <summary>
    /// An installed world kept across quits (the Deck's "quit, relaunch, state kept"): a quit checkpoints it into the
    /// install record's line; the next launch resumes it from there, its plan accepted at that tick; a kill keeps no new
    /// checkpoint, so the launch after it resumes from the same one; and its next quit replaces the line.
    /// </summary>
    [Law("stub/quit-installed", Slow = true)]
    public static void QuitInstalled() {
        var (root, _, _) = NodeStore("quit-installed");
        var install = Path.Combine(root, "install");
        (Digest Name, ulong Tick) Run(Digest? from, bool kill) {
            using var p = Start("run", root);
            try {
                var lines = Said(p, l => l.Contains(": accepted ", StringComparison.Ordinal));
                var world = InstallRecord.Parse(File.ReadAllText(install)).Worlds.Single().World;
                var id = Hex(world)[..8];
                if (from is { } f) {
                    var resumed = lines.SingleOrDefault(l => l.StartsWith($"world slice {id}: resumes after tick ", StringComparison.Ordinal) && l.EndsWith($" from checkpoint {f}", StringComparison.Ordinal));
                    Assert.True(resumed is not null, $"the launch resumes from {f}; it said:\n{string.Join('\n', lines)}");
                    var tick = resumed![$"world slice {id}: resumes after tick ".Length..].Split(' ')[0];
                    Assert.Equal($"world slice {id}: accepted {tick}", lines[^1], "its plan is accepted at the checkpoint's tick");
                } else {
                    Assert.Equal($"world slice {id}: accepted 0", lines[^1], "a world with no checkpoint begins at genesis");
                }
                Thread.Sleep(1000);
                if (kill) {
                    Killed(p);
                    return default;
                }
                var kept = KeptBy(Quit(p), id);
                Assert.True(kept.Tick > 30, $"a second of ticks before the quit, not {kept.Tick}");
                var record = InstallRecord.Parse(File.ReadAllText(install));
                Assert.Equal(new InstalledCheckpoint(world, kept.Name).Line, string.Concat(record.Checkpoints.Select(c => c.Line)), "the install record keeps the world's checkpoint");
                return kept;
            } finally {
                Killed(p);
            }
        }
        var one = Run(null, kill: false);
        Run(one.Name, kill: true);
        Assert.Equal(one.Name, InstallRecord.Parse(File.ReadAllText(install)).Checkpoints.Single().Checkpoint, "a kill keeps no checkpoint");
        var two = Run(one.Name, kill: false);
        Assert.True(two.Tick > one.Tick, $"the world went on from tick {one.Tick} to {two.Tick}");
        Run(two.Name, kill: true);
    }

    /// <summary>Damage an installed checkpoint from outside the process. The node must say why it starts at genesis,
    /// and the checkpoint it writes on the next quit must itself restore, even when the snapshot has the same name.</summary>
    [Law("stub/quit-refusals", Slow = true, Most = 112, Keeps = 32)] // cold link of the stub and composition of node and slice
    public static void QuitRefusals() {
        using var turn = Desktop.Turn();
        var (root, _, _) = NodeStore("quit-refusals");
        string Object(Digest d) => Path.Combine(root, "objects", Hex(d));
        Digest Stored(byte[] bytes) {
            Put(root, bytes);
            return Digest.Of(bytes);
        }
        List<string> Launch() {
            using var p = Start("run", root);
            try {
                var lines = Said(p, l => l.Contains(": accepted ", StringComparison.Ordinal));
                lines.AddRange(Quit(p));
                return lines;
            } finally {
                Killed(p);
            }
        }
        Launch();
        var good = RecordOf(root);
        var kept = good.Checkpoints.Single();
        var c = Checkpoint.Decode(File.ReadAllBytes(Object(kept.Checkpoint)));
        var prefix = $"world slice {Hex(c.World)[..8]}: ";
        var plan = Slices.First.Worlds.Single().Plan;
        var other = File.ReadAllBytes(Object(c.Snapshot));
        other[plan.Blocks[1].Offset] ^= 1; // a different position, still legal
        var stray = File.ReadAllBytes(Object(c.Snapshot));
        stray[^1] = 1; // nonzero padding even though the state hash agrees
        void Refused(string code, Digest name) {
            var record = good with { Checkpoints = new[] { new InstalledCheckpoint(c.World, name) } };
            File.WriteAllText(Path.Combine(root, "install"), record.Text);
            var lines = Launch();
            Assert.True(lines.Any(l => l.StartsWith($"{prefix}checkpoint {name} does not restore: {code} ", StringComparison.Ordinal)
                && l.EndsWith("; it starts at its plan's genesis", StringComparison.Ordinal)) && lines.Contains(prefix + "accepted 0"),
                $"{code} and genesis for {name}; it said:\n{string.Join('\n', lines)}");
        }
        Refused("NOD16", Stored(c.Encode()[..^1]));
        Refused("NOD16", Stored((c with { World = Digest.Of("another world"u8) }).Encode()));
        Refused("NOD17", Stored((c with { Snapshot = Stored(other) }).Encode()));
        Refused("LAY10", Stored((c with { Snapshot = Stored(stray), State = StateHash.Compute(c.World, c.Tick, plan.SimPlan, stray) }).Encode()));
        File.WriteAllBytes(Object(c.Snapshot), other); // same path, wrong bytes
        Refused("PKM20", kept.Checkpoint);
        var now = RecordOf(root).Checkpoints.Single();
        var resumed = Launch();
        Assert.True(resumed.Any(l => l.StartsWith(prefix + "resumes after tick ", StringComparison.Ordinal)
            && l.EndsWith($" from checkpoint {now.Checkpoint}", StringComparison.Ordinal)), $"the next quit kept a restorable checkpoint; it said:\n{string.Join('\n', resumed)}");
    }

    /// <summary>World identities outlive their release. A new checkpoint crossing 4 KiB must leave the install launchable.</summary>
    [Law("stub/quit-many-worlds", Slow = true, Most = 112)] // compiles the node, slice and GUI stub together on a cold run
    public static void QuitManyWorlds() {
        using var turn = Desktop.Turn();
        var (root, _, _) = NodeStore("quit-many-worlds");
        var install = Path.Combine(root, "install");
        var owner = Digest.Of(Convert.FromHexString(Releases.Root));
        var old = Enumerable.Range(0, 33).Select(i => {
            var family = "old" + i.ToString("D2", CultureInfo.InvariantCulture);
            return new InstalledWorld(family, new string('0', 32), WorldId.Make(owner, family, new byte[16]));
        }).ToArray();
        File.WriteAllText(install, (RecordOf(root) with { Worlds = old }).Text);
        using (var p = Start("run", root)) {
            try {
                var lines = Said(p, l => l.EndsWith(": accepted 0", StringComparison.Ordinal));
                Assert.True(lines.LastOrDefault()?.EndsWith(": accepted 0", StringComparison.Ordinal) == true, string.Join('\n', lines));
                Assert.True(new FileInfo(install).Length < 4096, "the new world fits in one page");
                Quit(p);
            } finally {
                Killed(p);
            }
        }
        var saved = RecordOf(root);
        Assert.True(saved.Worlds.Take(old.Length).SequenceEqual(old) && saved.Text.Length > 4096, "the old worlds and the new checkpoint cross one page");
        var kept = saved.Checkpoints.Single();
        using var q = Start("run", root);
        try {
            var lines = Said(q, l => l.Contains(": accepted ", StringComparison.Ordinal));
            Assert.True(lines.Any(l => l.EndsWith($" from checkpoint {kept.Checkpoint}", StringComparison.Ordinal)), $"the next launch resumes {kept.World}; it said:\n{string.Join('\n', lines)}");
        } finally {
            Killed(q);
        }
    }

    /// <summary>
    /// A kill with no checkpoint (SIGKILL, TerminateProcess): the next launch starts the world at tick 0 again, with the
    /// identity the install record gave it.
    /// </summary>
    [Law("stub/kill-restart", Slow = true)]
    public static void KillRestart() {
        var (root, _, _) = NodeStore("kill-restart");
        var install = Path.Combine(root, "install");
        Digest? world = null;
        for (var run = 0; run < 2; run++) {
            using var p = Start("run", root);
            try {
                var lines = Said(p, l => l.Contains(": accepted ", StringComparison.Ordinal));
                var record = InstallRecord.Parse(File.ReadAllText(install));
                world ??= record.Worlds.Single().World;
                Assert.Equal(world, record.Worlds.Single().World, "the world keeps its identity");
                Assert.True(record.Checkpoints.Count == 0, "a killed node keeps no checkpoint");
                Assert.Equal($"world slice {Hex(world.Value)[..8]}: accepted 0", lines.LastOrDefault(), $"launch {run + 1} begins the world at genesis; it said:\n{string.Join('\n', lines)}");
                Assert.True(!lines.Any(l => l.Contains(" resumes ", StringComparison.Ordinal)), "and resumes nothing");
                Thread.Sleep(500);
            } finally {
                Killed(p);
            }
        }
    }
    /// <summary>
    /// An install record that is there but not one the stub and selector read (Cas.read_install: over its bound, a line over
    /// 168 bytes, more than 249 lines, or no newline at its end) is refused as REL17 (spec/release.md §4), not called missing.
    /// </summary>
    [Law("stub/install-unreadable", Slow = true)]
    public static void InstallUnreadable() {
        var (root, _, _) = NodeStore("install-unreadable");
        var install = Path.Combine(root, "install");
        var good = File.ReadAllText(install);
        foreach (var (what, text) in new[] {
            ("a line over 168 bytes", good + "world " + new string('a', 200) + "\n"),
            ("no newline at its end", good.TrimEnd('\n')),
            ("over 37712 bytes", good + string.Concat(Enumerable.Repeat(new string('x', 100) + "\n", 400))),
        }) {
            File.WriteAllText(install, text);
            var ran = Run("run", root);
            Assert.True(ran.Exit == 1 && ran.Output.StartsWith("refused REL17: ", StringComparison.Ordinal), $"{what}: the stub refuses it as REL17; it said {ran.Output.Trim()} and exited {ran.Exit}");
            var selected = Select(root);
            Assert.True(selected.Exit == 1 && selected.Output.Contains("refused REL17: ", StringComparison.Ordinal), $"{what}: the selector refuses it as REL17; it said {selected.Output.Trim()} and exited {selected.Exit}");
        }
        File.Delete(install);
        Assert.Equal("refused: there is no install record in the store\n", Run("run", root).Output, "a missing record is said missing");
    }
    /// <summary>
    /// A put of bytes the store has already (Cas.put, spec/channel.md §4) verifies the copy there and leaves no failure noted, so
    /// a later refusal names its own cause; a copy that no longer hashes to its name is replaced, and notes nothing either.
    /// </summary>
    [Law("stub/duplicate-put")]
    public static unsafe void DuplicatePut() {
        using var store = new StoreDirectory();
        using var stub = new StubCode(store.Path, 1 << 20);
        var root = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi(store.Path.Replace('\\', '/'));
        try {
            var bytes = "an object put twice"u8.ToArray();
            var name = Digest.Of(bytes);
            using var at = new Room(bytes);
            using var named = new Room(name.Bytes);
            string Failure() => System.Runtime.InteropServices.Marshal.PtrToStringAnsi((nint)stub.Call("Cas.failure")) ?? "";
            Assert.Equal(0UL, stub.Call("Cas.put", root, named, at, bytes.Length), "the first put");
            Assert.Equal("", Failure(), "no failure after the first put");
            Assert.Equal(0UL, stub.Call("Cas.put", root, named, at, bytes.Length), "the second put, the copy there verified");
            Assert.Equal("", Failure(), "a duplicate that verifies notes no failure");
            store.Corrupt(name, bytes);
            Assert.Equal(0UL, stub.Call("Cas.put", root, named, at, bytes.Length), "a put over a corrupt copy");
            Assert.Bytes(bytes, store.Get(name), "the corrupt copy is replaced by the verified bytes");
            Assert.Equal("", Failure(), "a repair notes no failure");
        } finally {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(root);
        }
    }
    /// <summary>
    /// A quit while the stub waits on the channel: 'puck run <store> <server>' asks the channel for its head before it
    /// launches, and a channel that takes the connection and never answers leaves it in its receive. SIGTERM then ends it
    /// within two seconds, with 0, whichever thread the kernel gives the signal to: the quit ends the receive, not only the
    /// node (spec/abi.md §5 entry 28).
    /// </summary>
    [Law("stub/quit-in-receive", Slow = true)]
    public static void QuitInReceive() {
        if (OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: the receive's quit is Linux's (a signal); Windows' is the quit event");
        }
        var (root, _, _) = NodeStore("quit-in-receive");
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var held = new System.Collections.Concurrent.ConcurrentBag<System.Net.Sockets.TcpClient>();
        _ = Task.Run(() => {
            while (true) {
                try { held.Add(listener.AcceptTcpClient()); } catch (System.Net.Sockets.SocketException) { return; } catch (ObjectDisposedException) { return; }
            }
        });
        using var p = Start("run", root, $"127.0.0.1:{port}");
        try {
            var watch = Stopwatch.StartNew();
            while (held.IsEmpty && watch.Elapsed < TimeSpan.FromSeconds(10)) {
                Thread.Sleep(20);
            }
            Assert.True(!held.IsEmpty, "the stub connects to the channel");
            Thread.Sleep(1000);                          // in its receive, for a head that never comes
            using (var kill = Process.Start(new ProcessStartInfo("kill") { ArgumentList = { "-TERM", p.Id.ToString(CultureInfo.InvariantCulture) }, UseShellExecute = false })!) {
                kill.WaitForExit();
            }
            var quit = Stopwatch.StartNew();
            var ended = p.WaitForExit(2_000);
            Console.WriteLine($"quit-in-receive: SIGTERM 1 s into the channel's receive: {(ended ? $"exited {p.ExitCode} after {quit.ElapsedMilliseconds} ms" : "still running 2 s after")}");
            Assert.True(ended, "the stub ends within 2 s of SIGTERM while it waits on the channel");
            Assert.Equal(0, p.ExitCode, "and exits 0");
        } finally {
            Killed(p);
            listener.Stop();
            foreach (var c in held) {
                c.Dispose();
            }
        }
    }
    const string NetQuit = """
        module NetQuit
        import Os
        import Bytes
        entry(start: ptr) -> u32 {
          let mode = stack(32)
          let port_text = stack(32)
          if Os.argument(start, 1, mode, 32) == 18446744073709551615 or Os.argument(start, 2, port_text, 32) == 18446744073709551615 { return 9 }
          let port = u32(min(Bytes.number(port_text, Bytes.length(port_text, 20)), 65535))
          Os.listen_quit()
          if Bytes.equal(mode, "connect", 8) {
            Os.out("ready\n", 6)
            let s = Os.connect_tcp(0x7F000001, port)
            Os.out(if s == 0 then "no connection\n" else "connected\n", if s == 0 then 14 else 10)
            return 0
          }
          let s = Os.connect_tcp(0x7F000001, port)
          if s == 0 { return 8 }
          let bytes = Os.reserve(67108864)
          Os.out("ready\n", 6)
          let sent = Os.send_all(s, bytes, 67108864)
          Os.out(if sent then "sent\n" else "not sent\n", if sent then 5 else 9)
          return 0
        }
        """;

    /// <summary>The NetQuit program asked to connect or send to port, and SIGTERM 1 s after it says it is ready: what it did.</summary>
    static (bool Ended, int Exit, long Ms, string Said) QuitDuring(string mode, int port) {
        var program = LinkProgram("net-quit", NetQuit);
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add(mode);
        start.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
        using var p = Process.Start(start)!;
        try {
            var ready = p.StandardOutput.ReadLineAsync();
            Assert.True(ready.Wait(TimeSpan.FromSeconds(10)) && ready.Result == "ready", $"the program is ready to {mode}");
            Thread.Sleep(1000);
            Assert.True(!p.HasExited, $"the program still waits on the network a second in, before it is asked to end (it said '{(p.HasExited ? p.StandardOutput.ReadToEnd().Trim() : "")}')");
            using (var kill = Process.Start(new ProcessStartInfo("kill") { ArgumentList = { "-TERM", p.Id.ToString(CultureInfo.InvariantCulture) }, UseShellExecute = false })!) {
                kill.WaitForExit();
            }
            var watch = Stopwatch.StartNew();
            var ended = p.WaitForExit(2_000);
            return (ended, ended ? p.ExitCode : -1, watch.ElapsedMilliseconds, ended ? p.StandardOutput.ReadToEnd().Trim() : "");
        } finally {
            Killed(p);
        }
    }

    /// <summary>
    /// A quit never waits on the network: a connect the peer never answers (a listener whose accept queue is full, so the
    /// kernel drops the SYN and connect(2) would retry it for about two minutes) ends within 2 s of SIGTERM, with no
    /// connection.
    /// </summary>
    [Law("stub/quit-in-connect", Slow = true)]
    public static void QuitInConnect() {
        if (OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: the network's quit is Linux's (a signal); Windows' is the quit event");
        }
        using var listener = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        listener.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        listener.Listen(0);
        var port = ((System.Net.IPEndPoint)listener.LocalEndPoint!).Port;
        var fillers = Enumerable.Range(0, 4).Select(_ => new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp)).ToList();
        try {
            foreach (var f in fillers) {
                _ = f.ConnectAsync(System.Net.IPAddress.Loopback, port);
            }
            Thread.Sleep(200);                           // the accept queue is full: the next SYN is dropped
            var (ended, exit, ms, said) = QuitDuring("connect", port);
            Console.WriteLine($"quit-in-connect: SIGTERM 1 s into a connect nobody answers: {(ended ? $"exited {exit} after {ms} ms, '{said}'" : "still running 2 s after")}");
            Assert.True(ended, "the program ends within 2 s of SIGTERM while it connects");
            Assert.Equal((0, "no connection"), (exit, said), "with 0, and no connection");
        } finally {
            foreach (var f in fillers) {
                f.Dispose();
            }
        }
    }

    /// <summary>
    /// A quit never waits on the network: sending 64 MiB to a peer that takes the connection and never reads (the socket's
    /// buffers fill and send(2) would wait for ever) ends within 2 s of SIGTERM, not sent.
    /// </summary>
    [Law("stub/quit-in-send", Slow = true)]
    public static void QuitInSend() {
        if (OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: the network's quit is Linux's (a signal); Windows' is the quit event");
        }
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var held = new System.Collections.Concurrent.ConcurrentBag<System.Net.Sockets.TcpClient>();
        _ = Task.Run(() => {
            while (true) {
                try { held.Add(listener.AcceptTcpClient()); } catch (System.Net.Sockets.SocketException) { return; } catch (ObjectDisposedException) { return; }
            }
        });
        try {
            var (ended, exit, ms, said) = QuitDuring("send", port);
            Console.WriteLine($"quit-in-send: SIGTERM 1 s into a send nobody reads: {(ended ? $"exited {exit} after {ms} ms, '{said}'" : "still running 2 s after")}");
            Assert.True(ended, "the program ends within 2 s of SIGTERM while it sends");
            Assert.Equal((0, "not sent"), (exit, said), "with 0, not sent");
        } finally {
            listener.Stop();
            foreach (var c in held) {
                c.Dispose();
            }
        }
    }
}
