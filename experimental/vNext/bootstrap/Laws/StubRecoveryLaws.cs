using System.Diagnostics;
using Puck.Formats;

namespace Puck.Laws;

public static partial class StubLaws {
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

    [Law("stub/sweep-owns-files", Slow = true)]
    public static void SweepOwnsFiles() {
        var store = Fresh("other-files");
        var dir = Directory.CreateDirectory(Path.Combine(store, "tmp")).FullName;
        var file = Path.Combine(dir, "player.txt");
        File.WriteAllText(file, "keep me");
        Assert.Equal(1, Select(store).Exit, "no install here");
        Assert.True(File.Exists(file) && File.ReadAllText(file) == "keep me", "even a mistaken store argument leaves the player's files alone");
    }

    [Law("stub/argument-bounds", Slow = true)]
    public static void ArgumentBounds() {
        var longRoot = new string('a', 513);
        var bad = new[] { Select(longRoot), Run("run", longRoot),
            Select("install", Fresh("long-channel"), "127.0.0.1:1", new string('a', 33), new string('0', 64)) };
        foreach (var ran in bad) {
            Assert.True(ran.Exit != 0 && ran.Output.StartsWith("refused", StringComparison.Ordinal)
                && !ran.Output.Contains("connection", StringComparison.Ordinal) && !ran.Output.Contains("no stub", StringComparison.Ordinal)
                && !ran.Output.Contains("no install", StringComparison.Ordinal), $"refused before opening a store or connecting: {ran}");
        }
    }
}
