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
    // A step is a cut, a jump from one shot to the next rather than motion, when it pops as the camera's source changes
    // (a framing handing the view back to the seat's own camera), or when it is beyond what any camera moves through:
    // these many metres or degrees a second. Rates are taken within a shot, never across a cut.
    private const double CutSpeed = 100.0;
    private const double CutTurn = 1800.0;
    // Below this eye speed, in metres a second, the eye hovers and its travel has no heading to lead.
    private const double LeadSpeedFloor = 0.3;
    // An eye nearer the world's geometry than this, in metres, is a near miss: close enough that a wall fills the frame
    // or a lattice's bar passes the lens.
    private const float NearMiss = 0.3f;
    // The clearance plot's scale: room farther off than this reads the same to the eye.
    private const float ClearanceCeiling = 4f;
    private const int ListedSpans = 8;
    private static readonly byte[] Eye = [86, 150, 255, 255];
    private static readonly byte[] Look = [255, 196, 84, 255];
    private static readonly byte[] Pop = [255, 96, 84, 255];
    private static readonly byte[] Marked = [150, 220, 140, 255];
    private static readonly byte[] Cut = [235, 235, 235, 255];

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
    /// <param name="setting">The world's geometry and the shot's subjects, which add the eye's clearance, each subject's
    /// place in the frame, the plan's floor and the section; <see langword="null"/> judges the track alone.</param>
    /// <returns>The figures, one per line.</returns>
    /// <exception cref="InvalidDataException">The track holds fewer than three samples, or its seconds never advance.</exception>
    public static string Write(IReadOnlyList<MotionCameraSample> samples, string imagePath, string title, MotionShotSetting? setting = null) {
        if (samples.Count < 3) { throw new InvalidDataException(message: "a camera track needs at least three samples"); }
        if (!(samples[^1].Seconds > samples[0].Seconds)) { throw new InvalidDataException(message: "a camera track's seconds never advance"); }

        var shot = (setting ?? MotionShotSetting.Bare);
        var rates = Rates(samples: samples, setting: shot);
        var figures = Measure(rates: rates, samples: samples, setting: shot);
        var curves = new List<(string Name, IReadOnlyList<(byte[] Color, int Width, Func<Rate, float> Value)> Series, float Ceiling)> {
            ("eye speed, metres a second", [(Eye, 2, static rate => (float)rate.Speed)], float.NaN),
            ("eye acceleration, metres a second squared", [(Eye, 2, static rate => (float)rate.Acceleration)], float.NaN),
            ("eye jerk, metres a second cubed (how abruptly the acceleration changes)", [(Eye, 2, static rate => (float)rate.Jerk)], float.NaN),
            ("look turn rate, degrees a second", [(Look, 2, static rate => (float)rate.Turn)], float.NaN),
            ("look lead, degrees between where the eye looks and where it travels (blank while it hovers)", [(Look, 2, static rate => (float)rate.Lead)], 180f),
            ("eye height, metres", [(Eye, 2, static rate => rate.Height)], float.PositiveInfinity),
            ("field of view, degrees", [(Look, 2, static rate => (float)rate.FieldOfView)], float.NaN),
        };

        if (shot.Distance is not null) {
            curves.Add(item: ("eye clearance from the world's geometry, metres (below zero is inside it)", [(Eye, 2, static rate => rate.Clearance)], ClearanceCeiling));
        }
        for (var index = 0; (index < shot.Subjects.Count); index++) {
            var subject = index;

            curves.Add(item: ($"subject '{shot.Subjects[index].Name}' in the frame: across (yellow) and up (blue), -1 to 1 at the edges, blank behind the eye", [
                (Look, 2, rate => rate.Subjects[subject].X),
                (Eye, 2, rate => rate.Subjects[subject].Y),
            ], 1.5f));
        }

        var curveHeight = 130;
        var planHeight = 620;
        var sectionHeight = ((shot.Distance is null) ? 0 : 240);
        var height = (30 + ((curveHeight + 24) * curves.Count) + (planHeight + 24) + ((sectionHeight == 0) ? 0 : (sectionHeight + 24)) + 20 + (14 * (figures.Count + 1)));
        var image = new MotionImage(Width: MotionTrace.Width, Height: height, Rgba: new byte[(MotionTrace.Width * height * 4)]);

        image.Fill(color: MotionTrace.Background, left: 0, top: 0, width: MotionTrace.Width, height: height);
        image.DrawText(color: MotionTrace.Text, left: 8, top: 6, text: title, scale: 2);

        var top = 30;

        foreach (var (name, series, ceiling) in curves) {
            var cap = (float.IsNaN(f: ceiling) ? Ceiling(rates: rates, value: series[0].Value) : ceiling);

            MotionTrace.Curves(ceiling: cap, image: image, top: top, height: curveHeight, samples: rates, title: name, series: series);
            Ticks(image: image, rates: rates, top: (top + curveHeight + 2));
            top += (curveHeight + 24);
        }

        MotionShot.Plan(height: planHeight, image: image, samples: samples, setting: shot, speeds: [.. rates.Select(selector: static rate => rate.Speed)], top: top);
        top += (planHeight + 24);
        if (sectionHeight > 0) {
            MotionShot.Section(height: sectionHeight, image: image, samples: samples, setting: shot, top: top);
            top += (sectionHeight + 24);
        }

        top += 20;

        foreach (var figure in figures) {
            image.DrawText(color: MotionTrace.Text, left: 8, top: top, text: figure, scale: 1);
            top += 14;
        }

        MotionSheets.Write(image: image, path: imagePath);

        return string.Join(separator: "\n", values: figures);
    }

    // One sample's rates, taken between its neighbours within its shot; Pop marks a step far larger than the steps about
    // it, Cut a step that jumps to the next shot (its rates are taken from the new shot alone). Lead is NaN while the eye
    // moves too slowly to have a heading; Clearance is NaN where no world was read; each subject's place in the frame is
    // NaN behind the eye.
    private readonly record struct Rate(ulong Tick, double Seconds, double Speed, double Acceleration, double Jerk, double Turn, double FieldOfView, double Step, double TurnStep, bool Pop, bool Cut, string? Mark, double Lead, float Height, float Clearance, Vector2[] Subjects);

    private static Rate[] Rates(IReadOnlyList<MotionCameraSample> samples, MotionShotSetting setting) {
        var count = samples.Count;
        var velocity = new Vector3[count];
        var acceleration = new Vector3[count];
        var jerk = new double[count];
        var turn = new double[count];
        var step = new double[count];
        var turnStep = new double[count];
        var cuts = new bool[count];

        for (var index = 1; (index < count); index++) {
            var dt = Math.Max(val1: 1e-6, val2: (samples[index].Seconds - samples[index - 1].Seconds));

            step[index] = (Vector3.Distance(value1: samples[index].Eye, value2: samples[index - 1].Eye) / dt);
            turnStep[index] = (Degrees(a: samples[index - 1].Forward, b: samples[index].Forward) / dt);
        }
        for (var index = 1; (index < count); index++) {
            var popped = (Exceeds(floor: PopSpeedFloor, index: index, steps: step) || Exceeds(floor: PopTurnFloor, index: index, steps: turnStep));

            cuts[index] = ((step[index] > CutSpeed) || (turnStep[index] > CutTurn) || (popped && (samples[index].Source != samples[index - 1].Source)));
        }
        for (var index = 0; (index < count); index++) {
            var (before, after) = Neighbours(count: count, cuts: cuts, index: index);
            var span = Span(samples: samples, before: before, after: after);

            velocity[index] = ((samples[after].Eye - samples[before].Eye) / (float)span);
            turn[index] = (Degrees(a: samples[before].Forward, b: samples[after].Forward) / span);
        }
        for (var index = 0; (index < count); index++) {
            var (before, after) = Neighbours(count: count, cuts: cuts, index: index);

            acceleration[index] = ((velocity[after] - velocity[before]) / (float)Span(samples: samples, before: before, after: after));
        }
        for (var index = 0; (index < count); index++) {
            var (before, after) = Neighbours(count: count, cuts: cuts, index: index);

            jerk[index] = ((acceleration[after] - acceleration[before]).Length() / Span(samples: samples, before: before, after: after));
        }

        var rates = new Rate[count];

        for (var index = 0; (index < count); index++) {
            var pop = ((index > 0) && !cuts[index] && (
                Exceeds(floor: PopSpeedFloor, index: index, steps: step) ||
                Exceeds(floor: PopTurnFloor, index: index, steps: turnStep)
            ));

            var speed = velocity[index].Length();
            var subjects = new Vector2[setting.Subjects.Count];

            for (var subject = 0; (subject < subjects.Length); subject++) {
                subjects[subject] = ((MotionShot.ScreenOf(aspect: setting.Aspect, point: setting.Subjects[subject].At, sample: samples[index]) is { } place)
                    ? Vector2.Clamp(max: new Vector2(value: 1.5f), min: new Vector2(value: -1.5f), value1: place)
                    : new Vector2(value: float.NaN));
            }

            rates[index] = new Rate(
                Acceleration: acceleration[index].Length(),
                Clearance: ((setting.Distance?.Invoke(arg: samples[index].Eye)) ?? float.NaN),
                Cut: cuts[index],
                FieldOfView: double.RadiansToDegrees(radians: samples[index].FieldOfView),
                Height: samples[index].Eye.Y,
                Jerk: jerk[index],
                Lead: ((speed > LeadSpeedFloor) ? Degrees(a: (velocity[index] / speed), b: samples[index].Forward) : double.NaN),
                Mark: samples[index].Mark,
                Pop: pop,
                Seconds: samples[index].Seconds,
                Speed: speed,
                Step: step[index],
                Subjects: subjects,
                Tick: samples[index].Tick,
                Turn: turn[index],
                TurnStep: turnStep[index]
            );
        }

        return rates;
    }

    private static List<string> Measure(IReadOnlyList<MotionCameraSample> samples, Rate[] rates, MotionShotSetting setting) {
        var length = 0.0;

        for (var index = 1; (index < samples.Count); index++) {
            length += Vector3.Distance(value1: samples[index].Eye, value2: samples[index - 1].Eye);
        }

        var gaps = 0;

        for (var index = 1; (index < samples.Count); index++) {
            gaps += (int)(samples[index].Tick - samples[index - 1].Tick - 1);
        }

        var pops = rates.Where(predicate: static rate => rate.Pop).ToArray();
        var cuts = Enumerable.Range(start: 1, count: (rates.Length - 1)).Where(predicate: index => rates[index].Cut).ToArray();
        var figures = new List<string> {
            Text($"camera track: {samples.Count} frames over {(samples[^1].Seconds - samples[0].Seconds):0.00} s (ticks {samples[0].Tick}..{samples[^1].Tick}, {gaps} ticks unsampled), eye path {length:0.00} m"),
            Spread(name: "eye speed", unit: "m/s", rates: rates, value: static rate => rate.Speed),
            Spread(name: "eye acceleration", unit: "m/s2", rates: rates, value: static rate => rate.Acceleration),
            Spread(name: "eye jerk", unit: "m/s3", rates: rates, value: static rate => rate.Jerk),
            Spread(name: "look turn rate", unit: "deg/s", rates: rates, value: static rate => rate.Turn),
            Spread(name: "look lead", unit: "deg", rates: rates, value: static rate => rate.Lead),
            Text($"eye height: {rates.Min(selector: static rate => rate.Height):0.00}..{rates.Max(selector: static rate => rate.Height):0.00} m"),
            Text($"field of view: {rates.Min(selector: static rate => rate.FieldOfView):0.0}..{rates.Max(selector: static rate => rate.FieldOfView):0.0} deg"),
            Pacing(samples: samples),
            Text($"cuts (a jump to the next shot, as the camera's source changes or beyond {CutSpeed:0} m/s or {CutTurn:0} deg/s; no rate is taken across one): {cuts.Length}"),
        };

        foreach (var index in cuts) {
            figures.Add(item: Text($"  tick {rates[index].Tick} at {rates[index].Seconds:0.000} s: {samples[index - 1].Source ?? "camera"} to {samples[index].Source ?? "camera"}, the eye {Vector3.Distance(value1: samples[index].Eye, value2: samples[index - 1].Eye):0.00} m and the look {Degrees(a: samples[index - 1].Forward, b: samples[index].Forward):0.0} deg away{Near(rates: rates, tick: rates[index].Tick)}"));
        }

        figures.Add(item: Text($"pops (a step over {PopRatio:0.0}x the median of the {PopWindow * 2} about it, and over {PopSpeedFloor:0.0} m/s or {PopTurnFloor:0} deg/s): {pops.Length}"));

        foreach (var pop in pops.Take(count: ListedPops)) {
            figures.Add(item: Text($"  tick {pop.Tick} at {pop.Seconds:0.000} s: eye step {pop.Step:0.00} m/s, look step {pop.TurnStep:0.0} deg/s{Near(rates: rates, tick: pop.Tick)}"));
        }
        if (pops.Length > ListedPops) {
            figures.Add(item: Text($"  and {pops.Length - ListedPops} more"));
        }
        foreach (var rate in rates.Where(predicate: static rate => rate.Mark is not null)) {
            figures.Add(item: Text($"mark{((rate.Mark is { Length: > 0 } label) ? $" '{label}'" : string.Empty)} at tick {rate.Tick} ({rate.Seconds:0.000} s): eye {rate.Speed:0.00} m/s, look {rate.Turn:0.0} deg/s"));
        }
        if (setting.Distance is not null) {
            figures.AddRange(collection: Clearances(rates: rates, samples: samples, setting: setting));
        }
        for (var index = 0; (index < setting.Subjects.Count); index++) {
            figures.Add(item: Framing(index: index, name: setting.Subjects[index].Name, rates: rates));
        }

        return figures;
    }

    // The quartiles a reviewer reads a rate by, and its worst frame; frames the rate has no value at are left out.
    private static string Spread(string name, string unit, Rate[] rates, Func<Rate, double> value) {
        var values = rates.Select(selector: value).ToArray();
        var sorted = values.Where(predicate: static number => !double.IsNaN(d: number)).Order().ToArray();

        if (sorted.Length == 0) {
            return Text($"{name}: no frame has one");
        }

        var worst = Array.IndexOf(array: values, value: sorted[^1]);

        return Text($"{name}: median {OrderStatistics.Quantile(ascending: sorted, fraction: 0.5):0.00}, p95 {OrderStatistics.Quantile(ascending: sorted, fraction: 0.95):0.00}, max {sorted[^1]:0.00} {unit} at tick {rates[worst].Tick} ({rates[worst].Seconds:0.000} s)");
    }

    // The eye's least clearance, and each stretch it spent nearer the geometry than a near miss, named by the placement
    // it passed.
    private static IEnumerable<string> Clearances(IReadOnlyList<MotionCameraSample> samples, Rate[] rates, MotionShotSetting setting) {
        var read = rates.Where(predicate: static rate => !float.IsNaN(f: rate.Clearance)).ToArray();

        if (read.Length == 0) {
            yield return Text($"eye clearance: the world's field read nothing along the path");
            yield break;
        }

        var least = Array.IndexOf(array: rates, value: read.MinBy(keySelector: static rate => rate.Clearance));

        yield return Text($"eye clearance: least {rates[least].Clearance:0.00} m at tick {rates[least].Tick} ({rates[least].Seconds:0.000} s), {setting.Nearest?.Invoke(arg: samples[least].Eye) ?? "no placement named"}");

        var spans = new List<(int First, int Last, int Least)>();

        for (var index = 0; (index < rates.Length); index++) {
            if (!(rates[index].Clearance < NearMiss)) { continue; }
            if ((spans.Count > 0) && (spans[^1].Last == (index - 1))) {
                var span = spans[^1];

                spans[^1] = (span.First, index, ((rates[index].Clearance < rates[span.Least].Clearance) ? index : span.Least));
            } else {
                spans.Add(item: (index, index, index));
            }
        }

        yield return Text($"near misses (the eye within {NearMiss:0.00} m of geometry): {spans.Count}");

        foreach (var (first, last, nearest) in spans.Take(count: ListedSpans)) {
            yield return Text($"  {rates[first].Seconds:0.00}..{rates[last].Seconds:0.00} s (ticks {rates[first].Tick}..{rates[last].Tick}): least {rates[nearest].Clearance:0.00} m, {setting.Nearest?.Invoke(arg: samples[nearest].Eye) ?? "no placement named"}");
        }
        if (spans.Count > ListedSpans) {
            yield return Text($"  and {spans.Count - ListedSpans} more");
        }
    }

    // How long a subject stood in the frame, its longest unbroken stretch there, and where in the frame it sat meanwhile.
    private static string Framing(int index, string name, Rate[] rates) {
        var inside = rates.Select(selector: rate => ((MathF.Abs(x: rate.Subjects[index].X) <= 1f) && (MathF.Abs(x: rate.Subjects[index].Y) <= 1f))).ToArray();
        var framed = rates.Where(predicate: (rate, at) => inside[at]).ToArray();

        if (framed.Length == 0) {
            return Text($"subject '{name}': never in the frame");
        }

        var (longest, run, longestEnd) = (0, 0, 0);

        for (var at = 0; (at < inside.Length); at++) {
            run = (inside[at] ? (run + 1) : 0);
            if (run > longest) {
                (longest, longestEnd) = (run, at);
            }
        }

        var seconds = framed.Length * ((rates[^1].Seconds - rates[0].Seconds) / Math.Max(val1: 1, val2: (rates.Length - 1)));
        var across = framed.Select(selector: rate => (double)rate.Subjects[index].X).Order().ToArray();
        var up = framed.Select(selector: rate => (double)rate.Subjects[index].Y).Order().ToArray();
        var first = rates[(longestEnd - longest) + 1];

        return Text($"subject '{name}': in the frame {seconds:0.0} s, longest {(rates[longestEnd].Seconds - first.Seconds):0.0} s from {first.Seconds:0.0} s; while framed, across median {OrderStatistics.Quantile(ascending: across, fraction: 0.5):0.00} (spread {OrderStatistics.Quantile(ascending: across, fraction: 0.1):0.00}..{OrderStatistics.Quantile(ascending: across, fraction: 0.9):0.00}), up median {OrderStatistics.Quantile(ascending: up, fraction: 0.5):0.00} (spread {OrderStatistics.Quantile(ascending: up, fraction: 0.1):0.00}..{OrderStatistics.Quantile(ascending: up, fraction: 0.9):0.00})");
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

    // Under each plot: a red tick at every pop, a white one at every cut, a green one at every mark.
    private static void Ticks(MotionImage image, Rate[] rates, int top) {
        for (var index = 0; (index < rates.Length); index++) {
            if (!rates[index].Pop && !rates[index].Cut && (rates[index].Mark is null)) { continue; }

            var x = (60 + ((index * (MotionTrace.Width - 80)) / (rates.Length - 1)));

            image.Fill(color: (rates[index].Pop ? Pop : (rates[index].Cut ? Cut : Marked)), left: x, top: top, width: 2, height: 8);
        }
    }

    // A sample's neighbours within its shot: a cut at the sample or after it stops the reach there.
    private static (int Before, int After) Neighbours(int count, bool[] cuts, int index) => (
        (((index == 0) || cuts[index]) ? index : (index - 1)),
        ((((index + 1) >= count) || cuts[index + 1]) ? index : (index + 1))
    );
    private static double Span(IReadOnlyList<MotionCameraSample> samples, int before, int after) => Math.Max(val1: 1e-6, val2: (samples[after].Seconds - samples[before].Seconds));
    private static double Degrees(Vector3 a, Vector3 b) => double.RadiansToDegrees(radians: Math.Acos(d: Math.Clamp(value: Vector3.Dot(vector1: a, vector2: b), min: -1f, max: 1f)));
    private static Vector3 Vector(JsonElement element) => new(x: element[0].GetSingle(), y: element[1].GetSingle(), z: element[2].GetSingle());
    // A float the trace writes as its bits, so the reader sees exactly what the frame held.
    private static double Single(JsonElement sample, string name) => BitConverter.Int32BitsToSingle(value: unchecked((int)sample.GetProperty(propertyName: name).GetUInt32()));
    private static string Text(FormattableString text) => text.ToString(formatProvider: CultureInfo.InvariantCulture);
}
