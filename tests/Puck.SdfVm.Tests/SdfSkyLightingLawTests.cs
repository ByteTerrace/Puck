using System.Numerics;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfSkyLightingLawTests {
    private const SdfSkyEnvironmentWork Direct = (SdfSkyEnvironmentWork.Candidate | SdfSkyEnvironmentWork.Publish);

    private static SdfSky Sky(Vector3 low, Vector3 high, SdfSkyVisibility visibility = SdfSkyVisibility.Both) {
        var sky = new SdfSky();

        sky.ClearLayers();
        var gradient = new SdfSkyGradient { Count = 2 };

        gradient.SetStop(color: low, elevation: -1f, index: 0);
        gradient.SetStop(color: high, elevation: 1f, index: 1);
        sky.Add(gradient, "light", visibility: visibility);
        return sky;
    }
    private static SdfSkyLayer[] Pack(SdfSky sky, out SdfSkyBlock block) {
        var layers = new SdfSkyLayer[SdfSky.MaxLayers];

        sky.Pack(SdfEnvironmentFixture.ShadowedDirectional(), 40f, new SdfSkyDetails(), out block, layers);
        return layers;
    }
    private static Vector3[] Project(SdfSky sky) {
        var layers = Pack(block: out var block, sky: sky);

        return Project(block: block, layers: layers);
    }
    // The CPU reference's coefficients of a packed sky, which the device's candidate reduction matches
    // (SdfSkyEnvironmentDeviceLawTests): what a law hands the refresh's decision in the device's place.
    private static Vector3[] Project(in SdfSkyBlock block, SdfSkyLayer[] layers) {
        var map = new Vector3[SdfSkyEnvironment.Texels];
        var coefficients = new Vector3[9];

        SdfSkyEnvironment.Render(block: block, layers: layers, map: map);
        SdfSkyEnvironment.Project(coefficients: coefficients, map: map);
        return coefficients;
    }
    private static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-6f) =>
        Assert.InRange(Vector3.Distance(value1: expected, value2: actual), 0f, tolerance);

    // One frame of a residency's environment producer, the device's candidate reduction stood in for by the CPU reference:
    // the refresh's work for the packed sky is submitted as the graph submits it (the candidate's ticket, then the
    // publication of the candidate it names), and a candidate's coefficients land for the decision once the frame is
    // done. Returns the work the frame recorded.
    private sealed class Producer {
        public SdfSkyEnvironmentRefresh Refresh { get; } = new();
        // The candidates submitted whose coefficients have not landed, oldest first.
        private readonly Queue<(long Ticket, Vector3[] Coefficients)> m_flight = new();

        public int Publications { get; private set; }
        public int Candidates { get; private set; }

        public SdfSkyEnvironmentWork Frame(SdfSky sky, bool physical = false, bool imageChanged = false, bool land = true, bool advance = true) {
            var layers = Pack(block: out var block, sky: sky);

            if (advance) { Refresh.Advance(); }
            var work = Refresh.Owes(block: block, layers: layers, physical: physical, imageChanged: imageChanged);
            var candidate = Refresh.NextTicket;
            var published = Refresh.PublishedTicketOf(direct: ((work & SdfSkyEnvironmentWork.Candidate) != 0));

            if ((work & SdfSkyEnvironmentWork.Candidate) != 0) {
                Refresh.CandidateSubmitted(ticket: candidate);
                m_flight.Enqueue(item: (candidate, SdfSkyEnvironmentRefresh.HasImages(block: block, layers: layers) ? new Vector3[9] : Project(block: block, layers: layers)));
                Candidates++;
            }
            if ((work & SdfSkyEnvironmentWork.Publish) != 0) {
                Refresh.PublishSubmitted(ticket: published);
                Publications++;
            }
            if (land) { Land(); }
            return work;
        }
        // Lands every candidate's coefficients in flight.
        public void Land() {
            while (m_flight.TryDequeue(result: out var flight)) { Refresh.Decide(coefficients: flight.Coefficients, ticket: flight.Ticket); }
        }
        // Renders frames past a drifting sky's hold (SdfSkyEnvironmentRefresh.DriftFrames).
        public void PassDrift(SdfSky sky) {
            for (var frame = 0; (frame < SdfSkyEnvironmentRefresh.DriftFrames); frame++) { _ = Frame(sky: sky); }
        }
    }

    [Fact]
    public void AConstantSkyHasNoHigherBandsAndItsIrradianceIsPiTimesRadiance() {
        var color = new Vector3(x: .5f, y: .25f, z: 1f);
        var coefficients = Project(sky: Sky(color, color));

        Assert.All(coefficients.Skip(count: 1), c => Assert.Equal(Vector3.Zero, c));
        foreach (var normal in new[] { Vector3.UnitX, -Vector3.UnitY, Vector3.UnitZ, Vector3.Normalize(value: Vector3.One) }) {
            Near((MathF.PI * color), SdfSkyEnvironment.Irradiance(coefficients: coefficients, normal: normal));
        }
    }
    [Fact]
    public void TwoColourSkyMatchesItsAnalyticCosineIntegralWithinOneThousandth() {
        var low = new Vector3(x: .125f, y: .25f, z: .5f);
        var high = new Vector3(x: 1f, y: .5f, z: .25f);
        var coefficients = Project(sky: Sky(low, high));

        for (var i = 0; (i <= 100); i++) {
            var y = ((i / 50f) - 1f);
            var normal = new Vector3(x: MathF.Sqrt(x: MathF.Max(x: 0f, y: (1f - (y * y)))), y: y, z: 0f);
            var analytic = (MathF.PI * (((low + high) * .5f) + ((high - low) * (y / 3f))));

            Near(analytic, SdfSkyEnvironment.Irradiance(coefficients: coefficients, normal: normal), .001f);
        }
    }
    [Fact]
    public void CameraOnlyAddsNoLightAndLightingOnlyAddsLightWithoutCameraRuns() {
        var camera = Sky(Vector3.One, Vector3.One, SdfSkyVisibility.Camera);

        Near(Vector3.Zero, SdfSkyEnvironment.Irradiance(coefficients: Project(sky: camera), normal: Vector3.UnitY));
        var lighting = Sky(Vector3.One, Vector3.One, SdfSkyVisibility.Lighting);

        Pack(block: out var block, sky: lighting);
        Assert.Equal(actual: block.BaseRun, expected: 0u);
        Assert.Equal(actual: block.UpperRuns, expected: 0u);
        Near(new Vector3(value: MathF.PI), SdfSkyEnvironment.Irradiance(coefficients: Project(sky: lighting), normal: Vector3.UnitY));
    }
    // The display-code rule, decided on the device's coefficients: a candidate within one code of the published sky is
    // skipped and publishes nothing, so sub-code changes accumulate against the published map until one crosses; a
    // camera-only change takes no candidate at all.
    [Fact]
    public void ACandidateBelowOneDisplayCodePublishesNothingAndOneAboveItPublishes() {
        var producer = new Producer();
        var step = (SdfSkyEnvironment.DisplayCode / MathF.PI);
        var sky = Sky(new Vector3(value: .25f), new Vector3(value: .25f));

        // The first render publishes the candidate it renders, with no decision.
        Assert.Equal(expected: Direct, actual: producer.Frame(sky: sky));
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: sky));
        producer.PassDrift(sky: sky);

        var below = Sky(new Vector3(value: (.25f + (.4f * step))), new Vector3(value: (.25f + (.4f * step))));

        Assert.Equal(expected: SdfSkyEnvironmentWork.Candidate, actual: producer.Frame(sky: below));
        Assert.True(condition: producer.Refresh.Skipped);
        Assert.False(condition: producer.Refresh.Awaiting);
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: below));
        Assert.Equal(expected: 1, actual: producer.Publications);
        producer.PassDrift(sky: below);

        // A second sub-code step crosses against the published sky, not the skipped candidate.
        var above = Sky(new Vector3(value: (.25f + (1.4f * step))), new Vector3(value: (.25f + (1.4f * step))));

        Assert.Equal(expected: SdfSkyEnvironmentWork.Candidate, actual: producer.Frame(sky: above));
        Assert.True(condition: producer.Refresh.Decided);
        Assert.True(condition: producer.Refresh.Awaiting);
        Assert.Equal(expected: SdfSkyEnvironmentWork.Publish, actual: producer.Frame(sky: above));
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: above));
        Assert.Equal(expected: 2, actual: producer.Publications);
        producer.PassDrift(sky: above);

        var changedCamera = Sky(new Vector3(value: (.25f + (1.4f * step))), new Vector3(value: (.25f + (1.4f * step))));

        changedCamera.Add(new SdfSkyStars { Brightness = 10f }, "camera", visibility: SdfSkyVisibility.Camera);
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: changedCamera));
        Assert.False(condition: producer.Refresh.Taken);
        Assert.Equal(expected: 3, actual: producer.Candidates);
    }
    // At most one candidate is in flight or awaiting its publication, so the candidate map a publication copies is the
    // one it decided on: a change while a candidate's coefficients are in flight waits for its decision, and a decided
    // candidate is published before the next is rendered.
    [Fact]
    public void ACandidateWaitsForTheOneInFlightAndForItsPublication() {
        var producer = new Producer();
        var dark = Sky(new Vector3(value: .1f), new Vector3(value: .1f));
        var light = Sky(new Vector3(value: .5f), new Vector3(value: .5f));
        var lighter = Sky(new Vector3(value: .5f), new Vector3(value: .5f));

        _ = lighter.Add(new SdfSkyPanel { Direction = Vector3.UnitY, Size = new Vector2(value: .5f), Color = Vector3.One, Intensity = 2f }, "panel",
            blend: SdfSkyBlend.Add, visibility: SdfSkyVisibility.Lighting);
        _ = producer.Frame(sky: dark);
        producer.PassDrift(sky: dark);
        Assert.Equal(expected: SdfSkyEnvironmentWork.Candidate, actual: producer.Frame(sky: light, land: false));
        // A new layer is an edit, taken at once, but its render waits for the decision in flight.
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: lighter, land: false));
        Assert.True(condition: producer.Refresh.Taken);
        producer.Land();
        Assert.Equal(expected: SdfSkyEnvironmentWork.Publish, actual: producer.Frame(sky: lighter));
        Assert.Equal(expected: SdfSkyEnvironmentWork.Candidate, actual: producer.Frame(sky: lighter));
        Assert.Equal(expected: SdfSkyEnvironmentWork.Publish, actual: producer.Frame(sky: lighter));
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: lighter));
        Assert.Equal(expected: 3, actual: producer.Publications);
    }
    [Fact]
    public void AForgottenPublicationIsOwedAgainWithoutTakingTheSameSkyAgain() {
        var producer = new Producer();
        var sky = Sky(new Vector3(value: .25f), new Vector3(value: .5f));

        Assert.Equal(expected: Direct, actual: producer.Frame(sky: sky));
        Assert.True(condition: producer.Refresh.Taken);
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: sky));

        // A withdrawn, refused or unproven submission, or a kernel reload, owes the device a publication of the same sky.
        producer.Refresh.Forget();
        Assert.Equal(expected: Direct, actual: producer.Frame(sky: sky));
        Assert.False(condition: producer.Refresh.Taken);
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: sky));

        // A drift inside its frames stays held across a forgetting: the publication is owed, no new candidate is taken.
        producer.Refresh.Forget();
        Assert.Equal(expected: Direct, actual: producer.Frame(sky: Sky(new Vector3(value: .25f), new Vector3(value: .51f))));
        Assert.True(condition: producer.Refresh.Held);
        Assert.False(condition: producer.Refresh.Taken);
    }
    // Coefficients of a candidate the refresh no longer awaits are never decided on, and a candidate whose coefficients
    // never arrive is owed again.
    [Fact]
    public void ADroppedOrForgottenCandidateIsNeverDecidedOn() {
        var producer = new Producer();
        var sky = Sky(new Vector3(value: .1f), new Vector3(value: .1f));
        var brighter = Sky(new Vector3(value: .6f), new Vector3(value: .6f));

        _ = producer.Frame(sky: sky);
        producer.PassDrift(sky: sky);
        Assert.Equal(expected: SdfSkyEnvironmentWork.Candidate, actual: producer.Frame(sky: brighter, land: false));
        var ticket = producer.Refresh.NextTicket - 1;

        producer.Refresh.Drop(ticket: ticket);
        Assert.Equal(expected: SdfSkyEnvironmentWork.Candidate, actual: producer.Frame(sky: brighter, land: false));
        producer.Refresh.Forget();
        producer.Land();
        Assert.False(condition: producer.Refresh.Decided);
        Assert.Equal(expected: Direct, actual: producer.Frame(sky: brighter));
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: brighter));
    }
    [Fact]
    public void GainsAtZeroAndNoFogOweNothingAndReenableCold() {
        var producer = new Producer();
        var sky = Sky(Vector3.One, Vector3.One);

        sky.Block.Ambient = sky.Block.Reflection = sky.Atmosphere.FogDensity = 0f;
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: sky));
        Assert.False(condition: producer.Refresh.Taken);
        sky.Block.Ambient = 1f;
        Assert.Equal(expected: Direct, actual: producer.Frame(sky: sky));
        Assert.True(condition: producer.Refresh.Taken);
    }
    [Fact]
    public void PhysicalLightingPublishesWithArtisticGainsDisabled() {
        var producer = new Producer();
        var sky = Sky(Vector3.One, Vector3.One);

        sky.Block.Ambient = sky.Block.Reflection = sky.Atmosphere.FogDensity = 0f;
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: sky));
        Assert.Equal(expected: Direct, actual: producer.Frame(sky: sky, physical: true));
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: sky, physical: true));
    }
    [Fact]
    public void PanoramaRefreshFollowsItsAcquiredImageWithoutADecision() {
        var producer = new Producer();
        var sky = Sky(Vector3.Zero, Vector3.Zero);
        var image = sky.Add(new SdfSkyPanorama { Intensity = 1f, Screen = 0 }, "live", visibility: SdfSkyVisibility.Lighting);
        var layers = Pack(block: out var block, sky: sky);

        Assert.Throws<NotSupportedException>(testCode: () => SdfSkyEnvironment.Render(block: block, layers: layers,
            map: new Vector3[SdfSkyEnvironment.Texels]));
        Assert.Equal(expected: Direct, actual: producer.Frame(sky: sky));
        Assert.False(condition: producer.Refresh.Taken);
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: sky));
        Assert.Equal(expected: Direct, actual: producer.Frame(sky: sky, imageChanged: true));
        sky.Parameters<SdfSkyPanorama>(index: image).Intensity = 2f;
        Assert.Equal(expected: Direct, actual: producer.Frame(sky: sky));
        Assert.Equal(expected: SdfSkyEnvironmentWork.None, actual: producer.Frame(sky: sky));
    }
    [Fact]
    public void APanelIsRectangularAndLightingVisibilityControlsItsIrradiance() {
        var panel = new SdfSkyPanel { Direction = Vector3.UnitZ, Size = new Vector2(x: .1f, y: .5f), Color = Vector3.One, Intensity = 2f };

        Assert.Equal(1f, SdfSkyEnvironment.Panel(panel, Vector3.UnitZ).W);
        Assert.Equal(0f, SdfSkyEnvironment.Panel(panel, Vector3.Normalize(value: new Vector3(x: .3f, y: 0f, z: 1f))).W);
        Assert.Equal(1f, SdfSkyEnvironment.Panel(panel, Vector3.Normalize(value: new Vector3(x: 0f, y: .3f, z: 1f))).W);
        var sky = Sky(Vector3.Zero, Vector3.Zero);
        var index = sky.Add(panel, "panel", blend: SdfSkyBlend.Add, visibility: SdfSkyVisibility.Lighting);

        Assert.True(condition: (SdfSkyEnvironment.Irradiance(coefficients: Project(sky: sky), normal: Vector3.UnitZ).X > .01f));
        sky.LayerAt(index: index).Visibility = SdfSkyVisibility.Camera;
        Near(Vector3.Zero, SdfSkyEnvironment.Irradiance(coefficients: Project(sky: sky), normal: Vector3.UnitZ));
    }
    [Fact]
    public void DifferenceFindsExtremaBetweenAxisNormals() {
        var coefficients = new Vector3[9];
        var zero = new Vector3[9];

        coefficients[1] = new Vector3(value: .1f);
        coefficients[3] = new Vector3(value: .1f);
        var maximum = SdfSkyEnvironment.IrradianceDifference(coefficients: coefficients, other: zero);
        var diagonal = SdfSkyEnvironment.Irradiance(coefficients: coefficients, normal: Vector3.Normalize(value: new Vector3(x: 1f, y: 1f, z: 0f))).X;

        Assert.InRange(Math.Abs(value: (maximum - diagonal)), 0d, 1e-7d);
        coefficients[4] = new Vector3(value: .2f);
        maximum = SdfSkyEnvironment.IrradianceDifference(coefficients: coefficients, other: zero);
        for (var i = 0; (i < 360); i++) {
            var angle = ((i * MathF.PI) / 180f);
            var actual = SdfSkyEnvironment.Irradiance(coefficients: coefficients, normal: new Vector3(x: MathF.Cos(x: angle), y: MathF.Sin(x: angle), z: 0f)).X;

            Assert.True(condition: (actual <= (maximum + 1e-7)));
        }
    }
}
