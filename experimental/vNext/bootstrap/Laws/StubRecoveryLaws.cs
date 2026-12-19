using System.Diagnostics;
using Puck.Formats;

namespace Puck.Laws;

public static partial class StubLaws {
    [Law("stub/slow-writer", Slow = true)]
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
    [Law("stub/open-held", Slow = true)]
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

    [Law("stub/no-update-pages", Slow = true)]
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

    [Law("stub/staging-sync", Slow = true)]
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
