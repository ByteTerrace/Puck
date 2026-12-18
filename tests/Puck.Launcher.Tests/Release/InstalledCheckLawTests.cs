using System.Diagnostics;
using System.Text.Json;
using Puck.Launcher.Setup;
using Xunit;

namespace Puck.Launcher.Tests.Release;

public sealed class InstalledCheckLawTests {
    [Theory]
    [InlineData("first", 30, 2, "pass")]
    [InlineData("first", 30.01, 2, "fail")]
    [InlineData("repeat", 15, 2, "pass")]
    [InlineData("repeat", 15.01, 2, "fail")]
    [InlineData("repeat", 14, 2.01, "fail")]
    public void StartNeedsTheWindowAndResponsiveWorld(string name, double ready, double wait, string status) {
        var report = new CheckReport();
        var start = Gallery(name);
        start.ResponsiveSeconds = ready;
        start.WaitSeconds = wait;
        report.Measure(start);
        Assert.Equal(status, report.Checks[name].Status);
        Assert.Equal("pass", report.Checks["window"].Status);
        start.Graphics = "[run: graphics directx on test]";
        start.DrawnSeconds = null;
        report.Measure(start);
        Assert.Equal("fail", report.Checks["window"].Status);
        Assert.Equal("fail", report.Checks[name].Status);
    }

    private static StartEvidence Gallery(string name) => new(name) {
        Version = "1.0.0", DrawnSeconds = 4, FirstFrameSeconds = 2, ExitCode = 0,
        WaitSeconds = 1, ResponsiveSeconds = 5, PipelineFiles = name == "first" ? 0 : 2,
        Window = "[world.window: size=1280x800 at=0,0 fullscreen=off]",
        Bar = "[world.host] window 1280x800: the frame bar of the device profile 'steamdeck' (adapter 'test'), 45 Hz",
        Profile = "[world.device-profile: profile=steamdeck source=auto adapter=test table=high device-memory-cap=none host-memory-cap=10240MiB]",
        Graphics = "[run: graphics vulkan on test]",
        Memory = "[host.memory: process ws=200 | pool host physical=10 complete=yes held=100 peak=110 bar-held=103 bar-peak=120]",
        FrameSummary = "[host.frames: 600 iterations, settled, test]",
        Settings = { "[world.players: p1 Check active(none) pos=(0.00, 0.00)]" },
        Summaries = { "[run: 2600 frames in 60 s]", "[run: 2700 frames in 60 s]" }
    };

    [Fact]
    public void TimingNeverCertifiesDeliveryAndMemoryUsesTheAuthoredBar() {
        var report = new CheckReport();
        var start = Gallery("repeat");
        for (var index = 0; index < 600; index++) { start.Intervals[index] = 1000d / 45; }
        start.Intervals[100] = 300;
        report.Measure(start);
        Assert.Equal("pass", report.Checks["memory"].Status);
        Assert.Equal("pass", report.Checks["frames"].Status);
        Assert.Equal("withheld", report.Qualification);
        Assert.Contains("300", JsonSerializer.Serialize(report.Checks["frames"].Numbers));
        start.Memory = start.Memory!.Replace("bar-peak=120", "bar-peak=10737418241", StringComparison.Ordinal);
        start.Window = "[world.window: size=1280x720 fullscreen=off]";
        report.Measure(start);
        Assert.Equal("fail", report.Checks["memory"].Status);
        Assert.Equal("fail", report.Checks["frames"].Status);
    }

    [Fact]
    public void ACameraWithoutAnActivePlayerDoesNotProvePlayability() {
        var report = new CheckReport();
        var run = Gallery("first");
        run.Settings.Clear();
        run.Settings.Add("[world.players: p1 pending]");
        report.Measure(run);
        Assert.Equal("fail", report.Checks["first"].Status);
    }

    [Fact]
    public void FramesThatRepeatAStaleImageAreNotACompleteSample() {
        var report = new CheckReport();
        var run = Gallery("repeat");
        run.FrameSummary = "[host.frames: 600 iterations, partial(engine: waiting for residency)]";
        for (var index = 0; index < 600; index++) { run.Intervals[index] = 22.22; }
        report.Measure(run);
        Assert.Equal("fail", report.Checks["frames"].Status);
    }

    [Fact]
    public void CheckIsNeverAnInstallOrRemoval() {
        Assert.Equal(expected: "Check", actual: SetupArguments.Parse(args: ["--check"]).Action.ToString());
        Assert.Throws<ArgumentException>(testCode: () => SetupArguments.Parse(args: ["--check", "--uninstall"]));
        Assert.Throws<ArgumentException>(testCode: () => SetupArguments.Parse(args: ["--uninstall", "--check"]));
    }

    [Fact]
    public async Task MissingInstallStillLeavesOneHonestReportAndNoInstall() {
        using var temp = new TempStagingRoot();
        var install = Path.Combine(temp.RootPath, "no player");
        var file = Path.Combine(temp.RootPath, "my check.json");
        var start = new ProcessStartInfo("dotnet") {
            ArgumentList = { typeof(SetupArguments).Assembly.Location, "--to", install, "--check", file },
            UseShellExecute = false,
        };
        using var process = Process.Start(start)!;

        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, process.ExitCode);
        Assert.False(Directory.Exists(install));
        using var report = JsonDocument.Parse(File.ReadAllText(file));
        var checks = report.RootElement.GetProperty("checks");

        foreach (var name in new[] { "install", "first", "repeat", "window", "frames", "memory", "controllers", "pad", "mouse", "touch", "captures", "update", "resume" }) {
            var row = checks.GetProperty(name);
            Assert.Contains(row.GetProperty("status").GetString(), new[] { "fail", "blocked" });
            Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("detail").GetString()));
        }
        Assert.Contains("Gaming Mode", report.RootElement.GetProperty("limits").GetRawText());
        Assert.Equal("unknown", report.RootElement.GetProperty("delivery").GetString());
    }
}
