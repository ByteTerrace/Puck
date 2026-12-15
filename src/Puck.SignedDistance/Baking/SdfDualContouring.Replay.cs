using System.Runtime.InteropServices;

namespace Puck.SignedDistance.Baking;

internal static partial class SdfDualContouring {
    // The device sees plane offsets relative to the anchor so a nearly parallel patch keeps its tangential detail.
    // Replay these same planes through the double-precision CPU dual solve, rather than the shader's elimination.
    internal static double ContourError(ReadOnlySpan<uint> input, ReadOnlySpan<uint> output) {
        if (input.Length != 32 || output.Length != 4) { return double.PositiveInfinity; }
        var row = MemoryMarshal.Cast<uint, float>(input);
        var count = (int)row[3];
        if (count != row[3] || (count != 0 && count is < 3 or > 6)) { return double.PositiveInfinity; }
        if (output[3] == 0x80000000u) { return 0.0; }
        if (output[3] != 0x80000001u || count == 0) { return double.PositiveInfinity; }
        var vertex = MemoryMarshal.Cast<uint, float>(output);
        for (var axis = 0; axis < 3; axis++) {
            if (!(vertex[axis] > 0f && vertex[axis] < 1f && row[4 + axis] > 0f)) { return double.PositiveInfinity; }
        }
        double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0, bx = 0, by = 0, bz = 0;
        Span<double> planes = stackalloc double[4 * count];
        for (var i = 0; i < planes.Length; i += 4) {
            double nx = row[8 + i], ny = row[9 + i], nz = row[10 + i], d = row[11 + i];
            (planes[i], planes[i + 1], planes[i + 2], planes[i + 3]) = (nx, ny, nz, d);
            xx += nx * nx;
            xy += nx * ny;
            xz += nx * nz;
            yy += ny * ny;
            yz += ny * nz;
            zz += nz * nz;
            bx += nx * d;
            by += ny * d;
            bz += nz * d;
        }
        var cell = new CellSolve(xx, xy, xz, yy, yz, zz, bx, by, bz, default);
        if (!cell.Solve(FeatureBias, out var x, out var y, out var z) || !Meets(x, y, z, planes)) {
            return double.PositiveInfinity;
        }
        var dx = (x + row[0] - vertex[0]) * row[4];
        var dy = (y + row[1] - vertex[1]) * row[5];
        var dz = (z + row[2] - vertex[2]) * row[6];
        var distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        return double.IsFinite(distance) ? distance : double.PositiveInfinity;
    }
}
