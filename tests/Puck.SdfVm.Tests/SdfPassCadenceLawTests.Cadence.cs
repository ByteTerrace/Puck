using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Shaders;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfPassCadenceLawTests : SdfWorldPassesTestBase {
    private static readonly string[] SkyToDisplay = [SdfWorldPackage.Parts.Sky, SdfWorldPackage.Parts.CompositeSurvey, SdfWorldPackage.Parts.Composite, SdfWorldPackage.Display];

    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void CadenceOwnerNameAloneRunsTheSurfaceAndItsConsumers(bool temporal) {
        var lights = SdfEnvironmentFixture.ShadowedDirectional();

        lights.ShadowSlots.SetOwner(owner: "original", slot: 0);
        using var rig = new TemporalRig(views: 1, cadence: true, temporal: temporal, lights: lights);

        rig.StandConverged();
        rig.Lights.ShadowSlots.SetOwner(owner: "replacement", slot: 0);
        rig.Produce();
        Assert.Equal(expected: ((string[])[SdfWorldPackage.Parts.Surface, SdfWorldPackage.Parts.ViewsProbes, SdfWorldPackage.Parts.Views,
            .. (temporal ? new[] { SdfWorldPackage.Resolve } : []), .. SkyToDisplay]),
            actual: Executed(work: CadenceWork(rig: rig)));
        rig.StandConverged();
    }
    [InlineData("drift", false)]
    [InlineData("twinkle", false)]
    [InlineData("fog-color", false)]
    [InlineData("volume", false)]
    [InlineData("fog-density", false)]
    [InlineData("haze", false)]
    [InlineData("medium", false)]
    [InlineData("light-color", false)]
    [InlineData("palette", false)]
    [InlineData("geometry-only", false)]
    [InlineData("sky-field-scale", false)]
    [InlineData("indirect-sources", false)]
    [InlineData("shadow-direction", false)]
    [InlineData("camera", false)]
    [InlineData("drift", true)]
    [InlineData("fog-density", true)]
    [InlineData("haze", true)]
    [InlineData("medium", true)]
    [InlineData("light-color", true)]
    [InlineData("palette", true)]
    [InlineData("geometry-only", true)]
    [InlineData("sky-field-scale", true)]
    [InlineData("indirect-sources", true)]
    [InlineData("shadow-direction", true)]
    [InlineData("camera", true)]
    [Theory]
    public void CadenceRunsExactlyTheChangedClass(string change, bool reduced) {
        using var rig = new TemporalRig(sky: Layered, views: 1, cadence: true, renderScale: (reduced ? 0.25f : 1f));

        rig.StandConverged();
        var frame = rig.SourceFrame;
        var executed = SkyToDisplay;

        switch (change) {
            case "sky-field-scale":
                frame = frame with { Views = [frame.Views[0] with { Quality = frame.Views[0].Quality with { SkyFieldScale = .5f } }] };
                break;
            case "geometry-only":
                // A sky layer's geometry is published unexposed (its expose share is zero, a lighting value), so the
                // shading passes run again beside the composite, which reads the flag.
                frame = frame with { Views = [frame.Views[0] with { Quality = frame.Views[0].Quality with { GeometryOnly = true } }] };
                goto case "lighting";
            case "drift": frame.Sky.First<SdfSkyClouds>().DriftOffset = new Vector2(x: 0.125f, y: 0.25f); break;
            case "twinkle": frame.Sky.First<SdfSkyStars>().TwinklePhase = 0.37f; break;
            case "fog-color": frame.Sky.First<SdfSkyGradient>().SetStop(color: new Vector3(x: 0.2f, y: 0.1f, z: 0.3f), elevation: -1f, index: 0); break;
            case "volume":
                frame = frame with {
                    Volumes = [new SdfVolume(Kind: SdfVolumeKind.Cloud, Position: Vector3.Zero,
                Rotation: Quaternion.Identity, HalfExtent: Vector3.One, DynamicSlot: SdfProgram.NoDynamicTransformSlot,
                Axis: 1f, Width: 1f, Speed: 0.5f, Seed: 123u, Steps: 8,
                Ramp: [new SdfDensityStop(Density: 0f, Color: Vector3.Zero), new SdfDensityStop(Density: 1f, Color: Vector3.One)],
                Intensity: 1f, Extinction: 0.5f)],
                }; break;
            case "fog-density": frame.Sky.Atmosphere.FogDensity = 0.08f; goto case "lighting";
            case "haze": frame.Sky.Atmosphere.HazeAmount = 0.2f; goto case "lighting";
            case "medium": frame.Sky.Atmosphere.MediumExtinction = 0.2f; goto case "lighting";
            case "light-color": frame.Lights.Set(index: 0, light: frame.Lights[0] with { Color = new Vector3(x: 0.2f, y: 0.4f, z: 0.6f) }); goto case "lighting";
            case "palette":
                frame = frame with {
                    Program = SdfProgram.Of(SdfFieldGraph.Admit(new SdfFieldEmission(frame.Program.Instructions),
                    new SdfAppearance([new SdfMaterial(new Vector3(x: .2f, y: .4f, z: .6f))]))),
                    ProgramChanged = true,
                };
                goto case "lighting";
            case "indirect-sources":
                frame = frame with { IndirectSources = SdfIndirectSources.Direct | SdfIndirectSources.Emission };
                goto case "lighting";
            case "lighting": executed = [SdfWorldPackage.Parts.ViewsProbes, SdfWorldPackage.Parts.Views, .. (reduced ? new[] { SdfWorldPackage.Resolve } : []), .. executed]; break;
            case "shadow-direction":
                frame.Lights.Set(index: 0, light: frame.Lights[0] with { Direction = new Vector3(x: 0.8f, y: 0.2f, z: 0.1f) });
                executed = [SdfWorldPackage.Parts.Surface, SdfWorldPackage.Parts.ViewsProbes, SdfWorldPackage.Parts.Views, .. (reduced ? new[] { SdfWorldPackage.Resolve } : []), .. executed];
                break;
            case "camera":
                frame = frame with { Views = [frame.Views[0] with { Camera = CameraSnapshot.LookAt(position: new Vector3(x: 1f, y: 0f, z: -5f), target: Vector3.Zero, fieldOfViewRadians: 1f, viewportWidth: Extent, viewportHeight: Extent) }] };
                executed = [SdfWorldPackage.Parts.Surface, SdfWorldPackage.Parts.ViewsProbes, SdfWorldPackage.Parts.Views, .. (reduced ? new[] { SdfWorldPackage.Resolve } : []), .. executed];
                break;
        }
        rig.SourceFrame = frame with { };
        rig.Produce();
        var work = CadenceWork(rig: rig);

        Assert.Equal(expected: string.Join(' ', executed), actual: string.Join(' ', Executed(work: work)));
        var dispatches = GpuWork.SubmissionKinds.IndexOf(value: GpuWork.Dispatches);
        var indirect = GpuWork.SubmissionKinds.IndexOf(value: GpuWork.IndirectDispatches);
        var barriers = GpuWork.SubmissionKinds.IndexOf(value: GpuWork.BufferBarriers);

        for (var pass = 0; (pass < work.PassLabels.Length); pass++) {
            if (work.GetPassState(pass: pass) == GpuPassState.Executed) {
                _ = work.TryGetPassCount(column: dispatches, pass: pass, value: out var directCount);
                _ = work.TryGetPassCount(column: indirect, pass: pass, value: out var indirectCount);
                // An executed pass dispatches: once, or once a step where it runs several (the probe lookup and its
                // gathers, the reflection pass's survey, trace and answer).
                Assert.True(condition: ((directCount + indirectCount) >= 1L), userMessage: $"{work.PassLabels[pass]} executed without a dispatch");
            } else {
                Assert.False(condition: work.TryGetPassCount(column: barriers, pass: pass, value: out _));
                Assert.False(condition: work.TryGetPassCount(column: dispatches, pass: pass, value: out _));
            }
        }
        rig.SettleLighting();
        rig.StandConverged();
    }
    [Fact]
    public void CadenceVisualChangesLeaveConvergedHistoryAndItsRingStanding() {
        using var rig = new TemporalRig(sky: Layered, views: 1, cadence: true, temporal: true);

        rig.StandConverged();

        var completed = 0u;

        for (var frame = 0; (frame < 12); frame++) {
            rig.SourceFrame.Sky.First<SdfSkyClouds>().DriftOffset = new Vector2(x: (frame + 0.1f), y: 0f);
            rig.SourceFrame = rig.SourceFrame with { };
            rig.Produce();
            Assert.Equal(expected: SkyToDisplay, actual: Executed(work: CadenceWork(rig: rig)));
            // A sky-only block carries the history's completed sample count, a converged period of samples, and no
            // sky-only frame advances it. The rig's readiness loop renders as many frames as its asynchronous builds
            // take, so the last block before the drift may be a resolve's (the count before its sample completed) or a
            // later frame's (the count after): the drift's own blocks are the reference.
            if (frame == 0) {
                completed = rig.HistoryFrames();
                Assert.True(condition: (completed >= SdfWorldPackage.NativeTemporalPeriod), userMessage: $"completed samples {completed}");
            }
            Assert.Equal(expected: completed, actual: rig.HistoryFrames());
        }
    }
    [Fact]
    public void CadenceLightingChangesOweAFullTemporalSettlingPeriod() {
        using var rig = new TemporalRig(sky: Layered, views: 1, cadence: true, temporal: true);

        rig.StandConverged();
        rig.SourceFrame.Lights.Set(index: 0, light: rig.SourceFrame.Lights[0] with { Color = new Vector3(x: 0.3f, y: 0.5f, z: 0.7f) });
        rig.SourceFrame = rig.SourceFrame with { };
        for (var sample = 0; (sample < SdfWorldPackage.NativeTemporalPeriod); sample++) {
            rig.Produce();
            Assert.False(condition: rig.Stood(), userMessage: $"lighting sample {sample}");
            Assert.Contains(SdfWorldPackage.Resolve, Executed(work: CadenceWork(rig: rig)));
        }
        // The relight's last publication changes what the shading passes gather, which owes the view one more period.
        rig.SettleLighting();
        rig.StandConverged();
    }
    // A caster moving outside the view redraws the world's shadow layers and nothing the views signature reads, so a shadow
    // sweeping the floor changes the view's pixels with no change of its own: the view owes the moved settle, its renders
    // with the resolve's phase restart armed, and stands again within it rather than a period on. The caster stands beside
    // the view's frustum, inside its near cascade. The rig's indirect light is off: a static caster that moves also relights
    // the irradiance volume, a change of the view's lighting that owes a period of its own.
    [Fact]
    public void AShadowCastFromOutsideTheViewSettlesAsAMovedDraw() {
        // The caster also needs a trace scene, even with indirect light off. Give the fixture a
        // stable host budget through landing and the subsequent scene replacement.
        var account = SdfTestMemory.TraceAccount();
        using var library = new SdfMeshLibrary(account: account);
        using var rig = new TemporalRig(views: 1, cadence: true, temporal: true, meshLibrary: library);

        rig.SourceFrame = rig.SourceFrame with { MeshDraws = [Caster(x: 8f)], IndirectSources = SdfIndirectSources.None, ShadowCoverage = new SdfShadowCoverage(Near: 16f, Far: 120f, Casters: 200f) };
        rig.StandConverged();
        Assert.Same(account, rig.Selected.MeshPathBake.HostAccount);
        Assert.Contains(account.ReadOwners().Owners, owner => owner.Name == "sdf.mesh-gi.volume" && owner.Owned > 0);
        rig.SourceFrame = rig.SourceFrame with { MeshDraws = [Caster(x: 8.5f)] };
        var moved = false;
        var renders = 0;

        // The cascades may draw the move over more than one upload, and a shadow that changes again within the recurring
        // window keeps the view rendering through it, so the law reads every render until the view stands for good.
        for (var frame = 0; (frame < (SdfTemporalHistory.RecurringFrames + (2 * SdfWorldPackage.ConvergedRenders))); frame++) {
            rig.Produce();
            if (!rig.Stood()) {
                renders++;
                moved = (moved || rig.TemporalMoved());
            }
        }
        Assert.True(condition: (renders > 0), userMessage: "the shadow change rendered the view");
        Assert.True(condition: moved, userMessage: $"the shadow change armed no phase restart over {renders} renders: {rig.Selected.Tables!.DescribeShadows()}");
        rig.StandConverged();

        // A quad standing up out of the floor, a unit high, at an x the camera on the z axis does not see.
        static SdfMeshDraw Caster(float x) => new(identity: "caster", material: 0, objectToWorld: Matrix4x4.CreateTranslation(xPosition: x, yPosition: 0f, zPosition: 0f),
            mesh: new SdfMesh(indices: new uint[] { 0, 1, 2, 0, 2, 3 }, positions: new Vector3[] { Vector3.Zero, Vector3.UnitY, (Vector3.UnitY + Vector3.UnitZ), Vector3.UnitZ }));
    }
    [Fact]
    public void CadenceCanBeDisabledAndDoesNotAllocateOnAStillView() {
        using var rig = new TemporalRig(sky: Layered, views: 1, cadence: true);

        rig.StandConverged();
        Assert.Equal(expected: 0L, actual: AllocationWindow.Least(window: () => rig.Produce()));
        rig.SourceFrame.Sky.First<SdfSkyClouds>().DriftOffset = new Vector2(x: 0.1f, y: 0f);
        rig.SourceFrame = rig.SourceFrame with { };
        rig.Produce();
        Assert.Equal(expected: SkyToDisplay, actual: Executed(work: CadenceWork(rig: rig)));
        rig.SourceFrame = rig.SourceFrame with { EnableCadenceGate = false };
        rig.Produce();
        Assert.Equal(expected: (string[])[ SdfWorldPackage.Parts.Surface, SdfWorldPackage.Parts.ViewsProbes, SdfWorldPackage.Parts.Views,
            .. SkyToDisplay], actual: Executed(work: CadenceWork(rig: rig)));
    }
    // A sky layer samples only a screen the world declares (SdfWorldResidency.DeclaredScreens), so a panorama naming a
    // screen no world declares reads no image, and the still view stands.
    [Fact]
    public void ASkyLayerNamingAnUndeclaredScreenLeavesTheStillViewStanding() {
        using var rig = new TemporalRig(sky: static sky => { _ = sky.Add(label: "panorama", parameters: new SdfSkyPanorama { Intensity = 1f, Screen = 0 }); }, views: 1, cadence: true);

        rig.StandConverged();
        for (var frame = 0; (frame < 3); frame++) {
            rig.Produce();
            Assert.True(condition: rig.Stood(), userMessage: $"frame {frame}");
        }
    }
    [InlineData("ambient", false)]
    [InlineData("reflection", false)]
    [InlineData("gradient", false)]
    [InlineData("sub-code-gradient", false)]
    [InlineData("panel", false)]
    [InlineData("panel-frame", false)]
    [InlineData("camera-panel", false)]
    [InlineData("ambient", true)]
    [InlineData("reflection", true)]
    [InlineData("gradient", true)]
    [InlineData("sub-code-gradient", true)]
    [InlineData("panel", true)]
    [InlineData("panel-frame", true)]
    [InlineData("camera-panel", true)]
    [Theory]
    public void CadenceTracksSkyLightingAtItsReaders(string change, bool reduced) {
        using var rig = new TemporalRig(views: 1, cadence: true, environment: true, renderScale: (reduced ? 0.25f : 1f), sky: sky => {
            sky.First<SdfSkyGradient>().SetStop(color: new Vector3(value: 0.25f), elevation: -1f, index: 0);
            sky.First<SdfSkyGradient>().SetStop(color: new Vector3(value: 0.25f), elevation: 1f, index: 1);
            _ = sky.Add(label: "panel", blend: SdfSkyBlend.Add,
                visibility: ((change == "camera-panel") ? SdfSkyVisibility.Camera : SdfSkyVisibility.Lighting),
                parameters: new SdfSkyPanel { Direction = Vector3.UnitZ, Size = new Vector2(value: 0.2f), Color = Vector3.One, Intensity = 1f });
        });
        rig.StandConverged();
        var sky = rig.SourceFrame.Sky;
        var renders = rig.Selected.Tables!.SkyEnvironmentRenders;

        switch (change) {
            case "ambient": sky.Block.Ambient = 0.5f; break;
            case "reflection": sky.Block.Reflection = 0.5f; break;
            case "gradient":
            case "sub-code-gradient":
                var color = new Vector3(value: ((change == "gradient") ? 0.5f : 0.25001f));
                sky.First<SdfSkyGradient>().SetStop(color: color, elevation: -1f, index: 0);
                sky.First<SdfSkyGradient>().SetStop(color: color, elevation: 1f, index: 1);
                break;
            case "panel-frame": sky.FrameUp = Vector3.Normalize(value: new Vector3(x: 0.00001f, y: 1f, z: 0f)); break;
            default: sky.First<SdfSkyPanel>().Intensity += 0.00001f; break;
        }
        rig.SourceFrame = rig.SourceFrame with { };
        var before = rig.World.FrameCounter;

        // A change of the layers the lighting sees renders a candidate, whose decision a converging view's lighting waits
        // for (sky-reading-owed) before its frame records: a candidate a display code away is published, and its map read
        // back, first, so the frame that records reads it.
        for (var frame = 0; ((rig.World.FrameCounter == before) && (frame < 8)); frame++) { rig.Produce(); }
        Assert.Equal(expected: (renders + ((change == "gradient") ? 1 : 0)), actual: rig.Selected.Tables.SkyEnvironmentRenders);
        // A frame after a hold meters its exposure again, which every shading pass reads, so a held change records the
        // surface and the views beside the sky's readers whatever the candidate's decision was; the publication count
        // above is what tells a sub-code candidate from one that crosses.
        var held = (change is "gradient" or "sub-code-gradient");
        var lit = (held || (change is not "camera-panel"));
        string[] expected = [.. (held ? new[] { SdfWorldPackage.Parts.Surface } : []), .. (lit ? new[] { SdfWorldPackage.Parts.ViewsProbes, SdfWorldPackage.Parts.Views } : []),
            .. ((lit && reduced) ? new[] { SdfWorldPackage.Resolve } : []), .. SkyToDisplay];

        Assert.Equal(expected: string.Join(' ', expected), actual: string.Join(' ', Executed(work: CadenceWork(rig: rig))));
        rig.SettleLighting();
        rig.StandConverged();
    }

    // A sky whose stack drifts and twinkles over the default gradient: a point run of stars and a field run of clouds.
    private static void Layered(SdfSky sky) {
        sky.LayerAt(index: 0).Visibility = SdfSkyVisibility.Camera;
        _ = sky.Add(blend: SdfSkyBlend.Add, label: "stars", parameters: new SdfSkyStars { Brightness = 1f });
        _ = sky.Add(label: "clouds", parameters: new SdfSkyClouds { Coverage = 0.5f });
    }
    private static GpuWorkSample CadenceWork(TemporalRig rig) {
        var sample = new GpuWorkSample();

        rig.World.PollReadbacks();
        Assert.True(condition: rig.World.TryReadCompleted(sample: sample));
        return sample;
    }
    private static string[] Executed(GpuWorkSample work) => [.. Enumerable.Range(start: 0, count: work.PassLabels.Length)
        .Where(predicate: pass => (work.GetPassState(pass: pass) == GpuPassState.Executed))
        .Select(selector: pass => work.PassLabels[pass].Split('$')[^1])];
}
