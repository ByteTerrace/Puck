using System.Diagnostics;
using System.Globalization;

namespace Puck.Laws;

public static partial class StubLaws {
    /// <summary>
    /// How long a launch takes by stage, with nothing new and with a release of a new stub and 64 MiB: from the selector's start to the head's
    /// request, to the node's first line, and to the end. A record, for a channel on this machine; the bar is that a launch with nothing new has
    /// its node running within two seconds, whatever else the machine does.
    /// </summary>
    [Law("stub/launch-times", Slow = true, Most = 512, Keeps = 160)]
    public static void LaunchTimes() => LaunchTimesAsync().GetAwaiter().GetResult();

    static async Task LaunchTimesAsync() {
        const int runs = 15;
        var (a, b) = (StubA, StubB);
        await using var channel = new HostileChannel();
        var asset = new byte[64 << 20];
        new Random(1).NextBytes(asset);
        channel.Release(1, a.Bytes, ReadyThen(1));
        var template = StoreAt("times-template", channel, a);
        async Task<double[]> One(string store, params string[] marks) {
            channel.Times.Clear();
            var start = new ProcessStartInfo(Selector) { ArgumentList = { store }, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            var from = Stopwatch.GetTimestamp();
            using var p = Process.Start(start)!;
            var at = new Dictionary<string, long>(StringComparer.Ordinal);
            while (await p.StandardOutput.ReadLineAsync() is { } line) {
                at[line.Split(' ') is [var one, var two, ..] ? $"{one} {two}" : line] = Stopwatch.GetTimestamp();
            }
            await p.WaitForExitAsync();
            var end = Stopwatch.GetTimestamp();
            Assert.Equal(0, p.ExitCode, "the launch");
            Assert.True(marks.All(at.ContainsKey), $"it said {string.Join(", ", marks)}: {string.Join(", ", at.Keys)}");
            return [.. new[] { channel.Times.First() }.Concat(marks.Select(m => at[m])).Append(end).Select(t => Stopwatch.GetElapsedTime(from, t).TotalMilliseconds)];
        }
        void Say(string what, string[] stages, List<double[]> took) {
            string Of(IEnumerable<double> ms) {
                var sorted = ms.Order().ToArray();
                return string.Create(CultureInfo.InvariantCulture, $"{sorted[sorted.Length / 2]:0} ms ({sorted[^1]:0} at most)");
            }
            var parts = stages.Select((s, i) => $"{s} {Of(took.Select(t => t[i] - (i == 0 ? 0 : t[i - 1])))}");
            Console.WriteLine($"{what}, {took.Count} runs, medians: {string.Join(", ", parts)}; in all {Of(took.Select(t => t[^1]))}");
        }
        var still = new List<double[]>();
        for (var i = 0; i < runs; i++) {
            still.Add(await One(template, "release 1"));
        }
        Say("nothing new", ["to the head's request", "to the node's line", "to the end"], still);
        channel.Release(2, b.Bytes, ReadyThen(2), [asset]);
        var updated = new List<double[]>();
        for (var i = 0; i < runs; i++) {
            var store = Path.Combine(Fresh("times"), "store");
            CopyStore(template, store);
            updated.Add(await One(store, "accepted head", "release 2"));
        }
        Say($"a new stub and {asset.Length >> 20} MiB", ["to the head's request", "to the head accepted and the stub staged", "to the trial's node's line", "to the end"], updated);
        Assert.True(still.All(t => t[1] < 2000), $"nothing new: the node runs after {still.Max(t => t[1]):0} ms");
    }
}
