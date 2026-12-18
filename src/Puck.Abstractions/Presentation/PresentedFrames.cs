using System.Globalization;
using System.Text;

namespace Puck.Abstractions.Presentation;

/// <summary>How a capture reads the render chain's frames.</summary>
public enum FrameCaptureMode : byte {
    /// <summary>A still: the capture holds presentation from the frame it is armed in until it is served, the renderer
    /// keeps rendering that held frame with no presentation time passing, and temporal views settle or converge over the
    /// held renders before one is read back. Clean and repeatable, and blind to what changes from frame to frame.</summary>
    Settled,
    /// <summary>What the display showed: the capture holds nothing and settles nothing, and reads back each frame the
    /// render chain presents while it is armed, as composed for the display that frame, with the frame's jitter,
    /// temporal history and motion. Shows flicker, ghosting and trails that a settled capture hides.</summary>
    Presented,
}
/// <summary>A rectangle of a captured frame a presented burst measures its frame-to-frame change over, in fractions of
/// the frame's width and height with the origin at the top left, as <c>view.annotate</c> measures its outlines.</summary>
/// <param name="X">The left edge, in [0, 1).</param>
/// <param name="Y">The top edge, in [0, 1).</param>
/// <param name="Width">The width, in (0, 1 - <paramref name="X"/>].</param>
/// <param name="Height">The height, in (0, 1 - <paramref name="Y"/>].</param>
public sealed record FrameCaptureRegion(double X, double Y, double Width, double Height) {
    /// <summary>Returns why a rectangle is not a region of a frame, or <see langword="null"/> when it is one.</summary>
    /// <param name="x">The left edge, as a fraction of the frame's width.</param>
    /// <param name="y">The top edge, as a fraction of the frame's height.</param>
    /// <param name="width">The width, as a fraction of the frame's width.</param>
    /// <param name="height">The height, as a fraction of the frame's height.</param>
    /// <returns>The reason, or <see langword="null"/>.</returns>
    public static string? RefusalOf(double x, double y, double width, double height) => ((
        double.IsFinite(d: x) && double.IsFinite(d: y) && double.IsFinite(d: width) && double.IsFinite(d: height) &&
        (x >= 0d) && (y >= 0d) && (width > 0d) && (height > 0d) && ((x + width) <= 1d) && ((y + height) <= 1d))
        ? null
        : "a region is x y width height in fractions of the frame, each edge inside it (0 <= x, y; 0 < width <= 1 - x; 0 < height <= 1 - y)"
    );
    /// <summary>Returns the pixels the region covers in a frame of an extent: at least one pixel each way, inside the
    /// frame.</summary>
    /// <param name="width">The frame's width, in pixels.</param>
    /// <param name="height">The frame's height, in pixels.</param>
    /// <returns>The covered rectangle's left, top, width and height, in pixels.</returns>
    public (int Left, int Top, int Width, int Height) PixelsOf(int width, int height) {
        var left = Math.Clamp(value: ((int)Math.Floor(d: (X * width))), min: 0, max: Math.Max(val1: (width - 1), val2: 0));
        var top = Math.Clamp(value: ((int)Math.Floor(d: (Y * height))), min: 0, max: Math.Max(val1: (height - 1), val2: 0));
        var right = Math.Clamp(value: ((int)Math.Ceiling(a: ((X + Width) * width))), min: (left + 1), max: width);
        var bottom = Math.Clamp(value: ((int)Math.Ceiling(a: ((Y + Height) * height))), min: (top + 1), max: height);

        return (left, top, (right - left), (bottom - top));
    }
    /// <inheritdoc/>
    public override string ToString() => string.Create(
        provider: CultureInfo.InvariantCulture,
        handler: $"{X:0.####} {Y:0.####} {Width:0.####} {Height:0.####}"
    );
}
/// <summary>How one presented frame differs from the one presented before it, over the burst's region or the whole
/// frame: the pixels whose red, green or blue differ at all, and the absolute change of their Rec. 709 luma, on the
/// 8-bit display values as they were read back (0 to 255).</summary>
/// <param name="Changed">The pixels whose red, green or blue value differs.</param>
/// <param name="Pixels">The pixels compared.</param>
/// <param name="MeanLumaDelta">The mean absolute luma change over every compared pixel.</param>
/// <param name="MaxLumaDelta">The largest absolute luma change of one pixel.</param>
public sealed record PresentedFrameDelta(long Changed, long Pixels, double MeanLumaDelta, double MaxLumaDelta) {
    /// <summary>Compares two RGBA8 frames of one extent over a region, or over the whole frame.</summary>
    /// <param name="previous">The earlier frame's pixels, four bytes a pixel, rows top to bottom.</param>
    /// <param name="current">The later frame's pixels, in the same layout.</param>
    /// <param name="width">The frames' width, in pixels.</param>
    /// <param name="height">The frames' height, in pixels.</param>
    /// <param name="region">The region compared, or <see langword="null"/> for the whole frame.</param>
    /// <returns>The difference.</returns>
    /// <exception cref="ArgumentException">A frame holds fewer than four bytes for each pixel of the extent.</exception>
    public static PresentedFrameDelta Of(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current, int width, int height, FrameCaptureRegion? region) {
        var bytes = ((((long)width) * height) * 4L);

        if ((previous.Length < bytes) || (current.Length < bytes)) {
            throw new ArgumentException(message: "Both frames must hold four bytes for each pixel of the extent.");
        }

        var (left, top, columns, rows) = (region?.PixelsOf(height: height, width: width) ?? (0, 0, width, height));
        var changed = 0L;
        var total = 0L;
        var maximum = 0;

        for (var row = top; (row < (top + rows)); row++) {
            var start = (((row * width) + left) * 4);
            var before = previous.Slice(length: (columns * 4), start: start);
            var after = current.Slice(length: (columns * 4), start: start);

            for (var offset = 0; (offset < before.Length); offset += 4) {
                var red = (after[offset] - before[offset]);
                var green = (after[(offset + 1)] - before[(offset + 1)]);
                var blue = (after[(offset + 2)] - before[(offset + 2)]);

                if ((red | green | blue) == 0) {
                    continue;
                }

                // Rec. 709 luma in units of 1/10000 of a display step.
                var luma = Math.Abs(value: (((2126 * red) + (7152 * green)) + (722 * blue)));

                changed++;
                total += luma;
                maximum = Math.Max(val1: maximum, val2: luma);
            }
        }

        var pixels = (((long)columns) * rows);

        return new PresentedFrameDelta(
            Changed: changed,
            MaxLumaDelta: (maximum / 10000d),
            MeanLumaDelta: ((total / 10000d) / pixels),
            Pixels: pixels
        );
    }
}
/// <summary>The mean display values of a presented frame over the burst's region or the whole frame: each channel's
/// 8-bit value as it was read back (0 to 255), the code an SDR display was sent. A grey card's middle patch, 18%
/// reflectance exposed to its own share of white, reads 118 in every channel (the sRGB code of 0.18).</summary>
/// <param name="Red">The mean red value.</param>
/// <param name="Green">The mean green value.</param>
/// <param name="Blue">The mean blue value.</param>
public sealed record PresentedFrameLevel(double Red, double Green, double Blue) {
    /// <summary>Measures an RGBA8 frame over a region, or over the whole frame.</summary>
    /// <param name="rgba">The frame's pixels, four bytes a pixel, rows top to bottom.</param>
    /// <param name="width">The frame's width, in pixels.</param>
    /// <param name="height">The frame's height, in pixels.</param>
    /// <param name="region">The region measured, or <see langword="null"/> for the whole frame.</param>
    /// <returns>The mean values.</returns>
    /// <exception cref="ArgumentException">The frame holds fewer than four bytes for each pixel of the extent.</exception>
    public static PresentedFrameLevel Of(ReadOnlySpan<byte> rgba, int width, int height, FrameCaptureRegion? region) {
        if (rgba.Length < ((((long)width) * height) * 4L)) {
            throw new ArgumentException(message: "The frame must hold four bytes for each pixel of the extent.");
        }

        var (left, top, columns, rows) = (region?.PixelsOf(height: height, width: width) ?? (0, 0, width, height));
        var (red, green, blue) = (0L, 0L, 0L);

        for (var row = top; (row < (top + rows)); row++) {
            var span = rgba.Slice(length: (columns * 4), start: (((row * width) + left) * 4));

            for (var offset = 0; (offset < span.Length); offset += 4) {
                red += span[offset];
                green += span[(offset + 1)];
                blue += span[(offset + 2)];
            }
        }

        var pixels = ((double)(((long)columns) * rows));

        return new PresentedFrameLevel(Blue: (blue / pixels), Green: (green / pixels), Red: (red / pixels));
    }
}
/// <summary>How far each pixel's luma ranged over a presented burst, over the burst's region or the whole frame: the
/// pixels whose largest and smallest 8-bit Rec. 709 luma across the burst's frames differ by more than each of
/// <see cref="Thresholds"/>. A still view under steady light ranges by nothing; shimmer that recurs on a cycle, which
/// frame-to-frame differences spread over many pairs, gathers here into one count a pixel and one map.</summary>
/// <param name="Frames">The frames measured: every frame of the first frame's extent.</param>
/// <param name="Pixels">The pixels measured in each frame.</param>
/// <param name="Over">The pixels ranging by more than each of <see cref="Thresholds"/>, in order.</param>
/// <param name="MapPath">The PNG of each pixel's range, four grey levels a luma step (a range of 64 or more is white),
/// or <see langword="null"/> when none was written.</param>
public sealed record PresentedFrameRange(int Frames, long Pixels, IReadOnlyList<long> Over, string? MapPath) {
    /// <summary>Gets the ranges, in 8-bit luma steps, a burst counts the pixels exceeding.</summary>
    public static IReadOnlyList<int> Thresholds { get; } = [4, 10, 20, 40];
}

/// <summary>Accumulates each pixel's smallest and largest luma over a presented burst's frames, in any order and from
/// any thread.</summary>
internal sealed class PresentedFrameRangeAccumulator {
    private readonly Lock m_gate = new();

    private byte[]? m_low;
    private byte[]? m_high;
    private int m_width;
    private int m_height;
    private int m_columns;
    private int m_rows;
    private int m_frames;

    /// <summary>Adds one RGBA8 frame; a frame of another extent than the first added is not measured.</summary>
    public void Add(ReadOnlySpan<byte> rgba, int width, int height, FrameCaptureRegion? region) {
        var (left, top, columns, rows) = (region?.PixelsOf(height: height, width: width) ?? (0, 0, width, height));
        var count = (columns * rows);
        var luma = System.Buffers.ArrayPool<byte>.Shared.Rent(minimumLength: count);

        try {
            for (var row = 0; (row < rows); row++) {
                var span = rgba.Slice(length: (columns * 4), start: ((((top + row) * width) + left) * 4));
                var line = luma.AsSpan(length: columns, start: (row * columns));

                for (var column = 0; (column < columns); column++) {
                    var offset = (column * 4);

                    // Rec. 709 luma of the display values, rounded to a display step.
                    line[column] = ((byte)(((((2126 * span[offset]) + (7152 * span[(offset + 1)])) + (722 * span[(offset + 2)])) + 5000) / 10000));
                }
            }

            lock (m_gate) {
                if (m_low is null) {
                    (m_width, m_height, m_columns, m_rows) = (width, height, columns, rows);
                    m_low = luma.AsSpan(length: count, start: 0).ToArray();
                    m_high = luma.AsSpan(length: count, start: 0).ToArray();
                    m_frames = 1;
                    return;
                }
                if ((width != m_width) || (height != m_height)) {
                    return;
                }

                var low = m_low.AsSpan();
                var high = m_high.AsSpan();
                var index = 0;

                for (; (index <= (count - System.Numerics.Vector<byte>.Count)); index += System.Numerics.Vector<byte>.Count) {
                    var value = new System.Numerics.Vector<byte>(values: luma.AsSpan(start: index));

                    System.Numerics.Vector.Min(left: new System.Numerics.Vector<byte>(values: low[index..]), right: value).CopyTo(destination: low[index..]);
                    System.Numerics.Vector.Max(left: new System.Numerics.Vector<byte>(values: high[index..]), right: value).CopyTo(destination: high[index..]);
                }
                for (; (index < count); index++) {
                    low[index] = Math.Min(val1: low[index], val2: luma[index]);
                    high[index] = Math.Max(val1: high[index], val2: luma[index]);
                }

                m_frames++;
            }
        } finally {
            System.Buffers.ArrayPool<byte>.Shared.Return(array: luma);
        }
    }
    /// <summary>Returns the burst's range, writing its map through an encoder when one is given; <see langword="null"/>
    /// when fewer than two frames were measured.</summary>
    public PresentedFrameRange? Finish(string mapPath, Action<string, byte[], int, int>? encode) {
        lock (m_gate) {
            if ((m_low is null) || (m_high is null) || (m_frames < 2)) {
                return null;
            }

            var thresholds = PresentedFrameRange.Thresholds;
            var over = new long[thresholds.Count];
            var map = ((encode is null) ? null : new byte[(m_low.Length * 4)]);

            for (var index = 0; (index < m_low.Length); index++) {
                var range = (m_high[index] - m_low[index]);

                for (var threshold = 0; (threshold < thresholds.Count); threshold++) {
                    over[threshold] += ((range > thresholds[threshold]) ? 1L : 0L);
                }
                if (map is not null) {
                    var grey = ((byte)Math.Min(val1: 255, val2: (range * 4)));

                    (map[(index * 4)], map[((index * 4) + 1)], map[((index * 4) + 2)], map[((index * 4) + 3)]) = (grey, grey, grey, 255);
                }
            }
            if (map is not null) {
                encode!(arg1: mapPath, arg2: map, arg3: m_columns, arg4: m_rows);
            }

            return new PresentedFrameRange(Frames: m_frames, MapPath: ((map is null) ? null : mapPath), Over: over, Pixels: m_low.Length);
        }
    }
}

/// <summary>One frame of a presented capture, as the display showed it.</summary>
/// <param name="Index">The frame's position in the burst, from zero.</param>
/// <param name="Path">The PNG the frame was written to.</param>
/// <param name="Presentation">The render chain's index of the frame the display presented: consecutive presentations
/// differ by one, so a gap names presentations the burst could not read.</param>
/// <param name="Rendered">The presentation the shown image was rendered on: equal to <paramref name="Presentation"/> when
/// the frame rendered it, earlier when the display showed an image standing from an earlier frame.</param>
/// <param name="Tick">The simulation tick the shown image was rendered from, or <see langword="null"/> when the renderer
/// names none.</param>
/// <param name="Width">The frame's width, in pixels.</param>
/// <param name="Height">The frame's height, in pixels.</param>
/// <param name="Delta">How the frame differs from the one before it, or <see langword="null"/> for the first frame and for
/// a frame of another extent than the one before it.</param>
/// <param name="Level">The frame's mean display values over the burst's region or the whole frame, or
/// <see langword="null"/> when none was measured.</param>
public sealed record PresentedFrame(int Index, string Path, long Presentation, long Rendered, ulong? Tick, int Width, int Height, PresentedFrameDelta? Delta, PresentedFrameLevel? Level = null);
/// <summary>Writes the report of a presented capture's frames: one line for the burst, one for each frame and one
/// summing the differences, the text <c>world.screenshot … presented</c> prints and <c>puck_capture_frame</c>
/// answers.</summary>
public static class PresentedFrameReport {
    /// <summary>Formats the report.</summary>
    /// <param name="frames">The frames, in order.</param>
    /// <param name="region">The region the differences measure, or <see langword="null"/> for the whole frame.</param>
    /// <param name="measurementStamp">The host's settled-state stamp (<see cref="Counting.MeasurementState.Stamp"/>)
    /// when the capture was taken, or <see langword="null"/> when none was recorded.</param>
    /// <param name="range">The burst's per-pixel luma range, or <see langword="null"/> when none was measured.</param>
    /// <param name="includePaths">Whether the caller keeps the files for the reader.</param>
    /// <returns>The report, lines separated by <c>\n</c>.</returns>
    public static string Format(IReadOnlyList<PresentedFrame> frames, FrameCaptureRegion? region, string? measurementStamp = null, PresentedFrameRange? range = null, bool includePaths = true) {
        ArgumentNullException.ThrowIfNull(argument: frames);

        var text = new StringBuilder();
        var culture = CultureInfo.InvariantCulture;
        var stampSuffix = (string.IsNullOrEmpty(value: measurementStamp) ? string.Empty : $", {measurementStamp}");

        if (frames.Count == 0) {
            return $"[capture: presented 0 frames{stampSuffix}]";
        }

        var first = frames[0];

        _ = text.Append(culture, $"[capture: presented {frames.Count} frame{((frames.Count == 1) ? "" : "s")} {first.Width}x{first.Height}{stampSuffix}, differences over {((region is null) ? "the whole frame" : $"region {region} ({DescribePixels(frame: first, region: region)})")}]");

        var gaps = 0L;
        var repeats = 0;
        var pairs = 0;
        var changedFrames = 0;
        var maximumChanged = 0L;
        var maximumMean = 0d;

        foreach (var frame in frames) {
            _ = text.Append(culture, $"\nframe {frame.Index} presentation {frame.Presentation} rendered {frame.Rendered} tick {(frame.Tick?.ToString(provider: culture) ?? "none")}");

            if (frame.Rendered < frame.Presentation) {
                repeats++;
                _ = text.Append(value: " (standing)");
            }
            if (frame.Delta is { } delta) {
                pairs++;
                changedFrames += ((delta.Changed > 0) ? 1 : 0);
                maximumChanged = Math.Max(val1: maximumChanged, val2: delta.Changed);
                maximumMean = Math.Max(val1: maximumMean, val2: delta.MeanLumaDelta);
                _ = text.Append(culture, $" changed {delta.Changed} px ({((100d * delta.Changed) / delta.Pixels):0.###}%) mean |dY| {delta.MeanLumaDelta:0.####} max |dY| {delta.MaxLumaDelta:0.##}");
            }
            if (frame.Level is { } level) {
                _ = text.Append(culture, $" level {level.Red:0.#}/{level.Green:0.#}/{level.Blue:0.#}");
            }
            if (frame.Index > 0) {
                gaps += Math.Max(val1: 0L, val2: ((frame.Presentation - frames[(frame.Index - 1)].Presentation) - 1L));
            }

            if (includePaths) { _ = text.Append(value: ' ').Append(value: frame.Path); }
        }

        _ = text.Append(handler: $"\n[capture: {pairs} pair{((pairs == 1) ? "" : "s")} compared, {changedFrames} changed, most changed {maximumChanged} px, largest mean |dY| {maximumMean:0.####}; {repeats} standing frame{((repeats == 1) ? "" : "s")}; {gaps} presentation{((gaps == 1) ? "" : "s")} skipped]", provider: culture);
        if (range is not null) {
            _ = text.Append(culture, $"\n[capture: luma range over {range.Frames} frames of {range.Pixels} px, more than {string.Join(separator: '/', values: PresentedFrameRange.Thresholds)}: {string.Join(separator: '/', values: range.Over)} px{((!includePaths || (range.MapPath is null)) ? "" : $"; map {range.MapPath}")}]");
        }

        return text.ToString();
    }

    private static string DescribePixels(FrameCaptureRegion region, PresentedFrame frame) {
        var (left, top, width, height) = region.PixelsOf(height: frame.Height, width: frame.Width);

        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"{width}x{height} px at {left},{top}");
    }
}
