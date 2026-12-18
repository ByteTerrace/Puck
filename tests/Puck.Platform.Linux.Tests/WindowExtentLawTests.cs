namespace Puck.Platform.Linux.Tests;

/// <summary>The size a Linux window opens at (<see cref="LinuxWindowExtent"/>). The Deck's first run opened the gallery's
/// 1280x900 desktop window on Gamescope's 1280x800 screen, which scaled it down between bars.</summary>
public sealed class WindowExtentLawTests {
    private static Func<string, string?> Environment(params (string Name, string Value)[] variables) =>
        name => variables.FirstOrDefault(predicate: variable => (variable.Name == name)).Value;

    [Fact]
    public void Wayland_suspension_is_independent_of_activation_and_clears_with_the_next_state_list() {
        Assert.True(condition: WaylandNativeWindow.Suspended(states: [1, 4, 9]));
        Assert.True(condition: WaylandNativeWindow.Suspended(states: [9]));
        Assert.False(condition: WaylandNativeWindow.Suspended(states: [1]));
        Assert.False(condition: WaylandNativeWindow.Suspended(states: []));
    }

    [Fact]
    public void Under_Gamescope_a_window_takes_its_screen() =>
        Assert.Equal(expected: (1280U, 800U), actual: LinuxWindowExtent.Fit(fills: LinuxWindowExtent.InGamescope(environment: Environment(("XDG_CURRENT_DESKTOP", "gamescope"))), height: 900U, screenHeight: 800U, screenWidth: 1280U, width: 1280U));
    [Fact]
    public void A_smaller_window_fills_a_docked_screen_too() =>
        Assert.Equal(expected: (3840U, 2160U), actual: LinuxWindowExtent.Fit(fills: true, height: 900U, screenHeight: 2160U, screenWidth: 3840U, width: 1280U));
    [Fact]
    public void On_a_desktop_a_window_keeps_its_size_within_its_screen() {
        Assert.Equal(expected: (1280U, 900U), actual: LinuxWindowExtent.Fit(fills: false, height: 900U, screenHeight: 1440U, screenWidth: 2560U, width: 1280U));
        Assert.Equal(expected: (1280U, 800U), actual: LinuxWindowExtent.Fit(fills: false, height: 900U, screenHeight: 800U, screenWidth: 1280U, width: 1280U));
        Assert.Equal(expected: (1280U, 900U), actual: LinuxWindowExtent.Fit(fills: true, height: 900U, screenHeight: 0U, screenWidth: 0U, width: 1280U));
    }
    [InlineData("gamescope", null, true)]
    [InlineData("KDE", null, false)]
    [InlineData("ubuntu:GNOME", null, false)]
    [InlineData("KDE:gamescope", null, true)]
    [InlineData(null, "gamescope-0", true)]
    [InlineData(null, null, false)]
    [Theory]
    public void Gamescope_is_named_by_the_desktop_it_sets_or_its_display(string? desktop, string? display, bool expected) {
        var variables = new List<(string, string)>();

        if (desktop is not null) { variables.Add(item: ("XDG_CURRENT_DESKTOP", desktop)); }
        if (display is not null) { variables.Add(item: ("GAMESCOPE_WAYLAND_DISPLAY", display)); }
        Assert.Equal(expected: expected, actual: LinuxWindowExtent.InGamescope(environment: Environment(variables: [.. variables])));
    }
}
