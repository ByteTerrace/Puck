using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Puck.Shaders;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfPassShadowsLawTests {
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "FitShadowLayers")]
    private static extern int Fit(SdfResidencySelector selector, MemoryAccount.DeviceReservation reservation,
        ReadOnlySpan<SdfMeshShadowCascades> anchors, int distant, bool glass, bool color);

    [Theory]
    [InlineData(1024, 4608)]
    [InlineData(2048, 8192)]
    public void SharedDistantAndRedrawLayersFitTogetherAndRecoverWithoutOscillating(int side, int budget) {
        var frame = Frame() with {
            ShadowTexels = side,
            Lights = SdfEnvironmentFixture.ShadowedDirectional(),
            ShadowCoverage = new SdfShadowCoverage(Near: 16f, Far: 120f, Casters: 200f),
        };
        var fit = SdfMeshShadowCascades.Fit(frame, 0);
        Assert.Equal(2, fit.Count);
        var account = SdfTestMemory.Account();
        var selector = new SdfResidencySelector(account, PhysicalMemory.Device);
        var bar = (long)budget << 20;
        account.SetBudget(PhysicalMemory.Device, bar);
        using var other = account.ReserveDevice("other", PhysicalMemory.Device, MemoryClass.Fixed);
        using var reservation = account.ReserveDevice("layers", PhysicalMemory.Device, MemoryClass.Fixed);
        int Choose() => Fit(selector, reservation, [fit, fit], side, glass: true, color: true);
        var full = Price(side);
        var half = Price(side >> 1);
        Assert.Equal(0, Choose());
        Assert.Equal(full, reservation.Peak);
        Fill(bar - half);
        Assert.Equal(1, Choose());
        Assert.Equal(half, reservation.Peak);
        Assert.Equal(0L, account.ReadAdmission(PhysicalMemory.Device).OverLimit);
        Fill(bar - full);
        Assert.Equal(1, Choose());
        Fill(bar - 2 * full);
        Assert.Equal(0, Choose());
        Assert.Equal(full, reservation.Peak);
        _ = Fit(selector, reservation, [], 0, glass: false, color: false);
        Assert.Equal(0L, reservation.Peak);

        void Fill(long bytes) => Assert.True(other.TryReserve(peak: bytes, floor: bytes));
        static long Price(int side) {
            var pair = 2L * side * side * GpuPixelFormats.TexelBytes(SdfWorldPackage.MeshShadowDepthAttachment.Format) +
                (long)SdfWorldPackage.ShadowBlockBytes((uint)side);
            // Two eyes each read a near and a far layer with coloured glass. They share a distant pair and two spares.
            return 7 * pair + 4 * (long)SdfWorldPackage.ShadowOpticalBytes((uint)side, true);
        }
    }

    [Fact]
    public void ASettledLayerOmitsLiveGlassTargetsAndAllLightVolumeLevelsWithoutRenumberingOtherViews() {
        var builder = new SdfProgramBuilder();
        _ = builder.AddMaterial(new SdfMaterial(Vector3.One));
        using var product = SdfFarProduct.Build(SdfFarProduct.Take(DrawnFrame() with { Program = builder.Build() }, new SdfFarProductOptions(0.01f))!)!;
        using var rig = new TemporalRig(views: 2, cadence: false, temporal: false, glass: true);
        var live = rig.SourceFrame.Views[0];
        var overlay = live with { FarOverlay = product, Unexposed = true, Quality = new SdfViewQuality { GeometryOnly = true, DisableSoftShadows = true } };
        var demand = SdfDisplayDemand.Capture([overlay, live, overlay, live], 1080);
        Assert.Equal(2, demand.RenderedCount);
        Assert.False(demand.Reads(0));
        Assert.True(demand.Reads(1));
        Assert.False(demand.Reads(2));
        Assert.True(demand.Reads(3));
        Assert.Equal(3, demand.Observers[1].View);
        var volume = new SdfMeshIrradianceParameters(true, default,
            Far: new SdfMeshIrradianceWindow(Vector3.One, (2, 2, 2), default), Geometry: 7u, Windows: 8u, Floor: 9u);
        var block = new byte[SdfFrameBlock.SizeBytes];
        var cameras = SdfMeshShadowCascades.Fit(rig.SourceFrame with { ShadowCoverage = new SdfShadowCoverage(16f, 120f, 200f) }, 0);
        int Offset(string member) => (int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member);
        SdfFrameBlock.WriteSceneLighting(block, live, volume, cameras);
        Assert.Equal(1f, BitConverter.ToSingle(block, Offset(SdfWorldPackage.MeshIrradianceSpacings) + 32));
        Assert.NotEqual(0u, BitConverter.ToUInt32(block, Offset(SdfWorldPackage.MeshShadowCount)));
        SdfFrameBlock.WriteSceneLighting(block, overlay, volume, cameras);
        Assert.Equal(0f, BitConverter.ToSingle(block, Offset(SdfWorldPackage.MeshIrradianceSpacings) + 32));
        Assert.Equal(0u, BitConverter.ToUInt32(block, Offset(SdfWorldPackage.MeshIrradianceGeometry)));
        Assert.Equal(0u, BitConverter.ToUInt32(block, Offset(SdfWorldPackage.MeshShadowCount)));
        Assert.Contains(rig.Passes.FragmentOf("world")!.Resources, static resource => resource.Name == SdfWorldPackage.Parts.GlassSums);
        rig.SourceFrame = rig.SourceFrame with { Views = [overlay, live] };
        rig.Produce();
        Assert.DoesNotContain(rig.Passes.FragmentOf("world")!.Resources, static resource => resource.Name == SdfWorldPackage.Parts.GlassSums);
    }
}
