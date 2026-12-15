using System.Numerics;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfProbeDepthLawTests : SdfMeshIrradianceTestBase {
    [Fact]
    public void ASparselySampledSphereKeepsItsVisibleSurfaceLit() {
        var centre = new Vector3(x: 0f, y: 0f, z: 2f);
        using var scene = SdfMeshIrradianceScene.Build([Draw(mesh: Sphere(centre: centre, radius: 0.5f))], account: Account);
        var depth = new uint[SdfMeshIrradianceProbe.DepthWords];

        foreach (var origin in new Vector3[] { new(x: 2f, y: -0.2f, z: 1f), new(x: 2f, y: 1.8f, z: 1f), new(x: -0.165f, y: 1.8f, z: 1f) }) {
            _ = SdfMeshProbeDepth.Trace(origin: origin, reach: 5.25f, scene: scene, sheets: false, surfaces: depth);
            for (var latitude = -80; (latitude <= 80); latitude += 5) {
                for (var longitude = 0; (longitude < 360); longitude += 5) {
                    var lat = ((latitude * MathF.PI) / 180f);
                    var lon = ((longitude * MathF.PI) / 180f);
                    var normal = new Vector3(x: (MathF.Cos(x: lat) * MathF.Cos(x: lon)), y: MathF.Sin(x: lat), z: (MathF.Cos(x: lat) * MathF.Sin(x: lon)));
                    var point = (centre + (0.5f * normal));

                    if (Vector3.Dot(vector1: normal, vector2: Vector3.Normalize(value: (origin - point))) <= 0.05f) { continue; }
                    var toward = ((point + (SdfMeshIrradianceProbe.NormalBias * normal)) - origin);

                    if (!scene.Unblocked(origin, Vector3.Normalize(value: toward), (toward.Length() - 0.001f))) { continue; }
                    var visibility = SdfMeshProbeDepth.Visibility(finest: true, surfaces: depth, toward: toward);

                    Assert.True(condition: (visibility > 0.95f), userMessage: $"sparse sphere origin={origin} receiver={point}: {visibility}");
                }
            }
        }
    }
    [Fact]
    public void AProbeInsideAThinSlabTakesTheNearestExit() {
        var frame = Frame() with {
            ConvergesLighting = true,
            IndirectBounces = 0,
            Lights = new SdfLights(),
            MeshDraws = [Draw(mesh: Box(new Vector3(x: -50f, y: 0.95f, z: -50f), new Vector3(x: 50f, y: 1.05f, z: 50f)))],
        };

        var (parameters, words) = Trace(Volume(), frame, SdfIndirectTier.Medium);
        var probe = Probe(parameters: parameters, words: words, x: 0, y: 0, z: 0);
        var offset = new Vector3(x: Half(probe[SdfMeshIrradianceProbe.OffsetWord], false),
            y: Half(probe[SdfMeshIrradianceProbe.OffsetWord], true), z: Half(probe[(SdfMeshIrradianceProbe.OffsetWord + 1)], false));

        Assert.InRange(offset.Length(), 0.15f, 0.2f);
    }
    [Fact]
    public void AHomogeneousCeilingDoesNotStampTheProbeLatticeIntoItsLight() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One, Emissive: 1f));

        builder.Sphere(0.1f, material);
        var gains = new SdfIndirectGains(Emission: 1f, Feedback: 0f, Lights: 0f, Screens: 0f, Sky: 0f);
        var frame = Frame() with {
            Program = builder.Build(),
            IndirectGains = gains,
            IndirectSources = gains.Sources,
            ConvergesLighting = true,
            IndirectBounces = 0,
            Lights = new SdfLights(),
            MeshDraws = [Draw(mesh: Box(new Vector3(x: -10000f, y: 4f, z: -10000f), new Vector3(x: 10000f, y: 4.3f, z: 10000f)))],
        };

        var (parameters, words) = Trace(Volume(), frame, SdfIndirectTier.Medium);
        var low = float.PositiveInfinity;
        var high = 0f;

        for (var x = -4; (x <= 4); x++) {
            var value = Luminance(Probe(parameters: parameters, words: words, x: x, y: 0, z: 0), 0);

            low = MathF.Min(x: low, y: value);
            high = MathF.Max(x: high, y: value);
        }
        Assert.True(condition: ((high - low) < 0.001f), userMessage: $"homogeneous horizontal light spans {low}..{high}");
    }
    [Fact]
    public void AVisibleCurvedSurfaceIsNotShadowedByItsNeighboursTangentPlanes() {
        var centre = new Vector3(x: 0f, y: 0f, z: 2f);
        using var scene = SdfMeshIrradianceScene.Build([Draw(mesh: Sphere(centre: centre, radius: 0.75f))], account: Account);
        var depth = new uint[SdfMeshIrradianceProbe.DepthWords];

        _ = SdfMeshProbeDepth.Trace(scene, Vector3.Zero, 5.25f, depth, false);
        for (var x = -0.55f; (x <= 0.55f); x += 0.05f) {
            for (var y = -0.55f; (y <= 0.55f); y += 0.05f) {
                if (((x * x) + (y * y)) >= 0.42f) { continue; }
                var point = new Vector3(x: x, y: y, z: (2f - MathF.Sqrt(x: (((0.75f * 0.75f) - (x * x)) - (y * y)))));
                var normal = Vector3.Normalize(value: (point - centre));
                var pushed = (point + (SdfMeshIrradianceProbe.NormalBias * normal));

                Assert.True(condition: scene.Unblocked(Vector3.Zero, Vector3.Normalize(value: pushed), (pushed.Length() - 0.001f)));
                var visibility = SdfMeshProbeDepth.Visibility(finest: true, surfaces: depth, toward: pushed);

                Assert.True(condition: (visibility > 0.95f), userMessage: $"curved receiver ({x}, {y}) visibility={visibility}");
            }
        }
    }
    [Fact]
    public void AFlatSurfaceStaysVisibleAtGrazingAnglesBesideTheDepthReach() {
        using var scene = SdfMeshIrradianceScene.Build(draws: [Draw(mesh: Box(low: new Vector3(x: -20f, y: -1.2f, z: -20f), high: new Vector3(x: 20f, y: -1f, z: 20f)))], account: Account);
        var depth = new uint[SdfMeshIrradianceProbe.DepthWords];

        _ = SdfMeshProbeDepth.Trace(scene: scene, origin: Vector3.Zero, reach: 5.25f, sheets: false, surfaces: depth);
        for (var radius = 1f; (radius <= 5f); radius += 0.1f) {
            for (var angle = 0; (angle < 360); angle++) {
                var radians = ((angle * MathF.PI) / 180f);
                var toward = new Vector3(x: (radius * MathF.Cos(x: radians)), y: -0.95f, z: (radius * MathF.Sin(x: radians)));
                var visibility = SdfMeshProbeDepth.Visibility(finest: true, surfaces: depth, toward: toward);

                Assert.True(condition: (visibility > 0.999f), userMessage: $"flat receiver radius={radius} angle={angle} visibility={visibility}");
            }
        }
    }
    [Fact]
    public void AReceiverBehindAnOccluderBesideAnOpenEdgeStaysDark() {
        using var scene = SdfMeshIrradianceScene.Build([Draw(mesh: Box(new Vector3(x: 1f, y: -10f, z: -10f), new Vector3(x: 1.1f, y: 0.11f, z: 10f)))], account: Account);
        var depth = new uint[SdfMeshIrradianceProbe.DepthWords];

        Assert.InRange(SdfMeshProbeDepth.Trace(scene, Vector3.Zero, 2.65f, depth, false), 1, 256);
        var toward = new Vector3(x: 2f, y: 0.19f, z: 0f);

        Assert.False(condition: scene.Unblocked(Vector3.Zero, Vector3.Normalize(value: toward), toward.Length()));
        var visibility = SdfMeshProbeDepth.Visibility(finest: true, surfaces: depth, toward: toward);

        Assert.True(condition: (visibility < 0.05f), userMessage: $"silhouette visibility={visibility}");
    }
    /// <summary>THE LAW: a probe's surface map tells a sheet from a solid's near side. A probe stands over a 0.3 m slab
    /// that ends a metre to its west, beside a hill 50 m in radius whose near side bulges 10 m to its east: every texel
    /// whose ray meets the slab (its top or its edge) is marked a sheet, and no texel whose ray meets the hill is.</summary>
    [Fact]
    public void ASurfaceMapMarksASlabASheetAndAHillsNearSideASolid() {
        using var scene = SdfMeshIrradianceScene.Build([
            Draw(mesh: Box(low: new Vector3(x: -20f, y: -1.3f, z: -20f), high: new Vector3(x: -1f, y: -1f, z: 20f))),
            Draw(mesh: Sphere(centre: new Vector3(x: 60f, y: 0f, z: 0f), radius: 50f)),
        ], account: Account);
        var surfaces = new uint[SdfMeshIrradianceProbe.DepthWords];
        var directions = SdfMeshProbeDepth.RayDirections;
        var slab = 0;
        var hill = 0;

        _ = SdfMeshProbeDepth.Trace(origin: Vector3.Zero, reach: 30f, scene: scene, sheets: true, surfaces: surfaces);
        for (var texel = 0; (texel < directions.Length); texel++) {
            if (!scene.Intersect(direction: directions[texel], distance: out var distance, material: out _, maximum: 30f, normal: out _, origin: Vector3.Zero)) { continue; }

            var sheet = (((surfaces[(directions.Length + (texel >> 1))] >> (16 * (texel & 1))) & 1u) != 0u);
            var hit = (directions[texel] * distance);

            if (hit.X < 0f) {
                slab++;
                Assert.True(condition: sheet, userMessage: $"texel {texel} meets the slab at {hit} unmarked");
            } else {
                hill++;
                Assert.False(condition: sheet, userMessage: $"texel {texel} meets the hill at {hit} marked a sheet");
            }
        }
        Assert.True(condition: ((slab > 0) && (hill > 0)), userMessage: $"slab texels={slab} hill texels={hill}");
    }
    [Fact]
    public void ASealedEnclosureWithALightBeyondItsWallStaysDark() {
        var frame = Frame() with { ConvergesLighting = true, IndirectBounces = 0 };
        // No lattice centre fits in this sealed 18-cm enclosure; the light is above its roof.
        frame = frame with {
            MeshDraws = [.. frame.MeshDraws,
            Draw(mesh: Box(new Vector3(x: -10f, y: 0f, z: -10f), new Vector3(x: -0.09f, y: 4f, z: 10f))),
            Draw(mesh: Box(new Vector3(x: 0.09f, y: 0f, z: -10f), new Vector3(x: 10f, y: 4f, z: 10f))),
            Draw(mesh: Box(new Vector3(x: -0.09f, y: 0f, z: -10f), new Vector3(x: 0.09f, y: 4f, z: -0.09f))),
            Draw(mesh: Box(new Vector3(x: -0.09f, y: 0f, z: 0.09f), new Vector3(x: 0.09f, y: 4f, z: 10f))),
        ],
        };
        var volume = Volume();

        _ = Trace(volume, frame);
        Assert.Equal(0f, volume.LightVisibility(new Vector3(x: 0f, y: 2f, z: 0f), Vector3.UnitY, 0));
    }

    [Fact]
    public void AProbeTracesOneHitBufferOfOneRayPerTexel() {
        var volume = Volume();

        var (parameters, _) = Trace(volume, Frame() with { ConvergesLighting = true, IndirectBounces = 0, MeshDraws = [] }, SdfIndirectTier.Medium);
        var description = volume.Describe();
        var count = long.Parse(description.Split("traced-rays=")[1].Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);

        var probes = 0L;

        for (var level = 0; (level < SdfMeshIrradianceProbe.Levels); level++) { probes += parameters.Window(level: level).Count; }
        Assert.Equal(expected: (probes * SdfMeshProbeDepth.HitCount), actual: count);
    }
    [Fact]
    public void AProbesPublishedSkyIsItsOwnMeasuredVisibility() {
        var volume = Volume();

        var (parameters, words) = Trace(volume, Frame() with { ConvergesLighting = true, IndirectBounces = 0 });
        var reports = new SdfMeshProbeReport[SdfMeshIrradiance.GatherSlots];
        var cells = new (int X, int Y, int Z)[SdfMeshIrradiance.GatherSlots];
        var weights = new float[SdfMeshIrradiance.GatherSlots];

        Assert.True(condition: volume.TryGather(new Vector3(x: -9.5f, y: 1.5f, z: 0.5f), Vector3.UnitY, cells, weights, reports, out _));
        var own = Assert.Single(collection: reports[..8], predicate: r => (r.Cell == (-10, 1, 0)));
        var probe = Probe(parameters: parameters, words: words, x: -10, y: 1, z: 0);
        var published = 0f;

        for (var axis = 0; (axis < 3); axis++) {
            published += ((Half(probe[(1 + axis)], false) + Half(probe[(1 + axis)], true)) / 6f);
        }
        Assert.True(condition: (MathF.Abs(x: (published - own.Sky)) < 0.001f), userMessage: $"own sky={own.Sky}; published sky={published}");
    }
    [Fact]
    public void AFiniteBlockerShadowsItsOwnDirectionsAndAWallStopsTheFarProbe() {
        var floor = Draw(mesh: Box(low: new Vector3(x: -10f, y: -0.3f, z: -10f), high: new Vector3(x: 10f, y: 0f, z: 10f)));
        // Between the old 26 directions: the receiver ray hits the finite block while +X and +X+Y miss it.
        var frame = Frame() with {
            ConvergesLighting = true,
            IndirectBounces = 0,
            MeshDraws = [floor, Draw(mesh: Box(low: new Vector3(x: 0.85f, y: 0.56f, z: 0.3f), high: new Vector3(x: 1f, y: 0.8f, z: 0.7f)))],
        };
        var volume = Volume();

        _ = Trace(frame: frame, volume: volume);
        var cells = new (int X, int Y, int Z)[SdfMeshIrradiance.GatherSlots];
        var weights = new float[SdfMeshIrradiance.GatherSlots];
        var reports = new SdfMeshProbeReport[SdfMeshIrradiance.GatherSlots];

        Assert.True(condition: volume.TryGather(new Vector3(x: 1.4f, y: 0.8f, z: 0.5f), -Vector3.UnitX, cells, weights, reports, out _));
        var blocked = Assert.Single(collection: reports[..8], predicate: r => (r.Cell == (0, 0, 0)));

        Assert.True(condition: (blocked.Visibility < 0.05f), userMessage: $"finite shadow visibility={blocked.Visibility}");
        Assert.True(condition: volume.TryGather(new Vector3(x: 1.4f, y: 1.3f, z: 0.5f), -Vector3.UnitX, cells, weights, reports, out _));
        var clear = Assert.Single(collection: reports[..8], predicate: r => (r.Cell == (0, 0, 0)));

        // A finest probe's visibility eases over a texel past the block's silhouette (SdfMeshProbeCoverage), so a receiver
        // just beyond it is partly visible, never closed.
        Assert.True(condition: (clear.Visibility > 0.5f), userMessage: $"beyond the block's extent visibility={clear.Visibility}");

        var wall = frame with { MeshDraws = [floor, Draw(mesh: Box(low: new Vector3(x: 0.85f, y: 0f, z: -10f), high: new Vector3(x: 1f, y: 5f, z: 10f)))] };

        volume = Volume();
        _ = Trace(frame: wall, volume: volume);
        Assert.True(condition: volume.TryGather(new Vector3(x: 1.4f, y: 1.3f, z: 0.5f), -Vector3.UnitX, cells, weights, reports, out _));
        var hidden = Assert.Single(collection: reports[..8], predicate: r => (r.Cell == (0, 0, 0)));

        Assert.True(condition: (hidden.Visibility < 0.001f), userMessage: $"through-wall visibility={hidden.Visibility} {string.Join(separator: " | ", values: volume.DescribeProbes(new Vector3(x: 1.4f, y: 1.3f, z: 0.5f), -Vector3.UnitX))}");
    }
    [Fact]
    public void ASphereBelowAHangingSignReadsContinuouslyAcrossItsProbeColumn() {
        var frame = Frame() with {
            ConvergesLighting = true,
            IndirectBounces = 0,
            MeshDraws = [
                Draw(mesh: Box(new Vector3(x: -10f, y: -0.3f, z: -10f), new Vector3(x: 10f, y: 0f, z: 10f))),
                Draw(mesh: Sphere(centre: new Vector3(x: 1f, y: 1.1f, z: 2f), radius: 0.75f)),
                Draw(mesh: Box(new Vector3(x: 0.8f, y: 2.8f, z: 0.5f), new Vector3(x: 1.2f, y: 3.2f, z: 3.5f))),
            ],
        };
        var volume = Volume();

        _ = Trace(frame: frame, tier: SdfIndirectTier.Medium, volume: volume);
        var cells = new (int X, int Y, int Z)[SdfMeshIrradiance.GatherSlots];
        var weights = new float[SdfMeshIrradiance.GatherSlots];
        // Both halves, across x = 1 (the sign contains this column's upper probes).
        foreach (var height in new[] { -0.4f, 0f, 0.4f, 0.65f }) {
            Dictionary<(int, int, int), float>? previous = null;

            foreach (var x in new[] { -0.002f, 0f, 0.002f }) {
                var normal = Vector3.Normalize(value: new Vector3(x: x, y: height, z: -MathF.Sqrt(x: (((0.75f * 0.75f) - (height * height)) - (x * x)))));
                var point = (new Vector3(x: 1f, y: 1.1f, z: 2f) + (0.75f * normal));

                Assert.True(condition: volume.TryGather(cells: cells, normal: normal, point: point, weights: weights));
                var total = weights.Sum();

                Assert.True(condition: (total > 0.001f), userMessage: $"sphere height={height} total={total}");
                var current = Enumerable.Range(count: SdfMeshIrradiance.GatherSlots, start: 0).GroupBy(keySelector: i => cells[i]).ToDictionary(g => g.Key, g => (g.Sum(selector: i => weights[i]) / total));

                if (previous is not null) {
                    foreach (var cell in current.Keys.Union(second: previous.Keys)) {
                        Assert.True(condition: (MathF.Abs(x: (current.GetValueOrDefault(key: cell) - previous.GetValueOrDefault(key: cell))) < 0.03f),
                            userMessage: $"sphere height={height} x={x} cell={cell}: {previous.GetValueOrDefault(key: cell)} -> {current.GetValueOrDefault(key: cell)}");
                    }
                }
                previous = current;
            }
        }
    }
}
