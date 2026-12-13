using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Puck.Cli.Motion;

/// <summary>Where a motion scenario stands body 0 before it starts: a point and heading, or a declared spawn point.</summary>
/// <param name="Spawn">The <c>spawnPoints</c> id (<c>body.pose spawn:&lt;id&gt;</c>), or <see langword="null"/> for a point.</param>
/// <param name="X">The world X of a point.</param>
/// <param name="Y">The world Y of a point.</param>
/// <param name="Z">The world Z of a point.</param>
/// <param name="YawDegrees">The heading of a point, in degrees; 0 faces -Z.</param>
public sealed record MotionPose(string? Spawn, double X, double Y, double Z, double YawDegrees) {
    /// <summary>Returns the console line that puts body 0 here.</summary>
    /// <returns>A <c>body.pose</c> line.</returns>
    public string ToConsoleLine() => ((Spawn is null)
        ? string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"body.pose {X} {Y} {Z} {YawDegrees} 0 0 0"
        )
        : $"body.pose spawn:{Spawn} 0"
    );
}
/// <summary>One console line a scenario runs at a tick after its motion starts.</summary>
/// <param name="At">The tick, counted from the scenario's motion start (tick 0).</param>
/// <param name="Run">The console line.</param>
public sealed record MotionStep(int At, string Run);
/// <summary>A point a camera shot frames, named so the shot's judgement can say where it sat on screen.</summary>
/// <param name="Name">The subject's name, as the track's plots label it.</param>
/// <param name="At">The subject's world position, in metres.</param>
public sealed record MotionSubject(string Name, System.Numerics.Vector3 At);
/// <summary>One motion study: a start pose, the console lines that set body 0 up, tick-pinned steps and the ticks to
/// capture.</summary>
/// <param name="Name">The scenario's name; the folder its stills and sheets are written to.</param>
/// <param name="Note">What the scenario shows and what a reviewer looks for.</param>
/// <param name="Setup">The console lines run once body 0 is reset and posed, before it settles: whatever state the world
/// needs the body in before tick 0 (a register written, a form worn). The verb knows nothing of what they mean.</param>
/// <param name="Pose">The start pose.</param>
/// <param name="Settle">The ticks body 0 stands still after the reset and before tick 0, so its animation is at rest.</param>
/// <param name="Tail">The ticks the scenario runs after its last step or capture before the next scenario resets.</param>
/// <param name="Steps">The pinned console lines, by tick.</param>
/// <param name="Capture">The ticks to capture, ascending and distinct, counted from tick 0.</param>
/// <param name="Layout">The <c>views</c> layout this scenario captures through, or <see langword="null"/> for the file's.</param>
/// <param name="Track">Whether the scenario is a camera shot: the first seat's camera is recorded on every tick from tick 0
/// to the last (<c>world.view.trace</c>) and judged (<see cref="MotionCameraTrack"/>), and each still is labelled with what
/// its camera did rather than with the feet.</param>
/// <param name="Subjects">The points the shot frames, whose place on screen its judgement plots; empty for none.</param>
public sealed record MotionScenario(string Name, string Note, IReadOnlyList<string> Setup, MotionPose Pose, int Settle, int Tail, IReadOnlyList<MotionStep> Steps, IReadOnlyList<int> Capture, string? Layout = null, bool Track = false, IReadOnlyList<MotionSubject>? Subjects = null) {
    /// <summary>Gets the last tick, counted from tick 0, at which the scenario does anything.</summary>
    public int LastTick => Math.Max(
        val1: ((Steps.Count == 0) ? 0 : Steps.Max(selector: static step => step.At)),
        val2: Capture[^1]
    );
}
/// <summary>A motion scenario file: the layout the stills are taken in and the scenarios, in run order.</summary>
/// <param name="Layout">The <c>views</c> layout every scenario captures through (<c>view.override layout</c>).</param>
/// <param name="Scenarios">The scenarios.</param>
public sealed record MotionScenarioSet(string Layout, IReadOnlyList<MotionScenario> Scenarios);
/// <summary>
/// Reads a motion scenario file (<c>puck.motion.scenarios.v1</c>), the format <c>puck motion</c> runs. The file is
/// strict JSON, parsed strictly: a member the format does not name is refused. A scenario's <c>setup</c> replaces the
/// file's, which every scenario without one runs.
/// <code>
/// {
///   "schema": "puck.motion.scenarios.v1",
///   "layout": "motion",
///   "settle": 45,
///   "pose": [0, 0, 0, 0],
///   "setup": ["body.register form 1"],
///   "scenarios": [
///     {
///       "name": "walk-start",
///       "note": "What to look for.",
///       "steps": [ { "at": 0, "run": "body.fly 1 0 0 0 0 0 2" } ],
///       "capture": [0, 3, { "from": 6, "to": 30, "step": 6 }]
///     }
///   ]
/// }
/// </code>
/// </summary>
public static partial class MotionScenarioFile {
    /// <summary>The schema string every scenario file carries.</summary>
    public const string Schema = "puck.motion.scenarios.v1";
    /// <summary>The fewest ticks a scenario may settle: the reset's pose, reseed and setup lines need them.</summary>
    public const int MinimumSettle = 8;
    /// <summary>The most ticks any step or capture may be placed after tick 0: five minutes at 30 ticks a second, room for a
    /// whole camera shot.</summary>
    public const int MaximumTick = 9000;

    private static readonly string[] ScenarioMembers = ["capture", "layout", "name", "note", "pose", "settle", "setup", "spawn", "steps", "subjects", "tail", "track"];
    private static readonly string[] SetMembers = ["layout", "pose", "scenarios", "schema", "settle", "setup", "tail"];

    [GeneratedRegex(pattern: "^[a-z0-9]+(-[a-z0-9]+)*$", options: RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    /// <summary>Reads a scenario file's text.</summary>
    /// <param name="json">The file's text.</param>
    /// <param name="set">The scenarios, or <see langword="null"/> when the method returns <see langword="false"/>.</param>
    /// <param name="error">Why the text is not a scenario file, or empty.</param>
    /// <returns><see langword="true"/> when the text is a valid scenario file.</returns>
    public static bool TryParse(string json, [NotNullWhen(returnValue: true)] out MotionScenarioSet? set, out string error) {
        set = null;

        try {
            using var document = JsonDocument.Parse(json: json);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object) {
                error = "the file is not a JSON object";

                return false;
            }
            if (!TryMembers(allowed: SetMembers, element: root, error: out error, where: "the file")) {
                return false;
            }
            if (!root.TryGetProperty(propertyName: "schema", value: out var schema) || (schema.ValueKind != JsonValueKind.String) || (schema.GetString() != Schema)) {
                error = $"the file's schema is not '{Schema}'";

                return false;
            }

            var layout = "motion";

            if (root.TryGetProperty(propertyName: "layout", value: out var layoutValue)) {
                if ((layoutValue.ValueKind != JsonValueKind.String) || string.IsNullOrWhiteSpace(value: layoutValue.GetString())) {
                    error = "layout is a layout name";

                    return false;
                }

                layout = layoutValue.GetString()!;
            }

            var pose = new MotionPose(Spawn: null, X: 0d, Y: 0d, YawDegrees: 0d, Z: 0d);

            if (root.TryGetProperty(propertyName: "pose", value: out var poseValue) && !TryPose(element: poseValue, error: out error, pose: out pose!, where: "the file's pose")) {
                return false;
            }
            if (!TryTicks(defaultValue: 45, element: root, error: out error, name: "settle", value: out var settle, where: "the file") ||
                !TryTicks(defaultValue: 0, element: root, error: out error, name: "tail", value: out var tail, where: "the file")) {
                return false;
            }

            IReadOnlyList<string> setup = [];

            if (root.TryGetProperty(propertyName: "setup", value: out var setupValue) && !TrySetup(element: setupValue, error: out error, lines: out setup, where: "the file")) {
                return false;
            }
            if (!root.TryGetProperty(propertyName: "scenarios", value: out var scenarios) || (scenarios.ValueKind != JsonValueKind.Array) || (scenarios.GetArrayLength() == 0)) {
                error = "scenarios is a non-empty array";

                return false;
            }

            var parsed = new List<MotionScenario>(capacity: scenarios.GetArrayLength());

            foreach (var scenario in scenarios.EnumerateArray()) {
                if (!TryScenario(defaultPose: pose, defaultSettle: settle, defaultSetup: setup, defaultTail: tail, element: scenario, error: out error, scenario: out var one)) {
                    return false;
                }
                if (parsed.Any(predicate: other => (other.Name == one.Name))) {
                    error = $"scenario '{one.Name}' appears twice";

                    return false;
                }

                parsed.Add(item: one);
            }

            set = new MotionScenarioSet(Layout: layout, Scenarios: parsed);
            error = string.Empty;

            return true;
        } catch (JsonException exception) {
            error = $"not JSON: {exception.Message.ReplaceLineEndings(replacementText: " ")}";

            return false;
        }
    }

    private static bool TryMembers(JsonElement element, string[] allowed, string where, out string error) {
        foreach (var member in element.EnumerateObject()) {
            if (!allowed.Contains(value: member.Name, comparer: StringComparer.Ordinal)) {
                error = $"{where} has no member '{member.Name}' (it has {string.Join(separator: ", ", value: allowed)})";

                return false;
            }
        }

        error = string.Empty;

        return true;
    }
    private static bool TryNumber(JsonElement element, string where, out double value, out string error) {
        value = 0d;
        error = string.Empty;

        if ((element.ValueKind != JsonValueKind.Number) || !element.TryGetDouble(value: out value) || !double.IsFinite(d: value)) {
            error = $"{where} is a number";

            return false;
        }

        return true;
    }
    private static bool TryWholeTick(JsonElement element, int maximum, string where, out int value, out string error) {
        value = 0;
        error = string.Empty;

        if ((element.ValueKind != JsonValueKind.Number) || !element.TryGetInt32(value: out value) || (value < 0) || (value > maximum)) {
            error = $"{where} is a whole number of ticks from 0 to {maximum.ToString(provider: CultureInfo.InvariantCulture)}";

            return false;
        }

        return true;
    }
    private static bool TryTicks(JsonElement element, string name, int defaultValue, string where, out int value, out string error) {
        value = defaultValue;
        error = string.Empty;

        return (!element.TryGetProperty(propertyName: name, value: out var member) ||
            TryWholeTick(element: member, error: out error, maximum: MaximumTick, value: out value, where: $"{where}'s {name}"));
    }
    private static bool TryPose(JsonElement element, string where, out MotionPose? pose, out string error) {
        pose = null;

        if ((element.ValueKind != JsonValueKind.Array) || (element.GetArrayLength() != 4)) {
            error = $"{where} is [x, y, z, yawDegrees]";

            return false;
        }

        var numbers = new double[4];
        var index = 0;

        foreach (var number in element.EnumerateArray()) {
            if (!TryNumber(element: number, error: out error, value: out numbers[index], where: $"{where}[{index.ToString(provider: CultureInfo.InvariantCulture)}]")) {
                return false;
            }

            index++;
        }

        pose = new MotionPose(Spawn: null, X: numbers[0], Y: numbers[1], Z: numbers[2], YawDegrees: numbers[3]);
        error = string.Empty;

        return true;
    }
    private static bool TryCapture(JsonElement element, string where, out IReadOnlyList<int> ticks, out string error) {
        ticks = [];

        if ((element.ValueKind != JsonValueKind.Array) || (element.GetArrayLength() == 0)) {
            error = $"{where} is a non-empty array of ticks and {{from, to, step}} ranges";

            return false;
        }

        var found = new SortedSet<int>();

        foreach (var item in element.EnumerateArray()) {
            if (item.ValueKind == JsonValueKind.Object) {
                if (!TryMembers(allowed: ["from", "step", "to"], element: item, error: out error, where: $"{where}'s range")) {
                    return false;
                }
                if (!item.TryGetProperty(propertyName: "from", value: out var from) ||
                    !item.TryGetProperty(propertyName: "to", value: out var to) ||
                    !item.TryGetProperty(propertyName: "step", value: out var step) ||
                    !TryWholeTick(element: from, error: out error, maximum: MaximumTick, value: out var first, where: $"{where}'s range from") ||
                    !TryWholeTick(element: to, error: out error, maximum: MaximumTick, value: out var last, where: $"{where}'s range to") ||
                    !TryWholeTick(element: step, error: out error, maximum: MaximumTick, value: out var every, where: $"{where}'s range step")) {
                    error = ((error.Length == 0) ? $"{where}'s range names from, to and step" : error);

                    return false;
                }
                if ((every == 0) || (last < first)) {
                    error = $"{where}'s range steps forward by at least one tick from 'from' up to 'to'";

                    return false;
                }

                for (var tick = first; (tick <= last); tick += every) {
                    _ = found.Add(item: tick);
                }
            } else if (TryWholeTick(element: item, error: out error, maximum: MaximumTick, value: out var one, where: $"{where}'s tick")) {
                _ = found.Add(item: one);
            } else {
                return false;
            }
        }

        ticks = [.. found];
        error = string.Empty;

        return true;
    }
    private static bool TrySteps(JsonElement element, string where, out IReadOnlyList<MotionStep> steps, out string error) {
        steps = [];
        error = string.Empty;

        if (element.ValueKind != JsonValueKind.Array) {
            error = $"{where} is an array of {{at, run}}";

            return false;
        }

        var found = new List<MotionStep>();

        foreach (var item in element.EnumerateArray()) {
            if ((item.ValueKind != JsonValueKind.Object) ||
                !TryMembers(allowed: ["at", "run"], element: item, error: out error, where: $"{where}'s step") ||
                !item.TryGetProperty(propertyName: "at", value: out var at) ||
                !TryWholeTick(element: at, error: out error, maximum: MaximumTick, value: out var tick, where: $"{where}'s step at") ||
                !item.TryGetProperty(propertyName: "run", value: out var run) ||
                (run.ValueKind != JsonValueKind.String) ||
                string.IsNullOrWhiteSpace(value: run.GetString())) {
                error = ((error.Length == 0) ? $"{where}'s step is {{\"at\": <tick>, \"run\": \"<console line>\"}}" : error);

                return false;
            }

            var line = run.GetString()!.Trim();

            if (!TryPinnable(error: out error, line: line, where: $"{where}'s step")) {
                return false;
            }

            found.Add(item: new MotionStep(At: tick, Run: line));
        }

        steps = [.. found.OrderBy(keySelector: static step => step.At)];

        return true;
    }
    private static bool TrySetup(JsonElement element, string where, out IReadOnlyList<string> lines, out string error) {
        lines = [];
        error = string.Empty;

        if (element.ValueKind != JsonValueKind.Array) {
            error = $"{where}'s setup is an array of console lines";

            return false;
        }

        var found = new List<string>(capacity: element.GetArrayLength());

        foreach (var item in element.EnumerateArray()) {
            if ((item.ValueKind != JsonValueKind.String) || string.IsNullOrWhiteSpace(value: item.GetString())) {
                error = $"{where}'s setup is an array of console lines";

                return false;
            }

            var line = item.GetString()!.Trim();

            if (!TryPinnable(error: out error, line: line, where: $"{where}'s setup line")) {
                return false;
            }

            found.Add(item: line);
        }

        lines = found;

        return true;
    }
    // Whether a console line runs as one pinned line: the verbs that wait, quit or capture belong to the run itself.
    private static bool TryPinnable(string line, string where, out string error) {
        var verb = line.Split(count: 2, separator: [' ', '\t'])[0];

        if ((line.IndexOfAny(anyOf: ['\r', '\n']) >= 0) || verb.Equals(comparisonType: StringComparison.OrdinalIgnoreCase, value: "world.at") ||
            verb.Equals(comparisonType: StringComparison.OrdinalIgnoreCase, value: "world.wait") || verb.Equals(comparisonType: StringComparison.OrdinalIgnoreCase, value: "quit") ||
            verb.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: "world.screenshot")) {
            error = $"{where} '{line}' is not a single pinnable line (world.at, world.wait, quit and world.screenshot belong to the verb; list the tick under capture)";

            return false;
        }

        error = string.Empty;

        return true;
    }
    private static bool TryScenario(JsonElement element, MotionPose defaultPose, int defaultSettle, IReadOnlyList<string> defaultSetup, int defaultTail, out MotionScenario scenario, out string error) {
        scenario = null!;

        if (element.ValueKind != JsonValueKind.Object) {
            error = "a scenario is a JSON object";

            return false;
        }
        if (!TryMembers(allowed: ScenarioMembers, element: element, error: out error, where: "a scenario")) {
            return false;
        }
        if (!element.TryGetProperty(propertyName: "name", value: out var nameValue) || (nameValue.ValueKind != JsonValueKind.String) || !NamePattern().IsMatch(input: nameValue.GetString()!)) {
            error = "a scenario's name is lowercase words joined by hyphens";

            return false;
        }

        var name = nameValue.GetString()!;
        var where = $"scenario '{name}'";
        var note = string.Empty;
        var setup = defaultSetup;
        var pose = defaultPose;
        string? layout = null;

        if (element.TryGetProperty(propertyName: "layout", value: out var layoutValue)) {
            if ((layoutValue.ValueKind != JsonValueKind.String) || string.IsNullOrWhiteSpace(value: layoutValue.GetString())) {
                error = $"{where}'s layout is a layout name";

                return false;
            }

            layout = layoutValue.GetString();
        }
        if (element.TryGetProperty(propertyName: "note", value: out var noteValue)) {
            if (noteValue.ValueKind != JsonValueKind.String) {
                error = $"{where}'s note is text";

                return false;
            }

            note = noteValue.GetString()!;
        }
        if (element.TryGetProperty(propertyName: "setup", value: out var setupValue) && !TrySetup(element: setupValue, error: out error, lines: out setup, where: where)) {
            return false;
        }
        if (element.TryGetProperty(propertyName: "pose", value: out var poseValue) && !TryPose(element: poseValue, error: out error, pose: out pose!, where: $"{where}'s pose")) {
            return false;
        }
        if (element.TryGetProperty(propertyName: "spawn", value: out var spawn)) {
            if ((spawn.ValueKind != JsonValueKind.String) || string.IsNullOrWhiteSpace(value: spawn.GetString()) || element.TryGetProperty(propertyName: "pose", value: out _)) {
                error = $"{where}'s spawn is a spawnPoints id, and replaces pose";

                return false;
            }

            pose = new MotionPose(Spawn: spawn.GetString(), X: 0d, Y: 0d, Z: 0d, YawDegrees: 0d);
        }
        if (!TryTicks(defaultValue: defaultSettle, element: element, error: out error, name: "settle", value: out var settle, where: where) ||
            !TryTicks(defaultValue: defaultTail, element: element, error: out error, name: "tail", value: out var tail, where: where)) {
            return false;
        }
        if (settle < MinimumSettle) {
            error = $"{where}'s settle is at least {MinimumSettle.ToString(provider: CultureInfo.InvariantCulture)} ticks";

            return false;
        }

        IReadOnlyList<MotionStep> steps = [];

        if (element.TryGetProperty(propertyName: "steps", value: out var stepsValue) && !TrySteps(element: stepsValue, error: out error, steps: out steps, where: where)) {
            return false;
        }
        if (!element.TryGetProperty(propertyName: "capture", value: out var captureValue)) {
            error = $"{where} names no capture ticks";

            return false;
        }
        if (!TryCapture(element: captureValue, error: out error, ticks: out var capture, where: $"{where}'s capture")) {
            return false;
        }

        var track = false;

        if (element.TryGetProperty(propertyName: "track", value: out var trackValue)) {
            if (trackValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) {
                error = $"{where}'s track is true or false";

                return false;
            }

            track = trackValue.GetBoolean();
        }

        var subjects = new List<MotionSubject>();

        if (element.TryGetProperty(propertyName: "subjects", value: out var subjectsValue)) {
            if (!track || (subjectsValue.ValueKind != JsonValueKind.Object)) {
                error = $"{where}'s subjects is an object of names to [x, y, z], and belongs to a scenario whose track is true";

                return false;
            }

            foreach (var subject in subjectsValue.EnumerateObject()) {
                var at = new double[3];

                if ((subject.Value.ValueKind != JsonValueKind.Array) || (subject.Value.GetArrayLength() != 3)) {
                    error = $"{where}'s subject '{subject.Name}' is [x, y, z]";

                    return false;
                }
                for (var index = 0; (index < 3); index++) {
                    if (!TryNumber(element: subject.Value[index], error: out error, value: out at[index], where: $"{where}'s subject '{subject.Name}'[{index.ToString(provider: CultureInfo.InvariantCulture)}]")) {
                        return false;
                    }
                }

                subjects.Add(item: new MotionSubject(At: new System.Numerics.Vector3(x: (float)at[0], y: (float)at[1], z: (float)at[2]), Name: subject.Name));
            }
        }

        scenario = new MotionScenario(Capture: capture, Setup: setup, Layout: layout, Name: name, Note: note, Pose: pose, Settle: settle, Steps: steps, Subjects: subjects, Tail: tail, Track: track);
        error = string.Empty;

        return true;
    }
}
