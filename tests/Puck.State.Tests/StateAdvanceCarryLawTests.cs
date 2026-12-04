using Xunit;

namespace Puck.State.Tests;

// StateAdvance.TryCarry moves a line onto another engine-tick clock, which a followed row's adoption writes so that the
// follower reads its leader's value at every tick, not only at the tick it adopted at. Two worlds' clocks run beside
// each other a fixed distance apart, so the law reads the leader's line at e + shift and the carried line at e, over a
// span of engine ticks from the latest the carry may stand at, and every whole-unit read and every turn must agree.
// A line rebased at the adoption's own tick instead would slip a unit of the floor whenever the two lines' fractions
// straddle a whole unit, which is why the carry anchors where the rate turns into whole units.
public sealed class StateAdvanceCarryLawTests {
    private static StateRow Row(CellKind kind) => new(Kind: kind, Name: CellName.Parse(candidate: "clock"));

    public static TheoryData<long, long, long, long, long> Lines => new() {
        // A slow day: one turn in 86,400 seconds, written at the leader's tick 12,345, the follower 9,000,000 ticks
        // younger.
        { 1L, 86400L, 4096L, 12_345L, 9_000_000L },
        // The same day, the follower older than the leader.
        { 1L, 86400L, 4096L, 12_345L, -3_000_000L },
        // A counter that falls three a second.
        { -3L, 1L, 900L, 7L, 151_200L },
        // A rate with an awkward denominator, so the anchor's period is long.
        { 5L, 7L, 0L, 1L, 5_000_000L },
        // A fast integer clock, several units an engine tick.
        { 7_000_000L, 1L, 0L, 0L, 1_234_567L },
    };

    [Theory]
    [MemberData(nameof(Lines))]
    public void ACarriedLineReadsItsSourceAtEveryTick(long numerator, long denominator, long baseValue, long epoch, long shift) {
        var advance = new StateAdvance(PerSecondDenominator: denominator, PerSecondNumerator: numerator);

        foreach (var kind in (CellKind[])[CellKind.Int, CellKind.Fixed]) {
            var row = Row(kind: kind);
            // Past a whole period of every rate below, an integer day's included, so an anchor always fits.
            var notAfter = 5_000_000_000UL;

            Assert.True(advance.TryCarry(
                baseValue: baseValue,
                carriedBase: out var carriedBase,
                carriedEpoch: out var carriedEpoch,
                epochEngineTick: epoch,
                kind: kind,
                notAfter: notAfter,
                shift: shift
            ), $"{numerator}/{denominator} {kind}: no carry");
            Assert.True(carriedEpoch <= notAfter, $"{numerator}/{denominator} {kind}: the carry stands at {carriedEpoch}, after {notAfter}");

            for (var step = 0UL; (step < 20_000UL); step++) {
                var tick = (notAfter + (step * 97UL));
                var source = ((ulong)(((long)tick) + shift));

                Assert.Equal(
                    expected: advance.ComputeCurrentValue(baseValue: baseValue, currentEngineTick: source, epochEngineTick: epoch, row: row),
                    actual: advance.ComputeCurrentValue(baseValue: carriedBase, currentEngineTick: tick, epochEngineTick: ((long)carriedEpoch), row: row)
                );
                Assert.Equal(
                    expected: advance.TurnAt(baseValue: baseValue, currentEngineTick: source, epochEngineTick: epoch, row: row),
                    actual: advance.TurnAt(baseValue: carriedBase, currentEngineTick: tick, epochEngineTick: ((long)carriedEpoch), row: row)
                );
            }
        }
    }

    [Fact]
    public void ACarryRefusesAnAnchorBeforeTheClockStarts() {
        var day = new StateAdvance(PerSecondDenominator: 86400L, PerSecondNumerator: 1L);

        // The leader's line was written long before this clock's tick zero, at a phase whose next whole unit falls past
        // the latest tick the carry may stand at.
        Assert.False(day.TryCarry(baseValue: 0L, carriedBase: out _, carriedEpoch: out _, epochEngineTick: 1L, kind: CellKind.Fixed, notAfter: 10UL, shift: 1_000_000L));
        Assert.False(new StateAdvance(PerSecondDenominator: 1L, PerSecondNumerator: 1L, By: "parent").TryCarry(
            baseValue: 0L, carriedBase: out _, carriedEpoch: out _, epochEngineTick: 0L, kind: CellKind.Fixed, notAfter: 10UL, shift: 0L));
    }
}
