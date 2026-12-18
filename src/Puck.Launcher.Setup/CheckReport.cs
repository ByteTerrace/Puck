using System.Text.Json;
using System.Text.Encodings.Web;

namespace Puck.Launcher.Setup;

internal sealed record CheckRow(string Status, string Detail, object? Numbers = null);

internal sealed class CheckReport {
    private static readonly string[] Names = ["install", "first", "repeat", "window", "frames", "memory", "controllers", "pad", "mouse", "touch", "captures", "update", "resume", "cleanup"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string Schema => "puck.installed-check.v1";
    public DateTimeOffset Started { get; } = DateTimeOffset.UtcNow;
    public string SystemName => System.Runtime.InteropServices.RuntimeInformation.OSDescription;
    public string Session => Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? (OperatingSystem.IsWindows() ? "Windows" : "unknown");
    public string Delivery => "unknown";
    public string Qualification => "withheld";
    public Dictionary<string, CheckRow> Checks { get; } = Names.ToDictionary(name => name, _ => new CheckRow("blocked", "No installed player observation."));
    public List<StartEvidence> Starts { get; } = [];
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
    public string[] Limits => [
        "Desktop Mode cannot certify Steam's Gaming Mode layout, hardware touch or mouse, haptics, tilt, battery life, comfort or feel.",
        "Presented PNGs and engine timestamps do not prove scanout. No performance verdict without validated display feedback.",
        "Only private Puck and Mesa caches are isolated. Other driver and operating system caches may be warm."
    ];

    public void Record(string name, bool passed, string detail, object? numbers = null) =>
        Checks[name] = new CheckRow(passed ? "pass" : "fail", detail, numbers);

    public void Block(string name, string reason) => Checks[name] = new CheckRow("blocked", reason);

    public void Measure(StartEvidence evidence) {
        // Missing observations cannot pass.
    }

    public int Write(Stream output) {
        JsonSerializer.Serialize(output, this, Json);
        return Checks.Values.Any(row => row.Status == "fail") ? 1 : Checks.Values.Any(row => row.Status == "blocked") ? 3 : 0;
    }
}

internal sealed class StartEvidence(string name) {
    public string Name { get; } = name;
    public List<string> Stages { get; } = [];
    public List<string> Summaries { get; } = [];
    public List<string> Controllers { get; } = [];
    public List<string> Settings { get; } = [];
    public List<string> Errors { get; } = [];
    public int PipelineFiles { get; set; }
    public int MesaFiles { get; set; }
    public double? ResponsiveSeconds { get; set; }
    public double? FirstFrameSeconds { get; set; }
    public double? WaitSeconds { get; set; }
    public double? DrawnSeconds { get; set; }
    public string? Version { get; set; }
    public string? Window { get; set; }
    public string? Graphics { get; set; }
    public string? Profile { get; set; }
    public string? Bar { get; set; }
    public int? ExitCode { get; set; }
    public string? Failure { get; set; }
    internal string? FrameSummary { get; set; }
    internal string? Memory { get; set; }
    internal SortedDictionary<long, double> Intervals { get; } = [];
}
