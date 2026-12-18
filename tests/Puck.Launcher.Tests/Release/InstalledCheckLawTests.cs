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
        Assert.Equal(status, report.Checks[name].Status);
        Assert.Equal("pass", report.Checks["window"].Status);
        start.Graphics = "[run: graphics directx on test]";
        start.DrawnSeconds = null;
        report.Measure(evidence: start);
        Assert.Equal("fail", report.Checks["window"].Status);
        Assert.Equal("fail", report.Checks[name].Status);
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
        Assert.Equal("pass", report.Checks["memory"].Status);
        Assert.Equal("pass", report.Checks["frames"].Status);
        Assert.Equal("withheld", report.Qualification);
        Assert.Contains("300", JsonSerializer.Serialize(report.Checks["frames"].Numbers));
        start.Memory = start.Memory!.Replace(comparisonType: StringComparison.Ordinal, newValue: "bar-peak=10737418241", oldValue: "bar-peak=120");
        start.Window = "[world.window: size=1280x720 fullscreen=off]";
        report.Measure(evidence: start);
        Assert.Equal("fail", report.Checks["memory"].Status);
        Assert.Equal("fail", report.Checks["frames"].Status);
    }
    [Fact]
    public void ACameraWithoutAnActivePlayerDoesNotProvePlayability() {
        var report = new CheckReport();
        var run = Gallery(name: "first");

        run.Settings.Clear();
        run.Settings.Add(item: "[world.players: p1 pending | p2 Other active(none)]");
        report.Measure(evidence: run);
        Assert.Equal("fail", report.Checks["first"].Status);
    }
    [Fact]
    public void FramesThatRepeatAStaleImageAreNotACompleteSample() {
        var report = new CheckReport();
        var run = Gallery(name: "repeat");

        run.FrameSummary = "[host.frames: 600 iterations, partial(engine: waiting for residency)]";
        for (var index = 0; (index < 600); index++) { run.Intervals[index] = 22.22; }
        report.Measure(evidence: run);
        Assert.Equal("fail", report.Checks["frames"].Status);
        Assert.Equal("fail", report.Checks["memory"].Status);
    }
    [Fact]
    public void AQuickInputWindowDoesNotProveThePadOrPostWakeInput() {
        var report = new CheckReport();
        var input = Gallery(name: "input");

        report.Measure(evidence: input);
        Assert.Equal("fail", report.Checks["input"].Status);
        Assert.Equal("blocked", report.Checks["pad"].Status);
        Assert.Equal("blocked", report.Checks["resume"].Status);
    }
    [Fact]
    public void InventoryRetainsDecisionsEvenForUnassignedDevicesAndFailsOnEnumerationErrors() {
        var report = new CheckReport();
        var input = Gallery(name: "input");

        input.Controllers.Add(item: "[gamepad] Deck held back while another connection streams");
        input.Controllers.Add(item: "[world.devices: gamepad1 'Deck'=unassigned]");
        report.Measure(evidence: input);
        Assert.Equal("pass", report.Checks["controllers"].Status);
        Assert.Contains("held back", JsonSerializer.Serialize(report.Checks["controllers"].Numbers));
        input.Controllers.Add(item: "[gamepad] enumeration failed: directory missing");
        report.Measure(evidence: input);
        Assert.Equal("fail", report.Checks["controllers"].Status);
    }
    [Fact]
    public void AcknowledgementsWithoutBothPointerEdgesFail() {
        var report = new CheckReport();
        var press = "[world.view.pointer: player=1 buttons=L hover=none]";
        var touch = "[world.view.touch: p1 touch1 at 37,39]";

        report.MeasurePointers(down: touch, press: press, release: "[world.view.pointer: requires a GPU presentation]", up: touch);
        Assert.Equal("fail", report.Checks["mouse"].Status);
        Assert.Equal("fail", report.Checks["touch"].Status);
        report.MeasurePointers(down: touch, press: press, release: "[world.view.pointer: player=1 buttons=- hover=none]", up: "[world.view.touch: no contact down]");
        Assert.Equal("pass", report.Checks["mouse"].Status);
        Assert.Equal("pass", report.Checks["touch"].Status);
    }
    [Fact]
    public void AJumpOrYawWrapDoesNotProveFreshStickInputAfterResume() {
        var report = new CheckReport();
        var initial = "body:0 pos=(0, 1, 0)";
        var moved = "body:0 pos=(0, 1, 2)";
        var camera = "camera yaw=179";

        report.MeasureMotion(initial, moved, camera, "camera yaw=-151", "sticks");
        Assert.Equal("pass", report.Checks["pad"].Status);
        report.MeasureMotion(camera: camera, initial: initial, moved: "body:0 pos=(0, 2, 0)", sleptSeconds: 24, transport: "sticks", turned: "camera yaw=-151");
        Assert.Equal("fail", report.Checks["resume"].Status);
        report.MeasureMotion(camera: camera, initial: initial, moved: moved, sleptSeconds: 24, transport: "sticks", turned: "camera yaw=-180");
        Assert.Equal("fail", report.Checks["resume"].Status);
        report.MeasureMotion(camera: camera, initial: initial, moved: moved, sleptSeconds: 0, transport: "sticks", turned: "camera yaw=-151");
        Assert.Equal("fail", report.Checks["resume"].Status);
        report.MeasureMotion(camera: camera, initial: initial, moved: moved, sleptSeconds: 24, transport: "sticks", turned: "camera yaw=-151");
        Assert.Equal("pass", report.Checks["resume"].Status);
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

        File.WriteAllBytes(Path.Combine(path1: directory.FullName, path2: ChannelSubscription.ManifestFileName), ReleaseChainFixture.ToWireBytes(manifest: manifest));
        InstallSeed.Install(install, "1.0.0");
        new ChannelSubscription(feed, "test", chain.TrustAnchor, Test: true).Write(installRoot: install);
        File.WriteAllBytes(Path.Combine(path1: install, path2: InstallLayout.StubConfigFileName), SetupInstall.Configure(channel: "test", data: root, installRoot: install, start: SetupArguments.DefaultStart).Serialize());
        using (var transaction = InstallTransaction.Begin(installRoot: install, cancellationToken: TestContext.Current.CancellationToken, timeout: TimeSpan.FromSeconds(seconds: 60))) {
            var previous = new ReplayCommitRequirement(Domain: chain.RootId.Domain, Subject: chain.Subject, EpochStartUnixSeconds: 0, RetainThroughUnixSeconds: (stamp + 3600), Sequence: 1);

            Assert.Equal(ReleaseDecision.Accepted, new FileReleaseSequenceStore().TryAdvance(requirement: previous, transaction: transaction));
        }
        var version = Path.Combine(path1: install, path2: InstallLayout.VersionsDirectoryName, path3: "1.0.0");

        File.WriteAllText(Path.Combine(path1: version, path2: PlayerBuildLayout.RecordName), """{"complete":true}""");
        File.Copy((OperatingSystem.IsWindows() ? Path.Combine(path1: Environment.SystemDirectory, path2: "hostname.exe") : "/bin/true"), SetupInstall.StubOf(installRoot: install));
        var policy = InstallSeed.Policy(installRoot: install);
        var start = new ProcessStartInfo(fileName: "dotnet") {
            ArgumentList = { typeof(SetupArguments).Assembly.Location, "--to", install, "--check", file },
            UseShellExecute = false,
        };
        using var process = Process.Start(startInfo: start)!;

        await process.WaitForExitAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, process.ExitCode);
        using var report = JsonDocument.Parse(File.ReadAllText(path: file));
        var rows = report.RootElement.GetProperty(propertyName: "checks");
        var update = rows.GetProperty(propertyName: "update");

        Assert.Equal("fail", update.GetProperty(propertyName: "status").GetString());
        Assert.Equal("1.0.2", update.GetProperty(propertyName: "numbers").GetProperty(propertyName: "offered").GetString());
        Assert.Equal("pass", rows.GetProperty(propertyName: "cleanup").GetProperty(propertyName: "status").GetString());
        Assert.Equal("fail", rows.GetProperty(propertyName: "captures").GetProperty(propertyName: "status").GetString());
        Assert.Equal(policy.Current, InstallSeed.Current(installRoot: install));
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: install, path2: InstallLayout.VersionsDirectoryName, path3: "1.0.2")));
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: root, path2: "saves")));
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
        Assert.Equal(1, process.ExitCode);
        Assert.False(condition: Directory.Exists(path: install));
        using var report = JsonDocument.Parse(File.ReadAllText(path: file));
        var checks = report.RootElement.GetProperty(propertyName: "checks");

        foreach (var name in new[] { "install", "first", "repeat", "window", "frames", "memory", "controllers", "pad", "mouse", "touch", "captures", "update", "resume" }) {
            var row = checks.GetProperty(propertyName: name);

            Assert.Contains(row.GetProperty(propertyName: "status").GetString(), new[] { "fail", "blocked" });
            Assert.False(condition: string.IsNullOrWhiteSpace(value: row.GetProperty(propertyName: "detail").GetString()));
        }
        Assert.Contains("Gaming Mode", report.RootElement.GetProperty(propertyName: "limits").GetRawText());
        Assert.Equal("unknown", report.RootElement.GetProperty(propertyName: "delivery").GetString());
    }
}
