using System.Diagnostics;
using Puck.Formats;

namespace Puck.Laws;

public static partial class StubLaws {
    [Law("stub/slow-writer", Slow = true, Most = 160)]
    public static void SlowWriter() => SlowWriterAsync().GetAwaiter().GetResult();

    static async Task SlowWriterAsync() {
        var (_, a, _) = Faulty.Value;
        await using var channel = new HostileChannel();
        // Run by its plan it has no world of its own, so it keeps a checkpoint for the installed one, which has none yet.
        var first = channel.Release(1, a.Bytes, """
              let digest = stack(32)
              let genesis = stack(32)
              for i in 0..32 { store(u8, genesis + i, 0) }
              if host.store("a checkpoint", 12, digest) == 0 { host.checkpoint(address(world), genesis, digest) }
              host.log("release 1", 9)
              return 0
            """, globals: $"const world: [u8; 32] = ({Table(Named(FaultWorld))})");
        var store = StoreAt("slow-writer", channel, a, $"world slice {new string('1', 32)} {Named(FaultWorld)}\n");
        channel.Release(2, a.Bytes);
        var plan = first.Nodes[0].Hash.ToString();
        _ = Linked.Value;
        using var slow = Process.Start(new ProcessStartInfo(StubFile(store, a.Hex)) {
            ArgumentList = { "run", store }, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            Environment = { ["PUCK_FAULT"] = "ap1" },
        })!;
        try {
            Assert.True(Said(slow, l => l == "paused").Contains("paused"), "the update pauses after comparing install, at the rename");
            var (ran, took) = Timed("plan", store, plan);
            var acknowledged = RecordOf(store).Checkpoints.Count;
            Assert.True(!slow.HasExited && took < TimeSpan.FromSeconds(2), "the checkpoint returns before the slow writer resumes");
            Exited(slow);
            var after = RecordOf(store);
            Console.WriteLine($"checkpoint in {took.TotalMilliseconds:F0} ms, kept {acknowledged}, after rename {after.Checkpoints.Count}: {ran.Output}");
            Assert.Equal(acknowledged, after.Checkpoints.Count, "a successful checkpoint survives the delayed rename");
            Assert.True(ran.Output.Contains("REL23", StringComparison.Ordinal), "a timeout tells the player the checkpoint was refused");
            Assert.Equal(2ul, after.Sequence, "the slow update finishes");
            Says(Run("plan", store, plan), 0, "release 1\n", "the lock is available again");
            Assert.Equal(1, RecordOf(store).Checkpoints.Count, "the checkpoint is kept now");
        } finally {
            if (!slow.HasExited) { Killed(slow); }
        }
    }

    [Law("stub/unavailable-locks", Slow = true)]
    public static void UnavailableLocks() => UnavailableLocksAsync().GetAwaiter().GetResult();

    static async Task UnavailableLocksAsync() {
        var (a, b) = (StubA, StubB);
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var stores = new[] { "open", "lock", "trial" }.ToDictionary(k => k, k => StoreAt($"no-{k}", channel, a));
        channel.Release(2, b.Bytes, ReadyThen(2));
        var changed = new List<string>();
        foreach (var (file, store) in stores) {
            if (file == "trial") { Assert.Equal(2, Run("run", store).Exit, "stage a trial"); }
            var before = RecordOf(store).Text;
            Directory.CreateDirectory(Path.Combine(store, file)); // the OS refuses even without a competing writer
            var ran = Select(store);
            Console.WriteLine($"without {file}, selector exit {ran.Exit}: {ran.Output.TrimEnd()}");
            if (file == "lock") {
                Assert.True(ran.Output.Contains("refused REL23", StringComparison.Ordinal), "the update reached record publication");
            }
            if (ran.Exit != 0 || !ran.Output.EndsWith("release 1\n", StringComparison.Ordinal) || RecordOf(store).Text != before) {
                changed.Add($"{file}: {ran.Exit} {ran.Output}");
            }
        }
        Assert.True(changed.Count == 0, "run the installed release and preserve the record without a lock: " + string.Join(", ", changed));
    }

    /// <summary>
    /// A launch that could not join the store as it began, for another program held <store>/open past the wait, may write again once that lets
    /// go: the world it ran keeps its checkpoint when it ends. It wrote nothing for as long as it ran, so the player's session was lost.
    /// </summary>
    [Law("stub/open-held", Slow = true, Most = 160)]
    public static void OpenHeld() => OpenHeldAsync().GetAwaiter().GetResult();

    static async Task OpenHeldAsync() {
        var a = StubA;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes, $"  let cell = stack(8)\n  store(u32, cell, 0)\n  let woken = host.wait(cell, 0, 2500000000)\n{Keeper(1)}", worlds: OneWorld);
        var store = PlayedStore("open-held", channel, a);
        var open = Path.Combine(store, "open");
        File.WriteAllText(open, "");
        var held = new FileStream(open, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var let = Task.Delay(1500).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
        var ran = await Task.Run(() => Run("run", store));
        await let;
        Assert.True(ran.Exit == 0 && ran.Output.EndsWith("release 1\n", StringComparison.Ordinal), $"it plays: {ran}");
        Assert.Equal(6ul, KeptTick(store), $"the tick played is kept; it said: {ran.Output}");
    }

    [Law("stub/reinstall-keeps-lines", Slow = true)]
    public static void ReinstallKeepsLines() => ReinstallKeepsLinesAsync().GetAwaiter().GetResult();

    static async Task ReinstallKeepsLinesAsync() {
        var a = StubA;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes, Keeper(1), worlds: OneWorld);
        var store = StoreAt("reinstall", channel, a, $"world slice {new string('1', 32)} {Named(FaultWorld)}\n");
        Says(Select(store), 0, "release 1\n", "the game checkpoints");
        var before = RecordOf(store);
        Assert.Equal(1, before.Checkpoints.Count, "a checkpoint");
        var ran = Select("install", store, channel.At, "test", a.Hex);
        Assert.Equal(0, ran.Exit, ran.Output);
        Assert.Equal(before.Text, RecordOf(store).Text, "repeating the install keeps the world and checkpoint");
    }

    [Law("stub/trial-not-started", Slow = true, Most = 160)]
    public static void TrialNotStarted() => TrialNotStartedAsync().GetAwaiter().GetResult();

    static async Task TrialNotStartedAsync() {
        var (_, a, b) = Faulty.Value;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var store = StoreAt("not-started", channel, a);
        var refused = await RunFaulty("sx1", store);
        Console.WriteLine($"active: exit {refused.Exit} {refused.Output}");
        channel.Release(2, b.Bytes, ReadyThen(2));
        Assert.Equal(2, Run("run", store).Exit, "stage an update");
        var pending = RecordOf(store).Text;
        var failed = await RunFaulty("sx1", store);
        var next = await RunFaulty("none", store);
        Assert.True(failed.Exit == 0 && failed.Output.EndsWith("release 1\n", StringComparison.Ordinal)
            && next.Output.Contains(Promotion(b.Hex), StringComparison.Ordinal) && RecordOf(store).Sequence == 2,
            $"a failure to start costs no attempt:\n{pending}{failed.Output}then {next.Output}");
        Assert.True(refused.Exit != 0 && refused.Output.Contains(a.Hex, StringComparison.Ordinal), "the selector names the program it cannot start");
    }

    /// <summary>
    /// A trial this machine can never start (its program is taken away, or the system will not run it) costs its own release and no other: the
    /// next head is taken over it, whether it brings a stub or not. A staged trial held every later update back, for as long as it did not start.
    /// </summary>
    [Law("stub/trial-never-starts", Slow = true, Most = 160)]
    public static void TrialNeverStarts() => TrialNeverStartsAsync().GetAwaiter().GetResult();

    static async Task TrialNeverStartsAsync() {
        var (_, a, b) = Faulty.Value;
        foreach (var again in new[] { false, true }) {
            await using var channel = new HostileChannel();
            channel.Release(1, a.Bytes);
            var store = StoreAt($"never-starts-{again}", channel, a);
            var second = channel.Release(2, b.Bytes, ReadyThen(2));
            for (var launch = 0; launch < 2; launch++) {
                // The first start of the launch that stages it is the active stub's, so its second is refused; after that, the first.
                var ran = await RunFaulty(launch == 0 ? "sx2" : "sx1", store);
                Assert.True(ran.Exit == 0 && ran.Output.Contains("could not start stub", StringComparison.Ordinal) && ran.Output.EndsWith("release 1\n", StringComparison.Ordinal), $"launch {launch + 1} plays the installed release: {ran}");
                Assert.Equal((b.Hex, 0, second.Name), (RecordOf(store).Trial.ToString(), RecordOf(store).Attempts, RecordOf(store).Tried!.Value.Manifest), "and the trial waits");
            }
            channel.Release(3, again ? b.Bytes : a.Bytes, ReadyThen(3));
            var next = await RunFaulty(again ? "none" : "sx1", store);
            if (again) {
                // The trial starts after all, and is the second release's; the launch after it takes the third.
                Assert.True(next.Output.Contains(Promotion(b.Hex), StringComparison.Ordinal), $"a trial that starts is made: {next}");
                next = await RunFaulty("none", store);
            }
            var record = RecordOf(store);
            Assert.True(next.Exit == 0 && next.Output.EndsWith("release 3\n", StringComparison.Ordinal) && record is { Sequence: 3, Attempts: 0, Tried: null } && record.Trial.IsZero,
                $"the next release is taken over a trial that cannot start: {next}then\n{record.Text}");
        }
    }

    /// <summary>
    /// A selector that dies between marking the trial and starting it gives the next launch the trial all the same, once: a good release is not
    /// held back for a power cut. Cut short twice, or begun and not healthy, it is rolled back, so no release can hold every launch.
    /// </summary>
    [Law("stub/trial-interrupted", Slow = true, Most = 160)]
    public static void TrialInterrupted() => TrialInterruptedAsync().GetAwaiter().GetResult();

    static async Task TrialInterruptedAsync() {
        var (_, a, b) = Faulty.Value;
        async Task<string> Staged(string name, HostileChannel channel, string run) {
            channel.Release(1, a.Bytes);
            var store = StoreAt(name, channel, a);
            channel.Release(2, b.Bytes, run);
            Assert.Equal(2, Run("run", store).Exit, "a trial is staged");
            Assert.Equal(77, (await RunFaulty("sq1", store)).Exit, "the selector dies as it starts the trial");
            Assert.Equal(b.Hex, RecordOf(store).Trial.ToString(), "the trial still stands");
            return store;
        }
        await using (var channel = new HostileChannel()) {
            var store = await Staged("interrupted-once", channel, ReadyThen(2));
            var ran = await RunFaulty("none", store);
            Assert.True(ran.Exit == 0 && ran.Output.Contains(Promotion(b.Hex), StringComparison.Ordinal) && RecordOf(store).Sequence == 2, $"a trial that never began is made: {ran}");
        }
        await using (var channel = new HostileChannel()) {
            var store = await Staged("interrupted-twice", channel, ReadyThen(2));
            Assert.Equal(77, (await RunFaulty("sq1", store)).Exit, "and dies there again");
            var ran = await RunFaulty("none", store);
            Assert.True(ran.Exit == 0 && ran.Output.Contains($"rolled back the trial stub {b.Hex}", StringComparison.Ordinal) && ran.Output.EndsWith("release 1\n", StringComparison.Ordinal), $"the second is the last: {ran}");
        }
        await using (var channel = new HostileChannel()) {
            // Begun, and killed with its selector, as by a machine that went down with it.
            var store = await Staged("interrupted-begun", channel, """
                  host.log("began", 5)
                  let bell = stack(8)
                  store(u32, bell, 0)
                  while load(u32, bell) == 0 bound 4294967295 { let woken = host.wait(bell, 0, 1000000000) }
                  return 0
                """);
            using (var trial = Process.Start(new ProcessStartInfo(StubFile(store, b.Hex)) { ArgumentList = { "run", store, "--trial", "--selected", b.Hex }, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!) {
                var said = Said(trial, l => l == "began");
                Killed(trial);
                Assert.True(said.Contains("began"), string.Join(" | ", said));
            }
            var ran = await RunFaulty("none", store);
            Assert.True(ran.Exit == 0 && ran.Output.StartsWith($"rolled back the trial stub {b.Hex}", StringComparison.Ordinal) && ran.Output.EndsWith("release 1\n", StringComparison.Ordinal), $"a trial that began is not made again: {ran}");
        }
    }

    [Law("stub/trial-exit", Slow = true)]
    public static void TrialExit() => TrialExitAsync().GetAwaiter().GetResult();

    static async Task TrialExitAsync() {
        var (a, b) = (StubA, StubB);
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var store = StoreAt("trial-exit", channel, a);
        channel.Release(2, b.Bytes, $"  host.log(\"ran\", 3)\n  return {(Windows ? uint.MaxValue : 127u)}");
        var once = Select(store);
        var twice = Select(store);
        Assert.True(once.Output.Contains("ran\n", StringComparison.Ordinal) && once.Output.Contains("rolled back", StringComparison.Ordinal)
            && twice.Exit == 0 && !twice.Output.Contains("ran\n", StringComparison.Ordinal), $"a real child exit cannot look like a failure to start: {once.Output}then {twice.Output}");
    }

    [Law("stub/tried-sequence", Slow = true)]
    public static void TriedSequence() => TriedSequenceAsync().GetAwaiter().GetResult();

    static async Task TriedSequenceAsync() {
        var (a, b) = (StubA, StubB);
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var store = StoreAt("tried", channel, a);
        var second = channel.Release(2, b.Bytes);
        Assert.True(Select(store).Output.Contains("release 2\n", StringComparison.Ordinal), "second tried");
        var third = channel.Release(3, b.Bytes);
        Assert.True(Select(store).Output.Contains("release 3\n", StringComparison.Ordinal), "third tried");
        foreach (var head in new[] { second, third }) {
            channel.Head = head;
            var ran = Select(store);
            Assert.True(ran.Exit == 0 && ran.Output.EndsWith("release 1\n", StringComparison.Ordinal)
                && !ran.Output.Contains("staged", StringComparison.Ordinal), $"alternating old heads never restarts the trial: {ran.Output}");
        }
        channel.Release(4, b.Bytes, ReadyThen(4));
        Assert.True(Select(store).Output.Contains(Promotion(b.Hex), StringComparison.Ordinal), "a newer release with the same stub can succeed");
    }

    [Law("stub/no-update-pages", Slow = true, Most = 160)]
    public static void NoUpdatePages() => NoUpdatePagesAsync().GetAwaiter().GetResult();

    static async Task NoUpdatePagesAsync() {
        var (_, a, _) = Faulty.Value;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var store = StoreAt("reserve", channel, a);
        channel.Release(2, a.Bytes);
        channel.Release(3, a.Bytes);
        var failures = new List<string>();
        foreach (var n in new[] { 1, 2, 3 }) {
            var ran = await RunFaulty($"am{n}", store);
            if (ran.Exit != 0 || !ran.Output.EndsWith("release 1\n", StringComparison.Ordinal) || RecordOf(store).Sequence != 1) {
                failures.Add($"reservation {n}: exit {ran.Exit:x} {ran.Output}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Law("stub/staging-sync", Slow = true, Most = 160)]
    public static void StagingSync() => StagingSyncAsync().GetAwaiter().GetResult();

    static async Task StagingSyncAsync() {
        var (_, a, b) = Faulty.Value;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var store = StoreAt("sync", channel, a);
        channel.Release(2, b.Bytes, ReadyThen(2));
        var ran = await RunFaulty("ay1", store);
        var paths = ran.Output.Split('\n');
        var child = Array.IndexOf(paths, $"{store}/stubs/{b.Hex}");
        var parent = Array.IndexOf(paths, $"{store}/stubs");
        Assert.True(child >= 0 && parent > child && Array.LastIndexOf(paths, store) > parent, $"sync the placed program's directory through the store: {ran.Output}");
    }

    [Law("stub/trial-during-download", Slow = true)]
    public static void TrialDuringDownload() => TrialDuringDownloadAsync().GetAwaiter().GetResult();

    static async Task TrialDuringDownloadAsync() {
        var (a, b) = (StubA, StubB);
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var store = StoreAt("trial-during-download", channel, a);
        var second = channel.Release(2, b.Bytes);
        Ran? other = null;
        channel.Answer = async (path, _, _) => {
            if (path == $"/o/{second.Nodes[0].Hash}") {
                channel.Answer = null;
                other = await Task.Run(() => Select(store));
            }
            return false;
        };
        var late = await Task.Run(() => Select(store));
        Assert.True(other?.Output.Contains("rolled back the trial stub", StringComparison.Ordinal) == true, "the second copy finished its trial");
        Assert.True(late.Exit == 0 && late.Output.EndsWith("release 1\n", StringComparison.Ordinal)
            && !late.Output.Contains("staged", StringComparison.Ordinal), $"the delayed copy respects that failed trial: {late.Output}");
    }

    [Law("stub/new-world-full", Slow = true, Most = 160)]
    public static void NewWorldFull() => NewWorldFullAsync().GetAwaiter().GetResult();

    static async Task NewWorldFullAsync() {
        var (_, a, _) = Faulty.Value;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var store = StoreAt("new-world", channel, a);
        var plan = WorldPlan("a"u8.ToArray(), "b"u8.ToArray());
        channel.Release(2, a.Bytes, worlds: [("slice", plan)]);
        // One record rename succeeds. There is no room for a second, even on the next launch.
        var ran = await RunFaulty("aw2", store);
        var next = await RunFaulty("*d1", store);
        Assert.True(ran.Exit == 0 && next.Exit == 0 && next.Output.EndsWith("release 2\n", StringComparison.Ordinal)
            && RecordOf(store).Worlds.Count == 1, $"the new version includes its new world's identity: {ran.Output}then {next.Output}");
    }

    [Law("stub/promoted-during-download", Slow = true)]
    public static void PromotedDuringDownload() => PromotedDuringDownloadAsync().GetAwaiter().GetResult();

    static async Task PromotedDuringDownloadAsync() {
        var (a, b) = (StubA, StubB);
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes);
        var store = StoreAt("promoted-during-download", channel, a);
        var second = channel.Release(2, b.Bytes, ReadyThen(2));
        Ran? other = null;
        channel.Answer = async (path, _, _) => {
            if (path == $"/o/{second.Nodes[0].Hash}") {
                channel.Answer = null;
                other = await Task.Run(() => Select(store));
            }
            return false;
        };
        var late = await Task.Run(() => Run("run", store));
        Assert.True(other?.Output.Contains(Promotion(b.Hex), StringComparison.Ordinal) == true, "another selector promoted release 2");
        Assert.True(late.Exit == 2 && !late.Output.Contains("release 2\n", StringComparison.Ordinal), $"reselect after promotion, never run the other stub's node: {late}");
        Says(Select(store), 0, "release 2\n", "the selected stub runs its release");
    }

    [Law("stub/map-arena", Slow = true)]
    public static void MapArena() {
        var store = Fresh("arena");
        var image = ImageOf(Compile("module Entry\nexport fn run(host: Host, arena: ptr, boot: ptr) -> u32 { return 0 }\n"), "Entry");
        Put(store, image);
        var plan = NodePlan(new[] { new CodeEntry(Digest.Of(image), Seq<CodeSlot>.Empty) }, 0);
        foreach (var block in new[] { plan.Blocks[1] with { Size = 4096 }, plan.Blocks[1] with { Offset = uint.MaxValue - 63 } }) {
            var bytes = (plan with { Blocks = new[] { plan.Blocks[0], block } }).Encode();
            Put(store, bytes);
            Says(Run("map", store, Hex(Digest.Of(bytes))), 1, "refused: not a plan this platform maps\n", "entry block outside the arena");
        }
    }

    [Law("stub/poll-patience", Slow = true)]
    public static void PollPatience() => PollPatienceAsync().GetAwaiter().GetResult();

    static async Task PollPatienceAsync() {
        var name = Named("known").ToString();
        async Task Poll(bool answered) {
            await using var channel = new HostileChannel();
            channel.Answer = async (_, stream, token) => {
                if (answered) {
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 800000\r\n\r\npart"u8.ToArray(), token);
                    await Task.Delay(Timeout.Infinite, token);
                } else {
                    await Task.Delay(11_000, token);
                    await HostileChannel.Respond(stream, 304, [], $"ETag: \"{name}\"\r\n");
                }
                return true;
            };
            var (ran, took) = await Task.Run(() => Timed("head", channel.At, "test", name, "25"));
            Console.WriteLine($"poll, began answering {answered}: {took.TotalSeconds:F1} s {ran.Output}");
            Says(ran, answered ? 1 : 0, answered ? "refused CHN01\n" : $"304 {name}\n", "only waiting for an answer gets the extra 25 seconds");
            Assert.True(took.TotalSeconds < 16, "no extra wait after an answer begins");
        }
        await Task.WhenAll(Poll(true), Poll(false));
    }

    [Law("stub/sweep-owns-files", Slow = true)]
    public static void SweepOwnsFiles() {
        var store = Fresh("other-files");
        var dir = Directory.CreateDirectory(Path.Combine(store, "tmp")).FullName;
        var file = Path.Combine(dir, "player.txt");
        File.WriteAllText(file, "keep me");
        Assert.Equal(1, Select(store).Exit, "no install here");
        Assert.True(File.Exists(file) && File.ReadAllText(file) == "keep me", "even a mistaken store argument leaves the player's files alone");
    }

    [Law("stub/large-slow-object", Slow = true)]
    public static void LargeSlowObject() => LargeSlowObjectAsync().GetAwaiter().GetResult();

    static async Task LargeSlowObjectAsync() {
        await using var channel = new HostileChannel();
        var store = Fresh("slow-object");
        var name = Named("an unfinished object").ToString();
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.Answer = async (_, stream, end) => {
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 4294967296\r\n\r\n"u8.ToArray(), end);
            var chunk = new byte[4096];
            for (var i = 0; i < 24; i++) {
                await Task.Delay(500, end);
                await stream.WriteAsync(chunk, end);
            }
            sent.SetResult();
            return true;
        };
        var (ran, took) = await Task.Run(() => Timed("fetch", store, channel.At, name));
        Console.WriteLine($"4 GiB declared, 96 KiB at 8 KiB/s then disconnected: {took.TotalSeconds:F1} s");
        Says(ran, 1, "refused CHN01\n", "the peer stopped inside a large object");
        Assert.True(sent.Task.IsCompleted && took.TotalSeconds >= 12, "a transfer making progress survives more than ten seconds");
        Assert.True(!File.Exists(Path.Combine(store, "objects", name)) && Directory.GetFiles(Path.Combine(store, "tmp")).Length == 0, "nothing partial remains");
    }

    [Law("stub/argument-bounds", Slow = true)]
    public static void ArgumentBounds() {
        var longRoot = new string('a', 513);
        var bad = new[] { Select(longRoot), Run("get", longRoot, new string('0', 64)),
            Select("install", Fresh("long-channel"), "127.0.0.1:1", new string('a', 33), new string('0', 64)) };
        foreach (var ran in bad) {
            Assert.True(ran.Exit != 0 && ran.Output.StartsWith("refused", StringComparison.Ordinal)
                && !ran.Output.Contains("connection", StringComparison.Ordinal) && !ran.Output.Contains("no stub", StringComparison.Ordinal)
                && !ran.Output.Contains("no install", StringComparison.Ordinal), $"refused before opening a store or connecting: {ran}");
        }
    }
}
