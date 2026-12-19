using System.Diagnostics;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>A release that brings a new stub (spec/release.md §4 and §5): the stub and the release are tried, kept or rolled back together.</summary>
public static partial class StubLaws {
    static string ReadyThen(int k) => $"  host.ready()\n  host.log(\"release {k}\", 9)\n  return 0";

    /// <summary>
    /// The game started twice while a new stub is on trial: the second copy neither rolls the trial back nor makes one of its own, but runs
    /// the active stub with its release, and the trial is promoted when it says it is healthy. Once the first copy is killed, its trial is
    /// the next launch's to roll back.
    /// </summary>
    [Law("stub/copies-trial", Slow = true)]
    public static void CopiesTrial() => CopiesTrialAsync().GetAwaiter().GetResult();

    static async Task CopiesTrialAsync() {
        var (a, b) = (StubA, StubB);
        var flag = "the trial may go on"u8.ToArray();
        foreach (var killed in new[] { false, true }) {
            await using var channel = new HostileChannel();
            channel.Release(1, a.Bytes, ReadyThen(1));
            var store = StoreAt("copies-trial-" + killed, channel, a);
            channel.Release(2, b.Bytes, $$"""
                  host.log("trying", 6)
                  let name = stack(32)
                  {{string.Join("\n  ", Digest.Of(flag).Bytes.ToArray().Select((v, i) => $"store(u8, name + {i}, {v})"))}}
                  let length = stack(8)
                  let word = stack(8)
                  store(u32, word, 0)
                  while host.object(name, length) == null bound 4294967295 { let woken = host.wait(word, 0, 10000000) }
                  host.ready()
                  host.log("release 2", 9)
                  return 0
                """);
            using var first = Process.Start(new ProcessStartInfo(Selector) { ArgumentList = { store }, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            try {
                Assert.True(Said(first, l => l == "trying").Contains("trying"), "the first copy tries the new stub");
                var before = File.ReadAllText(Path.Combine(store, "install"));
                Says(await Task.Run(() => Select(store)), 0, "another copy of the game is trying the new stub; running the active one\nrelease 1\n", "the second copy");
                Assert.Equal(before, File.ReadAllText(Path.Combine(store, "install")), "the record the first copy's trial stands in");
                if (killed) {
                    first.Kill(true);
                    first.WaitForExit();
                    Says(await Task.Run(() => Select(store)), 0, $"rolled back the trial stub {b.Hex}\nhead 2 was tried and rolled back; running the installed release\nrelease 1\n", "the launch after the first copy was killed");
                } else {
                    Put(store, flag);
                    var rest = await first.StandardOutput.ReadToEndAsync();
                    Assert.True(first.WaitForExit(30_000) && first.ExitCode == 0 && rest.Contains(Promotion(b.Hex), StringComparison.Ordinal), $"the trial is promoted: {rest}");
                    Assert.Equal((b.Hex, 2ul), (RecordOf(store).Active.ToString(), RecordOf(store).Sequence), "the new stub and its release");
                }
            } finally {
                Killed(first);
            }
        }
    }
}
