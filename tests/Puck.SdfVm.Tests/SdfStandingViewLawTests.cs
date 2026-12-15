using System.Numerics;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfStandingViewLawTests : SdfWorldPassesTestBase {
    [Fact]
    public void ANamedStillCameraStandsUntilExposureOrLightingChanges() {
        using var rig = new TemporalRig(views: 1, cadence: true);
        void AssertStanding() {
            rig.StandConverged();
            var renders = rig.World.FrameCounter;
            for (var frame = 0; frame < 12; frame++) { rig.Produce(named: true); }
            Assert.Equal(renders, rig.World.FrameCounter);
        }
        AssertStanding();
        var exposure = rig.SourceFrame.Exposure;
        rig.SourceFrame = rig.SourceFrame with { Exposure = exposure.HeldAt(exposure.Ev100 + 1f) };
        rig.Produce();
        Assert.False(rig.Stood());
        AssertStanding();
        rig.Lights.Set(0, rig.Lights[0] with { Color = new Vector3(.4f, .7f, .55f) });
        rig.SourceFrame = rig.SourceFrame with { };
        rig.Produce();
        Assert.False(rig.Stood());
        rig.SettleLighting();
        AssertStanding();
    }

    [Fact]
    public void ARefusedWindowQualityIncreaseKeepsTheInstalledOutput() {
        using var rig = new TemporalRig(views: 1, cadence: true);
        rig.StandConverged();
        var installed = rig.World.Plan;
        var extent = rig.World.Extent;
        rig.World.BudgetCapBytes = 1;
        rig.OutputExtent = 2 * Extent;
        for (var frame = 0; frame < 4; frame++) { rig.Produce(); }
        Assert.IsType<InvalidDataException>(rig.World.LastSwapError);
        Assert.Same(installed, rig.World.Plan);
        Assert.Equal(extent, rig.World.Extent);
        Assert.True(rig.World.IsReady);
        Assert.True(rig.Passes.HasRenderedResolvedView("world"));
    }
}
