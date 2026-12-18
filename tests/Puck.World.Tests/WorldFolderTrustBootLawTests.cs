using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Puck.Abstractions;
using Puck.Abstractions.Windowing;
using Puck.Commands;
using Puck.Overlays;
using Puck.Platform;
using Puck.Testing;
using Puck.World.Machines;
using Puck.World.Server;
using Puck.World.Transpiler;
using Xunit;

namespace Puck.World.Tests;

/// <summary>CONTRACT UNDER TEST: a booted World holds to <see cref="WorldFolderTrust"/> and says so where the person can
/// see it. A document's listener is withheld and reported, an account another engine holds is stated by the window's title,
/// the toast, <c>world.status</c> and the control attachment, and neither save path writes into an installed release, an
/// import of one included.</summary>
public sealed class WorldFolderTrustBootLawTests {
    private const string Asked = "127.0.0.1:47811";

    // Boots a headless World over `path` as the program does, through the shared composition and its post-build wiring.
    private static void Boot(TemporaryDirectory files, string path, WorldDefinition definition, Action<IServiceProvider> inspect) {
        var extensions = PuckExtensionSet.Compose(extensions: []);
        var builder = Host.CreateEmptyApplicationBuilder(settings: new());

        builder.Services.AddLogging();
        builder.Services.AddWorldBoot(inputs: new WorldBootInputs(
            Authenticator: new InertAuthenticator(),
            Caches: new WorldCacheRoots(
                compilations: files.PathOf(name: "compilations"),
                compiledWorlds: files.PathOf(name: "compiled-worlds"),
                meshes: files.PathOf(name: "meshes"),
                pipelines: files.PathOf(name: "pipelines"),
                shaders: files.PathOf(name: "shaders")
            ),
            Extensions: extensions,
            HostSettings: Settings(allowedListen: null, host: definition.Host),
            MachineCatalog: WorldMachineCatalog.From(extensions: extensions),
            Source: new WorldDefinitionSource(Definition: definition, SourcePath: path),
            StateRoot: new WorldStateRoot(path: files.PathOf(name: "state"))
        ));
        using var host = builder.Build();

        Assert.True(condition: WorldPostBuildWiring.Install(services: host.Services));
        inspect(host.Services);
    }
    private static WorldHostSettings Settings(WorldHostDefaults host, string? allowedListen) => WorldHostSettings.Resolve(
        allowedListen: allowedListen,
        backendOverride: null,
        defaults: host,
        directXAvailable: false,
        exitAfterSecondsOverride: null,
        heightOverride: null,
        presentationOverride: WorldHostPresentation.None,
        presentModeOverride: null,
        widthOverride: null
    );
    private static string Answer(IServiceProvider services, string line) => services.GetRequiredService<CommandRegistry>().Submit(line: line).Output;
    private static WorldDefinition Document(string? listen) => (Fixtures.BuildDocument() with {
        HostRaw = Fixtures.StandardHost with { Listen = listen, Presentation = WorldHostPresentation.None },
    });

    [Fact]
    public async Task TheLaunchFolderDoesNotSupplyHostConfiguration() {
        using var files = new TemporaryDirectory(bestEffortDelete: true, prefix: "puck-trust-config-");
        _ = files.WriteText(name: "appsettings.json", text: "invalid host configuration");
        await RunHeadless(files: files);
    }
    [Fact]
    public async Task OnlyAProducerWritesCodeIdentitiesIntoThePlayerFolder() {
        using var files = new TemporaryDirectory(prefix: "puck-player-code-");
        var record = files.WriteText(name: "player.json", text: """{"complete":true}""");
        var code = files.PathOf(name: "cache/derived/code");

        await RunHeadless(files: files);
        Assert.False(condition: Directory.Exists(path: code), userMessage: code);

        File.WriteAllText(contents: """{"complete":false}""", path: record);
        await RunHeadless(files: files);
        Assert.True(condition: Directory.Exists(path: code), userMessage: code);
    }
    private static async Task RunHeadless(TemporaryDirectory files) {
        File.WriteAllBytes(bytes: Fixtures.DefaultWorldBytes(), path: files.PathOf(name: "entry.world.json"));
        // The test output shares Hosting with the silo via the ASP.NET Core framework. Use that same framework
        // selection for the desktop entry point in this output.
        var runtime = Path.ChangeExtension(path: typeof(WorldFolderTrustBootLawTests).Assembly.Location, extension: "runtimeconfig.json");
        var run = await ChildProcess.RunAsync(
            arguments: ["exec", "--runtimeconfig", runtime, typeof(WorldBootComposition).Assembly.Location, "--world", "entry.world.json",
                "--headless", "--devices", "none", "--state-dir", "state", "--cache-dir", "cache", "--workers", "1", "--exit-after-seconds", "3"],
            cancellationToken: TestContext.Current.CancellationToken,
            fileName: "dotnet",
            input: "world.status\nquit\n",
            timeout: TimeSpan.FromMinutes(minutes: 1),
            workingDirectory: files.RootPath
        );

        Assert.True(condition: (run.ExitCode == 0), userMessage: run.Stderr);
        Assert.Contains(actualString: run.Stdout, expectedSubstring: " account saved ");
    }
    [Fact]
    public void AnOrdinaryBootHasNoCameraOrDesktopCaptureService() {
        // Check the selected backends without enumerating or opening any devices.
        WorldBootCompositionLawTests.WithHeadlessHost(definition: Document(listen: null), inspect: static services => {
            Assert.IsType<NullCameraCaptureService>(@object: services.GetRequiredService<ICameraCaptureService>());
            Assert.IsType<NullNativeImageCaptureService>(@object: services.GetRequiredService<INativeImageCaptureService>());
        });
    }
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void TheTwoLiveImagePermissionsAreIndependent(bool camera, bool desktop) {
        var services = new ServiceCollection();
        services.AddWorldAuthoritativeCore(liveCapture: new WorldFolderTrust.LiveCapture(Camera: camera, Desktop: desktop), scenario: false);
        using var provider = services.BuildServiceProvider();

        Assert.Equal(actual: (provider.GetRequiredService<ICameraCaptureService>() is not NullCameraCaptureService), expected: (camera && OperatingSystem.IsWindows()));
        Assert.Equal(actual: (provider.GetRequiredService<INativeImageCaptureService>() is not NullNativeImageCaptureService), expected: (desktop && OperatingSystem.IsWindows()));
    }
    [Theory]
    [InlineData("camera", "--allow-camera")]
    [InlineData("capture", "--allow-desktop-capture")]
    public void AnUnapprovedScreenNamesTheLaunchOption(string producer, string option) {
        using var files = new TemporaryDirectory(bestEffortDelete: true, prefix: "puck-live-screens-");
        var definition = Document(listen: null);
        var source = ((producer == WorldImageProducerSettings.CameraId)
            ? WorldImageProducerSettings.SourceOf(id: producer, settings: new WorldCameraSettings())
            : WorldImageProducerSettings.SourceOf(id: producer, settings: new WorldCaptureSettings(Profile: WorldFeedProfile.Default, MonitorIndex: 0)));
        var screen = definition.Screens[0] with { Source = source };

        Boot(definition: definition with { ScreensRaw = [screen] }, files: files, inspect: services => {
            Assert.Contains(actualString: Answer(line: "world.status", services: services), expectedSubstring: option);
        }, path: files.PathOf(name: "world.json"));
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFullscreenRequestCannotHideTheOnlyAccountWarning(bool readOnly) {
        using var files = new TemporaryDirectory(bestEffortDelete: true, prefix: "puck-trust-window-");
        var definition = Document(listen: null);
        using var first = readOnly ? new WorldOwnedWorlds(directory: files.RootPath, exclusive: true, machineId: Guid.NewGuid(), template: definition) : null;
        using var account = new WorldOwnedWorlds(directory: files.RootPath, exclusive: true, machineId: Guid.NewGuid(), template: definition);
        var settings = Settings(allowedListen: null, host: definition.Host) with { Fullscreen = true, Title = "Gallery" };
        var services = new ServiceCollection();

        services.AddSingleton(implementationInstance: settings);
        services.AddSingleton(implementationInstance: new WorldDefinitionSource(Definition: definition, SourcePath: files.PathOf(name: "world.json")));
        services.AddSingleton(implementationInstance: new WorldHostNotices(account: account, liveCapture: default, screens: [], settings: settings));
        services.AddWorldPresentation(hostsOnDirectX: OperatingSystem.IsWindows(), physicalDevices: false);
        using var provider = services.BuildServiceProvider();
        var window = provider.GetRequiredService<IOptions<NativeWindowOptions>>().Value;

        Assert.Equal(actual: account.ReadOnly, expected: readOnly);
        Assert.Equal(actual: window.StartFullscreen, expected: !readOnly);
        if (readOnly) { Assert.StartsWith(actualString: window.Title, expectedStartString: WorldHostNotices.ReadOnlyTitle); }
        else { Assert.Equal(actual: window.Title, expected: "Gallery"); }
    }
    [Fact]
    public void ADocumentsListenerOpensOnlyWhenTheBootAllowsOne() {
        var host = Document(listen: Asked).Host;
        var withheld = Settings(allowedListen: null, host: host);

        Assert.Null(@object: withheld.Listen);
        Assert.Contains(actualString: withheld.ListenWithheld, expectedSubstring: $"start it with --listen {Asked}");
        var allowed = Settings(allowedListen: "127.0.0.1:0", host: host);

        Assert.Equal(actual: (allowed.Listen, allowed.ListenWithheld), expected: ("127.0.0.1:0", null));
    }
    [Fact]
    public void AWithheldListenerIsReportedWhereThePersonAsks() {
        using var files = new TemporaryDirectory(bestEffortDelete: true, prefix: "puck-trust-boot-");

        Boot(definition: Document(listen: Asked), files: files, inspect: static services => {
            foreach (var verb in new[] { "world.peers", "world.status" }) {
                Assert.Contains(actualString: Answer(line: verb, services: services), expectedSubstring: $"--listen {Asked}");
            }
            Assert.Contains(actualString: Answer(line: "world.status", services: services), expectedSubstring: " account saved ");
        }, path: files.PathOf(name: "world.json"));
    }
    [Fact]
    public void AnAccountAnotherEngineHoldsIsStatedOnEverySurface() {
        using var files = new TemporaryDirectory(bestEffortDelete: true, prefix: "puck-trust-boot-");
        var definition = Document(listen: null);
        // The first engine: the account's one writer for as long as it runs.
        using var first = new WorldOwnedWorlds(directory: files.PathOf(name: "state/owned-worlds"), exclusive: true, machineId: Guid.NewGuid(), template: definition);

        Assert.False(condition: first.ReadOnly);
        Boot(definition: definition, files: files, inspect: static services => {
            const string Statement = "your character is not being saved: another running Puck has this account open; close it and start this one again";
            var notices = services.GetRequiredService<WorldHostNotices>();
            var status = Answer(line: "world.status", services: services);

            Assert.Contains(actualString: status, expectedSubstring: " account read-only ");
            Assert.Contains(actualString: status, expectedSubstring: Statement);
            Assert.True(condition: services.GetRequiredService<OverlayToastStore>().TrySnapshot(frame: out var toast));
            Assert.Contains(actualString: toast.Message, expectedSubstring: Statement);
            // Whole on the toast, whose last line is the half that says what to do.
            Assert.InRange(actual: notices.Account!.Length, high: ((ToastWriter.MaxMessageLines - 1) * ToastWriter.MaxMessageChars), low: 1);
            Assert.Equal(actual: notices.TitleOf(title: "Gallery"), expected: $"{WorldHostNotices.ReadOnlyTitle} — Gallery");

            // What an attached Operator reads before it runs a line.
            const string Attached = "[world.control: operator attachment ";

            var attachment = Answer(line: "world.control start", services: services);

            Assert.StartsWith(actualString: attachment, expectedStartString: Attached);
            Assert.Contains(actualString: Puck.Networking.LocalEndpointCapability.ReadDescriptor(path: attachment[Attached.Length..^1]).Info.Notice, expectedSubstring: Statement);
            _ = Answer(line: "world.control stop", services: services);
        }, path: files.PathOf(name: "world.json"));
    }
    // Before: the toast's few seconds ran out over the black frames a window shows while it starts.
    [Fact]
    public void ANoticesToastWaitsUntilTheWorldIsOnScreenAndIsRaisedOnce() {
        using var files = new TemporaryDirectory(bestEffortDelete: true, prefix: "puck-trust-toast-");
        var definition = Document(listen: Asked);
        using var account = new WorldOwnedWorlds(directory: files.PathOf(name: "owned-worlds"), machineId: Guid.NewGuid(), template: definition);
        var notices = new WorldHostNotices(account: account, liveCapture: default, screens: [], settings: Settings(allowedListen: null, host: definition.Host));
        var readiness = new Readiness();
        var toasts = new OverlayToastStore();

        notices.Raise(readiness: readiness, toasts: toasts);
        Assert.False(condition: toasts.TrySnapshot(frame: out _));
        readiness.IsReady = true;
        notices.Raise(readiness: readiness, toasts: toasts);
        notices.Raise(readiness: readiness, toasts: toasts);
        Assert.True(condition: toasts.TrySnapshot(frame: out var toast));
        Assert.Equal(actual: (toast.Sequence, toast.Message), expected: (1, notices.Lines[0]));
    }
    private sealed class Readiness : IWorldEngineReadiness {
        public bool CapturesSettled => true;
        public bool IsReady { get; set; }
        public string? NotReadyReason => null;
    }
    [Fact]
    public void NeitherSaveWritesIntoAnInstalledRelease() {
        using var files = new TemporaryDirectory(bestEffortDelete: true, prefix: "puck-trust-boot-");
        using var row = EditorPlacementFixtures.Build();

        _ = files.WriteText(name: "install/stub.json", text: "{}");
        var installed = files.WriteText(name: "install/versions/1.0.0/worlds/starter/starter.puck", text: "// installed\n");
        var document = files.WriteText(name: "install/versions/1.0.0/worlds/starter/flat.world.json", text: "{}\n");

        foreach (var path in new[] { installed, document }) {
            var before = File.ReadAllText(path: path);

            Boot(definition: row.Server.Definition, files: files, inspect: services => {
                var saved = Answer(line: "world.save", services: services);

                Assert.Contains(actualString: saved, expectedSubstring: "nothing was written");
                Assert.Contains(actualString: saved, expectedSubstring: "the installed release 1.0.0");
                Assert.Contains(actualString: saved, expectedSubstring: "your own copy would go at");
                // The rule effect takes the same door.
                var server = services.GetRequiredService<WorldServer>();

                server.SaveEffectTap!(obj: server.CaptureSave(tick: (server.NextInputTick - 1UL)));
            }, path: path);
            Assert.Equal(actual: File.ReadAllText(path: path), expected: before);
        }
        Assert.Equal(actual: Directory.GetFiles(path: Path.GetDirectoryName(path: installed)!).Length, expected: 2);
    }
    [Fact]
    public void APersonsWorldNeverSavesIntoTheInstalledImportItBuildsOn() {
        using var files = new TemporaryDirectory(prefix: "puck-trust-import-");

        _ = files.WriteText(name: "install/stub.json", text: "{}");
        var shared = files.WriteText(name: "install/versions/1.0.0/worlds/shared.puck", text: $"schema: \"{WorldDefinition.SchemaVersion}\"\n\ndynamics [\n  {{ name: \"soft\", f: 1, r: 0, zeta: 1 }}\n]\n");
        var own = files.WriteText(name: "mine/own.puck", text: $"schema: \"{WorldDefinition.SchemaVersion}\"\ndocumentId: \"own\"\n\nimport \"../install/versions/1.0.0/worlds/shared\"\n");
        var before = (File.ReadAllText(path: shared), File.ReadAllText(path: own));
        var compiled = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: before.Item2, sourcePath: own);

        Assert.True(condition: WorldCompileSession.Shared.TryReadAuthored(authored: out var live, document: System.Text.Encoding.UTF8.GetBytes(s: compiled.RequireJson().ToJsonString()), path: own, reason: out var reason), userMessage: reason);
        // The session moved the imported row, which a save writes where it is authored: inside the release.
        var moved = live! with { DynamicsRaw = [.. live.Dynamics.Select(selector: static row => row with { Frequency = 2f })] };

        Assert.False(condition: WorldSourceSave.TrySave(bytesWritten: out var bytes, definition: moved, path: own, reason: out reason));
        Assert.Contains(actualString: reason, expectedSubstring: "shared.puck' is part of the installed release 1.0.0");
        Assert.Equal(actual: bytes, expected: 0L);
        Assert.Equal(actual: (File.ReadAllText(path: shared), File.ReadAllText(path: own)), expected: before);
    }
}
