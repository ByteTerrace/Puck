using System.Diagnostics;
using Xunit;

namespace Puck.World.Tests;

/// <summary>
/// CONTRACT UNDER TEST: every edit loop measures from its own edit to the frame that shows it, and no loop is left
/// pending behind one that superseded it. A reload that finds its source unchanged while an earlier reload is still in
/// flight (the source watch's, then an explicit <c>world.reload</c>) gives the latest back to the earlier loop, whether
/// the earlier edit's frame arrived before the unchanged answer or after it; a loop whose successor made a real edit stops
/// at that edit's frame.
/// </summary>
public sealed class WorldIterationClockLawTests {
    // One produced frame over the clock's chain: each followed loop reaches its frame when the edit is installed, and
    // settles when the scene is.
    private static void Frame(WorldIterationClock clock, bool installed, bool settled) {
        var now = Stopwatch.GetTimestamp();

        clock.Chain.Follow(advance: (loop, _) => {
            loop.First ??= now;
            if (installed) { loop.Frame ??= now; }
            if (settled && (loop.Frame is not null)) { loop.Lit ??= now; }
        });
    }

    private static (WorldIterationClock Clock, long Watched, long Explicit) TwoReloads() {
        var clock = new WorldIterationClock(feed: new WorldPresentationFeed());
        var watched = clock.Begin(name: "world.reload", named: false);
        var explicitly = clock.Begin(name: "world.reload", named: false);

        return (clock, watched, explicitly);
    }

    [Fact]
    public void An_unchanged_reload_answered_after_the_edit_in_flight_installed_gives_the_frames_back_to_that_edits_loop() {
        var (clock, watched, explicitly) = TwoReloads();

        // The frame showing the watcher's edit arrives while the explicit reload's answer is still pending.
        Frame(clock: clock, installed: true, settled: false);
        clock.End(number: explicitly, reason: "the source is unchanged");
        Frame(clock: clock, installed: false, settled: true);

        var loops = clock.Chain.All;

        Assert.Equal(expected: watched, actual: clock.Chain.Latest!.Number);
        Assert.True(condition: loops[1].Withdrawn);
        Assert.NotNull(@object: loops[0].Frame);
        Assert.NotNull(@object: loops[0].Lit);
        Assert.Null(@object: loops[0].Ended);
        Assert.True(condition: clock.IsSettledSince(mark: watched));
    }

    [Fact]
    public void An_unchanged_reload_answered_before_any_frame_gives_the_latest_back_to_the_loop_in_flight() {
        var (clock, watched, explicitly) = TwoReloads();

        clock.End(number: explicitly, reason: "the source is unchanged");
        Frame(clock: clock, installed: true, settled: true);

        Assert.Equal(expected: watched, actual: clock.Chain.Latest!.Number);
        Assert.NotNull(@object: clock.Chain.All[0].Lit);
        Assert.Null(@object: clock.Chain.All[1].Frame);
        Assert.True(condition: clock.IsSettledSince(mark: watched));
    }

    [Fact]
    public void A_loop_whose_successor_made_an_edit_stops_at_the_successors_frame() {
        var (clock, watched, explicitly) = TwoReloads();

        Frame(clock: clock, installed: true, settled: true);

        var loops = clock.Chain.All;

        Assert.Equal(expected: explicitly, actual: clock.Chain.Latest!.Number);
        Assert.Null(@object: loops[0].Frame);
        Assert.StartsWith(expectedStartString: $"superseded by #{explicitly}", actualString: loops[0].Ended);
        Assert.NotNull(@object: loops[1].Lit);
        Assert.Null(@object: loops[1].Supersedes);
        Assert.False(condition: (watched == explicitly));
    }

    [Fact]
    public void A_refusal_after_the_frame_leaves_the_loop_as_it_stands() {
        var (clock, _, explicitly) = TwoReloads();

        Frame(clock: clock, installed: true, settled: false);
        clock.Refuse(number: explicitly, refusal: "a row refused");

        Assert.Equal(expected: explicitly, actual: clock.Chain.Latest!.Number);
        Assert.False(condition: clock.Chain.All[1].Withdrawn);
    }
}
