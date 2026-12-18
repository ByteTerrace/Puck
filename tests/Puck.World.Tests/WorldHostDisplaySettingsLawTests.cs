using Puck.Abstractions.Presentation;
using Xunit;

namespace Puck.World.Tests;

/// <summary>Laws for the host settings' display values: the resolved color space is the authored one, SDR by
/// default, and the paper white is the authored level or the SDR white level.</summary>
public sealed class WorldHostDisplaySettingsLawTests {
    private static WorldHostSettings Resolve(WorldHostDefaults defaults) => WorldHostSettings.Resolve(
        backendOverride: null,
        defaults: defaults,
        directXAvailable: false,
        exitAfterSecondsOverride: null,
        heightOverride: null,
        presentModeOverride: null,
        widthOverride: null
    );

    [Fact]
    public void OnlyAWindowWithNoRequestedSizeStartsMaximized() {
        var automatic = new WorldHostDefaults();
        var resolved = Resolve(defaults: automatic);

        Assert.True(condition: resolved.StartMaximized);
        Assert.Null(@object: resolved.TargetRenderRate);
        Assert.True(condition: Resolve(defaults: WorldHostDefaults.Absent).Headless);
        Assert.False(condition: Resolve(defaults: automatic with { Fullscreen = true }).StartMaximized);
        var offscreen = Resolve(defaults: automatic with { Presentation = WorldHostPresentation.Offscreen });
        Assert.False(condition: offscreen.StartMaximized);
        Assert.Equal(expected: automatic.InitialExtent, actual: (offscreen.Width, offscreen.Height));

        var sized = WorldHostSettings.Resolve(defaults: automatic, backendOverride: null, directXAvailable: false,
            widthOverride: 1280, heightOverride: 800, exitAfterSecondsOverride: null, presentModeOverride: null);
        Assert.False(condition: sized.StartMaximized);
        Assert.Equal(expected: (1280, 800), actual: (sized.Width, sized.Height));
    }

    [Fact]
    public void TheResolvedDisplayIsTheAuthoredOneAndSdrAtSdrWhiteByDefault() {
        var absent = Resolve(defaults: WorldHostDefaults.Absent);
        var hdr = Resolve(defaults: (WorldHostDefaults.Absent with {
            ColorSpace = DisplayColorSpace.ScRgb,
            PaperWhiteNits = 250.0,
        }));

        Assert.Equal(
            actual: (absent.ColorSpace, absent.PaperWhiteNits),
            expected: (DisplayColorSpace.Srgb, DisplayOutput.SdrWhiteNits)
        );
        Assert.Equal(
            actual: (hdr.ColorSpace, hdr.PaperWhiteNits),
            expected: (DisplayColorSpace.ScRgb, 250.0)
        );
    }
}
