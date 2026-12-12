using System.Globalization;

using Puck.Assets;

namespace Puck.Cli.Look;

/// <summary>
/// How far a still stands from its reference, in the display's own units: the pixels its edges sit from the reference's
/// and the levels of 255 its smooth regions read from the reference's. A pixel is an edge where the reference's luma
/// ranges at least <see cref="EdgeContrast"/> levels over the 3 by 3 pixels about it; there a difference of <c>e</c>
/// levels across a contrast of <c>c</c> is an edge sitting <c>e / c</c> of a pixel from its place, which is exact for
/// a step the display's own pixel filter resolved. Everywhere else the difference is the largest of the three
/// channels'. A pixel either pair of stills disagrees on by more than a level shows something that moves by itself or
/// has not converged, and is counted apart and left out of both readings.
/// </summary>
/// <param name="Pixels">The pixels compared.</param>
/// <param name="Unstable">The pixels left out because two stills of one configuration disagree on them.</param>
/// <param name="Edges">The stable pixels read as edges.</param>
/// <param name="EdgeMedian">The median place error of the edge pixels, in display pixels.</param>
/// <param name="EdgeNinetyFifth">The place error ninety-five in a hundred edge pixels stay within.</param>
/// <param name="EdgeNinetyNinth">The place error ninety-nine in a hundred edge pixels stay within.</param>
/// <param name="EdgesOver">The share of the edge pixels past the place bound the measure was taken at.</param>
/// <param name="Smooth">The stable pixels read as smooth.</param>
/// <param name="SmoothMedian">The median value error of the smooth pixels, in levels of 255.</param>
/// <param name="SmoothNinetyFifth">The value error ninety-five in a hundred smooth pixels stay within.</param>
/// <param name="SmoothNinetyNinth">The value error ninety-nine in a hundred smooth pixels stay within.</param>
/// <param name="SmoothOver">The share of the smooth pixels past the value bound the measure was taken at.</param>
public sealed record LookError(long Pixels, long Unstable, long Edges, double EdgeMedian, double EdgeNinetyFifth, double EdgeNinetyNinth, double EdgesOver,
    long Smooth, int SmoothMedian, int SmoothNinetyFifth, int SmoothNinetyNinth, double SmoothOver) {
    /// <summary>The luma range, in levels of 255, over a pixel's 3 by 3 neighbourhood at which the pixel reads as an
    /// edge: sixteen, about a sixteenth of the display's range.</summary>
    public const int EdgeContrast = 16;
    /// <summary>The place error the edge histogram stops at, in pixels: past it a pixel shows other content, not a
    /// displaced edge.</summary>
    public const int PlaceLimit = 8;
    // The edge histogram's bins a pixel.
    private const int PlaceSteps = 64;

    /// <summary>Returns the reading as one line.</summary>
    /// <returns>The edge share and place errors, the smooth value errors and the unstable share.</returns>
    public string Describe() => string.Create(provider: CultureInfo.InvariantCulture, handler:
        $"edges={Share(part: Edges, whole: (Pixels - Unstable)):0.0}% place p50={EdgeMedian:0.00}px p95={EdgeNinetyFifth:0.00}px p99={EdgeNinetyNinth:0.00}px over={(100.0 * EdgesOver):0.00}% | smooth value p50={SmoothMedian} p95={SmoothNinetyFifth} p99={SmoothNinetyNinth} levels over={(100.0 * SmoothOver):0.00}% | unstable={Share(part: Unstable, whole: Pixels):0.00}%");

    /// <summary>Measures a still against its reference.</summary>
    /// <param name="still">The still.</param>
    /// <param name="stillAgain">A second still of the same view under the same configuration.</param>
    /// <param name="reference">The reference still.</param>
    /// <param name="referenceAgain">A second reference still.</param>
    /// <param name="placeBound">The place error, in pixels, past which an edge pixel counts as over.</param>
    /// <param name="valueBound">The value error, in levels, past which a smooth pixel counts as over.</param>
    /// <param name="map">The error as a picture of the stills' size, RGBA: red an edge's place error up to a pixel, green
    /// a smooth pixel's value error up to eight levels, blue an unstable pixel.</param>
    /// <returns>The reading.</returns>
    /// <exception cref="ArgumentException">The four stills do not share one size.</exception>
    public static LookError Measure(PngImage still, PngImage stillAgain, PngImage reference, PngImage referenceAgain, float placeBound, int valueBound, out byte[] map) {
        var (width, height) = (still.Width, still.Height);

        if ((stillAgain.Width != width) || (reference.Width != width) || (referenceAgain.Width != width) ||
            (stillAgain.Height != height) || (reference.Height != height) || (referenceAgain.Height != height)) {
            throw new ArgumentException(message: "the stills and their references must share one size.");
        }
        var (a, a2, r, r2) = (still.RgbaPixels, stillAgain.RgbaPixels, reference.RgbaPixels, referenceAgain.RgbaPixels);
        var luma = new float[width * height];

        for (var pixel = 0; (pixel < luma.Length); pixel++) { luma[pixel] = Luma(rgba: r, at: (pixel * 4)); }
        var places = new long[(PlaceLimit * PlaceSteps) + 1];
        var values = new long[256];
        long unstable = 0, edges = 0, smooth = 0, edgesOver = 0, smoothOver = 0;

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

                if (contrast >= EdgeContrast) {
                    var place = (MathF.Abs(x: (Luma(rgba: a, at: at) - luma[(y * width) + x])) / contrast);

                    edges++;
                    if (place > placeBound) { edgesOver++; }
                    places[Math.Min(val1: (places.Length - 1), val2: (int)(place * PlaceSteps))]++;
                    map[at] = (byte)Math.Min(val1: 255f, val2: (place * 255f));
                } else {
                    var value = Channels(left: a, right: r, at: at);

                    smooth++;
                    if (value > valueBound) { smoothOver++; }
                    values[value]++;
                    map[at + 1] = (byte)Math.Min(val1: 255, val2: (value * 32));
                }
            }
        }

        return new LookError(
            Pixels: luma.Length, Unstable: unstable,
            Edges: edges,
            EdgeMedian: (Quantile(counts: places, total: edges, share: 0.50) / (double)PlaceSteps),
            EdgeNinetyFifth: (Quantile(counts: places, total: edges, share: 0.95) / (double)PlaceSteps),
            EdgeNinetyNinth: (Quantile(counts: places, total: edges, share: 0.99) / (double)PlaceSteps),
            EdgesOver: ((edges > 0) ? (edgesOver / (double)edges) : 0.0),
            Smooth: smooth,
            SmoothMedian: Quantile(counts: values, total: smooth, share: 0.50),
            SmoothNinetyFifth: Quantile(counts: values, total: smooth, share: 0.95),
            SmoothNinetyNinth: Quantile(counts: values, total: smooth, share: 0.99),
            SmoothOver: ((smooth > 0) ? (smoothOver / (double)smooth) : 0.0));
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
