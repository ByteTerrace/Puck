using System.Numerics;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfPassResidencyLawTests {
    [Fact]
    public void AReusedCameraSlotCannotReadThePreviousBindingsPortalEvidence() {
        using var rig = new TemporalRig(views: 2);
        rig.SourceFrame = rig.SourceFrame with { MeshCull = SdfMeshCullLevel.Occlusion, MeshDraws = DrawnFrame().MeshDraws };
        var camera = rig.SourceFrame.Views[0].Camera;
        bool Hidden() => rig.Passes.PortalOccluded("world", 0, in camera, default, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);

        // The upload model returns zeroed sight words, a completed hidden verdict.
        Assert.False(Hidden());
        for (var index = 0; index < 8; index++) { rig.Produce(); }
        Assert.True(Hidden());

        // Reuse both the ordinal and the same eye while older words are still in flight.
        rig.ViewIndex = 1;
        rig.Produce();
        Assert.False(Hidden());
        rig.ViewIndex = 0;
        // Drain every old copy before requesting anything for the returned view.
        for (var index = 0; index < 8; index++) { rig.Produce(); }
        Assert.False(Hidden());
        for (var index = 0; index < 8; index++) { rig.Produce(); }
        Assert.True(Hidden());
    }
}
