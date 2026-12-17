using Puck.Cli.Sweep;
using Puck.Confinement;

using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>
/// CONTRACT UNDER TEST: <c>SweepWorld</c> starts no World child when it cannot open the logs that child would write to,
/// and closes the log it had opened.
/// </summary>
public sealed class SweepWorldLawTests : IDisposable {
    private readonly string m_directory = Directory.CreateTempSubdirectory(prefix: "puck-sweep-world-law-").FullName;

    public void Dispose() {
        ConfinedDirectory.RemoveTree(path: m_directory);
    }

    // Synthetic missing executable. A premature spawn fails synchronously, even if the launcher
    // would have stopped a real child before it wrote anything.
    private WorldLaunchRequest Request(string state) => new(Artifact: Path.Combine(m_directory, "Puck.World.dll"), Step: "sweep-test") {
        Executable = Path.Combine(path1: m_directory, path2: "missing-world-host"),
        Arguments = ["--unpaced", "true", "--paused"],
        ExitAfterSeconds = 300,
        StateDirectory = Path.Combine(path1: m_directory, path2: state),
        WorkingDirectory = m_directory,
        World = Path.Combine(m_directory, "unopened.puck"),
    };

    [Fact]
    public void ALogOpenFailureStartsNoChild() {
        var folder = Path.Combine(path1: m_directory, path2: "bad-log");

        _ = Directory.CreateDirectory(path: Path.Combine(path1: folder, path2: "stderr.log"));
        using var budget = new SuiteBudget(TimeSpan.FromMinutes(minutes: 2), CancellationToken.None);
        var timeout = TimeSpan.FromMinutes(minutes: 1);
        var request = Request(state: "bad-log");

        // With writable logs the launch reaches process creation and returns the missing-host error.
        Assert.False(SweepWorld.TryBoot(request, Path.Combine(path1: m_directory, path2: "good-log"), timeout, budget, out _, out var error));
        Assert.Contains("missing-world-host", error);
        // stdout is opened first; failure opening stderr must also close stdout.
        var denied = Assert.Throws<UnauthorizedAccessException>(testCode: () => SweepWorld.TryBoot(request, folder, timeout, budget, out _, out _));
        Assert.Contains("stderr.log", denied.Message);
        using var reopened = new FileStream(Path.Combine(path1: folder, path2: "stdout.log"), FileMode.Open, FileAccess.Write, FileShare.None);
    }
}
