using Microsoft.Extensions.DependencyInjection;
using Puck.Commands;
using Puck.DirectX.Presentation;
using Puck.Vulkan.Presentation;
using Xunit;

namespace Puck.World.Tests;

[Collection(SceneProbeCollection.Name)]
public sealed class WorldBootCompositionLawTests {
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BothRenderHostsRegisterOneCrossingCapture(bool offscreen) {
        var services = new ServiceCollection();
        if (offscreen) { services.AddWorldOffscreenPresentation(hostsOnDirectX: true); }
        else { services.AddWorldPresentation(hostsOnDirectX: true, physicalDevices: false); }
        var capture = Assert.Single(services, static service => service.ServiceType == typeof(WorldCrossingCapture));
        Assert.Equal(ServiceLifetime.Singleton, capture.Lifetime);
    }

    // A headless boot registers no pointer, cursor or presentation service, so every console module must activate
    // without one: the boot builds its command registry from these at start.
    [Fact]
    public void AHeadlessBootActivatesEveryCommandModule() => WithHeadlessRegistry(registry => {
        foreach (var line in (string[])["player.orbit", "player.steer"]) {
            var result = registry.Submit(line: line);
            Assert.False(condition: result.IsError, userMessage: result.Output);
        }
    });

    [Fact]
    public void EveryUnchangedReloadAnswersThePipedSessionOnce() {
        WithHeadlessHost(Fixtures.BuildDocument(), services => {
            var registry = new CommandRegistry(modules: services.GetServices<ICommandModule>(), authority: new ConsoleOperates());
            var input = new TextCommandSource(registry);
            var answers = new List<CommandResult>();
            using var session = input.CreateSession(onResult: (_, result) => {
                if (!string.IsNullOrEmpty(result.Output)) { answers.Add(result); }
            }, principal: Principal.Console);
            session.Enqueue("world.reload");
            session.Enqueue("world.reload");
            Assert.True(SpinWait.SpinUntil(() => {
                input.Collect();
                return answers.Count >= 2;
            }, TimeSpan.FromSeconds(20)), string.Join("\n", answers.Select(static answer => answer.Output)));
            input.Collect();
            Assert.Equal(2, answers.Count);
            Assert.All(answers, static answer => {
                Assert.False(answer.IsError, answer.Output);
                Assert.Contains("unchanged", answer.Output, StringComparison.Ordinal);
            });
        }, readSource: true);
    }

    // The composed modules under a registry whose console operates: the host is built but never started, so no boot row
    // stands for the World's own authority to resolve its grants from.
    private static void WithHeadlessRegistry(Action<CommandRegistry> inspect) => WithHeadlessHost(Fixtures.BuildDocument(), services =>
        inspect(new CommandRegistry(modules: services.GetServices<ICommandModule>(), authority: new ConsoleOperates())));

    internal static void WithHeadlessHost(WorldDefinition definition, Action<IServiceProvider> inspect, Action<IServiceCollection>? configure = null, bool readSource = false) {
        using var scratch = new Puck.Testing.TemporaryDirectory(
            bestEffortDelete: true,
            prefix: "puck-headless-boot-"
        );
        var extensions = Puck.Abstractions.PuckExtensionSet.Compose(extensions: []);
        var catalog = Puck.World.Machines.WorldMachineCatalog.From(extensions: extensions);
        var path = Path.Join(scratch.RootPath, "fixture.world.json");
        WorldDefinitionAdmission? admission = null;
        if (readSource) {
            File.WriteAllBytes(path, WorldDefinitionSerialization.Serialize(definition));
            Assert.True(WorldDefinitionLoader.TryLoadFileForAdmission(path, out admission, out _, out var reason, catalog: catalog), reason);
            definition = admission!.Definition;
        }
        // The host builder supplies what a boot reads from its host (logging, the application lifetime), as Program's does.
        var builder = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(settings: new());

        builder.Services.AddLogging();
        builder.Services.AddWorldBoot(inputs: new WorldBootInputs(
            Authenticator: new InertAuthenticator(),
            Caches: new WorldCacheRoots(
                compilations: Path.Join(path1: scratch.RootPath, path2: "compilations"),
                compiledWorlds: Path.Join(path1: scratch.RootPath, path2: "compiled-worlds"),
                meshes: Path.Join(path1: scratch.RootPath, path2: "meshes"),
                pipelines: Path.Join(path1: scratch.RootPath, path2: "pipelines"),
                shaders: Path.Join(path1: scratch.RootPath, path2: "shaders")
            ),
            Extensions: extensions,
            HostSettings: WorldHostSettings.Resolve(
                backendOverride: null,
                defaults: definition.Host,
                directXAvailable: false,
                exitAfterSecondsOverride: null,
                heightOverride: null,
                presentationOverride: WorldHostPresentation.None,
                presentModeOverride: null,
                widthOverride: null
            ),
            MachineCatalog: catalog,
            Source: new WorldDefinitionSource(
                Definition: definition,
                SourcePath: path
            ) { Admission = admission },
            StateRoot: new Puck.World.Server.WorldStateRoot(path: Path.Join(path1: scratch.RootPath, path2: "state"))
        ));

        configure?.Invoke(builder.Services);
        using var host = builder.Build();

        inspect(host.Services);
    }

    [Theory]
    [InlineData("world.interactions", CommandAudience.Operator)]
    [InlineData("world.fields", CommandAudience.Operator)]
    [InlineData("world.flock", CommandAudience.Operator)]
    [InlineData("world.navigation", CommandAudience.Operator)]
    [InlineData("world.explain", CommandAudience.Host)]
    [InlineData("pipeline.load", CommandAudience.Host)]
    [InlineData("world.transfer", CommandAudience.Host)]
    public void CompiledDiagnosticsAndPixelMaterialsRequireTheirAudience(string verb, CommandAudience audience) => WithHeadlessRegistry(registry => {
        // Compiled diagnostics and GPU material inspection cannot be reconstructed from a recipient's document.
        Assert.Equal(audience, Assert.Single(registry.Definitions, command => command.Name == verb).Audience);

        var source = new TextCommandSource(registry);
        using var router = new InputRouter(bindings: new NoBindings(), registry: registry, principalResolver: new SeatPrincipals());
        var answer = CommandResult.None;
        var seat = source.CreateSeatSession(router: router, slot: 1, onResult: (_, result) => answer = result, onSettled: (_, result) => answer = result);
        seat.Enqueue(verb);
        source.Collect();
        var tick = router.SnapshotForTick(tick: 1UL, windowEndTick: ulong.MaxValue);
        registry.ApplySnapshot(snapshot: in tick);
        source.Collect();
        Assert.True(answer.IsError, answer.Output);
        Assert.Contains(audience.Describe(), answer.Output);
        Assert.DoesNotContain(audience.Describe(), registry.Submit(verb).Output, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("player.cycle")]
    [InlineData("player.claim")]
    public void DeviceGesturesNameTheHostKeyboardOnlyForTheConsole(string verb) => WithHeadlessRegistry(registry => {
        Assert.Equal(CommandAudience.Local, Assert.Single(registry.Definitions, command => command.Name == verb).Audience);

        var source = new TextCommandSource(registry);
        using var router = new InputRouter(bindings: new NoBindings(), registry: registry, principalResolver: new SeatPrincipals());
        var answer = CommandResult.None;
        var seat = source.CreateSeatSession(router: router, slot: 1, onResult: (_, result) => answer = result, onSettled: (_, result) => answer = result);
        seat.Enqueue(verb);
        source.Collect();
        var tick = router.SnapshotForTick(tick: 1UL, windowEndTick: ulong.MaxValue);
        registry.ApplySnapshot(snapshot: in tick);
        source.Collect();
        Assert.True(answer.IsError, answer.Output);
        Assert.Contains("moves its own device by pressing it", answer.Output);
        Assert.DoesNotContain("moves its own device by pressing it", registry.Submit(verb).Output, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("world.status", "sleeping ")]
    [InlineData("world.gravity", "last globalTargets=")]
    public void RecipientSummariesExcludeAuthorityWork(string verb, string operatorField) => WithHeadlessRegistry(registry => {
        var source = new TextCommandSource(registry);
        using var router = new InputRouter(bindings: new NoBindings(), registry: registry, principalResolver: new SeatPrincipals());
        var answer = CommandResult.None;
        var seat = source.CreateSeatSession(router: router, slot: 1, onResult: (_, result) => answer = result);
        seat.Enqueue(verb);
        source.Collect();
        Assert.False(answer.IsError, answer.Output);
        foreach (var authorityField in new[] { "sleeping ", "source ", "documents ", "last globalTargets=", "areaMatches=" }) {
            Assert.DoesNotContain(authorityField, answer.Output, StringComparison.Ordinal);
        }
        Assert.Contains(operatorField, registry.Submit(verb).Output, StringComparison.Ordinal);
    });

    [Fact]
    public void SearchAudienceRefusalsAreInTheCatalog() =>
        Assert.Contains(RefusalCatalog.All(), entry => entry.Id == nameof(RuleRefusal.SearchWidensAudience));

    private sealed class NoBindings : IInputBindings {
        public IReadOnlyList<CommandBinding>? Resolve(int slot, string source) => null;
    }
    private sealed class SeatPrincipals : IPrincipalResolver {
        public Principal PrincipalOf(int slot) => Principal.Seat(slot);
    }
    // world.counters reads both backends alike: each backend's presenter registration carries its own
    // presentation.skipped source, registered without resolving a device or a presenter.
    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.10240")]
    public void EachBackendRegistersItsPresentationCounters() {
        var services = new ServiceCollection();

        services.AddVulkanPresenter();
        services.AddDirectXPresenter();

        var names = services
            .Where(predicate: static descriptor => ((descriptor.ServiceType == typeof(Puck.Abstractions.Counting.IWorkCounterSource)) && (descriptor.ImplementationInstance is Puck.Abstractions.Presentation.PresentationWork)))
            .Select(selector: static descriptor => ((Puck.Abstractions.Counting.IWorkCounterSource)descriptor.ImplementationInstance!).Name)
            .Order(comparer: StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            actual: names,
            expected: ["presentation.directx", "presentation.vulkan"]
        );
    }
}
