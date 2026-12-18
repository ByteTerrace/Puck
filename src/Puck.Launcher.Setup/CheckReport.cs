using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace Puck.Launcher.Setup;

/// <summary>A result and the observations that support it.</summary>
public sealed record CheckRow(string Status, string Detail, object? Numbers = null);
/// <summary>The measurements and limits of one installed-player check.</summary>
public sealed class CheckReport {
    private static readonly string[] Names = ["install", "first", "repeat", "window", "frames", "memory", "input", "controllers", "pad", "mouse", "touch", "captures", "update", "resume", "cleanup"];
    private static readonly JsonSerializerOptions Json = new(defaults: JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };

    /// <summary>Gets the document format.</summary>
    public string Schema => "puck.installed-check.v1";

    /// <summary>Gets when the check started.</summary>
    public DateTimeOffset Started { get; } = DateTimeOffset.UtcNow;

    /// <summary>Gets the host operating system.</summary>
    public string SystemName => System.Runtime.InteropServices.RuntimeInformation.OSDescription;
    /// <summary>Gets whether display delivery was verified.</summary>
    public string Delivery => "unknown";
    /// <summary>Gets the disposition of the performance qualification.</summary>
    public string Qualification => "withheld";

    /// <summary>Gets each basic check by name.</summary>
    public Dictionary<string, CheckRow> Checks { get; } = Names.ToDictionary(keySelector: name => name, elementSelector: _ => new CheckRow("blocked", "No installed player observation."));
    /// <summary>Gets the per-launch evidence in order.</summary>
    public List<StartEvidence> Starts { get; } = [];
    /// <summary>Gets the Steam Deck review checklist.</summary>
    public Dictionary<string, CheckRow> Deck { get; } = new() {
        ["defaultLayout"] = new("manual", "Reach all content with the default layout and no configuration. The input fixture has separate controls."),
        ["glyphs"] = new("manual", "Match the active controller. Check for keyboard prompts when mixing stick and trackpad."),
        ["textEntry"] = new("manual", "Required text must automatically open ShowFloatingGamepadTextInput or ShowGamepadTextInput, or offer built-in controller-only entry in the player's language outside Steam."),
        ["warnings"] = new("manual", "Look for hardware or distribution warnings during startup."),
        ["launcher"] = new("manual", "Check every installer and launcher window with a controller. The installed stub has no interactive steps."),
        ["display"] = new("blocked", "No window measurement."),
        ["text"] = new("manual", "At 1280x800 inspect the smallest characters (9 px minimum, 12 px recommended) at 30 cm. Check text size and contrast options."),
        ["vulkan"] = new("blocked", "No renderer observation."),
        ["offline"] = new("manual", "The update feed is disconnected during starts. Test all single-player content offline with a fresh account."),
        ["performance"] = new("unverified", "Valve requires 30 fps at 800p by default. Host intervals cannot prove display delivery."),
    };

    /// <summary>Gets the limits on what these measurements establish.</summary>
    public string[] Limits => [
        "Desktop Mode cannot certify Steam's Gaming Mode layout, hardware touch or mouse, haptics, tilt, battery life, comfort or feel.",
        "Presented PNGs and engine timestamps do not prove scanout. No performance verdict without validated display feedback.",
        "Only private Puck and Mesa caches are isolated. Other driver and operating system caches may be warm."
    ];

    /// <summary>Records a measured result.</summary>
    public void Record(string name, bool passed, string detail, object? numbers = null) =>
        Checks[name] = new CheckRow(Detail: detail, Numbers: numbers, Status: (passed ? "pass" : "fail"));
    /// <summary>Names a missing prerequisite.</summary>
    public void Block(string name, string reason) => Checks[name] = new CheckRow("blocked", reason);
    /// <summary>Checks both pointer transitions, including the absence of a contact after lift.</summary>
    public void MeasurePointers(string down, string up, string press, string release) {
        Record(name: "touch", passed: ((down == "[world.view.touch: p1 touch1 at 37,39]") && (up == "[world.view.touch: no contact down]")),
            detail: $"{down} {up}", numbers: new { x = 37, y = 39 });
        Record(name: "mouse", passed: (press.Contains(comparisonType: StringComparison.Ordinal, value: " buttons=L ") && release.Contains(comparisonType: StringComparison.Ordinal, value: " buttons=- ")),
            detail: $"{press} {release}", numbers: new { button = 1 });
    }
    /// <summary>Checks the player's response to separate trials of both sticks before or after a measured sleep.</summary>
    public void MeasureMotion(string initial, string moved, string camera, string turned, string transport, double? sleptSeconds = null) {
        var (metres, yawDegrees) = CheckInput.Delta(camera: camera, initial: initial, moved: moved, turned: turned);
        Record(name: (sleptSeconds.HasValue ? "resume" : "pad"), passed: ((metres > 0.1) && (yawDegrees > 2) && (sleptSeconds is null or > 1)),
            detail: transport, numbers: new { metres, yawDegrees, sleptSeconds });
    }
    /// <summary>Evaluates a Gallery or input launch.</summary>
    public void Measure(StartEvidence evidence) {
        if (evidence.Name == "input") {
            var controllers = evidence.Controllers;
            var inventory = controllers.FirstOrDefault(predicate: line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[world.devices:"));
            var error = controllers.FirstOrDefault(predicate: line => line.Contains(comparisonType: StringComparison.Ordinal, value: "enumeration failed"));

            Record(name: "controllers", passed: ((inventory is not null) && (error is null)), detail: (error ?? (inventory ?? "Missing device inventory.")),
                numbers: new { connected = Regex.Count(input: (inventory ?? ""), pattern: @"gamepad\d+ '"), decisions = controllers.ToArray() });
            var complete = ((evidence.Failure is null) && (evidence.ExitCode == 0) && (evidence.Summaries.Count == 2) &&
                (Checks["controllers"].Status == "pass") && (Checks["mouse"].Status == "pass") && (Checks["touch"].Status == "pass"));

            Record(name: "input", passed: complete, detail: (evidence.Failure ?? "Controller inventory and pointer probes in the private input world. Pad and sleep have separate results."),
                numbers: new { evidence.ExitCode, summaries = evidence.Summaries.Count });
            return;
        }
        var first = (evidence.Name == "first");
        var limit = (first ? 30 : 15);
        var active = evidence.Settings.Any(predicate: line => Regex.IsMatch(input: line, pattern: @"^\[world.players: p1 [^|]* active\("));
        var booted = (active && !evidence.Compiled && (evidence.Failure is null) && (evidence.ExitCode == 0) && (evidence.Version is not null) && (evidence.Summaries.Count == 2));
        var valid = ((evidence.WaitSeconds is >= 0 and <= 2) && (evidence.ResponsiveSeconds <= limit) && (evidence.DrawnSeconds <= limit));
        var cache = (first ? ((evidence.PipelineFiles == 0) && (evidence.MesaFiles == 0)) : (evidence.PipelineFiles > 0));

        Record(name: evidence.Name, passed: (booted && valid && cache), detail: (evidence.Failure ?? (cache
            ? "Wait image within 2 s of window open and responsive drawn world from stub launch. Two full minute summaries required."
            : "Cache state does not demonstrate the requested start.")), numbers: new {
                active,
                evidence.Compiled,
                evidence.WaitSeconds,
                evidence.ResponsiveSeconds,
                evidence.DrawnSeconds,
                limitSeconds = limit,
                evidence.FirstFrameSeconds,
                evidence.PipelineFiles,
                evidence.MesaFiles,
                evidence.ExitCode
            });
        var vulkan = (evidence.Graphics?.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: "[run: graphics vulkan ") == true);
        var windowed = (evidence.Window?.Contains(comparisonType: StringComparison.Ordinal, value: "fullscreen=off") == true);
        var opened = (windowed && vulkan && (evidence.FirstFrameSeconds >= 0));

        if (first || (Checks["window"].Status != "fail")) {
            Record(name: "window", passed: opened, detail: $"{evidence.Graphics} {evidence.Window}", numbers: new { evidence.FirstFrameSeconds });
        }
        if (first) {
            Deck["vulkan"] = new CheckRow((vulkan ? "pass" : "fail"), (evidence.Graphics ?? "No GPU reported."));
            Deck["display"] = ((evidence.Profile?.Contains(comparisonType: StringComparison.Ordinal, value: "profile=steamdeck ") == true)
                ? new CheckRow((Regex.IsMatch(input: (evidence.Window ?? ""), pattern: @"size=1280x(800|720) ") ? "pass" : "fail"),
                (evidence.Window ?? "No default window measurement."))
                : new CheckRow("unverified", "Run the default window on the Deck to check for 1280x800 or 1280x720."));
        }
        if (!first) { MemoryBars(evidence: evidence); FrameBar(evidence: evidence); }
    }

    private void MemoryBars(StartEvidence evidence) {
        var pools = new List<object>();
        var ok = true;

        foreach (var pool in new[] { "host", "device" }) {
            var cap = Regex.Match(input: (evidence.Profile ?? ""), pattern: (pool + @"-memory-cap=(\d+)MiB"));

            if (!cap.Success) {
                ok &= ((pool == "device") && (evidence.Profile?.Contains(comparisonType: StringComparison.Ordinal, value: "device-memory-cap=none") == true));
                continue;
            }
            var bar = (long.Parse(s: cap.Groups[1].Value, provider: CultureInfo.InvariantCulture) << 20);
            var pattern = ((pool == "host") ? @"bar-held=(\d+) bar-peak=(\d+)" : @"held=(\d+) peak=(\d+)");
            var row = Regex.Match(input: (evidence.Memory ?? ""), pattern: ((("pool " + pool) + @" [^|]*?complete=yes [^|]*?") + pattern));

            if (!row.Success) { ok = false; continue; }
            var held = long.Parse(s: row.Groups[1].Value, provider: CultureInfo.InvariantCulture);
            var peak = long.Parse(s: row.Groups[2].Value, provider: CultureInfo.InvariantCulture);

            pools.Add(item: new { pool, heldBytes = held, settledBytes = (evidence.Settled ? held : (long?)null), peakBytes = peak, barBytes = bar, evidence.Name });
            ok &= ((held > 0) && (peak >= held) && (peak <= bar));
        }
        Record(name: "memory", passed: (ok && evidence.Settled && (pools.Count > 0)), detail: (evidence.Settled
            ? "Compare the settled and peak charges with all authored caps. Unified memory uses the host bar."
            : $"No settled reading: {(evidence.Waiting ?? "no frame reading")}. Current charges and peak values are retained."), numbers: pools);
    }

    internal static int Rate(string? bar) => (int.TryParse(s: Regex.Match(input: (bar ?? ""), pattern: @", (\d+) Hz").Groups[1].Value, provider: CultureInfo.InvariantCulture, result: out var hz) ? hz : 0);

    private void FrameBar(StartEvidence evidence) {
        var hz = Rate(bar: evidence.Bar);
        var size = Regex.Match(input: (evidence.Bar ?? ""), pattern: @"(?:asked |window )(\d+x\d+)").Groups[1].Value;
        var samples = evidence.Intervals.Values.ToArray();

        if ((hz <= 0) || (size.Length == 0) || (samples.Length != 600) || samples.Any(predicate: value => (value <= 0)) ||
            ((evidence.Intervals.Keys.Last() - evidence.Intervals.Keys.First()) != 599) ||
            (evidence.Window?.Contains(comparisonType: StringComparison.Ordinal, value: $"size={size} ") != true)) {
            Record(name: "frames", passed: false, detail: "Need 600 consecutive host intervals at the profile's actual size.", numbers: new { hz, size, count = samples.Length, evidence.FrameSummary });
            return;
        }
        var missed = 0;
        var longest = 0;
        var streak = 0;

        foreach (var ms in samples) {
            var lost = Math.Max(val1: 0, val2: (((int)Math.Round(a: ((ms * hz) / 1000))) - 1));

            missed += lost;
            streak = ((lost > 0) ? (streak + lost) : 0);
            longest = Math.Max(val1: longest, val2: streak);
        }
        Array.Sort(array: samples);
        var settled = evidence.Settled;

        Record(name: "frames", passed: settled, detail: ((settled ? "Sample complete." : $"Not settled when sampled: {evidence.Waiting}.") + " Misses are estimates from host iterations rounded to target periods. No delivery or rate verdict."), numbers: new {
            size,
            hz,
            count = samples.Length,
            hostHz = (1000 / samples.Average()),
            p50Ms = samples[299],
            p99Ms = samples[593],
            maximumMs = samples[^1],
            stallsOver250Ms = samples.Count(predicate: ms => (ms > 250)),
            estimatedMissedSlots = missed,
            longestMissedRun = longest,
            grids = evidence.Settings.Where(predicate: line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[world.render-scale:")).ToArray(),
            raw = evidence.FrameSummary
        });
    }

    /// <summary>Writes one JSON report and returns its exit code.</summary>
    public int Write(Stream output) {
        JsonSerializer.Serialize(options: Json, utf8Json: output, value: this);
        return (Checks.Values.Any(predicate: row => (row.Status == "fail")) ? 1 : (Checks.Values.Any(predicate: row => (row.Status == "blocked")) ? 3 : 0));
    }
}
/// <summary>The observations of one launch from the stub.</summary>
public sealed class StartEvidence(string name) {
    /// <summary>Gets the purpose of this launch.</summary>
    public string Name { get; } = name;
    /// <summary>Gets the launch log milestones.</summary>
    public List<string> Stages { get; } = [];
    /// <summary>Gets the first two minute summaries.</summary>
    public List<string> Summaries { get; } = [];
    /// <summary>Gets device decisions from the player.</summary>
    public List<string> Controllers { get; } = [];
    /// <summary>Gets the live presentation settings.</summary>
    public List<string> Settings { get; } = [];
    /// <summary>Gets the tail of a failed run.</summary>
    public List<string> Errors { get; } = [];

    /// <summary>Gets or sets whether the player logged a device-side shader compile.</summary>
    public bool Compiled { get; set; }
    /// <summary>Gets or sets the prior pipeline file count.</summary>
    public int PipelineFiles { get; set; }
    /// <summary>Gets or sets the prior Mesa cache file count.</summary>
    public int MesaFiles { get; set; }
    /// <summary>Gets or sets time from stub start to a responsive world.</summary>
    public double? ResponsiveSeconds { get; set; }
    /// <summary>Gets or sets time to the first frame.</summary>
    public double? FirstFrameSeconds { get; set; }
    /// <summary>Gets or sets time from window open to wait screen.</summary>
    public double? WaitSeconds { get; set; }
    /// <summary>Gets or sets time to a current world image.</summary>
    public double? DrawnSeconds { get; set; }
    /// <summary>Gets or sets the release the child identified.</summary>
    public string? Version { get; set; }
    /// <summary>Gets or sets the window placement.</summary>
    public string? Window { get; set; }
    /// <summary>Gets or sets the device and backend.</summary>
    public string? Graphics { get; set; }
    /// <summary>Gets or sets the active device profile.</summary>
    public string? Profile { get; set; }
    /// <summary>Gets or sets the resolved frame bar.</summary>
    public string? Bar { get; set; }
    /// <summary>Gets or sets the stub exit code.</summary>
    public int? ExitCode { get; set; }
    /// <summary>Gets or sets the cause of interruption.</summary>
    public string? Failure { get; set; }

    internal bool Settled => (FrameSummary?.StartsWith(comparisonType: StringComparison.Ordinal, value: "[host.frames: 600 iterations, settled,") == true);

    /// <summary>Gets what the player said was still moving when the frames were read: the first reason of the frame
    /// summary's <c>partial(...)</c> stamp, or <see langword="null"/> when it was settled or never read.</summary>
    public string? Waiting {
        get {
            const string Stamp = ", partial(";

            if ((FrameSummary is not { } summary) || (summary.IndexOf(comparisonType: StringComparison.Ordinal, value: Stamp) is not (>= 0 and var start))) { return null; }
            var text = summary.AsSpan(start: (start + Stamp.Length));
            var depth = 0;
            var end = 0;

            for (; ((end < text.Length) && !((depth == 0) && (text[end] is ')' or ';'))); end++) {
                depth += text[end] switch { '(' => 1, ')' => -1, _ => 0 };
            }
            var reason = text[..end].Trim();

            return ((reason.Length > 240) ? $"{reason[..240]}…" : reason.ToString());
        }
    }
    /// <summary>Gets or sets the original host iteration summary.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? FrameSummary { get; set; }
    /// <summary>Gets or sets the host memory census.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Memory { get; set; }

    /// <summary>Gets the host intervals in milliseconds, ordered by iteration.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public SortedDictionary<long, double> Intervals { get; } = [];
}
