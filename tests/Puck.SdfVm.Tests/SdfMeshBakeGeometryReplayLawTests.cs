using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Puck.SignedDistance.Baking;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfMeshBakeGeometryReplayLawTests {
    [Fact]
    public void CrossingReplayReadsOnlyTheActiveLanesAndRequiresAnExactEdgeMask() {
        using var scratch = new TemporaryDirectory(prefix: "puck-test-");
        var path = Path.Combine(scratch.RootPath, "crossings.bake");
        var queue = new SdfGeometryPackets();
        using (var packet = queue.Begin(SdfGeometryKind.Crossings, 65)) {
            for (var i = 0; i < packet.Rows; i++) {
                var signs = 0x3f870000u | (uint)(i & 0x55) | (uint)((i & 0xaa) << 7);
                packet.Input.Span[i] = signs;
                packet.Output.Span[i] = SdfSampledLattice.CrossingsOf(signs);
            }
            SdfMeshBakeCapture.FromGeometry(packet, -7, "crossing test").Write(path);
        }

        var capture = SdfMeshBakeCapture.Read(path);
        Assert.Equal(SdfKernel.MeshBakeCrossings, capture.Kernel);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(capture[SdfMeshBakeCapture.Groups]));
        Assert.Equal(17 * 16, capture[SdfMeshBakeCapture.Points].Length);
        var device = capture[SdfMeshBakeCapture.DeviceSamples];
        var exact = SdfMeshBakeReplay.Compare(capture, device);
        Assert.Equal(65L, exact.Compared);
        Assert.Equal(0L, exact.Mismatched);
        var changed = device.ToArray();
        changed[64 * sizeof(uint) + 1] ^= 1;
        var compared = SdfMeshBakeReplay.Compare(capture, changed, distanceTolerance: 1);
        Assert.Equal(1L, compared.Mismatched);
        var detail = Assert.Single(compared.Lattices);
        Assert.Contains("selector=-7", detail, StringComparison.Ordinal);
        Assert.Contains("first-miss=64", detail, StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() => SdfMeshBakeReplay.Compare(capture, changed[..^4]));
        capture[SdfMeshBakeCapture.Groups][0] = 1;
        Assert.Throws<InvalidDataException>(() => SdfMeshBakeReplay.Compare(capture, device));
    }

    [Fact]
    public void ContourReplayUsesTheCellScaleAndTheDoublePrecisionSolve() {
        var queue = new SdfGeometryPackets();
        using var packet = queue.Begin(SdfGeometryKind.Contour, 3);
        packet.Input.Span.Clear();
        packet.Output.Span.Clear();
        for (var row = 0; row < packet.Rows; row++) {
            var source = MemoryMarshal.Cast<uint, float>(packet.Input.Span.Slice(32 * row, 32));
            var output = packet.Output.Span.Slice(4 * row, 4);
            // Three perpendicular planes meeting at the cell centre, with a two-metre X edge.
            source[..3].Fill(0.5f);
            source[3] = 3;
            source[4] = 2;
            source[5] = 0.5f;
            source[6] = 0.25f;
            source[8] = source[13] = source[18] = 1;
            var vertex = MemoryMarshal.Cast<uint, float>(output);
            vertex[..3].Fill(0.5f);
            vertex[0] += row == 0 ? 0.00004f : 0.00008f;
            output[3] = row == 2 ? 0x80000000u : 0x80000001u;
        }

        var capture = SdfMeshBakeCapture.FromGeometry(packet, 3, "contour test");
        Assert.Equal(SdfKernel.MeshBakeContour, capture.Kernel);
        var device = capture[SdfMeshBakeCapture.DeviceSamples];
        var measured = SdfMeshBakeReplay.Compare(capture, device);
        Assert.Equal(3L, measured.Compared);
        Assert.Equal(1L, measured.Mismatched);
        Assert.Equal(1L, measured.DistanceMisses);
        Assert.Equal(0L, measured.ErrorSamples);
        Assert.InRange(measured.WorstDistance, 0.000159f, 0.000161f);
        Assert.Equal(0L, SdfMeshBakeReplay.Compare(capture, device, distanceTolerance: 0.0002).Mismatched);
        device[^1] = 0;
        var broken = SdfMeshBakeReplay.Compare(capture, device);
        Assert.Equal(2L, broken.Mismatched);
        Assert.Equal(1L, broken.ErrorSamples);
    }

    [Fact]
    public void FieldBatchesRemainTheDefaultAfterRearming() {
        var arm = new SdfMeshBakeCaptureArm();
        arm.Arm("packet", "contour", untilMiss: true, selector: 15, geometry: SdfGeometryKind.Contour);
        Assert.True(arm.Armed);
        Assert.True(arm.UntilMiss);
        Assert.Equal(SdfGeometryKind.Contour, arm.Geometry);
        Assert.Equal(15, arm.Selector);
        arm.Arm("batch", "field");
        Assert.Null(arm.Geometry);
        Assert.Null(arm.Selector);
        Assert.False(arm.UntilMiss);

        var capture = new SdfMeshBakeCapture();
        capture.Set(SdfMeshBakeCapture.OracleSamples, new byte[16]);
        capture.Set(SdfMeshBakeCapture.OracleTaps, [0]);
        var lattice = new byte[20];
        BinaryPrimitives.WriteInt32LittleEndian(lattice.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(lattice.AsSpan(8), 3);
        BinaryPrimitives.WriteInt32LittleEndian(lattice.AsSpan(12), 1);
        capture.Set(SdfMeshBakeCapture.Lattices, lattice);
        var samples = new byte[16];
        BinaryPrimitives.WriteSingleLittleEndian(samples, 0.0005f);
        Assert.Equal(SdfKernel.MeshBakeGradient, capture.Kernel);
        Assert.Equal(0L, SdfMeshBakeReplay.Compare(capture, samples).Mismatched);
        Assert.Equal(1L, SdfMeshBakeReplay.Compare(capture, samples, distanceTolerance: 0.0001).Mismatched);
    }
}
