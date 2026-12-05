namespace Puck.Maths;

/// <summary>
/// Cholesky factorization (<c>A = L·Lᵀ</c>) and triangular solves for symmetric positive-definite matrices, stored in
/// place over the lower triangle of a row-major block. Floating-point arithmetic for regression fits, regularized
/// covariance matrices and measurement statistics; outside the determinism contract.
/// </summary>
public static class SymmetricCholesky {
    /// <summary>Factors the lower triangle of a symmetric matrix in place as <c>L·Lᵀ</c>, returning whether every
    /// pivot stayed finite and strictly above zero.</summary>
    /// <param name="matrix">The row-major matrix buffer; only entries <c>(i, j)</c> with <c>i &gt;= j</c> are read and
    /// overwritten with the lower-triangular factor <c>L</c>.</param>
    /// <param name="order">The matrix order, at least zero.</param>
    /// <param name="stride">The row stride in elements, at least <paramref name="order"/>.</param>
    /// <param name="leastSquaredPivot">The smallest squared pivot encountered (for a matrix scaled to a unit diagonal,
    /// the smallest share of any row's diagonal unexplained by earlier rows); zero when factoring fails, or
    /// <see cref="double.PositiveInfinity"/> when <paramref name="order"/> is zero.</param>
    /// <returns><see langword="true"/> when every pivot is finite and strictly above zero; <see langword="false"/>
    /// otherwise.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="order"/> is negative or <paramref name="stride"/>
    /// is smaller than <paramref name="order"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="matrix"/> is too short for <paramref name="order"/> rows of
    /// <paramref name="stride"/> elements.</exception>
    public static bool TryFactor(Span<double> matrix, int order, int stride, out double leastSquaredPivot) {
        ValidateMatrix(length: matrix.Length, order: order, paramName: nameof(matrix), stride: stride);
        leastSquaredPivot = double.PositiveInfinity;
        for (var j = 0; (j < order); j++) {
            var diagonal = matrix[(j * stride) + j];

            for (var k = 0; (k < j); k++) { diagonal -= (matrix[(j * stride) + k] * matrix[(j * stride) + k]); }
            if (!(diagonal > 0.0) || !double.IsFinite(d: diagonal)) {
                leastSquaredPivot = 0.0;
                return false;
            }
            leastSquaredPivot = Math.Min(val1: leastSquaredPivot, val2: diagonal);

            var pivot = Math.Sqrt(d: diagonal);

            matrix[(j * stride) + j] = pivot;
            for (var i = (j + 1); (i < order); i++) {
                var value = matrix[(i * stride) + j];

                for (var k = 0; (k < j); k++) { value -= (matrix[(i * stride) + k] * matrix[(j * stride) + k]); }
                matrix[(i * stride) + j] = (value / pivot);
            }
        }
        return true;
    }

    /// <summary>Solves <c>L·solution = vector</c> by forward substitution using a lower-triangular factor produced by
    /// <see cref="TryFactor"/>. <paramref name="vector"/> and <paramref name="solution"/> may alias.</summary>
    /// <param name="factor">The lower-triangular factor <c>L</c>, row-major with stride <paramref name="stride"/>.</param>
    /// <param name="order">The matrix order, at least zero.</param>
    /// <param name="stride">The row stride in elements, at least <paramref name="order"/>.</param>
    /// <param name="vector">The right-hand side, at least <paramref name="order"/> elements.</param>
    /// <param name="solution">Receives the solution, at least <paramref name="order"/> elements.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="order"/> is negative or <paramref name="stride"/>
    /// is smaller than <paramref name="order"/>.</exception>
    /// <exception cref="ArgumentException">A span is shorter than the matrix or vector order requires.</exception>
    public static void SolveLower(ReadOnlySpan<double> factor, int order, int stride, ReadOnlySpan<double> vector, Span<double> solution) {
        ValidateMatrix(length: factor.Length, order: order, paramName: nameof(factor), stride: stride);
        ValidateVector(length: vector.Length, order: order, paramName: nameof(vector));
        ValidateVector(length: solution.Length, order: order, paramName: nameof(solution));
        for (var i = 0; (i < order); i++) {
            var value = vector[i];

            for (var k = 0; (k < i); k++) { value -= (factor[(i * stride) + k] * solution[k]); }
            solution[i] = (value / factor[(i * stride) + i]);
        }
    }

    /// <summary>Solves <c>Lᵀ·solution = vector</c> by back substitution using a lower-triangular factor produced by
    /// <see cref="TryFactor"/>. <paramref name="vector"/> and <paramref name="solution"/> may alias.</summary>
    /// <param name="factor">The lower-triangular factor <c>L</c>, row-major with stride <paramref name="stride"/>.</param>
    /// <param name="order">The matrix order, at least zero.</param>
    /// <param name="stride">The row stride in elements, at least <paramref name="order"/>.</param>
    /// <param name="vector">The right-hand side, at least <paramref name="order"/> elements.</param>
    /// <param name="solution">Receives the solution, at least <paramref name="order"/> elements.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="order"/> is negative or <paramref name="stride"/>
    /// is smaller than <paramref name="order"/>.</exception>
    /// <exception cref="ArgumentException">A span is shorter than the matrix or vector order requires.</exception>
    public static void SolveUpperTranspose(ReadOnlySpan<double> factor, int order, int stride, ReadOnlySpan<double> vector, Span<double> solution) {
        ValidateMatrix(length: factor.Length, order: order, paramName: nameof(factor), stride: stride);
        ValidateVector(length: vector.Length, order: order, paramName: nameof(vector));
        ValidateVector(length: solution.Length, order: order, paramName: nameof(solution));
        for (var i = (order - 1); (i >= 0); i--) {
            var value = vector[i];

            for (var k = (i + 1); (k < order); k++) { value -= (factor[(k * stride) + i] * solution[k]); }
            solution[i] = (value / factor[(i * stride) + i]);
        }
    }

    /// <summary>Solves <c>(L·Lᵀ)·solution = vector</c> using a lower-triangular factor produced by
    /// <see cref="TryFactor"/>. <paramref name="vector"/> and <paramref name="solution"/> may alias.</summary>
    /// <param name="factor">The lower-triangular factor <c>L</c>, row-major with stride <paramref name="stride"/>.</param>
    /// <param name="order">The matrix order, at least zero.</param>
    /// <param name="stride">The row stride in elements, at least <paramref name="order"/>.</param>
    /// <param name="vector">The right-hand side, at least <paramref name="order"/> elements.</param>
    /// <param name="solution">Receives the solution, at least <paramref name="order"/> elements.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="order"/> is negative or <paramref name="stride"/>
    /// is smaller than <paramref name="order"/>.</exception>
    /// <exception cref="ArgumentException">A span is shorter than the matrix or vector order requires.</exception>
    public static void SolveFactored(ReadOnlySpan<double> factor, int order, int stride, ReadOnlySpan<double> vector, Span<double> solution) {
        SolveLower(factor: factor, order: order, solution: solution, stride: stride, vector: vector);
        SolveUpperTranspose(factor: factor, order: order, solution: solution, stride: stride, vector: solution);
    }

    /// <summary>Factors the lower triangle of <paramref name="matrix"/> in place and solves
    /// <c>matrix·solution = vector</c>, returning <see langword="false"/> when a pivot is not finite and strictly above
    /// zero.</summary>
    /// <param name="matrix">The row-major symmetric matrix; overwritten with its lower-triangular factor <c>L</c>.</param>
    /// <param name="order">The matrix order, at least zero.</param>
    /// <param name="stride">The row stride in elements, at least <paramref name="order"/>.</param>
    /// <param name="vector">The right-hand side, at least <paramref name="order"/> elements.</param>
    /// <param name="solution">Receives the solution on success, at least <paramref name="order"/> elements.</param>
    /// <returns><see langword="true"/> when the matrix factored and solved; <see langword="false"/> otherwise.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="order"/> is negative or <paramref name="stride"/>
    /// is smaller than <paramref name="order"/>.</exception>
    /// <exception cref="ArgumentException">A span is shorter than the matrix or vector order requires.</exception>
    public static bool TrySolve(Span<double> matrix, int order, int stride, ReadOnlySpan<double> vector, Span<double> solution) {
        ValidateVector(length: vector.Length, order: order, paramName: nameof(vector));
        ValidateVector(length: solution.Length, order: order, paramName: nameof(solution));
        if (!TryFactor(leastSquaredPivot: out _, matrix: matrix, order: order, stride: stride)) { return false; }
        SolveFactored(factor: matrix, order: order, solution: solution, stride: stride, vector: vector);
        return true;
    }

    /// <summary>Returns the least squared pivot of the Cholesky factor of <paramref name="matrix"/> (overwriting its
    /// lower triangle), or zero when a pivot is not finite and strictly above zero.</summary>
    /// <param name="matrix">The row-major symmetric matrix; its lower triangle is overwritten.</param>
    /// <param name="order">The matrix order, at least zero.</param>
    /// <param name="stride">The row stride in elements, at least <paramref name="order"/>.</param>
    /// <returns>The least squared pivot, or zero when factoring fails.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="order"/> is negative or <paramref name="stride"/>
    /// is smaller than <paramref name="order"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="matrix"/> is shorter than the matrix order requires.</exception>
    public static double LeastPivot(Span<double> matrix, int order, int stride) =>
        (TryFactor(leastSquaredPivot: out var least, matrix: matrix, order: order, stride: stride) ? least : 0.0);

    private static void ValidateMatrix(int length, int order, int stride, string paramName) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: order);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: stride, other: order);
        if ((order > 0) && (length < ((((long)(order - 1)) * stride) + order))) {
            throw new ArgumentException(message: $"A matrix of order {order} with stride {stride} requires at least {(((long)(order - 1)) * stride) + order} elements.", paramName: paramName);
        }
    }

    private static void ValidateVector(int length, int order, string paramName) {
        if (length < order) {
            throw new ArgumentException(message: $"A vector of order {order} requires at least {order} elements.", paramName: paramName);
        }
    }
}
