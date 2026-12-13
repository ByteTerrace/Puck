using System.Buffers.Binary;
using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

// The sky's environment refreshes only on change: the graph producer renders a candidate when the layers its lighting sees
// move while fog, ambient or reflection reads it, publishes the candidate its decision finds a display code away, and
// otherwise records nothing. A still sky publishes once; a body, the stars, the twinkle, the fog's density, the clouds and
// every other layer only the camera sees leave the map as it is; a stop, a lit layer added, and the sky frame publish it
// again; a sky with all consumers disabled publishes nothing until a consumer reads the map; an installed kernel reload
// publishes it again; and a refresh never overwrites an earlier slot's counts before the ledger reads them.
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
    // The graph has three recording slots. Hold every fence until slot reuse waits for it or a candidate's decision is
    // awaited, and model each readback as the last copy into that slot. Seven successive changes, each a candidate and its
    // publication, must retire every recording's counts, once each, before its slot is written again.
    [Fact]
    public void ARefreshNeverOverwritesItsUnreadGraphCounts() {
        using var rig = new EnvironmentRig(holdFences: true);

        rig.Render();
        rig.Complete();
        // The graph's counts are diagnostics, recorded and read back only while a reading demands them.
        rig.Node.DemandKernelCounting();
        var written = new long[3];
        var unread = new bool[3];
        var recorded = new List<long>();
        var observed = new List<long>();
        var kind = GpuWork.KernelKinds.IndexOf(GpuWork.SkyEvaluations);

        rig.Readbacks = (name, destination) => {
            if ((name.Owner != SdfTestView.EnvironmentInstance) || (name.Part != "kernel counters")) { return; }
            if (unread[name.Index]) { observed.Add(item: written[name.Index]); }
            // The candidate's row and the publication's: a frame records one or both.
            BinaryPrimitives.WriteInt64LittleEndian(destination: destination[(kind * sizeof(long))..], value: written[name.Index]);
            BinaryPrimitives.WriteInt64LittleEndian(destination: destination[((PublishRow * GpuKernelCounters.RowBytes) + (kind * sizeof(long)))..], value: written[name.Index]);
            unread[name.Index] = false;
        };

        for (var change = 1; (change <= 7); change++) {
            // Still frames record nothing in the environment's node, so they move none of its slots.
            rig.PassDrift();
            rig.Frame.Sky.First<SdfSkyGradient>().SetStop(color: new Vector3(value: (0.1f * change * SdfEnvironmentFixture.GradientScale)), elevation: 1f, index: 1);
            var stood = false;

            for (var frame = 0; ((frame == 0) || rig.Engine.SkyEnvironmentAwaiting); frame++) {
                Assert.True(condition: (frame < 12), userMessage: $"Change {change} never published.");
                // A node standing while a decision is awaited records nothing to make it reuse a slot, so the copy it awaits
                // lands only when its fence is let go.
                if (stood) { rig.Complete(); }
                var slot = ((int)(rig.Node.FrameCounter % 3));
                var before = rig.Node.FrameCounter;

                rig.Produce();
                stood = (rig.Node.FrameCounter == before);
                if (stood) { continue; }
                Assert.False(condition: unread[slot], userMessage: $"Change {change} overwrote unread slot {slot}.");
                written[slot] = ((1000L * change) + frame);
                unread[slot] = true;
                recorded.Add(item: written[slot]);
            }
            Assert.Equal(expected: (change + 1L), actual: rig.Engine.SkyEnvironmentRenders);
        }
        rig.Complete();
        Assert.Equal(expected: recorded.Order(), actual: observed.Order());
        var sample = new GpuWorkSample();

        // The last recording is a change's publication, its candidate standing.
        Assert.True(condition: rig.Node.TryReadCompleted(sample: sample));
        Assert.True(condition: sample.TryGetPassCount(PublishRow, GpuWork.SubmissionKinds.IndexOf(GpuWork.SkyEvaluations), out var evaluations));
        Assert.Equal(actual: evaluations, expected: recorded[^1]);
    }
    // The publication's pass row: after the candidate's and the reduction's (SdfSkyEnvironmentGraph.Fragment).
    private const int PublishRow = 2;
    [Fact]
    public void NewLayerIdentitiesGrowCompletedEnvironmentSlotsAndRetainEarlierSamples() {
        using var rig = new EnvironmentRig(holdFences: true);

        rig.Render();
        rig.Complete();
        var earlier = new GpuWorkSample();

        Assert.True(condition: rig.Node.TryReadCompleted(sample: earlier));
        var oldLabels = rig.Engine.SkyDetails.Labels.ToArray();
        var beforeBytes = rig.Node.OwnedBytes;

        for (var index = 0; (index < 40); index++) { _ = rig.Engine.SkyDetails.RowOf(label: $"retired-{index}"); }
        var lastRow = rig.Engine.SkyDetails.RowOf(label: "retired-39");
        // Four passes, the candidate's plain detail row and retained layers, then the screen pass's plain and image rows.
        var expectedBytes = ((int)GpuKernelCounters.SlotBytesOf(rows: (7 + rig.Engine.SkyDetails.Labels.Count)));
        var reads = new List<int>();

        // The graph's counts are diagnostics, recorded and read back only while a reading demands them.
        rig.Node.DemandKernelCounting();
        rig.Readbacks = (name, destination) => {
            if ((name.Owner != SdfTestView.EnvironmentInstance) || (name.Part != "kernel counters")) { return; }
            reads.Add(item: destination.Length);
            Assert.Equal(expected: expectedBytes, actual: destination.Length);
            var kind = GpuWork.KernelKinds.IndexOf(GpuWork.SkyEvaluations);

            BinaryPrimitives.WriteInt64LittleEndian(destination: destination[(kind * sizeof(long))..], value: 70);
            BinaryPrimitives.WriteInt64LittleEndian(destination: destination[(((5 + ((int)lastRow)) * GpuKernelCounters.RowBytes) + (kind * sizeof(long)))..], value: 70);
        };
        // Visit every recording slot, each change a candidate and its publication; each new pair's actual bytes enter the
        // graph's account.
        for (var index = 1; (index <= 3); index++) {
            rig.PassDrift();
            rig.Frame.Sky.First<SdfSkyGradient>().SetStop(color: new Vector3(value: (0.2f * index * SdfEnvironmentFixture.GradientScale)), elevation: 1f, index: 1);
            rig.Render();
            rig.Complete();
        }
        // A last change below a display code renders a candidate and publishes nothing, so the latest completed sample is
        // the candidate's, whose layer rows the reading below asks for.
        rig.PassDrift();
        rig.Frame.Sky.First<SdfSkyGradient>().SetStop(color: new Vector3(value: (0.60001f * SdfEnvironmentFixture.GradientScale)), elevation: 1f, index: 1);
        rig.Render();
        rig.Complete();
        Assert.NotEmpty(collection: reads);
        Assert.Equal(expected: (oldLabels.Length + 3), actual: earlier.Details.Length);
        Assert.Equal(expected: oldLabels, actual: earlier.Details.ToArray().Skip(count: 1).Take(count: oldLabels.Length).Select(selector: static detail => detail.Detail));
        Assert.Equal(expected: "screen-images", actual: earlier.Details[^1].Detail);
        Assert.True(condition: (rig.Node.OwnedBytes > beforeBytes));
        Assert.Equal(expected: rig.Node.OwnedBytes, actual: rig.Node.InstalledAccount.SteadyBytes);
        var sample = new GpuWorkSample();

        Assert.True(condition: rig.Node.TryReadCompleted(sample: sample));
        Assert.True(condition: sample.TryGetDetailCount((((int)lastRow) + 1), GpuWork.SubmissionKinds.IndexOf(GpuWork.SkyEvaluations), out var evaluations));
        Assert.Equal(actual: evaluations, expected: 70L);
        Assert.Equal(expected: "retired-39", actual: sample.Details[(((int)lastRow) + 1)].Detail);
    }
    [Fact]
    public void TheEnvironmentKeepsOnePublishedPairAndOneCandidatePair() {
        // A 64 by 64 map with two four-half-float planes and nine four-float coefficients: the published pair the views read
        // and the candidate pair beside it, one of each a residency, however many views read them.
        Assert.Equal(
            actual: (SdfSkyEnvironment.MapBytes, SdfSkyEnvironment.CoefficientBytes, SdfWorldTables.SkyEnvironmentBytes),
            expected: (65_536, 144, 131_360)
        );
    }
}
