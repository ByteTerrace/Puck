using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Puck.Maths;

namespace Puck.Cli.Motion;

/// <summary>One composed camera of a <c>puck.presentation.trace.v1</c> camera track (<c>world.view.trace</c>).</summary>
/// <param name="Tick">The simulation tick the frame presented.</param>
/// <param name="Seconds">The moment the frame shows, in seconds of the presentation clock from the track's first frame:
/// its tick and interpolation fraction, so a camera that moves evenly through the world reads evenly whenever the CPU
/// happened to compose the frame.</param>
/// <param name="FrameSeconds">The frame's own duration, in seconds: the presentation step it advanced by.</param>
/// <param name="Eye">The eye, world units.</param>
/// <param name="Forward">The unit look direction.</param>
/// <param name="FieldOfView">The vertical field of view, in radians.</param>
/// <param name="Mark">The label of the author's mark on this frame, an empty string for an unlabelled mark, or
/// <see langword="null"/> for none.</param>
/// <param name="Source">What placed the camera: the seat's own rig, a framing, a screen or a tabletop.</param>
public readonly record struct MotionCameraSample(ulong Tick, double Seconds, double FrameSeconds, Vector3 Eye, Vector3 Forward, float FieldOfView, string? Mark, string? Source);

/// <summary>
/// Measures and draws a camera track: how fast the eye moves, how hard it accelerates and how abrupt each change of
/// acceleration is, how fast the look turns, the field of view, and every pop (a step far larger than the steps around
/// it), so a camera move is judged by its figures as a player would see it, not by eye alone. Rates are taken between
/// each sample's neighbours over the presentation clock (each frame's tick and interpolation fraction), never over when
/// the CPU composed the frame, so composition jitter does not read as a jolt; the frames' own durations are reported
/// beside them as frame pacing.
/// </summary>
public static class MotionCameraTrack {
    /// <summary>The schema a camera track's file names.</summary>
    public const string Schema = "puck.presentation.trace.v1";

    // A step is a pop when it is this many times the median of the steps about it, and at least the floor (eye metres a
    // second, look degrees a second), so a hold's numerical noise never counts.
    private const double PopRatio = 2.5;
    private const double PopSpeedFloor = 0.5;
    private const double PopTurnFloor = 20.0;
    private const int PopWindow = 4;
    private const int ListedPops = 12;
    private static readonly byte[] Eye = [86, 150, 255, 255];
    private static readonly byte[] Look = [255, 196, 84, 255];
    private static readonly byte[] Pop = [255, 96, 84, 255];
    private static readonly byte[] Marked = [150, 220, 140, 255];

    /// <summary>Returns whether a file is a camera track: one JSON document naming <see cref="Schema"/>.</summary>
    /// <param name="path">The file's path.</param>
    /// <returns><see langword="true"/> for a camera track; <see langword="false"/> for anything else, a body-bones
    /// trace's one object per line included.</returns>
    public static bool IsTrack(string path) {
        try {
            using var document = JsonDocument.Parse(utf8Json: File.ReadAllBytes(path: path));

            return ((document.RootElement.ValueKind == JsonValueKind.Object) &&
                document.RootElement.TryGetProperty(propertyName: "schema", value: out var schema) &&
                (schema.GetString() == Schema));
        } catch (JsonException) {
            return false;
        }
    }

    /// <summary>Reads a camera track's composed cameras, in tick order, skipping frames that composed none.</summary>
    /// <param name="path">The track's path.</param>
    /// <returns>The samples.</returns>
    /// <exception cref="InvalidDataException">The file is not a <see cref="Schema"/> document.</exception>
    public static IReadOnlyList<MotionCameraSample> Read(string path) {
        using var document = JsonDocument.Parse(utf8Json: File.ReadAllBytes(path: path));
        var root = document.RootElement;

        if (!root.TryGetProperty(propertyName: "schema", value: out var schema) || (schema.GetString() != Schema)) {
            throw new InvalidDataException(message: $"not a {Schema} document");
        }

        var frames = new List<(ulong Tick, double Shown, double Clock, double Step, JsonElement Camera, string? Mark)>();

        foreach (var sample in root.GetProperty(propertyName: "samples").EnumerateArray()) {
            if (!sample.TryGetProperty(propertyName: "camera", value: out var camera) || (camera.ValueKind != JsonValueKind.Object)) {
                continue;
            }

            var tick = sample.GetProperty(propertyName: "tick").GetUInt64();

            frames.Add(item: (
                Tick: tick,
                Shown: (tick + Single(sample: sample, name: "alphaBits")),
                Clock: Single(sample: sample, name: "timeBits"),
                Step: Single(sample: sample, name: "deltaBits"),
                Camera: camera.Clone(),
                Mark: ((sample.TryGetProperty(propertyName: "mark", value: out var mark) && (mark.ValueKind == JsonValueKind.String)) ? mark.GetString() : null)
            ));
        }

        frames.Sort(comparison: static (a, b) => a.Shown.CompareTo(value: b.Shown));

        if (frames.Count == 0) {
            return [];
        }

        // The seconds one tick lasts, read from the presentation clock across the track, so the frame each tick and
        // fraction shows is placed in seconds without trusting the clock's float to stay fine over a long session.
        var ticks = (frames[^1].Shown - frames[0].Shown);
        var tickSeconds = ((ticks > 0.0) ? ((frames[^1].Clock - frames[0].Clock) / ticks) : 0.0);

        return [.. frames.Select(selector: frame => new MotionCameraSample(
            Eye: Vector(element: frame.Camera.GetProperty(propertyName: "eye")),
            FieldOfView: frame.Camera.GetProperty(propertyName: "fieldOfView").GetSingle(),
            Forward: Vector3.Normalize(value: Vector(element: frame.Camera.GetProperty(propertyName: "forward"))),
            FrameSeconds: frame.Step,
            Mark: frame.Mark,
            Seconds: ((frame.Shown - frames[0].Shown) * tickSeconds),
            Source: (frame.Camera.TryGetProperty(propertyName: "source", value: out var source) ? source.GetString() : null),
            Tick: frame.Tick
        ))];
    }

    /// <summary>Draws a camera track to a PNG and returns its measured figures, one per line.</summary>
    /// <param name="samples">The track, at least three samples in tick order.</param>
    /// <param name="imagePath">The PNG to write.</param>
    /// <param name="title">The first line drawn over the image.</param>
    /// <returns>The figures, one per line.</returns>
    /// <exception cref="InvalidDataException">The track holds fewer than three samples, or its seconds never advance.</exception>
    public static string Write(IReadOnlyList<MotionCameraSample> samples, string imagePath, string title) {
        if (samples.Count < 3) { throw new InvalidDataException(message: "a camera track needs at least three samples"); }
        if (!(samples[^1].Seconds > samples[0].Seconds)) { throw new InvalidDataException(message: "a camera track's seconds never advance"); }

        var rates = Rates(samples: samples);
        var figures = Measure(rates: rates, samples: samples);
        var curveHeight = 130;
        var plots = 5;
        var height = (30 + ((curveHeight + 24) * plots) + 20 + (14 * (figures.Count + 1)));
        var image = new MotionImage(Width: MotionTrace.Width, Height: height, Rgba: new byte[(MotionTrace.Width * height * 4)]);

        image.Fill(color: MotionTrace.Background, left: 0, top: 0, width: MotionTrace.Width, height: height);
        image.DrawText(color: MotionTrace.Text, left: 8, top: 6, text: title, scale: 2);

        var top = 30;

        foreach (var (name, color, value) in new (string, byte[], Func<Rate, float>)[] {
            ("eye speed, metres a second", Eye, static rate => (float)rate.Speed),
            ("eye acceleration, metres a second squared", Eye, static rate => (float)rate.Acceleration),
            ("eye jerk, metres a second cubed (how abruptly the acceleration changes)", Eye, static rate => (float)rate.Jerk),
            ("look turn rate, degrees a second", Look, static rate => (float)rate.Turn),
            ("field of view, degrees", Look, static rate => (float)rate.FieldOfView),
        }) {
            MotionTrace.Curves(ceiling: Ceiling(rates: rates, value: value), image: image, top: top, height: curveHeight, samples: rates, title: name, series: [(color, 2, value)]);
            Ticks(image: image, rates: rates, top: (top + curveHeight + 2));
            top += (curveHeight + 24);
        }

        top += 20;

        foreach (var figure in figures) {
            image.DrawText(color: MotionTrace.Text, left: 8, top: top, text: figure, scale: 1);
            top += 14;
        }

        MotionSheets.Write(image: image, path: imagePath);

        return string.Join(separator: "\n", values: figures);
    }

    // One sample's rates, taken between its neighbours; Pop marks a step far larger than the steps about it.
    private readonly record struct Rate(ulong Tick, double Seconds, double Speed, double Acceleration, double Jerk, double Turn, double FieldOfView, double Step, double TurnStep, bool Pop, string? Mark);

    private static Rate[] Rates(IReadOnlyList<MotionCameraSample> samples) {
        var count = samples.Count;
        var velocity = new Vector3[count];
        var acceleration = new Vector3[count];
        var jerk = new double[count];
        var turn = new double[count];
        var step = new double[count];
        var turnStep = new double[count];

        for (var index = 0; (index < count); index++) {
            var (before, after) = Neighbours(count: count, index: index);
            var span = Span(samples: samples, before: before, after: after);

            velocity[index] = ((samples[after].Eye - samples[before].Eye) / (float)span);
            turn[index] = (Degrees(a: samples[before].Forward, b: samples[after].Forward) / span);
            if (index > 0) {
                var dt = Math.Max(val1: 1e-6, val2: (samples[index].Seconds - samples[index - 1].Seconds));

                step[index] = (Vector3.Distance(value1: samples[index].Eye, value2: samples[index - 1].Eye) / dt);
                turnStep[index] = (Degrees(a: samples[index - 1].Forward, b: samples[index].Forward) / dt);
            }
        }
        for (var index = 0; (index < count); index++) {
            var (before, after) = Neighbours(count: count, index: index);

            acceleration[index] = ((velocity[after] - velocity[before]) / (float)Span(samples: samples, before: before, after: after));
        }
        for (var index = 0; (index < count); index++) {
            var (before, after) = Neighbours(count: count, index: index);

            jerk[index] = ((acceleration[after] - acceleration[before]).Length() / Span(samples: samples, before: before, after: after));
        }

        var rates = new Rate[count];

        for (var index = 0; (index < count); index++) {
            var pop = ((index > 0) && (
                Exceeds(floor: PopSpeedFloor, index: index, steps: step) ||
                Exceeds(floor: PopTurnFloor, index: index, steps: turnStep)
            ));

            rates[index] = new Rate(
                Acceleration: acceleration[index].Length(),
                FieldOfView: double.RadiansToDegrees(radians: samples[index].FieldOfView),
                Jerk: jerk[index],
                Mark: samples[index].Mark,
                Pop: pop,
                Seconds: samples[index].Seconds,
                Speed: velocity[index].Length(),
                Step: step[index],
                Tick: samples[index].Tick,
                Turn: turn[index],
                TurnStep: turnStep[index]
            );
        }

        return rates;
    }

    private static List<string> Measure(IReadOnlyList<MotionCameraSample> samples, Rate[] rates) {
        var length = 0.0;

        for (var index = 1; (index < samples.Count); index++) {
            length += Vector3.Distance(value1: samples[index].Eye, value2: samples[index - 1].Eye);
        }

        var gaps = 0;

        for (var index = 1; (index < samples.Count); index++) {
            gaps += (int)(samples[index].Tick - samples[index - 1].Tick - 1);
        }

        var pops = rates.Where(predicate: static rate => rate.Pop).ToArray();
        var figures = new List<string> {
            Text($"camera track: {samples.Count} frames over {(samples[^1].Seconds - samples[0].Seconds):0.00} s (ticks {samples[0].Tick}..{samples[^1].Tick}, {gaps} ticks unsampled), eye path {length:0.00} m"),
            Spread(name: "eye speed", unit: "m/s", rates: rates, value: static rate => rate.Speed),
            Spread(name: "eye acceleration", unit: "m/s2", rates: rates, value: static rate => rate.Acceleration),
            Spread(name: "eye jerk", unit: "m/s3", rates: rates, value: static rate => rate.Jerk),
            Spread(name: "look turn rate", unit: "deg/s", rates: rates, value: static rate => rate.Turn),
            Text($"field of view: {rates.Min(selector: static rate => rate.FieldOfView):0.0}..{rates.Max(selector: static rate => rate.FieldOfView):0.0} deg"),
            Pacing(samples: samples),
            Text($"pops (a step over {PopRatio:0.0}x the median of the {PopWindow * 2} about it, and over {PopSpeedFloor:0.0} m/s or {PopTurnFloor:0} deg/s): {pops.Length}"),
        };

        foreach (var pop in pops.Take(count: ListedPops)) {
            figures.Add(item: Text($"  tick {pop.Tick} at {pop.Seconds:0.000} s: eye step {pop.Step:0.00} m/s, look step {pop.TurnStep:0.0} deg/s{Near(rates: rates, tick: pop.Tick)}"));
        }
        if (pops.Length > ListedPops) {
            figures.Add(item: Text($"  and {pops.Length - ListedPops} more"));
        }
        foreach (var rate in rates.Where(predicate: static rate => rate.Mark is not null)) {
            figures.Add(item: Text($"mark{((rate.Mark is { Length: > 0 } label) ? $" '{label}'" : string.Empty)} at tick {rate.Tick} ({rate.Seconds:0.000} s): eye {rate.Speed:0.00} m/s, look {rate.Turn:0.0} deg/s"));
        }

        return figures;
    }

    // The quartiles a reviewer reads a rate by, and its worst frame.
    private static string Spread(string name, string unit, Rate[] rates, Func<Rate, double> value) {
        var values = rates.Select(selector: value).ToArray();
        var sorted = values.Order().ToArray();
        var worst = Array.IndexOf(array: values, value: sorted[^1]);

        return Text($"{name}: median {OrderStatistics.Quantile(ascending: sorted, fraction: 0.5):0.00}, p95 {OrderStatistics.Quantile(ascending: sorted, fraction: 0.95):0.00}, max {sorted[^1]:0.00} {unit} at tick {rates[worst].Tick} ({rates[worst].Seconds:0.000} s)");
    }

    // The frames' own durations: the median, and every frame that ran half again as long (a display refresh missed).
    private static string Pacing(IReadOnlyList<MotionCameraSample> samples) {
        var steps = samples.Select(selector: static sample => sample.FrameSeconds).Order().ToArray();
        var median = OrderStatistics.Quantile(ascending: steps, fraction: 0.5);
        var slow = steps.Count(predicate: step => (step > (1.5 * median)));

        return Text($"frame pacing (one frame a tick): median {median * 1000.0:0.0} ms, {slow} frames over {median * 1500.0:0.0} ms, longest {steps[^1] * 1000.0:0.0} ms");
    }

    // A plot's scale: half again the 98th percentile, so a pop is clipped and the move's shape stays readable.
    private static float Ceiling(Rate[] rates, Func<Rate, float> value) {
        var sorted = rates.Select(selector: value).Order().ToArray();

        return MathF.Max(x: 0.05f, y: (1.5f * OrderStatistics.Quantile(ascending: sorted, fraction: 0.98)));
    }

    // The nearest mark at or before a tick, so a pop reads against the beat the author named.
    private static string Near(Rate[] rates, ulong tick) {
        var mark = rates.LastOrDefault(predicate: rate => ((rate.Mark is not null) && (rate.Tick <= tick)));

        return ((mark.Mark is null) ? string.Empty : $" ({tick - mark.Tick} ticks after mark{((mark.Mark is { Length: > 0 } label) ? $" '{label}'" : string.Empty)})");
    }

    // A step against the median of the steps about it.
    private static bool Exceeds(double[] steps, int index, double floor) {
        var about = new List<double>(capacity: (PopWindow * 2));

        for (var offset = -PopWindow; (offset <= PopWindow); offset++) {
            var other = (index + offset);

            if ((offset != 0) && (other > 0) && (other < steps.Length)) {
                about.Add(item: steps[other]);
            }
        }
        if (about.Count == 0) {
            return false;
        }

        about.Sort();

        return ((steps[index] > floor) && (steps[index] > (PopRatio * OrderStatistics.Quantile(ascending: about.ToArray(), fraction: 0.5))));
    }

    // Under each plot: a red tick at every pop, a green one at every mark.
    private static void Ticks(MotionImage image, Rate[] rates, int top) {
        for (var index = 0; (index < rates.Length); index++) {
            if (!rates[index].Pop && (rates[index].Mark is null)) { continue; }

            var x = (60 + ((index * (MotionTrace.Width - 80)) / (rates.Length - 1)));

            image.Fill(color: (rates[index].Pop ? Pop : Marked), left: x, top: top, width: 2, height: 8);
        }
    }

    private static (int Before, int After) Neighbours(int count, int index) => (Math.Max(val1: 0, val2: (index - 1)), Math.Min(val1: (count - 1), val2: (index + 1)));
    private static double Span(IReadOnlyList<MotionCameraSample> samples, int before, int after) => Math.Max(val1: 1e-6, val2: (samples[after].Seconds - samples[before].Seconds));
    private static double Degrees(Vector3 a, Vector3 b) => double.RadiansToDegrees(radians: Math.Acos(d: Math.Clamp(value: Vector3.Dot(vector1: a, vector2: b), min: -1f, max: 1f)));
    private static Vector3 Vector(JsonElement element) => new(x: element[0].GetSingle(), y: element[1].GetSingle(), z: element[2].GetSingle());
    // A float the trace writes as its bits, so the reader sees exactly what the frame held.
    private static double Single(JsonElement sample, string name) => BitConverter.Int32BitsToSingle(value: unchecked((int)sample.GetProperty(propertyName: name).GetUInt32()));
    private static string Text(FormattableString text) => text.ToString(formatProvider: CultureInfo.InvariantCulture);
}
