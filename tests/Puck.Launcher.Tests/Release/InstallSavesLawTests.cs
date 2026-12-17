using Puck.Confinement;
using Puck.Launcher.Release;
using Xunit;

namespace Puck.Launcher.Tests.Release;

/// <summary>An update of a later state generation may fail to start, and the version before it then runs on the saves as they
/// were: no earlier engine ever opens what a later one wrote, and nothing the person had is lost.</summary>
public sealed class InstallSavesLawTests : IDisposable {
    private readonly TempStagingRoot m_root = new();

    private string Install => Path.Combine(path1: m_root.RootPath, path2: "install");
    private string Saves => Path.Combine(path1: m_root.RootPath, path2: "saves", path3: "player");
    private string Copy => (Saves + ".kept");

    public void Dispose() => m_root.Dispose();

    private void Save(string name, string text) {
        var path = Path.Combine(path1: Saves, path2: name);

        Directory.CreateDirectory(path: Path.GetDirectoryName(path: path)!);
        File.WriteAllText(contents: text, path: path);
    }
    private string Read(string name) => File.ReadAllText(path: Path.Combine(path1: Saves, path2: name));
    private LaunchDecision Launch() {
        using var transaction = InstallTransaction.TryBegin(installRoot: Install)!;

        return transaction.SelectLaunch(maxAttempts: 1, savesDirectory: Saves);
    }
    // A person's saves under a proven 1.0.0, and 1.1.0 of the next generation just applied.
    private InstallRecord Updated() {
        _ = InstallSeed.Install(installRoot: Install, stateGeneration: 1, version: "1.0.0");
        Save(name: "characters/one.json", text: "level 7");
        Save(name: "account.lock", text: "held");
        return InstallSeed.Install(installRoot: Install, proven: false, stateGeneration: 2, version: "1.1.0");
    }

    [Fact]
    public void AnUpdateThatNeverStartsGivesBackTheVersionAndTheSavesBeforeIt() {
        var failed = Updated();

        Assert.Equal(actual: Launch().Version, expected: "1.1.0");
        Assert.Equal(actual: InstallSeed.Policy(installRoot: Install).StateGenerationFloor, expected: 2);
        // The new engine rewrites the saves in its own form and dies.
        Save(name: "characters/one.json", text: "{ \"generation\": 2 }");
        var decision = Launch();

        Assert.Equal(actual: decision.Version, expected: "1.0.0");
        Assert.Equal(actual: Read(name: "characters/one.json"), expected: "level 7");
        Assert.Equal(actual: InstallSeed.Policy(installRoot: Install).StateGenerationFloor, expected: 1);
        // What the failed version wrote is set aside, and the note says where.
        var aside = $"{Saves}.aside-{failed.Sequence}";

        Assert.Equal(actual: File.ReadAllText(path: Path.Combine(path1: aside, path2: "characters", path3: "one.json")), expected: "{ \"generation\": 2 }");
        Assert.Contains(collection: decision.Notes, filter: note => note.Contains(comparisonType: StringComparison.Ordinal, value: aside));
        // The next start is the ordinary one.
        Assert.Equal(actual: Launch().Version, expected: "1.0.0");
        Assert.False(condition: Directory.Exists(path: Copy));
    }
    [Fact]
    public void AnUpdateThatStartsKeepsItsSavesAndDropsTheCopy() {
        _ = Updated();
        Assert.Equal(actual: Launch().Version, expected: "1.1.0");
        Assert.True(condition: Directory.Exists(path: Copy));
        Save(name: "characters/one.json", text: "level 8");
        Assert.True(condition: InstallSeed.Healthy(installRoot: Install, version: "1.1.0"));
        Assert.Equal(actual: Launch().Version, expected: "1.1.0");
        Assert.Equal(actual: Read(name: "characters/one.json"), expected: "level 8");
        Assert.False(condition: Directory.Exists(path: Copy));
        // From here on no launch goes back behind saves the person has played on.
        Assert.Null(@object: InstallSeed.Policy(installRoot: Install).KeptSaves);
        Assert.Equal(actual: InstallSeed.Policy(installRoot: Install).StateGenerationFloor, expected: 2);
    }
    // A power cut can fall between any two renames of the rollback; the next start finishes it.
    [InlineData(0)]
    [InlineData(1)]
    [Theory]
    public void ARollbackCutOffBetweenItsStepsIsFinishedByTheNextStart(int step) {
        var failed = Updated();

        Assert.Equal(actual: Launch().Version, expected: "1.1.0");
        Save(name: "characters/one.json", text: "unreadable");
        Directory.Move(destDirName: $"{Saves}.aside-{failed.Sequence}", sourceDirName: Saves);
        if (step == 1) { Directory.Move(destDirName: Saves, sourceDirName: Copy); }
        Assert.Equal(actual: Launch().Version, expected: "1.0.0");
        Assert.Equal(actual: Read(name: "characters/one.json"), expected: "level 7");
    }
    // Without the copy the saves in place may be the later engine's, so the earlier one stays out.
    [Fact]
    public void ALostCopyLetsNoEarlierVersionRun() {
        _ = Updated();
        Assert.Equal(actual: Launch().Version, expected: "1.1.0");
        Directory.Delete(path: Copy, recursive: true);
        var decision = Launch();

        Assert.Null(@object: decision.Version);
        Assert.Contains(actualString: decision.Refusal, expectedSubstring: "below this install's floor 2");
    }
    [Fact]
    public void WhileTheOldVersionStillRunsTheNewOneWaitsAndCountsNoAttempt() {
        var waiting = Updated();

        using (var root = ConfinedDirectory.OpenAnchor(create: false, path: Install)!) {
            using var running = Puck.Launcher.Stub.StubInstall.HoldVersion(root: root, version: "1.0.0");

            Assert.Equal(actual: Launch().Version, expected: "1.0.0");
        }
        var policy = InstallSeed.Policy(installRoot: Install);

        Assert.Equal(actual: policy.Current, expected: "1.1.0");
        Assert.Equal(actual: policy.AttemptsFor(payloadPin: waiting.PayloadPin), expected: 0);
        Assert.Equal(actual: policy.StateGenerationFloor, expected: 1);
        Assert.Equal(actual: Launch().Version, expected: "1.1.0");
    }
    [Fact]
    public void AFirstStartWithNoSavesYetRollsBackToNone() {
        _ = InstallSeed.Install(installRoot: Install, stateGeneration: 1, version: "1.0.0");
        _ = InstallSeed.Install(installRoot: Install, proven: false, stateGeneration: 2, version: "1.1.0");
        Assert.Equal(actual: Launch().Version, expected: "1.1.0");
        Save(name: "characters/one.json", text: "generation 2");
        Assert.Equal(actual: Launch().Version, expected: "1.0.0");
        Assert.False(condition: Directory.Exists(path: Saves));
    }
    // The stub is laid once and the versions under it are replaced, so either can meet a record the other wrote later.
    [Fact]
    public void ARecordMemberOfALaterBuildIsCarriedAndStopsNothing() {
        _ = InstallSeed.Install(installRoot: Install, version: "1.0.0");
        var path = Path.Combine(path1: Install, path2: InstallLayout.StateDirectoryName, path3: InstallLayout.ReleasePolicyFileName);

        File.WriteAllText(contents: File.ReadAllText(path: path).Replace(comparisonType: StringComparison.Ordinal, newValue: "{\n  \"later\": { \"fact\": 3 },", oldValue: "{\n  \"schema\""[..2]), path: path);
        _ = InstallSeed.Install(installRoot: Install, version: "1.1.0");
        Assert.Equal(actual: Launch().Version, expected: "1.1.0");
        Assert.Contains(actualString: File.ReadAllText(path: path), expectedSubstring: "\"fact\": 3");
    }
}
