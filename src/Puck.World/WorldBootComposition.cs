using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Machines;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Windowing;
using Puck.Commands;
using Puck.GamingBricks.Forge;
using Puck.Hosting;
using Puck.Input;
using Puck.Launcher;
using Puck.Launcher.Linux;
using Puck.Launcher.Windows;
using Puck.Networking;
using Puck.Overlays;
using Puck.Platform;
using Puck.Platform.Audio;
using Puck.Platform.Linux;
using Puck.Platform.Windows;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.World.Addons;
using Puck.World.Audio;
using Puck.World.Client;
using Puck.World.Machines;
using Puck.World.Protocol;
using Puck.World.Server;
using Puck.World.Transpiler;

namespace Puck.World;

/// <summary>
/// The boot-shape composition split: <see cref="AddWorldAuthoritativeCore"/> is the whole
/// server-safe world — everything that works with no window, no GPU device, no swapchain, no audio device.
/// <see cref="AddWorldPresentation"/> layers the GPU host, render root, overlays, audio, and screens/machines/gamepads
/// on top. <c>Program.cs</c> composes a boot through <see cref="AddWorldBoot"/>, which registers what the boot resolved,
/// calls the core method always, and then the headless shape, <see cref="AddWorldOffscreenPresentation"/>, or
/// <see cref="AddWorldPresentation"/> as the resolved <see cref="WorldHostSettings"/> select. Every other dependency
/// is read from the <see cref="WorldDefinitionSource"/>/<see cref="WorldHostSettings"/>/<see cref="WorldSeatBindings"/>
/// singletons <see cref="AddWorldBoot"/> registers first. The class is public so the composition laws in
/// <c>tests/Puck.World.Tests</c> build the same service collection a boot builds and read what each shape registers,
/// with no device created.
/// <para><b>The command vocabulary must be identical in every boot shape.</b> The document validators (see
/// <c>WorldDefinitionValidator.ValidateBindingOverlays</c>, <c>BindingVocabularyHook</c>) check a world's
/// <c>bindingOverlays</c> — and the engine-default document's own wheels and editor pages, which every world
/// compiles in unconditionally — against whatever this composition registers, so a command a shipped world or the
/// engine default commits must be registered in every shape or a headless boot refuses a document a windowed one
/// admits. The editor verb family moved to <see cref="AddWorldAuthoritativeCore"/> wholesale because nothing
/// in its dependency chain is GPU-typed; <see cref="WorldUiCommandModule"/> and <see cref="WorldWheelCommandModule"/>
/// stay core-registered too but resolve their presentation dependency as optional and refuse by name at use — they
/// genuinely need their live presentation dependencies; the wheel also needs a windowed overlay.</para>
/// </summary>
public static class WorldBootComposition {
    private static WorldRenderSettings ReadRenderQuality(WorldDefinition definition) {
        var settings = new WorldRenderSettings(defaults: definition.Render);

        settings.ReadQuality(definition: definition);
        return settings;
    }
    // Points the render probe's sdf.transforms forwarder at the presenter's moved set the moment the presenter is built,
    // so world.counters can register it, and read it, before the presenter exists.
    private static WorldFramePresenter AttachTo(this WorldFramePresenter presenter, WorldRenderProbe probe) {
        probe.Transforms.Retarget(target: presenter.MovedTransforms);
        probe.ProgramBuildsSource = () => presenter.Composed.ProgramBuilds;
        probe.Composition = presenter.Composed;
        probe.MathTexts = presenter.DescribeMathTexts;

        return presenter;
    }
    // Compiles a delivered document's navigation for a seat's senses, its bakes on the host's pool.
    private static Func<WorldDefinition, Puck.World.Client.IWorldSeatNavigation?, Puck.World.Client.IWorldSeatNavigation> NavigationCompiler(Puck.Hosting.Jobs.JobPool? jobs) =>
        (definition, previous) => WorldDocumentNavigation.Compile(definition: definition, jobs: jobs, previous: (previous as WorldDocumentNavigation));
    private static WorldViewGraphHost BuildGraphHost(IServiceProvider sp) {
        var documentDirectory = WorldDocumentPaths.DirectoryOf(documentPath: sp.GetRequiredService<WorldDefinitionSource>().SourcePath);
        // A compiled package carries its package store beside its root document (`puck assemble worlds` writes it at the
        // root of the laid-out worlds/), so a source row naming a packaged pipeline loads its package and compiles
        // nothing; a source boot has no store and compiles on first use.
        var host = new WorldViewGraphHost(
            packager: new ShaderPackager(
                compiler: sp.GetRequiredService<ShaderCompiler>(),
                store: Path.Combine(
                    path1: documentDirectory,
                    path2: ShaderPackager.StoreDirectoryName
                )
            ),
            documentDirectory: documentDirectory
        );

        // The graph pointer's source: the process's one pointer store, read NON-destructively (position + primary
        // button — never the drained motion/wheel accumulators WorldSeatViewInput owns), on the seat the pointer rides.
        // An offscreen boot has no input observer; its inspection override never writes a press into this store.
        if (
            (sp.GetService<WorldPointer>() is { } pointer) &&
            (sp.GetService<PlayerRoster>() is { } roster)
        ) {
            host.ReadPointer = () => {
                var slot = WorldPointerSlot.Resolve(roster: roster);

                return new WorldPipelinePointerSample(
                    ClientPosition: pointer.Position(slot: slot),
                    HasPosition: pointer.HasPosition(slot: slot),
                    Pressed: pointer.IsButtonDown(
                        button: 0,
                        slot: slot
                    )
                );
            };
        }

        host.Report = (name, message) => Console.Error.WriteLine(value: $"[pipeline: {name} {message}]");
        // The world.rates levers rate the nested views and screens the host's footprints demand.
        host.RenderSettings = sp.GetService<WorldRenderSettings>();
        return host;
    }
    // Both presentation modes use the same capture target and crossing observer. Headless hosts have neither.
    private static void AddRenderProbe(IServiceCollection services) {
        services.AddSingleton(implementationFactory: static sp => new WorldRenderProbe());
        // The capture world.screenshot <path> crossing arms for the first frame a seat presents after its route moves.
        services.AddSingleton(implementationFactory: static sp => new WorldCrossingCapture(
            captureTarget: () => sp.GetRequiredService<WorldRenderProbe>().Root,
            continuum: sp.GetRequiredService<WorldContinuum>(),
            routes: sp.GetRequiredService<WorldSeatAuthorityRouter>(),
            viewports: sp.GetRequiredService<WorldSeatViewports>()
        ));
        services.AddSingleton<IGpuWorkRegistry>(implementationFactory: static sp => sp.GetRequiredService<WorldRenderProbe>());
        // The engine readiness world.wait ready waits on and a scheduled capture's hold reads.
        services.AddSingleton<IWorldEngineReadiness>(implementationFactory: static sp => sp.GetRequiredService<WorldRenderProbe>());
        services.AddSingleton<IWorldBakeReadiness>(implementationFactory: static sp => sp.GetRequiredService<WorldScreenBinder>());
        services.AddSingleton<IWorldIterationReadiness>(implementationFactory: static sp => sp.GetRequiredService<WorldIterationClock>());
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationFactory: static sp => sp.GetRequiredService<WorldRenderProbe>().Transforms);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationFactory: static sp => sp.GetRequiredService<WorldRenderProbe>().MeshInputs);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationFactory: static sp => sp.GetRequiredService<WorldRenderProbe>().MeshSkin);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationFactory: static sp => sp.GetRequiredService<WorldRenderProbe>().MeshShares);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationFactory: static sp => sp.GetRequiredService<WorldRenderProbe>().MeshCache);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationFactory: static sp => sp.GetRequiredService<WorldRenderProbe>().MeshIrradiance);
    }
    // Both GPU shapes inspect their actual composed view through one cursor feed and picker. Offscreen has no
    // window observer or overlay; its console override supplies the point and its HUD store stays empty.
    private static void AddWorldInspection(IServiceCollection services) {
        services.AddSingleton<WorldPointer>();
        services.AddSingleton<WorldContacts>();
        services.AddSingleton<WorldSeatViewInput>();
        services.AddSingleton<WorldSeatViewports>();
        services.AddSingleton<HudStore>();
        services.AddSingleton<CursorStore>();
        services.AddSingleton(implementationFactory: static sp => {
            var watch = sp.GetRequiredService<WorldSourceWatch>();

            return new WorldInspector(
                client: sp.GetRequiredService<WorldClient>(),
                cursor: sp.GetRequiredService<WorldCursorFeed>(),
                fps: sp.GetRequiredService<FrameRateMonitor>(),
                probe: sp.GetRequiredService<WorldRenderProbe>(),
                reloadError: () => watch.LastError,
                router: sp.GetService<WorldSeatAuthorityRouter>(),
                seats: sp.GetRequiredService<WorldEditorSeats>(),
                timing: sp.GetRequiredService<WorldGpuTiming>(),
                viewports: sp.GetRequiredService<WorldSeatViewports>(),
                views: sp.GetRequiredService<WorldViewGraphHost>()
            );
        });
        services.AddSingleton<IInspectorSource>(implementationFactory: static sp => sp.GetRequiredService<WorldInspector>());
        services.AddSingleton(implementationFactory: static sp => new WorldCursorFeed(
            bindings: sp.GetRequiredService<WorldSeatBindings>(),
            pointer: sp.GetRequiredService<WorldPointer>(),
            roster: sp.GetRequiredService<PlayerRoster>(),
            client: sp.GetRequiredService<WorldClient>(),
            viewInput: sp.GetRequiredService<WorldSeatViewInput>(),
            viewports: sp.GetRequiredService<WorldSeatViewports>(),
            hud: sp.GetRequiredService<HudStore>(),
            store: sp.GetRequiredService<CursorStore>(),
            facts: sp.GetRequiredService<WorldOverlayFacts>(),
            panes: sp.GetRequiredService<WorldViewGraphHost>()
        ) { EditorSeats = sp.GetRequiredService<WorldEditorSeats>() });
    }
    // host.icon resolved the way every other document-relative path in this file is: against the world document's own
    // directory, so an author's icon travels beside their world file rather than having to be installed next to the
    // engine. Rooted paths pass through untouched. An unauthored icon stays null all the way down, which is what tells
    // the platform backend to wear the host executable's own icon resource (Puck.World.csproj's <ApplicationIcon>) —
    // the same puck.ico Explorer and a pinned shortcut already show, with no file to find at runtime.
    private static string? ResolveAuthoredIcon(string? icon, string documentPath) {
        if (string.IsNullOrWhiteSpace(value: icon)) {
            return null;
        }

        return WorldDocumentPaths.Resolve(
            documentDirectory: WorldDocumentPaths.DirectoryOf(documentPath: documentPath),
            path: icon
        );
    }

    /// <summary>
    /// The authoritative core registers every server-safe service in every boot shape.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="scenario">Whether the process hosts an isolated deterministic scenario.</param>
    /// <param name="liveCapture">The live image sources allowed by the launch options.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddWorldAuthoritativeCore(this IServiceCollection services, WorldFolderTrust.LiveCapture liveCapture, bool scenario) {
        ArgumentNullException.ThrowIfNull(argument: services);
        Puck.Memory.PuckMemoryServiceRegistration.AddPuckAllocator(services: services);

        // The boot's own work counts, which every boot shape does before the first tick; a counters report reads
        // every registered work source.
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: WorldBootWork.Process);
        // What keeping presentation-tier recipients current costs: projections, deltas, their bytes and the anchor rows
        // held per recipient.
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: WorldProjectionWork.Process);
        // Where content read by pin was found: a file a loaded world names, the content store, or nowhere.
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: WorldProjectionContent.Resolver.Work);
        // What render nodes' frame record jobs cost the frame thread, phase by phase.
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.Shaders.RenderRecordWork.Process);
        // The certified body sweeps every authoritative shape runs: what proving a moving body's travel costs.
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.Physics.FixedContactSweepWork.Process);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.Physics.FixedStaticContactWork.Process);
        // Route searches, goal fields derived and the steps bodies read from them: what finding the way costs.
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.Physics.Navigation.NavigationSearchWork.Process);
        // The bodies each tick steps, and the parked rigid bodies a contact-field change wakes.
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: WorldBodyWork.Process);
        // The population scans a tick takes beside stepping bodies: fact derivations, continuation folds, perception images.
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: WorldTickWork.Process);
        // What computing a tick's world events costs: collision sensing over the bodies a listener observes, region tests, edges.
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: WorldEventWork.Process);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: WorldFederationWork.Process);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.Physics.Fields.FieldLattice.ProcessWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.Physics.FixedNet.ProcessWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: WorldScatterWork.ProcessWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.SignedDistance.Queries.SdfBoundsCache.ProcessWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.SignedDistance.Queries.SdfFieldEvaluator.PointWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.SignedDistance.Queries.SdfFieldEvaluator.RegionWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.SignedDistance.Queries.SdfFieldEvaluator.WideWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.SignedDistance.Queries.SdfQueryWork.ProcessWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.SignedDistance.SdfShadeProgram.CompileWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: WorldCreationWork.ProcessWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: WorldFieldQueryWork.Process);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: WorldPoseWork.Process);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.SdfVm.SdfMeshHistory.ProcessWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.SdfVm.SdfRowChecks.ProcessWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.SdfVm.SdfCaptureWork.ProcessWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.Abstractions.Gpu.GpuMemoryBlockWork.Process);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.SdfVm.SdfCadenceWork.ProcessWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.SdfVm.SdfGlassWork.ProcessWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.SdfVm.SdfResidencyWork.ProcessWork);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: Puck.SdfVm.SdfMeshCollapse.ProcessWork);

        // The owned-world catalog (files under the state root; the storage.* verbs sync it to the per-user cloud
        // container): loaded once at startup, malformed documents refused by name — the roster and the settings verbs
        // read it live.
        services.AddWorldOwnedWorlds();
        services.AddSingleton<WorldServiceExtensions>();
        services.AddHostedService(implementationFactory: static sp => sp.GetRequiredService<WorldServiceExtensions>());
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldExtensionsCommandModule(authority: sp.GetRequiredService<IWorldConsoleAuthority>()));

        // The participant roster (up to four players, one avatar + viewport each; player 1 always joined, seated on
        // the boot profile) and its console/keyboard verb surface, plus the real-time profile/settings verbs
        // (aggregated into the CommandRegistry with every other module).
        // The roster submits its seats' sessions through the bare transport: a seat is not a console line.
        services.AddSingleton<PlayerRoster>(implementationFactory: static sp => new PlayerRoster(
            definition: sp.GetRequiredService<WorldDefinition>(),
            link: sp.GetRequiredService<LoopbackTransport>(),
            profiles: sp.GetRequiredService<WorldServer>().CaptureRosterProfiles(),
            seatBindings: sp.GetRequiredService<WorldSeatBindings>()
        ));
        // The per-seat PERCEPTION ANCHOR — the one body index all seat-relative presentation (camera eye, audio
        // listener, seat.<n>.position.* HUD bindings, crowd soft-shadow centers) derives from; today always the
        // seat's bound body (pure indirection — a future route-target swap moves the anchor here, in one place).
        // CORE: the HUD binding resolver and body.where's anchor echo consume it in every boot shape;
        // presentation's frame source and scene emitter reach the same singleton.
        services.AddSingleton<WorldPerceptionAnchor>();
        // The speech clock every speech path stamps (chat today) and every Speaking predicate / RecentSpeaker
        // anchor reads. Core: chat is core, and the HUD read-back evaluates the predicate headless.
        services.AddSingleton<WorldSpeechClock>();
        // The seat authority router — a small fixed CAS table WorldInstanceHost publishes claims into, from the tick
        // thread or a federated observer's worker, consumed by WorldClient's seat-submission doors,
        // WorldFramePresenter's per-seat loop, WorldHudBindingResolver, and WorldAudioDirector's listener resolution.
        // Its change edge reaches subscribers only on the pump thread (WorldHostStep delivers it).
        services.AddSingleton<WorldSeatAuthorityRouter>();
        services.AddSingleton<IInputSlotResolver>(implementationFactory: static sp => sp.GetRequiredService<PlayerRoster>());
        // The roster answers BOTH input seams: which slot a device belongs to, and who is acting through that slot.
        // The mixer stamps every captured entry from the second one, so a claimed slot's input carries the claimant's
        // identity.
        services.AddSingleton<IPrincipalResolver>(implementationFactory: static sp => sp.GetRequiredService<PlayerRoster>());
        services.AddSingleton<ICommandModule, PlayerCommandModule>();
        services.AddSingleton<ICommandModule, WorldPointerCommandModule>();
        // The seat-routed document-write twins (player.row.set / player.state.cell.set) — a crossed traveler's
        // console door onto the forwarded-submission path.
        services.AddSingleton<ICommandModule, WorldRoutedRowCommandModule>();
        services.AddSingleton<ICommandModule, WorldSeatCameraCommandModule>();
        services.AddSingleton<ICommandModule, IdentityCommandModule>();
        services.AddSingleton<ICommandModule, ChatCommandModule>();
        services.AddSingleton<ICommandModule, ForgeCommandModule>();

        // The rebind surface — player.bind (live session remap + chord rows) / player.bindings (echo the composed
        // active mapping) / player.signal (synthesized raw input over the pipe) / identity.bindings.save (fold
        // session rebinds into the seat's owned identity world). A SEPARATE module to keep each class
        // under its probe ceilings. The router reaches the module LAZILY: the router's factory consumes the
        // CommandRegistry, which aggregates every ICommandModule — a direct dependency would cycle the container.
        services.AddSingleton<Func<InputRouter>>(implementationFactory: static sp => (() => sp.GetRequiredService<InputRouter>()));
        // The registry reaches this module the same lazy way, for the same cycle: world.affordances reads the built
        // registry at dispatch to emit the manifest the binding vocabulary checks validate against.
        services.AddSingleton<Func<CommandRegistry>>(implementationFactory: static sp => (() => sp.GetRequiredService<CommandRegistry>()));
        // The raw window-input fan-out a synthesized mouse control takes ahead of the router — lazy for the same
        // cycle (its console sink reaches the registry) and optional: it is a presentation registration, absent on
        // a headless boot, where player.signal's mouse twin falls back to the router alone.
        services.AddSingleton<Func<WorldWindowInputObservers?>>(implementationFactory: static sp => (() => sp.GetService<WorldWindowInputObservers>()));
        services.AddSingleton<ICommandModule, WorldBindingCommandModule>();

        // The stamp pool (dynamic-creation/placement animation accounting) — plain data, no render dependency.
        // Shared by the (core) audio director's panning source and the (presentation) frame source.
        services.AddSingleton<WorldCreationInstances>();

        // The audio director: derives the emitter table from the delivered definition and resolves poses (the actual
        // WASAPI device pump — WorldAudioRenderService — is presentation-only). Registered here because the core
        // mutation module's world.save/world.status round-trip live render/audio levers into the document, and the
        // shared post-build echo/cue wiring submits cues unconditionally (a cue submitted with no device pump
        // attached is simply never drained — harmless headless).
        services.AddSingleton(implementationFactory: static sp => new WorldAudioDirector(
            client: sp.GetRequiredService<WorldClient>(),
            animator: sp.GetRequiredService<WorldCreationInstances>(),
            perception: sp.GetRequiredService<WorldPerceptionAnchor>(),
            speech: sp.GetRequiredService<WorldSpeechClock>(),
            evaluator: sp.GetRequiredService<IOverlayPredicateEvaluator>()
        ) {
            // A tune is synthesized by the Gaming Brick core the composition root holds.
            TuneSources = static document => new Puck.World.Audio.TuneMachineSource(document: document),
        });
        // The music read-backs read the director's delivered score and the authority's clock, neither of which needs a
        // device, so a headless script reads music.state as a windowed one does.
        services.AddSingleton<ICommandModule, WorldMusicCommandModule>();
        services.AddSingleton(implementationFactory: static sp => new WorldSeatBodies(
            perception: sp.GetRequiredService<WorldPerceptionAnchor>(),
            seatBindings: sp.GetRequiredService<WorldSeatBindings>(),
            seatRouter: sp.GetRequiredService<WorldSeatAuthorityRouter>()
        ));
        services.AddSingleton(implementationFactory: static sp => {
            var gamepads = sp.GetService<GamepadManager>();

            return new WorldHapticDirector(
                domains: sp.GetRequiredService<WorldValueDomainGuard>(),
                outputResolver: ((gamepads is not null)
                    ? deviceId => (gamepads.TryGetOutput(
                        deviceId: deviceId,
                        output: out var output
                    )
                        ? output
                        : null)
                    : null),
                bodies: sp.GetRequiredService<WorldSeatBodies>(),
                roster: sp.GetRequiredService<PlayerRoster>(),
                seatBindings: sp.GetRequiredService<WorldSeatBindings>()
            );
        });
        services.AddSingleton<ICommandModule, WorldHapticsCommandModule>();
        // The keyboard lamps: every boot shape paints each seat's legend from its world's keyLights section, and only a
        // boot that opens physical devices registers the loop that writes it to the platform's lamp arrays.
        services.AddSingleton(implementationFactory: static sp => new WorldKeyLightDirector(
            bodies: sp.GetRequiredService<WorldSeatBodies>(),
            driver: sp.GetService<Puck.Input.Lighting.LampLegendDriver>(),
            roster: sp.GetRequiredService<PlayerRoster>(),
            seatBindings: sp.GetRequiredService<WorldSeatBindings>()
        ));
        services.AddSingleton<ICommandModule, WorldKeyLightCommandModule>();

        // The server's entity table — the four local seats plus up to 124 network stand-ins the world.population verb
        // activates — the one body system the snapshot reports, sized by the world's authored capacity and rendered through the
        // hybrid avatar/crowd representation.
        services.AddSingleton<WorldPopulation>();

        // The render-capacity oracle the server consults before applying a render-relevant mutation, and the boot
        // scene's envelope counted on the CPU, which WorldPostBuildWiring checks the boot against and registers with
        // the oracle on every boot, headless or windowed, so an over-ceiling edit is refused at apply time either way.
        services.AddSingleton<WorldRenderEnvelope>();
        services.AddSingleton(implementationFactory: static sp => new WorldSceneEnvelope(boot: sp.GetRequiredService<WorldClient>().Definition));
        services.AddSingleton<WorldTextCatalog>();

        // Bound to stderr, and registered so the WorldServer constructor below resolves it as its own optional
        // narrationSink parameter — attached before construction narrates the document's own authored grants,
        // which a sink only attached after the container finishes building the server would otherwise miss.
        services.AddSingleton<IWorldNarrationSink, WorldConsoleNarrationSink>();
        // The authoritative world server and the in-process loopback fronting it: the client submits intents,
        // commands, session requests, and buffered live edits (mutations, definition swaps, journal undo) over
        // IServerLink; the server applies them at its step boundary, answers queries, and pushes each tick's snapshot
        // (and, after an applied edit, the new definition) to every bound client sink.
        services.AddSingleton<WorldServer>();
        // IWorldServerHost is the seam Puck.World.Protocol's LoopbackTransport holds instead of the concrete WorldServer
        // type (Puck.World.Protocol cannot reference Puck.World.Server) — WorldServer implements it directly, so this is
        // a type mapping onto the same singleton, never a second instance.
        services.AddSingleton<IWorldServerHost>(implementationFactory: static sp => sp.GetRequiredService<WorldServer>());
        // The boot server's own counters (state.arena, state.rules, state.search) for world.counters.
        services.AddWorldServerCounters();
        services.AddSingleton<WorldLinkBoundary>();
        services.AddSingleton<LoopbackTransport>();
        // The console's handlers submit through the boot row's console link, which registers each line in the console's
        // table so its verdict answers and counts; the client, the roster, the camera and the boot row's own tape and
        // reloads keep the bare transport, which registers nothing.
        services.AddSingleton<WorldConsoleServerLink>(implementationFactory: static sp => sp.GetRequiredService<LoopbackTransport>().ForConsole(row: sp.GetRequiredService<WorldDeferredVerbEchoes>().ForRow(row: WorldInstanceHost.BootInstanceName)));
        services.AddSingleton<IServerLink>(implementationFactory: static sp => sp.GetRequiredService<WorldConsoleServerLink>());

        // The QUIC peer endpoint is registered in every boot shape, sharing the process's networking owner,
        // but only ever bound when host.listen/--listen names an endpoint (WorldPeerListenerService binds it while the
        // host starts, before any pump registered after this core). Disposed by the container at shutdown
        // (IDisposable), which stops the listener and drops every connection.
        services.AddSingleton<WorldPeerHost>();
        services.AddHostedService<WorldPeerListenerService>();

        // The addon principals: mounts the world document's enabled Simulation-lane rows through a Puck.Scripting
        // AddonHost (consumed, never modified) and attaches itself to the server, which then pumps it at three pinned
        // points inside its own Step — guests run at the top, their contributions apply after the intent drain, and
        // their reads resolve after the step. Constructed here rather than by the server so mounting happens AFTER
        // the server's constructor settled the document's grants (the mount-time disclosure must report a settled
        // table). DI disposes it (the owned Wasmtime engine/stores).
        services.AddSingleton(implementationFactory: static sp => WorldAddonRuntime.Create(
            definition: sp.GetRequiredService<WorldDefinition>(),
            server: sp.GetRequiredService<WorldServer>()
        ));

        // The shared live composition-override store — written by DeliverComposition (an accepted
        // view.override layout/camera), read by the frame source's view composer. Plain state either way.
        services.AddSingleton<WorldCompositionState>();

        // The window composer — layout selection + eased transitions. Core, both boot shapes: WorldSimulation's
        // per-tick context publish and WorldPostBuildWiring's boot-census seed both read ActiveLayoutName, so it must
        // resolve without presentation. Headless simply has no reader for the frame-driven half.
        services.AddSingleton<WorldViewComposer>();

        // The local seats' live orbit state is harmless headless data and must exist before WorldClient: camera-
        // relative world-frame intent composition reads the same yaw the presentation camera renders. Pointer/stick
        // consumers remain presentation-only and are registered later.

        // The client half: the snapshot-fed entity view + per-tick seat-intent submitter, bound to the loopback at
        // construction (the bind delivers a primer snapshot). Headless-safe BY DESIGN — see WorldClient's own doc
        // comment: a client composed without the presentation services simply drops accepted levers rather than
        // failing to construct. Needed here (not just presentation) because WorldScreenBinder (an
        // ISdfAnchorSource consumer) and WorldAudioDirector both take it, and both are core.
        services.AddSingleton(implementationFactory: static sp => {
            var client = new WorldClient(
                roster: sp.GetRequiredService<PlayerRoster>(),
                definition: sp.GetRequiredService<WorldDefinition>(),
                composition: sp.GetRequiredService<WorldCompositionState>(),
                seatRouter: sp.GetRequiredService<WorldSeatAuthorityRouter>()
            );

            // The local client sink stays attached for the whole process lifetime, so its lease is deliberately never disposed.
            _ = sp.GetRequiredService<WorldServer>().AttachLocalPresentation(sink: client);

            return client;
        });
        // The client's state mirror counts its reads as presentation.mirror.
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationFactory: static sp => sp.GetRequiredService<WorldClient>().StateMirror);

        // The live per-seat binding-bar visibility overrides the binding-bar lever writes and WorldBindingBarControl
        // reads. Core data: the read-back verb and the world.save fold both exist headless.
        services.AddSingleton<WorldBindingBarVisibility>();

        // The accepted-session-lever applier: the ONLY writer of the live presentation knobs the lever verbs move
        // (world.volume / world.shadows / world.target / world.binding-bar and their siblings), registered here by
        // name. Every dependency (render settings, present pacing, audio director, bar visibility) is core data, so
        // the sink itself constructs core; its ATTACHMENT to the client (WorldClient.AttachSessionLevers) happens in
        // the shared post-build wiring step (WorldPostBuildWiring) instead of the old render-root factory, so a lever
        // still reaches the client headless (dropped harmlessly, per WorldClient's own doc comment) instead of never
        // being wired at all.
        services.AddSingleton(implementationFactory: static sp => WorldSessionLevers.Compose(
            settings: sp.GetRequiredService<WorldRenderSettings>(),
            pacing: sp.GetRequiredService<PresentPacingControl>(),
            audio: sp.GetRequiredService<WorldAudioDirector>(),
            bindingBar: sp.GetRequiredService<WorldBindingBarVisibility>()
        ));

        // The frame-rate witness (a plain 2-second rolling window over presentation-fed deltas — no device
        // dependency to construct) and the live render settings (console-mutated in real time). Both core because
        // world.hud's live binding resolver (world.fps/world.tick) reads them
        // regardless of boot shape; presentation is the only thing that ever FEEDS
        // FrameRateMonitor real samples, so world.fps reads "no frames sampled yet" headless (there is no world.fps
        // verb headless anyway — it lives on the presentation-only WorldCommandModule).
        services.AddSingleton<FrameRateMonitor>();
        // The live render settings boot from the definition's render-lever defaults (then the console verbs move
        // them live).
        services.AddSingleton(implementationFactory: static sp => ReadRenderQuality(definition: sp.GetRequiredService<WorldDefinition>()));
        // What the world.rates levers held: the bodies, views, screens and far cascades that updated less often.
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationFactory: static sp => sp.GetRequiredService<WorldRenderSettings>().RateCounts);

        // Both platforms TryAdd their backends. Supply the inert ones first so even discovery, a late rebind,
        // a probe and a HUD source can only reach devices the person allowed at launch.
        if (!liveCapture.Camera) { services.AddSingleton<ICameraCaptureService, NullCameraCaptureService>(); }
        if (!liveCapture.Desktop) { services.AddSingleton<INativeImageCaptureService, NullNativeImageCaptureService>(); }
        if (OperatingSystem.IsWindows()) {
            services.AddWindowsCameraCapture();
        } else {
            services.AddLinuxCameraCapture();
        }

        // The camera-probes host: probe lifecycle, axis-to-command capture, and parameter/control writes — an
        // ISnapshotInputCapture contribution both host loops service once per host frame. Core, not presentation:
        // a track-input probe and its axis bindings need no window, and a camera-input probe headless simply
        // faults by name (no camera GPU tier) while a parameter binding finds no composed pass to write.
        services.AddWorldProbes();

        // The reserved derived-face slot range (None-sourced placeholders, so a creation FACE appearing at a later
        // delivery re-points a slot that already exists — the render provider key set is frozen at boot) —
        // shared by WorldMachineHost and WorldScreenBinder below so BOTH see the identical index set.
        static IReadOnlyList<WorldScreen> ExpandedScreens(WorldDefinition definition) =>
            [.. definition.Screens, .. WorldPrototypeFacets.ReservedFaceSlots(
                    derivedFaceBase: WorldPlacementPolicy.DerivedFaceBase(definition: definition),
                    derivedFaceScreens: definition.DerivedFaceScreens
                )];
        // Machines synthesize audio only where an audio device can play it: a headless or offscreen host, or a platform
        // with no render backend, registers no device factory, and its machines pay nothing for audio.
        static int MachineAudioSampleRate(IServiceProvider services) =>
            ((services.GetService<IAudioRenderDeviceFactory>() is null) ? 0 : Puck.Audio.Mixing.MachineAudioRate.SampleRate);

        // The narration hub of the peers constructed before WorldServer: WorldMachineHost (a constructor parameter of
        // WorldServer — see the remarks below) and the owned-world catalog (its identity refusals and a replay's
        // profile drift). Neither can share WorldServer's hub without a circular dependency, so this one is theirs.
        // Bound to stderr in the same factory that constructs it, before anything resolves it — both narrate from
        // inside their own constructors (a declared machine's boot fault, a refused owned world), so attaching only
        // after the container finishes building them, the way WorldPostBuildWiring.Install attaches
        // WorldInstanceHost's, would miss those lines.
        services.AddSingleton(implementationFactory: static sp => {
            var hub = new WorldOutputHub();

            _ = hub.AttachNarrationSink(sink: new WorldConsoleNarrationSink());

            return hub;
        });

        // The authoritative screen-machine host — owns every booted IMachineRuntime, in EVERY boot shape: registered
        // here (not under AddWorldPresentation) so a headless boot's cabinets run exactly like a windowed one's. A
        // PEER singleton to WorldServer (which takes it as a constructor parameter), never a private field WorldServer
        // builds, so the container disposes the machines it holds.
        services.AddSingleton(implementationFactory: static sp => new WorldMachineHost(
            screens: ExpandedScreens(definition: sp.GetRequiredService<WorldDefinition>()),
            catalog: sp.GetRequiredService<WorldMachineCatalog>(),
            narrationHub: sp.GetRequiredService<WorldOutputHub>(),
            contentAdmissionPolicy: sp.GetRequiredService<IMachineContentAdmissionPolicy>()
        ) {
            AudioSampleRate = MachineAudioSampleRate(services: sp),
            SynchronousSteps = () => (sp.GetService<PresentPacingControl>()?.TickLocked == true),
        });
        // WorldServer's own constructor asks the container for IWorldMachineHost (its parameter type — Server
        // carries no reference to the concrete host); this shares the SAME peer singleton the line above registers,
        // never a second instance.
        services.AddSingleton<IWorldMachineHost>(implementationFactory: static sp => sp.GetRequiredService<WorldMachineHost>());
        // The screen-machine host builder every offline re-drive (WorldReplayTape/WorldReplayInspector/
        // WorldReplaySnapshot) and a spawned instance's own empty host (WorldInstanceHost) construct through —
        // Puck.World.Server carries no reference to Puck.World.Machines' WorldMachineHost, so it cannot build
        // one itself. Mirrors the addon seam's identical factory shape (below).
        // Every host resolves a cabinet's relative content beside the directory of the definition it prepares
        // (WorldDefinition.DocumentDirectory), as the live host does.
        services.AddSingleton<Func<IReadOnlyList<WorldScreen>, IEnumerable<IMachineEngine>, WorldOutputHub?, IWorldMachineHost>>(implementationFactory: static sp => (screens, engines, narrationHub) => new WorldMachineHost(
            screens: screens,
            catalog: sp.GetRequiredService<WorldMachineCatalog>(),
            narrationHub: narrationHub,
            contentAdmissionPolicy: sp.GetRequiredService<IMachineContentAdmissionPolicy>()
        ) {
            AudioSampleRate = MachineAudioSampleRate(services: sp),
            SynchronousSteps = () => (sp.GetService<PresentPacingControl>()?.TickLocked == true),
        });

        // Where every presentation reports a bound value it clamps into its field's domain; WorldPostBuildWiring routes
        // the reports to the host's diagnostic fan-out.
        services.AddSingleton<WorldValueDomainGuard>();
        // The screen binder — owns the declared screens' CPU-fed GPU sources (test patterns, the shared webcam,
        // window captures) and READS Server.WorldMachineHost's outputs for a machine-owning index (it no longer
        // boots, steps, or owns a machine itself — see WorldMachineHost's own remarks). CORE (not presentation-only)
        // because WorldPlacementCommandModule's world.faces and PlayerCommandModule's body.engage both read its
        // bound/unbound state. ConfigureViews (the camera and session views) is ONLY ever called from
        // presentation-only code (WorldRenderRoot.Build) — a headless boot constructs the binder as pure state and
        // never GPU-wires it, so no capture device or GPU-side texture is ever touched.
        services.AddSingleton(implementationFactory: static sp => {
            var definition = sp.GetRequiredService<WorldDefinition>();
            var probe = sp.GetService<WorldRenderProbe>();
            var binder = new WorldScreenBinder(
                client: sp.GetRequiredService<WorldClient>(),
                feed: sp.GetRequiredService<WorldPresentationFeed>(),
                renderProbe: probe,
                screens: ExpandedScreens(definition: definition),
                cameraCapture: sp.GetRequiredService<ICameraCaptureService>(),
                windowCapture: sp.GetRequiredService<INativeImageCaptureService>(),
                cameras: definition.Cameras,
                screenMaterials: definition.ScreenMaterials,
                anchors: sp.GetRequiredService<WorldClient>(),
                stamps: sp.GetRequiredService<WorldCreationInstances>(),
                // Seat-relative and ranked camera anchors resolve per seat through the perception anchor and the
                // overlay facts; the facts are resolved lazily because they read the binder-independent input
                // router, which the boot order registers after this factory runs.
                perception: sp.GetRequiredService<WorldPerceptionAnchor>(),
                facts: () => sp.GetRequiredService<WorldOverlayFacts>(),
                speech: sp.GetRequiredService<WorldSpeechClock>(),
                // On the D3D12 host the window/monitor capture feeds publish GPU-side into shared textures the
                // screens sample directly; the Vulkan host keeps the CPU-pixel transport for THOSE. The shared
                // camera rides its GPU tier on both hosts (see WorldScreenBinder.TryProvisionSharedRing). Headless
                // never resolves either backend, so this bool only matters once presentation composes.
                hostsOnDirectX: sp.GetRequiredService<WorldHostSettings>().HostsOnDirectX,
                paperWhiteNits: sp.GetRequiredService<WorldHostSettings>().PaperWhiteNits,
                domains: sp.GetRequiredService<WorldValueDomainGuard>(),
                // A camera is an input device seated like a pad — the binder resolves a seat to its bound device
                // through the SAME roster every other device-aware seam reads.
                roster: sp.GetRequiredService<PlayerRoster>(),
                // An offscreen host serves captures, so every frame it produces fills external images.
                alwaysFillsCaptures: sp.GetRequiredService<WorldHostSettings>().Offscreen,
                // Image producers the host registers beside the four the engine ships.
                producers: [.. sp.GetServices<IWorldImageProducer>()],
                // Shared surfaces export through Direct3D 12, on either render backend, where the platform has them.
                surfaceExports: (OperatingSystem.IsWindowsVersionAtLeast(major: 10, minor: 0, build: 10240) ? new Puck.DirectX.DirectXGpuSurfaceExportProvider() : null)
            ) {
                // The binder cannot name the instance host; it lists the worlds seats are routed to on other authorities
                // through this reader, which reads the seats' routes only.
                RemoteSeatEndpoints = sp.GetRequiredService<WorldInstanceHost>().AddRemoteSeatEndpoints,
                // The baked meshes persist in the device cache the boot was handed, so an unchanged world reboots without
                // baking; a composition without the roots keeps them for the run.
                // Every residency's bake runs its stages on the composed job pool, the one the host loop caps and settles.
                MeshLibrary = new SdfMeshLibrary(allocator: sp.GetRequiredService<Puck.Abstractions.Memory.IAllocator>(), store: ((sp.GetService<WorldCacheRoots>() is { } caches)
                    ? new SdfMeshStore(directory: caches.Meshes, packageDirectory: caches.PackageMeshes, allocator: sp.GetRequiredService<Puck.Abstractions.Memory.IAllocator>())
                    : null)) {
                    Jobs = sp.GetRequiredService<Puck.Hosting.Jobs.JobPool>(),
                    Policy = (sp.GetService<WorldCacheRoots>()?.MeshPolicy ?? SdfMeshCachePolicy.Demand),
                },
                SkyLayers = sp.GetRequiredService<WorldRenderSettings>().SkyLayers,
                Settings = sp.GetRequiredService<WorldRenderSettings>(),
            };

            probe?.MeshInputs.Retarget(target: binder.MeshLibrary.Inputs);
            probe?.MeshSkin.Retarget(target: binder.MeshLibrary.Skins);
            probe?.MeshShares.Retarget(target: binder.MeshLibrary.Shares);
            probe?.MeshCache.Retarget(target: binder.MeshLibrary.Cache);
            return binder;
        });
        // The slice of the binder the frame presenter drives each frame.
        services.AddSingleton<IWorldScreenPresenter>(implementationFactory: static sp => sp.GetRequiredService<WorldScreenBinder>());
        services.AddSingleton<IWorldViewHost>(implementationFactory: static sp => sp.GetRequiredService<WorldScreenBinder>());

        // The participant/census and authoritative-diagnostic surface — world.players/.devices/.population plus
        // world.navigation/.budget. Split out of WorldCommandModule (which stays presentation-only) because these
        // read roster/population/document state headless too; budget's optional render probe only enriches it.
        services.AddSingleton<ICommandModule, WorldPopulationCommandModule>();
        // The world-mutation verb surface — world.kit.default, world.population.defaults, world.placement.get,
        // world.grant.set/.remove, world.reset/.load/.reload/.undo/.save/.status/.references. A separate
        // module from WorldCommandModule to keep that class under its probe ceilings.
        services.AddSingleton<ICommandModule, WorldMutationCommandModule>();
        // The general document-row verb pair — world.row.set/.remove — that replaced the one-verb-per-section RMW
        // sugar the console had accumulated (a dotted document member path selects the section), plus world.kits
        // (the kit section's own census, which had none). CORE, like the mutation module above: no presentation
        // dependency, and a headless script wants the same general row door a windowed one has. The pending-verb
        // table beside it is how a buffered submission's tick-boundary refusal reaches back to the submitting verb:
        // the module registers each minted correlation id, and WorldPostBuildWiring's EchoTap subscriber prints the
        // per-verb refusal line.
        services.AddSingleton<WorldDeferredVerbEchoes>();
        // ONE read-modify-whole-row window guard, shared by the row door and the sculpt door: a sculpt's whole-row
        // resubmission of a row a literal/list/step edit already buffered this tick window is refused by name, not
        // silently reverted.
        services.AddSingleton<WorldRowStepWindowGuard>();
        // Each seat's editor state: its grid and snapping over the document's editor section, which the presenter
        // draws and the editor verbs move. A seat's editor state leaves with its occupant, and a seat whose principal
        // may not mutate placements in the world it is presented in builds read-only; a world this host does not run
        // answers for its own edits by name when they reach it.
        services.AddSingleton(implementationFactory: static sp => {
            var roster = sp.GetRequiredService<PlayerRoster>();
            var feed = sp.GetRequiredService<WorldPresentationFeed>();
            var seats = new WorldEditorSeats {
                EditProbe = slot => feed.Tick.SeatMayEditPlacements(seat: slot),
            };

            roster.SlotVacated += seats.Reset;

            return seats;
        });
        services.AddSingleton<ICommandModule, WorldRowCommandModule>();
        services.AddSingleton<ICommandModule, WorldSculptCommandModule>();
        services.AddSingleton<ICommandModule, WorldShapeLawCommandModule>();
        // The construction tool's build.* verbs edit placements through the same section upsert and window guard
        // world.row.set uses.
        services.AddSingleton<ICommandModule, WorldEditorCommandModule>();
        services.AddSingleton(implementationFactory: static sp => new WorldGpuTiming(
            probe: sp.GetService<WorldRenderProbe>(),
            deviceProfile: sp.GetService<WorldDeviceProfileState>(),
            settings: sp.GetService<WorldRenderSettings>(),
            measurement: () => sp.GetService<Puck.Abstractions.Counting.IMeasurementState>(),
            pacing: sp.GetService<PresentPacingControl>()
        ));
        services.AddSingleton<WorldMeasurementState>();
        services.AddSingleton<Puck.Abstractions.Counting.IMeasurementState>(implementationFactory: static sp => sp.GetRequiredService<WorldMeasurementState>());
        services.AddSingleton<ICommandModule, WorldInspectionCommandModule>();
        // The contact/solidity verb surface — world.collision.probe/.status and the world.contacts read. Authoring
        // the field or a kit's collider goes through world.row.set collision/world.row.set kits.
        services.AddSingleton<ICommandModule, WorldCollisionCommandModule>();
        // The LOOK verb surface — world.population.spawn (the spawn-policy RMW) and the world.looks census.
        // Authoring a look row goes through world.row.set looks; assignment through world.assign looks.
        services.AddSingleton<ICommandModule, WorldLookCommandModule>();
        // The DYNAMICS section's census read-back — world.dynamics. Rows are authored through
        // world.row.set dynamics/world.row.remove dynamics.
        services.AddSingleton<ICommandModule, WorldDynamicsCommandModule>();
        // The CURVES section's census read-back — world.curves. Rows are authored through
        // world.row.set curves/world.row.remove curves.
        services.AddSingleton<ICommandModule, WorldCurveCommandModule>();
        services.AddSingleton<ICommandModule, WorldMachineCommandModule>();
        // The render.lighting read-back — world.lighting. The fields themselves are authored through
        // world.row.set render.
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldLightingCommandModule(authority: sp.GetRequiredService<IWorldConsoleAuthority>(), shadowReport: version => sp.GetService<WorldFramePresenter>()?.DescribeShadowSlots(authority: version)));
        // world.timeline reads the clocks off the authority and the keyed resolutions off the client's state mirror.
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldTimelineCommandModule(
            authority: sp.GetRequiredService<IWorldConsoleAuthority>(),
            presentation: server => (ReferenceEquals(objA: server, objB: sp.GetRequiredService<WorldServer>()) ? sp.GetRequiredService<WorldClient>().StateMirror : null)
        ));
        // The inhabitation + creation-facet READ-BACK surface — world.inhabitants, world.faces,
        // world.attachments, world.portals. The facets themselves are authored through
        // world.row.set placements <json>.
        services.AddSingleton<ICommandModule, WorldPlacementCommandModule>();
        // The capability-grant verb surface — world.grant/world.revoke/world.grants/world.why.
        services.AddSingleton<ICommandModule, WorldGrantCommandModule>();
        // The group+membership binding substrate verb surface — world.group.form/.join/.leave/.kick,
        // world.ownership.offer/.accept/.reclaim, world.groups. Kind rows are authored through
        // world.row.set groups.kinds/world.row.remove groups.kinds.
        services.AddSingleton<ICommandModule, WorldGroupCommandModule>();
        // The addon cost-surface read-back — world.addons. Mounting/unmounting/reloading/enabling/disabling
        // an addon rides world.row.set addons/.remove instead (WorldRowCommandModule), never a verb here.
        services.AddSingleton<ICommandModule, WorldAddonCommandModule>();
        // The contribution-slot read-back verb — world.contributions. Slots themselves are authored and filled
        // through world.row.set placements.
        services.AddSingleton<ICommandModule, WorldContributionCommandModule>();
        services.AddSingleton<ICommandModule, WorldTabletopCommandModule>();
        // The refusal-catalog read-back verb — world.refusals. No constructor dependency: compiled-in data.
        services.AddSingleton<ICommandModule, WorldRefusalsCommandModule>();
        // The storage verb surface — storage.status/push/pull/credential over the owned-world catalog.
        services.AddSingleton<ICommandModule, WorldStorageCommandModule>();
        // The self-update document section's read-back verb — world.update. Live update.status/.check/.apply verbs
        // (when AddSelfUpdate is registered) are Puck.Launcher's own ICommandModule, not this one.
        services.AddSingleton<ICommandModule, WorldUpdateCommandModule>();
        // The QUIC socket's read-back verb — world.peers (the connection table WorldPeerHost owns).
        services.AddSingleton<ICommandModule, WorldNetworkCommandModule>();
        // world.counters — every IWorkCounterSource registered here, plus the render nodes' GPU work when a
        // presentation composed an IGpuWorkRegistry (a headless boot has none, so its readout has no gpu section).
        services.AddWorldCounters();
        // The diegetic screens' verb surface — screen.select/.link/.unlink submit a WorldScreenOp
        // through the ordered domain, screen.insert a provider operation, to the CORE Server.WorldMachineHost (machines boot and step in
        // every shape, so scripting a cabinet — and reading screen.state/.peek back — must work headless too);
        // screen.source (camera|capture|desktop|qr|view — the five former per-kind verbs folded into one) and
        // screen.links stay
        // genuinely presentation calls straight into WorldScreenBinder (harmless headless: they attempt a real
        // device open/no-op exactly as they always have, never gated on a boot shape). world.screens and
        // world.view-refresh read only the binder, so they live here too and every boot shape answers them.
        services.AddSingleton<ICommandModule, ScreenCommandModule>();
        // world.identify — the world's own identity (documentId + the live definition's content-address pin) drawn onto
        // a declared screen through the SAME live-QR path screen.source <index> qr drives. A composition of two
        // existing capabilities, registered beside the screen surface it borrows because it needs the same binder.
        services.AddSingleton<ICommandModule, WorldIdentifyCommandModule>();

        // The true-deterministic-replay tape — captures the running session's per-tick server-input stream +
        // starting state off the loopback, and rehydrates a fresh world to verify a recorded-vs-replayed hash match
        // offline. WorldServerStepShell closes each captured tick inside Step (shared by both boot shapes); the
        // replay.* verb surface arms and verifies it.
        // ONE shadow addon-host factory for both the tape's post-persist verify and replay.inspect --poses, so the
        // two re-drives can never mount different guest sets under the same tape.
        services.AddSingleton<Func<WorldDefinition, WorldServer, IWorldAddonHost>>(implementationInstance: static (definition, server) => WorldAddonRuntime.Create(
            definition: definition,
            server: server
        ));
        services.AddSingleton(implementationFactory: static sp => new WorldReplayTape(
            liveServer: sp.GetRequiredService<WorldServer>(),
            profiles: sp.GetRequiredService<WorldOwnedWorlds>(),
            transport: sp.GetRequiredService<LoopbackTransport>(),
            engines: sp.GetServices<IMachineEngine>(),
            machineHostFactory: sp.GetRequiredService<Func<IReadOnlyList<WorldScreen>, IEnumerable<IMachineEngine>, WorldOutputHub?, IWorldMachineHost>>(),
            addonHostFactory: sp.GetRequiredService<Func<WorldDefinition, WorldServer, IWorldAddonHost>>(),
            stateRoot: sp.GetRequiredService<WorldStateRoot>()
        ));
        // The tape's read-back (replay.inspect) — walks a saved tape and, with --poses, re-drives it through the
        // same shadow drive the tape's verify uses.
        services.AddSingleton(implementationFactory: static sp => new WorldReplayInspector(
            profiles: sp.GetRequiredService<WorldOwnedWorlds>(),
            engines: sp.GetServices<IMachineEngine>(),
            machineHostFactory: sp.GetRequiredService<Func<IReadOnlyList<WorldScreen>, IEnumerable<IMachineEngine>, WorldOutputHub?, IWorldMachineHost>>(),
            addonHostFactory: sp.GetRequiredService<Func<WorldDefinition, WorldServer, IWorldAddonHost>>(),
            documents: sp.GetRequiredService<IWorldDocumentSource>()
        ));
        // The one source every live document swap and replay re-read goes through: a .puck origin lowers here.
        services.AddSingleton<IWorldDocumentSource>(implementationInstance: WorldCompileSession.Shared);
        services.AddSingleton<ICommandModule, WorldReplayCommandModule>();
        // The in-session history (world.history): keyframes plus the tape capture's per-tick input, for deterministic
        // seek, branch, diff, and replay-edit over the boot world, which opens each other row's beside it
        // (WorldHistory.TryOpen). Off until world.history on.
        services.AddSingleton(implementationFactory: static sp => new WorldHistory(
            engines: sp.GetServices<IMachineEngine>(),
            machineHostFactory: sp.GetRequiredService<Func<IReadOnlyList<WorldScreen>, IEnumerable<IMachineEngine>, WorldOutputHub?, IWorldMachineHost>>(),
            server: sp.GetRequiredService<WorldServer>(),
            stateRoot: sp.GetRequiredService<WorldStateRoot>(),
            tape: sp.GetRequiredService<WorldReplayTape>()
        ));
        services.AddSingleton<ICommandModule, WorldHistoryCommandModule>();

        // The console's sequencing primitive: the tick barrier world.wait arms (published by the shared server-step
        // shell each fixed step) and the verb that arms it. CORE — world.wait is a server-safe verb by name (DELIVER
        // item 3), and a headless script needs the SAME read-after-write fence a windowed one does.
        services.AddSingleton<WorldConsoleWaitGate>();
        services.AddSingleton<IWorldWaitGateResolver, WorldSingleWaitGateResolver>();
        services.AddSingleton<ICommandModule, WorldWaitCommandModule>();

        // The captures section's tick-scheduled arm, wired beside the wait gate at the SAME publishTick call site
        // (WorldHostStep compose the two delegates together). CORE — a headless boot still
        // visits each scheduled tick; it has no renderer to arm or PNG to manifest, narrated by name rather
        // than a crash.
        services.AddSingleton(implementationFactory: static sp => {
            var server = sp.GetRequiredService<WorldServer>();
            var renderProbe = sp.GetService<WorldRenderProbe>();

            return new WorldCaptureScheduler(
                backend: (sp.GetRequiredService<WorldHostSettings>().HostsOnDirectX
                    ? "directx"
                    : "vulkan"
                ),
                captureTarget: ((renderProbe is null)
                    ? null
                    : renderProbe.CaptureTarget
                ),
                directory: ((server.Definition.Captures is { } captures)
                    ? sp.GetRequiredService<WorldCaptureRoot>().Resolve(
                        captures: captures,
                        documentDirectory: server.Definition.DocumentDirectory,
                        stateRoot: sp.GetRequiredService<WorldStateRoot>()
                    )
                    : string.Empty
                ),
                readiness: sp.GetService<IWorldEngineReadiness>(),
                server: server,
                sources: (((renderProbe is not null) && (sp.GetService<WorldScreenBinder>() is { } binder))
                    ? new WorldCaptureSources(
                        binder: binder,
                        probe: renderProbe
                    )
                    : null
                ),
                // The opening frame has no history. Let the installed grid gather a whole cycle after it.
                stillSamples: ((sp.GetService<PresentPacingControl>() is { } pacing)
                    ? (Func<int>)(() => (pacing.TickLocked
                        ? (((int)(renderProbe?.Views?.TemporalStatus(instance: WorldViewGraphs.WorldInstance)?.Period ?? SdfWorldPackage.NativeTemporalPeriod)) + 1)
                        : 0))
                    : null),
                measurement: sp.GetService<Puck.Abstractions.Counting.IMeasurementState>(),
                worldFile: Path.GetFileName(path: sp.GetRequiredService<WorldDefinitionSource>().SourcePath)
            );
        });
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationFactory: static sp => sp.GetRequiredService<WorldCaptureScheduler>().Work);
        services.AddSingleton<ICommandModule, WorldCaptureCommandModule>();
        // The schedule section's tick-scheduled command submission and its state export, wired at the SAME
        // publishTick call site as the wait gate and the capture scheduler. CORE, but inert unless --schedule-dir
        // armed the boot (the registered WorldScheduleRoot.IsArmed): the runner is always composed and submits nothing otherwise.
        // The runner arms seat-bound lines through world.at's script and reads their own settled answers.
        services.AddSingleton(implementationFactory: static sp => new WorldTestRun(
            definitionSource: sp.GetRequiredService<WorldDefinitionSource>(),
            instances: sp.GetRequiredService<WorldInstanceHost>(),
            router: sp.GetRequiredService<Func<InputRouter>>(),
            scheduleRoot: sp.GetRequiredService<WorldScheduleRoot>(),
            server: sp.GetRequiredService<WorldServer>(),
            tickScript: sp.GetRequiredService<WorldTickScript>()
        ));

        services.AddSingleton<ICommandModule, WorldVerdictCommandModule>();
        // Console lines pinned to exact boot ticks (world.at), published at the same call site as the schedule rows.
        services.AddSingleton(implementationFactory: static sp => {
            var server = sp.GetRequiredService<WorldServer>();
            var instances = sp.GetRequiredService<WorldInstanceHost>();

            return new WorldTickScript(
                completedTick: () => instances.HostScriptTick(bootServer: server),
                registry: sp.GetRequiredService<Func<CommandRegistry>>(),
                source: () => sp.GetRequiredService<TextCommandSource>()
            );
        });
        services.AddSingleton<ICommandModule, WorldTickScriptCommandModule>();
        services.AddSingleton(implementationFactory: static sp => {
            var catalog = sp.GetRequiredService<WorldMachineCatalog>();
            // Resolved at the first poll, after the host is composed: the watch is wanted by presentation services the
            // instance host's own seats reach.
            WorldInstanceHost? instances = null;

            return new WorldSourceWatch(
                sourcePaths: () => (instances ??= sp.GetRequiredService<WorldInstanceHost>()).SourcePaths,
                catalogFingerprint: MachineCatalogFingerprint(machineCatalog: catalog),
                catalog: catalog,
                jobs: sp.GetService<Puck.Hosting.Jobs.JobPool>(),
                notified: true);
        });
        // The edit loops' clock: the reload verbs begin loops on it, and a composed renderer attaches and advances it.
        services.AddSingleton<WorldIterationClock>();
        services.AddSingleton<ICommandModule, WorldIterationCommandModule>();
        services.AddSingleton<WorldReload>();
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldWatchCommandModule(
            watch: sp.GetRequiredService<WorldSourceWatch>(),
            source: () => sp.GetRequiredService<TextCommandSource>(),
            router: sp.GetRequiredService<Func<InputRouter>>()));
        services.AddSingleton<WorldFrameComparison>();
        services.AddSingleton<WorldCompareCapture>();
        services.AddSingleton<ICommandModule, WorldCompareCommandModule>();
        // Launcher owns the one TextCommandSource and its stdout/stderr + operator-tape result fan-out. World
        // contributes only this wait gate; AddLauncherTerminalShared composes every contributed gate into that
        // source, so adding world.wait cannot sever the launcher's administrative mirror or deferred observers.

        // The world-scope HUD's live binding resolver (world.tick/world.fps/seat.<n>.position.*/population.active)
        // and its console read-back — world.hud + world.hud.template. The panels and defaults themselves are
        // authored through world.row.set/world.row.remove over hud.panels/hud.defaults, and an element rides its
        // panel's row rather than having a door of its own. CORE: every dependency (WorldClient, FrameRateMonitor, WorldPopulation) is
        // core data, and the HUD document itself is server state — only the STRUCTURE store that feeds the
        // on-screen overlay (HudStore/WorldHudFeed) is presentation-only.
        // The values the authority publishes for the frame, and the collect that copies them once a host step inside the
        // boundary window (the seat post-step runs it): every frame-side reader of the authority reads these.
        services.AddSingleton<WorldPresentationFeed>();
        services.AddSingleton(implementationFactory: static sp => {
            var draws = (sp.GetService<WorldRenderProbe>() is not null);
            WorldDiagnosticOverlay? overlay = null;

            return new WorldPresentationCollect(
                diagnostics: sp.GetRequiredService<WorldDiagnostics>(),
                // Read only while a diagnostic view is on over a drawn frame, when the render root already holds the overlay.
                drawnReport: () => (draws ? (overlay ??= sp.GetRequiredService<WorldDiagnosticOverlay>()).RetainedReport : null),
                feed: sp.GetRequiredService<WorldPresentationFeed>(),
                history: sp.GetRequiredService<WorldHistory>(),
                instances: sp.GetRequiredService<WorldInstanceHost>(),
                roster: sp.GetRequiredService<PlayerRoster>(),
                routes: sp.GetRequiredService<WorldSeatAuthorityRouter>(),
                server: sp.GetRequiredService<WorldServer>()
            );
        });
        services.AddSingleton(implementationFactory: static sp => {
            var readings = new PresentationReadings();

            sp.GetService<HostFrameTimeline>()?.RegisterReadings(readings: readings);
            // Each local seat body's innermost place in the boot world (body.place's `at`), for a HUD template to bind,
            // as the last collect copied it.
            var feed = sp.GetRequiredService<WorldPresentationFeed>();

            for (var seat = 0; (seat < WorldBodiesLimits.LocalSeatCount); seat++) {
                var slot = seat;

                readings.Register(name: $"seat.{(seat + 1)}.place", read: () => new(PresentationReadingState.Present, Text: (feed.Tick.SeatPlace(seat: slot) ?? "none")));
            }
            return readings;
        });
        services.AddSingleton<IHudBindingResolver>(implementationFactory: static sp => new WorldHudBindingResolver(
            client: sp.GetRequiredService<WorldClient>(),
            frameRate: sp.GetRequiredService<FrameRateMonitor>(),
            feed: sp.GetRequiredService<WorldPresentationFeed>(),
            continuum: sp.GetRequiredService<WorldContinuum>(),
            readings: sp.GetRequiredService<PresentationReadings>(),
            seatBindings: sp.GetRequiredService<WorldSeatBindings>()
        ));
        // The toast store is core so a headless World keeps the latest toast `world.hud toast` reads back.
        services.AddSingleton<OverlayToastStore>();
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldHudCommandModule(
            server: sp.GetRequiredService<WorldServer>(),
            bindings: sp.GetRequiredService<IHudBindingResolver>(),
            roster: sp.GetRequiredService<PlayerRoster>(),
            facts: sp.GetRequiredService<WorldOverlayFacts>(),
            toasts: sp.GetRequiredService<OverlayToastStore>()
        ));

        // The genre-neutral state section's FINE-GRAIN verb surface — world.state.cell.set (one cell, dispatching
        // on the row's own declared kind, text included) and .remove, world.generate (redraws a draw site), and
        // world.state (read-back at all three grains). A whole ROW is authored through
        // world.row.set/world.row.remove state <row-json>. ONE module for one substrate: a slot IS a row with one
        // cell, so there is no second family over the same rows. CORE, like the HUD module above: the document
        // itself is server state, and no presentation dependency is needed to read or write it. The pin ledger keeps the
        // operator's state and row lines world.pins carries across a restart.
        services.AddSingleton<WorldPinLedger>();
        services.AddSingleton<ICommandModule, WorldStateCommandModule>();

        // The `rules` section's READ-BACK — world.rules reads the live compiled set; the rows themselves are
        // authored through world.row.set/world.row.remove rules <json>. CORE for the same reason the state
        // module is: rules are document state.
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldRulesCommandModule(link: sp.GetRequiredService<IServerLink>()));

        // The generalized property-interaction READ-BACK — world.properties/world.interactions; both sections are
        // authored through world.row.set/world.row.remove over properties.names (a bare name token, the one
        // grammar exception) and interactions.interactions. CORE for the same reason the rules
        // module is: both sections are document state that compile to the SAME rule substrate.
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldInteractionCommandModule(link: sp.GetRequiredService<IServerLink>()));

        // The transport-neutral local session resolver — WorldInstanceHost's portal crossings
        // (ResolveAndEnqueueCoalescedTransfers), its session screens' observation door and WorldPlacementCommandModule's
        // world.destinations read-back all consume it, so it is
        // registered ahead of (and independent from) WorldInstanceHost itself.
        services.AddSingleton<WorldSessionResolver>();

        // The moved host engine's one seam into the desktop's client/roster/seat-router/input-router — see
        // IWorldEmbodiedSeats.
        services.AddSingleton<IWorldEmbodiedSeats>(implementationFactory: static sp => new WorldClientSeats(
            bindings: sp.GetRequiredService<WorldSeatBindings>(),
            client: sp.GetRequiredService<WorldClient>(),
            roster: sp.GetRequiredService<PlayerRoster>(),
            seatRouter: sp.GetRequiredService<WorldSeatAuthorityRouter>(),
            router: sp.GetRequiredService<Func<InputRouter>>()
        ));

        // The process's running world instances (docs/architecture/worlds.md's "Multi-world ticking in one process" row):
        // the boot world plus every instance started at runtime through the console, stepped by both boot shapes'
        // IFixedStepSimulation.Step. CORE (not presentation-only): an instance beside the boot world is render-less
        // by construction, so it works identically headless or windowed. The engine is boot-free at construction —
        // this factory admits the desktop's one boot row (AdmitBoot) immediately after building the host, so every
        // other resolver sees a fully admitted registry.
        services.AddSingleton(implementationFactory: sp => {
            var host = new WorldInstanceHost(
                seats: sp.GetRequiredService<IWorldEmbodiedSeats>(),
                resolver: sp.GetRequiredService<WorldSessionResolver>(),
                machineId: sp.GetRequiredService<WorldOwnedWorlds>().MachineId,
                stateRoot: sp.GetRequiredService<WorldStateRoot>(),
                applicationStopping: sp.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping,
                machineHostFactory: sp.GetRequiredService<Func<IReadOnlyList<WorldScreen>, IEnumerable<IMachineEngine>, WorldOutputHub?, IWorldMachineHost>>(),
                admitsSpawn: true,
                addonHostFactory: sp.GetRequiredService<Func<WorldDefinition, WorldServer, IWorldAddonHost>>(),
                catalogFingerprint: MachineCatalogFingerprint(machineCatalog: sp.GetRequiredService<WorldMachineCatalog>()),
                machineCatalog: sp.GetRequiredService<WorldMachineCatalog>(),
                pacing: sp.GetRequiredService<HostPacing>(),
                presents: (sp.GetService<WorldHostSettings>() is not { Headless: true }),
                jobs: sp.GetRequiredService<Puck.Hosting.Jobs.JobPool>(),
                scenario: scenario,
                // A live World's pump produces frames, so a destination its screens, sky layers, adjacencies and followed
                // rows start is admitted off it; a scenario, which must reproduce, waits for each admission.
                waitsForAdmissions: scenario,
                linkBoundary: sp.GetRequiredService<WorldLinkBoundary>(),
                // Bound to stderr from construction: AdmitBoot below settles the boot row's screen sessions, which start
                // the worlds its paintings and screens show, and a refused start narrates its reason there.
                narrationSink: sp.GetRequiredService<IWorldNarrationSink>()
            ) {
                ConsoleRows = sp.GetRequiredService<WorldDeferredVerbEchoes>().ForRow,
            };
            var bootOrigin = sp.GetRequiredService<WorldDefinitionSource>();
            var bootServer = sp.GetRequiredService<WorldServer>();
            var bootRow = new WorldInstance(
                name: WorldInstanceHost.BootInstanceName,
                origin: () => bootOrigin.SourcePath,
                server: bootServer,
                ownedMachines: null,
                link: sp.GetRequiredService<LoopbackTransport>(),
                federation: new WorldFederationIdentity(
                    Authenticator: sp.GetRequiredService<IAuthenticator>(),
                    Subject: bootServer.AuthorityIdentity,
                    Network: sp.GetRequiredService<WorldPeerNetwork>()
                ),
                documentOrigin: new WorldFileOrigin(
                    resolvedPath: bootOrigin.SourcePath,
                    catalogFingerprint: MachineCatalogFingerprint(machineCatalog: sp.GetRequiredService<WorldMachineCatalog>()),
                    catalog: sp.GetRequiredService<WorldMachineCatalog>()
                )
            ) {
                ConsoleLink = sp.GetRequiredService<WorldConsoleServerLink>(),
                // The boot row's door is the process's one peer endpoint, which WorldPeerListenerService binds to the
                // endpoint --listen allowed: world.peers and a transfer's source endpoint read the live listener through
                // it.
                Door = sp.GetRequiredService<WorldPeerHost>(),
                ListenEndpoint = sp.GetRequiredService<WorldHostSettings>().Listen,
                ListenWithheld = sp.GetRequiredService<WorldHostSettings>().ListenWithheld,
                Tape = sp.GetRequiredService<WorldReplayTape>(),
                History = sp.GetRequiredService<WorldHistory>(),
            };

            if (sp.GetService<WorldBootInputs>() is { ConnectEndpoint: { } remoteEndpoint } bootInputs) {
                host.JoinRemote(
                    authority: remoteEndpoint,
                    authorityNamespace: bootInputs.ConnectAuthority,
                    documentPath: bootOrigin.SourcePath,
                    listens: (bootInputs.HostSettings.Listen is not null)
                );
            }
            host.AdmitBoot(row: bootRow);

            return host;
        });
        services.AddSingleton<ICommandModule, WorldInstanceCommandModule>();

        // The desktop's IWorldConsoleAuthority — every moved console module resolves its target row through this
        // seam instead of an injected WorldServer singleton (see WorldBootConsoleAuthority's own remarks).
        services.AddSingleton<ICommandAuthority>(implementationFactory: sp => sp.GetRequiredService<IWorldConsoleAuthority>());
        services.AddSingleton<IWorldConsoleAuthority>(implementationFactory: static sp => new WorldBootConsoleAuthority(instances: sp.GetRequiredService<WorldInstanceHost>()));

        // The adjacency runtime source — CORE (not presentation-only): body contact consumes it regardless of boot
        // shape; the render half additionally consumes it only in the windowed shape.
        // Registered as its own concrete singleton so container disposal releases its held observation leases, and
        // resolved through IWorldAdjacencySource by both consumers so they share the same instance and handle cache.
        services.AddSingleton<WorldAdjacencyFields>(implementationFactory: static sp =>
            new WorldAdjacencyFields(
            instances: sp.GetRequiredService<WorldInstanceHost>(),
            sourceInstanceName: WorldInstanceHost.BootInstanceName
        ));
        services.AddSingleton<IWorldAdjacencySource>(implementationFactory: static sp => sp.GetRequiredService<WorldAdjacencyFields>());
        services.AddSingleton<WorldContinuum>();

        // Per-instance scheduling's own read-back + live pause/resume lever
        // — world.rate. Depends on WorldReplayTape (registered above) to tape a boot-instance pause/resume as an
        // ordered rate-lever event. CORE for the same reason WorldInstanceCommandModule is: an instance beside the
        // boot world is render-less by construction, so it works identically headless or windowed.
        services.AddSingleton<ICommandModule, WorldRateCommandModule>();

        // The binding bar's per-seat authored policy resolver. Core so its read-back remains available headless;
        // presentation only consumes the resolved layout and visibility when it builds a bar frame.
        // The overlay-visibility fact evaluator: every overlay element's authored `visible` predicate reads it. Core
        // (the binding bar's read-back is core); the presentation-only fact owners resolve to null headless.
        services.AddSingleton(implementationFactory: static sp => new WorldOverlayFacts(
            client: sp.GetRequiredService<WorldClient>(),
            roster: sp.GetRequiredService<PlayerRoster>(),
            seatBindings: sp.GetRequiredService<WorldSeatBindings>(),
            perception: sp.GetRequiredService<WorldPerceptionAnchor>(),
            stamps: sp.GetRequiredService<WorldCreationInstances>(),
            speech: sp.GetRequiredService<WorldSpeechClock>(),
            router: () => sp.GetRequiredService<InputRouter>(),
            wheel: () => sp.GetService<WorldWheelFeed>(),
            pointer: sp.GetService<WorldPointer>(),
            consoles: sp.GetService<IConsoleSessions>(),
            readings: sp.GetRequiredService<PresentationReadings>(),
            captures: sp.GetService<WorldRenderProbe>()
        ));
        services.AddSingleton<IOverlayPredicateEvaluator>(implementationFactory: static sp => sp.GetRequiredService<WorldOverlayFacts>());
        services.AddSingleton<WorldBindingBarControl>();

        // The overlay-UI verb surface — world.screenshot. CORE-registered with an optional renderer so headless and
        // windowed compositions retain one vocabulary; the handler refuses by name when no presentation exists.
        // The seat console is terminal-owned and registered beside quit, outside this world module.
        services.AddSingleton<ICommandModule, WorldUiCommandModule>();
        // world.flag writes beside the booted document and arms its capture through the same optional renderer.
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldFlagCommandModule(
            captureScheduler: sp.GetRequiredService<WorldCaptureScheduler>(),
            client: sp.GetRequiredService<WorldClient>(),
            link: sp.GetRequiredService<IServerLink>(),
            packageDirectory: () => WorldDocumentPaths.DirectoryOf(documentPath: sp.GetRequiredService<WorldDefinitionSource>().SourcePath),
            renderProbe: sp.GetService<WorldRenderProbe>(),
            viewports: sp.GetService<WorldSeatViewports>()
        ));
        services.AddSingleton<WorldControlCommandModule>(implementationFactory: static sp => new WorldControlCommandModule(
            () => sp.GetRequiredService<TextCommandSource>(),
            sp.GetRequiredService<WorldCaptureScheduler>(),
            sp.GetService<WorldRenderProbe>(),
            () => Path.GetFullPath(path: sp.GetRequiredService<WorldDefinitionSource>().SourcePath),
            measurement: sp.GetService<Puck.Abstractions.Counting.IMeasurementState>(),
            notices: () => sp.GetRequiredService<WorldHostNotices>().Lines
        ));
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => sp.GetRequiredService<WorldControlCommandModule>());

        // Logical wheel input, ring selection and commits are core data. Pixel-space pointer selection
        // and overlay publication are optional adapters, so the same bindings work in a headless host.
        services.AddSingleton<WheelStore>();
        services.AddSingleton(implementationFactory: static sp => new WorldWheelFeed(
            clock: sp.GetRequiredService<IInputClock>(),
            icons: sp.GetService<WorldIconTable>(),
            pointer: sp.GetService<WorldPointer>(),
            bindings: sp.GetRequiredService<WorldSeatBindings>(),
            cursor: sp.GetService<WorldCursorFeed>(),
            viewports: sp.GetService<WorldSeatViewports>(),
            store: sp.GetRequiredService<WheelStore>(),
            router: () => sp.GetRequiredService<InputRouter>()
        ));
        services.AddSingleton<ICommandModule, WorldWheelCommandModule>();
        // The pad's desktop verbs (source.passthrough.pointer/.scroll/.button.*/.arrow.*), CORE-registered for the same
        // vocabulary-parity reason: the debug world's desktop page commits them. The passthrough door is
        // presentation-only and OPTIONAL here; every verb refuses by name without it.
        services.AddSingleton<ICommandModule, WorldPassthroughPadCommandModule>();

        // The window-composition verb surface — view.override camera|layout (the live overrides) and the
        // world.view.state/.pointer reads. The authored rows live under world.row.set/world.row.remove over
        // views.seatRig/views.layouts. CORE-registered for the same command-vocabulary-parity reason as the two
        // modules above: shipped worlds commit view.override on their wheel rings, so a headless boot must carry the
        // same verb name or the document refuses once its vocabulary composes. Composition submission and the
        // composer are both core, so view.override and world.view.state genuinely work headless; WorldCursorFeed is
        // OPTIONAL (default null) and world.view.pointer refuses by name at use when it is absent.
        services.AddSingleton<WorldSeatMotionTrace>();
        services.AddSingleton<WorldPresentationProbe>();
        services.AddSingleton<ICommandModule, WorldViewCommandModule>();
        // world.pins: the session's operator pins (levers, composition overrides, the ledger's lines, the seats' poses)
        // as one script a restart replays. Every home it reads is core, so it works headless.
        services.AddSingleton<ICommandModule, WorldPinsCommandModule>();
        // world.view.touch: the console's touchscreen, core-registered so every shape knows the verb; the contact store
        // is presentation-only, so a boot with no GPU presentation refuses it by name.
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldTouchCommandModule(
            contacts: sp.GetService<WorldContacts>(),
            router: sp.GetRequiredService<Func<InputRouter>>()
        ));
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldPatrolCommandModule(
            script: sp.GetRequiredService<WorldTickScript>(),
            authoredSamples: () => sp.GetRequiredService<Puck.World.Server.WorldServer>().Definition.Views.PatrolSamples,
            timeline: sp.GetService<Puck.Launcher.HostFrameTimeline>(),
            view: WorldPatrolCommandModule.ViewOf(graphs: sp.GetService<WorldViewGraphHost>(), viewports: sp.GetService<WorldSeatViewports>())
        ));
        // world.device-profile: the device profile selected for the process (core, so a headless boot reads and caps by
        // name); the render probe and the quality presets exist only where a renderer is composed.
        services.AddSingleton<WorldDeviceProfileState>(implementationFactory: static sp => new WorldDeviceProfileState(pacing: sp.GetService<PresentPacingControl>()));
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldDeviceProfileCommandModule(
            presets: sp.GetService<IWorldQualityPresets>(),
            renderProbe: sp.GetService<WorldRenderProbe>(),
            server: sp.GetRequiredService<Puck.World.Server.WorldServer>(),
            state: sp.GetRequiredService<WorldDeviceProfileState>()
        ));
        // world.window: the host window's live placement. Core, so every shape knows the verb; only the window pump
        // attaches a window to the door, so a headless or offscreen boot refuses it by name.
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldWindowCommandModule(
            deviceProfile: sp.GetRequiredService<WorldDeviceProfileState>(),
            server: sp.GetRequiredService<Puck.World.Server.WorldServer>(),
            window: sp.GetService<HostWindowPlacement>()
        ));
        // What each seat's client was delivered, which a seat driver reads. Its paths come from the navigation the
        // delivered document describes, compiled in this process from that document alone whichever process runs its
        // authority.
        // A remote seat's own body is predicted with the authority's own body step, which this process can reach.
        services.AddSingleton(implementationFactory: static sp => new WorldSeatPrediction(
            client: sp.GetRequiredService<Puck.World.Client.WorldClient>(),
            jobs: sp.GetService<Puck.Hosting.Jobs.JobPool>(),
            packageDocument: new WorldPackageDocuments(boot: sp.GetRequiredService<WorldDefinitionSource>(), jobs: sp.GetService<Puck.Hosting.Jobs.JobPool>()).Find
        ));
        services.AddSingleton<ICommandModule, WorldPredictionCommandModule>();
        services.AddSingleton(implementationFactory: static sp => new Puck.World.Client.WorldSeatSenses(
            client: sp.GetRequiredService<Puck.World.Client.WorldClient>(),
            navigation: NavigationCompiler(jobs: sp.GetService<Puck.Hosting.Jobs.JobPool>()),
            prediction: sp.GetRequiredService<WorldSeatPrediction>(),
            routes: sp.GetRequiredService<Puck.World.Client.WorldSeatAuthorityRouter>()
        ));
        // world.benchmark: plays a route's chapters through the seat's own ingress in real time and records every host
        // iteration. Core, so a headless boot plays a route and reports its arrivals; the timeline, the pacing control
        // and the state root are each optional.
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldBenchmarkCommandModule(
            pacing: sp.GetService<PresentPacingControl>(),
            router: sp.GetRequiredService<Func<InputRouter>>(),
            script: sp.GetRequiredService<WorldTickScript>(),
            source: sp.GetRequiredService<WorldDefinitionSource>(),
            stateRoot: sp.GetService<Puck.World.Server.WorldStateRoot>(),
            timeline: sp.GetService<Puck.Launcher.HostFrameTimeline>(),
            readings: sp.GetRequiredService<PresentationReadings>(),
            gpuTiming: sp.GetRequiredService<WorldGpuTiming>(),
            server: sp.GetRequiredService<Puck.World.Server.WorldServer>(),
            seatRouter: sp.GetRequiredService<Puck.World.Client.WorldSeatAuthorityRouter>(),
            senses: sp.GetRequiredService<Puck.World.Client.WorldSeatSenses>(),
            deviceProfile: sp.GetRequiredService<WorldDeviceProfileState>(),
            host: sp.GetRequiredService<WorldHostSettings>(),
            gpuWork: sp.GetService<IGpuWorkRegistry>(),
            measurement: sp.GetService<WorldMeasurementState>(),
            // Resolved when a route arms, as the router is: the capture holds the router.
            pointer: () => sp.GetService<WorldPointerRayCapture>()
        ) { ReadMix = () => sp.GetService<WorldAudioRenderService>()?.ReadMix() });
        services.AddSingleton<WorldDiagnostics>();
        services.AddSingleton<WorldDiagnosticOverlay>();
        services.AddSingleton<ICommandModule, WorldDebugViewCommandModule>();
        services.AddSingleton<ICommandModule, WorldReseedCommandModule>();

        // The on-screen annotations (view.annotate): presentation-only state, core like view.override because the
        // debug world binds the verb. A windowed boot draws it on the overlay and feeds it from the pointer.
        services.AddSingleton<WorldAnnotations>();
        services.AddSingleton<ICommandModule, WorldAnnotationCommandModule>();
        services.AddSingleton<ICommandModule, WorldMapCommandModule>();

        // The shader-pipeline verb surface (pipeline.*). CORE-registered for the same command-vocabulary-parity reason
        // as WorldViewCommandModule above; pipeline.load's row upsert is core so it genuinely works headless, and
        // WorldViewGraphHost is OPTIONAL (default null) so every other verb refuses by name at use when it is absent
        // (compiling/swapping a pipeline needs a live render graph).
        services.AddSingleton<ICommandModule, WorldPipelineCommandModule>();

        return services;
    }
    /// <summary>Registers one already-built host catalog and its typed engine/provider services.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="machineCatalog">The immutable catalog selected before world composition.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddWorldMachineCatalog(this IServiceCollection services, WorldMachineCatalog machineCatalog) {
        ArgumentNullException.ThrowIfNull(argument: services);
        ArgumentNullException.ThrowIfNull(argument: machineCatalog);
        services.AddSingleton(implementationInstance: machineCatalog);
        services.TryAddSingleton<IMachineContentAdmissionPolicy>(instance: MachineContentAdmissionPolicy.Open(assetAdmission: MachineAssetAdmission.Allow));
        foreach (var engine in machineCatalog.Engines.Values) {
            services.AddSingleton(implementationInstance: engine);
        }
        foreach (var provider in machineCatalog.ContentProviders.Values) {
            services.AddSingleton(implementationInstance: provider);
            if (provider is ICartridgeCompiler compiler) {
                services.AddSingleton(implementationInstance: compiler);
            }
        }
        return services;
    }
    /// <summary>Registers the whole service collection a boot composes from what it resolved: the extensions, machine
    /// catalog and world it validated, the host settings, device, launcher and storage options, the per-seat bindings,
    /// <see cref="AddWorldAuthoritativeCore"/>, and the boot shape the host settings select. Registers only; nothing
    /// here creates a device, opens a window, or starts a host. A windowed boot registers its recording document
    /// beside this, since that document is the one input only the windowed shape reads.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="inputs">What the boot resolved before composing.</param>
    /// <returns>The same service collection.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="inputs"/> is
    /// <see langword="null"/>.</exception>
    public static IServiceCollection AddWorldBoot(this IServiceCollection services, WorldBootInputs inputs) {
        ArgumentNullException.ThrowIfNull(argument: services);
        ArgumentNullException.ThrowIfNull(argument: inputs);

        var worldSource = inputs.Source;
        var hostSettings = inputs.HostSettings;

        services.AddSingleton(implementationInstance: inputs);
        services.AddPuckExtensions(extensions: inputs.Extensions);
        services.AddWorldMachineCatalog(machineCatalog: inputs.MachineCatalog);
        services.AddSingleton(implementationInstance: inputs.StateRoot);
        services.AddSingleton(implementationInstance: inputs.Caches);
        // The one worker-count setting, and the pool sized from it that every authority's partitioned tick phases fork
        // onto (the container disposes it, joining its threads).
        services.AddSingleton(implementationInstance: inputs.Workers);
        services.AddSingleton<Puck.Hosting.Jobs.JobPool>();
        // The process's command vocabulary is this container's registry for exactly the container's life: resolving
        // the installation installs it (WorldPostBuildWiring), and the container disposes it with the host, so the
        // static never keeps a disposed host's registry, and every service its modules hold, reachable.
        services.AddSingleton(implementationFactory: static sp => WorldAffordances.Install(registry: sp.GetRequiredService<CommandRegistry>()));
        services.AddSingleton(implementationInstance: new WorldCaptureRoot(path: inputs.CaptureDirectory));
        services.AddSingleton(implementationInstance: new WorldScheduleRoot(path: inputs.ScheduleDirectory));
        if (worldSource.DrawKeys is WorldPrivateDrawKeys drawKeys) {
            services.AddSingleton(implementationInstance: drawKeys);
        }
        services.AddSingleton(implementationInstance: worldSource);
        services.AddSingleton(implementationInstance: worldSource.Definition);
        if (worldSource.Admission is { } bootAdmission) {
            services.AddSingleton(implementationInstance: bootAdmission);
        }

        services.AddSingleton(implementationInstance: inputs.Authenticator);
        if (inputs.Issuer is { } issuer) {
            // Registered by factory so the container owns and disposes it with the peer door that answers with it.
            services.AddSingleton(implementationFactory: _ => issuer);
        }
        services.AddSingleton(implementationFactory: _ => new WorldPeerNetwork(
            deliverySchedule: inputs.PeerDelivery,
            identityFile: (inputs.FederationKeyFile ?? Path.Combine(
                path1: inputs.StateRoot.FullPath,
                path2: "Network",
                path3: "peer.pk8"
            ))
        ));
        // The resolved host settings — read by the composition modules below and the world.host verb.
        services.AddSingleton(implementationInstance: hostSettings);
        // Read by either backend's registration when it creates the device; a headless boot creates none.
        services.AddSingleton(implementationInstance: new GpuDeviceOptions {
            Breadcrumbs = ((inputs.Validation != GpuValidation.Off) || inputs.Software),
            NameObjects = ((inputs.Validation != GpuValidation.Off) || (inputs.CaptureTool is not null)),
            Software = inputs.Software,
            Validation = inputs.Validation,
            Withheld = inputs.WithheldGpu,
        });
        // The operator's gpu.capture, over the capture tool the boot loaded, if any; a GPU host drives it every frame.
        services.AddSingleton(implementationInstance: new GpuFrameCapture(
            narrate: static line => Console.Error.WriteLine(value: line),
            tool: inputs.CaptureTool
        ));
        // Registered before the launcher terminal block (reached through AddWorldBootShape) so the launcher's
        // TryAddSingleton<LauncherOptions> defers to this one in every boot shape: --exit-after-seconds applies to the
        // headless tick host exactly like the windowed one. A null target selects automatic display pacing from
        // verified VRR capabilities or active signal timing (windowed only).
        services.AddSingleton(implementationInstance: new LauncherOptions {
            ExitAfter = ((hostSettings.ExitAfterSeconds > 0)
                ? TimeSpan.FromSeconds(value: hostSettings.ExitAfterSeconds)
                : null
            ),
            TargetRenderRate = hostSettings.TargetRenderRate,
            UnboundedCapable = hostSettings.UnboundedCapable,
            Unpaced = inputs.Unpaced,
        });
        // --control: the operator's explicit launch-time opt-in to the endpoint world.control start opens; absent, it
        // stays closed until a console line starts it.
        if (inputs.Control) {
            services.AddHostedService(implementationFactory: static sp => new WorldControlBootStart(control: sp.GetRequiredService<WorldControlCommandModule>()));
        }

        // The per-user store: the provider-built target from --storage-config-file, and the world doc's user-id
        // overlaid by --user-id. The identity resolver maps an explicit user-id to a per-user container Guid, or
        // declines (local-only). A store plus a resolved identity wires the owned-world sync engine (storage.push /
        // storage.pull); anything less leaves the catalog local-only, and storage.status names which half declined.
        var storageSettings = WorldStorageSettings.Resolve(
            defaults: worldSource.Definition.Storage,
            target: inputs.StorageTarget,
            userIdOverride: inputs.StorageUserId
        );

        services.AddSingleton(implementationInstance: storageSettings);
        services.AddSingleton(implementationInstance: IPlayerStorageIdentityResolver.Create(settings: storageSettings));
        Puck.Storage.DependencyInjection.PuckStorageServiceRegistration.AddCore(services: services);
        services.AddSingleton(implementationFactory: static provider => WorldStorageSyncHandle.Create(
            identity: provider.GetRequiredService<IPlayerStorageIdentityResolver>(),
            settings: provider.GetRequiredService<WorldStorageSettings>(),
            store: provider.GetRequiredService<Puck.Storage.IObjectBlobStore>(),
            worlds: provider.GetRequiredService<WorldOwnedWorlds>()
        ));

        // The player's controls as DATA: the world's binding overlays (the engine ships none — a world authors its own
        // movement rows, inherits its basis's, or has none), composed per seat with the seat's profile bindings and its live session rebinds. One WorldSeatBindings
        // resolves every seat's input, feeding the ONE input consumer there is: the per-seat sim-fold (the
        // IInputBindings handed to AddFixedStepSimulation), whose router stamps each lane's acting principal.
        // Constructed before the container builds, with the boot overlays; the roster, the rebind verbs, and the
        // post-step overlay sync push the per-seat and overlay layers in as they change. The per-seat control-feel
        // store is built here too, seeded from the boot document's own authored feel — the resolution every seat sits
        // at until a profile is delivered for it, from wherever that profile arrives.
        var seatBindings = new WorldSeatBindings(definition: worldSource.Definition);

        services.AddSingleton(implementationInstance: seatBindings);
        services.AddSingleton<IAlwaysActiveInputBindings>(implementationInstance: new TerminalInputBindings(sourceForSeat: slot => {
            seatBindings.GetRoutedState(slot: slot, definition: out var definition, state: out _);
            return definition.PlayerDefaults.ConsoleToggle;
        }));
        // The authoritative core registers in every shape; the GPU host, render root, overlays, audio device,
        // screens/machines, gamepads, and editor register only when presentation is composed. WorldPostBuildWiring
        // holds the shared every-shape wiring that runs once the container is built.
        services.AddWorldAuthoritativeCore(liveCapture: inputs.LiveCapture, scenario: inputs.Scenario);
        if (inputs.Scenario || (inputs.ConnectionSubject is not null)) {
            object[] arguments = ((inputs.ConnectionSubject is { } connectionSubject)
                ? [connectionSubject, inputs.Scenario]
                : [inputs.Scenario]);

            services.AddSingleton(implementationFactory: sp => {
                var server = ActivatorUtilities.CreateInstance<WorldServer>(sp, arguments);

                if (inputs.ConnectionSubject is { } explicitSubject) {
                    server.OverrideAuthorityIdentity(authorityIdentity: explicitSubject);
                }
                return server;
            });
        }

        services.AddSingleton(implementationInstance: new WorldServiceExtensionOptions(Configuration: inputs.ExtensionsConfiguration));

        return AddWorldBootShape(
            hostSettings: hostSettings,
            physicalDevices: inputs.PhysicalDevices,
            scenario: inputs.Scenario,
            seatBindings: seatBindings,
            services: services
        );
    }

    // Resolve the seat owners once; the returned post-step allocates nothing per tick.
    private static Action CreateSeatPostStep(IServiceProvider sp) {
        var seatBindings = sp.GetRequiredService<WorldSeatBindings>();
        var client = sp.GetRequiredService<WorldClient>();
        var seatRouter = sp.GetRequiredService<WorldSeatAuthorityRouter>();
        var server = sp.GetRequiredService<WorldServer>();
        var anchor = sp.GetRequiredService<WorldPerceptionAnchor>();
        var composer = sp.GetRequiredService<WorldViewComposer>();
        var haptics = sp.GetRequiredService<WorldHapticDirector>();
        var keyLights = sp.GetRequiredService<WorldKeyLightDirector>();
        var highlights = sp.GetService<WorldHighlightDirector>();

        return () => {
            for (var slot = 0; (slot < WorldSeatBindings.SeatCount); slot++) {
                seatBindings.SyncRoute(
                    client: client,
                    routes: seatRouter,
                    slot: slot
                );
                // The held-channel fold reads ordinals the bindings lowered through the seat's routed table.
                client.Roster.Seat(slot: slot)?.Channels = seatBindings.Channels(slot: slot);
            }

            WorldSeatContextSync.Publish(
                seatBindings: seatBindings,
                roster: client.Roster,
                grants: server.Grants,
                anchor: anchor,
                activeLayout: composer.ActiveLayoutName,
                screens: server.Definition.Screens,
                client: client
            );
            haptics.Tick(tick: client.Tick);
            keyLights.Tick();
            highlights?.Tick();
        };
    }
    /// <summary>Registers the boot shape the resolved host settings select over the authoritative core: the headless
    /// tick host (<see cref="WorldHostPresentation.None"/>), the offscreen GPU composition
    /// (<see cref="AddWorldOffscreenPresentation"/>), or the windowed presentation (<see cref="AddWorldPresentation"/>),
    /// each with its launcher terminal and its fixed-step simulation. Registers only; nothing here creates a device.
    /// </summary>
    /// <param name="services">The service collection <see cref="AddWorldAuthoritativeCore"/> already composed.</param>
    /// <param name="hostSettings">The resolved host settings; their presentation selects the shape and their backend the
    /// GPU host.</param>
    /// <param name="physicalDevices">Whether the windowed shape opens the machine's physical input devices.</param>
    /// <param name="scenario">Whether the boot is a test worker's scenario, which reads no command from standard input.</param>
    /// <param name="seatBindings">The per-seat bindings the fixed-step simulation folds each tick's input through.</param>
    /// <returns>The same service collection.</returns>
    private static IServiceCollection AddWorldBootShape(IServiceCollection services, WorldHostSettings hostSettings, bool physicalDevices, bool scenario, WorldSeatBindings seatBindings) {
        ArgumentNullException.ThrowIfNull(argument: services);
        ArgumentNullException.ThrowIfNull(argument: hostSettings);
        ArgumentNullException.ThrowIfNull(argument: seatBindings);

        services.AddSingleton<WorldHostStep>();
        services.AddSingleton(implementationFactory: sp => {
            // Every shape derives its seats' routes and contexts each tick, so a seat sitting at a board switches to the
            // board's page headless exactly as it does in a window.
            var postStep = CreateSeatPostStep(sp: sp);

            if (hostSettings.Headless || hostSettings.Offscreen) {
                var seats = postStep;
                var wheel = sp.GetRequiredService<WorldWheelFeed>();

                postStep = () => {
                    seats();
                    wheel.TickLogical();
                };
            } else {
                // Constructing the runtime mounts the guests for the presented shape.
                _ = sp.GetRequiredService<WorldAddonRuntime>();
            }
            return new WorldSimulation(sp.GetRequiredService<WorldHostStep>(), postStep, sp.GetRequiredService<WorldLinkBoundary>(),
                collect: sp.GetRequiredService<WorldPresentationCollect>().Collect);
        });

        // The platform's high-resolution wait for every shape's pacing loop and device-loss backoff, registered by the
        // composition root so Puck.Launcher stays platform-neutral. Each host's loop reads it from the container; a
        // platform that registers none (or an OS too old for a high-resolution timer) leaves the pacer a coarse sleep.
        if (OperatingSystem.IsWindows()) {
            services.AddWindowsPrecisionWaiter();
        } else if (OperatingSystem.IsLinux()) {
            services.AddLinuxPrecisionWaiter();
        }

        if (hostSettings.Headless) {
            services.AddSingleton<ICommandModule, HostMemoryCommandModule>();
            // No window, GPU device, swapchain, allocator, backend presenter, or audio device (command pump + tick
            // host). Nothing under AddWorldPresentation is ever called on this path. A scenario reads no command from
            // standard input: its test worker drives it through its own session, and a serving worker's standard
            // input carries the batches it runs (WorldTestBatch.ServeAsync).
            services.AddLauncherHeadlessTerminal(readStandardInput: !scenario);

            services.AddFixedStepSimulation<WorldSimulation>(bindings: seatBindings);
        } else if (hostSettings.Offscreen) {
            // A real GPU device and the composed-frame render pipeline, with NO window and NO swap chain. The server
            // steps exactly like the headless shape; the shared host loop steps it one
            // tick per produced frame.
            services.AddLauncherOffscreenTerminal();

            services.AddWorldOffscreenPresentation(hostsOnDirectX: hostSettings.HostsOnDirectX);
            services.AddFixedStepSimulation<WorldSimulation>(bindings: seatBindings);
        } else {
            // The trimmed GPU host (windowing, allocator, one complete launch-selected backend), the render root,
            // overlays, the audio device, screens/machines verbs, and gamepads. Only the selected backend enters this
            // service provider so its neutral compute services and presenter name the same physical device and shader
            // format. The shared easy path owns the one fixed-step accumulator, turns every physical/console input
            // into a per-tick snapshot, applies it, and invokes WorldSimulation (client + screens + editor, over the
            // shared server-step shell). Rendering consumes interpolation state only.
            services.AddWorldPresentation(
                hostsOnDirectX: hostSettings.HostsOnDirectX,
                physicalDevices: physicalDevices
            );
            services.AddFixedStepSimulation<WorldSimulation>(bindings: seatBindings);
        }

        return services;
    }
    /// <summary>Registers the persistent GPU pipeline caches every presentation shape's device creation reads: beside
    /// the shader compiler's cache under the state root, keyed by the SDF kernel set this backend ships, so a kernel
    /// change starts a fresh file instead of loading one that could never hit. Every World sharing the root shares the
    /// files.</summary>
    /// <param name="services">The service collection a presentation shape composes.</param>
    // The render levers module, also as the quality preset path a device profile's table applies through.
    private static void AddRenderLevers(IServiceCollection services) {
        services.AddSingleton<WorldRenderLeverCommandModule>();
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => sp.GetRequiredService<WorldRenderLeverCommandModule>());
        services.AddSingleton<IWorldQualityPresets>(implementationFactory: static sp => sp.GetRequiredService<WorldRenderLeverCommandModule>());
    }
    private static void AddWorldPipelineCache(IServiceCollection services) {
        services.TryAddSingleton<GpuPassPipelineCache>();
        services.TryAddSingleton(implementationFactory: static sp => new GpuRegionCopyPass(
            target: ShaderTargets.Of(hostsOnDirectX: sp.GetRequiredService<WorldHostSettings>().HostsOnDirectX),
            pipelines: sp.GetRequiredService<GpuPassPipelineCache>()
        ));
        services.TryAddSingleton(implementationFactory: static sp => new SdfMeshRasterPass(
            target: ShaderTargets.Of(hostsOnDirectX: sp.GetRequiredService<WorldHostSettings>().HostsOnDirectX),
            pipelines: sp.GetRequiredService<GpuPassPipelineCache>()
        ));
        services.TryAddSingleton(implementationFactory: static sp => new SdfWorldPipelineCatalog(
            compiler: sp.GetRequiredService<ShaderCompiler>(),
            meshRaster: sp.GetRequiredService<SdfMeshRasterPass>(),
            regionCopy: sp.GetRequiredService<GpuRegionCopyPass>()
        ));
        services.TryAddSingleton(implementationFactory: static sp => new GpuPipelineCacheStore(
            contentKey: sp.GetRequiredService<SdfWorldPipelineCatalog>().LoadDeployed(target: ShaderTargets.Of(hostsOnDirectX: sp.GetRequiredService<WorldHostSettings>().HostsOnDirectX)).ContentKey(),
            directory: sp.GetRequiredService<WorldCacheRoots>().Pipelines
        ));
    }
    /// <summary>Registers the shader compiler every presentation shape's pipelines compile through, under the boot's
    /// shader cache (<see cref="WorldCacheRoots.Shaders"/>) with the document's toolchain, and the shader work sources a counters report reads:
    /// the compiler's <c>shaders.compiler</c> counts, the process's kernel-set and shader-set manifest load counts, and
    /// the pass pipelines every graph node, package pass, region copy and SDF residency leases with its
    /// <c>gpu.pass-pipelines</c> counts.</summary>
    /// <param name="services">The service collection a presentation shape composes.</param>
    private static void AddWorldShaderWork(IServiceCollection services) {
        // A player build compiles nothing on the device (WorldCacheRoots.CompilesShaders): a toolchain the machine holds
        // would take the processor, and on a shared power budget the GPU's clock, from play.
        services.TryAddSingleton(implementationFactory: static sp => new ShaderCompiler(
            cacheDirectory: sp.GetRequiredService<WorldCacheRoots>().Shaders,
            toolchain: (sp.GetRequiredService<WorldCacheRoots>().CompilesShaders ? new ShaderToolchain(directory: sp.GetRequiredService<WorldDefinition>().Views.ShaderToolchain) : ShaderToolchain.None)
        ) {
            // The compile turns are the host's pool's workers.
            Jobs = sp.GetService<Puck.Hosting.Jobs.JobPool>(),
        });
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationFactory: static sp => sp.GetRequiredService<ShaderCompiler>().Work);
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationInstance: SdfKernelSet.LoadWork);
        services.TryAddSingleton<GpuPassPipelineCache>();
        services.AddSingleton<Puck.Abstractions.Counting.IWorkCounterSource>(implementationFactory: static sp => sp.GetRequiredService<GpuPassPipelineCache>().Work);
    }

    /// <summary>
    /// Layers a real GPU device and the composed-frame render pipeline over the authoritative core — the default render
    /// graph without the overlay (the world and its <c>views.post</c> passes; no console mirror, binding bar,
    /// glyph atlas, console-session bank, wheel, pointer observer, or audio-render-device registration), with NO
    /// window and NO swap chain: see <see cref="WorldOffscreenGpuActivation"/> for the per-backend device bring-up.
    /// Registered only when <c>WorldHostSettings.Offscreen</c> is <see langword="true"/>; <c>world.screenshot</c>
    /// (core-registered) works unchanged because it reaches the render graph's own <c>RequestCapture</c>, never a
    /// presenter or swap chain. Every presentation-only console module (<see cref="WorldCommandModule"/>, audio, recording, gamepads)
    /// stays unregistered and refuses as unknown, exactly like the <c>none</c> shape; <c>world.screens</c> and
    /// <c>world.view-refresh</c> are core (<see cref="ScreenCommandModule"/>), so an offscreen boot reads its screens back. Camera and session screens render
    /// as in the windowed shape, through the views <see cref="WorldRenderRoot"/> configures. The shared cursor feed
    /// and inspector read those rendered views, including console pointer overrides, without drawing an overlay.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="hostsOnDirectX">Whether the resolved backend is Direct3D 12 (else Vulkan).</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddWorldOffscreenPresentation(this IServiceCollection services, bool hostsOnDirectX) {
        ArgumentNullException.ThrowIfNull(argument: services);
        AddWorldPipelineCache(services: services);
        AddWorldShaderWork(services: services);
        services.AddGpuCreationFaults();
        services.AddGpuCaptureCommand();
        // The render levers need only the render settings, the session-lever submit and the render probe registered
        // below, so an offscreen boot honors the same engine-wide options and debug views a windowed one does (the
        // presentation-only console modules stay unregistered).
        AddRenderLevers(services: services);
        services.AddSingleton<ICommandModule, WorldRowsCommandModule>();
        services.AddSingleton<ICommandModule, WorldSliceCommandModule>();
        // world.resize: an offscreen display has no window to follow, so a script resizes it here.
        services.AddSingleton<ICommandModule, WorldOffscreenCommandModule>();
        services.AddSingleton<ICommandModule, WorldShaderReloadCommandModule>();

        services.AddOptions<NativeWindowOptions>().Configure<WorldHostSettings, WorldDefinitionSource, WorldHostNotices>(configureOptions: static (options, hostSettings, source, notices) => {
            options.Height = ((uint)hostSettings.Height);
            options.IconPath = ResolveAuthoredIcon(
                icon: hostSettings.Icon,
                documentPath: source.SourcePath
            );
            options.Mode = NativeWindowMode.PlatformWindow;
            options.Title = notices.TitleOf(title: (hostSettings.Title ?? WorldApplicationDefaults.WindowTitle));
            options.Width = ((uint)hostSettings.Width);
        });

        if (OperatingSystem.IsWindows()) {
            services.AddWindowsHostedPresentation(hostsOnDirectX: hostsOnDirectX);
        } else {
            services.AddLinuxHostedPresentation();
        }

        // Resolved eagerly by the render root factory below, before anything touches the GPU — see its own remarks
        // for the per-backend bring-up (surfaceless Direct3D 12; a never-shown window for Vulkan).
        services.AddSingleton<WorldOffscreenGpuActivation>();
        // The offscreen host rebuilds a lost device through the activation that brought it up.
        services.AddSingleton<IDeviceRebuild>(implementationFactory: static sp => sp.GetRequiredService<WorldOffscreenGpuActivation>());

        services.AddSingleton(implementationFactory: static sp => {
            var hostSettings = sp.GetRequiredService<WorldHostSettings>();

            return new OffscreenRenderOptions(
                height: ((uint)hostSettings.Height),
                width: ((uint)hostSettings.Width)
            );
        });

        // The render probe, and the plain per-frame state a bare world render (no overlay) still composes through:
        // per-seat viewport rects, markers, the icon table (the SDF document emitter's material palette reads it),
        // and the SDF document intake itself. None of these touch a window or the GPU.
        AddRenderProbe(services: services);
        AddWorldInspection(services: services);
        services.AddSingleton(implementationFactory: static sp => new WorldEditorPointer(client: sp.GetRequiredService<WorldClient>(), continuum: sp.GetRequiredService<WorldContinuum>(), presenter: sp.GetRequiredService<WorldFramePresenter>, viewports: sp.GetRequiredService<WorldSeatViewports>()));
        services.AddSingleton<MarkerStore>();
        services.AddSingleton(implementationFactory: static sp => new WorldIconTable(definition: sp.GetRequiredService<WorldDefinition>()));
        services.AddSingleton<WorldSdfDocumentEmitter>();
        services.AddSingleton<ICommandModule, WorldSdfCommandModule>();
        // world.host — the RESOLVED presentation column reports "offscreen" (see WorldHostCommandModule.DescribeHost).
        services.AddSingleton<ICommandModule, WorldHostCommandModule>();
        services.AddSingleton<ICommandModule, HostMemoryCommandModule>();

        // See the windowed factory's own remarks (AddWorldAuthoritativeCore) — the same shared runtime, built once
        // GPU services are live (WorldOffscreenGpuActivation runs before this factory resolves, at the same point
        // its own device-bring-up already does).
        services.AddSingleton(implementationFactory: BuildGraphHost);

        services.AddSingleton(implementationFactory: sp => new WorldFramePresenter(
            frameRate: sp.GetRequiredService<FrameRateMonitor>(),
            client: sp.GetRequiredService<WorldClient>(),
            settings: sp.GetRequiredService<WorldRenderSettings>(),
            binder: sp.GetRequiredService<IWorldScreenPresenter>(),
            envelope: sp.GetRequiredService<WorldSceneEnvelope>(),
            seatBindings: sp.GetRequiredService<WorldSeatBindings>(),
            animator: sp.GetRequiredService<WorldCreationInstances>(),
            audio: sp.GetRequiredService<WorldAudioDirector>(),
            anchor: sp.GetRequiredService<WorldPerceptionAnchor>(),
            speech: sp.GetRequiredService<WorldSpeechClock>(),
            overlayFacts: sp.GetRequiredService<IOverlayPredicateEvaluator>(),
            composition: sp.GetRequiredService<WorldCompositionState>(),
            composer: sp.GetRequiredService<WorldViewComposer>(),
            sdfDocuments: sp.GetRequiredService<WorldSdfDocumentEmitter>(),
            viewports: sp.GetRequiredService<WorldSeatViewports>(),
            continuum: sp.GetRequiredService<WorldContinuum>(),
            text: sp.GetRequiredService<WorldTextCatalog>(),
            adjacencies: sp.GetRequiredService<IWorldAdjacencySource>(),
            markers: sp.GetRequiredService<MarkerStore>(),
            resolveIcon: sp.GetRequiredService<WorldIconTable>().ResolveIcon,
            graphs: sp.GetRequiredService<WorldViewGraphHost>(),
            editor: sp.GetRequiredService<WorldEditorPointer>().Attach(seats: sp.GetRequiredService<WorldEditorSeats>()),
            domains: sp.GetRequiredService<WorldValueDomainGuard>()
        ) {
            // An offscreen capture shows bound state exactly as of the tick it is armed for.
            PinsStateFraction = true,
            MotionTrace = sp.GetRequiredService<WorldSeatMotionTrace>(),
            PresentationProbe = sp.GetRequiredService<WorldPresentationProbe>(),
        }.AttachTo(probe: sp.GetRequiredService<WorldRenderProbe>()));

        // The default render graph, touching no GPU, so the boot's pre-flight (WorldPostBuildWiring) refuses a
        // views.post config that does not bind as a named definition refusal before any hosted service starts.
        services.AddSingleton(implementationFactory: static sp => WorldRootGraph.Compose(
            overlay: false,
            packages: RenderGraphPackageCatalog.Engine,
            post: sp.GetRequiredService<WorldDefinition>().Views.Post,
            panes: WorldRootGraph.PanesOf(views: sp.GetRequiredService<WorldDefinition>().Views),
            views: WorldRootGraph.ViewsOf(views: sp.GetRequiredService<WorldDefinition>().Views)
        ));

        services.AddSingleton<IRenderRoot>(implementationFactory: sp => {
            // Brings the GPU device up before anything below asks for one.
            _ = sp.GetRequiredService<WorldOffscreenGpuActivation>();

            // The default render graph without the overlay (see this method's own remarks): the world, then its
            // views.post passes, and the world alone as the root when it has none.
            return WorldRenderRoot.Build(
                overlay: null,
                sp: sp
            );
        });

        return services;
    }
    /// <summary>
    /// Layers the GPU host, render root, overlays, audio device, and screens/machines/gamepads over the
    /// authoritative core (the editor verb surface lives in <see cref="AddWorldAuthoritativeCore"/> now — see
    /// its class remarks). Registered only when <c>WorldHostSettings.Headless</c> is
    /// <see langword="false"/> — every genuinely presentation-only console module (graphics options, host/audio
    /// levers, recording) refuses as unknown over stdin when this method never ran; <see cref="WorldUiCommandModule"/>,
    /// <see cref="WorldWheelCommandModule"/>, and <see cref="WorldViewCommandModule"/> stay registered either way and
    /// refuse by name at use instead.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="hostsOnDirectX">Whether the resolved backend is Direct3D 12 (else Vulkan) — needed eagerly (not
    /// deferred to a factory) because the Windows/Linux hosted-presentation registration below branches on it.</param>
    /// <param name="physicalDevices">Whether the boot opens the machine's physical input devices. <see langword="false"/>
    /// registers no gamepad manager, arbiter, capture or hosted service, and makes the window input filters consume
    /// every event (<see cref="WorldWindowInputFilters.ConsumesEveryEvent"/>), so no OS key, text or pointer event
    /// reaches a seat, and keeps a framed desktop from claiming the system-wide chord
    /// (<see cref="WorldSourcePassthrough.ClaimsSystemChord"/>).</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddWorldPresentation(this IServiceCollection services, bool hostsOnDirectX, bool physicalDevices) {
        ArgumentNullException.ThrowIfNull(argument: services);

        services.AddOptions<NativeWindowOptions>().Configure<WorldHostSettings, WorldDefinitionSource, WorldHostNotices>(configureOptions: static (options, hostSettings, source, notices) => {
            options.Height = ((uint)hostSettings.Height);
            // The world draws its own pointer (CursorWriter); the OS cursor stays hidden over the client area.
            options.HideMouseCursor = true;
            options.IconPath = ResolveAuthoredIcon(
                icon: hostSettings.Icon,
                documentPath: source.SourcePath
            );
            options.Mode = NativeWindowMode.PlatformWindow;
            // A document may draw no toasts. Keep the title visible at launch until the person chooses fullscreen.
            options.StartFullscreen = (hostSettings.Fullscreen && (notices.Account is null));
            options.StartMaximized = hostSettings.StartMaximized;
            options.Title = notices.TitleOf(title: (hostSettings.Title ?? WorldApplicationDefaults.WindowTitle));
            options.Width = ((uint)hostSettings.Width);
        });
        services.AddSingleton(implementationFactory: static sp => new PresentationOptions {
            ColorSpace = sp.GetRequiredService<WorldHostSettings>().ColorSpace,
            PaperWhiteNits = sp.GetRequiredService<WorldHostSettings>().PaperWhiteNits,
            PresentMode = sp.GetRequiredService<WorldHostSettings>().PresentMode,
            SurfaceFormat = sp.GetRequiredService<WorldHostSettings>().SurfaceFormat,
        });
        // The external-clock election policy from the host section's genlock field. Registered BEFORE
        // AddLauncherTerminal (below) so the launcher's TryAddSingleton<ExternalClockRegistry> defers to this one.
        services.AddSingleton(implementationFactory: static sp => new ExternalClockRegistry(electionPolicy: sp.GetRequiredService<WorldHostSettings>().Genlock));
        AddWorldPipelineCache(services: services);
        AddWorldShaderWork(services: services);
        services.AddGpuCreationFaults();
        services.AddGpuCaptureCommand();

        // The world speaker device: the hosted service owning the mixer + the governor thread, over the platform's
        // render device (WASAPI on Windows, PipeWire on Linux), which owns its pump thread. One dedicated bounded-join
        // worker owns the device lifecycle, so a stalled device cannot wedge shutdown; a platform without a render
        // backend has no IAudioRenderDeviceFactory registered and the service parks as 'unsupported'.
        if (OperatingSystem.IsWindows()) {
            services.AddWindowsAudioRender();
        } else {
            services.AddLinuxAudioRender();
        }
        services.AddSingleton(implementationFactory: static sp => new WorldAudioRenderService(
            director: sp.GetRequiredService<WorldAudioDirector>(),
            factory: sp.GetService<IAudioRenderDeviceFactory>()
        ));
        services.AddHostedService(implementationFactory: static sp => sp.GetRequiredService<WorldAudioRenderService>());

        // The world's own presentation verb surface — world.fps, world.cameras, and the graphics
        // options (shadows, ambient occlusion, render scale, an FPS target, a quality preset). Refuses as unknown
        // over headless stdin because this whole method never runs there.
        services.AddSingleton<ICommandModule, WorldCommandModule>();
        services.AddSingleton<ICommandModule, WorldShaderReloadCommandModule>();
        AddRenderLevers(services: services);
        services.AddSingleton<ICommandModule, WorldRowsCommandModule>();
        services.AddSingleton<ICommandModule, WorldSliceCommandModule>();
        // The host-section READ-BACK — world.host, the DOCUMENT/RESOLVED/LIVE three-way read; the section is
        // written through world.row.set host <json>. Presentation-only: window/backend/present/pacing knobs.
        services.AddSingleton<ICommandModule, WorldHostCommandModule>();
        services.AddSingleton<ICommandModule, HostMemoryCommandModule>();
        // world.lockstep: the window pump presents in lockstep with the simulation, as the offscreen host always does.
        // world.unbounded: turns unbounded presentation off and on on a window booted able to present it.
        services.AddSingleton<ICommandModule, WorldPresentPacingCommandModule>();
        // The audio READ-BACK + lever surface — world.speakers/audio.state/audio.mix/speaker.state/world.volume/
        // audio.emitters. The rows are written through world.row.set/world.row.remove over
        // speakers/tunes/patches/audio. Presentation-only: injects the audio device render service directly.
        services.AddSingleton<ICommandModule, WorldAudioCommandModule>();
        // Native video/audio capture is presentation-only; the launcher supplies the final root surface.
        if (OperatingSystem.IsWindows()) {
            services.AddWindowsRecordingPlatform();
        } else {
            services.AddLinuxRecordingPlatform();
        }
        services.AddSingleton(implementationFactory: static sp => new WorldHighlightDirector(
            capture: sp.GetRequiredService<FrameCaptureController>(),
            client: sp.GetRequiredService<WorldClient>(),
            directory: Path.Combine(
                path1: (sp.GetRequiredService<WorldCaptureRoot>().OverridePath ?? Path.Combine(
                    path1: sp.GetRequiredService<WorldStateRoot>().FullPath,
                    path2: "captures"
                )),
                path2: "highlights"
            )
        ));
        services.AddSingleton<ICommandModule, WorldRecordingCommandModule>();
        // Controllers, first-class beside the keyboard: the hardware manager (HID, plus the Xbox XInput/GameInput
        // poll thread on Windows), the focus-gated snapshot capture binding the sticks to the player's Axis2D
        // channels, and the hosted service that governs device lifetime (hotplug rescans every ~1.5 s).
        // Presentation-only — a headless host has no window to give input focus to, so nothing here would ever fire.
        if (
            physicalDevices &&
            (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        ) {
            if (OperatingSystem.IsWindowsVersionAtLeast(
                major: 10,
                minor: 0,
                build: 10240
            )) {
                services.AddSingleton(implementationFactory: static _ => new Puck.Input.Lighting.LampLegendDriver(
                    open: static () => new Puck.Platform.Windows.Lighting.Win32LampArrayDeviceSource()
                ));
                services.AddSingleton(implementationFactory: static sp => WindowsInputTransports.CreateGamepadManager(
                    clock: sp.GetRequiredService<IInputClock>(),
                    diagnostics: static message => Console.Error.WriteLine(value: message)
                ));
            } else {
                services.AddSingleton(implementationFactory: static sp => Puck.Platform.Linux.LinuxInputTransports.CreateGamepadManager(
                    clock: sp.GetRequiredService<IInputClock>(),
                    diagnostics: static message => Console.Error.WriteLine(value: message)
                ));
            }

            services.AddSingleton<IInputArbiter>(implementationFactory: static sp => {
                var roster = sp.GetRequiredService<PlayerRoster>();
                var focus = sp.GetRequiredService<IInputFocus>();

                return new InputArbiter(
                    acceptMotion: device => (focus.IsActiveFor(deviceId: device) && (roster.Seat(slot: roster.MappedSlot(device: device))?.MotionControlsActive == true)),
                    manager: sp.GetRequiredService<GamepadManager>()
                );
            });
            services.AddSingleton<ISnapshotInputCapture>(implementationFactory: static sp => {
                var roster = sp.GetRequiredService<PlayerRoster>();
                var bindings = sp.GetRequiredService<WorldSeatBindings>();
                var presentation = new WorldGamepadPresentation(roster: roster, bindings: bindings, gamepads: sp.GetRequiredService<GamepadManager>());

                return new GamepadSnapshotInputCapture(
                    arbiter: sp.GetRequiredService<IInputArbiter>(),
                    router: sp.GetRequiredService<InputRouter>(),
                    clock: sp.GetRequiredService<IInputClock>(),
                    isActiveFor: sp.GetRequiredService<IInputFocus>().IsActiveFor,
                    shapeStick: presentation.ShapeStick,
                    refreshIndicator: presentation.RefreshIndicator
                );
            });
            services.AddHostedService<GamepadHostedService>();
        }

        // The terminal's four seat-authenticated console sessions. The bank owns independent tape/editor/history/
        // text ingress per seat; the overlay still reads seat 1's store until presentation grows per-viewport panels.
        services.AddSingleton(implementationFactory: static sp => new ConsoleSessionBank(
            seatCount: PlayerRoster.MaxSlots,
            source: sp.GetRequiredService<TextCommandSource>(),
            router: sp.GetRequiredService<InputRouter>(),
            slotResolver: sp.GetRequiredService<IInputSlotResolver>(),
            clipboard: sp.GetRequiredService<IClipboardService>(),
            focus: sp.GetRequiredService<IInputFocus>(),
            terminalSessions: sp.GetRequiredService<TerminalConsoleSessions>()
        ));
        services.AddSingleton<ConsoleTapeStore>(implementationFactory: static sp => sp.GetRequiredService<ConsoleSessionBank>().StoreFor(slot: 0));
        services.AddSingleton<ICommandObserver>(implementationFactory: static sp => new ConsoleSessionCommandObserver(
            sessions: () => sp.GetRequiredService<ConsoleSessionBank>(),
            terminalSessions: sp.GetRequiredService<TerminalConsoleSessions>()
        ));
        services.AddSingleton<BindingBarStore>();
        services.AddSingleton<MarkerStore>();
        services.AddSingleton<WorldThemeResolve>();
        services.AddSingleton<ICommandModule>(implementationFactory: static sp => new WorldThemeCommandModule(
            server: sp.GetRequiredService<WorldServer>(),
            theme: sp.GetRequiredService<WorldThemeResolve>()
        ));
        services.AddSingleton(implementationFactory: static sp => new ConsoleInputSink(
            sessions: sp.GetRequiredService<ConsoleSessionBank>(),
            slotResolver: sp.GetRequiredService<IInputSlotResolver>()
        ));
        services.AddSingleton<IWindowInputObserver>(implementationFactory: static sp => sp.GetRequiredService<ConsoleInputSink>());

        // The pointer: ONE store of live browsing state (cursor position, drainable motion and wheel, held
        // buttons — per seat), ONE IWindowInputObserver that writes it, and any number of consumers that read it.
        // Presentation-only (nothing here rides a CommandSnapshot): both GPU shapes share the store, while only this
        // windowed shape observes input. A headless boot has neither. A new pointer-driven feature
        // registers an IWorldPointerConsumer below; it does NOT add a second window-input observer.
        AddWorldInspection(services: services);
        services.AddSingleton(implementationFactory: static sp => new WorldEditorPointer(client: sp.GetRequiredService<WorldClient>(), pointer: sp.GetRequiredService<WorldPointer>(), continuum: sp.GetRequiredService<WorldContinuum>(), presenter: sp.GetRequiredService<WorldFramePresenter>, viewports: sp.GetRequiredService<WorldSeatViewports>()));

        // The local mouse seat's right-drag camera orbit (WoW-style): the shared yaw/pitch state WorldFramePresenter
        // composes onto the slot-0 chase camera anchor, and the pointer consumer that nudges it while the authored
        // arming button is held.
        services.AddSingleton<IWorldPointerConsumer>(implementationFactory: static sp => sp.GetRequiredService<WorldSeatViewInput>());

        services.AddSingleton<WorldPointerSink>();
        services.AddSingleton<IWindowInputObserver>(implementationFactory: static sp => sp.GetRequiredService<WorldPointerSink>());

        // The in-session history's scrubber row: the editor overlay draws it for each building seat, and the same row,
        // attached as the history's pointer, turns a seat's pointer into the tick world.history.drag seeks to. A
        // headless boot attaches none, so the drag does nothing there.
        services.AddSingleton(implementationFactory: static sp => {
            var history = sp.GetRequiredService<WorldHistory>();
            var row = new WorldHistoryRow(
                bindings: sp.GetRequiredService<WorldSeatBindings>(),
                history: history,
                pointer: sp.GetRequiredService<WorldPointer>(),
                viewports: sp.GetRequiredService<WorldSeatViewports>()
            );

            history.Pointer = row;

            return row;
        });
        services.AddSingleton<IHistoryRowSource>(implementationFactory: static sp => sp.GetRequiredService<WorldHistoryRow>());
        // The one pointer consumer that does ride a CommandSnapshot: the ray a Simulation screen reads, cast each host
        // frame through the pointer seat's published camera and sustained on that seat's lane ahead of the frame's
        // snapshots, so the seat verbs quantize it into the seat's intent on every tick. A route run yields the seats it
        // plays from it (WorldPointerRayCapture.YieldSeat), so a played seat's input is the route's alone.
        services.AddSingleton(implementationFactory: static sp => new WorldPointerRayCapture(
            aim: sp.GetRequiredService<WorldEditorPointer>().Aim,
            contacts: sp.GetRequiredService<WorldContacts>(),
            definition: () => sp.GetRequiredService<WorldClient>().Definition,
            pointer: sp.GetRequiredService<WorldPointer>(),
            roster: sp.GetRequiredService<PlayerRoster>(),
            router: sp.GetRequiredService<InputRouter>(),
            seatBindings: sp.GetRequiredService<WorldSeatBindings>(),
            viewports: sp.GetRequiredService<WorldSeatViewports>()
        ));
        services.AddSingleton<ISnapshotInputCapture>(implementationFactory: static sp => sp.GetRequiredService<WorldPointerRayCapture>());

        services.AddSingleton<IWorldPointerConsumer>(implementationFactory: static sp => sp.GetRequiredService<WorldWheelFeed>());

        // Both sinks above want every raw window input event, but IHostContext.HoldsCapability resolves exactly
        // ONE instance per capability type (see IWindowInputObserver's doc comment) — WorldWindowInputObservers
        // fans out to every IWindowInputObserver singleton registered above, and it ALONE is contributed as the
        // HELD root capability the window pump resolves, ahead of mapping/routing (mirroring IInputFocus above).
        services.AddSingleton(implementationFactory: static sp => new WorldWindowInputObservers(observers: sp.GetServices<IWindowInputObserver>()));
        services.AddSingleton(implementationFactory: static sp => new HostCapabilityContribution(
            CapabilityType: typeof(IWindowInputObserver),
            Instance: sp.GetRequiredService<WorldWindowInputObservers>(),
            IsHeld: true
        ));

        // The window input filters the pump offers every raw event to before the observers above, in order: annotate
        // mode's pointer (a drag circles on screen and reaches neither the camera nor a binding), then host passthrough
        // (the panes the local user opened as passthrough sources with source.passthrough, so a focused source's keys
        // and the pointer over its pane reach its window instead of the game).
        services.AddSingleton(implementationFactory: sp => new WorldSourcePassthrough(
            anchor: sp.GetRequiredService<WorldPerceptionAnchor>(),
            graphs: sp.GetRequiredService<WorldViewGraphHost>(),
            seats: new WorldPassthroughSeats(
                client: sp.GetRequiredService<WorldClient>(),
                link: sp.GetRequiredService<IServerLink>(),
                roster: sp.GetRequiredService<PlayerRoster>()
            ),
            time: TimeProvider.System,
            viewports: sp.GetRequiredService<WorldSeatViewports>(),
            windows: sp.GetRequiredService<WorldScreenBinder>()
        ) { ClaimsSystemChord = physicalDevices });
        // With the physical devices off the filters consume every event, so the window delivers nothing to the
        // observers, the passthrough door or the router.
        services.AddSingleton(implementationFactory: sp => new HostCapabilityContribution(
            CapabilityType: typeof(IWindowInputFilter),
            Instance: new WorldWindowInputFilters(
                new WorldAnnotationInput(
                    annotations: sp.GetRequiredService<WorldAnnotations>(),
                    viewports: sp.GetRequiredService<WorldSeatViewports>()
                ),
                sp.GetRequiredService<WorldSourcePassthrough>()
            ) { ConsumesEveryEvent = !physicalDevices },
            IsHeld: true
        ));
        services.AddSingleton<ICommandModule, WorldPassthroughCommandModule>();
        // The cursor the window shows after each batch of events: locked for a seat's camera drag, the system arrow over a
        // passthrough source's window.
        services.AddSingleton(implementationFactory: static sp => {
            var passthrough = sp.GetRequiredService<WorldSourcePassthrough>();

            return new HostCapabilityContribution(
                CapabilityType: typeof(IWindowCursorPolicy),
                Instance: new WorldCursorPolicy(
                    steering: sp.GetRequiredService<WorldSeatViewInput>().IsSteering,
                    warp: passthrough.TakeWarp,
                    windowHoldsPointer: () => passthrough.HoldsPointer
                ),
                IsHeld: true
            );
        });

        // The authored world-scope AND player-scope HUD's STRUCTURE store (world panels reconciled from the
        // delivered definition on revision move; seat panels recomposed every tick from the roster + each joined
        // seat's profile — see WorldHudFeed's own remarks) and its feed (its Tick joins WorldOverlayFeed's in the
        // render root's FeedTick chain below; roster/editor are read-only here, the SAME published WorldSeatViewports
        // rect WorldOverlayFeed reads for its own per-seat viewport). The live binding resolver and the world.hud
        // verb surface are core (WorldBootComposition.AddWorldAuthoritativeCore) — only the on-screen render cache is
        // presentation-only.
        // The unified overlay's IOverlayFrameSources — adapts the binder's WorldFrameSource vocabulary (camera/
        // view/probe/capture) to the opaque key a HUD Frame element's overlay slot addresses its source by.
        // Registered as itself (WorldHudFeed calls KeyFor when building a Frame element) AND as the interface
        // (the unified overlay's construction resolves it below), so both consumers share the one key table.
        services.AddSingleton<WorldOverlayFrameSources>(implementationFactory: static sp => new WorldOverlayFrameSources(binder: sp.GetRequiredService<WorldScreenBinder>()));
        services.AddSingleton<IOverlayFrameSources>(implementationFactory: static sp => sp.GetRequiredService<WorldOverlayFrameSources>());
        services.AddSingleton(implementationFactory: static sp => new WorldHudSpeechFeed(
            bindings: sp.GetRequiredService<IHudBindingResolver>(),
            speak: sp.GetRequiredService<WorldAudioDirector>().SpeakText,
            stop: sp.GetRequiredService<WorldAudioDirector>().StopText
        ));
        services.AddSingleton(implementationFactory: static sp => new WorldHudFeed(
            client: sp.GetRequiredService<WorldClient>(),
            roster: sp.GetRequiredService<PlayerRoster>(),
            store: sp.GetRequiredService<HudStore>(),
            facts: sp.GetRequiredService<WorldOverlayFacts>(),
            frameSources: sp.GetRequiredService<WorldOverlayFrameSources>(),
            viewports: sp.GetRequiredService<WorldSeatViewports>(),
            speech: sp.GetRequiredService<WorldHudSpeechFeed>()
        ));

        // The boot document's resolved icon table: the ONE place an icon name, a font id, or a codepoint is known
        // (see WorldIconTable's own remarks) — shared by the binding-bar feed below and the glyph-atlas bake in the
        // render root further down, so both read the SAME codepoint ordering.
        services.AddSingleton(implementationFactory: static sp => new WorldIconTable(definition: sp.GetRequiredService<WorldDefinition>()));

        services.AddSingleton(implementationFactory: static sp => new WorldOverlayFeed(
            bindingBar: sp.GetRequiredService<WorldBindingBarControl>(),
            bindings: sp.GetRequiredService<WorldSeatBindings>(),
            gamepads: sp.GetService<GamepadManager>(),
            icons: sp.GetRequiredService<WorldIconTable>(),
            roster: sp.GetRequiredService<PlayerRoster>(),
            router: sp.GetRequiredService<InputRouter>(),
            store: sp.GetRequiredService<BindingBarStore>(),
            viewports: sp.GetRequiredService<WorldSeatViewports>()
        ));
        // WorldUiCommandModule (world.screenshot) is CORE-registered — see AddWorldAuthoritativeCore's tail — and
        // refuses by name headless. The console verb belongs to the terminal composition.

        // The render probe the world.debug-view verb and world.counters' gpu section read the live render nodes
        // through — a mutable holder the render-root factory below fills in once the world's residency exists.
        AddRenderProbe(services: services);

        // The first-party puck.sdf.v1 geometry-document emitter (world.sdf.load) — a singleton so the command
        // module and the render-root factory below share the SAME instance regardless of resolution order.
        services.AddSingleton<WorldSdfDocumentEmitter>();
        services.AddSingleton<ICommandModule, WorldSdfCommandModule>();

        // The trimmed GPU host (windowing, allocator, one complete launch-selected backend), minus the demo-only
        // camera-capture concern. Registering only the selected backend ensures the neutral compute services and
        // presenter name the same physical device and shader format. This is the ONLY call in the whole composition
        // that opens a window, a GPU device, or a swapchain — never reached on the headless boot shape.
        //
        // hostsOnDirectX can only be true on Windows (WorldHostSettings.Resolve gates DirectX on
        // OperatingSystem.IsWindowsVersionAtLeast before this method ever runs), so the OS branch below and the
        // caller's backend choice never disagree.
        services.AddLauncherTerminal();
        if (OperatingSystem.IsWindows()) {
            services.AddWindowsHostedPresentation(hostsOnDirectX: hostsOnDirectX);
        } else {
            services.AddLinuxHostedPresentation();
        }
        services.AddBackendSwitcher(preferredBackend: (hostsOnDirectX
            ? "directx"
            : "vulkan"));

        // The host of the views.graphs rows on the render graph, shared by the frame presenter (which prepares each
        // frame's panes through it) and the render root below (which attaches the runtime it builds).
        services.AddSingleton(implementationFactory: BuildGraphHost);

        // The composed frame source, registered on its own rather than built inside the render-root factory below:
        // it touches no GPU, and its constructor runs the ONE capacity probe, so the boot can resolve it before any
        // hosted service starts (WorldPostBuildWiring) and report an over-envelope world as an ordinary named boot
        // refusal instead of an unhandled service-factory exception mid-startup.
        services.AddSingleton(implementationFactory: sp => new WorldFramePresenter(
            frameRate: sp.GetRequiredService<FrameRateMonitor>(),
            client: sp.GetRequiredService<WorldClient>(),
            settings: sp.GetRequiredService<WorldRenderSettings>(),
            binder: sp.GetRequiredService<IWorldScreenPresenter>(),
            envelope: sp.GetRequiredService<WorldSceneEnvelope>(),
            seatBindings: sp.GetRequiredService<WorldSeatBindings>(),
            animator: sp.GetRequiredService<WorldCreationInstances>(),
            audio: sp.GetRequiredService<WorldAudioDirector>(),
            anchor: sp.GetRequiredService<WorldPerceptionAnchor>(),
            speech: sp.GetRequiredService<WorldSpeechClock>(),
            overlayFacts: sp.GetRequiredService<IOverlayPredicateEvaluator>(),
            composition: sp.GetRequiredService<WorldCompositionState>(),
            composer: sp.GetRequiredService<WorldViewComposer>(),
            sdfDocuments: sp.GetRequiredService<WorldSdfDocumentEmitter>(),
            viewports: sp.GetRequiredService<WorldSeatViewports>(),
            continuum: sp.GetRequiredService<WorldContinuum>(),
            text: sp.GetRequiredService<WorldTextCatalog>(),
            adjacencies: sp.GetRequiredService<IWorldAdjacencySource>(),
            markers: sp.GetRequiredService<MarkerStore>(),
            resolveIcon: sp.GetRequiredService<WorldIconTable>().ResolveIcon,
            graphs: sp.GetRequiredService<WorldViewGraphHost>(),
            editor: sp.GetRequiredService<WorldEditorPointer>().Attach(seats: sp.GetRequiredService<WorldEditorSeats>()),
            domains: sp.GetRequiredService<WorldValueDomainGuard>()
        ) {
            MotionTrace = sp.GetRequiredService<WorldSeatMotionTrace>(),
            PresentationProbe = sp.GetRequiredService<WorldPresentationProbe>(),
        }.AttachTo(probe: sp.GetRequiredService<WorldRenderProbe>()));

        // The overlay's glyph pack, loaded once, and the default render graph, which draws the overlay when the pack
        // loaded. Neither touches the GPU, so the boot's pre-flight (WorldPostBuildWiring) refuses a views.post config
        // that does not bind as a named definition refusal before any hosted service starts.
        services.AddSingleton(implementationFactory: static sp => new WorldOverlayGlyphs(icons: sp.GetRequiredService<WorldIconTable>(), packsDirectory: sp.GetService<WorldCacheRoots>()?.Glyphs));
        services.AddSingleton(implementationFactory: static sp => WorldRootGraph.Compose(
            overlay: (sp.GetRequiredService<WorldOverlayGlyphs>().Pack is not null),
            packages: RenderGraphPackageCatalog.Engine,
            post: sp.GetRequiredService<WorldDefinition>().Views.Post,
            panes: WorldRootGraph.PanesOf(views: sp.GetRequiredService<WorldDefinition>().Views),
            views: WorldRootGraph.ViewsOf(views: sp.GetRequiredService<WorldDefinition>().Views)
        ));

        // The render root: the default render graph over the SDF world (WorldRenderRoot), with the world's residency and the
        // graph's root stashed on the WorldRenderProbe so world.counters can read their per-pass GPU work. The frame
        // source emits active avatars only (declared-but-parked instances widen the per-pixel shadow mask walk), so the
        // hybrid 4,096-body worst case is held by the capacity floors a construction-time probe measured, plus the
        // viewport floor for the join-later split screen. The affordance install, EchoTap and
        // lever-sink attachment live in the shared post-build wiring step (WorldPostBuildWiring) — this factory only
        // builds the render root.
        services.AddSingleton<IRenderRoot>(implementationFactory: sp => {
            var hostSettings = sp.GetRequiredService<WorldHostSettings>();
            var binder = sp.GetRequiredService<WorldScreenBinder>();

            // The unified overlay (console mirror, per-seat binding bars, HUD, toasts, cursor and wheel) is the default
            // render graph's last pass, drawn over the world and its views.post passes on both backends: neutral
            // services, bytecode selected by the resolved host. Without a usable glyph atlas the graph draws no overlay
            // (WorldOverlayGlyphs reported it once), and the world and its post passes still render.
            OverlayPackage? overlay = null;

            if (sp.GetRequiredService<WorldOverlayGlyphs>().Pack is { } glyphs) {
                var bytecodeExtension = ShaderTargets.Of(hostsOnDirectX: hostSettings.HostsOnDirectX).FileExtension();
                var client = sp.GetRequiredService<WorldClient>();
                var themeResolve = sp.GetRequiredService<WorldThemeResolve>();
                var overlayFeed = sp.GetRequiredService<WorldOverlayFeed>();
                var hudFeed = sp.GetRequiredService<WorldHudFeed>();
                var cursorFeed = sp.GetRequiredService<WorldCursorFeed>();
                var inspector = sp.GetRequiredService<WorldInspector>();
                var wheelFeed = sp.GetRequiredService<WorldWheelFeed>();
                var hostNotices = sp.GetRequiredService<WorldHostNotices>();
                var engineReadiness = sp.GetRequiredService<IWorldEngineReadiness>();
                var toastStore = sp.GetRequiredService<OverlayToastStore>();

                overlay = new OverlayPackage(
                    // The seat count and HUD/marker ceilings cross from Schema to Overlays here, as data.
                    capacity: WorldOverlayCapacity.FromSchema(),
                    fragmentBytecode: File.ReadAllBytes(path: PuckPaths.Shipped(relativePath: $"Assets/Shaders/overlay-unified.frag{bytecodeExtension}")),
                    frameSources: sp.GetRequiredService<IOverlayFrameSources>(),
                    glyphs: glyphs,
                    sources: new UnifiedOverlaySources(
                        BindingBar: sp.GetRequiredService<BindingBarStore>(),
                        Console: sp.GetRequiredService<ConsoleTapeStore>(),
                        // The windowed overlay updates its feeds after the world has produced, before it draws them.
                        // A root with no overlay ticks the same inspection feed after producing the graph.
                        FeedTick: () => {
                            overlayFeed.Tick();
                            hudFeed.Tick();
                            cursorFeed.Tick();
                            inspector.Tick();
                            // The radial menu orders against the cursor feed the same way: its hub anchor and hover
                            // derive from the status the feed just published.
                            wheelFeed.Tick();
                            hostNotices.Raise(readiness: engineReadiness, toasts: toastStore);
                            // Live retheme: the theme resolve is revision-gated (a no-op most frames), and a fresh value
                            // is republished to every recorder, which refills its token slab on its next frame — the only
                            // way a state.<row> bind reaches pixels the next produced frame after the write lands.
                            overlay?.UpdateTheme(theme: themeResolve.Resolve(
                                definition: client.Definition,
                                mirror: client.StateMirror,
                                revision: client.DefinitionRevision
                            ));
                        },
                        Markers: sp.GetRequiredService<MarkerStore>(),
                        Toast: toastStore,
                        Hud: sp.GetRequiredService<HudStore>(),
                        HudBindings: sp.GetRequiredService<IHudBindingResolver>(),
                        Cursor: sp.GetRequiredService<CursorStore>(),
                        Wheel: sp.GetRequiredService<WheelStore>(),
                        Inspector: sp.GetRequiredService<IInspectorSource>(),
                        HistoryRow: sp.GetRequiredService<IHistoryRowSource>(),
                        Annotations: sp.GetRequiredService<WorldAnnotations>(),
                        Diagnostics: sp.GetRequiredService<WorldDiagnosticOverlay>()
                    ),
                    theme: themeResolve.Resolve(
                        definition: sp.GetRequiredService<WorldDefinition>(),
                        mirror: client.StateMirror,
                        revision: client.DefinitionRevision
                    ),
                    vertexBytecode: File.ReadAllBytes(path: Path.Combine(
                        path1: SdfKernelSet.DefaultDirectory,
                        path2: $"fullscreen.vert{bytecodeExtension}"
                    ))
                );
            }

            return WorldRenderRoot.Build(
                overlay: overlay,
                sp: sp
            );
        });

        return services;
    }
    /// <summary>Composes the World's extensions once, before its world document composes: the built-in
    /// <see cref="WorldServerExtension"/>, both Gaming Brick forges and the Gaming Deck forge, and every extension installed in the given
    /// directories. The machine catalog, connection authentication, and configured service providers all read this one
    /// set.</summary>
    /// <param name="directories">The extensions directories to search.</param>
    /// <returns>The World's composed set.</returns>
    /// <exception cref="PuckExtensionException">An installation or composition conflict.</exception>
    public static PuckExtensionSet ComposeExtensions(IEnumerable<string> directories) => PuckExtensionDiscovery.Compose(
        builtIns: [
            new Puck.AdvancedGamingBrick.Forge.AdvancedGamingBrickExtension(),
            new Puck.HumbleGamingBrick.Forge.HumbleGamingBrickExtension(),
            new Puck.HumbleGamingDeck.Forge.HumbleGamingDeckExtension(),
            new WorldServerExtension(),
        ],
        directories: directories
    );
    /// <summary>Computes the stable metadata fingerprint for one host-local catalog.</summary>
    public static string MachineCatalogFingerprint(WorldMachineCatalog machineCatalog) {
        ArgumentNullException.ThrowIfNull(argument: machineCatalog);
        return machineCatalog.CompositionFingerprint;
    }
}
