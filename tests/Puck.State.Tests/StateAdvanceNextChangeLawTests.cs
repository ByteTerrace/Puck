using Xunit;

namespace Puck.State.Tests;

// StateAdvance.TryNextChange answers the first engine tick a clock's read value moves at, which a rule's verdict over
// the clock stands until (RuleSchedule.ClockRows). A wake later than the true change is a skipped verdict that should
// have been judged, so the law checks the answer against stepping the read value one engine tick at a time: every tick
// before the answer reads the same value, and the answer itself reads a different one (or none ever does).
public sealed class StateAdvanceNextChangeLawTests {
    private static StateRow Row(CellKind kind, long? min = null, long? max = null) => new(
        Kind: kind,
        Max: max,
        Min: min,
        Name: CellName.Parse(candidate: "clock")
    );

    public static TheoryData<long, long, long, long?, long?> Clocks => new() {
        // A slow day: one turn in 86,400 seconds, read in sixteen fractional bits.
        { 1L, 86400L, 0L, null, null },
        // A counter that falls three a second, with an epoch ahead of the read.
        { -3L, 1L, 500L, null, null },
        // A fast integer clock, several units an engine tick.
        { 7_000_000L, 1L, 0L, null, null },
        // A gauge that fills to its ceiling and stays there.
        { 5L, 1L, 0L, null, 4L },
        // A drain held at its floor.
        { -2L, 1L, 0L, -1L, null },
    };

    [Theory]
    [MemberData(nameof(Clocks))]
    public void TheNextChangeIsTheFirstTickTheReadValueMoves(long numerator, long denominator, long epoch, long? min, long? max) {
        var advance = new StateAdvance(PerSecondDenominator: denominator, PerSecondNumerator: numerator);

        foreach (var kind in (CellKind[])[CellKind.Int, CellKind.Fixed]) {
            var row = Row(kind: kind, max: (max is { } high ? (kind == CellKind.Fixed ? (high << 16) : high) : null), min: (min is { } low ? (kind == CellKind.Fixed ? (low << 16) : low) : null));

            foreach (var start in (ulong[])[0UL, 1UL, 499UL, 500UL, 777_777UL]) {
                var now = advance.ComputeCurrentValue(baseValue: 0L, currentEngineTick: start, epochEngineTick: epoch, row: row);
                var exact = advance.TryNextChange(baseValue: 0L, currentEngineTick: start, engineTick: out var next, epochEngineTick: epoch, row: row);

                Assert.True(exact, $"{numerator}/{denominator} {kind} from {start}: the next change was not bounded");
                Assert.True(next > start, $"{numerator}/{denominator} {kind} from {start}: answered {next}, not after the read");

                // Step at most a million ticks: past that, a never-answer is taken as a held value.
                var horizon = Math.Min(val1: next, val2: (start + 1_000_000UL));

                for (var tick = (start + 1UL); (tick < horizon); tick++) {
                    Assert.True(
                        advance.ComputeCurrentValue(baseValue: 0L, currentEngineTick: tick, epochEngineTick: epoch, row: row) == now,
                        $"{numerator}/{denominator} {kind} from {start}: the value moved at {tick}, before the answered {next}"
                    );
                }
                if (next != ulong.MaxValue) {
                    Assert.NotEqual(expected: now, actual: advance.ComputeCurrentValue(baseValue: 0L, currentEngineTick: next, epochEngineTick: epoch, row: row));
                }
            }
        }
    }

    [Fact]
    public void AStoppedClockNeverChanges() {
        var advance = new StateAdvance(PerSecondDenominator: 1L, PerSecondNumerator: 0L);

        Assert.True(advance.TryNextChange(baseValue: 5L, currentEngineTick: 10UL, engineTick: out var next, epochEngineTick: 0L, row: Row(kind: CellKind.Int)));
        Assert.Equal(expected: ulong.MaxValue, actual: next);
    }
}
