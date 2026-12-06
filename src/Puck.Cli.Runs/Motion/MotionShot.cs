using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Puck.Cli.Motion;

/// <summary>What one <c>world.view.camera</c> read names: the last composed view's eye and look, its field of view and what
/// placed it.</summary>
/// <param name="Eye">The eye, in metres.</param>
/// <param name="Forward">The unit look direction.</param>
/// <param name="FieldOfViewDegrees">The vertical field of view, in degrees.</param>
/// <param name="Source">What placed the camera: <c>seat</c> for its own rig, <c>framing</c>, a screen or a tabletop.</param>
public readonly record struct MotionCameraRead(Vector3 Eye, Vector3 Forward, double FieldOfViewDegrees, string Source) {
    /// <summary>Gets the look's heading, in degrees from 0 to 360; 0 faces -Z and 270 faces +X. Taken from the look itself,
    /// since the read's own <c>yaw</c> is the seat's control, which a framing does not follow.</summary>
    public double HeadingDegrees => ((double.RadiansToDegrees(radians: Math.Atan2(y: -Forward.X, x: -Forward.Z)) + 360d) % 360d);
    /// <summary>Gets the look's pitch, in degrees; positive looks up.</summary>
    public double PitchDegrees => double.RadiansToDegrees(radians: Math.Asin(d: Math.Clamp(value: Forward.Y, min: -1f, max: 1f)));
    /// <summary>Reads a <c>world.view.camera</c> answer.</summary>
    /// <param name="answer">The answer's text, with or without its brackets.</param>
    /// <param name="read">What it names, or the default when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when the answer names an eye and a look.</returns>
    public static bool TryParse(string answer, out MotionCameraRead read) {
        read = default;

        var fields = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        foreach (Match match in MotionShot.Field().Matches(input: answer)) {
            fields[match.Groups["key"].Value] = (match.Groups["vector"].Success ? match.Groups["vector"].Value : match.Groups["value"].Value);
        }
        if (!fields.TryGetValue(key: "eye", value: out var eye) || !fields.TryGetValue(key: "forward", value: out var forward) ||
            !TryVector(text: eye, vector: out var eyeVector) || !TryVector(text: forward, vector: out var forwardVector)) {
            return false;
        }

        read = new MotionCameraRead(
            Eye: eyeVector,
            FieldOfViewDegrees: Number(fields: fields, key: "fov"),
            Forward: Puck.Maths.VectorFunctions.NormalizeOr(fallback: -Vector3.UnitZ, value: forwardVector),
            Source: fields.GetValueOrDefault(key: "source", defaultValue: string.Empty)
        );

        return true;
    }
    /// <summary>Describes the read in the few words a contact sheet's cell has room for.</summary>
    /// <returns>What placed the camera, its heading and pitch, and the eye's height.</returns>
    public string Describe() => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Source} | heading {HeadingDegrees:0} pitch {PitchDegrees:0} | eye y {Eye.Y:0.00}");

    private static double Number(Dictionary<string, string> fields, string key) =>
        ((fields.TryGetValue(key: key, value: out var text) && double.TryParse(provider: CultureInfo.InvariantCulture, result: out var value, s: text, style: NumberStyles.Float)) ? value : double.NaN);
    private static bool TryVector(string text, out Vector3 vector) {
        vector = default;

        var parts = text.Split(separator: ',');

        if ((parts.Length != 3) ||
            !float.TryParse(provider: CultureInfo.InvariantCulture, result: out var x, s: parts[0], style: NumberStyles.Float) ||
            !float.TryParse(provider: CultureInfo.InvariantCulture, result: out var y, s: parts[1], style: NumberStyles.Float) ||
            !float.TryParse(provider: CultureInfo.InvariantCulture, result: out var z, s: parts[2], style: NumberStyles.Float)) {
            return false;
        }

        vector = new Vector3(x: x, y: y, z: z);

        return true;
    }
}
/// <summary>Where a camera shot is judged: the world's static geometry, read on the CPU, and the points the shot frames.</summary>
/// <param name="Distance">The signed distance from a point to the world's geometry, in metres (negative inside), or
/// <see langword="null"/> when no world was read; the eye's clearance, the plan's floor and the section are drawn from it.</param>
/// <param name="Nearest">Names the placement nearest a point, or <see langword="null"/> when no world was read.</param>
/// <param name="Subjects">The points the shot frames.</param>
/// <param name="Aspect">The view's width over its height, which places a subject across the frame.</param>
public sealed record MotionShotSetting(Func<Vector3, float?>? Distance, Func<Vector3, string>? Nearest, IReadOnlyList<MotionSubject> Subjects, float Aspect) {
    /// <summary>Gets a setting with no world and no subjects, in a 16:9 view.</summary>
    public static MotionShotSetting Bare { get; } = new(Aspect: (16f / 9f), Distance: null, Nearest: null, Subjects: []);

    /// <summary>Creates the setting a world's geometry and a shot's subjects make.</summary>
    /// <param name="clearance">The world's geometry, or <see langword="null"/> for none.</param>
    /// <param name="subjects">The points the shot frames.</param>
    /// <param name="aspect">The view's width over its height.</param>
    /// <returns>The setting.</returns>
    public static MotionShotSetting Of(MotionClearance? clearance, IReadOnlyList<MotionSubject> subjects, float aspect) => new(
        Aspect: aspect,
        Distance: ((clearance is null) ? null : clearance.Distance),
        Nearest: ((clearance is null) ? null : clearance.NearestPlacement),
        Subjects: subjects
    );
}
/// <summary>
/// The drawings that judge a camera shot as a whole, beside its curves: a plan of the path seen from above over the
/// world's floor (the geometry cut at the height the eye flew past each place), coloured by the eye's speed, with the look
/// drawn every second and the subjects marked; and a section unrolled along the path, the geometry straight above and
/// below the eye at every moment, so a ceiling skimmed or a net crossed shows where it happened.
/// </summary>
public static partial class MotionShot {
    private static readonly byte[] Solid = [92, 98, 116, 255];
    private static readonly byte[] Skin = [150, 156, 176, 255];
    private static readonly byte[] Near = [34, 36, 46, 255];
    private static readonly byte[] SubjectColor = [235, 110, 235, 255];
    private static readonly byte[] Start = [120, 230, 120, 255];
    private static readonly byte[] End = [240, 90, 80, 255];
    private static readonly byte[] Gaze = [255, 220, 120, 255];

    [GeneratedRegex(pattern: @"(?<key>[a-z]+)=(?:\((?<vector>[^)]*)\)|(?<value>[^\s\]]+))", options: RegexOptions.CultureInvariant)]
    internal static partial Regex Field();

    /// <summary>Returns where a point stands in a camera's frame.</summary>
    /// <param name="sample">The camera.</param>
    /// <param name="point">The point, in metres.</param>
    /// <param name="aspect">The view's width over its height.</param>
    /// <returns>The point across and up the frame, -1 to 1 at its edges (beyond them outside it), or <see langword="null"/>
    /// for a point behind the eye.</returns>
    public static Vector2? ScreenOf(in MotionCameraSample sample, Vector3 point, float aspect) {
        var forward = sample.Forward;
        var right = Puck.Maths.VectorFunctions.NormalizeOr(fallback: Vector3.UnitX, value: Vector3.Cross(vector1: forward, vector2: Vector3.UnitY));
        var up = Vector3.Cross(vector1: right, vector2: forward);
        var offset = (point - sample.Eye);
        var depth = Vector3.Dot(vector1: offset, vector2: forward);

        if (!(depth > 0.05f)) {
            return null;
        }

        var tangent = MathF.Tan(x: (0.5f * sample.FieldOfView));

        return new Vector2(
            x: (Vector3.Dot(vector1: offset, vector2: right) / (depth * tangent * aspect)),
            y: (Vector3.Dot(vector1: offset, vector2: up) / (depth * tangent))
        );
    }

    /// <summary>Draws the plan: the path from above, over the geometry cut at the height the eye passed each place.</summary>
    /// <param name="image">The image drawn into.</param>
    /// <param name="top">The panel's top row.</param>
    /// <param name="height">The panel's height, in pixels.</param>
    /// <param name="samples">The track.</param>
    /// <param name="speeds">The eye's speed at each sample, in metres a second.</param>
    /// <param name="setting">The world and the subjects.</param>
    public static void Plan(MotionImage image, int top, int height, IReadOnlyList<MotionCameraSample> samples, IReadOnlyList<double> speeds, MotionShotSetting setting) {
        image.DrawText(color: MotionTrace.Text, left: 8, top: top, text: "plan from above (x right, z down): the eye's path coloured by speed (blue slow, red fast), its look every second, t+ tick offsets every 10 s, subjects magenta", scale: 1);

        var points = samples.Select(selector: static sample => sample.Eye).Concat(second: setting.Subjects.Select(selector: static subject => subject.At)).ToArray();
        var (minX, maxX) = (points.Min(selector: static point => point.X) - 3f, points.Max(selector: static point => point.X) + 3f);
        var (minZ, maxZ) = (points.Min(selector: static point => point.Z) - 3f, points.Max(selector: static point => point.Z) + 3f);
        var (left, panelTop, width, panelHeight) = (60, (top + 16), (MotionTrace.Width - 80), (height - 20));
        var scale = MathF.Min(x: (width / (maxX - minX)), y: (panelHeight / (maxZ - minZ)));
        var (offsetX, offsetY) = ((left + ((width - ((maxX - minX) * scale)) / 2f)), (panelTop + ((panelHeight - ((maxZ - minZ) * scale)) / 2f)));

        (int X, int Y) Pixel(Vector3 point) => ((int)(offsetX + ((point.X - minX) * scale)), (int)(offsetY + ((point.Z - minZ) * scale)));

        if (setting.Distance is { } distance) {
            // The path thinned to a point every half metre, each with the height the floor is cut at near it.
            var guide = new List<Vector3> { samples[0].Eye };

            foreach (var sample in samples) {
                if (Vector2.Distance(value1: new Vector2(x: sample.Eye.X, y: sample.Eye.Z), value2: new Vector2(x: guide[^1].X, y: guide[^1].Z)) >= 0.5f) {
                    guide.Add(item: sample.Eye);
                }
            }

            // The floor is filled by quarters: a distance read at a square's centre bounds every distance in the square
            // to within its half diagonal, so a square that bound keeps inside one band (solid, skin, near or open) is
            // filled whole, and only squares a surface may cross are split, down to a leaf of a few pixels. A square whose
            // corners would cut the floor at different heights is split too, since the bound holds at one height.
            const int Leaf = 2;
            const int Root = 64;
            const float CutSpread = 0.3f;

            var (floorLeft, floorTop) = ((int)offsetX, (int)offsetY);
            var (floorRight, floorBottom) = ((int)(offsetX + ((maxX - minX) * scale)), (int)(offsetY + ((maxZ - minZ) * scale)));

            float Cut(float x, float y) => Nearest(guide: guide, x: (minX + ((x - offsetX) / scale)), z: (minZ + ((y - offsetY) / scale))).Y;

            void Fill(byte[] color, int x, int y, int size) {
                var (fromX, fromY) = (Math.Max(val1: x, val2: floorLeft), Math.Max(val1: y, val2: floorTop));
                var (toX, toY) = (Math.Min(val1: (x + size), val2: floorRight), Math.Min(val1: (y + size), val2: floorBottom));

                if ((toX > fromX) && (toY > fromY)) {
                    image.Fill(color: color, left: fromX, top: fromY, width: (toX - fromX), height: (toY - fromY));
                }
            }

            void Square(int x, int y, int size) {
                if ((x >= floorRight) || (y >= floorBottom)) {
                    return;
                }

                var (centreX, centreY) = ((x + (size * 0.5f)), (y + (size * 0.5f)));
                var (worldX, worldZ) = ((minX + ((centreX - offsetX) / scale)), (minZ + ((centreY - offsetY) / scale)));
                var cut = Cut(x: centreX, y: centreY);
                var split = (size > Leaf);

                if (split) {
                    var cuts = new[] { Cut(x: x, y: y), Cut(x: (x + size), y: y), Cut(x: x, y: (y + size)), Cut(x: (x + size), y: (y + size)), cut };

                    split = ((cuts.Max() - cuts.Min()) > CutSpread);
                }
                if (!split && (distance(arg: new Vector3(x: worldX, y: cut, z: worldZ)) is { } value)) {
                    var reach = ((size > Leaf) ? ((size / scale) * 0.7072f) : 0f);

                    if ((size <= Leaf) || (Band(distance: (value - reach)) == Band(distance: (value + reach)))) {
                        Fill(color: Band(distance: value), size: size, x: x, y: y);

                        return;
                    }
                }
                if (size <= Leaf) {
                    return;
                }

                var half = (size / 2);

                Square(size: half, x: x, y: y);
                Square(size: half, x: (x + half), y: y);
                Square(size: half, x: x, y: (y + half));
                Square(size: half, x: (x + half), y: (y + half));
            }

            for (var y = floorTop; (y < floorBottom); y += Root) {
                for (var x = floorLeft; (x < floorRight); x += Root) {
                    Square(size: Root, x: x, y: y);
                }
            }
        }

        var fastest = Math.Max(val1: 0.1, val2: speeds.Max());

        for (var index = 1; (index < samples.Count); index++) {
            var (x0, y0) = Pixel(point: samples[index - 1].Eye);
            var (x1, y1) = Pixel(point: samples[index].Eye);

            MotionTrace.Line(color: Ramp(share: (speeds[index] / fastest)), image: image, width: 3, x0: x0, x1: x1, y0: y0, y1: y1);
        }

        var lastSecond = -1;

        for (var index = 0; (index < samples.Count); index++) {
            var second = (int)Math.Floor(d: samples[index].Seconds - samples[0].Seconds);

            if (second == lastSecond) { continue; }

            lastSecond = second;

            var (x, y) = Pixel(point: samples[index].Eye);
            var flat = Puck.Maths.VectorFunctions.NormalizeOr(fallback: Vector3.UnitX, value: (samples[index].Forward with { Y = 0f }));
            var look = new Vector2(x: flat.X, y: flat.Z);

            MotionTrace.Line(color: Gaze, image: image, width: 1, x0: x, x1: (int)(x + (look.X * 16f)), y0: y, y1: (int)(y + (look.Y * 16f)));
            // Every ten seconds, the tick offset from the track's start: the t+ a shot's contact sheet labels its stills by.
            if ((second % 10) == 0) {
                image.DrawText(color: MotionTrace.Text, left: (x + 4), top: (y + 4), text: $"t+{(samples[index].Tick - samples[0].Tick).ToString(provider: CultureInfo.InvariantCulture)}", scale: 1);
            }
        }
        foreach (var subject in setting.Subjects) {
            var (x, y) = Pixel(point: subject.At);

            image.Fill(color: SubjectColor, left: (x - 3), top: (y - 3), width: 7, height: 7);
            image.DrawText(color: SubjectColor, left: (x + 6), top: (y - 4), text: subject.Name, scale: 1);
        }

        var (startX, startY) = Pixel(point: samples[0].Eye);
        var (endX, endY) = Pixel(point: samples[^1].Eye);

        image.Fill(color: Start, left: (startX - 4), top: (startY - 4), width: 9, height: 9);
        image.Fill(color: End, left: (endX - 4), top: (endY - 4), width: 9, height: 9);

        var bar = (int)(10f * scale);

        MotionTrace.Line(color: MotionTrace.Text, image: image, width: 2, x0: left, x1: (left + bar), y0: (panelTop + panelHeight - 4), y1: (panelTop + panelHeight - 4));
        image.DrawText(color: MotionTrace.Text, left: (left + bar + 6), top: (panelTop + panelHeight - 8), text: "10 m", scale: 1);
    }

    /// <summary>Draws the section: the geometry straight above and below the eye at every moment, the eye's height through it.</summary>
    /// <param name="image">The image drawn into.</param>
    /// <param name="top">The panel's top row.</param>
    /// <param name="height">The panel's height, in pixels.</param>
    /// <param name="samples">The track.</param>
    /// <param name="setting">The world and the subjects.</param>
    public static void Section(MotionImage image, int top, int height, IReadOnlyList<MotionCameraSample> samples, MotionShotSetting setting) {
        if (setting.Distance is not { } distance) {
            return;
        }

        image.DrawText(color: MotionTrace.Text, left: 8, top: top, text: "section along the path (time right, height up): the geometry straight above and below the eye, the eye's height in blue", scale: 1);

        var low = (samples.Min(selector: static sample => sample.Eye.Y) - 3f);
        var high = (samples.Max(selector: static sample => sample.Eye.Y) + 4f);
        var (left, panelTop, width, panelHeight) = (60, (top + 16), (MotionTrace.Width - 80), (height - 20));

        int Y(float value) => (int)(panelTop + ((high - value) / (high - low) * panelHeight));
        int X(int index) => (left + ((index * (width - 1)) / (samples.Count - 1)));

        // Each column is walked down from the top by the distance read at each step: no surface lies nearer than that
        // distance, so the run it spans is all open or all solid, and only a surface's neighbourhood is read finely.
        const int Column = 2;
        var pixel = ((high - low) / panelHeight);

        for (var x = left; (x < (left + width)); x += Column) {
            var eye = samples[Math.Clamp(value: (int)Math.Round(a: ((x - left) / (double)(width - 1) * (samples.Count - 1))), min: 0, max: (samples.Count - 1))].Eye;

            for (var worldY = high; (worldY > low);) {
                var step = pixel;

                if (distance(arg: new Vector3(x: eye.X, y: worldY, z: eye.Z)) is { } value) {
                    step = MathF.Max(x: pixel, y: MathF.Abs(x: value));
                    if (value < 0f) {
                        var (from, to) = (Y(value: worldY), Y(value: MathF.Max(x: low, y: (worldY - step))));

                        image.Fill(color: Solid, left: x, top: from, width: Column, height: Math.Max(val1: 1, val2: (to - from)));
                    }
                }

                worldY -= step;
            }
        }
        for (var metre = (int)MathF.Ceiling(x: low); (metre <= (int)high); metre++) {
            if ((metre % 5) == 0) {
                image.DrawText(color: MotionTrace.Text, left: 4, top: (Y(value: metre) - 4), text: $"{metre.ToString(provider: CultureInfo.InvariantCulture)} m", scale: 1);
            }
        }
        for (var index = 1; (index < samples.Count); index++) {
            MotionTrace.Line(color: [86, 150, 255, 255], image: image, width: 2, x0: X(index: (index - 1)), x1: X(index: index), y0: Y(value: samples[index - 1].Eye.Y), y1: Y(value: samples[index].Eye.Y));
        }
    }

    // The plan's colour for a distance from the geometry: inside it, its skin, near it, or open.
    private static byte[] Band(float distance) => ((distance < 0f) ? Solid : ((distance < 0.25f) ? Skin : ((distance < 1f) ? Near : MotionTrace.Background)));
    // The guide point nearest a place on the floor plan, by its horizontal distance.
    private static Vector3 Nearest(List<Vector3> guide, float x, float z) {
        var best = guide[0];
        var bestDistance = float.PositiveInfinity;

        foreach (var point in guide) {
            var distance = (((point.X - x) * (point.X - x)) + ((point.Z - z) * (point.Z - z)));

            if (distance < bestDistance) {
                best = point;
                bestDistance = distance;
            }
        }

        return best;
    }
    // Blue through green and yellow to red as a share runs from zero to one.
    private static byte[] Ramp(double share) {
        var t = Math.Clamp(value: share, min: 0d, max: 1d);
        var (r, g, b) = ((t < 0.5d)
            ? (0d, (t * 2d), (1d - (t * 2d)))
            : (((t - 0.5d) * 2d), (1d - ((t - 0.5d) * 2d)), 0d));

        return [(byte)(60 + (r * 195)), (byte)(80 + (g * 160)), (byte)(80 + (b * 175)), 255];
    }
}
