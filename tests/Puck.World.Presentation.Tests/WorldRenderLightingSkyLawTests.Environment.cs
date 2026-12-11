using System.Numerics;
using Puck.SignedDistance;
using Puck.World.Client;
using Xunit;

namespace Puck.World.Presentation.Tests;

public sealed partial class WorldRenderLightingSkyLawTests {
    [Fact]
    public void KeyedSkyColourRefreshesOnlyAfterCrossingOneDisplayCode() {
        WorldRenderSkyLayer.Gradient Gradient(string color) => new(Stops: [
            new WorldRenderSkyStop(Color: new BindableColor(Raw: color), Elevation: -1f),
            new WorldRenderSkyStop(Color: new BindableColor(Raw: color), Elevation: 1f),
        ], Name: "light");
        var definition = Fixtures.BuildDocument() with {
            TimelineRaw = new WorldTimelineSection(Clocks: [new WorldClock(Name: "cycle", PeriodSeconds: 1d)]),
            RenderRaw = BaseDefaults() with {
                Sky = new WorldRenderSky(Clock: "cycle", Layers: [Gradient(color: "#404040")], Keys: [
                    new WorldRenderSkyKey(At: 0d, Layers: new Dictionary<string, WorldRenderSkyLayer> { ["light"] = Gradient(color: "#404040") with { Name = null } }),
                    new WorldRenderSkyKey(At: .5d, Layers: new Dictionary<string, WorldRenderSkyLayer> { ["light"] = Gradient(color: "#414141") with { Name = null } }),
                ]),
            },
        };

        Assert.True(condition: TryValidateLocal(definition: definition));
        var resolver = new WorldEnvironmentResolve(domains: new WorldValueDomainGuard());
        var refresh = new SdfSkyEnvironmentRefresh();

        // One frame of the environment producer past the drift hold, its candidate's coefficients from the CPU reference in
        // the device's place, landing for the decision once the frame is submitted.
        SdfSkyEnvironmentWork Frame(ulong tick) {
            var mirror = ClientFixtures.StateMirror(definition: definition, engineTick: tick);
            var resolved = resolver.Resolve(definition: definition, mirror: mirror, revision: 0);
            var layers = new SdfSkyLayer[SdfSky.MaxLayers];

            resolved.Sky.Pack(lights: resolved.Lights, farDistance: WorldRenderFarDistance.Resolve(defaults: definition.Render), details: new SdfSkyDetails(), block: out var block, layers: layers);
            for (var frame = 0; (frame < SdfSkyEnvironmentRefresh.DriftFrames); frame++) { refresh.Advance(); }
            var work = refresh.Owes(block: block, layers: layers);
            var candidate = refresh.NextTicket;
            var published = refresh.PublishedTicketOf(direct: ((work & SdfSkyEnvironmentWork.Candidate) != 0));

            if ((work & SdfSkyEnvironmentWork.Candidate) != 0) { refresh.CandidateSubmitted(ticket: candidate); }
            if ((work & SdfSkyEnvironmentWork.Publish) != 0) { refresh.PublishSubmitted(ticket: published); }
            if ((work & SdfSkyEnvironmentWork.Candidate) != 0) {
                var map = new Vector3[SdfSkyEnvironment.Texels];
                var coefficients = new Vector3[SdfSkyEnvironment.CoefficientCount];

                SdfSkyEnvironment.Render(block: block, layers: layers, map: map);
                SdfSkyEnvironment.Project(coefficients: coefficients, map: map);
                refresh.Decide(coefficients: coefficients, ticket: candidate);
            }
            return work;
        }
        Assert.Equal(expected: (SdfSkyEnvironmentWork.Candidate | SdfSkyEnvironmentWork.Publish), actual: Frame(tick: 0UL));
        Assert.Equal(expected: SdfSkyEnvironmentWork.Candidate, actual: Frame(tick: 1260UL));
        Assert.True(condition: refresh.Skipped);
        Assert.Equal(expected: SdfSkyEnvironmentWork.Candidate, actual: Frame(tick: 20160UL));
        Assert.False(condition: refresh.Skipped);
        Assert.True(condition: refresh.Decided);
        Assert.Equal(expected: SdfSkyEnvironmentWork.Publish, actual: Frame(tick: 20160UL));
    }
    [Fact]
    public void RepeatedPanelsResolveTheirFieldsAndLayerControls() {
        var resolved = Resolve(BaseDefaults() with {
            Sky = new WorldRenderSky(Layers: [
                new WorldRenderSkyLayer.Panel(Direction: Vector3.UnitZ, Size: new Vector2(x: .2f, y: .4f), Color: new BindableColor(Raw: "#4080FF"), Intensity: 2f, Blur: .1f, Name: "key"),
                new WorldRenderSkyLayer.Panel(Name: "fill") { Opacity = .5f, Tier = WorldSkyTier.Low, Visibility = WorldSkyVisibility.Camera },
            ]),
        });

        Assert.Equal(2, resolved.Sky.LayerCount);
        Assert.Equal(SdfSkyLayerKind.Panel, resolved.Sky.LayerAt(index: 0).Kind);
        Assert.Equal(SdfSkyVisibility.Lighting, resolved.Sky.LayerAt(index: 0).Visibility);
        Assert.Equal(SdfSkyBlend.Add, resolved.Sky.LayerAt(index: 0).Blend);
        var panel = resolved.Sky.Parameters<SdfSkyPanel>(index: 0);

        Assert.Equal(Vector3.UnitZ, panel.Direction);
        Assert.Equal(new Vector2(x: .2f, y: .4f), panel.Size);
        Assert.Equal(Fixtures.SceneLight(red: 64, green: 128, blue: 255), panel.Color);
        Assert.Equal(actual: panel.Intensity, expected: (2f * SdfSky.DefaultLuminance));
        Assert.Equal(actual: panel.Blur, expected: .1f);
        Assert.Equal(SdfSkyVisibility.Camera, resolved.Sky.LayerAt(index: 1).Visibility);
        Assert.Equal(.5f, resolved.Sky.LayerAt(index: 1).Opacity);
    }
    [Fact]
    public void PanelGeometryAndEnvironmentGainsRefuseInvalidValues() {
        bool Valid(WorldRenderSkyLayer.Panel panel) => TryValidateLocal(definition: Fixtures.BuildDocument() with {
            RenderRaw = BaseDefaults() with { Sky = new WorldRenderSky(Layers: [panel]) },
        });
        Assert.True(condition: Valid(panel: new WorldRenderSkyLayer.Panel()));
        Assert.False(condition: Valid(panel: new WorldRenderSkyLayer.Panel(Direction: Vector3.Zero)));
        Assert.False(condition: Valid(panel: new WorldRenderSkyLayer.Panel(Size: new Vector2(x: 0f, y: 1f))));
        Assert.False(condition: Valid(panel: new WorldRenderSkyLayer.Panel(Intensity: -1f)));
        Assert.False(condition: Valid(panel: new WorldRenderSkyLayer.Panel(Blur: float.NaN)));
        foreach (var gain in new[] { -1f, float.NaN, float.PositiveInfinity }) {
            Assert.False(condition: TryValidateLocal(definition: Fixtures.BuildDocument() with { RenderRaw = BaseDefaults() with { Environment = new WorldRenderEnvironment(Ambient: gain) } }));
            Assert.False(condition: TryValidateLocal(definition: Fixtures.BuildDocument() with { RenderRaw = BaseDefaults() with { Environment = new WorldRenderEnvironment(Reflection: gain) } }));
        }
        Assert.True(condition: TryValidateLocal(definition: Fixtures.BuildDocument() with { RenderRaw = BaseDefaults() with { Environment = new WorldRenderEnvironment(Ambient: 0f, Reflection: 0f) } }));
    }
}
