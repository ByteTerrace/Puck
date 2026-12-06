using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace Puck.Cli.Motion;

/// <summary>The running counts a <c>puck.body.trace.v1</c> line carries from the body's contact phase, totals over its
/// life that a reader differences between two lines.</summary>
/// <param name="StepUps">The risers stepped up.</param>
/// <param name="StepRefusals">The step-ups refused.</param>
/// <param name="Snaps">The snaps down onto ground.</param>
/// <param name="Leaves">The times the body left the ground.</param>
/// <param name="Landings">The times it landed.</param>
/// <param name="SlopeRefusals">The driven steps pressed against a face too steep to stand on.</param>
/// <param name="Stuck">How long its current stall has run, seconds: driven steps that moved it no further than the
/// stuck displacement; zero while it moves.</param>
/// <param name="Penetration">The deepest a solve has left it in a surface, metres.</param>
public readonly record struct MotionBodyCounts(long StepUps, long StepRefusals, long Snaps, long Leaves, long Landings, long SlopeRefusals, float Stuck, float Penetration);
/// <summary>One line of a <c>puck.body.trace.v1</c> trace (<c>body.trace</c>): a body's motion at one tick.</summary>
/// <param name="Tick">The tick it was read at.</param>
/// <param name="Rate">The simulation rate, ticks a second.</param>
/// <param name="Position">The body's foot point, world metres.</param>
/// <param name="Shown">Where it is drawn, world metres.</param>
/// <param name="Grounded">Whether it ended the tick on ground.</param>
/// <param name="Line">Its ground line's kind (<c>None</c>, <c>Closing</c>, <c>Eased</c>, <c>Pitched</c>, <c>Last</c>).</param>
/// <param name="KitSpeed">Its kit's walking speed, metres a second.</param>
/// <param name="Counts">Its contact phase's running counts.</param>
public sealed record MotionBodySample(ulong Tick, int Rate, Vector3 Position, Vector3 Shown, bool Grounded, string Line, float KitSpeed, MotionBodyCounts Counts);
/// <summary>A moment of a body trace a reader should look at: the tick, where the body stood and what happened.</summary>
/// <param name="Tick">The tick.</param>
/// <param name="At">Where the body stood, world metres.</param>
/// <param name="What">What happened, in words.</param>
public readonly record struct MotionBodyEvent(ulong Tick, Vector3 At, string What);

/// <summary>
/// Measures and draws a <c>body.trace</c> trace: the speeds a body moved at tick by tick (across up, along its path, and
/// along the path it is drawn on), its height and where it is drawn, its path from above, and the moments worth a look,
/// found by the trace alone, with no claim to author. A pop is a grounded tick whose drawn speed along its path or whose
/// speed across up stands apart from both neighbours while they agree, which a stumble, a hitch at an edge or a catch-up
/// of the drawn body shows as; a blip is an airborne run of a tick or two in a grounded walk; a refusal, a stall, a leave
/// and a deeper penetration are the body's own witnesses moving. Every figure is per second over each tick's own length,
/// so it reads the same at any rate.
/// </summary>
public static class MotionBodyTrace {
    /// <summary>The schema a body trace's lines carry.</summary>
    public const string Schema = "puck.body.trace.v1";
    // A pop stands apart from both neighbours by this share of their mean and at least PopFloor metres a second, while
    // they agree within PopAgreement of it: a single tick out of step, not a change of pace.
    private const float PopShare = 0.08f;
    private const float PopFloor = 0.25f;
    private const float PopAgreement = 0.04f;
    // The longest airborne run, in ticks, that counts as a blip rather than a fall or a jump.
    private const int BlipTicks = 2;
    // The events listed in the figures at most, each kind; the rest are counted.
    private const int Listed = 8;
    private static readonly byte[] Planar = [86, 150, 255, 255];
    private static readonly byte[] Path = [200, 202, 210, 255];
    private static readonly byte[] Drawn = [255, 196, 64, 255];
    private static readonly byte[] Body = [86, 150, 255, 255];
    private static readonly byte[] Event = [255, 96, 84, 255];

    /// <summary>Returns whether a file is a body trace: its first line carries <see cref="Schema"/>.</summary>
    /// <param name="path">The file's path.</param>
    /// <returns><see langword="true"/> for a body trace.</returns>
    public static bool IsTrace(string path) =>
        (File.ReadLines(path: path).FirstOrDefault(predicate: static line => !string.IsNullOrWhiteSpace(value: line)) is { } first) &&
        first.Contains(value: Schema, comparisonType: StringComparison.Ordinal);
    /// <summary>Reads a body trace, one JSON object per line.</summary>
    /// <param name="path">The trace's path.</param>
    /// <returns>The samples in file order.</returns>
    /// <exception cref="InvalidDataException">A line is not a <see cref="Schema"/> object.</exception>
    public static IReadOnlyList<MotionBodySample> Read(string path) {
        var samples = new List<MotionBodySample>();

        foreach (var line in File.ReadLines(path: path)) {
            if (string.IsNullOrWhiteSpace(value: line)) { continue; }

            using var document = JsonDocument.Parse(json: line);
            var root = document.RootElement;

            if (!root.TryGetProperty(propertyName: "schema", value: out var schema) || (schema.GetString() != Schema)) {
                throw new InvalidDataException(message: $"a line is not a {Schema} object");
            }

            var kinematics = root.GetProperty(propertyName: "kinematics");

            samples.Add(item: new MotionBodySample(
                Tick: root.GetProperty(propertyName: "tick").GetUInt64(),
                Rate: root.GetProperty(propertyName: "rate").GetInt32(),
                Position: Vector(element: root.GetProperty(propertyName: "position")),
                Shown: Vector(element: root.GetProperty(propertyName: "shown")),
                Grounded: root.GetProperty(propertyName: "grounded").GetBoolean(),
                Line: root.GetProperty(propertyName: "line").GetProperty(propertyName: "kind").GetString() ?? "None",
                KitSpeed: root.GetProperty(propertyName: "kit").GetProperty(propertyName: "speed").GetSingle(),
                Counts: new MotionBodyCounts(
                    StepUps: kinematics.GetProperty(propertyName: "stepUps").GetInt64(),
                    StepRefusals: kinematics.GetProperty(propertyName: "stepRefusals").GetInt64(),
                    Snaps: kinematics.GetProperty(propertyName: "snaps").GetInt64(),
                    Leaves: kinematics.GetProperty(propertyName: "leaves").GetInt64(),
                    Landings: kinematics.GetProperty(propertyName: "landings").GetInt64(),
                    SlopeRefusals: kinematics.GetProperty(propertyName: "slopeRefusals").GetInt64(),
                    Stuck: kinematics.GetProperty(propertyName: "stuck").GetSingle(),
                    Penetration: kinematics.GetProperty(propertyName: "penetration").GetSingle()
                )
            ));
        }

        return samples;

        static Vector3 Vector(JsonElement element) => new(x: element[0].GetSingle(), y: element[1].GetSingle(), z: element[2].GetSingle());
    }

    // One tick's motion, from the sample before it: metres a second over the tick's own length.
    private readonly record struct Step(MotionBodySample Sample, float Planar, float Path, float Drawn, bool Walked);

    private static Step[] Steps(IReadOnlyList<MotionBodySample> samples) {
        var steps = new Step[samples.Count - 1];

        for (var index = 1; (index < samples.Count); index++) {
            var (before, after) = (samples[index - 1], samples[index]);
            var seconds = (MathF.Max(x: 1f, y: (after.Tick - before.Tick)) / MathF.Max(x: 1f, y: after.Rate));
            var moved = (after.Position - before.Position);
            var across = MathF.Sqrt(x: ((moved.X * moved.X) + (moved.Z * moved.Z)));
            var drawnRise = (after.Shown.Y - before.Shown.Y);

            steps[index - 1] = new Step(
                Sample: after,
                Planar: (across / seconds),
                Path: (moved.Length() / seconds),
                Drawn: (MathF.Sqrt(x: ((across * across) + (drawnRise * drawnRise))) / seconds),
                Walked: (before.Grounded && after.Grounded)
            );
        }

        return steps;
    }

    /// <summary>Finds the moments of a body trace worth a look (pops, blips, refusals, stalls, leaves and penetration), in
    /// tick order.</summary>
    /// <param name="samples">The trace.</param>
    /// <returns>The events.</returns>
    public static IReadOnlyList<MotionBodyEvent> Events(IReadOnlyList<MotionBodySample> samples) {
        var events = new List<MotionBodyEvent>();

        if (samples.Count < 2) { return events; }

        var steps = Steps(samples: samples);

        for (var index = 0; (index < steps.Length); index++) {
            var step = steps[index];
            var at = step.Sample.Position;

            if ((index > 0) && (index < (steps.Length - 1)) && step.Walked && steps[index - 1].Walked && steps[index + 1].Walked) {
                foreach (var (name, value) in new (string, Func<Step, float>)[] { ("drawn speed along its path", static s => s.Drawn), ("speed across up", static s => s.Planar) }) {
                    var (left, middle, right) = (value(arg: steps[index - 1]), value(arg: step), value(arg: steps[index + 1]));
                    var mean = ((left + right) * 0.5f);
                    var apart = (middle - mean);

                    if ((mean > PopFloor) && (MathF.Abs(x: (left - right)) <= (PopAgreement * mean)) &&
                        (MathF.Abs(x: apart) >= MathF.Max(x: PopFloor, y: (PopShare * mean)))) {
                        events.Add(item: new MotionBodyEvent(At: at, Tick: step.Sample.Tick, What: Format(text: $"pop: {name} {middle:0.00} m/s against {left:0.00} and {right:0.00} either side ({((apart / mean) * 100f):+0;-0}%)")));
                        break;
                    }
                }
            }
            var (was, now) = ((index == 0) ? samples[0].Counts : steps[index - 1].Sample.Counts, step.Sample.Counts);

            Count(added: (now.StepRefusals - was.StepRefusals), name: "step-up refused");
            Count(added: (now.SlopeRefusals - was.SlopeRefusals), name: "slope refused");
            if ((was.Stuck == 0f) && (now.Stuck > 0f)) {
                events.Add(item: new MotionBodyEvent(At: at, Tick: step.Sample.Tick, What: "stall: driven, but moved no further than the stuck displacement"));
            }
            if (now.Penetration > (was.Penetration + 0.005f)) {
                events.Add(item: new MotionBodyEvent(At: at, Tick: step.Sample.Tick, What: Format(text: $"penetration: the deepest a solve left it is now {now.Penetration:0.000} m")));
            }

            void Count(long added, string name) {
                if (added > 0) { events.Add(item: new MotionBodyEvent(At: at, Tick: step.Sample.Tick, What: name)); }
            }
        }

        // An airborne run between grounded ticks no longer than a blip.
        for (var start = 1; (start < samples.Count); start++) {
            if (samples[start].Grounded || !samples[start - 1].Grounded) { continue; }

            var end = start;

            while ((end < samples.Count) && !samples[end].Grounded) { end++; }
            if ((end < samples.Count) && ((end - start) <= BlipTicks)) {
                events.Add(item: new MotionBodyEvent(At: samples[start].Position, Tick: samples[start].Tick, What: Format(text: $"blip: airborne for {(end - start)} tick(s) in a grounded walk")));
            } else if (end < samples.Count) {
                events.Add(item: new MotionBodyEvent(At: samples[start].Position, Tick: samples[start].Tick, What: Format(text: $"left the ground for {(end - start)} ticks, landing at tick {samples[end].Tick}")));
            } else {
                events.Add(item: new MotionBodyEvent(At: samples[start].Position, Tick: samples[start].Tick, What: "left the ground and had not landed when the trace ended"));
            }
            start = end;
        }

        events.Sort(comparison: static (a, b) => a.Tick.CompareTo(value: b.Tick));
        return events;
    }

    /// <summary>Measures a body trace, writes its drawing, and returns its figures and events, one per line.</summary>
    /// <param name="samples">The trace, at least two samples.</param>
    /// <param name="imagePath">The PNG to write.</param>
    /// <param name="title">The first line drawn over the image.</param>
    /// <returns>The figures, one per line.</returns>
    /// <exception cref="InvalidDataException">The trace holds fewer than two samples.</exception>
    public static string Write(IReadOnlyList<MotionBodySample> samples, string imagePath, string title) {
        if (samples.Count < 2) { throw new InvalidDataException(message: "a trace needs at least two samples"); }

        var steps = Steps(samples: samples);
        var events = Events(samples: samples);
        var figures = Measure(events: events, samples: samples, steps: steps);
        var curve = 170;
        var plan = 360;
        var height = (30 + ((curve + 20) * 3) + plan + 30 + (14 * (figures.Count + 1)));
        var image = new MotionImage(Width: MotionTrace.Width, Height: height, Rgba: new byte[(MotionTrace.Width * height * 4)]);
        var ceiling = (2.5f * steps.Select(selector: static step => step.Sample.KitSpeed).DefaultIfEmpty(defaultValue: 5f).Max());

        image.Fill(color: MotionTrace.Background, left: 0, top: 0, width: MotionTrace.Width, height: height);
        image.DrawText(color: MotionTrace.Text, left: 8, top: 6, scale: 2, text: title);

        var top = 30;

        MotionTrace.Curves(ceiling: ceiling, height: curve, image: image, samples: steps, title: "speed, m/s: across up (blue), along the path (grey), along the drawn path (amber)", top: top, series: [
            (Path, 1, static step => step.Path),
            (Planar, 2, static step => step.Planar),
            (Drawn, 2, static step => step.Drawn),
        ]);
        top += (curve + 20);
        MotionTrace.Curves(height: curve, image: image, samples: steps, title: "height, m: the body (blue) and where it is drawn (amber)", top: top, series: [
            (Body, 2, static step => step.Sample.Position.Y),
            (Drawn, 2, static step => step.Sample.Shown.Y),
        ]);
        top += (curve + 20);
        MotionTrace.Curves(height: curve, image: image, samples: steps, title: "grounded (1) or airborne (0), and the ground line graded (0.5)", top: top, series: [
            (Body, 2, static step => (step.Sample.Grounded ? 1f : 0f)),
            (Drawn, 1, static step => ((step.Sample.Line is "Pitched" or "Last") ? 0.5f : float.NaN)),
        ]);
        top += (curve + 20);
        Plan(events: events, height: plan, image: image, samples: samples, top: top);
        top += (plan + 20);
        foreach (var figure in figures) {
            image.DrawText(color: MotionTrace.Text, left: 8, top: top, scale: 1, text: figure);
            top += 14;
        }

        MotionSheets.Write(image: image, path: imagePath);
        return string.Join(separator: "\n", values: figures);
    }

    private static List<string> Measure(IReadOnlyList<MotionBodySample> samples, Step[] steps, IReadOnlyList<MotionBodyEvent> events) {
        var (first, last) = (samples[0], samples[^1]);
        var walked = steps.Where(predicate: static step => (step.Walked && (step.Planar > 0.05f))).ToArray();
        var distance = steps.Sum(selector: step => (step.Planar / MathF.Max(x: 1f, y: step.Sample.Rate)));
        var figures = new List<string> {
            Format(text: $"{samples.Count} samples, ticks {first.Tick}..{last.Tick} at {last.Rate} Hz; kit speed {last.KitSpeed:0.00} m/s; {distance:0.00} m walked across up"),
            Format(text: $"counts over the trace: {last.Counts.StepUps - first.Counts.StepUps} step-ups, {last.Counts.Snaps - first.Counts.Snaps} snaps, {last.Counts.Leaves - first.Counts.Leaves} leaves, {last.Counts.Landings - first.Counts.Landings} landings, {last.Counts.StepRefusals - first.Counts.StepRefusals} step refusals, {last.Counts.SlopeRefusals - first.Counts.SlopeRefusals} slope refusals, {events.Count(predicate: static e => e.What.StartsWith(value: "stall", comparisonType: StringComparison.Ordinal))} stalls; deepest penetration {last.Counts.Penetration:0.000} m"),
        };

        if (walked.Length > 0) {
            figures.Add(item: Format(text: $"grounded and moving, {walked.Length} ticks: across up {walked.Min(selector: static s => s.Planar):0.00}..{walked.Max(selector: static s => s.Planar):0.00} m/s, drawn path {walked.Min(selector: static s => s.Drawn):0.00}..{walked.Max(selector: static s => s.Drawn):0.00} (mean {walked.Average(selector: static s => s.Drawn):0.00}), body path {walked.Min(selector: static s => s.Path):0.00}..{walked.Max(selector: static s => s.Path):0.00}"));
        }

        var kinds = events.GroupBy(keySelector: static e => e.What.Split(separator: ':')[0]).ToArray();

        figures.Add(item: ((events.Count == 0) ? "events: none" : $"events: {string.Join(separator: ", ", values: kinds.Select(selector: static kind => $"{kind.Count()} {kind.Key}"))}"));
        foreach (var kind in kinds) {
            foreach (var e in kind.Take(count: Listed)) {
                figures.Add(item: Format(text: $"  tick {e.Tick} at ({e.At.X:0.00}, {e.At.Y:0.00}, {e.At.Z:0.00}): {e.What}"));
            }
            if (kind.Count() > Listed) { figures.Add(item: $"  ... and {kind.Count() - Listed} more {kind.Key}"); }
        }

        return figures;
    }

    // The path from above, x to the right and -z up the page, scaled to fit with its events marked.
    private static void Plan(MotionImage image, int top, int height, IReadOnlyList<MotionBodySample> samples, IReadOnlyList<MotionBodyEvent> events) {
        image.DrawText(color: MotionTrace.Text, left: 8, top: top, scale: 1, text: "path from above, -z up the page; events in red");

        var (low, high) = (samples.Aggregate(seed: new Vector2(value: float.MaxValue), func: static (a, s) => Vector2.Min(value1: a, value2: new Vector2(x: s.Position.X, y: s.Position.Z))),
            samples.Aggregate(seed: new Vector2(value: float.MinValue), func: static (a, s) => Vector2.Max(value1: a, value2: new Vector2(x: s.Position.X, y: s.Position.Z))));
        var span = MathF.Max(x: 1f, y: MathF.Max(x: (high.X - low.X), y: (high.Y - low.Y)));
        var box = (height - 20);
        var scale = (box / span);
        var left = ((MotionTrace.Width - box) / 2);
        var plotTop = (top + 16);

        (int X, int Y) Point(Vector3 at) => ((left + (int)((at.X - low.X) * scale)), (plotTop + (int)((at.Z - low.Y) * scale)));

        image.Fill(color: MotionTrace.Grid, left: left, top: plotTop, width: box, height: 1);
        image.Fill(color: MotionTrace.Grid, left: left, top: (plotTop + box), width: box, height: 1);
        for (var index = 1; (index < samples.Count); index++) {
            var (from, to) = (Point(at: samples[index - 1].Position), Point(at: samples[index].Position));

            MotionTrace.Line(color: (samples[index].Grounded ? Body : Drawn), image: image, width: 2, x0: from.X, x1: to.X, y0: from.Y, y1: to.Y);
        }
        foreach (var e in events) {
            var (x, y) = Point(at: e.At);

            image.Fill(color: Event, left: (x - 3), top: (y - 3), width: 7, height: 7);
        }
    }

    private static string Format(FormattableString text) => text.ToString(formatProvider: CultureInfo.InvariantCulture);
}
