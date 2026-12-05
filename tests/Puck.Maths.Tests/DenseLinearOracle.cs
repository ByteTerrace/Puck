namespace Puck.Maths.Tests;

/// <summary>Independent dense linear-algebra oracle shared across Maths laws: solves overdetermined least-squares and
/// square full-rank systems <c>A·x ≈ b</c> by Householder QR reflections without ever forming normal equations or
/// Cholesky factors.</summary>
internal static class DenseLinearOracle {
    /// <summary>Solves <c>min ||A·x - b||_2</c> (exact <c>A·x = b</c> when square and full rank) via Householder QR.
    /// Does not mutate <paramref name="matrix"/> or <paramref name="target"/>.</summary>
    public static double[] SolveByHouseholderQr(double[,] matrix, double[] target) {
        var rows = matrix.GetLength(dimension: 0);
        var columns = matrix.GetLength(dimension: 1);
        var a = (double[,])matrix.Clone();
        var b = (double[])target.Clone();

        for (var k = 0; (k < columns); k++) {
            var norm = 0.0;

            for (var i = k; (i < rows); i++) { norm += (a[i, k] * a[i, k]); }
            norm = Math.Sqrt(d: norm);

            var alpha = ((a[k, k] > 0.0) ? -norm : norm);
            var v = new double[rows];

            v[k] = (a[k, k] - alpha);
            for (var i = (k + 1); (i < rows); i++) { v[i] = a[i, k]; }

            var vv = 0.0;

            for (var i = k; (i < rows); i++) { vv += (v[i] * v[i]); }
            if (vv == 0.0) { continue; }
            for (var j = k; (j < columns); j++) {
                var dot = 0.0;

                for (var i = k; (i < rows); i++) { dot += (v[i] * a[i, j]); }
                for (var i = k; (i < rows); i++) { a[i, j] -= ((2.0 * dot * v[i]) / vv); }
            }

            var dotB = 0.0;

            for (var i = k; (i < rows); i++) { dotB += (v[i] * b[i]); }
            for (var i = k; (i < rows); i++) { b[i] -= ((2.0 * dotB * v[i]) / vv); }
        }

        var solution = new double[columns];

        for (var k = (columns - 1); (k >= 0); k--) {
            var value = b[k];

            for (var j = (k + 1); (j < columns); j++) { value -= (a[k, j] * solution[j]); }
            solution[k] = (value / a[k, k]);
        }
        return solution;
    }
}
