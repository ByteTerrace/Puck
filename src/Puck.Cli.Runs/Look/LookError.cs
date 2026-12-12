using System.Globalization;

using Puck.Assets;

namespace Puck.Cli.Look;

/// <summary>The tolerance a still is judged against, in the display's own units.</summary>
/// <param name="Edge">The pixels, along each axis, the content of an edge pixel may sit from its place: a view's form
/// and edges tolerances together.</param>
/// <param name="Smooth">The pixels, along each axis, the content of any other pixel may sit from its place: the larger
/// of <paramref name="Edge"/> and the view's light tolerance.</param>
/// <param name="Value">The levels of 255 a pixel may read from the reference's.</param>
public readonly record struct LookTolerance(float Edge, float Smooth, float Value) {
    /// <summary>Gets the tolerance of a display's own resolution: half a pixel of form and of edges, half a pixel of
    /// light and one level.</summary>
    public static LookTolerance Bound => new(Edge: 1f, Smooth: 1f, Value: 1f);

    /// <summary>Returns the tolerance as its three bounds.</summary>
    /// <returns>The place bounds in pixels and the value bound in levels.</returns>
    public override string ToString() => string.Create(provider: CultureInfo.InvariantCulture, handler: $"edge={Edge:0.##}px smooth={Smooth:0.##}px value={Value:0.##}lv");
}

/// <summary>
/// How far a still stands from its reference, in the display's own units, and whether it stands within a tolerance.
/// <para>A pixel is within the tolerance when each of its channels lies within the tolerance's levels of the range the
/// reference's channel spans over the pixels its content may have come from: the square reaching the tolerance's place
/// bound along each axis, read between pixels as the display's own filter would. A pixel is an edge where the
/// reference's luma ranges at least <see cref="EdgeContrast"/> levels over the 3 by 3 pixels about it, and takes the edge
/// bound; every other pixel takes the smooth one. A still meets its tolerance when at most <see cref="Bar"/> of the
/// pixels judged lie outside it.</para>
/// <para>Beside the verdict it reads where the error lies. At an edge a difference of <c>e</c> levels across a contrast
/// of <c>c</c> is the edge sitting <c>e / c</c> of a pixel from its place, which is exact for a step the display's own
/// pixel filter resolved; everywhere else the difference is the largest of the three channels'. A pixel either pair of
/// stills disagrees on by more than a level shows something that moves by itself or has not converged, and is counted
/// apart and judged by nothing.</para>
/// </summary>
/// <param name="Pixels">The pixels compared.</param>
/// <param name="Unstable">The pixels left out because two stills of one configuration disagree on them.</param>
/// <param name="Outside">The share of the judged pixels outside the tolerance.</param>
/// <param name="Edges">The stable pixels read as edges.</param>
/// <param name="EdgeMedian">The median place error of the edge pixels, in display pixels.</param>
/// <param name="EdgeNinetyFifth">The place error ninety-five in a hundred edge pixels stay within.</param>
/// <param name="EdgeNinetyNinth">The place error ninety-nine in a hundred edge pixels stay within.</param>
/// <param name="EdgesOutside">The share of the edge pixels outside the tolerance.</param>
/// <param name="Smooth">The stable pixels read as smooth.</param>
/// <param name="SmoothMedian">The median value error of the smooth pixels, in levels of 255.</param>
/// <param name="SmoothNinetyFifth">The value error ninety-five in a hundred smooth pixels stay within.</param>
/// <param name="SmoothNinetyNinth">The value error ninety-nine in a hundred smooth pixels stay within.</param>
/// <param name="SmoothOutside">The share of the smooth pixels outside the tolerance.</param>
/// <param name="Excess">The levels by which ninety-nine in a hundred of the pixels outside the tolerance pass
/// it.</param>
public sealed record LookError(long Pixels, long Unstable, double Outside, long Edges, double EdgeMedian, double EdgeNinetyFifth, double EdgeNinetyNinth,
    double EdgesOutside, long Smooth, int SmoothMedian, int SmoothNinetyFifth, int SmoothNinetyNinth, double SmoothOutside, int Excess) {
    /// <summary>The luma range, in levels of 255, over a pixel's 3 by 3 neighbourhood at which the pixel reads as an
    /// edge: sixteen, about a sixteenth of the display's range.</summary>
    public const int EdgeContrast = 16;
    /// <summary>The place error the edge histogram stops at, in pixels: past it a pixel shows other content, not a
    /// displaced edge.</summary>
    public const int PlaceLimit = 8;
    /// <summary>The share of the judged pixels that may lie outside a tolerance and the still meet it: one in a
    /// hundred, the share of its frames a frame bar's one-percent low sets aside.</summary>
    public const double Bar = 0.01;
    // The edge histogram's bins a pixel.
    private const int PlaceSteps = 64;

    /// <summary>Gets whether the still meets the tolerance it was measured against.</summary>
    public bool Within => (Outside <= Bar);

    /// <summary>Returns the reading as one line.</summary>
    /// <returns>The verdict, the share outside the tolerance, the edge place errors, the smooth value errors and the
    /// unstable share.</returns>
    public string Describe() => string.Create(provider: CultureInfo.InvariantCulture, handler:
        $"{(Within ? "within" : "OUTSIDE")} outside={(100.0 * Outside):0.00}% of {(100.0 * Bar):0.##}% (edges {(100.0 * EdgesOutside):0.00}%, smooth {(100.0 * SmoothOutside):0.00}%, excess p99={Excess}lv) | edges={Share(part: Edges, whole: (Pixels - Unstable)):0.0}% place p50={EdgeMedian:0.00}px p95={EdgeNinetyFifth:0.00}px p99={EdgeNinetyNinth:0.00}px | smooth value p50={SmoothMedian}lv p95={SmoothNinetyFifth}lv p99={SmoothNinetyNinth}lv | unstable={Share(part: Unstable, whole: Pixels):0.00}%");

    /// <summary>Measures a still against its reference and a tolerance.</summary>
    /// <param name="still">The still.</param>
    /// <param name="stillAgain">A second still of the same view under the same configuration.</param>
    /// <param name="reference">The reference still.</param>
    /// <param name="referenceAgain">A second reference still.</param>
    /// <param name="tolerance">The tolerance the still is judged against.</param>
    /// <param name="map">The error as a picture of the stills' size, RGBA: red an edge pixel outside the tolerance,
    /// green a smooth one, each brighter the farther outside, and blue an unstable pixel.</param>
    /// <param name="judged">The still judged in place of <paramref name="still"/>, or <see langword="null"/> for the
    /// still itself: a frame presented while the view moved, judged where the two stills agree.</param>
    /// <returns>The reading.</returns>
    /// <exception cref="ArgumentException">The stills do not share one size.</exception>
    public static LookError Measure(PngImage still, PngImage stillAgain, PngImage reference, PngImage referenceAgain, LookTolerance tolerance, out byte[] map, PngImage? judged = null) {
        var (width, height) = (still.Width, still.Height);

        if ((stillAgain.Width != width) || (reference.Width != width) || (referenceAgain.Width != width) || ((judged?.Width ?? width) != width) ||
            (stillAgain.Height != height) || (reference.Height != height) || (referenceAgain.Height != height) || ((judged?.Height ?? height) != height)) {
            throw new ArgumentException(message: "the stills and their references must share one size.");
        }
        var (a, a2, r, r2) = (still.RgbaPixels, stillAgain.RgbaPixels, reference.RgbaPixels, referenceAgain.RgbaPixels);
        var test = (judged?.RgbaPixels ?? a);
        var luma = new float[width * height];

        for (var pixel = 0; (pixel < luma.Length); pixel++) { luma[pixel] = Luma(rgba: r, at: (pixel * 4)); }
        var places = new long[(PlaceLimit * PlaceSteps) + 1];
        var values = new long[256];
        var excesses = new long[256];
        var (edgeReach, smoothReach) = (Reach.Of(radius: tolerance.Edge), Reach.Of(radius: MathF.Max(x: tolerance.Edge, y: tolerance.Smooth)));
        long unstable = 0, edges = 0, smooth = 0, edgesOutside = 0, smoothOutside = 0;

        map = new byte[a.Length];
        for (var y = 0; (y < height); y++) {
            var (top, bottom) = (Math.Max(val1: 0, val2: (y - 1)), Math.Min(val1: (height - 1), val2: (y + 1)));

            for (var x = 0; (x < width); x++) {
                var at = (((y * width) + x) * 4);

                map[at + 3] = 0xFF;
                if ((Channels(left: a, right: a2, at: at) > 1) || (Channels(left: r, right: r2, at: at) > 1)) {
                    unstable++;
                    map[at + 2] = 0xFF;
                    continue;
                }
                var (left, right) = (Math.Max(val1: 0, val2: (x - 1)), Math.Min(val1: (width - 1), val2: (x + 1)));
                var (least, most) = (float.MaxValue, float.MinValue);

                for (var row = top; (row <= bottom); row++) {
                    for (var column = left; (column <= right); column++) {
                        var value = luma[(row * width) + column];

                        least = MathF.Min(x: least, y: value);
                        most = MathF.Max(x: most, y: value);
                    }
                }
                var contrast = (most - least);
                var edge = (contrast >= EdgeContrast);
                var difference = Channels(left: test, right: r, at: at);
                var excess = ((difference <= tolerance.Value)
                    ? 0f
                    : ExcessOf(test: test, reference: r, width: width, height: height, x: x, y: y, reach: (edge ? edgeReach : smoothReach), value: tolerance.Value));
                var outside = (excess > 0f);

                if (outside) { excesses[Math.Min(val1: 255, val2: (int)MathF.Ceiling(x: excess))]++; }
                if (edge) {
                    var place = (MathF.Abs(x: (Luma(rgba: test, at: at) - luma[(y * width) + x])) / contrast);

                    edges++;
                    if (outside) {
                        edgesOutside++;
                        map[at] = (byte)Math.Min(val1: 255f, val2: (96f + (excess * 16f)));
                    }
                    places[Math.Min(val1: (places.Length - 1), val2: (int)(place * PlaceSteps))]++;
                } else {
                    smooth++;
                    if (outside) {
                        smoothOutside++;
                        map[at + 1] = (byte)Math.Min(val1: 255f, val2: (96f + (excess * 16f)));
                    }
                    values[difference]++;
                }
            }
        }
        var judgedPixels = (edges + smooth);

        return new LookError(
            Pixels: luma.Length, Unstable: unstable,
            Outside: ((judgedPixels > 0) ? ((edgesOutside + smoothOutside) / (double)judgedPixels) : 0.0),
            Edges: edges,
            EdgeMedian: (Quantile(counts: places, total: edges, share: 0.50) / (double)PlaceSteps),
            EdgeNinetyFifth: (Quantile(counts: places, total: edges, share: 0.95) / (double)PlaceSteps),
            EdgeNinetyNinth: (Quantile(counts: places, total: edges, share: 0.99) / (double)PlaceSteps),
            EdgesOutside: ((edges > 0) ? (edgesOutside / (double)edges) : 0.0),
            Smooth: smooth,
            SmoothMedian: Quantile(counts: values, total: smooth, share: 0.50),
            SmoothNinetyFifth: Quantile(counts: values, total: smooth, share: 0.95),
            SmoothNinetyNinth: Quantile(counts: values, total: smooth, share: 0.99),
            SmoothOutside: ((smooth > 0) ? (smoothOutside / (double)smooth) : 0.0),
            Excess: Quantile(counts: excesses, total: (edgesOutside + smoothOutside), share: 0.99));
    }

    // The offsets, along one axis, at which a bilinear read of the square about a pixel can reach its extremes: every
    // whole pixel inside the radius, and the radius itself on either side. Between whole pixels a bilinear read is
    // linear along each axis, so it has no extreme elsewhere.
    private readonly record struct Reach(float[] Offsets) {
        public static Reach Of(float radius) {
            var whole = (int)MathF.Floor(x: radius);
            var offsets = new List<float>();

            for (var step = -whole; (step <= whole); step++) { offsets.Add(item: step); }
            if (radius > whole) {
                offsets.Add(item: -radius);
                offsets.Add(item: radius);
            }

            return new Reach(Offsets: [.. offsets]);
        }
    }

    // The levels by which a pixel's worst channel lies past the range the reference's channel spans over the square the
    // reach covers, widened by the value bound; zero for a pixel inside it.
    private static float ExcessOf(byte[] test, byte[] reference, int width, int height, int x, int y, Reach reach, float value) {
        Span<float> least = [float.MaxValue, float.MaxValue, float.MaxValue];
        Span<float> most = [float.MinValue, float.MinValue, float.MinValue];

        foreach (var dy in reach.Offsets) {
            var fy = Math.Clamp(value: (y + dy), min: 0f, max: (height - 1));
            var y0 = (int)MathF.Floor(x: fy);
            var y1 = Math.Min(val1: (height - 1), val2: (y0 + 1));
            var ty = (fy - y0);

            foreach (var dx in reach.Offsets) {
                var fx = Math.Clamp(value: (x + dx), min: 0f, max: (width - 1));
                var x0 = (int)MathF.Floor(x: fx);
                var x1 = Math.Min(val1: (width - 1), val2: (x0 + 1));
                var tx = (fx - x0);
                var (i00, i10, i01, i11) = ((((y0 * width) + x0) * 4), (((y0 * width) + x1) * 4), (((y1 * width) + x0) * 4), (((y1 * width) + x1) * 4));

                for (var channel = 0; (channel < 3); channel++) {
                    var upper = (reference[i00 + channel] + ((reference[i10 + channel] - reference[i00 + channel]) * tx));
                    var lower = (reference[i01 + channel] + ((reference[i11 + channel] - reference[i01 + channel]) * tx));
                    var read = (upper + ((lower - upper) * ty));

                    least[channel] = MathF.Min(x: least[channel], y: read);
                    most[channel] = MathF.Max(x: most[channel], y: read);
                }
            }
        }
        var at = (((y * width) + x) * 4);
        var excess = 0f;

        for (var channel = 0; (channel < 3); channel++) {
            float level = test[at + channel];

            excess = MathF.Max(x: excess, y: MathF.Max(x: (level - (most[channel] + value)), y: ((least[channel] - value) - level)));
        }

        return MathF.Max(x: 0f, y: excess);
    }

    // Rec. 709 weights over the display-encoded channels, in levels of 255: what LookCommand ranks a still's values by.
    private static float Luma(byte[] rgba, int at) => (((0.2126f * rgba[at]) + (0.7152f * rgba[at + 1])) + (0.0722f * rgba[at + 2]));
    private static int Channels(byte[] left, byte[] right, int at) => Math.Max(
        val1: Math.Abs(value: (left[at] - right[at])),
        val2: Math.Max(val1: Math.Abs(value: (left[at + 1] - right[at + 1])), val2: Math.Abs(value: (left[at + 2] - right[at + 2]))));
    // The first bin at which the running count reaches the share of the total; zero for an empty histogram.
    private static int Quantile(long[] counts, long total, double share) {
        if (total <= 0) { return 0; }
        var wanted = (long)Math.Ceiling(a: (share * total));
        long seen = 0;

        for (var bin = 0; (bin < counts.Length); bin++) {
            seen += counts[bin];
            if (seen >= wanted) { return bin; }
        }

        return (counts.Length - 1);
    }
    private static double Share(long part, long whole) => ((whole > 0) ? ((100.0 * part) / whole) : 0.0);
}
