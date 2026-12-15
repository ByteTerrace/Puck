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

    // Log acquisition precedes process creation. A real publish here would rewrite the shared
    // World outputs while other suites inspect the shaders their build installed.
    private WorldLaunchRequest Request(string state) => new(Artifact: Path.Combine(m_directory, "Puck.World.dll"), Step: "sweep-test") {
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
        // stdout is opened first; failure opening stderr must also close stdout.
        var denied = Assert.Throws<UnauthorizedAccessException>(testCode: () => SweepWorld.TryBoot(Request(state: "bad-log"), folder,
            TimeSpan.FromMinutes(minutes: 1), budget, out _, out _));
        Assert.Contains("stderr.log", denied.Message);
        using var reopened = new FileStream(Path.Combine(path1: folder, path2: "stdout.log"), FileMode.Open, FileAccess.Write, FileShare.None);
    }
}
