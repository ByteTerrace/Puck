using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>Laws for how a temporal view's history judges a recurring motion (<see cref="SdfTemporalHistory.Recurring"/>):
/// its window is a second of the display's frames, and only a moved change that comes after a gap one settle spans, but
/// within the window, makes the motion recurring.</summary>
public sealed class SdfTemporalHistoryLawTests {
    [InlineData(0, 60L)]
    [InlineData(60, 60L)]
    [InlineData(144, 144L)]
    [InlineData(1, 3L)]
    [Theory]
    public void TheRecurringWindowIsASecondOfTheDisplaysFrames(int hertz, long frames) =>
        Assert.Equal(expected: frames, actual: SdfTemporalHistory.RecurringFramesAt(displayHertz: hertz));

    [InlineData(60, false)]
    [InlineData(144, true)]
    [Theory]
    public void AMovedChangeWithinTheWindowKeepsTheViewRenderingForIt(int hertz, bool recurs) {
        var history = new SdfTemporalHistory();
        var window = SdfTemporalHistory.RecurringFramesAt(displayHertz: hertz);

        history.Changed(moved: true, frame: 100L, displayHertz: hertz);
        // A body's rows, then its transforms a frame later: one motion.
        history.Changed(moved: true, frame: 101L, displayHertz: hertz);
        Assert.False(condition: history.Recurring(frame: 102L));
        // The next step, a hundred frames on: within a second at 144 Hz, past it at 60 Hz.
        history.Changed(moved: true, frame: 201L, displayHertz: hertz);
        Assert.Equal(expected: recurs, actual: history.Recurring(frame: 202L));
        Assert.Equal(expected: recurs, actual: history.Recurring(frame: (201L + window)));
        Assert.False(condition: history.Recurring(frame: (202L + window)));
    }
}
