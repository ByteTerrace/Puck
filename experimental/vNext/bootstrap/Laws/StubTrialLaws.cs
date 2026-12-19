using Puck.Executables;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>A release that brings a new stub (spec/release.md §4 and §5): the stub and the release are tried, kept or rolled back together.</summary>
public static partial class StubLaws {
    /// <summary>A third stub of this machine: the same sources, its root with one more byte, another one.</summary>
    static readonly Shared<(string Hex, byte[] Bytes)> StubC = new("a third stub", () => {
        var bytes = StubBytes(Windows ? ExecutablePlatform.Windows : ExecutablePlatform.Linux, RootModule([.. Convert.FromHexString(Releases.Root), 3]));
        return (Hex(Digest.Of(bytes)), bytes);
    });

    static string ReadyThen(int k) => $"  host.ready()\n  host.log(\"release {k}\", 9)\n  return 0";

    /// <summary>
    /// A release whose stub is rolled back goes with it: the old stub runs the old release, not the new one it was never tried with, in
    /// that launch and the next, and neither tries the failed release again. The release after it is accepted over the one left out.
    /// </summary>
    [Law("stub/trial-rollback-release", Slow = true)]
    public static void TrialRollbackRelease() => TrialRollbackReleaseAsync().GetAwaiter().GetResult();

    static async Task TrialRollbackReleaseAsync() {
        var (a, b) = (StubA, StubB);
        await using var channel = new HostileChannel();
        var first = channel.Release(1, a.Bytes, ReadyThen(1));
        var store = StoreAt("trial-rollback", channel, a);
        var second = channel.Release(2, b.Bytes);                     // its node never says it is ready
        var tried = $"head 2 was tried and rolled back; running the installed release\n";
        Says(await Task.Run(() => Select(store)), 0, $"accepted head 2 {second.Name}\nstaged stub {b.Hex}; restarting into it\nrelease 2\nrolled back the trial stub {b.Hex}\n{tried}release 1\n", "the trial fails");
        var r = RecordOf(store);
        Assert.Equal((a.Hex, first.Name, 1ul, Digest.Zero), (r.Active.ToString(), r.Manifest, r.Sequence, r.Trial), "the old stub with the old release");
        Says(await Task.Run(() => Select(store)), 0, $"{tried}release 1\n", "the next launch");
        var third = channel.Release(3, b.Bytes, ReadyThen(3));
        Says(Promoted(await Task.Run(() => Select(store)), b.Hex), 0, $"accepted head 3 {third.Name}\nstaged stub {b.Hex}; restarting into it\nrelease 3\n", "the release after it");
        r = RecordOf(store);
        Assert.Equal((b.Hex, a.Hex, third.Name, 3ul), (r.Active.ToString(), r.Previous.ToString(), r.Manifest, r.Sequence), "the new stub with its release");
        Says(await Task.Run(() => Select(store)), 0, "release 3\n", "and the launch after that");
    }

    /// <summary>A head published while a trial starts waits for the next launch: the trial runs the release it was staged with, is promoted, and only then is the newer one tried.</summary>
    [Law("stub/trial-head-moves", Slow = true)]
    public static void TrialHeadMoves() => TrialHeadMovesAsync().GetAwaiter().GetResult();

    static async Task TrialHeadMovesAsync() {
        var (a, b, c) = (StubA, StubB, StubC.Value);
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes, ReadyThen(1));
        var store = StoreAt("trial-moves", channel, a);
        var second = channel.Release(2, b.Bytes, ReadyThen(2));
        Manifest? third = null;
        channel.Answer = (path, _, _) => {
            if (third is null && path == $"/o/{second.Nodes[0].Hash}") {   // the head is accepted by now, and moves before the trial starts
                third = channel.Release(3, c.Bytes, ReadyThen(3));
            }
            return Task.FromResult(false);
        };
        Says(Promoted(await Task.Run(() => Select(store)), b.Hex), 0, $"accepted head 2 {second.Name}\nstaged stub {b.Hex}; restarting into it\nrelease 2\n", "the launch that stages release 2");
        Assert.Equal((b.Hex, second.Name), (RecordOf(store).Active.ToString(), RecordOf(store).Manifest), "release 2 and its stub");
        Says(Promoted(await Task.Run(() => Select(store)), c.Hex), 0, $"accepted head 3 {third!.Name}\nstaged stub {c.Hex}; restarting into it\nrelease 3\n", "the next launch");
        Assert.Equal((c.Hex, third.Name), (RecordOf(store).Active.ToString(), RecordOf(store).Manifest), "release 3 and its stub");
    }
}
