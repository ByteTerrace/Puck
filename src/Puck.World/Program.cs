using Puck.Commands;
using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Assets;
using Puck.Hosting;
using Puck.Launcher;
using Puck.World;
using Puck.World.Machines;

// Narration, boot lines and every other write through Console.Out and Console.Error carry engine text with non-ASCII
// characters (the em dash before a transfer's arrival pose, the degree sign in body.where). Without this the host
// encodes those streams through the machine's console code page, which turns an em dash into '-' and a degree sign into
// a byte that is not UTF-8, while the command echoes beside them are UTF-8, so the run's output differs by machine.
// The setter suppresses the byte-order mark. A test batch's boots share it.
Console.OutputEncoding = System.Text.Encoding.UTF8;
// The boot's report (world.iteration's boot line) times its phases from these marks: here the runtime has started.
ProcessClock.Mark(name: "main");
// An installed World registers as a holder of its version before it loads anything else, so pruning never removes it.
if (!Puck.Confinement.InstallRegistration.TryRegisterProcess(refusal: out var installRefusal)) {
    Console.Error.WriteLine(value: installRefusal);
    return 2;
}
// The world document's serializer metadata configures beside the boot's composition and compilation rather than
// ahead of its first parse; a test batch's later boots find it configured.
_ = WorldJsonContext.StartPreparing();
// Under `dotnet watch`, each edit the runtime applies says what it changed; the caches it invalidated derive again on
// their next read (CodeRevision). An edit the runtime refuses never reaches here: dotnet watch rebuilds and reboots.
CodeRevision.Applied += static types => Console.Error.WriteLine(value: $"[world.hot-reload] applied revision {CodeRevision.Current}: {((types is null) ? "the runtime named no types" : string.Join(separator: ", ", values: types.Take(count: 8).Select(selector: static type => type.FullName)))}{(((types?.Length ?? 0) > 8) ? $" and {(types!.Length - 8)} more" : "")}; derived presentation and camera rigs rebuild on the next frame");
// A test worker runs one batch of scenarios (`--test-batch <legs.json>`) and exits.
if ((args.Length >= 3) && (args[0] == "--devices") && (args[1] == "none") && WorldTestWorker.IsWorkerFlag(argument: args[2])) {
    var batchHost = new WorldTestHost();

    Task<int> Boot(string[] arguments, string? script) => RunWorldAsync(args: arguments, batchHost: batchHost, script: script);

    return ((args.Length == 4) ? await WorldTestBatch.RunAsync(path: args[3], host: batchHost, boot: Boot) : 2);
}
return await RunWorldAsync(args: args, script: null);
static async Task<int> RunWorldAsync(string[] args, string? script, WorldTestHost? batchHost = null) {
    // Every line written through the console from here on is also held in a bounded ring that host.log reads, so an
    // Operator attachment reads what only this process's launcher otherwise sees. The tee lasts as long as this run, its
    // host included: a test batch's next scenario starts from the console this one found.
    using var consoleCapture = HostLog.CaptureConsole();
    var hostLog = consoleCapture.Log;
    // The run's state root, resolved from --state-dir once the command line parses.
    Puck.World.Server.WorldStateRoot? stateRoot = null;

    // The host CLI flags are a DEPLOYMENT OVERRIDE laid over the world document's presentation intent, so each is NULLABLE
    // with no DefaultValueFactory: absent means "the document decides" (WorldHostSettings.Resolve coalesces to the authored
    // host defaults). A DefaultValueFactory here would silently defeat the document on every unflagged run.
    var backendOption = new Option<string?>(name: "--backend") {
        DefaultValueFactory = static _ => null,
        Description = "Override the world's graphics backend: auto, directx, or vulkan. Absent uses the world document's host.backend. A --backend directx on a non-Direct3D-12 OS is an operator assertion and hard-exits (a document preference degrades to Vulkan loudly instead).",
    };
    var widthOption = new Option<int?>(name: "--width") {
        DefaultValueFactory = static _ => null,
        Description = "Override the window client width in pixels. Absent uses the world document's host.width.",
    };
    var heightOption = new Option<int?>(name: "--height") {
        DefaultValueFactory = static _ => null,
        Description = "Override the window client height in pixels. Absent uses the world document's host.height.",
    };
    var frameBarOption = new Option<string?>(name: "--frame-bar") {
        Arity = ArgumentArity.ZeroOrOne,
        DefaultValueFactory = static _ => null,
        Description = "Open the window at a device profile's frame bar (render.devices' frameBar): the size that device's frame time is judged at. With a name, that profile's, from the first frame; with no value, or auto, the profile the process runs under, which the opened device selects by the name it reports (world.device-profile), taken as that selection applies, a moment after the window opens. A named profile the world lacks, or one without a bar, refuses the boot; auto with no bar to take says so and keeps the window's size. Refuses beside --width or --height, and auto refuses a host with no window.",
    };
    var exitAfterSecondsOption = new Option<int?>(name: "--exit-after-seconds") {
        DefaultValueFactory = static _ => null,
        Description = "Override the auto-exit seconds; 0 or less runs until the window is closed. Absent uses the world document's host.exitAfterSeconds.",
    };
    var presentModeOption = new Option<string?>(name: "--present-mode") {
        DefaultValueFactory = static _ => null,
        Description = "Override the swapchain presentation algorithm: vsync, mailbox, immediate, or adaptive. Absent uses the world document's host.presentMode.",
    };
    var unboundedOption = new Option<bool>(name: "--unbounded-presentation") {
        Description = "Boot a window able to present unbounded: immediate presentation that begins paced, as a player's window is. world.unbounded on removes the present timer and the refresh wait while the World runs, so a reading of the frame's GPU work never sees the queue idle between frames, and a measured benchmark play does the same for its span. Requires a window with immediate presentation.",
    };
    var worldOption = new Option<string?>(name: "--world") {
        DefaultValueFactory = static _ => null,
        Description = "The world to boot: an asset package folder (or its manifest.json), whose puck.asset-package.v1 manifest names the entry document beside it; a .puck source compiled in memory; or a .world.json document (puck.world.definition.v1). A .puck source that declares several worlds boots its entry world (see --entry). A missing or invalid world FAILS the boot with a named reason and exit 1, and so does a local build's boot without --world: the engine has no default world. A player's build boots the world it was made for when none is named.",
    };
    var entryOption = new Option<string?>(name: "--entry") {
        DefaultValueFactory = static _ => null,
        Description = "The declared world a --world composition source boots, in place of the world it declares `entry world`. The whole composition is staged either way, so its borders stay real. A name the source does not declare, or a --world that is not a composition, refuses the boot by name.",
    };
    var recordingOption = new Option<string?>(name: "--recording") {
        DefaultValueFactory = static _ => null,
        Description = "The recording document (puck.recording.configuration.v1) the capture verbs use; a missing or invalid file falls back loudly to the baked default. Default: Assets/recordings/default.recording.json beside the executable.",
    };
    // Deployment configuration, like --authentication-config-file: a document travels, and a store's settings can carry
    // an account secret.
    var storageConfigFileOption = new Option<string?>(name: "--storage-config-file") {
        DefaultValueFactory = static _ => null,
        Description = "The per-user cloud store: an installed storage provider's type and its settings (the silo document's store shape). With a resolved user identity it wires storage.push/storage.pull; storage.status echoes the store. Absent keeps the owned-world catalog local-only.",
    };
    var userIdOption = new Option<string?>(name: "--user-id") {
        DefaultValueFactory = static _ => null,
        Description = "The explicit storage user-id override (a user id Guid, the per-user container), overriding the world doc's storage.userId. Feeds the identity resolver's explicit-override source; storage.status reports the resolution.",
    };
    var stateDirOption = new Option<string?>(name: "--state-dir") {
        DefaultValueFactory = static _ => null,
        Description = "Override the on-disk state root (profile catalog, replays). Compiled worlds and compiles are per-user caches every boot shares. Absent uses the world subdirectory of the per-user Puck directory (%LOCALAPPDATA%/Puck/world on Windows). A developer/deployment override: parallel verification runs and multiple hosts on one machine each need their own root.",
    };
    var cacheDirOption = new Option<string?>(name: "--cache-dir") {
        DefaultValueFactory = static _ => null,
        Description = "Override the root of the device caches (held compiles, compiled worlds, baked meshes, shader bytecode, driver pipelines), each a subdirectory of it. Absent uses the per-user Puck directory (%LOCALAPPDATA%/Puck on Windows). A developer/deployment override, the --state-dir pattern: an empty root boots as a machine's first boot does, baking every mesh and compiling every shader its deployed kernels do not carry. The driver's own shader cache stays outside it.",
    };
    var meshCacheOption = new Option<Puck.SdfVm.SdfMeshCachePolicy?>(name: "--mesh-cache") {
        Description = "What the boot does about a tier of a mesh its store lacks: demand bakes the tier the view asks; ladder also bakes every other tier of each mesh it draws, into the store alone, which is how a shipped cache is produced (world.wait bakes then waits for all of them); stored starts from the stored tiers: a mesh draws the nearest stored tier of its shape at once, and a tier the store lacks is counted and then baked under the detail budget as demand bakes it, so a shipped cache is a warm start. Absent is stored in a player's build and demand anywhere else. world.counters reads what a boot asked of its cache beyond a hit as sdf.mesh-cache.",
    };
    var captureDirOption = new Option<string?>(name: "--capture-dir") {
        DefaultValueFactory = static _ => null,
        Description = "Override the world document's captures.directory. A developer/deployment override, the --state-dir pattern: a cross-backend parity run needs the two legs' captures kept apart.",
    };
    var scheduleDirOption = new Option<string?>(name: "--schedule-dir") {
        DefaultValueFactory = static _ => null,
        Description = "Arms the world document's schedule section and names where the run writes its state export and submission manifest. Absent, a document carrying a schedule submits no row and writes no export, and the boot says so once: a published world travels, and a section that submits commands runs only where the operator asked for it.",
    };
    // A developer and qualification diagnostic, never world-authored: the validation of whichever backend the run hosts
    // on. A bare flag is the basic level, which `puck soak` passes (its profile's debugLayers) to the Worlds it starts;
    // `full` adds the GPU's own checks.
    var debugLayersOption = new Option<GpuValidation>(name: "--debug-layers") {
        Arity = ArgumentArity.ZeroOrOne,
        CustomParser = static result => WorldDiagnosticFlags.ParseValidation(
            error: result.AddError,
            token: ((result.Tokens.Count == 0) ? null : result.Tokens[0].Value)
        ),
        DefaultValueFactory = static _ => GpuValidation.Off,
        Description = "Create the GPU device with its backend's validation. A bare flag (or 'basic') is the API layer: [vulkan-debug] lines with synchronization validation on Vulkan, [d3d12-debug] lines and a teardown live-object report on Direct3D 12. 'full' adds GPU-based validation with state tracking and synchronized queue validation on Direct3D 12, GPU-assisted validation and best-practices checks (NVIDIA's included) on Vulkan, and makes pipeline creation and every frame much slower. Every level names the device's objects. On some Direct3D 12 configurations the layer makes device creation fail.",
    };
    // A device choice, never world-authored: WARP runs the Direct3D 12 host on the CPU, so a machine with no usable GPU
    // (a CI agent baking the mesh store) or one whose GPU another job holds boots the same frames, slowly.
    var softwareGpuOption = new Option<bool>(name: "--software-gpu") {
        Description = "Create the Direct3D 12 device on WARP, the software rasterizer, instead of a hardware adapter. Needs --backend directx.",
    };
    // A device choice, never world-authored: a withheld optional capability is left off the device even where it
    // reports it, so the path its kernel variant replaces runs, the comparison a capability-dependent variant is held to.
    var withholdGpuOption = new Option<string[]>(name: "--withhold-gpu") {
        AllowMultipleArgumentsPerToken = false,
        Arity = ArgumentArity.OneOrMore,
        DefaultValueFactory = static _ => [],
        Description = "Create the GPU device without an optional capability it reports, so the path that capability replaces runs instead: ray-query (inline ray queries and acceleration structures), mapped-buffers (buffers backed a chunk at a time, in place of contiguous ones that grow and shrink by replacement). Repeat it for several.",
    };

    withholdGpuOption.AcceptOnlyFromAmong(values: [.. GpuOptionalCapabilitiesSpelling.All]);
    // A developer diagnostic, never world-authored: a capture tool hooks the graphics API from inside the process, so it
    // loads before anything can create a device, and gpu.capture then captures the frames the operator asks for.
    var captureToolOption = new Option<string?>(name: "--capture-tool") {
        DefaultValueFactory = static _ => null,
        Description = "Load a GPU capture tool into the process before the device exists, so gpu.capture <path> [<frames>] captures the next frames: pix (PIX on Windows' WinPixGpuCapturer.dll, Direct3D 12 only) or renderdoc (RenderDoc's in-application API, either backend). Also names the device's objects. Refused when the tool is not installed.",
    };

    captureToolOption.AcceptOnlyFromAmong(values: [.. GpuCaptureTools.Names]);
    var pausedOption = new Option<bool>(name: "--paused") {
        Description = "Pause the boot instance before the host starts, so no simulation tick precedes an operator attachment. Resume with world.rate resume.",
    };
    var lockstepOption = new Option<bool>(name: "--lockstep") {
        Description = "Pin presentation clocks and interpolation to completed simulation ticks before the host starts, as world.lockstep on does. Lighting converges unless --budgeted-lighting is also supplied.",
    };
    var budgetedLightingOption = new Option<bool>(name: "--budgeted-lighting") {
        Description = "Keep the renderer's normal per-frame indirect-lighting budget when presentation is tick-locked, instead of synchronously converging its lighting each frame. Does not lower lighting quality.",
    };
    var exactBakeOption = new Option<bool>(name: "--exact-bake") {
        Description = "A measurement option: a held frame's mesh bake takes a batch only once no producer of its lattices is queued or running and every answer is consumed, so its batches do not depend on when answers arrive. Costs wall time.",
    };
    var unpacedOption = new Option<bool>(name: "--unpaced") {
        DefaultValueFactory = static _ => false,
        Description = "Advance a headless world on its fixed simulation tick grid without wall-clock pacing. Intended for an armed authored schedule or another offline run; refused for presented hosts.",
    };
    // A host choice, never world-authored: how many threads may run the engine's parallel partitions on this machine.
    var workersOption = new Option<int?>(name: "--workers") {
        CustomParser = static result => {
            if ((result.Tokens.Count == 1) && int.TryParse(s: result.Tokens[0].Value, provider: System.Globalization.CultureInfo.InvariantCulture, result: out var workers) && (workers >= 0)) {
                return workers;
            }
            result.AddError(errorMessage: "--workers must be 0 (the machine's logical processor count) or a positive thread count.");
            return null;
        },
        DefaultValueFactory = static _ => null,
        Description = "The threads that run the engine's parallel partitions, the frame thread included: 1 runs every partition on the frame thread, and 0 (the default) uses the machine's logical processor count. State is identical at every count; puck test --workers compares counts.",
    };

    // A DEVELOPER REFLECTION of the document's host.presentation field, not a separate product (the unification
    // contract): absent lets the document decide; a bare --headless (or --headless true) forces host.presentation=none
    // for this run only (no window, no GPU device, no swapchain, no audio device); --headless false forces windowed.
    var headlessOption = new Option<bool?>(name: "--headless") {
        Arity = ArgumentArity.ZeroOrOne,
        DefaultValueFactory = static _ => null,
        Description = "Override the world's boot shape: a bare flag (or 'true') boots headless (no window/GPU/swapchain/audio device — the authoritative server, console, and tape only); 'false' forces windowed. Absent uses the world document's host.presentation.",
    };
    // The person's own choice, never the document's: a document's host.listen is a request, which a boot without this
    // option reports and does not open (WorldFolderTrust.Listener).
    var listenOption = new Option<string?>(name: "--listen") {
        DefaultValueFactory = static _ => null,
        Description = "Listen for peers on this endpoint (an \"ip:port\" pair, e.g. 127.0.0.1:7777). Absent, no socket opens: a world that asks for one (host.listen) runs without it, and standard error says which endpoint to pass here to allow it.",
    };
    // NOT a host.* reflection — connecting is inherently this one run's initial transport target. It selects the
    // remote authority beneath the normal boot composition; rendering, commands, input, and routing remain unchanged.
    var connectOption = new Option<string?>(name: "--connect") {
        DefaultValueFactory = static _ => null,
        Description = "Boot into a remote authority (an \"ip:port\" pair) through the normal window/headless composition. --world supplies the initial definition until the authority's definition revision arrives.",
    };
    // The authority namespace of the world this run plays, named by the run rather than read from the document it boots,
    // so one document serves as a pair's authority and as its client. A --connect run plays the remote's world, so the
    // name is what the remote must prove at its handshake; any other run is the authority, so the name replaces the boot
    // document's host.authorityNamespace before its admission, and the run's identity and federation signing subject
    // follow it.
    var authorityNamespaceOption = new Option<string?>(name: "--authority-namespace") {
        DefaultValueFactory = static _ => null,
        Description = "The authority namespace of the world this run plays. With --connect, the namespace the remote must prove at its handshake; otherwise this run's own, in place of the --world document's host.authorityNamespace. Absent uses the namespace the --world document declares.",
    };
    var federationKeyFileOption = new Option<string?>(name: "--federation-key-file") {
        DefaultValueFactory = static _ => null,
        Description = "A deployment-secret file holding this authority's own PKCS8 ECDSA P-256 private key (raw DER bytes) — the SignsDirectly signing identity peers pin against this world's host.authority (or its \"boot\" instance identity when host.authority is absent). Absent disables federation while leaving ordinary admitted-peer listening available.",
    };
    // This run's own name in the federation, for a client of a world whose document names the authority it joins: the
    // document's host.authorityNamespace is that authority's, so a client booting the same document signs under its own.
    var federationSubjectOption = new Option<string?>(name: "--federation-subject") {
        DefaultValueFactory = static _ => null,
        Description = "The subject this world signs its federation claims under, which its admitted peers' rows name: its own namespace in the federation, never the authority's. Requires --federation-key-file. Absent uses the document's host.authorityNamespace, else the boot instance's name.",
    };
    // The remote authority's transport key, for a federation-keyed --connect run: the destination is then authenticated by
    // the key it listens with, as a signed-in player's connection is, rather than by a row this run's document must carry.
    var connectKeyOption = new Option<string?>(name: "--connect-key") {
        DefaultValueFactory = static _ => null,
        Description = "The lowercase SHA-256 fingerprint of the remote authority's transport key (the peer= value of its [world.listen: bound …] line). With --connect and --federation-key-file, the destination is authenticated by that key alone.",
    };
    var peerJitterMsOption = new Option<int?>(name: "--peer-jitter-ms") {
        CustomParser = static result => {
            if ((result.Tokens.Count == 1) && int.TryParse(s: result.Tokens[0].Value, provider: System.Globalization.CultureInfo.InvariantCulture, result: out var jitter) && (jitter >= 0) && (jitter <= 2000)) {
                return jitter;
            }
            result.AddError(errorMessage: "--peer-jitter-ms must be an integer from 0 to 2000.");
            return null;
        },
        DefaultValueFactory = static _ => null,
        Description = "Delay, bunch and jitter peer stream delivery by up to this many milliseconds (0..2000) on a deterministic schedule (see --peer-jitter-seed).",
    };
    var peerJitterSeedOption = new Option<ulong?>(name: "--peer-jitter-seed") {
        CustomParser = static result => {
            if ((result.Tokens.Count == 1) && ulong.TryParse(s: result.Tokens[0].Value, provider: System.Globalization.CultureInfo.InvariantCulture, result: out var seed)) {
                return seed;
            }
            result.AddError(errorMessage: "--peer-jitter-seed must be an unsigned 64-bit integer.");
            return null;
        },
        DefaultValueFactory = static _ => null,
        Description = "Deterministic seed for --peer-jitter-ms (default 1), so delayed and bunched peer delivery reproduces.",
    };
    var authenticationConfigFileOption = new Option<string?>(name: "--authentication-config-file") {
        Description = "The deployment's published sign-in configuration (type, settings and the authority's remoteKeyHash). Requires --connect: the run signs in through the installed provider, the authority's issuer vouches for a key this run generates and never stores, and the run joins under that vouched identity. Credentials never enter the world document.",
    };
    var issuerConfigFileOption = new Option<string?>(name: "--issuer-config-file") {
        Description = "Run an attestation issuer beside this listening authority (keyFile, signIn, subjectValiditySeconds): a client that signs in through the named provider gets its own key vouched for under the root key, and every world here trusts that root. Requires --federation-key-file.",
    };
    // AddSelfUpdate is always registered (channel/cacheRoot/checkInterval/keepVersions come from the world document's
    // update section — see WorldUpdateDefaults — and the trust anchor is the build-pinned constant below). This
    // narrows to the two facets a document must never author — the release-source directory and the trust anchor —
    // the same test/ops control-plane category as --federation-key-file. Absent, self-update stays wired but harmless:
    // the release source resolves to an empty directory and the trust anchor stays the refusing placeholder.
    var updateConfigFileOption = new Option<string?>(name: "--update-config-file") {
        DefaultValueFactory = static _ => null,
        Description = "A test/ops-only override for the release-source directory and the trust anchor (ReleaseSourceDirectory/TrustAnchor*) — see Puck.Launcher.Release.SelfUpdateConfigFile. Absent, self-update runs against an empty release source and the refusing build-time placeholder trust anchor.",
    };
    // Native code runs with this process's full rights, so only the person names where it loads from.
    var extensionsDirOption = new Option<string[]>(name: "--extensions-dir") {
        Arity = ArgumentArity.OneOrMore,
        DefaultValueFactory = static _ => [],
        Description = "A directory of native extensions to load, each as <name>/<name>.dll, in place of the ones beside this program and in the checkout it was built in. Repeat it for several. Neither the current directory nor a world's folder is ever searched.",
    };
    // Deployment authority, like the federation key and update trust configuration; never world-authored input.
    var extensionsConfigFileOption = new Option<string?>(name: "--extensions-config-file") {
        Description = "Host-approved service extension composition (puck.world.extensions.v1). Absent disables external services. The file selects installed provider types, bindings, grants, and state connections; it never loads executable code.",
    };
    // An operator's per-run opt-in, never world-authored: a document cannot open a control endpoint on whoever boots it.
    var controlOption = new Option<bool>(name: "--control") {
        DefaultValueFactory = static _ => false,
        Description = "Start the local trusted Operator control endpoint at boot, as a first console line `world.control start` would, and print its attachment file on standard error. `puck mcp operator` then attaches to this World. Absent, the endpoint stays closed until a console line starts it.",
    };
    // An OPERATOR's per-run choice, never world-authored (the --control pattern): a document cannot decide whose hardware a
    // run may read. Agents and automation boot with `none`, so the owner's pads, keyboard and mouse never drive their Worlds.
    var devicesOption = new Option<string>(name: "--devices") {
        DefaultValueFactory = static _ => "all",
        Description = "Which physical input devices this run opens: all (the default: every gamepad, and the keyboard and mouse the window receives) or none (no pad is opened or polled, and no OS key, text or pointer event reaches a seat; stdin, the console, player.signal, body.*, schedule rows and MCP drive the World exactly as before). Every World an agent boots passes none.",
    };

    devicesOption.AcceptOnlyFromAmong(values: ["all", "none"]);
    var allowCameraOption = new Option<bool>(name: "--allow-camera") {
        Description = "Allow this run to enumerate and open physical cameras for live image sources.",
    };
    var allowDesktopOption = new Option<bool>(name: "--allow-desktop-capture") {
        Description = "Allow this run to capture windows and whole monitors for live image sources.",
    };
    // A developer diagnostic, never world-authored: native heap misuse otherwise faults later, inside the allocator, on
    // whichever thread next allocates.
    var debugAllocatorOption = new Option<bool>(name: "--debug-allocator") {
        Description = "Guard every native block the engine allocates (GuardedAllocator): a double free, a write past a block's end, a free of a foreign pointer and a write into a freed block (held poisoned in a 1 GiB quarantine) end the process with [memory.guard] naming the block and the stack that freed it. Costs a stack walk per free.",
    };
    var launchCommand = new RootCommand(description: "Puck World") {
        allowCameraOption,
        allowDesktopOption,
        backendOption,
        debugAllocatorOption,
        connectOption,
        authorityNamespaceOption,
        controlOption,
        devicesOption,
        federationKeyFileOption,
        federationSubjectOption,
        connectKeyOption,
        peerJitterMsOption,
        peerJitterSeedOption,
        authenticationConfigFileOption,
        issuerConfigFileOption,
        captureDirOption,
        captureToolOption,
        debugLayersOption,
        softwareGpuOption,
        withholdGpuOption,
        scheduleDirOption,
        unpacedOption,
        workersOption,
        pausedOption,
        lockstepOption,
        budgetedLightingOption,
        exactBakeOption,
        exitAfterSecondsOption,
        frameBarOption,
        headlessOption,
        stateDirOption,
        cacheDirOption,
        meshCacheOption,
        heightOption,
        listenOption,
        presentModeOption,
        unboundedOption,
        recordingOption,
        storageConfigFileOption,
        updateConfigFileOption,
        extensionsConfigFileOption,
        extensionsDirOption,
        userIdOption,
        widthOption,
        worldOption,
        entryOption,
    };
    var parseResult = launchCommand.Parse(args);
    // Fail loudly on an unrecognized/invalid option (a typo, a bad value) rather than silently falling through to a live
    // window with defaults — checked BEFORE the --connect branch so a malformed flag refuses even a client-mode run.
    if (parseResult.Errors.Count > 0) {
        foreach (var error in parseResult.Errors) {
            Console.Error.WriteLine(value: error.Message);
        }

        return 1;
    }
    // Help, version, and parser directives are complete invocations. Normal boot has no parser action;
    // execute a selected action before touching configuration, persistence, networking, or presentation.
    if (parseResult.Action is not null) {
        return await parseResult.InvokeAsync();
    }
    // The engine names no world of its own: a boot runs the world it is handed, on the command line or by the player's build
    // it runs from, whose icon passes no arguments. A boot handed none ends here.
    var playerBuild = WorldPlayerBuild.OfProcess();

    if ((parseResult.GetValue(option: worldOption) ?? playerBuild.World) is not { Length: > 0 } worldPath) {
        Console.Error.WriteLine(value: "[world] definition refused: no --world. Puck.World boots the world it is handed: pass --world with an asset package folder (a folder whose manifest.json names its entry document), a .puck source, or a .world.json document.");

        return 1;
    }
    // Before anything owns storage: reading the platform's allocator installs it for the process
    // (Puck.Abstractions.Memory.ProcessAllocator), so storage that names no allocator is its too, and with the option
    // every native block the run owns carries the guard.
    var processAllocator = Puck.Memory.Allocator.Current;

    if (parseResult.GetValue(option: debugAllocatorOption)) {
        var guard = new Puck.Abstractions.Memory.GuardedAllocator(inner: processAllocator);

        Puck.Memory.Allocator.Current = guard;
        // The blocks still quarantined at exit are checked too; collection checks them sooner (host.memory collect).
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Console.Error.WriteLine(value: $"[memory.guard] exit: {guard.Verify()} quarantined native blocks unwritten since their free");
        Console.Error.WriteLine(value: "[memory.guard] native allocations are guarded: double frees, overruns and writes after free end the run");
    }
    // Before anything builds a state arena: its native columns, journal and scratch are charged to one account row. The
    // owner is play storage that cannot give way, so an arena's growth inside a write is counted and never refused.
    Puck.State.ArenaMemory.Account = Puck.Hosting.Jobs.MemoryAccount.Shared.CreateOwner(name: "state-arenas");
    var connectTarget = parseResult.GetValue(option: connectOption);
    var authorityNamespace = parseResult.GetValue(option: authorityNamespaceOption);

    if ((authorityNamespace is not null) && string.IsNullOrWhiteSpace(value: authorityNamespace)) {
        Console.Error.WriteLine(value: "[world.authority: --authority-namespace names the authority namespace of the world this run plays; it needs a value]");
        return 1;
    }
    var connectAuthority = ((connectTarget is not null) ? authorityNamespace : null);
    var connectKey = parseResult.GetValue(option: connectKeyOption);

    if ((connectKey is not null) && ((connectTarget is null) || (parseResult.GetValue(option: federationKeyFileOption) is null) || !Puck.Abstractions.ContentDigest.IsHex(text: connectKey) || !string.Equals(a: connectKey, b: connectKey.ToLowerInvariant(), comparisonType: StringComparison.Ordinal))) {
        Console.Error.WriteLine(value: "[world.authority: --connect-key names the remote authority's lowercase SHA-256 transport key fingerprint, and needs --connect and --federation-key-file]");
        return 1;
    }
    Puck.World.Server.WorldExtensionConfiguration? extensionsConfiguration = null;

    if (parseResult.GetValue(option: extensionsConfigFileOption) is { } extensionsPath) {
        try {
            if (connectTarget is not null) { throw new InvalidOperationException(message: "Service extensions require a local authority, not a remote client boot."); }
            extensionsConfiguration = Puck.World.Server.WorldExtensionConfiguration.Load(path: extensionsPath);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)) {
            Console.Error.WriteLine(value: $"[world.extensions: configuration refused: {exception.Message}]");
            return 1;
        }
    }
    // The per-user default is resolved here and nowhere else: every consumer below takes this root from the service
    // collection, so a host or fixture that composes World services carries its own.
    stateRoot = new Puck.World.Server.WorldStateRoot(path: (parseResult.GetValue(option: stateDirOption) ?? playerBuild.SavesDirectory));
    Console.Error.WriteLine(value: $"[run: {playerBuild.Description}; world {worldPath}; saves in {stateRoot.FullPath}{((parseResult.GetValue(option: stateDirOption) is null) ? string.Empty : " (--state-dir)")}]");
    // The device caches are per user rather than under the state root, since each holds a pure function of its inputs and
    // the build, never of a run's state. Their per-user defaults are named here and nowhere else, like the state root's.
    // A player's versions share their device caches in the install's data folder.
    var cacheRoot = (parseResult.GetValue(option: cacheDirOption) ?? playerBuild.CacheDirectory);
    var runsAsPlayer = playerBuild.IsPlayer;
    // A player's install keeps its bakes in its own data folder; --cache-dir names a store of its own.
    var installCaches = ((parseResult.GetValue(option: cacheDirOption) is null) ? playerBuild.InstallCaches : null);
    var meshes = Puck.Launcher.Release.PlayerBuildLayout.MeshDirectories(cacheRoot: cacheRoot, installCaches: installCaches, userMeshes: PuckUserDirectory.Resolve(name: "meshes"));

    Puck.Assets.DerivedBytes.DefaultDirectory = ((cacheRoot is null) ? null : Path.Join(path1: cacheRoot, path2: "derived"));
    PrepareCodeIdentities();
    var devices = Puck.Launcher.Release.PlayerBuildLayout.DeviceCacheDirectories(cacheRoot: cacheRoot,
        perUser: ((installCaches is null) ? null : name => Path.Join(path1: installCaches, path2: name)));
    var caches = new WorldCacheRoots(
        compilations: ((cacheRoot is null) ? PuckUserDirectory.Resolve(name: "compilations") : Path.Join(path1: cacheRoot, path2: "compilations")),
        compiledWorlds: ((cacheRoot is null) ? PuckUserDirectory.Resolve(name: "compiled-worlds") : Path.Join(path1: cacheRoot, path2: "compiled-worlds")),
        meshes: meshes.Writable,
        pipelines: devices.Pipelines,
        shaders: devices.Shaders
    ) {
        Glyphs = devices.Glyphs,
        // A player build shades with what its release prepared and compiles nothing on the device.
        CompilesShaders = !runsAsPlayer,
        PackageMeshes = meshes.Package,
        // A player's build starts from the meshes its channel shipped and bakes what they lack. A producer or a check
        // boot of a folder not yet marked complete names its policy.
        MeshPolicy = (parseResult.GetValue(option: meshCacheOption) ?? (runsAsPlayer ? Puck.SdfVm.SdfMeshCachePolicy.Stored : Puck.SdfVm.SdfMeshCachePolicy.Demand)),
    };
    // A world source compiles once across boots.
    Puck.World.Transpiler.WorldCompileSession.Shared.Persist(directory: caches.Compilations);
    // A reload's compile and recomposition never wait for what they hold to reach the disk.
    Puck.World.Transpiler.WorldCompileSession.Shared.DeferWrites();
    // Parse the nullable host CLI overrides at the boundary, keeping World's loud typo hard-exits for --backend / --present-
    // mode. A null override means "the document decides" (WorldHostSettings.Resolve coalesces to the authored defaults).
    WorldBackendPreference? backendOverride = null;

    if (parseResult.GetValue(option: backendOption) is { } backendName) {
        backendOverride = WorldBackendTokens.Parse(token: backendName);

        if (backendOverride is null) {
            Console.Error.WriteLine(value: $"--backend {WorldBackendTokens.Refusal(token: backendName)}.");

            return 1;
        }
    }
    if (parseResult.GetValue(option: softwareGpuOption) && (backendOverride != WorldBackendPreference.DirectX)) {
        Console.Error.WriteLine(value: "--software-gpu creates a WARP device, which only the Direct3D 12 host has; pass --backend directx with it.");

        return 1;
    }
    PresentMode? presentModeOverride = null;

    if (parseResult.GetValue(option: presentModeOption) is { } presentModeName) {
        presentModeOverride = presentModeName.ToUpperInvariant() switch {
            "VSYNC" => PresentMode.Vsync,
            "MAILBOX" => PresentMode.Mailbox,
            "IMMEDIATE" => PresentMode.Immediate,
            "ADAPTIVE" => PresentMode.Adaptive,
            _ => null,
        };

        if (presentModeOverride is null) {
            Console.Error.WriteLine(value: $"Unknown --present-mode '{presentModeName}'; expected vsync, mailbox, immediate, or adaptive.");

            return 1;
        }
    }
    // The --headless reflection, parsed at the boundary like --backend/--present-mode: null lets the document's
    // host.presentation decide; an explicit true/false overrides it for this run only.
    WorldHostPresentation? presentationOverride = (parseResult.GetValue(option: headlessOption) switch {
        true => WorldHostPresentation.None,
        false => WorldHostPresentation.Windowed,
        null => null,
    });
    // Compose the host's extensions before loading the world: composition and semantic validation must use the same
    // immutable machine catalog that runtime machine construction receives, including optional installed extensions.
    PuckExtensionSet extensions;
    WorldMachineCatalog machineCatalog;
    var namedExtensions = (parseResult.GetValue(option: extensionsDirOption) ?? []);

    if (namedExtensions.FirstOrDefault(predicate: static directory => !Directory.Exists(path: directory)) is { } absentExtensions) {
        Console.Error.WriteLine(value: $"--extensions-dir '{absentExtensions}' does not exist.");

        return 1;
    }
    try {
        extensions = WorldBootComposition.ComposeExtensions(directories: WorldFolderTrust.Process.ExtensionDirectories(named: namedExtensions));
        machineCatalog = WorldMachineCatalog.From(extensions: extensions);
    } catch (Exception error) when ((error is PuckExtensionException or ArgumentException)) {
        Console.Error.WriteLine(value: $"[world.extensions: refused: {error.Message}]");

        return 1;
    }
    var machineCatalogFingerprint = WorldBootComposition.MachineCatalogFingerprint(machineCatalog: machineCatalog);

    ProcessClock.Mark(name: "extensions");
    // The federation identity door — deny-by-default, mirroring --listen's own absent-means-closed posture: an
    // unconfigured authenticator refuses the federation dialect outright at WorldPeerHost's IsConfigured gate, leaving
    // ordinary admitted-peer listening (the interactive attestation door) untouched. A configured one signs
    // SignsDirectly claims under this run's own pinned key, naming this document's host.authority as the subject a
    // peer's own admission entries pin against; verification reads the CURRENT document's admission rows fresh on
    // every attempt, so a live world.reload/edit is honored the same way the interactive door already is.
    Puck.Networking.IAuthenticator authenticator = new Puck.World.Protocol.WorldAttestedAuthenticator();
    Puck.World.Server.WorldServer? admissionServer = null;
    string? connectionSubject = null;
    // Read before the world so an override it carries reaches the document before its one admission, never after. An
    // authority's run-named namespace is one: the server's identity and the federation signing subject below both read
    // the admitted document's host.authorityNamespace.
    Func<WorldDefinition, WorldDefinition>? bootOverrides = (((connectTarget is null) && (authorityNamespace is { } ownNamespace))
        ? definition => (definition with { HostRaw = definition.Host with { AuthorityNamespace = ownNamespace } })
        : null);

    if (parseResult.GetValue(option: authenticationConfigFileOption) is { } authenticationPath) {
        try {
            if (
                (connectTarget is null) ||
                (parseResult.GetValue(option: federationKeyFileOption) is not null)
            ) {
                throw new ArgumentException(message: "Connection authentication requires --connect and cannot be combined with --federation-key-file.");
            }
            if (!Puck.Networking.PeerEndpoint.TryParse(endpoint: out var issuerEndpoint, value: connectTarget)) {
                throw new ArgumentException(message: $"--connect '{connectTarget}' names no ip:port or host:port the issuer is reached at.");
            }
            // The desktop host runs on system time; the provider's token deadlines and the exchange's read it.
            var connection = Puck.World.Server.WorldConnectionAuthentication.Load(
                clock: TimeProvider.System,
                extensions: extensions,
                path: authenticationPath
            );
            var oracle = new Puck.World.Protocol.IssuedKeySigningOracle(
                issue: (key, ct) => Puck.World.Server.WorldIssuanceClient.Issue(
                    cancellationToken: ct,
                    clock: TimeProvider.System,
                    credential: connection.Credential,
                    endpoint: issuerEndpoint,
                    key: key,
                    remoteKeyHash: connection.RemoteKeyHash
                ),
                session: Guid.NewGuid(),
                validity: Puck.World.Protocol.WorldAttestedAuthenticator.MaximumClaimAge
            );
            var issued = oracle.Issue(cancellationToken: CancellationToken.None);

            authenticator = new Puck.World.Protocol.WorldAttestedAuthenticator(
                oracle: oracle,
                remoteKeyHash: connection.RemoteKeyHash
            );
            connectionSubject = oracle.AuthorityIdentity;
            Console.Error.WriteLine(value: $"[world.authentication: signed in as {connectionSubject}, vouched by the issuer at {connectTarget} until {DateTimeOffset.FromUnixTimeSeconds(seconds: issued.NotAfter):u}]");
            // A user's local authority is an instance namespace, not a published listening endpoint.
            bootOverrides = static definition => (definition with { HostRaw = definition.Host with { Authority = null, Listen = null } });
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)) {
            Console.Error.WriteLine(value: $"[world.authentication: configuration refused: {error.Message}]");
            return 1;
        }
    }
    Puck.Storage.ObjectStorageTarget? storageTarget = null;

    if (parseResult.GetValue(option: storageConfigFileOption) is { } storagePath) {
        try {
            storageTarget = Puck.World.Server.WorldConnectionAuthentication.LoadStorage(
                extensions: extensions,
                path: storagePath
            );
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or ArgumentException or PuckExtensionException or System.Text.Json.JsonException)) {
            Console.Error.WriteLine(value: $"[storage: configuration refused: {error.Message}]");
            return 1;
        }
    }
    // The world definition (see WorldDefinition) — the --world package, source or document, loaded / schema-checked /
    // validated (see WorldDefinitionLoader). LOADED BEFORE the window/launcher/presentation registrations because those
    // read their values from the resolved host section. Read by DI from the roster, population, frame source, render
    // settings, and the world.quality verb; the resolved source is registered so world.save knows its default target. Any
    // path that will not load ends the boot here — a typo must never quietly run a different world.
    var bootReads = new CompileInputLog();
    WorldDefinitionSource worldSource;
    string worldFailure;

    using (CompileInputs.Record(log: bootReads)) {
        if (!PuckWorldLoader.TryResolveWorld(
            preview: (batchHost is not null),
            caches: caches,
            entry: parseResult.GetValue(option: entryOption),
            worldPath: worldPath,
            failure: out worldFailure,
            source: out worldSource,
            catalogFingerprint: machineCatalogFingerprint,
            catalog: machineCatalog,
            overrides: bootOverrides
        )) {
            Console.Error.WriteLine(value: worldFailure);

            return 1;
        }
    }
    ProcessClock.Mark(name: "world");
    using var compositionWorkspace = worldSource.Staging;

    if ((batchHost is null) && (connectTarget is null)) {
        try {
            LocalWorldMigration.RemoveRetiredPrivateDrawFiles(state: stateRoot);
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) {
            Console.Error.WriteLine(value: $"[world] LocalWorldMigrationRefused: {error.Message}");
            return 1;
        }
    }
    Puck.World.Server.WorldAttestationIssuer? issuer = null;

    if (parseResult.GetValue(option: issuerConfigFileOption) is { } issuerPath) {
        try {
            if (parseResult.GetValue(option: federationKeyFileOption) is null) {
                throw new ArgumentException(message: "--issuer-config-file requires --federation-key-file: an issuing authority signs as itself.");
            }
            if (!WorldJsonPayload.TryParse(
                error: out var issuerError,
                info: WorldJsonContext.Default.WorldIssuerConfiguration,
                json: File.ReadAllText(path: issuerPath),
                value: out var issuerConfiguration
            ) || !WorldSiloDefinitionValidator.TryValidateIssuer(issuer: issuerConfiguration!, reason: out issuerError)) {
                throw new ArgumentException(message: issuerError);
            }
            issuer = Puck.World.Server.WorldAttestationIssuer.Load(
                clock: TimeProvider.System,
                configuration: issuerConfiguration!,
                extensions: extensions
            );
            Console.Error.WriteLine(value: $"[world.issuer: vouching for '{issuerConfiguration!.SignIn.Type}' sign-ins under root {issuer.Domain}]");
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or ArgumentException or PuckExtensionException or System.Security.Cryptography.CryptographicException)) {
            Console.Error.WriteLine(value: $"[world.issuer: configuration refused: {error.Message}]");
            return 1;
        }
    }
    if (parseResult.GetValue(option: federationKeyFileOption) is { } federationKeyFile) {
        // The exact fallback WorldServer.AuthorityIdentity itself applies for the boot instance (host.authorityNamespace absent
        // means "colocated with the resolver", per its own doc comment) — reusing it here means authoring a signing key
        // never has to also change what every LOCAL entity in this world is addressed under.
        var federationSubject = ((parseResult.GetValue(option: federationSubjectOption) is { Length: > 0 } named)
            ? named
            : Puck.World.WorldDefinitionLoader.FederationSubject(definition: worldSource.Definition)
        );
        var clientSession = (((connectTarget is not null) && (parseResult.GetValue(option: listenOption) is null))
            ? Guid.NewGuid()
            : (Guid?)null
        );

        try {
            var pkcs8 = File.ReadAllBytes(path: Path.GetFullPath(path: federationKeyFile));
            // The one key-import path in the tree: refuses trailing bytes and any curve other than the one the signing
            // algorithm names, so a wrong key file fails here by name rather than at the first signed claim.
            var key = Puck.Attestation.AttestationKeys.ImportPkcs8PrivateKey(
                algorithm: Puck.Attestation.AttestationAlgorithms.EcdsaP256Sha256,
                pkcs8: pkcs8
            );
            var oracle = new Puck.World.Protocol.LocalKeySigningOracle(
                key: key,
                session: clientSession,
                subject: federationSubject,
                validity: Puck.World.Protocol.WorldAttestedAuthenticator.MaximumClaimAge
            );

            if (clientSession is not null) {
                connectionSubject = oracle.AuthorityIdentity;
            }
            Console.Error.WriteLine(value: $"[world.federation: authority={oracle.AuthorityIdentity} domain={oracle.Domain} publicKey={Convert.ToBase64String(inArray: oracle.PublicKeySubjectPublicKeyInfo)}]");
            authenticator = new Puck.World.Protocol.WorldAttestedAuthenticator(
                oracle: oracle,
                remoteKeyHash: connectKey,
                // Read on network threads while a tick runs, so it reads the policy the last install published. An
                // issuer's root is trusted beside the document's own key-bearing rows.
                trustEntries: () => {
                    var policy = ((admissionServer is { } trusted) ? trusted.AdmissionPolicy : worldSource.Definition.Admission);

                    return ((issuer is { } vouching) ? vouching.Trust(policy: policy) : policy);
                }
            );
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or ArgumentException)) {
            Console.Error.WriteLine(value: $"--federation-key-file could not be read: {exception.Message}");

            return 1;
        }
    }
    // Resolve the effective host settings: the world doc's host defaults (absence coalesced to WorldHostDefaults.Absent —
    // no presentation; a world authors its windowed boot or inherits its basis's) overlaid by the nullable CLI flags.
    // Backend authority differs by source — a CLI
    // assertion the OS cannot satisfy hard-exits (World's current behavior), a document preference degrades to Vulkan loudly.
    var directXAvailable = OperatingSystem.IsWindowsVersionAtLeast(
        major: 10,
        minor: 0,
        build: 10240
    );
    // --frame-bar sizes the window from the device's own row, so the size a device is judged at is authored once.
    var widthOverride = parseResult.GetValue(option: widthOption);
    var heightOverride = parseResult.GetValue(option: heightOption);

    // A default makes the option's result implicit on every parse, so only a named --frame-bar counts. A profile named
    // sizes the window at boot. auto takes the frame bar of the profile the process runs under once its device has opened
    // and selected it (WorldDeviceProfileState.BootSettled, below), the one selection its table, memory bars and pacing
    // answer too: no name read before the device opens can stand in for the one the device reports.
    var frameBarFollowsDevice = false;

    if (parseResult.GetResult(option: frameBarOption) is { Implicit: false }) {
        if ((widthOverride is not null) || (heightOverride is not null)) {
            Console.Error.WriteLine(value: "--frame-bar sizes the window from the device profile; it refuses beside --width or --height.");

            return 1;
        }

        var request = (parseResult.GetValue(option: frameBarOption) ?? "auto");

        if (string.Equals(a: request, b: "auto", comparisonType: StringComparison.Ordinal)) {
            frameBarFollowsDevice = true;
        } else if (WorldDeviceProfiles.FrameBarOf(adapterName: null, refusal: out var refusal, render: worldSource.Definition.Render, request: request, selected: null) is not { FrameBar: { } bar } profile) {
            Console.Error.WriteLine(value: $"--frame-bar {request}: {refusal}.");

            return 1;
        } else {
            widthOverride = bar.Width;
            heightOverride = bar.Height;
            Console.Error.WriteLine(value: string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"[world.host] window {bar.Width}x{bar.Height}: the frame bar of the device profile '{profile.Name}', {bar.Hertz} Hz"));
        }
    }

    var hostSettings = WorldHostSettings.Resolve(
        defaults: worldSource.Definition.Host,
        directXAvailable: directXAvailable,
        backendOverride: backendOverride,
        widthOverride: widthOverride,
        heightOverride: heightOverride,
        exitAfterSecondsOverride: parseResult.GetValue(option: exitAfterSecondsOption),
        presentModeOverride: presentModeOverride,
        presentationOverride: presentationOverride,
        allowedListen: parseResult.GetValue(option: listenOption)
    );
    // A window opens on its wait screen (HostWaitScreen), whose glyphs are made while the services and the render root
    // compose, so they are ready when it opens.
    if (hostSettings.Presentation == WorldHostPresentation.Windowed) {
        _ = HostWaitGlyphs.Prepare();
    }
    if (parseResult.GetValue(option: unboundedOption)) {
        if (hostSettings.Headless || hostSettings.Offscreen || (presentModeOverride is not (null or PresentMode.Immediate))) {
            Console.Error.WriteLine(value: "--unbounded-presentation requires a window with immediate presentation.");
            return 1;
        }
        hostSettings = hostSettings with { PresentMode = PresentMode.Immediate, UnboundedCapable = true };
    }
    var unpaced = parseResult.GetValue(option: unpacedOption);

    if (frameBarFollowsDevice) {
        if (hostSettings.Presentation != WorldHostPresentation.Windowed) {
            Console.Error.WriteLine(value: "--frame-bar auto sizes a window once its device selects a profile; a host with no window names the profile (--frame-bar <profile>).");

            return 1;
        }
        // The window opens restored, at its first size, and takes the bar once the device selects the profile.
        hostSettings = hostSettings with { StartMaximized = false };
    }
    if (unpaced && !hostSettings.Headless) {
        Console.Error.WriteLine(value: "--unpaced requires a headless host (--headless true or host.presentation none).");

        return 1;
    }
    if ((widthOverride is <= 0 or > WorldHostDefaults.MaxDisplayExtent) || (heightOverride is <= 0 or > WorldHostDefaults.MaxDisplayExtent)) {
        Console.Error.WriteLine(value: $"[world.host: refused: --width and --height take 1..{WorldHostDefaults.MaxDisplayExtent} pixels]");

        return 1;
    }
    // --listen is validated nowhere else, so the endpoint is parsed here: one the peer host cannot parse refuses the boot
    // as configuration, before any host exists to bind it.
    if (
        (hostSettings.Listen is { } listenEndpoint) &&
        !System.Net.IPEndPoint.TryParse(
            result: out _,
            s: listenEndpoint
        )
    ) {
        Console.Error.WriteLine(value: $"[world.host: refused: listen endpoint '{listenEndpoint}' is not a parseable \"ip:port\" endpoint (a hostname is not accepted)]");

        return 1;
    }
    if (hostSettings.BackendUnsatisfiable) {
        Console.Error.WriteLine(value: LauncherHostRun.FormatUnsupported(
            label: "world",
            unavailable: new Puck.Abstractions.Gpu.GpuDeviceUnavailableException(
                backend: "directx",
                reason: "Direct3D 12 requires Windows 10 or newer; use --backend vulkan on this platform"
            )
        ));

        return LauncherHostRun.UnsupportedExitCode;
    }
    // A Windows build of one project ships Direct3D 12 bytecode alone (build/Shaders.targets), so a Vulkan host whose build
    // carries no SPIR-V refuses before it composes anything that reads a stage.
    if (
        !hostSettings.Headless &&
        !hostSettings.HostsOnDirectX &&
        !WorldBuildShaders.HasVulkan(directory: AppContext.BaseDirectory)
    ) {
        Console.Error.WriteLine(value: "[world.host: refused: this build carries no Vulkan SPIR-V; a Windows build of one project ships Direct3D 12 bytecode alone. Build with -p:PuckShaderSpirvEnabled=true (or build the solution) to run on Vulkan.]");

        return 1;
    }
    if (hostSettings.BackendDowngraded) {
        Console.Error.WriteLine(value: $"[world.host] backend \"{WorldBackendTokens.Token(backend: hostSettings.RequestedBackend)}\" is unavailable on this OS; hosting on Vulkan instead.");
    }
    // The capture tool loads here, after the backend is settled and before anything below can create a device.
    IGpuCaptureTool? captureTool = null;

    if (parseResult.GetValue(option: captureToolOption) is { } captureToolName) {
        var captureFailure = "a headless boot creates no device to capture";

        if (hostSettings.Headless || !GpuCaptureTools.TryLoad(
            directX: hostSettings.HostsOnDirectX,
            failure: out captureFailure,
            name: captureToolName,
            tool: out captureTool
        )) {
            Console.Error.WriteLine(value: $"[world.host: refused: --capture-tool {captureToolName}: {captureFailure}]");

            return 1;
        }

        Console.Error.WriteLine(value: $"{GpuFrameCapture.LinePrefix} {captureTool!.Name} loaded; gpu.capture <path> [<frames>] captures the next frames");
    }
    var physicalDevices = (parseResult.GetValue(option: devicesOption) != "none");

    if (!physicalDevices) {
        Console.Error.WriteLine(value: ((hostSettings.Presentation == WorldHostPresentation.Windowed)
            ? "[world.host] physical input devices are off (--devices none): no gamepad is opened, and no key, text or pointer event from the OS reaches a seat; scripted input still drives the World."
            : "[world.host] physical input devices are off (--devices none); this boot shape opens none either way."));
    }
    var workers = new Puck.Hosting.Jobs.JobWorkers(requested: (parseResult.GetValue(option: workersOption) ?? 0));

    if (parseResult.GetResult(option: workersOption) is { Implicit: false }) {
        Console.Error.WriteLine(value: $"[world.host] workers={workers.Count} (--workers {workers.Requested}){(workers.Serial ? "; every partition runs on the frame thread" : string.Empty)}");
    }
    var builder = Host.CreateApplicationBuilder(settings: new HostApplicationBuilderSettings {
        Args = args,
        ContentRootPath = WorldFolderTrust.Process.HostContentRoot,
    });
    // Standard output carries the console's read-back answers, which a script parses; every log line, whatever its level
    // and whichever thread writes it, goes to standard error beside the narration.
    builder.Logging.AddConsole(configure: static options => options.LogToStandardErrorThreshold = LogLevel.Trace);
    var services = builder.Services;

    services.AddSingleton(implementationInstance: hostLog);
    if (hostSettings.Presentation == WorldHostPresentation.Windowed) {
        // The recording graph (puck.recording.configuration.v1) — native capture for streaming/upload workflows, defined as data.
        // PRESENTATION-ONLY (AddWorldPresentation registers the encoder ladder/capture controller/verb module), but the
        // document resolution itself can fail-and-exit, so it stays here beside World's other --world/--recording
        // loaders. Skipped headless and offscreen: neither composes the capture verbs, so neither needs a valid
        // recordings asset.
        if (!RecordingDocumentLoader.TryResolve(
            explicitPath: parseResult.GetValue(option: recordingOption),
            source: out var recordingSource,
            failure: out var recordingFailure
        )) {
            Console.Error.WriteLine(value: recordingFailure);

            return 1;
        }

        services.AddSingleton(implementationInstance: recordingSource);
    }
    // A player's build bakes what its shipped caches lack on the play bar, degrading (a bake deferred, a coarser rung drawn
    // meanwhile) instead of drawing on headroom the player never offered. Anywhere else (a checkout, a player folder's own
    // baking boots) authoring draws on the machine's headroom.
    var playerBudget = (runsAsPlayer || (caches.MeshPolicy == Puck.SdfVm.SdfMeshCachePolicy.Stored));

    Puck.Hosting.Jobs.MemoryAccount.Shared.SetAuthoringOnPlayBar(onPlayBar: playerBudget);
    // Everything the boot resolved above becomes the one service collection its shape needs; the composition laws build
    // the same collection through the same method.
    services.AddWorldBoot(inputs: new WorldBootInputs(
        Authenticator: authenticator,
        Caches: caches,
        Extensions: extensions,
        HostSettings: hostSettings,
        MachineCatalog: machineCatalog,
        Source: worldSource,
        StateRoot: stateRoot
    ) {
        CaptureDirectory = parseResult.GetValue(option: captureDirOption),
        CaptureTool = captureTool,
        LiveCapture = new WorldFolderTrust.LiveCapture(
            Camera: parseResult.GetValue(option: allowCameraOption),
            Desktop: parseResult.GetValue(option: allowDesktopOption)
        ),
        ConnectAuthority = connectAuthority,
        ConnectEndpoint = connectTarget,
        ConnectionSubject = connectionSubject,
        Control = parseResult.GetValue(option: controlOption),
        PhysicalDevices = physicalDevices,
        // The parser hands a bare flag its default rather than its custom parser, so a present flag with no value is read
        // here as the basic level.
        Validation = ((parseResult.GetResult(option: debugLayersOption) is { Implicit: false, Tokens.Count: 0 })
            ? GpuValidation.Basic
            : parseResult.GetValue(option: debugLayersOption)),
        Software = parseResult.GetValue(option: softwareGpuOption),
        WithheldGpu = (parseResult.GetValue(option: withholdGpuOption) ?? []).Aggregate(seed: GpuOptionalCapabilities.None,
            func: static (withheld, name) => (GpuOptionalCapabilitiesSpelling.TryParse(capability: out var capability, name: name) ? withheld | capability : withheld)),
        ExtensionsConfiguration = extensionsConfiguration,
        FederationKeyFile = parseResult.GetValue(option: federationKeyFileOption),
        Issuer = issuer,
        PeerDelivery = new Puck.Networking.Peers.PeerDeliverySchedule(
            JitterMilliseconds: (parseResult.GetValue(option: peerJitterMsOption) ?? 0),
            Seed: (parseResult.GetValue(option: peerJitterSeedOption) ?? 1UL)
        ),
        ScheduleDirectory = parseResult.GetValue(option: scheduleDirOption),
        Scenario = (batchHost is not null),
        StorageTarget = storageTarget,
        StorageUserId = parseResult.GetValue(option: userIdOption),
        Unpaced = unpaced,
        Workers = workers,
    });
    // Self-update: channel/cacheRoot/checkInterval/keepVersions come from the world document's own update section
    // (WorldUpdateDefaults) — a deployment-facet field carrying no simulation-state weight, matching WorldHostDefaults'
    // own posture. The trust anchor is never a document field: a synced puck.world.definition.v1 a player's own storage
    // container could rewrite is not a trust anchor. A World running from an install follows the channel its install root
    // subscribes to (ChannelSubscription, written by the installer with the anchor it pinned) and installs into that root;
    // any other World keeps the refusing ReleaseTrustAnchor.Placeholder.
    var updateSection = worldSource.Definition.Update;
    var updateChannel = (updateSection?.Channel ?? "stable");
    var updateCacheRoot = Path.Combine(path1: stateRoot.PathOf(name: "updates"), path2: (updateSection?.CacheRoot ?? string.Empty));
    var updateCheckInterval = ((updateSection?.CheckIntervalSeconds is { } updateCheckSeconds)
        ? ((updateCheckSeconds > 0)
            ? TimeSpan.FromSeconds(value: updateCheckSeconds)
            : (TimeSpan?)null)
        : null
    );
    var releaseTrustAnchor = Puck.Launcher.Release.ReleaseTrustAnchor.Placeholder;
    Puck.Launcher.Release.IReleaseSource releaseSource = new Puck.Launcher.Release.DirectoryReleaseSource(root: Path.Combine(
        path1: updateCacheRoot,
        path2: "release-source"
    ));

    if (Puck.Launcher.Release.ChannelSubscription.ProcessInstallRoot() is { } installRoot) {
        if (Puck.Launcher.Release.ChannelSubscription.TryLoad(error: out var subscriptionError, installRoot: installRoot, subscription: out var subscription)) {
            releaseTrustAnchor = subscription!.TrustAnchor;
            releaseSource = subscription.ToReleaseSource(httpClient: Puck.Launcher.Release.HttpReleaseSource.SharedClient);
            updateCacheRoot = installRoot;
            updateChannel = subscription.Channel;
            // An installed release keeps itself up to date unless its world says otherwise (0 turns it off).
            if (updateSection?.CheckIntervalSeconds is null) { updateCheckInterval = Puck.Launcher.Release.AddSelfUpdateDefaults.CheckInterval; }
        } else if (subscriptionError is not null) {
            Console.Error.WriteLine(value: $"[update: the install's {Puck.Launcher.Release.ChannelSubscription.FileName} could not be read, so this World does not update: {subscriptionError}]");
        }
    }
    if (parseResult.GetValue(option: updateConfigFileOption) is { } updateConfigFile) {
        if (!Puck.Launcher.Release.SelfUpdateConfigFile.TryLoad(
            config: out var updateConfig,
            error: out var updateError,
            path: updateConfigFile
        )) {
            Console.Error.WriteLine(value: $"--update-config-file could not be read: {updateError}");

            return 1;
        }

        releaseTrustAnchor = updateConfig!.ToTrustAnchor();
        releaseSource = updateConfig.ToReleaseSource();
        updateCacheRoot = (updateConfig.CacheRoot ?? updateCacheRoot);
        updateChannel = (updateConfig.Channel ?? updateChannel);
    }
    // The version this process runs as is the version directory its registration holds: health is recorded for exactly
    // that install, and version monotonicity is judged from it. A process outside any install reports the compiled
    // assembly version; updates re-check the release record's current version under the install's transaction.
    var updateInstalledVersion = (Puck.Confinement.InstallRegistration.Process?.Version
        ?? (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0"));

    services.AddSelfUpdate(
        options: new Puck.Launcher.Release.UpdateOptions(
            App: "puck.world",
            CacheRoot: updateCacheRoot,
            Channel: updateChannel,
            CheckInterval: updateCheckInterval,
            InstalledVersion: updateInstalledVersion,
            KeepVersions: (updateSection?.KeepVersions ?? Puck.Launcher.Release.AddSelfUpdateDefaults.KeepVersions),
            TrustAnchor: releaseTrustAnchor
        ),
        releaseSource: releaseSource
    );
    var host = (batchHost?.Build(builder: builder) ?? builder.Build());

    ProcessClock.Mark(name: "services");
    // The Direct3D 12 device's bring-up (the driver's own, seconds on some adapters) needs no window, so it runs beside
    // the wiring and the render root's build rather than inside the presenter's activation, which waits for it if it is
    // still under way. The host's disposal waits for a bring-up under way (DirectXDeviceContext.Dispose takes its gate). A
    // failure here is named at once, and the presenter's activation tries the bring-up again and fails the boot if it
    // also fails.
    if (!hostSettings.Headless && hostSettings.HostsOnDirectX && (host.Services.GetService<IGpuDeviceContext>() is { } bootDevice)) {
        OpenDeviceEarly(device: bootDevice);
    }
    // The signing oracle is configured before DI exists; each fresh batch host binds its own live definition.
    admissionServer = host.Services.GetRequiredService<Puck.World.Server.WorldServer>();
    // The every-shape post-build wiring step: affordance install, the boot document's genuine binding-vocabulary
    // re-validation (WorldAffordances.Installed is only true from here on — see WorldPostBuildWiring.Install's remarks
    // for why the first validation at WorldDefinitionLoader.TryResolve above could not have caught this), the
    // lever-sink attachment, and the server's echo/cue taps, so wire.errors stays honest headless. Runs before the
    // host starts, so it observes the fully built container in either boot shape. A refused re-validation prints its
    // reason on stderr and fails the boot here, identically in both shapes, rather than starting a host whose own boot
    // document the real vocabulary would have refused.
    if (!WorldPostBuildWiring.Install(services: host.Services, armSchedule: (batchHost is null))) {
        host.Dispose();
        return 1;
    }
    // The shipped player reads its boot inputs from the package. Keep composition images
    // for source builds, where the watcher and incremental reloads reuse the layer index.
    if (runsAsPlayer) {
        Puck.World.Transpiler.WorldCompileSession.Shared.ReleaseBetweenLoads();
        Puck.World.WorldDefinitionFileSource.ForgetComposedDocuments();
    }
    // A large document can leave more free space inside managed segments than the entire
    // player reserve. Reclaim that space after loading and before the first frame or mesh
    // admission. A running World never has to compact in response to a frame's allocation.
    if (playerBudget && (GC.GetGCMemoryInfo().FragmentedBytes >= Puck.Hosting.Jobs.MemoryAccount.Shared.Headroom)) {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(generation: GC.MaxGeneration, mode: GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }
    ProcessClock.Mark(name: "wired");
    if ((connectTarget is null) && (hostSettings.Listen is null) && (batchHost is null) &&
        (parseResult.GetValue(option: scheduleDirOption) is null) &&
        worldSource.SourcePath.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".puck") &&
        admissionServer.Grants.IsOperator(principal: Principal.Console)) {
        var watch = host.Services.GetServices<ICommandModule>().OfType<WorldWatchCommandModule>().Single();

        Console.Error.WriteLine(value: watch.Start(principal: Principal.Console, bootReads: bootReads).Output);
    }
    var pacing = host.Services.GetRequiredService<PresentPacingControl>();

    if (frameBarFollowsDevice) {
        FollowDeviceFrameBar(profiles: host.Services.GetRequiredService<WorldDeviceProfileState>(), render: worldSource.Definition.Render, window: host.Services.GetRequiredService<HostWindowPlacement>());
    }
    if (parseResult.GetValue(option: lockstepOption)) { pacing.SetTickLocked(locked: true); }
    if (parseResult.GetValue(option: budgetedLightingOption)) { pacing.SetLightingConvergence(enabled: false); }
    Puck.SdfVm.SdfGpuWork.ExactDriveDefault = parseResult.GetValue(option: exactBakeOption);
    if (parseResult.GetValue(option: pausedOption) && !host.Services.GetRequiredService<WorldInstanceHost>().TryPause(name: WorldInstanceHost.BootInstanceName, reason: out var pauseReason)) {
        Console.Error.WriteLine(value: $"--paused refused: {pauseReason}");
        host.Dispose();
        return 1;
    }
    batchHost?.Initialize?.Invoke(host);
    // A rendering World compiles its own code in the background, so a first crossing or a first addon write runs compiled
    // code rather than stalling a frame on the JIT; a headless World has no frame to stall. It starts once the boot's first
    // frame is produced: loading every type of every Puck assembly takes the loader's locks the start's own first calls
    // take, and nothing before the first frame is a call it would have spared.
    if (hostSettings.Presentation != WorldHostPresentation.None) {
        _ = host.Services.GetRequiredService<WorldIterationClock>().FirstFrame.ContinueWith(
            continuationAction: static _ => WorldCodeWarmer.Start(entry: typeof(WorldCodeWarmer).Assembly, error: Console.Error),
            scheduler: TaskScheduler.Default
        );
    }
    if (runsAsPlayer && (batchHost is null)) {
        _ = WorldRunReport.Start(
            device: (hostSettings.Headless ? null : host.Services.GetService<IGpuDeviceContext>()),
            firstFrame: ((hostSettings.Presentation == WorldHostPresentation.None) ? new TaskCompletionSource().Task : host.Services.GetRequiredService<WorldIterationClock>().FirstFrame),
            // The world is drawn when the window's wait screen gives way to its image; a host with no window has none.
            worldDrawn: ((hostSettings.Presentation == WorldHostPresentation.Windowed) ? host.Services.GetRequiredService<HostWaitScreen>().WorldShown : new TaskCompletionSource().Task),
            frames: host.Services.GetService<HostFrameTimeline>(),
            output: Console.Error,
            stopping: host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping
        );
    }
    if (script is not null) {
        var commands = host.Services.GetRequiredService<TextCommandSource>();
        using var lines = new StringReader(s: script);

        while (lines.ReadLine() is { } line) {
            commands.Enqueue(line: line);
        }
    }
    ProcessClock.Mark(name: "start");
    return await LauncherHostRun.RunAsync(
        error: Console.Error,
        host: host,
        label: "world"
    );

}
// The code identities the world's load asks for first, the compiler's and the compiled world's, are worked out beside
// each other and beside the extensions' composition, before the host composes its job pool: after an edit to code they
// read, each walks its closure, and the walks share their images and names (CodeClosure.ModuleSet.Acquire) rather than
// running one after the other; a remembered identity is a few header reads.
[Puck.OffPool(reason: Puck.OffPoolReason.Io)]
static void PrepareCodeIdentities() {
    _ = Task.Run(action: Puck.World.Transpiler.WorldCompileSession.PrepareIdentity);
    _ = Task.Run(function: static () => CompiledWorldChunks.Standard.EngineBuild);
}
// Opens the device beside the wiring and the render root's build: the driver's own bring-up, seconds on some adapters.
[Puck.OffPool(reason: Puck.OffPoolReason.Io)]
static void OpenDeviceEarly(IGpuDeviceContext device) =>
    _ = Task.Run(action: () => {
        try {
            if (device.Open()) { ProcessClock.Mark(name: "device"); }
        } catch (ObjectDisposedException) {
            // The host ended before the bring-up began.
        } catch (Exception exception) {
            Console.Error.WriteLine(value: $"[world.host] the device's early bring-up failed, and the presenter tries again: {exception.GetType().Name}: {exception.Message}");
        }
    });
// --frame-bar auto: once the boot's device profile selection settles, where the window may be placed, the window takes
// the frame bar of the profile the process runs under, as world.window frame-bar auto takes it.
static void FollowDeviceFrameBar(WorldDeviceProfileState profiles, WorldRenderDefaults render, HostWindowPlacement window) =>
    profiles.BootSettled += selection => {
        if (!window.TryEnter(refusal: out var absence, window: out var placement)) {
            Console.Error.WriteLine(value: $"[world.host] --frame-bar auto: {absence}");

            return;
        }

        var sized = WorldWindowCommandModule.TrySizeToFrameBar(note: out var note, placement: placement, refusal: out var refusal, render: render, request: "auto", selection: selection);

        Console.Error.WriteLine(value: (sized switch {
            true => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"[world.host] window {placement.Placement.Width}x{placement.Placement.Height}: {note}"),
            false => $"[world.host] --frame-bar auto: the window refused the frame bar: {refusal}",
            null => $"[world.host] --frame-bar auto: {refusal}; the window keeps its size",
        }));
    };
