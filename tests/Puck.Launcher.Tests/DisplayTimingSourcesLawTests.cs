using Puck.Abstractions.Pacing;
using Xunit;

namespace Puck.Launcher.Tests;

/// <summary>Laws for <see cref="DisplayTimingSources"/>: the window's signal stands when it knows one, the presenter's
/// fills in when it does not, the window's variable-refresh facts stand either way, and either source's change moves the
/// version. The Deck's first run paced a 45 Hz Gamescope panel at 60 Hz: its Xwayland mode cannot follow Steam's rate, and the presenter's
/// refresh cycle was never read.</summary>
public sealed class DisplayTimingSourcesLawTests {
    private sealed class Source(DisplayTimingSnapshot timing) : IDisplayTimingInfo {
        public DisplayTimingSnapshot Timing { get; set; } = timing;
        public ulong DisplayConfigurationVersion { get; set; }
        public int Queries { get; private set; }

        public DisplayTimingSnapshot QueryDisplayTiming() {
            Queries++;

            return Timing;
        }
    }

    private static DisplayTimingSnapshot Signal(double hertz, VariableRefreshCapabilities variable = default) => new(Signal: new DisplaySignalTiming(hertz: hertz), VariableRefresh: variable);

    [Fact]
    public void AWindowThatKnowsItsSignalIsReadAlone() {
        var window = new Source(timing: Signal(hertz: 144.0, variable: VariableRefreshCapabilities.Unsupported));
        var presenter = new Source(timing: Signal(hertz: 45.0));

        Assert.Equal(expected: window.Timing, actual: new DisplayTimingSources(presenter: presenter, window: window).QueryDisplayTiming());
        Assert.Equal(expected: 0, actual: presenter.Queries);
    }
    [Fact]
    public void APresentersCadenceFillsInForAWindowThatKnowsNone() {
        var window = new Source(timing: new DisplayTimingSnapshot(Signal: DisplaySignalTiming.Unknown, VariableRefresh: VariableRefreshCapabilities.Unsupported));
        var presenter = new Source(timing: Signal(hertz: 45.0, variable: VariableRefreshCapabilities.CreateSupported(range: new VariableRefreshRange(maximumHertz: 90.0, minimumHertz: 40.0), source: VariableRefreshSource.AmdFreeSync)));
        var timing = new DisplayTimingSources(presenter: presenter, window: window).QueryDisplayTiming();

        Assert.Equal(expected: 45.0, actual: timing.Signal.Hertz);
        Assert.Equal(expected: VariableRefreshCapabilities.Unsupported, actual: timing.VariableRefresh);
        Assert.Equal(expected: 45.0, actual: DisplayTimingSources.Of(presenter: presenter, window: new object())!.QueryDisplayTiming().Signal.Hertz);
    }
    [Fact]
    public void EitherSourcesChangeMovesTheVersionAndNoSourceGivesNone() {
        var window = new Source(timing: DisplayTimingSnapshot.Unknown) { DisplayConfigurationVersion = 3UL };
        var presenter = new Source(timing: DisplayTimingSnapshot.Unknown) { DisplayConfigurationVersion = 5UL };
        var sources = new DisplayTimingSources(presenter: presenter, window: window);
        var before = sources.DisplayConfigurationVersion;

        presenter.DisplayConfigurationVersion++;
        Assert.NotEqual(expected: before, actual: sources.DisplayConfigurationVersion);
        before = sources.DisplayConfigurationVersion;
        window.DisplayConfigurationVersion++;
        Assert.NotEqual(expected: before, actual: sources.DisplayConfigurationVersion);
        Assert.Null(@object: DisplayTimingSources.Of(presenter: new object(), window: new object()));
        Assert.Equal(expected: DisplayTimingSnapshot.Unknown, actual: new DisplayTimingSources(presenter: null, window: null).QueryDisplayTiming());
    }
    // An explicit limit: a world authors 60 Hz, Gamescope's refresh cycle reads 45 Hz, and the swap chain then presents on
    // every one of the panel's refreshes.
    [Fact]
    public void AnAuthoredSixtyOnAFortyFiveHertzPanelPacesAtFortyFive() {
        var timing = new DisplayTimingSources(presenter: new Source(timing: Signal(hertz: 45.0)), window: null).QueryDisplayTiming();

        Assert.Equal(
            actual: PresentPacingPolicy.Resolve(requestedHertz: 60.0, timing: timing),
            expected: new PresentPacingDecision(Basis: PresentPacingBasis.ExplicitTarget, RefreshesPerPresent: 1U, TargetHertz: 45.0, TimerBoundsSwapChain: false)
        );
    }
}
