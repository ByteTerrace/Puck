using System.Numerics;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfProbeSamplingLawTests : SdfMeshIrradianceTestBase {
    [Fact]
    public void AProbeReadMarksThePendingPublicationUnsettled() {
        var volume = Volume();
        var frame = Frame() with { ConvergesLighting = true, IndirectBounces = 0 };

        _ = Converge(frame: frame, tier: SdfIndirectTier.Medium, volume: volume, write: static _ => { });
        Assert.Contains("unsettled; published-window=", volume.DescribeProbes(Vector3.One, Vector3.UnitY)[0]);
        _ = volume.Stage(bakePending: false, frame: frame, tier: SdfIndirectTier.Medium, write: _ => { });
        Assert.DoesNotContain("unsettled", volume.DescribeProbes(Vector3.One, Vector3.UnitY)[0]);
    }
    [Fact]
    public void RemovingTheLastStaticDrawReplacesItsSceneAndProbeMeasurements() {
        var volume = Volume();
        var frame = Frame() with { ConvergesLighting = true, IndirectBounces = 0 };
        uint[] before = [];
        uint[] after = [];

        _ = Converge(frame: frame, tier: SdfIndirectTier.Medium, volume: volume, write: words => before = words.ToArray());
        using var original = Assert.IsType<SdfMeshIrradianceScene>(@object: volume.DiagnosticScene(frame: frame));
        Assert.True(condition: (original.TriangleCount > 0));
        // Dynamic and glass surfaces receive light but contribute no opaque static occluder.
        var empty = frame with { MeshDraws = [frame.MeshDraws[0] with { IsDynamic = true }, frame.MeshDraws[1] with { Glass = true }] };

        _ = Converge(frame: empty, tier: SdfIndirectTier.Medium, volume: volume, write: words => after = words.ToArray());
        using var scene = Assert.IsType<SdfMeshIrradianceScene>(@object: volume.DiagnosticScene(frame: empty));

        Assert.Equal(expected: 0, actual: scene.TriangleCount);
        Assert.True(condition: scene.Unblocked(origin: new Vector3(x: 0, y: 2, z: 0), direction: Vector3.UnitY, maximum: 20));
        Assert.False(condition: scene.Intersect(new Vector3(x: 0, y: 2, z: 0), Vector3.UnitY, 20, out _, out _, out _));
        Assert.False(condition: scene.TryNearestSurface(new Vector3(x: 0, y: 4, z: 0), 20, out _, out _, out _));
        Assert.NotEmpty(collection: after);
        Assert.False(condition: before.AsSpan().SequenceEqual(other: after));
        _ = volume.Stage(frame: empty, tier: SdfIndirectTier.Medium, bakePending: false, write: _ => throw new InvalidOperationException(message: "A steady empty scene rewrote its probes."));
        Assert.False(condition: volume.Settling);
    }
    /// <summary>THE LAW: the gather is continuous across a lattice plane. A probe enters the eight-corner set at a cell
    /// boundary with no trilinear weight, so the gather it joins reads as the gather it left. A finite plinth gives
    /// nearby probes different directional depths; an untraced receiver beside it still reads continuous weights a
    /// hair either side of the column's lattice plane.</summary>
    [Fact]
    public void AReceiverCrossingACellBoundaryReadsAContinuousGather() {
        // A floor, and a plinth 0.75 m high between x 0.1 and 0.3, clear of the probe at (0.5, 0.5, 0.5) by twice the
        // clearance so that probe stands at its centre: the probe at (-0.5, 1.5, 0.5) looking down toward it meets
        // the plinth's top, so neither sees the other, and the receiver at y 1 lies on the upper probe's side of that top.
        var frame = Frame() with {
            IndirectBounces = 0,
            MeshDraws = [
                Draw(mesh: Box(low: new Vector3(x: -10f, y: -0.3f, z: -10f), high: new Vector3(x: 10f, y: 0f, z: 10f))),
                Draw(mesh: Box(low: new Vector3(x: 0.1f, y: 0f, z: -5f), high: new Vector3(x: 0.3f, y: 0.75f, z: 5f))),
            ],
        };
        var volume = Volume();

        _ = Trace(frame: frame, volume: volume);

        // The receiver faces west, so the lookup reads it pushed 5 cm west: these straddle the plane at x 0.5.
        var west = Gather(volume: volume, point: new Vector3(x: 0.549f, y: 1f, z: 0.5f));
        var east = Gather(volume: volume, point: new Vector3(x: 0.551f, y: 1f, z: 0.5f));

        // The probe below the column answers on both sides, while the upper west probe leaves the set with zero
        // trilinear share: west of the plane the gather reads as it does east of it. The weights are the answer's shares,
        // summing to one, so a cell's share moves by at most about a percent across the plane.
        Assert.True(condition: (west[(0, 0, 0)] > 0f));
        Assert.True(condition: (west[(-1, 1, 0)] > 0f));
        Assert.False(condition: east.ContainsKey(key: (-1, 1, 0)));
        foreach (var cell in west.Keys.Union(second: east.Keys)) {
            Assert.InRange(actual: MathF.Abs(x: (west.GetValueOrDefault(key: cell) - east.GetValueOrDefault(key: cell))), high: 0.0125f, low: 0f);
        }
    }
    /// <summary>THE LAW: a probe stands in the open. A lattice centre on a wall's face (where the face under the origin is
    /// never a ray's first hit, so the rays into the wall meet its far face from inside) moves off the face into the room
    /// by at least <see cref="SdfMeshIrradianceProbe.Clearance"/>, carries that offset in its record, and answers for the
    /// wall's receivers, where an invalid probe would leave them the next column alone; a centre inside a pillar moves
    /// out of it; a centre buried farther than its cell reaches stays at its centre, invalid, with no offset. A probe
    /// beyond the wall's end whose ray runs along the face's plane traces through along it, since the coplanar ray meets
    /// none of that face's triangles, and its depth read stays open.</summary>
    [Fact]
    public void AProbeOnAWallFaceOrInsideGeometryMovesIntoTheOpenAndABuriedOneStaysInvalid() {
        // A wall whose +X face lies on x = 0.5, the plane of cell 0's centres, from z = 0 to z = 6: the probe at
        // (0.5, 0.5, 0.5) stands on the face, and the probe at (0.5, 0.5, -0.5) beyond its south end.
        var frame = Frame() with {
            IndirectBounces = 0,
            MeshDraws = [
                Draw(mesh: Box(low: new Vector3(x: -10f, y: -0.3f, z: -10f), high: new Vector3(x: 10f, y: 0f, z: 10f))),
                Draw(mesh: Box(low: new Vector3(x: 0.2f, y: 0f, z: 0f), high: new Vector3(x: 0.5f, y: 3f, z: 6f))),
            ],
        };
        var volume = Volume();

        var (parameters, words) = Trace(volume: volume, frame: frame);
        var onFace = Probe(parameters: in parameters, words: words, x: 0, y: 0, z: 0);
        var beyondEnd = Probe(parameters: in parameters, words: words, x: 0, y: 0, z: -1);
        var offset = Offset(probe: onFace);

        Assert.Equal(expected: 0u, actual: onFace[0] & SdfMeshIrradianceProbe.InvalidFlag);
        // Into the room, never into the wall, and within the cell; the open preference may also lift it off the floor.
        Assert.InRange(actual: offset.X, high: 0.5f, low: SdfMeshIrradianceProbe.Clearance);
        Assert.InRange(actual: offset.Y, high: 0.5f, low: 0f);
        Assert.InRange(actual: MathF.Abs(x: offset.Z), high: 0.5f, low: 0f);
        Assert.InRange(actual: Inside(probe: onFace), high: 0.25f, low: 0f);
        Assert.True(condition: (SdfMeshProbeDepth.Visibility(finest: true, surfaces: beyondEnd[SdfMeshIrradianceProbe.DepthWord..], toward: (Vector3.UnitZ * 0.5f)) > 0.95f));

        // The wall's own face reads the moved probe, and the report names where it stands.
        var reports = new SdfMeshProbeReport[SdfMeshIrradiance.GatherSlots];

        Assert.True(condition: volume.TryGather(cells: new (int X, int Y, int Z)[SdfMeshIrradiance.GatherSlots], normal: Vector3.UnitX, point: new Vector3(x: 0.5f, y: 0.5f, z: 0.5f), reports: reports, selection: out _, weights: new float[SdfMeshIrradiance.GatherSlots]));
        var moved = Assert.Single(collection: reports[..8], predicate: static report => (report.Cell == (0, 0, 0)));

        Assert.True(condition: moved.Present);
        Assert.False(condition: moved.Invalid);
        Assert.Equal(expected: (new Vector3(x: 0.5f, y: 0.5f, z: 0.5f) + offset), actual: moved.Position);
        Assert.True(condition: (moved.Weight > 0f));
        Assert.Contains(expectedSubstring: "moved", actualString: moved.Describe());

        // A pillar 0.4 m square about the centre of cell (0, 0, 0): the probe moves out of it, clear of its faces.
        var pillar = frame with {
            MeshDraws = [frame.MeshDraws[0], Draw(mesh: Box(low: new Vector3(x: 0.3f, y: 0f, z: 0.3f), high: new Vector3(x: 0.7f, y: 3f, z: 0.7f)))],
        };

        (parameters, words) = Trace(volume: Volume(), frame: pillar);
        var inPillar = Probe(parameters: in parameters, words: words, x: 0, y: 0, z: 0);
        var outward = Offset(probe: inPillar);

        Assert.Equal(expected: 0u, actual: inPillar[0] & SdfMeshIrradianceProbe.InvalidFlag);
        Assert.True(condition: ((MathF.Abs(x: outward.X) >= (0.2f + SdfMeshIrradianceProbe.Clearance)) || (MathF.Abs(x: outward.Z) >= (0.2f + SdfMeshIrradianceProbe.Clearance))));
        Assert.InRange(actual: MathF.Max(x: MathF.Abs(x: outward.X), y: MathF.Max(x: MathF.Abs(x: outward.Y), y: MathF.Abs(x: outward.Z))), high: 0.5f, low: 0f);

        // A block 3 m thick over the whole floor: no point of cell (0, 0, 0) stands clear, so its probe stays put, invalid.
        var buried = frame with {
            MeshDraws = [frame.MeshDraws[0], Draw(mesh: Box(low: new Vector3(x: -10f, y: 0f, z: -10f), high: new Vector3(x: 10f, y: 3f, z: 10f)))],
        };

        (parameters, words) = Trace(volume: Volume(), frame: buried);
        var slot = SdfMeshIrradiance.SlotOf(dims: parameters.Finest.Dims, x: 0, y: 0, z: 0);
        var deep = words.AsSpan(length: SdfMeshIrradianceProbe.ProbeWords, start: (slot * SdfMeshIrradianceProbe.ProbeWords));

        Assert.Equal(expected: SdfMeshIrradianceProbe.InvalidFlag, actual: deep[0] & SdfMeshIrradianceProbe.InvalidFlag);
        Assert.Equal(expected: Vector3.Zero, actual: Offset(probe: deep));
        Assert.True(condition: (Inside(probe: deep) > 0.25f));
    }

    /// <summary>THE LAW: a trace's own hits answer what placement asks of an origin. Inside a solid, near its back face
    /// and in open air, the nearest hit stands within a texel's angular spacing of the exact nearest surface the
    /// hierarchy finds, so it judges the clearance as the hierarchy would; and the origin's ray toward a trial reads it
    /// open exactly where a trace from the trial finds it clear of the solid: past the exit of the solid the origin
    /// stands in, before the face of the solid it sees, and nowhere within the clearance of either.</summary>
    [Fact]
    public void ATracesOwnHitsAnswerClearanceAndWhichTrialsStandInTheOpen() {
        using var scene = SdfMeshIrradianceScene.Build([Draw(mesh: Box(low: Vector3.Zero, high: new Vector3(value: 2f)))], account: Account);
        var clearance = SdfMeshIrradianceProbe.Clearance;
        var hits = new uint[SdfMeshProbeDepth.HitWords];
        var trialHits = new uint[SdfMeshProbeDepth.HitWords];
        // The widest a texel's ray stands from a direction in it, as a cosine: a plane at d meets the ray by d over it.
        var cosine = MathF.Cos(x: (MathF.PI / SdfMeshIrradianceProbe.DepthSize));

        // (origin, offset, open): inside the solid, near its back face, and in open air beside its face.
        (Vector3 Origin, Vector3 Offset, bool Open)[] cases = [
            (new Vector3(x: 1f, y: 1f, z: 1f), new Vector3(x: 0.3f, y: 0f, z: 0f), false),
            (new Vector3(x: 1f, y: 1f, z: 1f), new Vector3(x: 1.25f, y: 0f, z: 0f), true),
            (new Vector3(x: 1.95f, y: 1f, z: 1f), new Vector3(x: 0.1f, y: 0f, z: 0f), false),
            (new Vector3(x: 1.95f, y: 1f, z: 1f), new Vector3(x: 0.25f, y: 0f, z: 0f), true),
            (new Vector3(x: 4f, y: 1f, z: 1f), new Vector3(x: -1.5f, y: 0f, z: 0f), true),
            (new Vector3(x: 4f, y: 1f, z: 1f), new Vector3(x: -1.95f, y: 0f, z: 0f), false),
            (new Vector3(x: 4f, y: 1f, z: 1f), new Vector3(x: -3f, y: 0f, z: 0f), false),
        ];

        foreach (var (origin, offset, open) in cases) {
            _ = SdfMeshProbeDepth.TraceHits(backFaces: out _, hits: hits, maximum: 20f, origin: origin, scene: scene);
            Assert.True(condition: scene.TryNearestSurface(origin, 20f, out var surface, out _, out _));
            var exact = Vector3.Distance(value1: origin, value2: surface);
            var nearest = SdfMeshProbeDepth.NearestHit(hits: hits);

            Assert.InRange(actual: nearest, high: ((exact / cosine) + 1e-4f), low: (exact - 1e-4f));
            Assert.Equal(expected: open, actual: SdfMeshProbeDepth.OpenToward(clearance: clearance, hits: hits, offset: offset));

            var trial = (origin + offset);
            _ = SdfMeshProbeDepth.TraceHits(backFaces: out var backFaces, hits: trialHits, maximum: 20f, origin: trial, scene: scene);
            var clear = ((backFaces <= (SdfMeshIrradianceProbe.InsideShare * SdfMeshProbeDepth.HitCount)) && (SdfMeshProbeDepth.NearestHit(hits: trialHits) >= clearance));

            Assert.Equal(expected: open, actual: clear);
        }
        // A trace whose every ray missed stands clear of everything.
        Array.Fill(array: hits, value: BitConverter.SingleToUInt32Bits(value: float.PositiveInfinity));
        Assert.Equal(expected: float.PositiveInfinity, actual: SdfMeshProbeDepth.NearestHit(hits: hits));
        Assert.True(condition: SdfMeshProbeDepth.OpenToward(clearance: clearance, hits: hits, offset: Vector3.UnitY));
    }

    // The probe's offset from its cell's centre, as its record carries it.
    private static Vector3 Offset(ReadOnlySpan<uint> probe) =>
        new(x: Half(high: false, word: probe[SdfMeshIrradianceProbe.OffsetWord]), y: Half(high: true, word: probe[SdfMeshIrradianceProbe.OffsetWord]), z: Half(high: false, word: probe[(SdfMeshIrradianceProbe.OffsetWord + 1)]));
    // The share of the probe's rays that met back faces, as its record carries it.
    private static float Inside(ReadOnlySpan<uint> probe) => Half(high: true, word: probe[(SdfMeshIrradianceProbe.OffsetWord + 1)]);
    // The answering probes about an untraced receiver facing west, by cell.
    private static Dictionary<(int X, int Y, int Z), float> Gather(SdfMeshIrradiance volume, Vector3 point) {
        var cells = new (int X, int Y, int Z)[SdfMeshIrradiance.GatherSlots];
        var weights = new float[SdfMeshIrradiance.GatherSlots];

        Assert.True(condition: volume.TryGather(cells: cells, normal: -Vector3.UnitX, point: point, weights: weights));

        var result = new Dictionary<(int X, int Y, int Z), float>();

        for (var corner = 0; (corner < SdfMeshIrradiance.GatherSlots); corner++) {
            if (weights[corner] > 0f) { result[cells[corner]] = (result.GetValueOrDefault(key: cells[corner]) + weights[corner]); }
        }

        return result;
    }

    /// <summary>THE LAW: the probe readout picks the answering probe with the largest gather weight at the named
    /// receiver (never a behind-wall or zero-weight corner), orders the full readout by descending weight, and in
    /// <c>pickedOnly</c> mode emits only that probe together with its six cube faces.</summary>
    [Fact]
    public void ProbeReadoutPicksTheHighestWeightProbeAtTheNamedReceiver() {
        var volume = Volume();
        _ = Trace(frame: OpenFloor() with { ConvergesLighting = true }, tier: SdfIndirectTier.High, volume: volume);

        var receiver = new Vector3(x: 0.7f, y: 0.05f, z: 0.35f);
        var normal = Vector3.UnitY;
        var cells = new (int X, int Y, int Z)[SdfMeshIrradiance.GatherSlots];
        var weights = new float[SdfMeshIrradiance.GatherSlots];
        var reports = new SdfMeshProbeReport[SdfMeshIrradiance.GatherSlots];

        Assert.True(condition: volume.TryGather(cells: cells, normal: normal, point: receiver, reports: reports, selection: out var gatherSelection, weights: weights));
        Assert.True(condition: volume.TryPickProbe(normal: normal, picked: out var picked, point: receiver, selection: out var pickSelection));
        Assert.Equal(expected: gatherSelection, actual: pickSelection);

        var slotCount = ((gatherSelection.RemainderLevel >= 0) ? SdfMeshIrradiance.GatherSlots : 8);
        var maxWeight = reports.Take(count: slotCount).Max(selector: static report => report.Weight);

        Assert.True(condition: (picked.Weight > 0f));
        Assert.Equal(expected: maxWeight, actual: picked.Weight);

        var full = volume.DescribeProbes(measurementStamp: "settled", normal: normal, point: receiver);
        var expectedTag = $"picked=level{picked.Level}:({picked.Cell.X}, {picked.Cell.Y}, {picked.Cell.Z})@";

        Assert.Contains(expectedSubstring: expectedTag, actualString: full[0]);
        Assert.Contains(expectedSubstring: " settled]", actualString: full[0]);
        Assert.Contains(expectedSubstring: $"level={picked.Level} cell=({picked.Cell.X}, {picked.Cell.Y}, {picked.Cell.Z})", actualString: full[2]);

        var previous = float.PositiveInfinity;
        for (var i = 2; (i < full.Count); i++) {
            var idx = full[i].IndexOf(value: "weight=", comparisonType: StringComparison.Ordinal);

            if (idx < 0) { continue; }
            var tail = full[i][(idx + "weight=".Length)..];
            var end = tail.IndexOfAny(anyOf: [' ', ']']);
            var parsed = float.Parse(s: tail[..end], provider: System.Globalization.CultureInfo.InvariantCulture);

            Assert.True(condition: (parsed <= (previous + 1e-5f)), userMessage: $"line {i} weight {parsed} exceeded previous {previous}: {full[i]}");
            previous = parsed;
        }

        var only = volume.DescribeProbes(measurementStamp: "settled", normal: normal, pickedOnly: true, point: receiver);

        Assert.Equal(expected: 9, actual: only.Count);
        Assert.Contains(expectedSubstring: expectedTag, actualString: only[0]);
        Assert.Contains(expectedSubstring: $"level={picked.Level} cell=({picked.Cell.X}, {picked.Cell.Y}, {picked.Cell.Z})", actualString: only[2]);
        Assert.Contains(expectedSubstring: "face=+X", actualString: only[3]);
        Assert.Contains(expectedSubstring: "face=-Z", actualString: only[8]);
    }
}
