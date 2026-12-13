using Puck.Cli.Sweep;
using Puck.Confinement;

using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>
/// CONTRACT UNDER TEST: <c>SweepWorld</c> starts no World child when it cannot open the logs that child would write to,
/// and closes the log it had opened.
/// </summary>
public sealed class SweepWorldLawTests : IDisposable {
    // The world a launch names; no law here starts a child, so nothing reads it.
    private const string NamedWorld = SweepCommand.DefaultWorld;

    private readonly string m_directory = Directory.CreateTempSubdirectory(prefix: "puck-sweep-world-law-").FullName;
    private readonly WorldArtifact? m_build;
    private readonly string m_entry;
    private readonly string m_root;

    public SweepWorldLawTests() {
        m_root = AppContext.BaseDirectory;

        while (!File.Exists(path: Path.Combine(path1: m_root, path2: "Puck.slnx"))) {
            m_root = Path.GetDirectoryName(path: m_root)!;
        }

        Assert.True(condition: WorldArtifactBuild.TryResolveNamed(error: out var error, lease: out m_build, logDirectory: m_directory, named: null, path: out var entry, repositoryRoot: m_root, timeout: TimeSpan.FromMinutes(value: 30), verb: "sweep-test"), userMessage: error);
        m_entry = entry!;
    }

    public void Dispose() {
        m_build?.Dispose();
        ConfinedDirectory.RemoveTree(path: m_directory);
    }

    private WorldLaunchRequest Request(string state) => new(Artifact: m_entry, Step: "sweep-test") {
        Arguments = ["--unpaced", "true", "--paused"],
        ExitAfterSeconds = 300,
        StateDirectory = Path.Combine(path1: m_directory, path2: state),
        WorkingDirectory = m_root,
        World = Path.Combine(path1: m_root, path2: NamedWorld),
    };

    [Fact]
    public void ALogOpenFailureStartsNoChild() {
        var folder = Path.Combine(path1: m_directory, path2: "bad-log");

        _ = Directory.CreateDirectory(path: Path.Combine(path1: folder, path2: "stderr.log"));
        using var budget = new SuiteBudget(TimeSpan.FromMinutes(minutes: 2), CancellationToken.None);
        // stdout is opened first; failure opening stderr must also close stdout.
        Assert.Throws<UnauthorizedAccessException>(testCode: () => SweepWorld.TryBoot(Request(state: "bad-log"), folder,
            TimeSpan.FromMinutes(minutes: 1), budget, out _, out _));
        using var reopened = new FileStream(Path.Combine(path1: folder, path2: "stdout.log"), FileMode.Open, FileAccess.Write, FileShare.None);
    }
}
