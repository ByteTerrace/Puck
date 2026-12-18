using System.Numerics;

using Puck.Hosting.Jobs;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws over <see cref="SdfFieldSlice"/> sampled through <see cref="SdfMeshPathBake.Probe"/>, driven on the CPU: the test
/// answers each lattice as the bake kernel would, from an analytic field at the lattice's points with the kernel's
/// tetrahedral gradient. An exact field reads a gradient of one everywhere and draws white on the gradient panel; a gauge
/// that underestimates reads below one and draws blue; the slice's lattices go before a pending group's, a returned
/// lattice is taken again, and a new program restarts the slice.
/// </summary>
public sealed class SdfFieldSliceLawTests {
    // The slice laws drive progress by answering lattices. Give each run a readback budget independent of other laws.
    private static MeshBakeTestRun SliceRun(string residency) => new(new SdfMeshPathBake {
        HostAccount = new MemoryAccount(availablePhysicalBytes: static () => null, installedPhysicalBytes: (64L << 30), lowMemorySignaled: static () => false),
        Residency = residency,
    });

    private static readonly Vector3 SphereCentre = new(x: 0.2f, y: 0.5f, z: -0.1f);

    private const float SphereRadius = 0.6f;

    private static readonly Vector3 GaugeRadii = new(x: 0.9f, y: 0.3f, z: 0.5f);

    // An exact sphere.
    private static float Sphere(Vector3 point) => ((point - SphereCentre).Length() - SphereRadius);
    // The exponent-2 superellipsoid gauge, minR·(|p/r| - 1): a bound that underestimates away from the smallest radius.
    private static float Gauge(Vector3 point) => (MathF.Min(x: GaugeRadii.X, y: MathF.Min(x: GaugeRadii.Y, y: GaugeRadii.Z)) * ((point / GaugeRadii).Length() - 1f));
    private static float Far(Vector3 point) => 1.0e9f;
    // The bake kernel's answer to a batch: at each lattice's points, the field the selector names (every instance, or the
    // segments no instance owns), with the tetrahedral gradient a sixty-fourth of the lattice's cell out.
    private static byte[] Answer(SdfMeshBakeBatch batch, Func<Vector3, float> instances, Func<Vector3, float> world) {
        var bytes = new byte[batch.OutputBytes];
        var offset = 0;

        foreach (var lattice in batch.Lattices) {
            var field = ((lattice.Selector == int.MinValue) ? world : instances);
            var spacing = lattice.TapSpacing;

            if (lattice.Searches) {
                _ = lattice.Search(output: bytes.AsSpan(offset, lattice.OutputBytes), probe: SdfMeshBakeTaps.Probe(field: field, spacing: spacing));
                offset += lattice.OutputBytes;
                continue;
            }
            for (var local = 0; (local < lattice.Samples); local++) {
                var position = lattice.SampleAt(local: local);
                var gradient = (lattice.Gradients ? SdfMeshBakeTaps.Gradient(field: field, point: position, spacing: spacing) : Vector3.Zero);

                lattice.WriteSample(bytes.AsSpan(offset, lattice.OutputBytes), local, field(arg: position), 0, gradient);
            }
            offset += lattice.OutputBytes;
        }

        return bytes;
    }
    // A program of one instance, a box, whose group the bake owes alongside the slice.
    private static SdfFrame Frame(Vector3 half) {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.BeginInstance(boundCenter: Vector3.Zero, boundRadius: (half.Length() + 0.05f))
            .ResetPoint()
            .Box(halfExtents: half, material: material, round: 0f)
            .EndInstance();
        return new SdfFrame(Program: builder.Build(), ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
    }
    // A worker can hold the gate when TryTake asks. Inspect the very first batch granted, without consuming
    // any other batch or advancing the frame while the worker finishes.
    private static SdfMeshBakeBatch TakeBatch(SdfMeshPathBake bake) {
        SdfMeshBakeBatch? batch = null;

        TestLiveness.Until(reason: bake.Describe, step: () => bake.TryTake(batch: out batch, field: bake.Program));
        return batch!;
    }
    // Answers the slice's lattices frame by frame until its completion runs, and returns how many frames that took. An
    // answer lands as the bake's next frame applies it under the bake's gate, and the answer that completes the slice
    // hands its completion to the bake's pool (SdfMeshPathBake.Probe), so after each frame the law waits out a completion
    // that frame started: the frame count, not the pool's timing, decides.
    private static int Drive(SdfMeshPathBake bake, SdfMeshDresser dresser, SdfFieldSlice slice, Func<Vector3, float> instances, Func<Vector3, float> world, Func<bool> done, SdfFrame? frame = null) {
        var frames = 0;
        // An empty program still supplies the field identity required by TryTake.
        var driven = (frame ?? new SdfFrame(Program: new SdfProgramBuilder().Build(), ProgramChanged: true, Time: 0f, Views: []));

        TestLiveness.Within(building: () => (slice.Done && !done()), frames: 64, reason: () => $"the slice never completed: {bake.Describe()}", step: () => {
            if (done()) { return true; }
            _ = dresser.Dress(frame: driven);
            if (bake.TryTake(batch: out var batch, field: bake.Program)) {
                bake.Complete(batch: batch, samples: Answer(batch: batch, instances: instances, world: world));
            }
            frames++;
            return done();
        });
        return frames;
    }
    private static Vector3 Pixel(byte[] rgba, int width, int column, int row) {
        var at = (((row * width) + column) * 4);

        return new Vector3(x: rgba[at], y: rgba[(at + 1)], z: rgba[(at + 2)]);
    }

    [Fact]
    public void AnExactFieldReadsAGradientOfOneAndDrawsWhite() {
        using var bakeRun = SliceRun(residency: "slice-exact");
        var bake = bakeRun.Bake;
        var dresser = bakeRun.Dresser;
        var completions = 0;
        // The plane passes 0.4 m from the sphere's centre, where the stencil's error is far under a thousandth, cutting a
        // circle of radius √(0.6² - 0.4²).
        var slice = new SdfFieldSlice(axis: SdfAxis.Z, bands: 0.1f, centre: new Vector2(x: SphereCentre.X, y: SphereCentre.Y), completed: _ => completions++, half: 1f, offset: (SphereCentre.Z + 0.4f), resolution: 64);

        Assert.True(condition: bake.Probe(slice: slice));
        Assert.True(condition: bake.Pending);
        Assert.False(condition: bake.Probe(slice: new SdfFieldSlice(axis: SdfAxis.X, bands: 0.1f, centre: Vector2.Zero, half: 1f, offset: 0f, resolution: 16)));

        // An empty program: every lattice samples the unowned segments alone, here the sphere.
        _ = Drive(bake: bake, dresser: dresser, done: () => (completions > 0), instances: Far, slice: slice, world: Sphere);

        Assert.Equal(actual: completions, expected: 1);
        Assert.True(condition: slice.Done);
        Assert.False(condition: bake.Pending);

        var described = slice.Describe();

        Assert.StartsWith(actualString: described, comparisonType: StringComparison.Ordinal, expectedStartString: "z=0.3 centre=(0.2,0.5) half=1 64x64 bands=0.1 d=[-0.19");
        // The stencil's float rounding reads a thousandth either side of one.
        Assert.Matches(actualString: described, expectedRegexPattern: @"clipped=0% world=100% \|grad d\| min=(0\.999|1) mean=1 max=(1\.001|1) off=0% near-surface\(\|d\|<=0\.0938\) min=(0\.999|1) mean=1 max=(1\.001|1) off=0%$");

        var rgba = slice.Render();

        Assert.Equal(expected: (((2 * 64) * 64) * 4), actual: rgba.Length);
        // The centre is inside (cool), a corner outside (warm); the gradient panel is white outside and dimmed inside.
        var inside = Pixel(column: 32, rgba: rgba, row: 32, width: 128);
        var outside = Pixel(column: 0, rgba: rgba, row: 0, width: 128);

        Assert.True(condition: (inside.Z > inside.X), userMessage: $"inside {inside}");
        Assert.True(condition: (outside.X > outside.Z), userMessage: $"outside {outside}");
        Assert.Equal(expected: new Vector3(value: 255f), actual: Pixel(column: (64 + 0), rgba: rgba, row: 0, width: 128));
        Assert.Equal(expected: new Vector3(value: 204f), actual: Pixel(column: (64 + 32), rgba: rgba, row: 32, width: 128));
        // The surface crosses the middle row the circle's radius right of the centre: black on the gradient panel, white on
        // the left.
        var surface = (32 + ((int)MathF.Round(x: ((MathF.Sqrt(x: ((SphereRadius * SphereRadius) - 0.16f)) / (2f / 64f)) - 0.5f))));

        Assert.Equal(expected: Vector3.Zero, actual: Pixel(column: (64 + surface), rgba: rgba, row: 32, width: 128));
        Assert.Equal(expected: new Vector3(value: 255f), actual: Pixel(column: surface, rgba: rgba, row: 32, width: 128));
    }
    [Fact]
    public void AGaugeReadsBelowOneAndDrawsBlueWhileTheSliceGoesBeforeAPendingGroup() {
        using var bakeRun = SliceRun(residency: "slice-gauge");
        var bake = bakeRun.Bake;
        var dresser = bakeRun.Dresser;
        var frame = Frame(half: new Vector3(value: 0.25f));
        var completions = 0;
        // The slice spans multiple lattices, all before the group's lattice in the batch.
        var slice = new SdfFieldSlice(axis: SdfAxis.Y, bands: 0.05f, centre: Vector2.Zero, completed: _ => completions++, half: 1.2f, offset: 0.1f, resolution: 512);

        _ = dresser.Dress(frame: frame);
        Assert.True(condition: bake.Probe(slice: slice));
        var first = TakeBatch(bake: bake);
        // Every slice lattice precedes the box's group, even when the whole slice fits in one batch. The group's first
        // lattice is a coarse search's grid, which the take hands to the pool to be bounded before it samples
        // (QueueBounds), so the first batch holds the slice's lattices alone.
        var lattice = first.Lattices[0];

        Assert.Equal((2 * slice.Chunks), first.Lattices.Length);
        Assert.All(first.Lattices, request => Assert.True(condition: request.Gradients));
        Assert.Equal(expected: -1, actual: lattice.Selector);
        Assert.Equal(expected: (0, 1), actual: lattice.Selection.RunAt(index: 0));
        Assert.True(condition: lattice.Gradients);
        // An abandoned dispatch hands its lattice back, and the next frame takes it again.
        bake.Abandon(batch: first);
        var again = TakeBatch(bake: bake);

        Assert.Equal(expected: lattice.Points, actual: again.Lattices[0].Points);
        bake.Complete(batch: again, samples: Answer(batch: again, instances: Gauge, world: Far));
        // The answer lands as the next frame applies it under the bake's gate, and the answer that completes the slice
        // hands its completion to the bake's pool (SdfMeshPathBake.Probe), which the law waits for.
        _ = dresser.Dress(frame: frame);
        Assert.True(condition: slice.Done);
        TestLiveness.Until(reason: bake.Describe, step: () => (completions > 0));
        Assert.Equal(actual: completions, expected: 1);
        // The box's group still bakes after the slice.
        Assert.True(condition: bake.Pending);

        var described = slice.Describe();

        Assert.Contains(actualString: described, comparisonType: StringComparison.Ordinal, expectedSubstring: "y=0.1 centre=(0,0) half=1.2 512x512 bands=0.05");
        Assert.DoesNotContain(actualString: described, comparisonType: StringComparison.Ordinal, expectedSubstring: "max=1 off=0%");
        Assert.Matches(actualString: described, expectedRegexPattern: @"\|grad d\| min=0\.[0-5]\d* mean=0\.\d+ max=1(\.0\d*)? off=\d");

        var rgba = slice.Render();
        // Along X at the centre row the gauge's rate is minR/rX: a third, so the gradient panel is blue there.
        var blue = Pixel(column: (512 + 500), rgba: rgba, row: 256, width: 1024);

        Assert.True(condition: ((blue.Z > 200f) && (blue.X < 100f)), userMessage: $"gradient panel {blue}");
    }
    [Fact]
    public void ANewProgramRestartsTheSliceAndItsStaleAnswersAreDropped() {
        using var bakeRun = SliceRun(residency: "slice-restart");
        var bake = bakeRun.Bake;
        var dresser = bakeRun.Dresser;
        var completions = 0;
        var slice = new SdfFieldSlice(axis: SdfAxis.X, bands: 0.1f, centre: Vector2.Zero, completed: _ => completions++, half: 1f, offset: 0f, resolution: 32);

        _ = dresser.Dress(frame: Frame(half: new Vector3(value: 0.25f)));
        Assert.True(condition: bake.Probe(slice: slice));
        var stale = TakeBatch(bake: bake);
        // The program changes while the lattice is in flight: its answer lands on nothing, and the slice samples anew.
        var next = Frame(half: new Vector3(value: 0.3f));

        _ = dresser.Dress(frame: next);
        bake.Complete(batch: stale, samples: Answer(batch: stale, instances: Sphere, world: Far));
        Assert.Equal(actual: completions, expected: 0);
        Assert.False(condition: slice.Done);

        _ = Drive(bake: bake, done: () => (completions > 0), dresser: dresser, frame: next, instances: Sphere, slice: slice, world: Far);
        Assert.Equal(actual: completions, expected: 1);
        Assert.Contains(expectedSubstring: "off=0%", actualString: slice.Describe(), comparisonType: StringComparison.Ordinal);
    }
    // A field twice the distance overestimates it: its gradient reads two and draws red. A field that holds no surface
    // within a band of the slice has nothing near it to describe.
    [Fact]
    public void AnOverestimateDrawsRedAndAFieldWithNoSurfaceNearHasNoNearSurfaceReading() {
        var completions = 0;
        var doubled = new SdfFieldSlice(axis: SdfAxis.Z, bands: 0.1f, centre: new Vector2(x: SphereCentre.X, y: SphereCentre.Y), completed: _ => completions++, half: 1f, offset: (SphereCentre.Z + 0.4f), resolution: 32);
        using var bakeRun = SliceRun(residency: "slice-doubled");
        var bake = bakeRun.Bake;
        var dresser = bakeRun.Dresser;

        Assert.True(condition: bake.Probe(slice: doubled));
        _ = Drive(bake: bake, dresser: dresser, done: () => (completions > 0), instances: Far, slice: doubled, world: static point => (2f * Sphere(point: point)));
        Assert.Matches(expectedRegexPattern: @"\|grad d\| min=(1\.99\d|2) mean=2 max=(2\.00\d|2) off=100%", actualString: doubled.Describe());

        var red = Pixel(column: (32 + 0), rgba: doubled.Render(), row: 0, width: 64);

        Assert.True(condition: ((red.X > 200f) && (red.Z < 100f)), userMessage: $"gradient panel {red}");

        var distant = new SdfFieldSlice(axis: SdfAxis.Z, bands: 0.1f, centre: Vector2.Zero, completed: _ => completions++, half: 1f, offset: 0f, resolution: 16);

        Assert.True(condition: bake.Probe(slice: distant));
        _ = Drive(bake: bake, dresser: dresser, done: () => (completions > 1), instances: Far, slice: distant, world: static _ => 5f);
        // A field that never rises reads wholly clipped, and has nothing left to describe.
        Assert.EndsWith(expectedEndString: "clipped=100% from d=5 world=100% |grad d| none near-surface(|d|<=0.375) none", actualString: distant.Describe(), comparisonType: StringComparison.Ordinal);
    }
    // The sampler answering a clipped field: the sphere's distance up to a ceiling of 0.1288 m, then a plateau that rises at
    // a fiftieth of the distance. The near band reads the sphere's true gradient of one; the plateau is clipped, left out
    // of the statistics and painted the clipped colour, not blue; the samples under the ceiling still read one.
    [Fact]
    public void AClippedLatticeReadsOneNearTheSurfaceAndPaintsItsPlateauClipped() {
        const float Ceiling = 0.1288f;

        static float Clipped(Vector3 point) {
            var distance = Sphere(point: point);

            return ((distance <= Ceiling) ? distance : (Ceiling + (0.02f * (distance - Ceiling))));
        }

        using var bakeRun = SliceRun(residency: "slice-clipped");

        var bake = bakeRun.Bake;

        var dresser = bakeRun.Dresser;
        var frame = Frame(half: new Vector3(value: 0.25f));
        var completions = 0;
        var slice = new SdfFieldSlice(axis: SdfAxis.Z, bands: 0.2f, centre: new Vector2(x: SphereCentre.X, y: SphereCentre.Y), completed: _ => completions++, half: 2f, offset: (SphereCentre.Z + 0.4f), resolution: 128);

        _ = dresser.Dress(frame: frame);
        Assert.True(condition: bake.Probe(slice: slice));
        _ = Drive(bake: bake, done: () => (completions > 0), dresser: dresser, frame: frame, instances: Clipped, slice: slice, world: Far);

        var described = slice.Describe();

        Assert.Matches(actualString: described, expectedRegexPattern: @"d=\[-0\.19\d*,0\.1\d*\] inside=\d+(\.\d)?% clipped=(8|9)\d(\.\d)?% from d=0\.1[23]\d* world=0% \|grad d\| min=0\.\d+ mean=(0\.9\d*|1) max=(1\.00\d|1) off=\d+(\.\d)?% near-surface\(\|d\|<=0\.0938\) min=(0\.999|1) mean=1 max=(1\.001|1) off=0%$");

        var (clipped, ceiling) = slice.Clipping();

        Assert.InRange(actual: ceiling, high: (Ceiling + 0.01f), low: Ceiling);
        Assert.True(condition: clipped[0]);

        var rgba = slice.Render();
        var magenta = new Vector3(x: MathF.Round(x: (SdfFieldSlice.ClippedColour.X * 255f)), y: MathF.Round(x: (SdfFieldSlice.ClippedColour.Y * 255f)), z: MathF.Round(x: (SdfFieldSlice.ClippedColour.Z * 255f)));

        // A far corner is clipped on both panels; a point 0.05 m outside the sphere reads white on the gradient panel.
        Assert.Equal(expected: magenta, actual: Pixel(column: 0, rgba: rgba, row: 0, width: 256));
        Assert.Equal(expected: magenta, actual: Pixel(column: 128, rgba: rgba, row: 0, width: 256));
        Assert.Equal(expected: new Vector3(value: 255f), actual: Pixel(column: (128 + 80), rgba: rgba, row: 64, width: 256));
    }
    [Fact]
    public void ASliceNoShapeAnswersSaysSoAndDrawsGrey() {
        using var bakeRun = SliceRun(residency: "slice-empty");
        var bake = bakeRun.Bake;
        var dresser = bakeRun.Dresser;
        var completions = 0;
        var slice = new SdfFieldSlice(axis: SdfAxis.Z, bands: 0.1f, centre: Vector2.Zero, completed: _ => completions++, half: 1f, offset: 0f, resolution: 16);

        Assert.True(condition: bake.Probe(slice: slice));
        _ = Drive(bake: bake, dresser: dresser, done: () => (completions > 0), instances: Far, slice: slice, world: Far);

        Assert.EndsWith(expectedEndString: "16x16 bands=0.1 no shape answered", actualString: slice.Describe(), comparisonType: StringComparison.Ordinal);
        Assert.Equal(expected: new Vector3(value: 128f), actual: Pixel(column: 3, rgba: slice.Render(), row: 5, width: 32));
        Assert.Equal(expected: new Vector3(x: 0f, y: 0f, z: 0f), actual: slice.PlanePoint(u: 0f, v: 0f));
    }
    [InlineData(3, 0f, 1f, 64, 0.1f, "axis")]
    [InlineData(2, float.NaN, 1f, 64, 0.1f, "offset")]
    [InlineData(2, 0f, 0f, 64, 0.1f, "half")]
    [InlineData(2, 0f, 1f, 64, 0f, "bands")]
    [InlineData(2, 0f, 1f, 8, 0.1f, "resolution")]
    [InlineData(2, 0f, 1f, 1024, 0.1f, "resolution")]
    [Theory]
    public void ASliceOutsideItsRangesIsRefused(uint axis, float offset, float half, int resolution, float bands, string parameter) {
        var refusal = Assert.ThrowsAny<ArgumentOutOfRangeException>(testCode: () => new SdfFieldSlice(axis: ((SdfAxis)axis), bands: bands, centre: Vector2.Zero, half: half, offset: offset, resolution: resolution));

        Assert.Equal(expected: parameter, actual: refusal.ParamName);
    }
    [Fact]
    public void ACentreThatIsNotFiniteIsRefused() =>
        Assert.Equal(expected: "centre", actual: Assert.ThrowsAny<ArgumentOutOfRangeException>(testCode: () => new SdfFieldSlice(axis: SdfAxis.Y, bands: 0.1f, centre: new Vector2(x: float.NaN, y: 0f), half: 1f, offset: 0f, resolution: 16)).ParamName);
}
