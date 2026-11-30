namespace Puck.Maths.Tests;

/// <summary>Claims over <see cref="DecayedLineFit"/>: the weighted least-squares line, pinned against values computed by
/// hand from its definition on fixed samples, and its refusals.</summary>
internal static class DecayedLineFitClaims {
    private const double Tolerance = 1e-9;

    public static string? HandComputed() => (Lines() ?? Refusals());

    private static string? Lines() {
        foreach (var keep in (double[])[1.0, 0.875]) {
            var fit = new DecayedLineFit(keep: keep);

            for (var x = 1; (x <= 10); x++) { fit.Add(x: x, y: (3.0 + (2.0 * x))); }
            if (!fit.TryLine(intercept: out var intercept, slope: out var slope)) { return $"points on a line kept at {keep} fit no line"; }
            if (!Near(actual: intercept, expected: 3.0) || !Near(actual: slope, expected: 2.0)) { return $"points on y = 3 + 2x kept at {keep} fit intercept {intercept} and slope {slope}"; }
        }

        var weighed = new DecayedLineFit(keep: 0.5);

        weighed.Add(x: 0.0, y: 0.0);
        weighed.Add(x: 1.0, y: 1.0);
        weighed.Add(x: 2.0, y: 4.0);
        if (!Near(actual: weighed.Weight, expected: 1.75) || !Near(actual: weighed.SumX, expected: 2.5) || !Near(actual: weighed.SumY, expected: 4.5)) {
            return $"three points kept at one half weigh {weighed.Weight} with sums {weighed.SumX} and {weighed.SumY}";
        }
        if (!weighed.TryLine(intercept: out var weighedIntercept, slope: out var weighedSlope)) { return "three spread points fit no line"; }
        if (!Near(actual: weighedSlope, expected: (29.0 / 13.0)) || !Near(actual: weighedIntercept, expected: (-8.0 / 13.0))) {
            return $"three points kept at one half fit intercept {weighedIntercept} and slope {weighedSlope}, not -8/13 and 29/13";
        }
        return null;
    }

    private static string? Refusals() {
        foreach (var keep in (double[])[0.0, -0.5, 1.5, double.NaN]) {
            if (!Throws<ArgumentOutOfRangeException>(action: () => _ = new DecayedLineFit(keep: keep))) { return $"a keep of {keep} is not refused"; }
        }

        var fit = new DecayedLineFit(keep: 0.875);

        if (!Throws<ArgumentOutOfRangeException>(action: () => fit.Add(x: double.NaN, y: 1.0))) { return "a sample at NaN x is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => fit.Add(x: 1.0, y: double.PositiveInfinity))) { return "a sample at infinite y is not refused"; }
        if (fit.TryLine(intercept: out _, slope: out _)) { return "a fit of no samples fits a line"; }
        fit.Add(x: 4.0, y: 1.0);
        if (fit.TryLine(intercept: out _, slope: out _)) { return "a fit of one sample fits a line"; }
        fit.Add(x: 4.0, y: 3.0);
        if (fit.TryLine(intercept: out var intercept, slope: out var slope) || (intercept != 0.0) || (slope != 0.0)) { return "samples all at one x fit a line, or leave a non-zero one"; }
        return null;
    }

    private static bool Near(double actual, double expected) => (Math.Abs(value: (actual - expected)) <= (Tolerance * Math.Max(val1: 1.0, val2: Math.Abs(value: expected))));

    private static bool Throws<TException>(Action action) where TException : Exception {
        try {
            action();
        } catch (TException) {
            return true;
        }

        return false;
    }
}
