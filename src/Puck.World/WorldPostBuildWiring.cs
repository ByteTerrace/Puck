using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Puck.Abstractions.Gpu;
using Puck.Commands;
using Puck.Launcher;
using Puck.Overlays;
using Puck.World.Addons;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Machines;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// The post-build wiring step every boot shape runs: the affordance vocabulary install, the boot document's genuine
/// binding-vocabulary re-validation (see the remarks on <see cref="Install"/>), the accepted-session-lever
/// attachment, the schedule drain, the local client's delivered cues, and the server's
/// <see cref="WorldServer.EchoTap"/> and <see cref="WorldServer.SaveEffectTap"/>
/// closures — moved out of the old presentation-only render-root
/// factory so <c>wire.errors</c> stays honest headless (a deferred Simulation-routed refusal is counted regardless of
/// boot shape). Called once from <c>Program.cs</c> right after <c>IHost.Build()</c>, for both boot shapes. The
/// toast/HUD-structure/audio-cue-listener-placement-lookup halves that only make sense with a renderer resolve their
/// presentation services optionally (<see cref="IServiceProvider.GetService"/>, never <c>GetRequiredService</c>) and
/// no-op when absent.
/// </summary>
public static class WorldPostBuildWiring {
    /// <summary>Installs the affordance vocabulary, re-validates the boot document's binding vocabulary now that the
    /// vocabulary is real (see the remarks below), attaches the session-lever sink, wires the server's echo/cue taps,
    /// and registers the schedule's shutdown drain. Safe to call exactly
    /// once, after the container has built but before the host starts.</summary>
    /// <remarks>
    /// The loader validates before the DI container exists. At that point the command half of
    /// <c>BindingVocabularyHook.VocabularyCheck</c> is deferred because <see cref="WorldAffordances.Installed"/>
    /// is false. After <see cref="WorldAffordances.Install"/>, <see cref="WorldDefinitionValidator.TryCompleteAdmission"/>
    /// rechecks environment-dependent sections and neighbour claims against the completed host. The loader's
    /// exact document and catalog retain their local proof and compiled programs. A boot override that changed
    /// the document clears its receipt and takes full validation. Both headless and presented boots refuse an
    /// unregistered wheel or page commit here, before the host starts.
    /// </remarks>
    /// <param name="services">The built root service provider.</param>
    /// <returns><see langword="true"/> when the boot may proceed; <see langword="false"/> when the re-validated boot
    /// document refused (a reason is already printed to stderr) and the caller must fail the boot instead of calling
    /// <c>IHost.RunAsync</c>.</returns>
    /// <param name="armSchedule">Whether to arm the boot schedule now; a batch arms it after restoring its checkpoint.</param>
    public static bool Install(IServiceProvider services, bool armSchedule = true) {
        ArgumentNullException.ThrowIfNull(argument: services);

        var machineCatalog = services.GetRequiredService<WorldMachineCatalog>();
        var machineCatalogFingerprint = WorldBootComposition.MachineCatalogFingerprint(machineCatalog: machineCatalog);

        // The addon runtime resolves lazily as a DI singleton (WorldBootComposition), and WorldAddonCommandModule —
        // one of the modules CommandRegistry aggregates below — takes it as a constructor dependency, so resolving
        // CommandRegistry first would transitively construct it INSIDE that call, with no narrow catch around it.
        // Resolving it explicitly here first gives it its own catch, matching every sibling boot gate's
        // false + printed-reason shape; the transitive resolution CommandRegistry triggers moments later just
        // returns this same cached singleton.
        try {
            _ = services.GetRequiredService<WorldAddonRuntime>();
        } catch (WorldAddonInstallRefusedException refusal) {
            Console.Error.WriteLine(value: $"[world] definition refused: {refusal.Message}");

            return false;
        }

        var consoleRegistry = services.GetRequiredService<CommandRegistry>();

        consoleRegistry.TextCommitted += services.GetRequiredService<WorldClient>().ObserveText;
        services.GetRequiredService<WorldClient>().UseInputRouter(router: services.GetRequiredService<InputRouter>());
        // A remote seat's own body and its camera are presented where the seat predicts them.
        services.GetRequiredService<WorldClient>().PresentPrediction(prediction: services.GetRequiredService<WorldSeatPrediction>());

        try {
            services.GetRequiredService<WorldServiceExtensions>().Initialize();
        } catch (Exception exception) when ((exception is ArgumentException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or IOException)) {
            Console.Error.WriteLine(value: $"[world.extensions: configuration refused: {exception.Message}]");
            return false;
        }

        // host.log stamps each line with the boot world's completed tick, the tick world.at and world.wait count in. Any
        // thread writes a line, so the stamp is the tick the tick-complete hook published, never a read of the authority.
        var publishedTicks = services.GetRequiredService<WorldTickScript>();

        services.GetRequiredService<Puck.Hosting.HostLog>().Anchor(completedTick: () => publishedTicks.PublishedTick);

        // The affordance vocabulary goes live here — the first post-container point on the boot path where the built
        // registry exists (whichever verbs THIS boot shape actually composed). From now on every binding door
        // (player.bind, recomposes, the document validators) refuses a command name the registry does not carry; the
        // sweep re-covers the layers that composed BEFORE this instant (the engine default and the world's boot
        // overlays), so a dead reference in them prints loudly at boot instead of resolving to a silent dead key.
        // Commands only: a channel table belongs to the document that declares it, so every caller supplies its own
        // (WorldSeatBindings holds the boot instance's; the document validator compiles the candidate's).
        _ = services.GetRequiredService<WorldAffordances.Installation>();

        // The first collect, so a frame or a key press before the first host step reads published values.
        var presentation = services.GetRequiredService<WorldPresentationCollect>();

        presentation.Collect();

        // The live document's `commands` rows answer beside the engine's verbs. The registry reads the set on every
        // resolution, from a key press while input is captured as from a console line, so it reads the set the last
        // collect published: a reload, a load or an undo that swaps the document changes it at the next collect.
        var feed = services.GetRequiredService<WorldPresentationFeed>();

        consoleRegistry.UseAuthoredCommands(source: _ => feed.Tick.Commands);
        consoleRegistry.UseVerbCatalog(catalog: WorldConsoleVerbCatalog.Lookup);

        var seatBindings = services.GetRequiredService<WorldSeatBindings>();

        seatBindings.ValidateAffordancesLoudly();

        // The crossing's binding swap, wired here rather than in a presentation-only composition method because
        // bindings and channels resolve on the console and peer input path in every boot shape, headless included.
        // A changed claim recomposes that one seat from its new route's document; WorldSimulation's per-tick
        // seat post-step reaches the same state one step later. The edge is delivered by WorldHostStep
        // on the pump thread, whichever thread published the claim.
        var seatRouter = services.GetRequiredService<WorldSeatAuthorityRouter>();

        seatBindings.FollowRoutes(
            client: services.GetRequiredService<WorldClient>(),
            routes: seatRouter
        );

        // THE CAMERA-APPLICATION TEARDOWN SEAM: a world load/reload/reset (or a crossing) reseeds a seat's authored
        // mode families to their defaults, dropping the camera-targeting state a live camera application was composed
        // from — but WorldSeatBindings owns the published state, not the possession route, so the two halves meet
        // here, where both resolve in EVERY boot shape. Disengaging through the SAME exit player.mode takes releases
        // the seat's possession route, so a reseed can never leave a body idled under a route no mode state is asking
        // for. Stamped with the seat's own acting principal: the restore targets that seat's own body, which is
        // exactly the authority PrincipalOf reports. Unconditional — Disengage on an already-clear route is the
        // ordinary NotEngaged no-op.

        // A timeline restored by a console verb moves the authority outside a step, so the frame's values are copied again.
        services.GetRequiredService<WorldReplayTape>().TimelineRestored += presentation.Collect;
        services.GetRequiredService<WorldReplayTape>().TimelineRestored += () => {
            for (var slot = 0; (slot < WorldSeatBindings.SeatCount); slot++) {
                if (
                    (seatRouter.TryRoute(slot: slot) is { } route) &&
                    route.Endpoint.ClockOwnedHere &&
                    (route.Endpoint.Identity == WorldInstanceHost.BootInstanceName)
                ) {
                    _ = seatRouter.CompareExchangeEntity(
                        slot,
                        route,
                        route.Entity,
                        out _
                    );
                }
            }
        };

        // The loader's rule/state proof remains valid for its exact unchanged document. Host vocabulary does not:
        // complete that phase now that command services and every neighbour transport are available.
        var worldSource = services.GetRequiredService<WorldDefinitionSource>();

        // The adjacency proof's neighbour resolver, composed from every transport this boot can reach: a
        // file-backed read beside the currently-loaded document (WorldFileNeighbourResolver — the ONLY resolver a
        // local-only boot, with no --storage-config-file, ever has) tried first, then
        // the cloud-backed WorldStorageNeighbourResolver when cloud storage is wired. The file resolver reads
        // worldSource.SourcePath fresh on every call rather than capturing the boot directory once, so it keeps
        // resolving correctly across a live world.load/reload that moves the tracked origin (see
        // WorldDefinitionSource.SourcePath's own remarks). WorldCompositeNeighbourResolver.Compose returns null only
        // when NEITHER transport is present, in which case an authored adjacency refuses by
        // name rather than passing unproven — unreachable, not this method's own choice.
        var fileNeighbours = new WorldFileNeighbourResolver(
            baseDirectory: () => WorldDocumentPaths.DirectoryOf(documentPath: worldSource.SourcePath),
            catalogFingerprint: machineCatalogFingerprint,
            catalog: machineCatalog
        );
        var storageNeighbours = services.GetRequiredService<WorldStorageSyncHandle>().Neighbours;
        var neighbours = WorldCompositeNeighbourResolver.Compose(
            fileNeighbours,
            storageNeighbours
        );

        var admission = worldSource.Admission;
        bool admitted;
        string vocabularyReason;

        if ((admission is not null) && admission.AppliesTo(definition: worldSource.Definition, machines: machineCatalog)) {
            admitted = WorldDefinitionValidator.TryCompleteAdmission(admission: admission, machines: machineCatalog, neighbours: neighbours, reason: out vocabularyReason);
        } else {
            admitted = WorldDefinitionValidator.TryValidate(worldSource.Definition, out vocabularyReason, neighbours, machineCatalog);
        }
        if (!admitted) {
            Console.Error.WriteLine(value: $"[world] definition refused once its command vocabulary composed: {vocabularyReason}");

            return false;
        }

        // The running server also carries the resolver, for the ONE live document-swap moment (world.load/reload/
        // reset) that gets it — see WorldServer.Neighbours' own remarks on why nothing else does.
        var server = services.GetRequiredService<WorldServer>();

        // The override gate reads a row's source from the same directory the rendering host compiles it against, in
        // every boot shape, so a headless and a rendered host accept the same pipeline commits.
        server.PipelineSources = new WorldPipelineSources(documentDirectory: WorldDocumentPaths.DirectoryOf(documentPath: services.GetRequiredService<WorldDefinitionSource>().SourcePath));
        if (!server.TryBindPipelineRows(reason: out var pipelineReason)) {
            Console.Error.WriteLine(value: $"[world] definition refused: {pipelineReason}");

            return false;
        }
        server.Neighbours = neighbours;
        server.RebuildNeighbours = candidatePath => WorldCompositeNeighbourResolver.Compose(
            new WorldFileNeighbourResolver(
                baseDirectory: () => WorldDocumentPaths.DirectoryOf(documentPath: candidatePath),
                catalogFingerprint: machineCatalogFingerprint,
                catalog: machineCatalog
            ),
            storageNeighbours
        );
        server.RebuildDocuments = services.GetRequiredService<IWorldDocumentSource>();

        // The boot authority's runtime adjacency source — unlike Neighbours (a load-time proof), this is
        // consulted every tick a body stands inside a derived overlap. Spawned authorities get
        // their own instance-bound sibling in WorldInstanceHost.TryStart. CORE (both boot shapes): contact resolution
        // needs it regardless of whether a window exists.
        server.Adjacencies = services.GetRequiredService<IWorldAdjacencySource>();

        // Seed the seats' context-family states off the boot census once, so a read-back that runs before the first
        // simulation tick reports the joined boot seats truthfully rather than the resolver's cold defaults (the
        // per-tick publish in WorldSimulation takes over from the first step).
        WorldSeatContextSync.Publish(
            seatBindings: services.GetRequiredService<WorldSeatBindings>(),
            roster: services.GetRequiredService<PlayerRoster>(),
            grants: services.GetRequiredService<WorldServer>().Grants,
            anchor: services.GetRequiredService<WorldPerceptionAnchor>(),
            activeLayout: services.GetRequiredService<Puck.World.Client.WorldViewComposer>().ActiveLayoutName,
            screens: services.GetRequiredService<WorldServer>().Definition.Screens
        );

        // Close the lever path here, where both halves are resolvable in EVERY shape: an accepted lever reaches the
        // client, which either applies it (presentation composed) or drops it per WorldClient's own documented
        // headless contract.
        services.GetRequiredService<WorldClient>().AttachSessionLevers(levers: services.GetRequiredService<WorldSessionLeverSink>());


        // The echo fan-out's halves — resolved ONCE so the tap closure below never queries the container per-echo.
        // toasts are presentation-only (AddWorldPresentation registers it); the stable
        // terminal-session proxy exists in both shapes and mirrors edit outcomes when a windowed bank is attached.
        var toasts = services.GetService<OverlayToastStore>();
        var graphHost = services.GetService<WorldViewGraphHost>();

        // A GPU shape resolves its device context here, before any presenter that creates objects on the device, so
        // the container, which disposes singletons in reverse creation order, releases every presenter before it.
        if (graphHost is not null) {
            _ = services.GetRequiredService<IGpuDeviceContext>();
        }

        var consoleSessions = services.GetRequiredService<TerminalConsoleSessions>();

        Action<string, bool> report = (message, refused) => {
            toasts?.Publish(isError: refused, message: message);
            consoleSessions.RecordAdministrativeEcho(message: message, refused: refused);
        };

        // What this run withholds reaches the person where a late refusal does, the console row and the toast, and
        // standard error, which is all a headless run has. The window's title carries the account's for the whole run. A
        // toast is held for seconds of presented time, which a window's start can spend before it shows a frame, so a
        // presenting run raises its toast behind the first one.
        var notices = services.GetRequiredService<WorldHostNotices>().Lines;

        foreach (var notice in notices) {
            consoleSessions.RecordAdministrativeEcho(message: notice, refused: true);
            Console.Error.WriteLine(value: notice);
        }
        if (notices.Count != 0) {
            void Raise() { foreach (var notice in notices) { toasts?.Publish(isError: true, message: notice); } }

            if (services.GetRequiredService<WorldHostSettings>().Headless) {
                Raise();
            } else {
                _ = services.GetRequiredService<WorldIterationClock>().FirstFrame.ContinueWith(continuationAction: _ => Raise(), scheduler: TaskScheduler.Default);
            }
        }

        services.GetRequiredService<WorldSourceWatch>().Report = report;
        // A session screen its authority refused tells the author why, once, in the same place a reload's refusal does.
        services.GetRequiredService<WorldScreenBinder>().Report = report;
        var consoleOutput = services.GetRequiredService<BufferedConsoleOutput>();

        // A bound value a presentation clamps into its field's domain reaches the same fan-out as a document reload's
        // diagnostic, and stderr, where a piped script reads it.
        var valueDomains = services.GetRequiredService<WorldValueDomainGuard>();

        valueDomains.Report = message => {
            report(arg1: message, arg2: true);
            consoleOutput.WriteErrorLine(value: message);
        };
        // A restored timeline is a state the held values of its world do not describe: that world's bindings start
        // fresh, through the state mirror the boot instance's presentation reads. Another world's are untouched.
        var restoredState = services.GetRequiredService<WorldClient>().StateMirror;

        services.GetRequiredService<WorldReplayTape>().TimelineRestored += () => valueDomains.Restart(mirror: restoredState);

        void ReportPresentationResult(CommandResult result) {
            // Only late settlements reach this callback; synchronous refusals are counted by Submit itself.
            if (result.IsError) { consoleRegistry.NoteDeferredRejection(); }
            toasts?.Publish(isError: result.IsError, message: result.Output);
            consoleSessions.RecordAdministrativeEcho(message: result.Output, refused: result.IsError);
            if (string.IsNullOrEmpty(value: result.Output)) { return; }
            if (result.IsError) { consoleOutput.WriteErrorLine(value: result.Output); } else { consoleOutput.WriteLine(value: result.Output); }
        }
        services.GetRequiredService<WorldCompareCapture>().Report = ReportPresentationResult;
        foreach (var inspection in services.GetServices<ICommandModule>().OfType<WorldInspectionCommandModule>()) {
            inspection.Report = ReportPresentationResult;
        }
        var audioDirector = services.GetRequiredService<WorldAudioDirector>();
        var definitionSource = services.GetRequiredService<WorldDefinitionSource>();
        var sourceWatch = services.GetRequiredService<WorldSourceWatch>();
        var editorSeats = services.GetRequiredService<WorldEditorSeats>();
        var deferredVerbAnswers = WorldDeferredVerbAnswers.Attach(
            echoes: services.GetRequiredService<WorldDeferredVerbEchoes>(),
            registry: consoleRegistry
        );
        var scheduleRunner = services.GetRequiredService<WorldTestRun>();

        // Every other row answers the console lines registered on it (its console link names the row,
        // WorldInstanceHost.ConsoleRows), as the boot row's echo tap below answers the boot row's: the rows the host
        // composed before this wiring ran (the destinations the boot world's frames show), and each it admits later.
        var instances = services.GetRequiredService<WorldInstanceHost>();

        void TapRow(WorldInstance row) {
            if (!WorldDefinitionLoader.IsBootInstance(name: row.Name)) { row.Server.EchoTap += echo => deferredVerbAnswers.Answer(echo: in echo, row: row.Name); }
        }
        foreach (var name in instances.Names) {
            if (instances.TryGet(instance: out var row, name: name) && (row is not null)) { TapRow(row: row); }
        }
        instances.Admitted += TapRow;

        // The boot row is admitted by the time this runs, so a sibling world the armed document declares can start
        // beside it before the first step.
        if (armSchedule) {
            scheduleRunner.ArmInstances();
        }
        services.GetRequiredService<WorldServer>().EchoTap = echo => {
            // A scheduled command's own mutation verdict arrives here and nowhere else, so a test world that
            // schedules a command the world must refuse has that refusal recorded in the schedule manifest.
            if ((echo.ConnectionId == SubmissionEnvelope.LocalConnectionId) ||
                ((echo.ConnectionId == SubmissionEnvelope.ScopedReplayConnectionId) && echo.Rejected)) {
                scheduleRunner.NoteEcho(
                    message: echo.Message,
                    rejected: echo.Rejected
                );
            }

            // The per-verb half of a rebuild verdict: a rebuild verb registered its minted correlation at
            // submit, so a LOCAL submission's verdict prints an accountable "[<verb>: …]" line beside the
            // verb-agnostic "[world.mutation …]" narration — stderr on rejection (alongside "[world.mutation
            // rejected: …]"), stdout on acceptance (the verb's own confirmation, distinct from the narration's
            // "[world.mutation: …]" stderr line), so a script can account either verdict under the verb it submitted
            // rather than only the reason it was refused.
            // The same verdict settles the submitting line, for a session that reports settled results, and a
            // refusal is counted so `wire.errors` reports it like a synchronous one, in every boot shape.
            deferredVerbAnswers.Answer(
                echo: in echo,
                row: WorldInstanceHost.BootInstanceName
            );
            if (echo.Kind == WorldEditEchoKind.Rebuild) {
                sourceWatch.NoteResult(result: (echo.Rejected ? CommandResult.Error(output: echo.Message) : CommandResult.None));
            }

            // world.load/world.reload move what the console considers "the current origin" — but only once the
            // SERVER's own echo confirms the rebuild actually applied (this tap fires from the tick boundary, after
            // every gate — authority, dirty-guard, validation, capacity, solids — has already passed), never eagerly
            // at submit time, when the rebuild might still be refused. world.reset never reaches here with a
            // RebuildOrigin (it targets the base without moving it), so SourcePath is correctly left untouched, and
            // only a file origin is a path the console can save to or re-read.
            if (
                !echo.Rejected &&
                (echo.Kind == WorldEditEchoKind.Rebuild) &&
                (echo.RebuildOrigin is WorldRebuildOrigin.File { Path: var origin })
            ) {
                definitionSource.SourcePath = origin;
                // The rendering host resolves views.graphs sources against this same moved directory from here
                // on — presentation-only, so a headless boot has no runtime to rebase.
                graphHost?.Rebase(documentDirectory: WorldDocumentPaths.DirectoryOf(documentPath: origin));
            }

            // An addon's applied edit is the guest's ordinary output, which a world may write every few ticks: it reaches
            // the console narration below, never a toast or a cue. Its refusals still toast.
            var addonApplied = (
                !echo.Rejected &&
                (echo.Mutation?.Principal.Kind == PrincipalKind.Addon)
            );
            // A scoped replay's input acts as the seat that recorded it while no seat typed it: an applied one is
            // not narrated by the server and reaches no toast, console row or cue. Its refusals still do.
            var scopedApplied = (
                !echo.Rejected &&
                (echo.ConnectionId == SubmissionEnvelope.ScopedReplayConnectionId)
            );

            // The toast narrates what a player's own act caused; an operator's act reports through the console row
            // below and the log (WorldToastPolicy).
            if (WorldToastPolicy.Narrates(echo: in echo)) {
                toasts?.Publish(
                    message: echo.Message,
                    isError: echo.Rejected
                );
            }
            // The chip wraps but is still bounded; the panel row is the FULL text (up to its 120-column width), so a
            // capacity reason too long for the toast stays readable where the operator is already looking.
            if (!scopedApplied) {
                consoleSessions.RecordAdministrativeEcho(
                    message: echo.Message,
                    refused: echo.Rejected
                );
            }

            // THE EDIT-ECHO CUE LANE: the same outcome fires its cue token — capability
            // denials as grant.denied, other rejections as mutation.rejected, applied edits as mutation.applied AT
            // the changed row's authored position where the mutation payload carries one. The audio director is
            // CORE, so this runs unconditionally; a headless boot's cues simply accumulate in a queue no device pump
            // ever drains (WorldAudioRenderService is presentation-only).
            if (echo.Denied) {
                audioDirector.SubmitCue(
                    eventToken: WorldAudioCue.GrantDenied,
                    site: null
                );
            } else if (
                (echo.Kind != WorldEditEchoKind.GrantTable) &&
                !addonApplied &&
                !scopedApplied
            ) {
                audioDirector.SubmitCue(
                    eventToken: (echo.Rejected
                    ? WorldAudioCue.MutationRejected
                    : WorldAudioCue.MutationApplied),
                    site: WorldAudioDirector.MutationSite(mutation: echo.Mutation)
                );
            }
        };

        // THE SAVE-EFFECT TAP: a world rule's 'save' effect performs engine I/O directly rather than composing a
        // WorldMutation (see WorldEffect.Save's remarks for why), so WorldServer cannot run it through the ordinary
        // mutation pipeline — and cannot compose the snapshot itself either: Puck.World.Server references no rendering
        // or input, and the lever half of the world.save fold needs the live render levers, audio director, and pacing
        // control, all composition-root state. The server captures the authority half where the rule fires
        // (WorldSaveCapture) and this closure runs when its outbox collects, on the host loop: it folds the levers into
        // the IDENTICAL snapshot (WorldSaveSnapshot) WorldMutationCommandModule's own 'world.save' verb writes, writes
        // the world's own loaded file (never an authored path — see the effect's remarks on why), and on success
        // compacts the journal through the entries the capture saw.
        // A write failure (disk full, the target's directory gone, a read-only file) is caught and narrated on
        // stderr by name; the firing tick is not rolled back, because nothing durable in it depended on the save
        // succeeding.
        var worldServer = services.GetRequiredService<WorldServer>();
        var renderSettings = services.GetRequiredService<WorldRenderSettings>();
        var pacing = services.GetRequiredService<PresentPacingControl>();
        var bindingBarVisibility = services.GetRequiredService<WorldBindingBarVisibility>();

        services.GetRequiredService<WorldClient>().PresentCues = audioDirector.PresentLocalCues;

        worldServer.SaveEffectTap = capture => {
            var target = definitionSource.SourcePath;

            try {
                var snapshot = WorldSaveSnapshot.Fold(
                    audio: audioDirector,
                    authority: capture.Snapshot,
                    bindingBar: bindingBarVisibility,
                    pacing: pacing,
                    render: renderSettings
                );

                var saved = WorldSaveSnapshot.TryWrite(snapshot, target, definitionSource, () => capture.CompactSaved(), machineCatalog,
                    machineCatalogFingerprint, out var result);
                Console.Error.WriteLine(saved ? $"[world.rule: save effect -> {result}]" : $"[world.rule: save effect refused — {result}]");
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException or System.Text.Json.JsonException)) {
                Console.Error.WriteLine(value: $"[world.rule: save effect refused — could not write {target} ({exception.Message.ReplaceLineEndings(replacementText: " ")})]");
            }
        };

        // A capture still owed a frame as the run ends, a scheduled row's or a world.screenshot's, is refused by name by
        // the host loop (IFixedStepSimulation.SettleOwedFrames, WorldCaptureScheduler.Drain) before it disposes the
        // render root, while the chain that would have served it is still alive.
        // THE SCHEDULE DRAIN, every boot shape: a run that ended before its export tick must leave a manifest
        // saying where it got to rather than an empty directory a reader cannot tell from a crash.
        services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped.Register(callback: scheduleRunner.Drain);
        // A route world.benchmark is playing when the World shuts down ends as `stop` ends it, with its partial report.
        foreach (var benchmark in services.GetServices<ICommandModule>().OfType<WorldBenchmarkCommandModule>()) {
            _ = services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped.Register(callback: benchmark.Shutdown);
        }

        // THE RENDER-CAPACITY PRE-FLIGHT, every boot shape: the boot scene counted on the CPU (WorldSceneEnvelope) — the
        // boot document's own rows, the stamp pool, the avatar catalog and one reservation per adjacency band — so a
        // world whose scene cannot fit an engine ceiling refuses by name, headless or windowed, before any hosted
        // service starts. The same count admits every later render-relevant mutation (WorldRenderEnvelope).
        var scene = services.GetRequiredService<WorldSceneEnvelope>();

        Console.Error.WriteLine(value: scene.Describe());

        if (scene.Boot.Cost.Exceeds() is { } exceeded) {
            Console.Error.WriteLine(value: $"[world] definition refused: the composed render scene's {exceeded}. Author fewer placements, screens or adjacency edges.");

            return false;
        }

        _ = services.GetRequiredService<WorldRenderEnvelope>().Configure(measure: candidate => scene.Measure(candidate: candidate).Cost);

        try {
            // The default render graph plans here too, off the GPU, so a views.post config its package's schema does not
            // bind is refused by name before the renderer is built.
            _ = services.GetService<WorldRootGraph>();
        } catch (WorldRenderCapacityRefusedException refusal) {
            Console.Error.WriteLine(value: $"[world] definition refused: {refusal.Message}");

            return false;
        } catch (WorldRootGraphRefusedException refusal) {
            Console.Error.WriteLine(value: $"[world] definition refused: {refusal.Message}");

            return false;
        }

        // The document-composition read-back, stated once beside the other origin lines: how many basis-and-imports
        // merges this boot performed, how many reaches it answered from a document it had already composed, and what
        // the images it is holding cost. A shard boot is the shape this counts for — its own basis, its four
        // adjacency neighbours and every derived corner all name the same island document, and the shared figure is
        // what says so out loud instead of leaving it to a wall-clock reading of the boot. world.status answers the
        // same four numbers on demand.
        Console.Error.WriteLine(value: $"[world.documents] {WorldBootWork.Current.Read(kind: WorldBootWork.Compositions)} composed, {WorldBootWork.Current.Read(kind: WorldBootWork.CompositionsShared)} shared, {WorldDefinitionFileSource.ComposedDocumentsHeld} held ({WorldDefinitionFileSource.ComposedDocumentBytes} bytes)");

        return true;
    }
}
