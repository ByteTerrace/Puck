using System.Diagnostics;
using System.Text.Json;
using Puck.Launcher.Setup;
using Xunit;

namespace Puck.Launcher.Tests.Release;

public sealed class InstalledCheckLawTests {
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
