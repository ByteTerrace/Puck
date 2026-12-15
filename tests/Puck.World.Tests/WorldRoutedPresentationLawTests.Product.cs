using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.World.Client;
using Xunit;

namespace Puck.World.Tests;

public sealed partial class WorldRoutedPresentationLawTests {
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Attach")]
    private static extern WorldRoutedWindow WindowOf(WorldRoutedScene scene);

    private static SdfFarProduct ProductOf(Vector3 color) {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new SdfMaterial(color));
        var mesh = new SdfMesh(new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, new uint[] { 0, 1, 2 });
        var source = new SdfFrame(Program: builder.Build(), ProgramChanged: false, Time: 0f, Views: [SdfViewSnapshot.None]) {
            MeshDraws = [new SdfMeshDraw(mesh, Matrix4x4.Identity, material, new object())],
        };
        return SdfFarProduct.Build(SdfFarProduct.Take(source, new SdfFarProductOptions(Cell: 0.01f))!)!;
    }

    [Fact]
    public void TwoProductWindowsAddOnePaletteAndMeshAndTheSeatStillReadsTheLiveScene() {
        using var north = Endpoint(definition: AwayDocument(), identity: Away, position: AwayPose);
        using var scene = new WorldRoutedScene(domains: new WorldValueDomainGuard(), endpoint: north, hostFrame: static () => null);
        using var product = ProductOf(Vector3.UnitX);
        using var later = ProductOf(Vector3.UnitY);
        var baseFrame = Capture(scene.FrameSource);
        var seat = baseFrame.Views[0];
        scene.BeginViews();
        _ = scene.AddView(seat);
        scene.EndViews();
        using var a = WindowOf(scene);
        using var b = WindowOf(scene);
        a.View = b.View = seat with { FarOverlay = product };
        Assert.False(a.DrawsProduct(baseFrame, product));
        scene.EndViews();
        var shared = Capture(scene.FrameSource);
        Assert.Equal(3, shared.Views.Count);
        Assert.Null(shared.Views[0].FarOverlay);
        Assert.True(a.DrawsProduct(shared, product));
        Assert.True(b.DrawsProduct(shared, product));
        Assert.False(a.DrawsProduct(shared, later));
        b.View = seat with { FarOverlay = product, Audience = 3 };
        Assert.False(b.DrawsProduct(shared, product));
        b.View = seat with { FarOverlay = product, Source = new object() };
        Assert.False(b.DrawsProduct(shared, product));
        b.View = a.View;
        var draw = Assert.Single(shared.MeshDraws, static row => row.FarOverlay);
        Assert.Same(product, draw.Identity);
        Assert.False(draw.InStaticScene);
        Assert.True(draw.CastsNoShadow);
        Assert.True(draw.Incidental);
        Assert.Equal(Vector3.UnitX, shared.Program.Appearance.Materials[draw.Material].Albedo);
        var emissions = scene.FrameSource.Emissions;
        a.Dispose();
        scene.EndViews();
        shared = Capture(scene.FrameSource);
        Assert.Equal(emissions, scene.FrameSource.Emissions);
        Assert.True(b.DrawsProduct(shared, product));
        b.View = seat with { FarOverlay = later };
        scene.EndViews();
        Assert.False(b.DrawsProduct(shared, later));
        shared = Capture(scene.FrameSource);
        Assert.False(b.DrawsProduct(shared, product));
        Assert.True(b.DrawsProduct(shared, later));
        Assert.Equal(Vector3.UnitY, shared.Program.Appearance.Materials[shared.MeshDraws[^1].Material].Albedo);
        b.Dispose();
        scene.EndViews();
        var live = Capture(scene.FrameSource);
        Assert.Single(live.Views);
        Assert.DoesNotContain(live.MeshDraws, static row => row.FarOverlay);
    }

    [Fact]
    public void ASettledLayerCanShareASunAndFixedBeaconButCannotReadALiveVolume() {
        var lights = new SdfLights();
        lights.Set(0, new SdfLight(SdfLightKind.Directional, Vector3.UnitY, Vector3.One, 1f, 0.0046f, true));
        lights.Set(1, new SdfLight(SdfLightKind.Point, Vector3.UnitX, Vector3.One, 1f, 2f, false));
        lights.Count = 2;
        var frame = new SdfFrame(Program: new SdfProgramBuilder().Build(), ProgramChanged: false, Time: 0f, Views: [SdfViewSnapshot.None]) {
            Lights = lights,
        };
        Assert.True(WorldRoutedScene.CanOverlayProduct(frame));
        var medium = new SdfVolume(Kind: SdfVolumeKind.Cloud, Position: Vector3.Zero,
            Rotation: Quaternion.Identity, HalfExtent: Vector3.One, DynamicSlot: 0,
            Axis: 1f, Width: 1f, Speed: 0.5f, Seed: 123u, Steps: 8,
            Ramp: [new SdfDensityStop(Density: 0f, Color: Vector3.Zero), new SdfDensityStop(Density: 1f, Color: Vector3.One)],
            Intensity: 1f, Extinction: 0.5f);
        Assert.False(WorldRoutedScene.CanOverlayProduct(frame with { Volumes = [medium] }));
        Assert.False(WorldRoutedScene.CanOverlayProduct(frame with { Volumes = [medium with { DynamicSlot = SdfProgram.NoDynamicTransformSlot }] }));
    }

    [Fact]
    public void AProductHasNoBodyLightsScreenBindingsOrShadowSlotsAndRejectsIncompatibleScenes() {
        using var north = Endpoint(definition: AwayDocument(), identity: Away, position: AwayPose);
        using var scene = new WorldRoutedScene(domains: new WorldValueDomainGuard(), endpoint: north, hostFrame: static () => null);
        using var product = ProductOf(Vector3.UnitX);
        var live = Capture(scene.FrameSource);
        var lights = new SdfLights();
        var point = new SdfLight(SdfLightKind.Point, Vector3.UnitY, Vector3.One, 1f, 1f, true);
        lights.Set(0, point);
        lights.Count = 1;
        lights.ShadowSlots.Configure(slots: 1, fadeCapacity: 0);
        lights.ShadowSlots.SetSlot(light: 0, slot: 0);
        var frame = live with { Lights = lights, Views = [live.Views[0], live.Views[0] with { FarOverlay = product }] };
        Assert.True(WorldRoutedScene.CanOverlayProduct(frame));
        var shaded = new SdfLights();
        shaded.CopyFrom(lights);
        shaded.Set(1, point with { Kind = SdfLightKind.Face });
        shaded.Count = 2;
        Assert.False(WorldRoutedScene.CanOverlayProduct(frame with { Lights = shaded }));
        var tables = new SdfPassValues(ScreenCount: 3, InstanceMaskWordCount: 0, MeshDraws: 0, DebugMode: 0, Lights: shaded);
        var block = new byte[SdfFrameBlock.SizeBytes];
        uint Read(string name) => BitConverter.ToUInt32(block, (int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(name));
        SdfFrameBlock.Write(block, in tables, frame, 0, 64, 36);
        Assert.Equal(2u, Read(SdfWorldPackage.LightCount));
        Assert.Equal(3u, Read(SdfWorldPackage.ScreenCount));
        Assert.Equal(1u, Read(SdfWorldPackage.ShadowSlotCount));
        SdfFrameBlock.Write(block, in tables, frame, 1, 64, 36);
        Assert.Equal(1u, Read(SdfWorldPackage.LightCount));
        Assert.Equal(0u, Read(SdfWorldPackage.ScreenCount));
        Assert.Equal(0u, Read(SdfWorldPackage.ShadowSlotCount));
        Assert.Equal(uint.MaxValue, Read(SdfWorldPackage.ShadowRoles));
        lights.Set(0, point with { DynamicSlot = 0 });
        Assert.False(WorldRoutedScene.CanOverlayProduct(frame));
    }
}
