using System.Text.Json;
using System.Text.Encodings.Web;

namespace Puck.Launcher.Setup;

/// <summary>A result and the observations that support it.</summary>
public sealed record CheckRow(string Status, string Detail, object? Numbers = null);

/// <summary>The measurements and limits of one installed-player check.</summary>
public sealed class CheckReport {
    private static readonly string[] Names = ["install", "first", "repeat", "window", "frames", "memory", "controllers", "pad", "mouse", "touch", "captures", "update", "resume", "cleanup"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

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
    public Dictionary<string, CheckRow> Checks { get; } = Names.ToDictionary(name => name, _ => new CheckRow("blocked", "No installed player observation."));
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
        Checks[name] = new CheckRow(passed ? "pass" : "fail", detail, numbers);

    /// <summary>Names a missing prerequisite.</summary>
    public void Block(string name, string reason) => Checks[name] = new CheckRow("blocked", reason);

    /// <summary>Evaluates a Gallery launch.</summary>
    public void Measure(StartEvidence evidence) {
        // Missing observations cannot pass.
    }

    /// <summary>Writes one JSON report and returns its exit code.</summary>
    public int Write(Stream output) {
        JsonSerializer.Serialize(output, this, Json);
        return Checks.Values.Any(row => row.Status == "fail") ? 1 : Checks.Values.Any(row => row.Status == "blocked") ? 3 : 0;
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
    [System.Text.Json.Serialization.JsonIgnore]
    /// <summary>Gets or sets the original host iteration summary.</summary>
    public string? FrameSummary { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    /// <summary>Gets or sets the host memory census.</summary>
    public string? Memory { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    /// <summary>Gets the host intervals in milliseconds, ordered by iteration.</summary>
    public SortedDictionary<long, double> Intervals { get; } = [];
}
