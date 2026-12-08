using System.Buffers.Binary;
using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

// The sky's environment refreshes only on change: the graph producer renders the map and its coefficients when the layers its
// lighting sees move while fog, ambient or reflection reads it, and otherwise records nothing. A still sky renders
// once; a body, the stars, the twinkle, the fog's density, the clouds and every other layer only the camera sees leave the
// map as it is; a stop, a lit layer added, and the sky frame render it again; a sky with all consumers disabled renders nothing until a consumer
// reads the map; an installed kernel reload renders it again; and a refresh never overwrites an earlier slot's counts
// before the ledger reads them.
public sealed partial class SdfWorldTablesWorkLawTests {
    [Fact]
    public void AStillSkyRendersItsEnvironmentOnceAndThenRecordsNothing() {
        using var rig = new EnvironmentRig();

        for (var upload = 0; (upload < 4); upload++) {
            rig.Render();
        }

        Assert.Equal(expected: 1L, actual: rig.Engine.SkyEnvironmentRenders);
        rig.AssertStanding();
    }
    [Fact]
    public void OnlyAMoveOfTheLayersTheLightingSeesRendersTheEnvironmentAgain() {
        using var rig = new EnvironmentRig();
        var sky = rig.Frame.Sky;

        rig.Render();
        Assert.Equal(expected: 1L, actual: rig.Engine.SkyEnvironmentRenders);

        // Everything the lighting does not see: twinkling stars, a disc the lighting sees too (a body never enters the
        // map), the fog's density, a cloud layer, covering the sky and drifting.
        _ = sky.Add(blend: SdfSkyBlend.Add, label: "stars", parameters: new SdfSkyStars { Brightness = 2f, TwinklePhase = 0.25f });
        _ = sky.Add(blend: SdfSkyBlend.Add, label: "disc", parameters: new SdfSkyDisc { Intensity = 1f, Light = 0 }, visibility: SdfSkyVisibility.Both);
        var clouds = sky.Add(label: "clouds", parameters: new SdfSkyClouds { Coverage = 0.5f });

        sky.Atmosphere.FogDensity = (2f * SdfEnvironmentFixture.FogDensity);
        rig.Render();
        sky.Parameters<SdfSkyClouds>(index: clouds).DriftOffset = new Vector2(x: 3f, y: 1f);
        rig.Render();
        Assert.Equal(expected: 1L, actual: rig.Engine.SkyEnvironmentRenders);

        // A stop moves the gradient.
        ref var gradient = ref sky.First<SdfSkyGradient>();

        gradient.SetStop(color: new Vector3(x: 0.2f, y: 0.4f, z: 0.9f), elevation: 1f, index: 1);
        rig.Render();
        Assert.Equal(expected: 2L, actual: rig.Engine.SkyEnvironmentRenders);

        // A stop extending the gradient moves it; one past the stops in use does not. Each edit keeps the lit layers'
        // kinds, so it waits out the drift hold to project at once.
        rig.PassDrift();
        gradient.SetStop(color: new Vector3(x: 0.2f, y: 0.4f, z: 0.9f), elevation: 0f, index: 1);
        gradient.Count = 3u;
        gradient.SetStop(color: Vector3.One, elevation: 1f, index: 2);
        rig.Render();
        gradient.SetStop(color: Vector3.Zero, elevation: 1f, index: 3);
        rig.Render();
        Assert.Equal(expected: 3L, actual: rig.Engine.SkyEnvironmentRenders);

        // A layer the lighting sees joins the map; the sky frame turns it.
        _ = sky.Add(label: "haze", parameters: new SdfSkyNoise { ColorHigh = Vector3.One, ColorLow = Vector3.Zero, Coverage = 1f, Gain = 0.5f, Octaves = 4u, Scale = 4f }, visibility: SdfSkyVisibility.Lighting);
        rig.Render();
        Assert.Equal(expected: 4L, actual: rig.Engine.SkyEnvironmentRenders);
        rig.PassDrift();
        sky.FrameUp = new Vector3(x: 0.2f, y: 1f, z: 0f);
        rig.Render();
        rig.Render();
        Assert.Equal(expected: 5L, actual: rig.Engine.SkyEnvironmentRenders);
    }
    [Fact]
    public void DisabledEnvironmentRendersNothingUntilAConsumerReadsIt() {
        using var rig = new EnvironmentRig(indirect: (SdfIndirectSources.Direct | SdfIndirectSources.Emission));

        rig.Frame.Sky.Atmosphere.FogDensity = 0f;
        rig.Frame.Sky.Block.Ambient = 0f;
        rig.Frame.Sky.Block.Reflection = 0f;
        rig.Render();
        rig.Render();
        rig.Render();
        Assert.Equal(expected: 0L, actual: rig.Engine.SkyEnvironmentRenders);
        rig.AssertStanding();

        rig.Frame.Sky.Atmosphere.FogDensity = SdfEnvironmentFixture.FogDensity;
        rig.Render();
        rig.Render();
        Assert.Equal(expected: 1L, actual: rig.Engine.SkyEnvironmentRenders);
    }
    [Fact]
    public void TheAtmosphereOwesTheEnvironmentOnlyWhileItInScattersTheSky() {
        using var rig = new EnvironmentRig(indirect: (SdfIndirectSources.Direct | SdfIndirectSources.Emission));

        // Isolate atmosphere from the two surface-lighting consumers. A fog in-scattering its own colour reads no sky.
        rig.Frame.Sky.Block.Ambient = 0f;
        rig.Frame.Sky.Block.Reflection = 0f;
        rig.Frame.Sky.Atmosphere = new SdfAtmosphere { FogDensity = SdfEnvironmentFixture.FogDensity, FogColor = Vector3.One, FogColorAuthored = true };
        rig.Render();
        rig.Render();
        Assert.Equal(expected: 0L, actual: rig.Engine.SkyEnvironmentRenders);
        rig.AssertStanding();

        // A haze in-scatters the sky toward the bodies, so it reads the map with no fog at all.
        rig.Frame.Sky.Atmosphere = (SdfAtmosphere.None with { HazeAmount = 0.3f });
        rig.Render();
        rig.Render();
        Assert.Equal(expected: 1L, actual: rig.Engine.SkyEnvironmentRenders);

        // A medium in-scatters its own colour: with the haze gone the map is owed no more, and the one it holds stands.
        rig.Frame.Sky.Atmosphere = (SdfAtmosphere.None with { MediumExtinction = 0.4f });
        rig.Render();
        Assert.Equal(expected: 1L, actual: rig.Engine.SkyEnvironmentRenders);
        rig.AssertStanding();
    }
    [Fact]
    public void AnInstalledKernelReloadRendersTheEnvironmentAgain() {
        using var rig = new EnvironmentRig();

        rig.Render();
        Assert.Equal(expected: 0, actual: rig.Reload(kernels: SdfTestPipelines.Kernels(mask: 1)));
        rig.Render();
        Assert.Equal(expected: 1L, actual: rig.Engine.SkyEnvironmentRenders);

        Assert.Equal(expected: 1, actual: rig.Reload(kernels: SdfTestPipelines.Kernels(mask: 2)));
        rig.Render();
        rig.Render();
        Assert.Equal(expected: 2L, actual: rig.Engine.SkyEnvironmentRenders);
    }
    // The graph has three recording slots. Hold every fence until slot reuse waits for it, and model each readback
    // as the last copy into that slot. Seven successive projections must retire all earlier counts before overwriting.
    [Fact]
    public void ARefreshNeverOverwritesItsUnreadGraphCounts() {
        using var rig = new EnvironmentRig(holdFences: true);

        rig.Node.DemandKernelCounting();
        rig.Render();
        rig.Complete();
        var written = new long[3];
        var unread = new bool[3];
        var observed = new List<long>();
        var kind = GpuWork.KernelKinds.IndexOf(GpuWork.SkyEvaluations);

        rig.Gpu.WriteReadback = (name, destination) => {
            if ((name.Owner != SdfTestView.EnvironmentInstance) || (name.Part != "kernel counters")) { return; }
            if (unread[name.Index]) { observed.Add(item: written[name.Index]); }
            BinaryPrimitives.WriteInt64LittleEndian(destination: destination[(kind * sizeof(long))..], value: written[name.Index]);
            unread[name.Index] = false;
        };

        for (var projection = 1; (projection <= 7); projection++) {
            // Still frames record nothing in the environment's node, so they move none of its slots.
            rig.PassDrift();
            var slot = ((int)(rig.Node.FrameCounter % 3));

            rig.Frame.Sky.First<SdfSkyGradient>().SetStop(color: new Vector3(value: (0.1f * projection * SdfEnvironmentFixture.GradientScale)), elevation: 1f, index: 1);
            rig.Node.DemandKernelCounting();
            rig.Render();
            Assert.Equal(expected: (projection + 1L), actual: rig.Engine.SkyEnvironmentRenders);
            Assert.False(condition: unread[slot], userMessage: $"Projection {projection} overwrote unread slot {slot}.");
            written[slot] = (1000L * projection);
            unread[slot] = true;
        }
        rig.Complete();
        Assert.Equal(expected: Enumerable.Range(count: 7, start: 1).Select(selector: static index => (1000L * index)), actual: observed.Order());
        var sample = new GpuWorkSample();

        Assert.True(condition: rig.Node.TryReadCompleted(sample: sample));
        Assert.True(condition: sample.TryGetPassCount(0, GpuWork.SubmissionKinds.IndexOf(GpuWork.SkyEvaluations), out var evaluations));
        Assert.Equal(actual: evaluations, expected: 7000L);
    }
    [Fact]
    public void NewLayerIdentitiesGrowCompletedEnvironmentSlotsAndRetainEarlierSamples() {
        using var rig = new EnvironmentRig(holdFences: true);

        rig.Node.DemandKernelCounting();
        rig.Render();
        rig.Complete();
        var earlier = new GpuWorkSample();

        Assert.True(condition: rig.Node.TryReadCompleted(sample: earlier));
        var oldLabels = rig.Engine.SkyDetails.Labels.ToArray();
        var beforeBytes = rig.Node.OwnedBytes;

        for (var index = 0; (index < 40); index++) { _ = rig.Engine.SkyDetails.RowOf(label: $"retired-{index}"); }
        var lastRow = rig.Engine.SkyDetails.RowOf(label: "retired-39");
        // Three passes, the map's plain detail row and retained layers, then the screen pass's plain and image rows.
        var expectedBytes = ((int)GpuKernelCounters.SlotBytesOf(rows: (6 + rig.Engine.SkyDetails.Labels.Count)));
        var reads = new List<int>();

        rig.Gpu.WriteReadback = (name, destination) => {
            if ((name.Owner != SdfTestView.EnvironmentInstance) || (name.Part != "kernel counters")) { return; }
            reads.Add(item: destination.Length);
            Assert.Equal(expected: expectedBytes, actual: destination.Length);
            var kind = GpuWork.KernelKinds.IndexOf(GpuWork.SkyEvaluations);

            BinaryPrimitives.WriteInt64LittleEndian(destination: destination[(kind * sizeof(long))..], value: 70);
            BinaryPrimitives.WriteInt64LittleEndian(destination: destination[(((4 + ((int)lastRow)) * GpuKernelCounters.RowBytes) + (kind * sizeof(long)))..], value: 70);
        };
        // Visit every recording slot; each new pair's actual bytes enter the graph's account.
        for (var index = 1; (index <= 3); index++) {
            rig.PassDrift();
            rig.Frame.Sky.First<SdfSkyGradient>().SetStop(color: new Vector3(value: (0.2f * index * SdfEnvironmentFixture.GradientScale)), elevation: 1f, index: 1);
            rig.Node.DemandKernelCounting();
            rig.Render();
            rig.Complete();
        }
        Assert.Equal(actual: reads, expected: new[] { expectedBytes, expectedBytes, expectedBytes });
        Assert.Equal(expected: (oldLabels.Length + 3), actual: earlier.Details.Length);
        Assert.Equal(expected: oldLabels, actual: earlier.Details.ToArray().Skip(count: 1).Take(count: oldLabels.Length).Select(selector: static detail => detail.Detail));
        Assert.Equal(expected: "screen-images", actual: earlier.Details[^1].Detail);
        // The first slot already had the original details; the other two held only the three pass rows.
        var originalCounterBytes = (2UL * GpuKernelCounters.SlotBytesOf(rows: (((6 + oldLabels.Length) + 3) + 3)));
        // Each slot the reduction first records into also makes its copy of the map back to the host, the plane the
        // irradiance volume reads (SdfWorldTables.SkyReading): the first slot had one already.
        var mapCopyBytes = (ulong)(SdfSkyEnvironment.Texels * SdfSkyEnvironment.TexelBytes);

        Assert.Equal(expected: (((beforeBytes - originalCounterBytes) + (6UL * ((ulong)expectedBytes))) + (2UL * mapCopyBytes)), actual: rig.Node.OwnedBytes);
        Assert.Equal(expected: rig.Node.OwnedBytes, actual: rig.Node.InstalledAccount.SteadyBytes);
        var sample = new GpuWorkSample();

        Assert.True(condition: rig.Node.TryReadCompleted(sample: sample));
        Assert.True(condition: sample.TryGetDetailCount((((int)lastRow) + 1), GpuWork.SubmissionKinds.IndexOf(GpuWork.SkyEvaluations), out var evaluations));
        Assert.Equal(actual: evaluations, expected: 70L);
        Assert.Equal(expected: "retired-39", actual: sample.Details[(((int)lastRow) + 1)].Detail);
    }
    [Fact]
    public void TheEnvironmentKeepsOneMapAndOneSetOfCoefficients() {
        // A 64 by 64 map with two four-half-float planes and nine four-float coefficients: one pair a residency, however many
        // views read it.
        Assert.Equal(
            actual: (SdfSkyEnvironment.MapBytes, SdfSkyEnvironment.CoefficientBytes, SdfWorldTables.SkyEnvironmentBytes),
            expected: (65_536, 144, 65_680)
        );
    }
}
