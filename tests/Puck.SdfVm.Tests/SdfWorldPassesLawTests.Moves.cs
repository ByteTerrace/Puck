using System.Numerics;
using Puck.Shaders;
using Xunit;

namespace Puck.SdfVm.Tests;

// What moves a still view's render inputs is named: an edit to a light moves the tables' lights and nothing else moves the
// frames after it, so a still scene that keeps rendering names its cause in world.cadence's status.
public sealed partial class SdfWorldPassesLawTests {
    // The history fill's publications leave the views' signature alone while every probe stays within the convergence
    // bound, and the publication after the fill ends moves it once, so a still view takes one settle with the final
    // corrected probes and then stands (SdfMeshIrradiance.Publish).
    [Fact]
    public void AHistoryFillMovesTheIrradianceRevisionOnceWhenItEnds() {
        using var rig = new TemporalRig(sky: Layered, views: 1, cadence: true, temporal: true);

        var tables = rig.Selected.Tables!;
        var before = tables.MeshIrradianceRevision;
        var running = 0;

        // The rig's first lighting leaves the fill running behind the settled volume: every publication it makes is held
        // back, so the revision stands for as many frames as the fill takes.
        while (rig.Selected.MeshIrradiance.Describe().Contains(value: "history-fill=running", comparisonType: StringComparison.Ordinal)) {
            Assert.True(condition: (running < 3000), userMessage: "the history fill never ended");
            rig.Produce();
            running++;
            if (rig.Selected.MeshIrradiance.Describe().Contains(value: "history-fill=running", comparisonType: StringComparison.Ordinal)) {
                Assert.Equal(expected: before, actual: tables.MeshIrradianceRevision);
            }
        }

        // The frame the fill ends moves the revision once, so the view settles with the final corrected probes, and then
        // stands with the revision where it is.
        Assert.True(condition: (running > 0), userMessage: "the fill had ended before the law began");
        Assert.Equal(expected: (before + 1), actual: tables.MeshIrradianceRevision);
        Assert.False(condition: rig.Stood());
        for (var sample = 0; (sample < (2 * SdfWorldPackage.TemporalPeriod)); sample++) { rig.Produce(); }
        Assert.True(condition: rig.Stood(), userMessage: SdfCadenceMoves.Describe());
        for (var frame = 0; (frame < 30); frame++) { rig.Produce(); }
        Assert.True(condition: rig.Stood());
        Assert.Equal(expected: (before + 1), actual: tables.MeshIrradianceRevision);
    }
    [Fact]
    public void ALightEditIsNamedAsTheInputThatMovedTheFrame() {
        using var rig = new TemporalRig(views: 1, cadence: true);

        for (var frame = 0; (frame < 12); frame++) { rig.Produce(); }
        Assert.True(condition: rig.Stood());
        rig.Lights.Set(index: 0, light: rig.Lights[0] with { Color = new Vector3(x: 0.3f, y: 0.5f, z: 0.7f) });
        rig.SourceFrame = rig.SourceFrame with { };
        rig.Produce();
        Assert.False(condition: rig.Stood());

        var moved = SdfCadenceMoves.Describe();

        Assert.Contains(expectedSubstring: "tables.lights=", actualString: moved);
        Assert.Contains(expectedSubstring: "tables.lights", actualString: moved[moved.IndexOf(value: "latest frames", comparisonType: StringComparison.Ordinal)..]);
    }
}
