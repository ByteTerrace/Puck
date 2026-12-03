using Xunit;

namespace Puck.World.Tests;

/// <summary>
/// CONTRACT UNDER TEST: a World prints its readiness lines on its own, once per transition, by the predicate
/// <c>world.wait bakes</c> waits on. The engine-ready line prints once, the first time the engine reads ready. The
/// bakes-settled line prints once per settle: at the boot's settle, and again each time something unsettles the bakes and
/// they settle again. The readiness here is a flag the law sets and the frames a counter it advances, so nothing is timed.
/// </summary>
public sealed class WorldReadinessAnnouncerLawTests {
    private const int SettleFrames = 4;

    // Settled since a mark once SettleFrames frames have passed it, as the presentation's bakes read.
    private sealed class FlagBakes : IWorldBakeReadiness {
        public long Frames { get; set; }
        public bool IsSettled { get; set; }
        public bool IsSettledSince(long mark) => (IsSettled && ((Frames - mark) >= SettleFrames));
        public string? PendingReasonSince(long mark) => (IsSettledSince(mark: mark) ? null : "still baking: world");
        public bool IsResidentSince(long mark) => IsSettledSince(mark: mark);
        public string? PendingResidencyReasonSince(long mark) => PendingReasonSince(mark: mark);
    }

    [Fact]
    public void EachReadinessLinePrintsOncePerTransition() {
        using var error = new StringWriter();
        var announcer = new WorldReadinessAnnouncer(error: error, settleFrames: SettleFrames);
        var bakes = new FlagBakes();
        var engine = false;
        var tick = 0UL;

        void Frames(int count) {
            for (var frame = 0; (frame < count); frame++) {
                bakes.Frames++;
                tick++;
                announcer.Observe(bakes: bakes, engineReady: engine, promised: 0L, tick: tick);
            }
        }
        string[] Lines() => error.ToString().Split(separator: Environment.NewLine, options: StringSplitOptions.RemoveEmptyEntries);

        // The boot: the engine comes ready while the bakes still run, then the bakes settle and stay settled.
        Frames(count: 6);
        Assert.Empty(Lines());
        engine = true;
        Frames(count: 6);
        Assert.Equal(expected: ["[engine: ready at tick 7]"], actual: Lines());
        bakes.IsSettled = true;
        Frames(count: 20);
        // Last seen unsettled at frame 12, so settled once frame 16 has measured the settle frames since.
        Assert.Equal(expected: ["[engine: ready at tick 7]", "[bakes: settled at tick 16]"], actual: Lines());

        // Each change that unsettles the bakes (a row edit, a camera moved to new demand) and settles again prints one more
        // line; staying settled prints nothing.
        for (var change = 0; (change < 3); change++) {
            bakes.IsSettled = false;
            Frames(count: 10);
            bakes.IsSettled = true;
            Frames(count: 20);
        }
        Assert.Equal(expected: 5, actual: Lines().Length);
        Assert.All(collection: Lines()[1..], action: static line => Assert.StartsWith(expectedStartString: WorldReadinessLines.BakesSettledPrefix, actualString: line));
        Assert.DoesNotContain(expectedSubstring: WorldReadinessLines.ReleasedBy, actualString: error.ToString());
    }
    // The host-promise line prints the account's promise whenever it has moved by the step or more since the last line, or
    // reached zero or left it, and never for movement under the step: the figure a reader reserves is the latest printed.
    [Fact]
    public void ThePromiseLinePrintsWhenThePromiseMovesByTheStepOrReachesOrLeavesZero() {
        using var error = new StringWriter();
        var announcer = new WorldReadinessAnnouncer(error: error, settleFrames: SettleFrames);
        var bakes = new FlagBakes();
        const long Step = WorldReadinessAnnouncer.PromiseStep;
        long[] promises = [0L, 1L, (Step / 2), (Step + 1L), ((Step * 3L) / 2L), (Step * 3L), ((Step * 2L) + 1L), ((Step * 2L) - 1L), 0L, 0L];

        foreach (var promised in promises) {
            bakes.Frames++;
            announcer.Observe(bakes: bakes, engineReady: false, promised: promised, tick: ((ulong)bakes.Frames));
        }

        Assert.Equal(
            expected: [1L, (Step + 1L), (Step * 3L), ((Step * 2L) - 1L), 0L],
            actual: error.ToString().Split(separator: '\n', options: StringSplitOptions.RemoveEmptyEntries).Select(selector: static line => (Puck.Hosting.Jobs.MemoryPromiseLine.TryRead(line: line, bytes: out var bytes) ? bytes : -1L))
        );
    }
}
