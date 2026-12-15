using System.Globalization;
using System.Runtime.InteropServices;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

public static partial class SdfMeshBakeReplay {
    /// <summary>Maximum accepted contour position error in metres. Crossing masks always match exactly.</summary>
    public const double ContourTolerance = 0.0001;

    // One oracle for both an armed "miss" and replay of a saved packet.
    internal static double GeometryError(SdfGeometryKind kind, ReadOnlySpan<uint> input, ReadOnlySpan<uint> output, int row) {
        if (kind == SdfGeometryKind.Crossings) {
            return output[row] == SdfSampledLattice.CrossingsOf(input[row]) ? 0 : double.PositiveInfinity;
        }
        var (source, answer) = SdfGeometryPackets.Width(kind);
        return SdfGeometryPackets.ContourError(input.Slice(source * row, source), output.Slice(answer * row, answer));
    }

    private static SdfMeshBakeReplayComparison CompareGeometry(SdfMeshBakeCapture capture, byte[] samples,
        (SdfGeometryKind Kind, int Rows, int Selector) packet, double tolerance) {
        if (samples.Length != capture[SdfMeshBakeCapture.DeviceSamples].Length) {
            throw new ArgumentException("The run's output length differs from its geometry capture.", nameof(samples));
        }
        var input = MemoryMarshal.Cast<byte, uint>(capture[SdfMeshBakeCapture.Points].AsSpan());
        var output = MemoryMarshal.Cast<byte, uint>(samples.AsSpan());
        var missed = 0;
        var first = -1;
        var invalid = 0;
        var worst = 0.0;
        for (var row = 0; row < packet.Rows; row++) {
            var error = GeometryError(packet.Kind, input, output, row);
            if (double.IsFinite(error)) {
                worst = Math.Max(worst, error);
                if (error <= tolerance) { continue; }
            } else {
                invalid++;
            }
            if (missed++ == 0) { first = row; }
        }
        var line = string.Create(CultureInfo.InvariantCulture, $"selector={packet.Selector} rows={packet.Rows} mismatched={missed}");
        if (first >= 0) {
            line += string.Create(CultureInfo.InvariantCulture, $" first-miss={first}");
            if (packet.Kind == SdfGeometryKind.Crossings) {
                line += $" input={input[first]:x8} device={output[first]:x8} cpu={SdfSampledLattice.CrossingsOf(input[first]):x8}";
            }
        }
        return new SdfMeshBakeReplayComparison(
            Compared: packet.Rows, Mismatched: missed,
            DistanceMisses: packet.Kind == SdfGeometryKind.Contour ? missed - invalid : 0,
            GradientMisses: 0, NonFinite: 0, ErrorSamples: invalid, WorstDistance: (float)worst,
            WorstGradient: 0, Tapped: 0, TappedGradientMisses: 0, WorstExactGradient: 0, Lattices: [line]
        ) { Geometry = packet.Kind };
    }
}
