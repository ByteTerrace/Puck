using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace Puck.Cli.Motion;

/// <summary>One bone of a traced pose: where it turns about and its own origin, world units.</summary>
/// <param name="Name">The shape's authored name.</param>
/// <param name="Parent">The bone it hangs from, or <see langword="null"/> for the root.</param>
/// <param name="Joint">The point it turns about.</param>
/// <param name="Center">Its own origin.</param>
public readonly record struct MotionTraceBone(string Name, string? Parent, Vector3 Joint, Vector3 Center);
/// <summary>One effector of a traced pose.</summary>
/// <param name="Name">The effector's authored name.</param>
/// <param name="Tip">The bone its chain ends in, or <see langword="null"/> when the trace names none.</param>
/// <param name="Planted">Whether its tip is latched: <c>yes</c>, <c>no</c> or <c>stepping</c>.</param>
/// <param name="Target">The world point its tip is asked for, or <see langword="null"/> for none.</param>
/// <param name="Error">How far the solve left the tip from the target, metres, or <see langword="null"/>.</param>
public readonly record struct MotionTraceEffector(string Name, string? Tip, string Planted, Vector3? Target, float? Error);
/// <summary>One line of a <c>puck.body.bones.v1</c> trace: a body's posed skeleton at one tick.</summary>
/// <param name="Tick">The authority's next input tick when it was read.</param>
/// <param name="Root">The drawn root's position, world units.</param>
/// <param name="Turn">The drawn root's attitude.</param>
/// <param name="Bones">The bones, by name.</param>
/// <param name="Effectors">The effectors.</param>
public sealed record MotionTraceSample(ulong Tick, Vector3 Root, Quaternion Turn, IReadOnlyDictionary<string, MotionTraceBone> Bones, IReadOnlyList<MotionTraceEffector> Effectors);

/// <summary>
/// Draws and measures a <c>body.bones</c> trace: stick-figure filmstrips from the side and from behind, the paths the
/// ankles and knees take seen from above, their sideways positions and heights over time, when each effector is planted,
/// and the figures a reviewer reads a gait by (how close the feet and knees come side to side, how far a planted foot
/// slides, the step length, the hips' bob and sway). Everything is in the body's own frame, read per tick from its drawn
/// root: x to its right, y up, z forward, so a strafe and a walk read alike.
/// </summary>
public static class MotionTrace {
    private const float SideBand = 0.04f;
    // The width of every trace drawing, camera tracks' included (MotionCameraTrack), in pixels.
    internal const int Width = 1600;
    // A filmstrip: sixteen cells across, a figure's pixels per metre, and the height its figures stand in.
    private const int Cell = (Width / 16);
    private const float Metre = 62f;
    private const int FigureHeight = 170;
    internal static readonly byte[] Background = [16, 17, 21, 255];
    internal static readonly byte[] Grid = [48, 51, 60, 255];
    internal static readonly byte[] Text = [228, 230, 236, 255];
    private static readonly byte[] Left = [86, 150, 255, 255];
    private static readonly byte[] Right = [255, 96, 84, 255];
    private static readonly byte[] Centre = [200, 202, 210, 255];

    /// <summary>Reads a trace file, one JSON object per line.</summary>
    /// <param name="path">The trace's path.</param>
    /// <returns>The samples in file order.</returns>
    /// <exception cref="InvalidDataException">A line is not a <c>puck.body.bones.v1</c> object.</exception>
    public static IReadOnlyList<MotionTraceSample> Read(string path) {
        var samples = new List<MotionTraceSample>();

        foreach (var line in File.ReadLines(path: path)) {
            if (string.IsNullOrWhiteSpace(value: line)) { continue; }

            using var document = JsonDocument.Parse(json: line);
            var root = document.RootElement;

            if (!root.TryGetProperty(propertyName: "schema", value: out var schema) || (schema.GetString() != "puck.body.bones.v1")) {
                throw new InvalidDataException(message: "a line is not a puck.body.bones.v1 object");
            }

            var bones = new Dictionary<string, MotionTraceBone>(comparer: StringComparer.Ordinal);

            foreach (var bone in root.GetProperty(propertyName: "bones").EnumerateArray()) {
                var name = bone.GetProperty(propertyName: "name").GetString()!;

                bones[name] = new MotionTraceBone(Name: name, Parent: bone.GetProperty(propertyName: "parent").GetString(), Joint: Vector(element: bone.GetProperty(propertyName: "joint")), Center: Vector(element: bone.GetProperty(propertyName: "center")));
            }

            var effectors = new List<MotionTraceEffector>();

            foreach (var effector in root.GetProperty(propertyName: "effectors").EnumerateArray()) {
                effectors.Add(item: new MotionTraceEffector(
                    Name: effector.GetProperty(propertyName: "name").GetString()!,
                    Tip: (effector.TryGetProperty(propertyName: "tip", value: out var tip) ? tip.GetString() : null),
                    Planted: effector.GetProperty(propertyName: "planted").GetString()!,
                    Target: (effector.TryGetProperty(propertyName: "target", value: out var target) ? Vector(element: target) : null),
                    Error: (effector.TryGetProperty(propertyName: "error", value: out var error) ? error.GetSingle() : null)
                ));
            }

            var rootPose = root.GetProperty(propertyName: "root");
            var rotation = rootPose.GetProperty(propertyName: "rotation");

            samples.Add(item: new MotionTraceSample(
                Tick: root.GetProperty(propertyName: "tick").GetUInt64(),
                Root: Vector(element: rootPose.GetProperty(propertyName: "position")),
                Turn: new Quaternion(x: rotation[0].GetSingle(), y: rotation[1].GetSingle(), z: rotation[2].GetSingle(), w: rotation[3].GetSingle()),
                Bones: bones,
                Effectors: effectors
            ));
        }

        return samples;

        static Vector3 Vector(JsonElement element) => new(x: element[0].GetSingle(), y: element[1].GetSingle(), z: element[2].GetSingle());
    }
    /// <summary>Draws a trace to a PNG and returns its measured figures, one per line.</summary>
    /// <param name="samples">The trace, at least two samples of one skeleton.</param>
    /// <param name="imagePath">The PNG to write.</param>
    /// <param name="title">The first line drawn over the image.</param>
    /// <returns>The figures, one per line.</returns>
    /// <exception cref="InvalidDataException">The trace holds fewer than two samples, or no leg on each side.</exception>
    public static string Write(IReadOnlyList<MotionTraceSample> samples, string imagePath, string title) {
        if (samples.Count < 2) { throw new InvalidDataException(message: "a trace needs at least two samples"); }

        var legs = Legs(sample: samples[0]);
        var sides = Sides(sample: samples[0]);
        var figures = Measure(legs: legs, samples: samples);
        var filmstrip = Math.Min(val1: 16, val2: samples.Count);
        var curveHeight = 150;
        var height = (24 + ((FigureHeight + 20) * 2) + 380 + ((curveHeight + 20) * 2) + 60 + (14 * (figures.Count + 1)));
        var image = new MotionImage(Width: Width, Height: height, Rgba: new byte[(Width * height * 4)]);

        image.Fill(color: Background, left: 0, top: 0, width: Width, height: height);
        image.DrawText(color: Text,left: 8, top: 6, text: title, scale: 2);

        var top = 30;

        // The filmstrips: evenly spaced ticks across the trace, each figure in the body's frame with its root on the
        // ground line, from the side (forward to the right) and from behind (her right to the right).
        foreach (var (name, horizontal) in new (string, Func<Vector3, float>)[] { ("side, forward to the right", static local => local.Z), ("from behind, her right to the right", static local => local.X) }) {
            image.DrawText(color: Text,left: 8, top: top, text: name, scale: 1);

            var ground = ((top + FigureHeight) + 6);

            Line(image: image, color: Grid, x0: 0, y0: ground, x1: Width, y1: ground, width: 1);

            for (var frame = 0; (frame < filmstrip); frame++) {
                var index = ((frame * (samples.Count - 1)) / Math.Max(val1: 1, val2: (filmstrip - 1)));
                var sample = samples[index];
                var middle = ((frame * Cell) + (Cell / 2));

                image.DrawText(color: Text,left: ((frame * Cell) + 4), top: (top + 10), text: string.Create(provider: CultureInfo.InvariantCulture, handler: $"t{(sample.Tick - samples[0].Tick)}"), scale: 1);
                Figure(image: image, sample: sample, sides: sides, project: local => ((middle + (horizontal(arg: local) * Metre)), (ground - (local.Y * Metre))));
            }

            top = (ground + 14);
        }

        // From above, her frame: the ankles' and knees' paths over the whole trace, planted ticks drawn heavier.
        image.DrawText(color: Text,left: 8, top: top, text: "from above, forward up, her right to the right: ankles (heavy while planted) and knees (thin)", scale: 1);

        var plan = (x: 200f, y: (top + 190f), scale: 160f);

        Line(image: image, color: Grid, x0: (int)plan.x, y0: (top + 14), x1: (int)plan.x, y1: (top + 370), width: 1);
        Line(image: image, color: Grid, x0: ((int)plan.x - 180), y0: (int)plan.y, x1: ((int)plan.x + 180), y1: (int)plan.y, width: 1);

        foreach (var leg in legs) {
            var color = (leg.Side < 0 ? Left : Right);

            for (var index = 1; (index < samples.Count); index++) {
                var a = Local(sample: samples[index - 1], point: samples[index - 1].Bones[leg.Foot].Joint);
                var b = Local(sample: samples[index], point: samples[index].Bones[leg.Foot].Joint);
                var planted = Planted(leg: leg, sample: samples[index]);

                Line(image: image, color: color, x0: (int)(plan.x + (a.X * plan.scale)), y0: (int)(plan.y - (a.Z * plan.scale)), x1: (int)(plan.x + (b.X * plan.scale)), y1: (int)(plan.y - (b.Z * plan.scale)), width: (planted ? 4 : 1));

                var ka = Local(sample: samples[index - 1], point: samples[index - 1].Bones[leg.Knee].Joint);
                var kb = Local(sample: samples[index], point: samples[index].Bones[leg.Knee].Joint);

                Line(image: image, color: Dim(color: color), x0: (int)(plan.x + (ka.X * plan.scale)), y0: (int)(plan.y - (ka.Z * plan.scale)), x1: (int)(plan.x + (kb.X * plan.scale)), y1: (int)(plan.y - (kb.Z * plan.scale)), width: 1);
            }
        }

        // Beside it, every tick's figure from behind laid over one another: where the legs sweep side to side.
        var onion = (x: 700f, ground: (top + 360f));

        image.DrawText(color: Text,left: 460, top: top, text: "from behind, every tick overlaid", scale: 1);
        Line(image: image, color: Grid, x0: 460, y0: (int)onion.ground, x1: 940, y1: (int)onion.ground, width: 1);

        foreach (var sample in samples) {
            Figure(image: image, sample: sample, sides: sides, project: local => ((onion.x + (local.X * 150f)), (onion.ground - (local.Y * 150f))), width: 1, dim: true);
        }

        // And from the side, overlaid the same way.
        var profile = (x: 1220f, ground: (top + 360f));

        image.DrawText(color: Text,left: 980, top: top, text: "side, every tick overlaid", scale: 1);
        Line(image: image, color: Grid, x0: 980, y0: (int)profile.ground, x1: 1460, y1: (int)profile.ground, width: 1);

        foreach (var sample in samples) {
            Figure(image: image, sample: sample, sides: sides, project: local => ((profile.x + (local.Z * 150f)), (profile.ground - (local.Y * 150f))), width: 1, dim: true);
        }

        top += 380;

        // Over time: each ankle's and knee's sideways place (a crossing is the blue line above the red), then each
        // ankle's height and the planted spans.
        Curves(image: image, top: top, height: curveHeight, samples: samples, title: "sideways, metres to her right: ankles (heavy) and knees (thin); a crossing is blue above red", series: [.. legs.SelectMany(selector: leg => new (byte[], int, Func<MotionTraceSample, float>)[] {
            ((leg.Side < 0) ? Left : Right, 3, sample => Local(sample: sample, point: sample.Bones[leg.Foot].Joint).X),
            (Dim(color: ((leg.Side < 0) ? Left : Right)), 1, sample => Local(sample: sample, point: sample.Bones[leg.Knee].Joint).X),
        })]);
        top += (curveHeight + 20);
        Curves(image: image, top: top, height: curveHeight, samples: samples, title: "ankle height, metres above the root; bars below: planted", series: [.. legs.Select(selector: leg => (((leg.Side < 0) ? Left : Right), 2, (Func<MotionTraceSample, float>)(sample => Local(sample: sample, point: sample.Bones[leg.Foot].Joint).Y)))]);

        var barTop = ((top + curveHeight) + 4);

        foreach (var leg in legs) {
            for (var index = 0; (index < samples.Count); index++) {
                if (!Planted(leg: leg, sample: samples[index])) { continue; }

                var x = (60 + ((index * (Width - 80)) / (samples.Count - 1)));

                image.Fill(color: ((leg.Side < 0) ? Left : Right), left: x, top: (barTop + ((leg.Side < 0) ? 0 : 8)), width: Math.Max(val1: 2, val2: ((Width - 80) / samples.Count)), height: 6);
            }
        }

        top += (curveHeight + 40);

        foreach (var figure in figures) {
            image.DrawText(color: Text,left: 8, top: top, text: figure, scale: 1);
            top += 14;
        }

        MotionSheets.Write(image: image, path: imagePath);

        return string.Join(separator: "\n", values: figures);
    }

    // A leg: the lowest bone on one side (the foot, whose joint is the ankle), the bone it hangs from (the shin, its
    // joint the knee) and that one's parent (the thigh, its joint the hip), and the effector planting it.
    private sealed record Leg(int Side, string Foot, string Knee, string Hip, string? Effector);

    // Which side of the body each bone stands on at rest: -1 left, 1 right, 0 on the middle.
    private static Dictionary<string, int> Sides(MotionTraceSample sample) {
        var sides = new Dictionary<string, int>(comparer: StringComparer.Ordinal);

        foreach (var bone in sample.Bones.Values) {
            var x = Local(sample: sample, point: bone.Joint).X;

            sides[bone.Name] = ((x < -SideBand) ? -1 : ((x > SideBand) ? 1 : 0));
        }

        return sides;
    }
    private static Leg[] Legs(MotionTraceSample sample) {
        var sides = Sides(sample: sample);
        var legs = new List<Leg>();

        foreach (var side in new[] { -1, 1 }) {
            var foot = sample.Bones.Values
                .Where(predicate: bone => ((sides[bone.Name] == side) && (bone.Parent is { } knee) && sample.Bones.TryGetValue(key: knee, value: out var shin) && (shin.Parent is not null)))
                .OrderBy(keySelector: bone => bone.Joint.Y)
                .FirstOrDefault();

            if (foot.Name is null) { throw new InvalidDataException(message: $"no leg on the {((side < 0) ? "left" : "right")}: no bone on that side hangs two bones deep"); }

            var kneeName = foot.Parent!;
            var hipName = sample.Bones[kneeName].Parent!;
            var effector = sample.Effectors.FirstOrDefault(predicate: effector => (effector.Tip == foot.Name)).Name;

            legs.Add(item: new Leg(Side: side, Foot: foot.Name, Knee: kneeName, Hip: hipName, Effector: effector));
        }

        return [.. legs];
    }
    private static bool Planted(Leg leg, MotionTraceSample sample) => sample.Effectors.Any(predicate: effector => ((effector.Name == leg.Effector) && (effector.Planted == "yes")));
    // A world point in the body's frame at that tick: x to its right, y up, z forward, from its drawn root.
    private static Vector3 Local(MotionTraceSample sample, Vector3 point) {
        var forward = Vector3.Transform(value: -Vector3.UnitZ, rotation: sample.Turn);
        var flat = Vector3.Normalize(value: new Vector3(x: forward.X, y: 0f, z: forward.Z));
        var right = new Vector3(x: -flat.Z, y: 0f, z: flat.X);
        var offset = (point - sample.Root);

        return new Vector3(x: Vector3.Dot(vector1: offset, vector2: right), y: offset.Y, z: Vector3.Dot(vector1: offset, vector2: flat));
    }
    private static List<string> Measure(IReadOnlyList<MotionTraceSample> samples, Leg[] legs) {
        var figures = new List<string>();
        var left = legs[0];
        var right = legs[1];
        var ticks = (samples[^1].Tick - samples[0].Tick);
        var travel = (samples[^1].Root - samples[0].Root);
        var heading = Local(sample: samples[0], point: (samples[0].Root + travel));

        figures.Add(item: Format(text: $"ticks {samples[0].Tick}..{samples[^1].Tick} ({samples.Count} samples); travel {Flat(vector: travel):0.00} m, {(Flat(vector: travel) / Math.Max(val1: 1UL, val2: ticks)):0.000} m/tick, {MathF.Atan2(y: -heading.X, x: heading.Z) * (180f / MathF.PI):0}° from her starting facing (left positive)"));

        foreach (var (name, bone) in new (string, Func<Leg, string>)[] { ("ankles", static leg => leg.Foot), ("knees", static leg => leg.Knee) }) {
            var gaps = samples.Select(selector: sample => (Local(sample: sample, point: sample.Bones[bone(arg: right)].Joint).X - Local(sample: sample, point: sample.Bones[bone(arg: left)].Joint).X)).ToArray();
            var crossed = gaps.Count(predicate: static gap => (gap < 0f));
            var close = gaps.Count(predicate: static gap => (gap < 0.1f));

            figures.Add(item: Format(text: $"{name}: side-to-side gap {gaps.Min():0.000}..{gaps.Max():0.000} m (right minus left); crossed on {crossed} of {gaps.Length} ticks, within 0.1 m on {close}"));
        }

        foreach (var leg in legs) {
            var stances = 0;
            var slide = 0f;
            var worst = 0f;
            Vector3? start = null;
            var targets = new List<Vector3>();

            foreach (var sample in samples) {
                var effector = sample.Effectors.FirstOrDefault(predicate: effector => (effector.Name == leg.Effector));

                worst = MathF.Max(x: worst, y: (effector.Error ?? 0f));

                if (effector.Planted == "yes") {
                    var ankle = sample.Bones[leg.Foot].Joint;

                    if (start is null) {
                        start = ankle;
                        stances++;

                        if (effector.Target is { } target) { targets.Add(item: target); }
                    }

                    slide = MathF.Max(x: slide, y: Flat(vector: (ankle - start.Value)));
                } else {
                    start = null;
                }
            }

            var steps = targets.Zip(second: targets.Skip(count: 1), resultSelector: static (a, b) => Flat(vector: (b - a))).ToArray();

            figures.Add(item: Format(text: $"{((leg.Side < 0) ? "left" : "right")} leg ({leg.Hip} > {leg.Knee} > {leg.Foot}, effector {leg.Effector ?? "none"}): {stances} stance(s), planted ankle slides up to {slide:0.000} m, largest solve error {worst:0.000} m, stride {(steps.Length == 0 ? "n/a" : string.Create(provider: CultureInfo.InvariantCulture, handler: $"{steps.Average():0.00} m"))}"));
        }

        var hips = samples.Select(selector: sample => Local(sample: sample, point: ((sample.Bones[left.Hip].Joint + sample.Bones[right.Hip].Joint) * 0.5f))).ToArray();

        figures.Add(item: Format(text: $"hips' midpoint: height {hips.Min(selector: static hip => hip.Y):0.000}..{hips.Max(selector: static hip => hip.Y):0.000} m (bob {(hips.Max(selector: static hip => hip.Y) - hips.Min(selector: static hip => hip.Y)):0.000}), sideways {hips.Min(selector: static hip => hip.X):0.000}..{hips.Max(selector: static hip => hip.X):0.000} m"));

        return figures;

        static float Flat(Vector3 vector) => MathF.Sqrt(x: ((vector.X * vector.X) + (vector.Z * vector.Z)));
        static string Format(FormattableString text) => text.ToString(formatProvider: CultureInfo.InvariantCulture);
    }
    private static void Figure(MotionImage image, MotionTraceSample sample, Dictionary<string, int> sides, Func<Vector3, (float X, float Y)> project, int width = 2, bool dim = false) {
        // Middle first, then the left, then the right, so a limb crossing in front reads by colour.
        foreach (var side in new[] { 0, -1, 1 }) {
            foreach (var bone in sample.Bones.Values) {
                if (sides.GetValueOrDefault(key: bone.Name) != side) { continue; }

                var color = ((side < 0) ? Left : ((side > 0) ? Right : Centre));

                if (dim) { color = Dim(color: color); }

                var joint = project(arg: Local(sample: sample, point: bone.Joint));

                if ((bone.Parent is { } parent) && sample.Bones.TryGetValue(key: parent, value: out var above)) {
                    var from = project(arg: Local(sample: sample, point: above.Joint));

                    Line(image: image, color: color, x0: (int)from.X, y0: (int)from.Y, x1: (int)joint.X, y1: (int)joint.Y, width: width);
                }

                var center = project(arg: Local(sample: sample, point: bone.Center));

                Line(image: image, color: color, x0: (int)joint.X, y0: (int)joint.Y, x1: (int)center.X, y1: (int)center.Y, width: width);
            }
        }
    }
    // Plots each series over the samples, one sample to each step across, under a title, with its range labelled. A
    // `ceiling` caps the scale, so one spike does not flatten the rest of the plot: a value above it is drawn at the
    // ceiling and the title says the plot is clipped. A NaN is a sample the series has no value at, left as a gap.
    internal static void Curves<T>(MotionImage image, int top, int height, IReadOnlyList<T> samples, string title, IReadOnlyList<(byte[] Color, int Width, Func<T, float> Value)> series, float ceiling = float.PositiveInfinity) {
        var values = series.SelectMany(selector: line => samples.Select(selector: line.Value)).Where(predicate: static value => !float.IsNaN(f: value)).DefaultIfEmpty(defaultValue: 0f).ToArray();
        var clipped = (values.Max() > ceiling);

        image.DrawText(color: Text,left: 8, top: top, text: (clipped ? $"{title} (clipped above {ceiling.ToString(format: "0.00", provider: CultureInfo.InvariantCulture)})" : title), scale: 1);

        var low = MathF.Min(x: 0f, y: values.Min());
        var high = MathF.Max(x: 0f, y: MathF.Min(x: values.Max(), y: ceiling));
        var span = MathF.Max(x: 0.05f, y: (high - low));
        var plotTop = (top + 14);
        var plotHeight = (height - 14);

        int Y(float value) => (int)(plotTop + ((high - MathF.Min(x: value, y: high)) / span * plotHeight));
        int X(int index) => (60 + ((index * (Width - 80)) / (samples.Count - 1)));

        Line(image: image, color: Grid, x0: 60, y0: Y(value: 0f), x1: (Width - 20), y1: Y(value: 0f), width: 1);
        image.DrawText(color: Text,left: 4, top: (Y(value: high) - 4), text: high.ToString(format: "0.00", provider: CultureInfo.InvariantCulture), scale: 1);
        image.DrawText(color: Text,left: 4, top: (Y(value: low) - 4), text: low.ToString(format: "0.00", provider: CultureInfo.InvariantCulture), scale: 1);

        foreach (var (color, width, value) in series) {
            for (var index = 1; (index < samples.Count); index++) {
                var (from, to) = (value(arg: samples[index - 1]), value(arg: samples[index]));

                if (float.IsNaN(f: from) || float.IsNaN(f: to)) { continue; }

                Line(image: image, color: color, x0: X(index: (index - 1)), y0: Y(value: from), x1: X(index: index), y1: Y(value: to), width: width);
            }
        }
    }
    private static byte[] Dim(byte[] color) => [(byte)((color[0] + 16) / 2), (byte)((color[1] + 17) / 2), (byte)((color[2] + 21) / 2), 255];
    // A segment stamped with a square brush `width` pixels across at every half pixel along it.
    internal static void Line(MotionImage image, byte[] color, int x0, int y0, int x1, int y1, int width) {
        var steps = (int)MathF.Ceiling(x: (MathF.Max(x: MathF.Abs(x: (x1 - x0)), y: MathF.Abs(x: (y1 - y0))) * 2f));
        var half = (width / 2);

        for (var step = 0; (step <= steps); step++) {
            var t = ((steps == 0) ? 0f : (step / (float)steps));

            image.Fill(color: color, left: ((int)MathF.Round(x: (x0 + ((x1 - x0) * t))) - half), top: ((int)MathF.Round(x: (y0 + ((y1 - y0) * t))) - half), width: width, height: width);
        }
    }
}
