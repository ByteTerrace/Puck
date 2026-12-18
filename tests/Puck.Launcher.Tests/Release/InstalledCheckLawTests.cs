using System.Diagnostics;
using System.Text.Json;
using Puck.Assets;
using Puck.Attestation;
using Puck.Confinement;
using Puck.Launcher.Release;
using Puck.Launcher.Setup;
using Xunit;

namespace Puck.Launcher.Tests.Release;

public sealed class InstalledCheckLawTests {
    [InlineData("first", 30, 2, "pass")]
    [InlineData("first", 30.01, 2, "fail")]
    [InlineData("repeat", 15, 2, "pass")]
    [InlineData("repeat", 15.01, 2, "fail")]
    [InlineData("repeat", 14, 2.01, "fail")]
    [Theory]
    public void StartNeedsTheWindowAndResponsiveWorld(string name, double ready, double wait, string status) {
        var report = new CheckReport();
        var start = Gallery(name: name);

        start.ResponsiveSeconds = ready;
        start.WaitSeconds = wait;
        report.Measure(evidence: start);
        Assert.Equal(expected: status, actual: report.Checks[name].Status);
        Assert.Equal(expected: "pass", actual: report.Checks["window"].Status);
        start.Graphics = "[run: graphics directx on test]";
        start.DrawnSeconds = null;
        report.Measure(evidence: start);
        Assert.Equal(expected: "fail", actual: report.Checks["window"].Status);
        Assert.Equal(expected: "fail", actual: report.Checks[name].Status);
    }

    private static StartEvidence Gallery(string name) => new(name: name) {
        Bar = "[world.host] window 1280x800: the frame bar of the device profile 'steamdeck' (adapter 'test'), 45 Hz",
        DrawnSeconds = 4,
        ExitCode = 0,
        FirstFrameSeconds = 2,
        FrameSummary = "[host.frames: 600 iterations, settled, test]",
        Graphics = "[run: graphics vulkan on test]",
        Memory = "[host.memory: process ws=200 | pool host physical=10 complete=yes held=100 peak=110 bar-held=103 bar-peak=120]",
        PipelineFiles = ((name == "first") ? 0 : 2),
        Profile = "[world.device-profile: profile=steamdeck source=auto adapter=test table=high device-memory-cap=none host-memory-cap=10240MiB]",
        ResponsiveSeconds = 5,
        Settings = { "[world.players: p1 Check active(none) pos=(0.00, 0.00)]" },
        Summaries = { "[run: 2600 frames in 60 s]", "[run: 2700 frames in 60 s]" },
        Version = "1.0.0",
        WaitSeconds = 1,
        Window = "[world.window: size=1280x800 at=0,0 fullscreen=off]",
    };

    [Fact]
    public void TimingNeverCertifiesDeliveryAndMemoryUsesTheAuthoredBar() {
        var report = new CheckReport();
        var start = Gallery(name: "repeat");

        for (var index = 0; (index < 600); index++) { start.Intervals[index] = (1000d / 45); }
        start.Intervals[100] = 300;
        report.Measure(evidence: start);
        Assert.Equal(expected: "pass", actual: report.Checks["memory"].Status);
        Assert.Equal(expected: "pass", actual: report.Checks["frames"].Status);
        Assert.Equal(expected: "withheld", actual: report.Qualification);
        Assert.Contains(expectedSubstring: "300", actualString: JsonSerializer.Serialize(report.Checks["frames"].Numbers));
        start.Memory = start.Memory!.Replace(comparisonType: StringComparison.Ordinal, newValue: "bar-peak=10737418241", oldValue: "bar-peak=120");
        start.Window = "[world.window: size=1280x720 fullscreen=off]";
        report.Measure(evidence: start);
        Assert.Equal(expected: "fail", actual: report.Checks["memory"].Status);
        Assert.Equal(expected: "fail", actual: report.Checks["frames"].Status);
    }
    [Fact]
    public void ACameraWithoutAnActivePlayerDoesNotProvePlayability() {
        var report = new CheckReport();
        var run = Gallery(name: "first");

        run.Settings.Clear();
        run.Settings.Add(item: "[world.players: p1 pending | p2 Other active(none)]");
        report.Measure(evidence: run);
        Assert.Equal(expected: "fail", actual: report.Checks["first"].Status);
    }
    [Fact]
    public void FramesThatRepeatAStaleImageAreNotACompleteSample() {
        var report = new CheckReport();
        var run = Gallery(name: "repeat");

        run.FrameSummary = "[host.frames: 600 iterations, partial(bakes: 1 mesh rung(s) wait for host room (limit=machine); lighting: worker), no verdict: shared machine | avg=22.22]";
        for (var index = 0; (index < 600); index++) { run.Intervals[index] = 22.22; }
        report.Measure(evidence: run);
        Assert.Equal(expected: "fail", actual: report.Checks["frames"].Status);
        Assert.Equal(expected: "fail", actual: report.Checks["memory"].Status);
        Assert.Contains(expectedSubstring: "bakes: 1 mesh rung(s) wait for host room (limit=machine).", actualString: report.Checks["frames"].Detail);
        Assert.Contains(expectedSubstring: "No settled reading: bakes: 1 mesh rung(s) wait for host room (limit=machine).", actualString: report.Checks["memory"].Detail);
    }
    [Fact]
    public void AQuickInputWindowDoesNotProveThePadOrPostWakeInput() {
        var report = new CheckReport();
        var input = Gallery(name: "input");

        report.Measure(evidence: input);
        Assert.Equal(expected: "fail", actual: report.Checks["input"].Status);
        Assert.Equal(expected: "blocked", actual: report.Checks["pad"].Status);
        Assert.Equal(expected: "blocked", actual: report.Checks["resume"].Status);
    }
    [Fact]
    public void InventoryRetainsDecisionsEvenForUnassignedDevicesAndFailsOnEnumerationErrors() {
        var report = new CheckReport();
        var input = Gallery(name: "input");

        input.Controllers.Add(item: "[gamepad] Deck held back while another connection streams");
        input.Controllers.Add(item: "[world.devices: gamepad1 'Deck'=unassigned]");
        report.Measure(evidence: input);
        Assert.Equal(expected: "pass", actual: report.Checks["controllers"].Status);
        Assert.Contains(expectedSubstring: "held back", actualString: JsonSerializer.Serialize(report.Checks["controllers"].Numbers));
        input.Controllers.Add(item: "[gamepad] enumeration failed: directory missing");
        report.Measure(evidence: input);
        Assert.Equal(expected: "fail", actual: report.Checks["controllers"].Status);
    }
    [Fact]
    public void AcknowledgementsWithoutBothPointerEdgesFail() {
        var report = new CheckReport();
        var press = "[world.view.pointer: player=1 buttons=L hover=none]";
        var touch = "[world.view.touch: p1 touch1 at 37,39]";

        report.MeasurePointers(down: touch, press: press, release: "[world.view.pointer: requires a GPU presentation]", up: touch);
        Assert.Equal(expected: "fail", actual: report.Checks["mouse"].Status);
        Assert.Equal(expected: "fail", actual: report.Checks["touch"].Status);
        report.MeasurePointers(down: touch, press: press, release: "[world.view.pointer: player=1 buttons=- hover=none]", up: "[world.view.touch: no contact down]");
        Assert.Equal(expected: "pass", actual: report.Checks["mouse"].Status);
        Assert.Equal(expected: "pass", actual: report.Checks["touch"].Status);
    }
    [Fact]
    public void AJumpOrYawWrapDoesNotProveFreshStickInputAfterResume() {
        var report = new CheckReport();
        var initial = "body:0 pos=(0, 1, 0)";
        var moved = "body:0 pos=(0, 1, 2)";
        var camera = "camera yaw=179";

        report.MeasureMotion(initial, moved, camera, "camera yaw=-151", "sticks");
        Assert.Equal(expected: "pass", actual: report.Checks["pad"].Status);
        report.MeasureMotion(camera: camera, initial: initial, moved: "body:0 pos=(0, 2, 0)", sleptSeconds: 24, transport: "sticks", turned: "camera yaw=-151");
        Assert.Equal(expected: "fail", actual: report.Checks["resume"].Status);
        report.MeasureMotion(camera: camera, initial: initial, moved: moved, sleptSeconds: 24, transport: "sticks", turned: "camera yaw=-180");
        Assert.Equal(expected: "fail", actual: report.Checks["resume"].Status);
        report.MeasureMotion(camera: camera, initial: initial, moved: moved, sleptSeconds: 0, transport: "sticks", turned: "camera yaw=-151");
        Assert.Equal(expected: "fail", actual: report.Checks["resume"].Status);
        report.MeasureMotion(camera: camera, initial: initial, moved: moved, sleptSeconds: 24, transport: "sticks", turned: "camera yaw=-151");
        Assert.Equal(expected: "pass", actual: report.Checks["resume"].Status);
    }
    [Fact]
    public async Task AnAppliedOfferWithoutARunningPlayerFailsAndTheRealRootStaysPut() {
        using var temp = new TempStagingRoot();
        var root = temp.RootPath;
        var feed = Path.Combine(path1: root, path2: "feed");
        var install = Path.Combine(path1: root, path2: "player");
        var file = Path.Combine(path1: root, path2: "result.json");
        var chain = new ReleaseChainFixture();
        var directory = Directory.CreateDirectory(path: Path.Combine(path1: feed, path2: "test"));
        var bytes = "only a file, no player"u8.ToArray();

        new ContentAddressedStore(feed).Put(content: bytes);
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var manifest = chain.Sign(new ReleaseManifest(App: "puck.world", Channel: "test", MinimumSupported: null, Notes: null,
            Payloads: [new ReleasePayload(Rid: UpdateService.CurrentRid(), Files: [new ReleasePayloadFile(Path: "marker", Hash: ContentPin.Compute(content: bytes).ToString(), Size: bytes.Length, Executable: false)])],
            Revoked: null, Rollout: new ReleaseRollout(Percent: 100), Schema: ReleaseManifest.CurrentSchema, Signature: null, StateGeneration: 1, Version: "1.0.2"),
            sequence: 2, notBefore: (stamp - 60), notAfter: (stamp + 3600));

        File.WriteAllBytes(path: Path.Combine(path1: directory.FullName, path2: ChannelSubscription.ManifestFileName), bytes: ReleaseChainFixture.ToWireBytes(manifest: manifest));
        Seed(chain: chain, feed: feed, install: install, shipped: new Dictionary<string, string> { [PlayerBuildLayout.RecordName] = """{"complete":true}""" });
        var policy = InstallSeed.Policy(installRoot: install);
        var start = new ProcessStartInfo(fileName: "dotnet") {
            ArgumentList = { typeof(SetupArguments).Assembly.Location, "--to", install, "--check", file },
            UseShellExecute = false,
        };
        using var process = Process.Start(startInfo: start)!;

        await process.WaitForExitAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(expected: 1, actual: process.ExitCode);
        using var report = JsonDocument.Parse(File.ReadAllText(path: file));
        var rows = report.RootElement.GetProperty(propertyName: "checks");
        var update = rows.GetProperty(propertyName: "update");

        Assert.Equal(expected: "fail", actual: update.GetProperty(propertyName: "status").GetString());
        Assert.Equal(expected: "1.0.2", actual: update.GetProperty(propertyName: "numbers").GetProperty(propertyName: "offered").GetString());
        Assert.Equal(expected: "pass", actual: rows.GetProperty(propertyName: "cleanup").GetProperty(propertyName: "status").GetString());
        Assert.Equal(expected: "fail", actual: rows.GetProperty(propertyName: "captures").GetProperty(propertyName: "status").GetString());
        Assert.Equal(expected: policy.Current, actual: InstallSeed.Current(installRoot: install));
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: install, path2: InstallLayout.VersionsDirectoryName, path3: "1.0.2")));
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: root, path2: "saves")));
    }
    // A played install's version folder holds what its runs wrote: shade-set hints, pipeline caches and compiled worlds.
    // A first start that inherits them is not a first start, and a damaged shipped file is not the release.
    [Fact]
    public void ThePrivateCopyHoldsOnlyTheFilesTheReleaseShipped() {
        using var temp = new TempStagingRoot();
        var install = Path.Combine(path1: temp.RootPath, path2: "player");
        var version = Path.Combine(path1: install, path2: InstallLayout.VersionsDirectoryName, path3: "1.0.0");
        var shipped = new Dictionary<string, string> {
            [InstallLayout.ExecutableFileName(name: SetupArguments.DefaultStart)] = "engine",
            [PlayerBuildLayout.RecordName] = """{"complete":true}""",
            ["worlds/official/official.puckb"] = "world",
            ["worlds/official/damaged.puckb"] = "as shipped",
            ["cache/meshes/set/shipped.bin"] = "baked",
        };

        Seed(chain: new ReleaseChainFixture(), feed: Path.Combine(path1: temp.RootPath, path2: "feed"), install: install, shipped: shipped);
        var written = new[] { "cache/shaders/shade-sets.txt", "cache/pipelines/vulkan/device/cache.bin", "cache/compiled-worlds/input.puckb" };

        foreach (var path in written) {
            Directory.CreateDirectory(path: Path.GetDirectoryName(path: Path.Combine(path1: version, path2: path))!);
            File.WriteAllText(path: Path.Combine(path1: version, path2: path), contents: "written by a run");
        }
        File.WriteAllText(path: Path.Combine(path1: version, path2: "worlds/official/damaged.puckb"), contents: "damaged");
        var scratch = Directory.CreateDirectory(path: Path.Combine(path1: temp.RootPath, path2: "scratch")).FullName;
        var copy = CheckInstallation.Copy(scratch: scratch, source: install);
        var folder = copy.Folder(version: "1.0.0");

        foreach (var path in shipped.Keys.Where(predicate: path => !path.Contains(comparisonType: StringComparison.Ordinal, value: "damaged"))) {
            Assert.Equal(expected: shipped[path], actual: File.ReadAllText(path: Path.Combine(path1: folder, path2: path)));
        }
        Assert.True(condition: File.Exists(path: Path.Combine(path1: folder, path2: InstallRecord.FileName)));
        foreach (var path in written.Append(element: "worlds/official/damaged.puckb")) {
            Assert.False(condition: File.Exists(path: Path.Combine(path1: folder, path2: path)), userMessage: $"{path} was copied");
        }
        Assert.Equal(expected: written.Append(element: "worlds/official/damaged.puckb").Order(comparer: StringComparer.Ordinal), actual: copy.LeftOut.Order(comparer: StringComparer.Ordinal));
    }

    // Installs version 1.0.0 of a player as the applier does: its files pinned in its install record, the channel's last
    // sequence marked, a subscription, a stub configuration and a stand-in stub.
    private static void Seed(ReleaseChainFixture chain, string feed, string install, IReadOnlyDictionary<string, string> shipped) {
        var version = Path.Combine(path1: install, path2: InstallLayout.VersionsDirectoryName, path3: "1.0.0");

        foreach (var (path, text) in shipped) {
            Directory.CreateDirectory(path: Path.GetDirectoryName(path: Path.Combine(path1: version, path2: path))!);
            File.WriteAllText(path: Path.Combine(path1: version, path2: path), contents: text);
        }
        using (var transaction = InstallTransaction.TryBegin(installRoot: install)!) {
            var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var mark = new ReplayCommitRequirement(Domain: chain.RootId.Domain, Subject: chain.Subject, EpochStartUnixSeconds: 0, RetainThroughUnixSeconds: (stamp + 3600), Sequence: 1);

            Assert.Null(@object: transaction.CommitApply(files: [.. shipped.Values.Select(selector: text => ContentPin.Compute(content: System.Text.Encoding.UTF8.GetBytes(s: text)).ToString())],
                payloadPin: InstallSeed.Pin(label: "1.0.0"), precedence: ReleaseVersion.TryCompare, record: out _, recovering: false, rid: UpdateService.CurrentRid(), stateGeneration: 1, version: "1.0.0"));
            Assert.True(condition: transaction.RecordHealthy(version: "1.0.0"));
            Assert.Equal(expected: ReleaseDecision.Accepted, actual: new FileReleaseSequenceStore().TryAdvance(requirement: mark, transaction: transaction));
        }
        new ChannelSubscription(feed, "test", chain.TrustAnchor, Test: true).Write(installRoot: install);
        File.WriteAllBytes(path: Path.Combine(path1: install, path2: InstallLayout.StubConfigFileName), bytes: SetupInstall.Configure(channel: "test", data: Path.GetDirectoryName(path: install), installRoot: install, start: SetupArguments.DefaultStart).Serialize());
        File.WriteAllText(path: SetupInstall.StubOf(installRoot: install), contents: "stub");
    }

    // player.signal routes on the simulation and folds into the next tick; world.view.pointer answers at once from the
    // last composed frame. A read in the same drain as the signal sees the state before it.
    [Fact]
    public async Task PointerReadsWaitForTheTickThatCarriesTheSignal() {
        var report = new CheckReport();
        var player = new RoutedPlayer();

        await CheckInput.ProbePointersAsync(ask: player.AskAsync, report: report);
        Assert.Equal(expected: "pass", actual: report.Checks["touch"].Status);
        Assert.Equal(expected: "pass", actual: report.Checks["mouse"].Status);
        Assert.Contains(expectedSubstring: " buttons=L ", actualString: report.Checks["mouse"].Detail);
    }

    private sealed class RoutedPlayer {
        private readonly List<string> m_queued = [];

        private string m_buttons = "-";
        private string m_contact = "no contact down";

        public Task<string> AskAsync(string script, string prefix) {
            var answers = new List<string>();

            foreach (var line in script.Split('\n')) {
                var words = line.Split(' ');

                switch (words[0]) {
                    case "player.signal":
                        m_queued.Add(item: words[2]);
                        answers.Add(item: $"[player.signal: p1 {words[1]} {words[2]}]");
                        break;
                    case "world.wait":
                        foreach (var sample in m_queued) { m_buttons = ((sample == "press") ? "L" : "-"); }
                        m_queued.Clear();
                        answers.Add(item: $"[world.wait: {words[1]} ticks]");
                        break;
                    case "world.view.pointer":
                        answers.Add(item: $"[world.view.pointer: player=1 buttons={m_buttons} hover=none]");
                        break;
                    case "world.view.touch" when (words.Length == 5):
                        m_contact = ((words[2] == "down") ? $"p1 touch{words[1]} at {words[3]},{words[4]}" : "no contact down");
                        answers.Add(item: $"[world.view.touch: {words[1]} {words[2]}]");
                        break;
                    case "world.view.touch":
                        answers.Add(item: $"[world.view.touch: {m_contact}]");
                        break;
                    default:
                        throw new InvalidOperationException(message: $"The model player does not know '{line}'.");
                }
            }
            return Task.FromResult(result: answers.First(predicate: answer => answer.StartsWith(comparisonType: StringComparison.Ordinal, value: prefix)));
        }
    }

    [Fact]
    public void CheckIsNeverAnInstallOrRemoval() {
        Assert.Equal(expected: "Check", actual: SetupArguments.Parse(args: ["--check"]).Action.ToString());
        Assert.Throws<ArgumentException>(testCode: () => SetupArguments.Parse(args: ["--check", "--uninstall"]));
        Assert.Throws<ArgumentException>(testCode: () => SetupArguments.Parse(args: ["--uninstall", "--check"]));
        Assert.Throws<ArgumentException>(testCode: () => SetupArguments.Parse(["--check", "--help", "--uninstall"]));
    }
    [Fact]
    public async Task MissingInstallStillLeavesOneHonestReportAndNoInstall() {
        using var temp = new TempStagingRoot();
        var install = Path.Combine(path1: temp.RootPath, path2: "no player");
        var file = Path.Combine(path1: temp.RootPath, path2: "my check.json");
        var start = new ProcessStartInfo(fileName: "dotnet") {
            ArgumentList = { typeof(SetupArguments).Assembly.Location, "--to", install, "--check", file },
            UseShellExecute = false,
        };
        using var process = Process.Start(startInfo: start)!;

        await process.WaitForExitAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(expected: 1, actual: process.ExitCode);
        Assert.False(condition: Directory.Exists(path: install));
        using var report = JsonDocument.Parse(File.ReadAllText(path: file));
        var checks = report.RootElement.GetProperty(propertyName: "checks");

        foreach (var name in new[] { "install", "first", "repeat", "window", "frames", "memory", "controllers", "pad", "mouse", "touch", "captures", "update", "resume" }) {
            var row = checks.GetProperty(propertyName: name);

            Assert.Contains(expected: row.GetProperty(propertyName: "status").GetString(), collection: new[] { "fail", "blocked" });
            Assert.False(condition: string.IsNullOrWhiteSpace(value: row.GetProperty(propertyName: "detail").GetString()));
        }
        Assert.Contains(expectedSubstring: "Gaming Mode", actualString: report.RootElement.GetProperty(propertyName: "limits").GetRawText());
        Assert.Equal(expected: "unknown", actual: report.RootElement.GetProperty(propertyName: "delivery").GetString());
    }
}
