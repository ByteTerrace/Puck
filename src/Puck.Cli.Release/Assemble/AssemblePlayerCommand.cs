using System.CommandLine;
using System.Globalization;
using System.Text.Json.Nodes;
using Puck.Cli.Automation;
using Puck.Cli.Channel;
using Puck.Cli.Motion;
using Puck.World;

namespace Puck.Cli.Assemble;

/// <summary>One player folder to assemble.</summary>
/// <param name="Package">The world: a package folder, or a source or document inside one.</param>
/// <param name="Output">The player folder.</param>
/// <param name="Rid">The runtime it is for.</param>
/// <param name="From">The player folder this machine's runtime was assembled into from the same sources, which another
/// runtime takes its worlds and caches from; <see langword="null"/> for this machine's runtime.</param>
/// <param name="Extensions">The extension projects installed beside the engine.</param>
/// <param name="SignIn">The sign-in configuration shipped, or <see langword="null"/>.</param>
/// <param name="BackendNames">The backends whose caches are prewarmed, or none for every one this machine has.</param>
/// <param name="TargetNames">The devices the build is checked for, or none for the default one.</param>
/// <param name="Bake">Whether the baking boots run.</param>
/// <param name="BakeSeconds">Seconds a boot waits for its bakes at each place.</param>
/// <param name="BakePlaces">The places the boots stand at, the world's first spawn points; zero for all of them.</param>
/// <param name="WorldsOnly">Whether to stop after the worlds.</param>
/// <param name="Agility">Whether the Direct3D 12 Agility SDK ships.</param>
/// <param name="WaitSeconds">Seconds to wait for the heavy lease.</param>
public sealed record PlayerAssembly(string Package, string Output, string Rid, string? From, IReadOnlyList<string> Extensions, string? SignIn, IReadOnlyList<string> BackendNames, IReadOnlyList<string> TargetNames,
    bool Bake, int BakeSeconds, int BakePlaces, bool WorldsOnly, bool Agility, int WaitSeconds) {
    /// <summary>Creates the option that limits the places a baking boot stands at.</summary>
    /// <returns>The option.</returns>
    public static Option<int> BakePlacesOption() => CliOptions.Count(defaultValue: 0, description: "Stand the baking boots at only the world's first this many spawn points, where a start begins; a player's machine bakes what the others show. 0, every spawn point.", minimum: 0, name: "--bake-places");
    /// <summary>Gets this machine's runtime.</summary>
    public static string HostRid => System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;

    /// <summary>Returns the backend a platform's players draw with unless they say otherwise, the one whose baked meshes its
    /// release carries.</summary>
    /// <param name="rid">The platform.</param>
    /// <returns>The backend.</returns>
    public static WorldBackendPreference BackendOf(string rid) => (rid.StartsWith(comparisonType: StringComparison.Ordinal, value: "win") ? WorldBackendPreference.DirectX : WorldBackendPreference.Vulkan);
}
/// <summary><c>puck assemble player</c>: assembles the folder a consumer machine runs, a self-contained engine with a
/// world's compiled package beside it and every cache a player build may ship prewarmed, so the machine never builds
/// from source, compiles a cartridge or cold-bakes.</summary>
/// <remarks>The caches are filled by the published engine itself (its baking boots run with the folder's own cache
/// root), so every identity it derives is the one the consumer derives: the mesh store keys by the bake's code and
/// kernel bytecode, never by the adapter. One boot a backend fills the store under the engine's ladder policy
/// (<see cref="Puck.SdfVm.SdfMeshCachePolicy.Ladder"/>): every tier of every mesh it draws, at every place the world's
/// documents author, so the tiers a target's window size, distance or memory budget asks are all there, with no boot
/// per target and no list of tiers kept here. Each <c>--target</c> is then booted as a player's build boots
/// (<see cref="Puck.SdfVm.SdfMeshCachePolicy.Stored"/>), and the folder is complete when every such boot settles at
/// every place. A shipped cache is a warm start, never a precondition: a tier a check boot asked that the fill did not
/// produce is baked by that boot, as a player's machine bakes it, and is recorded and reported (each boot's
/// <c>tiersMissed</c> and <c>missed</c>), never a reason to refuse the folder. The driver's own pipeline cache is per
/// adapter and driver, so it is never shipped.</remarks>
public static class AssemblePlayerCommand {
    private const string Verb = "assemble player";
    // Written first as incomplete and last as complete; a rerun rebuilds only a folder that holds it.
    private const string MarkerName = Puck.Launcher.Release.PlayerBuildLayout.RecordName;
    private const string CacheName = Puck.Launcher.Release.PlayerBuildLayout.CacheDirectoryName;
    private const string LogsName = Puck.Launcher.Release.PlayerBuildLayout.LogsDirectoryName;
    private const string LauncherName = Puck.Launcher.Release.PlayerBuildLayout.LauncherDirectoryName;
    private const string SignInName = Puck.Launcher.Release.PlayerBuildLayout.SignInName;

    /// <summary>One baking boot: the device profile it applies (or the adapter's own, <c>auto</c>) and its window size.</summary>
    /// <param name="Profile">The world's <c>render.devices</c> profile name, or <c>auto</c>.</param>
    /// <param name="Width">The window width, in pixels.</param>
    /// <param name="Height">The window height, in pixels.</param>
    public sealed record BakeTarget(string Profile, int Width, int Height) {
        /// <summary>Parses <c>[profile@]WIDTHxHEIGHT</c>.</summary>
        /// <param name="text">The spelling.</param>
        /// <param name="target">The target, or <see langword="null"/>.</param>
        /// <returns><see langword="true"/> when the spelling is well formed.</returns>
        public static bool TryParse(string text, out BakeTarget? target) {
            target = null;
            var at = text.LastIndexOf(value: '@');
            var profile = ((at < 0) ? "auto" : text[..at]);
            var size = text[(at + 1)..].Split(separator: 'x');

            if ((profile.Length == 0) || (size.Length != 2) ||
                !int.TryParse(s: size[0], provider: CultureInfo.InvariantCulture, result: out var width) ||
                !int.TryParse(s: size[1], provider: CultureInfo.InvariantCulture, result: out var height) ||
                (width is < 1 or > 16384) || (height is < 1 or > 16384)) {
                return false;
            }
            target = new BakeTarget(Height: height, Profile: profile, Width: width);
            return true;
        }

        /// <inheritdoc/>
        public override string ToString() => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Profile}@{Width}x{Height}");
    }

    /// <summary>Creates the <c>assemble player</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() {
        var package = new Argument<string>(name: "package") { Description = "The world: an asset package folder such as worlds/official (its manifest names the entry), or a .puck source or .world.json document inside a package. The folder ships the packages the entry reads (the entry's own and every one it imports, bases on or references a file of), each whole, and no other package of its parent directory." };
        var output = CliOptions.Output(description: "The player folder, created if missing. A folder that already holds a player build (player.json) is rebuilt in place, keeping its cache/; any other non-empty folder is refused.", required: true);
        var extensions = new Option<string[]>(name: "--extension") { AllowMultipleArgumentsPerToken = true, Description = "An extension project to install beside the engine (extensions/<name>/), such as src/Puck.World.Azure for a hosted authority's sign-in. Repeatable." };
        var signIn = new Option<string?>(name: "--sign-in") { Description = $"The sign-in configuration the deployment this build is for publishes (its world-authentication.json): shipped in the folder as {SignInName}, which a player names to --authentication-config-file with --connect. The folder is refused unless an installed extension (--extension) or the engine provides the sign-in it names." };
        var backends = new Option<string[]>(name: "--backend") { AllowMultipleArgumentsPerToken = true, Description = "The backends whose caches are prewarmed, each baked in its own windowed boot: directx and vulkan. Omitted bakes both on Windows and vulkan elsewhere." };
        var targets = new Option<string[]>(name: "--target") { AllowMultipleArgumentsPerToken = true, Description = "A device the build is checked for: its profile and window size, [profile@]WIDTHxHEIGHT (rtx2060@1920x1080); a profile is a name of the world's render.devices, or auto for this adapter's own. Each is booted once per backend as a player's build boots. Repeatable; omitted checks auto@2560x1440." };
        var worldsOnly = new Option<bool>(name: "--worlds-only") { Description = "Stop after worlds/: compose the entry, compile and copy the packages it reads, and build no engine, launcher, cache or boot. The folder stays marked incomplete. It shows what a build ships in seconds, with no GPU and no publish." };
        var noBake = new Option<bool>(name: "--no-bake") { Description = "Skip the baking boots, which need a GPU: one headless boot derives the device-free caches instead, and the mesh store stays empty until a cache set fills it (puck channel caches fetch)." };
        var bakeSeconds = CliOptions.Count(defaultValue: 600, description: "Seconds a boot waits for its bakes to settle at each place it stands, 1 to 600.", maximum: 600, minimum: 1, name: "--bake-seconds");
        var bakePlaces = PlayerAssembly.BakePlacesOption();
        var rid = new Option<string>(name: "--rid") { DefaultValueFactory = static _ => PlayerAssembly.HostRid, Description = $"The runtime the folder is for: {string.Join(separator: " or ", values: Puck.Launcher.Release.PlayerBuildLayout.Platforms)}. Another than this machine's needs --from." };
        var from = new Option<string?>(name: "--from") { Description = "With --rid for another runtime: the player folder assembled here for this machine's runtime from the same sources. Its worlds and caches, which no runtime changes, are taken from it, and its compiled assemblies are published again for --rid." };
        var agility = new Option<bool>(name: "--direct3d-agility") { Description = "Ship Microsoft's Direct3D 12 Agility SDK runtime in the engine's D3D12/ folder, so its Direct3D 12 devices come from that runtime rather than the operating system's. An opt-in vendor package: its licence asks the distributor to bind end users to terms protecting Microsoft and to indemnify it (docs/decisions/runtime-and-delivery.md, vendor binaries). Omitted, the build carries no Microsoft binary." };
        var wait = HeavyLease.WaitOption();
        var command = new Command(name: "player", description: "Assemble the folder a consumer machine runs: a self-contained Release engine, its launcher (stub and installer), the package compiled, and its caches prewarmed (the AGB BIOS and Rust guests, specialized shading kernels, compiled worlds and compiles, prepared cartridges and the baked mesh store per backend and target).") {
            package, output, rid, from, extensions, signIn, backends, targets, noBake, worldsOnly, bakeSeconds, bakePlaces, agility, wait,
        };

        command.Detail(detail: """
            Steps, in order, the build work under the heavy lease (--wait): publish each --extension into
            extensions/<name>/; with --sign-in, copy the deployment's sign-in configuration into the folder as
            world-authentication.json, refusing it unless the folder's extensions (or the engine's own) provide the sign-in
            it names, and record its provider in player.json; assemble the entry's worlds as `puck assemble worlds` does
            (compose the entry, recording every file the composition reads, and compile the packages those files lie in
            into worlds/, every other file of those packages copied beside them); build Puck.World in Release (SPIR-V
            included) and publish it self-contained as one composite ReadyToRun image; publish
            the stub and the installer (Puck.Launcher.Setup) self-contained into launcher/; prewarm the specialized shading
            kernels, the AGB BIOS, the Rust guests and each shown map's ground the composed worlds reference into derived/
            (needs clang, ld.lld and Rust with wasm32-unknown-unknown when a world references them), and every cartridge a
            machine can mount into cache/derived; then, outside the lease, boot the published engine windowed with
            --cache-dir cache, once per backend with --mesh-cache ladder (the fill) and then once per backend and --target
            with --mesh-cache stored on the target's device profile (the check). Every boot waits for its bakes to settle
            where it spawns and at each spawn point the world's documents author, posing the first body there. The fill
            bakes every tier of every mesh those places draw into cache/ (meshes, compiled-worlds, compilations, derived)
            under the identities a consumer's boot of the same folder derives; a bake's intermediates land in
            cache/meshes-intermediates/, which a rerun reuses and a release never ships. The check is what a player's boot
            does: it draws stored tiers alone, and reads the engine's sdf.mesh-cache counters. With --no-bake, one headless
            boot fills everything but the meshes. A consumer starts the folder's Puck.World with no
            arguments: it opens the world player.json names. --rid for another runtime, with --from, publishes the engine
            and the launcher of that folder's own build again and takes everything else from it. `puck channel release` does
            both and makes the release the installer installs.
            Writes player.json first as incomplete and last with the commit, runtime, backends, packages, targets and each boot's
            reading (places, settled, dispatches, groupsBaked, tiersMissed, tiersMissedLive, loadsDeclined, tiersFilled,
            loaded, cacheWhole, and missed: each tier a check asked that the fill did not produce, with the place, residency,
            geometry and tiers asked and drawn), and prints each part's size. Before the fill it removes every mesh set
            but this build's own from cache/meshes. The record says complete when every boot settled at every place and
            each backend's set still stands after the fills; otherwise it lists why under incomplete, and
            `puck channel caches produce` refuses the folder. A check that dispatched a lattice, baked a group or missed a
            tier besides a moved field's (live geometry) still settles, baking what its cache lacks as a player's
            machine does: the record lists it under cacheMisses and the verb prints it, and the folder stays complete,
            since a shipped cache is a warm start. Each boot's logs are in player-logs/.

            Exit codes: 0 wrote a whole player build; 1 a step failed or the build is not complete; 2 a refusal (invalid
            arguments, an output that is not a player build, the lease not granted within --wait).
            """);
        command.SetAction(action: (parse, cancellationToken) => RunAsync(
            cancellationToken: cancellationToken,
            options: new PlayerAssembly(
                Agility: parse.GetValue(option: agility),
                BackendNames: parse.GetValue(option: backends) ?? [],
                Bake: !parse.GetValue(option: noBake),
                BakeSeconds: parse.GetValue(option: bakeSeconds),
                BakePlaces: parse.GetValue(option: bakePlaces),
                Extensions: parse.GetValue(option: extensions) ?? [],
                From: ((parse.GetValue(option: from) is { } source) ? Path.GetFullPath(path: source) : null),
                Output: Path.GetFullPath(path: parse.GetRequiredValue(option: output)),
                Package: Path.GetFullPath(path: parse.GetRequiredValue(argument: package)),
                Rid: parse.GetRequiredValue(option: rid),
                SignIn: ((parse.GetValue(option: signIn) is { } signInPath) ? Path.GetFullPath(path: signInPath) : null),
                TargetNames: parse.GetValue(option: targets) ?? [],
                WaitSeconds: parse.GetValue(option: wait),
                WorldsOnly: parse.GetValue(option: worldsOnly)
            )
        ));
        return command;
    }

    /// <summary>Assembles one player folder.</summary>
    /// <param name="options">What to assemble.</param>
    /// <param name="cancellationToken">Ends the assembly.</param>
    /// <returns>The verb's exit code.</returns>
    public static async Task<int> RunAsync(PlayerAssembly options, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(argument: options);
        var (package, output, rid, from, extensions, signIn, backendNames, targetNames, bake, bakeSeconds, bakePlaces, worldsOnly, agility, waitSeconds) = options;

        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repository)) { return 2; }
        if (!Puck.Launcher.Release.PlayerBuildLayout.Platforms.Contains(value: rid)) {
            return CliExit.Refuse(verb: Verb, what: $"--rid {rid}", why: $"is no platform a player build is made for: {string.Join(separator: ", ", values: Puck.Launcher.Release.PlayerBuildLayout.Platforms)}.");
        }
        if ((rid == PlayerAssembly.HostRid) != (from is null)) {
            return CliExit.Refuse(verb: Verb, what: "--from", why: ((from is null) ? $"is needed for {rid}: name the folder assembled here for {PlayerAssembly.HostRid}." : $"names a folder for another runtime to start from; {rid} is this machine's own."));
        }
        if (!Puck.SourceTreeStamp.TryRead(checkout: repository, head: out var commit, reason: out var unread, tree: out var edits)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: repository), why: $"cannot say which sources it holds: {unread}");
        }
        // What every platform of one release must share: the commit, and the fingerprint of any uncommitted build input.
        var sources = ((edits.Length == 0) ? commit : $"{commit}+{edits}");

        if (from is not null) { return await AssembleFromAsync(cancellationToken: cancellationToken, commit: commit, options: options, repository: repository, sources: sources).ConfigureAwait(continueOnCapturedContext: false); }
        if (!Directory.Exists(path: package) && !File.Exists(path: package)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: package), why: "is neither an asset package folder nor a world source or document.");
        }

        Puck.World.Server.WorldSignInConfiguration? signInConfiguration = null;

        if (signIn is not null) {
            try {
                signInConfiguration = Puck.World.Server.WorldConnectionAuthentication.ReadSignIn(path: signIn);
            } catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException) {
                return CliExit.Refuse(verb: Verb, what: $"--sign-in {CliPaths.ToDisplay(fullPath: signIn)}", why: $"is not a sign-in configuration: {exception.Message}");
            }
        }
        if (!ComposedWorlds.TryResolvePrimary(primary: package, entry: out var entry, reason: out var refusal)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: package), why: refusal);
        }

        var targets = new List<BakeTarget>();

        foreach (var name in ((targetNames.Count == 0) ? ["auto@2560x1440"] : targetNames)) {
            if (!BakeTarget.TryParse(text: name, target: out var target)) {
                return CliExit.Refuse(verb: Verb, what: $"--target {name}", why: "is not [profile@]WIDTHxHEIGHT.");
            }
            targets.Add(item: target!);
        }

        WorldBackendPreference[] backends;

        try {
            backends = ((backendNames.Count == 0)
                ? (OperatingSystem.IsWindows() ? [WorldBackendPreference.DirectX, WorldBackendPreference.Vulkan] : [WorldBackendPreference.Vulkan])
                : [.. backendNames.Select(selector: static name => WorldLaunch.ParseBackend(token: name)!.Value).Distinct()]);
        } catch (ArgumentException exception) {
            return CliExit.Refuse(verb: Verb, what: "--backend", why: exception.Message);
        }
        if (backends.Contains(value: WorldBackendPreference.Auto)) {
            return CliExit.Refuse(verb: Verb, what: "--backend auto", why: "names no backend: a store is prewarmed per backend, so name directx or vulkan.");
        }

        // The packages sit side by side in one directory, which is the root the shipped layout mirrors.
        if (!WorldPackageManifest.TryFindRoot(manifest: out _, path: entry, root: out var packageRoot)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: package), why: "lies in no asset package: a player build ships packages, so the entry is in a folder holding a manifest.json.");
        }

        var worldsRoot = Path.GetDirectoryName(path: Path.TrimEndingDirectorySeparator(path: packageRoot))!;

        if (Puck.Abstractions.PuckPaths.IsWithin(path: output, root: worldsRoot) || Puck.Abstractions.PuckPaths.IsWithin(path: worldsRoot, root: output)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: output), why: $"overlaps the worlds directory {CliPaths.ToDisplay(fullPath: worldsRoot)} the folder ships packages from.");
        }
        if (Directory.Exists(path: output) && Directory.EnumerateFileSystemEntries(path: output).Any() && !File.Exists(path: Path.Combine(path1: output, path2: MarkerName))) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: output), why: $"is not empty and holds no {MarkerName}, so it is not a player build this verb may replace.");
        }

        // The composition names what the build ships: every file it read lies in a package it ships, and in no other.
        // It is planned before the lease is waited for, so a world that does not compose is reported at once.
        WorldAssembly.Plan plan;

        try {
            if (!WorldAssembly.TryPlan(entries: [package], plan: out var planned, refusal: out var unplanned, tree: worldsRoot)) {
                return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: package), why: unplanned);
            }
            plan = planned;
        } catch (InvalidDataException exception) {
            Console.Error.WriteLine(value: $"puck {Verb}: {exception.Message}");
            return CliExit.Failed;
        }
        if (!AssembleLease.TryHold(cancellationToken: cancellationToken, hold: out var hold, verb: Verb, waitSeconds: waitSeconds)) {
            return CliExit.Refused;
        }

        var logs = Path.Combine(path1: output, path2: LogsName);

        try {
            string[] installed;
            ShippedSignIn? shipped;

            using (hold) {
                // Everything but the device caches is rebuilt. Each cache entry is keyed by its inputs and the code that
                // derives it, so the rebuilt engine reads only the entries its own identities name and a rerun bakes only
                // what changed or was never baked.
                // The device-free caches go too: the build that ships fills them again with its own entries, where kept they
                // grew with every rerun and shipped every earlier build's compilations.
                if (Directory.Exists(path: output)) {
                    var cache = Path.Combine(path1: output, path2: CacheName);

                    foreach (var part in Directory.EnumerateFileSystemEntries(path: output).Concat(second: (Directory.Exists(path: cache) ? Directory.EnumerateFileSystemEntries(path: cache) : []))) {
                        if (string.Equals(a: part, b: cache, comparisonType: StringComparison.Ordinal) || (DeviceCaches.Contains(value: Path.GetFileName(path: part)) && InCache(part: part, cache: cache))) { continue; }
                        if (Directory.Exists(path: part)) { Puck.Confinement.ConfinedDirectory.RemoveTree(path: part); } else { File.Delete(path: part); }
                    }
                }
                _ = Directory.CreateDirectory(path: output);
                // Marks the folder as this verb's from its first write, so a run that stops partway is rebuilt in place.
                CliFiles.WriteJson(path: Path.Combine(path1: output, path2: MarkerName), value: new JsonObject { ["schema"] = "puck.player-build.v1", ["complete"] = false });

                // The extensions and the sign-in first: a sign-in the folder cannot select refuses before the engine's publish.
                installed = new string[extensions.Count];
                for (var index = 0; (index < extensions.Count); index++) {
                    installed[index] = await AssemblePublish.ExtensionAsync(cancellationToken: cancellationToken, output: output, project: extensions[index], repository: repository, verb: Verb).ConfigureAwait(continueOnCapturedContext: false);
                }
                shipped = ((signInConfiguration is null) ? null : ShipSignIn(configuration: signInConfiguration, output: output, source: signIn!));
                plan.Lay(folder: output, verb: Verb);
                if (worldsOnly) {
                    Console.WriteLine(value: $"{Verb}: --worlds-only: {CliPaths.ToDisplay(fullPath: output)}/worlds holds the packages the entry reads; the engine, caches and boots are not built, so {MarkerName} says the folder is incomplete.");
                    return 0;
                }

                await PublishAsync(agility: agility, cancellationToken: cancellationToken, output: output, repository: repository, rid: rid).ConfigureAwait(continueOnCapturedContext: false);
                plan.Prewarm(folder: output, maps: true);
                PrepareCartridges(cache: Path.Combine(path1: output, path2: CacheName, path3: "derived"), composed: plan.Compositions[0]);
            }

            // A package folder boots through its manifest's entry; a source or document inside one boots as its document.
            var world = (Directory.Exists(path: package)
                ? Path.Combine(path1: output, path2: "worlds", path3: Path.GetRelativePath(path: packageRoot, relativeTo: worldsRoot))
                : Path.Combine(path1: output, path2: "worlds", path3: Path.GetRelativePath(path: Path.GetDirectoryName(path: entry)!, relativeTo: worldsRoot), path4: WorldDocumentName.DocumentFile(name: plan.Compositions[0].PrimaryName)));
            // The places a body may be posed at, as the primary world's documents author them (the composition lists the
            // primary world first), and the packages shipped: all the boots and the record read of the composition.
            var spawnPoints = plan.Compositions[0].Worlds[0].Definition.SpawnPoints.Select(selector: static point => point.Id).ToArray();
            var packages = plan.Shipment.Packages.ToArray();

            // The composing is done: the boots run in processes of their own, for hours on a large world. Let go of the
            // composition (an async method's locals live as long as it runs) and of what compiling it left in this
            // process (the session's compiles, kept evaluations and parses, and the composed images), which held about
            // half a gigabyte through a release's bakes.
            plan = null!;
            Puck.World.Transpiler.WorldCompileSession.Shared.ReleaseBetweenLoads();
            WorldDefinitionFileSource.ForgetComposedDocuments();
            // What that frees stays committed until a collection runs, and a process waiting on its boots allocates too
            // little to run one (a release held 3.0 GB for 0.9 GB live, half the large object heap free): compact once,
            // the large object heap too, as a World does after loading.
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(generation: GC.MaxGeneration, mode: GCCollectionMode.Aggressive, blocking: true, compacting: true);

            var verified = new JsonObject();
            // Why the folder is not a build a player may run: a boot that did not settle, or a fill whose set is gone.
            var incomplete = new List<string>();
            // What a player's machine derives at its first boot because the cache does not carry it: reported, never a
            // reason to refuse the folder.
            var misses = new List<string>();

            if (bake) {
                // Each boot stands at every place, so the residencies a place opens (a portal's far side, a screen's
                // session) are drawn there.
                // A release that cannot wait for every place stands at the first ones, where a start begins; a player's machine
                // bakes the rest as it goes there.
                var places = spawnPoints.Take(count: ((bakePlaces > 0) ? bakePlaces : int.MaxValue)).ToArray();
                // One boot a backend fills the store: under the ladder policy it bakes every tier of every mesh it draws,
                // whatever the window or the device's memory would have demanded, so no boot per target is needed to
                // cover a target's tiers. It runs on this adapter's own profile, at the largest target's window.
                var widest = targets.MaxBy(keySelector: static target => (((long)target.Width) * target.Height))!;
                var sets = KeepOwnMeshSets(backends: backends, output: output);

                foreach (var backend in backends) {
                    var key = $"fill {WorldBackendTokens.Token(backend: backend)}";
                    var reading = Boot(backend: backend, bakeSeconds: bakeSeconds, logs: logs, output: output, pass: "fill", places: places, policy: "ladder", target: (widest with { Profile = "auto" }), world: world);

                    verified[key] = reading.ToJson();
                    incomplete.AddRange(collection: reading.Unsettled.Select(selector: place => $"{key}: not settled at {place}"));
                }
                // The store keeps the writer's own set whole and evicts others past its bound, so a later backend's fill
                // can take an earlier one's set: each must still stand before its checks mean anything.
                foreach (var (backend, set) in sets) {
                    if (!Directory.Exists(path: set) || !Directory.EnumerateFiles(path: set).Any()) {
                        incomplete.Add(item: $"fill {WorldBackendTokens.Token(backend: backend)}: its mesh set {Path.GetFileName(path: set)} is not in the store, which a later fill evicted past the store's bound");
                    }
                }
                // Then each backend and target boots as a player's build does, starting from its stored tiers, on the
                // target's profile and window, and stands at the same places. A whole cache settles everywhere with no
                // lattice dispatched, no group baked and no tier missed; a cache that is not whole still settles, by
                // baking what it lacks as a player's machine would, and the boot's reading says what that was.
                foreach (var backend in backends) {
                    foreach (var target in targets) {
                        var key = $"check {WorldBackendTokens.Token(backend: backend)}-{target}";
                        var reading = Boot(backend: backend, bakeSeconds: bakeSeconds, logs: logs, output: output, pass: "check", places: places, policy: "stored", target: target, world: world);

                        verified[key] = reading.ToJson();
                        incomplete.AddRange(collection: reading.Unsettled.Select(selector: place => $"{key}: not settled at {place}"));
                        if (!reading.Hits) { misses.Add(item: $"{key}: the cache missed ({reading.Describe()}){((reading.Missed.Count > 0) ? $"; the fill did not produce {reading.DescribeMissed(count: 4)}" : string.Empty)}"); }
                    }
                }
            } else {
                verified["warm"] = Warm(logs: logs, output: output, world: world);
            }

            // An edit made meanwhile may be in some of what was built and not in the rest.
            if (!Puck.SourceTreeStamp.TryRead(checkout: repository, head: out var headNow, reason: out _, tree: out var editsNow) || (headNow != commit) || (editsNow != edits)) {
                incomplete.Add(item: "the checkout's sources changed while it was assembled, so what it was built from is unknown");
            }
            WriteReadme(commit: commit, extensions: installed, output: output, rid: rid, signIn: shipped, world: Puck.Abstractions.PuckPaths.Relative(path: world, relativeTo: output));
            var drawnWith = WorldBackendTokens.Token(backend: PlayerAssembly.BackendOf(rid: rid));

            CliFiles.WriteJson(path: Path.Combine(path1: output, path2: MarkerName), value: new JsonObject {
                ["meshSet"] = MeshSet(backend: drawnWith, fill: verified[$"fill {drawnWith}"], of: spawnPoints.Length, present: HoldsMeshes(backend: drawnWith, folder: output)),
                ["meshPlaces"] = spawnPoints.Length,
                ["schema"] = "puck.player-build.v1",
                ["complete"] = (incomplete.Count == 0),
                ["incomplete"] = new JsonArray([.. incomplete.Select(selector: static reason => JsonValue.Create(value: reason))]),
                ["cacheMisses"] = new JsonArray([.. misses.Select(selector: static reason => JsonValue.Create(value: reason))]),
                ["commit"] = commit,
                ["sources"] = sources,
                ["runtime"] = rid,
                ["world"] = Puck.Abstractions.PuckPaths.Relative(path: world, relativeTo: output),
                ["packages"] = new JsonArray([.. packages.Select(selector: root => JsonValue.Create(value: Puck.Abstractions.PuckPaths.Relative(path: root, relativeTo: worldsRoot)))]),
                ["cacheDirectory"] = CacheName,
                ["backends"] = new JsonArray([.. backends.Select(selector: static backend => JsonValue.Create(value: WorldBackendTokens.Token(backend: backend)))]),
                ["targets"] = new JsonArray([.. (bake ? targets : []).Select(selector: static target => JsonValue.Create(value: target.ToString()))]),
                ["extensions"] = new JsonArray([.. installed.Select(selector: static name => JsonValue.Create(value: name))]),
                ["signIn"] = shipped?.ToJson(),
                ["launcher"] = LauncherName,
                ["checked"] = verified,
            });
            ReportSizes(output: output);
            if (misses.Count > 0) {
                Console.Error.WriteLine(value: $"{Verb}: the cache set is not whole, and {MarkerName} lists what it lacks under cacheMisses: a player's machine bakes these at its first boot.");
                foreach (var reason in misses) { Console.Error.WriteLine(value: $"{Verb}:   {reason}"); }
            }
            if (incomplete.Count == 0) { return 0; }
            Console.Error.WriteLine(value: $"{Verb}: the folder is not complete, and {MarkerName} says so: a boot did not settle, a fill's set is gone, or the sources moved.");
            foreach (var reason in incomplete) { Console.Error.WriteLine(value: $"{Verb}:   {reason}"); }
            return 1;
        } catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException or IOException or TimeoutException or UnauthorizedAccessException) {
            Console.Error.WriteLine(value: $"{Verb}: {exception.Message}");
            return 1;
        }
    }

    // Assembles another runtime's folder from the one this machine's runtime was assembled into. The engine, the launcher and
    // the extensions are published for it from the assemblies that folder was published from; the worlds, the shipping
    // cache and the device-free caches are the same files, since nothing in them names a runtime; and the meshes are the set
    // of the backend the runtime's players draw with, whose identity hashes the same code and kernels in both builds.
    private static async Task<int> AssembleFromAsync(PlayerAssembly options, string repository, string commit, string sources, CancellationToken cancellationToken) {
        var (output, from, rid) = (options.Output, options.From!, options.Rid);

        if (!Puck.Launcher.Release.PlayerBuildLayout.TryReadComplete(folder: from, record: out var record, why: out var refusal)) { return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: from), why: refusal!); }
        if ((string?)record["sources"] != sources) { return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: from), why: $"was built from {(string?)record["sources"]}, and the checkout now holds {sources}; assemble it again."); }
        if (Puck.Abstractions.PuckPaths.IsWithin(path: output, root: from) || Puck.Abstractions.PuckPaths.IsWithin(path: from, root: output)) { return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: output), why: "overlaps the folder it starts from."); }
        if (Directory.Exists(path: output) && Directory.EnumerateFileSystemEntries(path: output).Any() && !File.Exists(path: Path.Combine(path1: output, path2: MarkerName))) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: output), why: $"is not empty and holds no {MarkerName}, so it is not a player build this verb may replace.");
        }
        if (!AssembleLease.TryHold(cancellationToken: cancellationToken, hold: out var hold, verb: Verb, waitSeconds: options.WaitSeconds)) { return CliExit.Refused; }

        try {
            using (hold) {
                if (Directory.Exists(path: output)) { Puck.Confinement.ConfinedDirectory.RemoveTree(path: output); }
                _ = Directory.CreateDirectory(path: output);
                CliFiles.WriteJson(path: Path.Combine(path1: output, path2: MarkerName), value: new JsonObject { ["schema"] = "puck.player-build.v1", ["complete"] = false });

                var installed = new List<string>();

                foreach (var extension in options.Extensions) { installed.Add(item: await AssemblePublish.ExtensionAsync(cancellationToken: cancellationToken, output: output, project: extension, repository: repository, rid: rid, verb: Verb).ConfigureAwait(continueOnCapturedContext: false)); }
                await PublishAsync(agility: false, cancellationToken: cancellationToken, output: output, repository: repository, rid: rid).ConfigureAwait(continueOnCapturedContext: false);
                foreach (var part in (string[])["worlds", "derived", $"{CacheName}/derived", $"{CacheName}/compiled-worlds", $"{CacheName}/compilations"]) {
                    if (Directory.Exists(path: Path.Combine(path1: from, path2: part))) { _ = CliFiles.CopyDirectory(destination: Path.Combine(path1: output, path2: part), source: Path.Combine(path1: from, path2: part)); }
                }

                ShippedSignIn? shipped = null;

                if (record["signIn"] is { } signedIn) {
                    File.Copy(destFileName: Path.Combine(path1: output, path2: SignInName), sourceFileName: Path.Combine(path1: from, path2: SignInName));
                    shipped = new ShippedSignIn(Extension: (string)signedIn["extension"]!, Type: (string)signedIn["type"]!);
                }

                var backend = WorldBackendTokens.Token(backend: PlayerAssembly.BackendOf(rid: rid));

                foreach (var folder in (string[])[from, output]) {
                    if (!ChannelCachesCommand.TryIdentity(backend: backend, folder: folder, identity: out _, why: out var why)) { throw new InvalidOperationException(message: $"{CliPaths.ToDisplay(fullPath: folder)} {why}."); }
                }
                _ = ChannelCachesCommand.TryIdentity(backend: backend, folder: from, identity: out var baked, why: out _);
                _ = ChannelCachesCommand.TryIdentity(backend: backend, folder: output, identity: out var drawn, why: out _);
                if (baked != drawn) { throw new InvalidOperationException(message: $"the {rid} build bakes {backend} meshes under another identity than this machine's build of the same sources, so one of the two was not built from them."); }

                var set = ChannelCachesCommand.SetDirectory(folder: from, identity: baked);

                if (Directory.Exists(path: set)) { _ = CliFiles.CopyDirectory(destination: ChannelCachesCommand.SetDirectory(folder: output, identity: drawn), source: set); }
                WriteReadme(commit: commit, extensions: installed, output: output, rid: rid, signIn: shipped, world: (string)record["world"]!);

                var own = record.DeepClone().AsObject();

                own["runtime"] = rid;
                own["backends"] = new JsonArray(JsonValue.Create(value: backend));
                // The boots and their readings are the other build's; what its set holds of this platform's backend stays.
                own["meshSet"] = MeshSet(backend: backend, fill: record["checked"]?[$"fill {backend}"], of: ((int?)record["meshPlaces"] ?? 0), present: Directory.Exists(path: ChannelCachesCommand.SetDirectory(folder: output, identity: drawn)));
                own.Remove(propertyName: "checked");
                own["assembledFrom"] = PlayerAssembly.HostRid;
                CliFiles.WriteJson(path: Path.Combine(path1: output, path2: MarkerName), value: own);
            }
            ReportSizes(output: output);
            return CliExit.Success;
        } catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException or IOException or TimeoutException or UnauthorizedAccessException) {
            Console.Error.WriteLine(value: $"{Verb}: {exception.Message}");
            return CliExit.Failed;
        }
    }
    // One line saying what the baked meshes a platform ships hold: where they were baked, of how many places, and how many groups
    // the engine refused, so a player's log tells a whole set from a partial one.
    internal static string MeshSet(string backend, JsonNode? fill, int of, bool present) => ((fill is null)
        ? (present ? $"{backend} meshes kept from an earlier bake or a cache set, how whole unknown" : $"no {backend} meshes shipped")
        : string.Create(provider: CultureInfo.InvariantCulture, handler: $"{backend} meshes baked at {Math.Max(val1: 0, val2: (((int?)fill["places"] ?? 1) - 1))} of {of} places, {((int?)fill["refusedGroups"] ?? 0)} group(s) refused{((((bool?)fill["settled"]) ?? false) ? string.Empty : ", not settled")}"));

    // The caches a rerun keeps: what a device made, which costs a GPU and minutes to make again.
    private static readonly string[] DeviceCaches = [Puck.Launcher.Release.PlayerBuildLayout.MeshesDirectoryName, $"{Puck.Launcher.Release.PlayerBuildLayout.MeshesDirectoryName}-intermediates", "pipelines", "shaders"];
    private static bool InCache(string part, string cache) => string.Equals(a: Path.GetDirectoryName(path: part), b: cache, comparisonType: StringComparison.Ordinal);

    // Whether the folder holds a mesh set of its own build's identity for a backend.
    private static bool HoldsMeshes(string backend, string folder) =>
        (ChannelCachesCommand.TryIdentity(backend: backend, folder: folder, identity: out var identity, why: out _) && Directory.Exists(path: ChannelCachesCommand.SetDirectory(folder: folder, identity: identity)) &&
            Directory.EnumerateFileSystemEntries(path: ChannelCachesCommand.SetDirectory(folder: folder, identity: identity)).Any());

    // Removes from the folder's mesh store every set but this build's own, one a backend by its mesh bake identity, and
    // answers each backend's set directory. A rerun keeps cache/, and an earlier build's sets ship nothing but count
    // against the store's bound, which evicts whole sets other than the writer's own.
    private static List<(WorldBackendPreference Backend, string Set)> KeepOwnMeshSets(IReadOnlyList<WorldBackendPreference> backends, string output) {
        var sets = new List<(WorldBackendPreference Backend, string Set)>();

        foreach (var backend in backends) {
            if (!ChannelCachesCommand.TryIdentity(backend: WorldBackendTokens.Token(backend: backend), folder: output, identity: out var identity, why: out var why)) {
                throw new InvalidOperationException(message: $"the build {why}.");
            }
            sets.Add(item: (backend, ChannelCachesCommand.SetDirectory(folder: output, identity: identity)));
        }

        var meshes = Path.Combine(path1: output, path2: CacheName, path3: Puck.Launcher.Release.PlayerBuildLayout.MeshesDirectoryName);
        var own = sets.Select(selector: static set => Path.GetFileName(path: set.Set)).ToHashSet(comparer: StringComparer.OrdinalIgnoreCase);

        if (!Directory.Exists(path: meshes)) { return sets; }
        foreach (var entry in Directory.EnumerateFileSystemEntries(path: meshes)) {
            var name = Path.GetFileName(path: entry);
            var dot = name.IndexOf(value: '.');

            if (own.Contains(item: ((dot < 0) ? name : name[..dot]))) { continue; }
            Console.WriteLine(value: $"{Verb}: removing the mesh set entry {name}, which this build's identities do not name.");
            if (Directory.Exists(path: entry)) { Directory.Delete(path: entry, recursive: true); } else { File.Delete(path: entry); }
        }
        return sets;
    }
    // One Release publish with the World's own self-contained switch (PuckSelfContained, see Puck.World.csproj): a global
    // SelfContained or RuntimeIdentifier would flow into every referenced project's locked restore. The ReadyToRun image is
    // composite: the framework and Puck share one version bubble, so the precompiler reaches the generic instantiations
    // over framework types that a per-assembly image leaves to the JIT (the World README holds the counts). The Agility SDK
    // is published only when the release opts in (Puck.DirectX.csproj, PuckDirect3DAgility).
    private static async Task PublishAsync(string repository, string output, bool agility, string rid, CancellationToken cancellationToken) {
        Console.WriteLine(value: $"{Verb}: publishing Puck.World (Release, SPIR-V included, composite ReadyToRun{(agility ? ", Direct3D 12 Agility SDK" : string.Empty)}) self-contained for {rid}.");
        await AssemblePublish.ProjectAsync(
            cancellationToken: cancellationToken,
            output: output,
            project: "src/Puck.World/Puck.World.csproj",
            properties: ["-p:PublishReadyToRunComposite=true", "-p:PuckShaderSpirvEnabled=true", $"-p:PuckDirect3DAgility={(agility ? "true" : "false")}"],
            repository: repository,
            rid: rid
        ).ConfigureAwait(continueOnCapturedContext: false);
        await AssemblePublish.LauncherAsync(cancellationToken: cancellationToken, output: output, repository: repository, rid: rid, verb: Verb).ConfigureAwait(continueOnCapturedContext: false);
    }
    // Every file a machine of the composed worlds can mount (its content folders, WorldMachineContentFolder.TryList) is
    // prepared through its engine's content provider into the cache root's derived store, so a cartridge swapped in at
    // play is read, not compiled, as the ones the baking boots bind at spawn are. The products key by their inputs and the
    // provider's code, never by this process, so the published engine reads them.
    private static void PrepareCartridges(ComposedWorlds.Composition composed, string cache) {
        var catalog = CliWorldVocabulary.EnsureInstalled();
        var previous = Puck.Assets.DerivedBytes.DefaultDirectory;
        var prepared = new HashSet<string>(comparer: Puck.Abstractions.PuckPaths.Comparer);

        Puck.Assets.DerivedBytes.DefaultDirectory = cache;
        try {
            foreach (var (name, definition, directory) in composed.Worlds) {
                foreach (var machine in definition.Machines) {
                    if (!catalog.TryContentProvider(engineId: machine.Engine, provider: out var provider) ||
                        !WorldMachineContentFolder.TryList(catalog: catalog, documentDirectory: directory, entries: out var entries, folders: out _, machine: machine, reason: out _)) {
                        continue;
                    }
                    foreach (var entry in entries.Where(predicate: entry => (entry.Refusal is null) && provider.Recognizes(contentPath: entry.ContentPath))) {
                        var path = WorldDocumentPaths.Resolve(documentDirectory: directory, path: entry.ContentPath);

                        if (!prepared.Add(item: path)) { continue; }
                        try {
                            _ = provider.Prepare(content: File.ReadAllBytes(path: path), contentPath: path);
                        } catch (Puck.Abstractions.Machines.MachineContentException exception) {
                            Console.Error.WriteLine(value: $"{Verb}: {name}: {entry.ContentPath} does not prepare, so a consumer compiles it at mount and is refused the same way: {exception.Message}");
                        }
                    }
                }
            }
        } finally {
            Puck.Assets.DerivedBytes.DefaultDirectory = previous;
        }
        Console.WriteLine(value: $"{Verb}: prepared {prepared.Count} machine content file(s) into {CliPaths.ToDisplay(fullPath: cache)}.");
    }
    // One headless boot of the published engine with the folder's own cache root, for a folder built without baking boots:
    // it derives what a boot derives without a device (compiled worlds, compiles, prepared machine content), so a consumer's
    // first boot reads them; the mesh store stays empty until a cache set fills it (`puck channel caches`). Returns the boot's
    // derived-cache counts.
    private static JsonObject Warm(string output, string world, string logs) {
        var directory = Path.Combine(path1: logs, path2: "warm-headless");
        var request = new WorldLaunchRequest(Artifact: Path.Combine(path1: output, path2: "Puck.World.dll"), Step: Verb) {
            Arguments = ["--paused", "--cache-dir", Path.Combine(path1: output, path2: CacheName)],
            ExitAfterSeconds = WorldLaunch.Backstop(deadline: TimeSpan.FromMinutes(minutes: 10)),
            Shape = WorldShape.Headless,
            StateDirectory = Path.Combine(path1: directory, path2: "state"),
            WorkingDirectory = output,
            World = world,
        };

        Console.WriteLine(value: $"{Verb}: warm headless.");

        WorldProcess started;

        using (var launch = WorldLaunch.Admit(request: request)) {
            started = launch.Start(logDirectory: directory);
        }
        using var process = started;

        try {
            // A headless host composes no renderer, so it is ready once it answers its first console line: the boot has
            // composed the world and mounted its machines by then.
            var ready = process.RunScript(lines: ["world.status"], timeout: TimeSpan.FromSeconds(seconds: 320));
            var lines = process.LinesFrom(from: 0);
            var hits = lines.Count(predicate: static row => row.Text.StartsWith(comparisonType: StringComparison.Ordinal, value: "[derived] ") && row.Text.Contains(value: ": hit;", comparisonType: StringComparison.Ordinal));
            var misses = lines.Count(predicate: static row => row.Text.StartsWith(comparisonType: StringComparison.Ordinal, value: "[derived] ") && row.Text.Contains(value: ": miss;", comparisonType: StringComparison.Ordinal));
            var status = ready.Lines.LastOrDefault(predicate: static line => line.Text.StartsWith(comparisonType: StringComparison.Ordinal, value: "[world.status"))?.Text;

            if (status is null) { throw new InvalidOperationException(message: $"the warm headless boot did not answer world.status; its logs are in {CliPaths.ToDisplay(fullPath: directory)}."); }
            var answer = (status.Length > 120) ? status[..120] : status;

            Console.WriteLine(value: $"{Verb}: warm headless: {answer}; derived hits {hits}, misses {misses}");
            return new JsonObject { ["ready"] = answer, ["derivedHits"] = hits, ["derivedMisses"] = misses };
        } finally {
            if (!process.Quit() || (process.WaitForExit(timeout: TimeSpan.FromSeconds(seconds: 60)) is null)) {
                process.Kill();
            }
        }
    }
    /// <summary>The sign-in a player build carries: the provider's type and the extension that provides it in the
    /// folder, shipped as <c>world-authentication.json</c>.</summary>
    /// <param name="Type">The sign-in provider's contribution key.</param>
    /// <param name="Extension">The name of the extension that contributes it, installed in the folder or built into the
    /// engine.</param>
    public sealed record ShippedSignIn(string Type, string Extension) {
        /// <summary>Writes the sign-in as <c>player.json</c> records it.</summary>
        /// <returns>The object.</returns>
        public JsonObject ToJson() => new() { ["file"] = SignInName, ["type"] = Type, ["extension"] = Extension };
    }

    // Ships the deployment's sign-in in the folder, refusing it unless the folder provides its provider: the folder's
    // extensions directory composed with the engine's own extension, as a host composes it, so the boot that later reads
    // the file selects the provider this one found.
    private static ShippedSignIn ShipSignIn(Puck.World.Server.WorldSignInConfiguration configuration, string output, string source) {
        string extension;

        try {
            var set = Puck.World.Silo.WorldSiloApplication.ComposeExtensions(directories: [Path.Combine(path1: output, path2: "extensions")]);

            try {
                _ = configuration.Provider(extensions: set);
                extension = set.Contributions<Puck.World.Server.WorldSignInProvider>().Single(predicate: entry => string.Equals(a: entry.Key, b: configuration.Type, comparisonType: StringComparison.Ordinal)).Extension;
            } finally {
                set.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        } catch (Exception exception) when (exception is ArgumentException or Puck.Abstractions.PuckExtensionException) {
            throw new InvalidOperationException(message: $"the sign-in {CliPaths.ToDisplay(fullPath: source)} names a provider this folder cannot select, so its players could not sign in: {exception.Message} Install its provider's project with --extension.", innerException: exception);
        }
        File.Copy(sourceFileName: source, destFileName: Path.Combine(path1: output, path2: SignInName), overwrite: true);
        Console.WriteLine(value: $"{Verb}: shipping the sign-in '{configuration.Type}' (from {extension}) as {SignInName}.");
        return new ShippedSignIn(Extension: extension, Type: configuration.Type);
    }
    /// <summary>What one boot of the published engine asked of the folder's mesh cache: the places it stood at, those
    /// its bakes did not settle at, and the engine's own <c>sdf.mesh-cache</c> counts as the boot ended.</summary>
    /// <param name="Places">The places the boot stood at, its spawn included.</param>
    /// <param name="Unsettled">Each place <c>world.wait bakes</c> released at unsettled, with the engine's reason.</param>
    /// <param name="Dispatches">The lattices the boot's bakes handed the GPU.</param>
    /// <param name="LiveDispatches">The lattices among them of geometry the world made as it ran.</param>
    /// <param name="GroupsBaked">The groups that began a bake, live geometry apart.</param>
    /// <param name="LiveBaked">The groups that began a bake because an operand or a sampled field they read moved.</param>
    /// <param name="RungsMissed">The tiers a stored-only boot asked that the store lacked.</param>
    /// <param name="RungsMissedLive">The tiers among them asked by a sampled field's reader whose field then moved, which
    /// are live geometry's.</param>
    /// <param name="LoadsDeclined">The stored entries a stored-only boot could not read for want of memory.</param>
    /// <param name="RungsFilled">The tiers a ladder boot baked beyond its demand.</param>
    /// <param name="Loaded">The groups the boot's bakes loaded from the store, summed over every start it reported.</param>
    /// <param name="Missed">The tiers missed that a cache answers for, each with where the boot stood when it asked.</param>
    /// <param name="RefusedGroups">The groups whose last bake the engine refused, which the set lacks.</param>
    public sealed record BootReading(int Places, IReadOnlyList<string> Unsettled, long Dispatches, long LiveDispatches, long GroupsBaked, long LiveBaked, long RungsMissed, long RungsMissedLive, long LoadsDeclined, long RungsFilled, int Loaded, IReadOnlyList<MissedTier> Missed, int RefusedGroups = 0) {
        /// <summary>Gets whether the boot took from the store everything a cache can hold: no lattice dispatched and
        /// no group baked but for geometry the world made as it ran, and no tier missed but live geometry's.</summary>
        public bool Hits => ((Dispatches == LiveDispatches) && (GroupsBaked == 0L) && (RungsMissed == RungsMissedLive));

        /// <summary>Describes the counts in one line, as the verb prints them.</summary>
        /// <returns>The line.</returns>
        public string Describe() => string.Create(provider: CultureInfo.InvariantCulture, handler: $"dispatches {Dispatches} ({LiveDispatches} live), groups baked {GroupsBaked} ({LiveBaked} more live), tiers missed {RungsMissed} ({RungsMissedLive} live), loads declined {LoadsDeclined}, tiers filled {RungsFilled}, groups loaded {Loaded}");
        /// <summary>Names the first missed tiers a cache answers for: where the boot stood, the residency, the geometry,
        /// the tier asked and the tier drawn in its place.</summary>
        /// <param name="count">The most to name.</param>
        /// <returns>The fragment, or an empty string when none was missed.</returns>
        public string DescribeMissed(int count) {
            if (Missed.Count == 0) { return string.Empty; }

            var places = Missed.Select(selector: static missed => missed.Place).Distinct(comparer: StringComparer.Ordinal).Count();
            var geometries = Missed.Select(selector: static missed => missed.Geometry).Distinct(comparer: StringComparer.Ordinal).Count();

            return string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Missed.Sum(selector: static missed => missed.Times)} ask(s) of {geometries} geometr{((geometries == 1) ? "y" : "ies")} at {places} place(s): {string.Join(separator: "; ", values: Missed.Take(count: count).Select(selector: static missed => missed.ToString()))}{((Missed.Count > count) ? "; ..." : string.Empty)}");
        }
        /// <summary>Writes the reading as <c>player.json</c> records it.</summary>
        /// <returns>The object.</returns>
        public JsonObject ToJson() => new() {
            ["places"] = Places,
            ["settled"] = (Unsettled.Count == 0),
            ["refusedGroups"] = RefusedGroups,
            ["cacheWhole"] = Hits,
            ["unsettled"] = new JsonArray([.. Unsettled.Select(selector: static place => JsonValue.Create(value: place))]),
            ["dispatches"] = Dispatches,
            ["liveDispatches"] = LiveDispatches,
            ["groupsBaked"] = GroupsBaked,
            ["liveBaked"] = LiveBaked,
            ["tiersMissed"] = RungsMissed,
            ["tiersMissedLive"] = RungsMissedLive,
            ["loadsDeclined"] = LoadsDeclined,
            ["tiersFilled"] = RungsFilled,
            ["loaded"] = Loaded,
            ["missed"] = new JsonArray([.. Missed.Select(selector: static missed => missed.ToJson())]),
        };
    }

    /// <summary>A tier a stored-only boot asked that the store lacked, as its engine named it
    /// (<c>[sdf.mesh-bake] rung-missed</c>): the fill's guarantee is that a check asks only for tiers the fill produced,
    /// and each of these breaks it.</summary>
    /// <param name="Place">Where the boot stood: an authored spawn point, or its spawn.</param>
    /// <param name="Residency">The residency that asked.</param>
    /// <param name="Geometry">The geometry asked, at the tier asked: its store entry's name.</param>
    /// <param name="Shape">The shape, which every tier of the geometry shares.</param>
    /// <param name="Reads">The frame inputs the geometry reads, or <c>none</c>.</param>
    /// <param name="Asked">The tier asked.</param>
    /// <param name="Drawn">The stored tier drawn in its place.</param>
    /// <param name="Tiers">The geometry's ladder, finest to coarsest.</param>
    /// <param name="Times">How many times the boot asked it there.</param>
    public sealed record MissedTier(string Place, string Residency, string Geometry, string Shape, string Reads, int Asked, int Drawn, string Tiers, int Times) {
        /// <inheritdoc/>
        public override string ToString() => string.Create(provider: CultureInfo.InvariantCulture, handler: $"at {Place} {Residency} geometry {Geometry} (reads {Reads}) asked tier {Asked} of {Tiers}, drew {Drawn}{((Times > 1) ? $", {Times} times" : string.Empty)}");
        /// <summary>Writes the tier as <c>player.json</c> records it.</summary>
        /// <returns>The object.</returns>
        public JsonObject ToJson() => new() {
            ["place"] = Place, ["residency"] = Residency, ["geometry"] = Geometry, ["shape"] = Shape, ["reads"] = Reads,
            ["asked"] = Asked, ["drawn"] = Drawn, ["tiers"] = Tiers, ["times"] = Times,
        };
    }

    // One windowed boot of the published engine with the folder's own cache root, under a mesh cache policy
    // (--mesh-cache): it applies the target's device profile (whose memory bars set the mesh budget) at the target's
    // window size, waits for its bakes to settle where it spawns, then poses the first body at each authored place in
    // turn and waits again there, so every residency a place opens is drawn. A place that does not settle ends the
    // visits, since the boot's answer is already no. The counts are read from the engine's own counters once the last
    // wait ends, so a settle is told apart from a bake: a boot can settle having baked, and can bake nothing while its
    // detail still moves between stored tiers.
    private static BootReading Boot(WorldBackendPreference backend, BakeTarget target, string policy, IReadOnlyList<string> places, string output, string world, string logs, int bakeSeconds, string pass) {
        var name = $"{WorldBackendTokens.Token(backend: backend)}-{target.Profile}-{target.Width}x{target.Height}";
        var directory = Path.Combine(path1: logs, path2: $"{pass}-{name}");
        // The World's own exit backstop, should the verb die: the verb ends the boot itself. A place waits again for as long as
        // its bakes still land (a fill's first place bakes the whole world's tiers), so no count of waits bounds it.
        var deadline = TimeSpan.FromSeconds(seconds: Math.Max(val1: 7200L, val2: (300L + ((places.Count + 1L) * (bakeSeconds + 90L)))));
        var request = new WorldLaunchRequest(Artifact: Path.Combine(path1: output, path2: "Puck.World.dll"), Step: Verb) {
            Arguments = ["--width", target.Width.ToString(provider: CultureInfo.InvariantCulture), "--height", target.Height.ToString(provider: CultureInfo.InvariantCulture),
                "--cache-dir", Path.Combine(path1: output, path2: CacheName), "--mesh-cache", policy],
            Backend = backend,
            ExitAfterSeconds = WorldLaunch.Backstop(deadline: deadline),
            Shape = WorldShape.Windowed,
            StateDirectory = Path.Combine(path1: directory, path2: "state"),
            WorkingDirectory = output,
            World = world,
        };

        Console.WriteLine(value: $"{Verb}: {pass} {name} ({policy}, {places.Count} places).");

        WorldProcess started;

        using (var launch = WorldLaunch.Admit(request: request)) {
            started = launch.Start(logDirectory: directory);
        }
        using var process = started;

        try {
            _ = process.RunScript(lines: ["world.wait ready 300"], timeout: TimeSpan.FromSeconds(seconds: 320));
            if (!string.Equals(a: target.Profile, b: "auto", comparisonType: StringComparison.Ordinal)) {
                var applied = process.RunScript(lines: [$"world.device-profile {target.Profile}"], timeout: TimeSpan.FromSeconds(seconds: 60));

                var answer = applied.Lines.LastOrDefault(predicate: static line => line.Text.StartsWith(comparisonType: StringComparison.Ordinal, value: "[world.device-profile:"))?.Text;

                if ((answer is null) || answer.Contains(value: "authors no profile", comparisonType: StringComparison.Ordinal)) {
                    throw new InvalidOperationException(message: $"{name}: the World did not apply the profile {target.Profile}: {answer ?? "no answer"}");
                }
                Console.WriteLine(value: $"{Verb}: {answer}");
            }

            var unsettled = new List<string>();
            var stood = 0;
            // The tiers the boot missed, by where it stood, its geometry and the tier asked, and the reader geometries the
            // engine then named live; read from the boot's lines since the last place (Collect).
            var missed = new Dictionary<(string Place, string Residency, string Geometry, int Asked), MissedTier>();
            var live = new HashSet<string>(comparer: StringComparer.Ordinal);
            var collected = 0;

            void Collect(string place) {
                var rows = process.LinesFrom(from: collected);

                collected += rows.Count;
                foreach (var row in rows) {
                    var text = row.Text;

                    if (text.StartsWith(comparisonType: StringComparison.Ordinal, value: "[sdf.mesh-bake] rung-missed-live ")) {
                        _ = live.Add(item: CliLineFields.Field(line: text, name: "geometry") ?? string.Empty);
                        continue;
                    }
                    if (!text.StartsWith(comparisonType: StringComparison.Ordinal, value: "[sdf.mesh-bake] rung-missed ")) { continue; }

                    var residency = (CliLineFields.Field(line: text, name: "residency") ?? "?");
                    var geometry = (CliLineFields.Field(line: text, name: "geometry") ?? "?");
                    var asked = CliLineFields.Count(line: text, name: "asked");
                    var key = (place, residency, geometry, asked);

                    missed[key] = (missed.TryGetValue(key: key, value: out var seen)
                        ? (seen with { Times = (seen.Times + 1) })
                        : new MissedTier(
                            Asked: asked,
                            Drawn: CliLineFields.Count(line: text, name: "drawn"),
                            Geometry: geometry,
                            Place: place,
                            Reads: (CliLineFields.Field(line: text, name: "reads") ?? "none"),
                            Residency: residency,
                            Shape: (CliLineFields.Field(line: text, name: "shape") ?? "?"),
                            Tiers: (CliLineFields.Field(line: text, name: "tiers") ?? "?"),
                            Times: 1
                        ));
                }
            }

            // The groups whose last bake the engine refused, so the set lacks them: a set baked with refusals is partial.
            int Refused() {
                var last = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

                foreach (var row in process.LinesFrom(from: 0)) {
                    if (!row.Text.StartsWith(comparisonType: StringComparison.Ordinal, value: "[sdf.mesh-bake] bake-ended ")) { continue; }
                    last[$"{CliLineFields.Field(line: row.Text, name: "residency")}/{CliLineFields.Field(line: row.Text, name: "group")}"] = (CliLineFields.Field(line: row.Text, name: "outcome") ?? string.Empty);
                }
                return last.Values.Count(predicate: static outcome => outcome.EndsWith(comparisonType: StringComparison.Ordinal, value: "Refused"));
            }
            // The engine's own counts of what the boot has asked of its mesh cache so far.
            BootReading Read() {
                var counted = process.RunScript(lines: [$"world.counters {Puck.SdfVm.SdfMeshCache.SourceName}"], timeout: TimeSpan.FromSeconds(seconds: 60));

                long Counted(Puck.Abstractions.Counting.WorkKind kind) => (CountOf(kind: kind.Name, lines: counted.Lines.Select(selector: static line => line.Text))
                    ?? throw new InvalidOperationException(message: $"{name}: world.counters answered no {kind.Name}; its logs are in {CliPaths.ToDisplay(fullPath: directory)}."));

                return new BootReading(
                    Dispatches: Counted(kind: Puck.SdfVm.SdfMeshCache.Dispatches),
                    GroupsBaked: Counted(kind: Puck.SdfVm.SdfMeshCache.GroupsBaked),
                    LiveBaked: Counted(kind: Puck.SdfVm.SdfMeshCache.LiveBaked),
                    LiveDispatches: Counted(kind: Puck.SdfVm.SdfMeshCache.LiveDispatches),
                    Loaded: process.LinesFrom(from: 0).Where(predicate: static row => row.Text.StartsWith(comparisonType: StringComparison.Ordinal, value: "[sdf.mesh-bake] start ")).Sum(selector: static row => CliLineFields.Count(line: row.Text, name: "loading")),
                    LoadsDeclined: Counted(kind: Puck.SdfVm.SdfMeshCache.LoadsDeclined),
                    Missed: [.. missed.Values.Where(predicate: tier => !live.Contains(item: tier.Geometry))],
                    Places: stood,
                    RungsFilled: Counted(kind: Puck.SdfVm.SdfMeshCache.RungsFilled),
                    RungsMissed: Counted(kind: Puck.SdfVm.SdfMeshCache.RungsMissed),
                    RungsMissedLive: Counted(kind: Puck.SdfVm.SdfMeshCache.RungsMissedLive),
                    Unsettled: unsettled,
                    RefusedGroups: Refused()
                );
            }

            var before = Read();

            // Waits for the bakes where the body stands; false when they did not settle. A wait that released while
            // the bakes were still landing work (a fill's first place bakes the whole world's tiers, past one wait's
            // longest hold) waits again, for as long as each wait dispatched or filled more; one that released with
            // nothing landed since is the boot's answer.
            bool Settle(string place) {
                var settled = Wait(place: place);

                Collect(place: place);
                return settled;
            }
            bool Wait(string place) {
                stood++;
                // A place waits again while its bakes still land, for at most ten waits: a trickle of bakes the engine keeps
                // retrying would otherwise hold the boot for ever.
                for (var waits = 1; ; waits++) {
                    var mark = process.LineCount;

                    _ = process.RunScript(lines: [string.Create(provider: CultureInfo.InvariantCulture, handler: $"world.wait bakes {bakeSeconds}")], timeout: TimeSpan.FromSeconds(seconds: (bakeSeconds + 60)));

                    // The World also prints its settles on its own; only the wait's answer carries the release mark.
                    var answer = process.WaitFor(accept: static row => (row.Text.StartsWith(comparisonType: StringComparison.Ordinal, value: "[bakes:") && row.Text.Contains(value: Puck.World.WorldReadinessLines.ReleasedBy, comparisonType: StringComparison.Ordinal)), from: mark, timeout: TimeSpan.FromSeconds(seconds: 60));

                    if (answer is null) { throw new InvalidOperationException(message: $"{name}: world.wait bakes gave no answer at {place}; its logs are in {CliPaths.ToDisplay(fullPath: directory)}."); }
                    if (answer.Text.StartsWith(comparisonType: StringComparison.Ordinal, value: "[bakes: settled")) { return true; }

                    var after = Read();
                    var landed = ((after.Dispatches > before.Dispatches) || (after.RungsFilled > before.RungsFilled));

                    before = after;
                    if (landed && (waits < 10)) { continue; }

                    // The answer, with what holds each bake, without the residency reports it appends after them.
                    var report = answer.Text.IndexOf(value: " [sdf.mesh-bake]", comparisonType: StringComparison.Ordinal);

                    unsettled.Add(item: $"{place} ({((report > 0) ? answer.Text[..report] : answer.Text).Trim(trimChars: ['[', ']'])})");
                    return false;
                }
            }

            if (Settle(place: "its spawn")) {
                foreach (var place in places) {
                    _ = process.RunScript(lines: [$"body.pose spawn:{place} 0"], timeout: TimeSpan.FromSeconds(seconds: 60));
                    if (!Settle(place: place)) { break; }
                }
            }

            var reading = Read();

            Console.WriteLine(value: $"{Verb}: {pass} {name}: {((unsettled.Count == 0) ? $"settled at {stood} places" : $"not settled at {string.Join(separator: "; ", values: unsettled)}")}; {reading.Describe()}{((reading.Missed.Count > 0) ? $"; missed {reading.DescribeMissed(count: 8)}" : string.Empty)}");
            return reading;
        } finally {
            // A windowed World can outlive its quit; one that does not exit is stopped by its process.
            if (!process.Quit() || (process.WaitForExit(timeout: TimeSpan.FromSeconds(seconds: 60)) is null)) {
                process.Kill();
            }
        }
    }
    // A counter's lifetime total in world.counters' answer: the whole number after the kind's name on its line, the name
    // a whole token (rungs-missed is a prefix of rungs-missed-live).
    private static long? CountOf(IEnumerable<string> lines, string kind) {
        foreach (var line in lines) {
            var at = line.IndexOf(value: kind, comparisonType: StringComparison.Ordinal);

            if ((at < 0) || (((at + kind.Length) < line.Length) && !char.IsWhiteSpace(c: line[at + kind.Length]))) { continue; }
            var rest = line.AsSpan(start: (at + kind.Length));
            var first = rest.IndexOfAnyInRange(lowInclusive: '0', highInclusive: '9');

            if (first < 0) { continue; }
            var digits = rest[first..];
            var length = digits.IndexOfAnyExceptInRange(lowInclusive: '0', highInclusive: '9');

            if (long.TryParse(s: ((length < 0) ? digits : digits[..length]), provider: CultureInfo.InvariantCulture, result: out var value)) { return value; }
        }
        return null;
    }
    // The page a person reads who opens the folder: how to play, where their things are, and how to report a problem.
    private static void WriteReadme(string output, string world, string commit, IReadOnlyList<string> extensions, ShippedSignIn? signIn, string rid) {
        var windows = rid.StartsWith(comparisonType: StringComparison.Ordinal, value: "win");
        var executable = (windows ? "Puck.World.exe" : "./Puck.World");
        var setup = (windows ? "Puck.Launcher.Setup.exe" : "./Puck.Launcher.Setup");
        var official = Puck.Launcher.Release.OfficialRelease.Current;
        var joining = ((signIn is null)
            ? "This build carries no sign-in, so it plays offline and joins authorities that ask for none."
            : $"It can join the deployment it was made for, signing in through `{signIn.Type}`: `{executable} --connect <host:port> --authentication-config-file {SignInName}`.");
        var text = $$"""
            # Puck

            The engine, its runtime and the world `{{world}}`, for {{(windows ? "Windows" : "Linux")}}. It needs nothing else installed.

            ## Install

            Download the {{(windows ? "installer" : "file")}} from <{{official.Source}}/{{official.Channel}}/{{ChannelDownloads.Page}}> and open it. {{(windows
                ? "Puck installs, makes an icon and starts."
                : "Puck installs and makes an icon, and on SteamOS it is in your Steam library, ready for Gaming Mode.")}}
            It keeps itself up to date: a new version is fetched while you play and starts the next time.

            ## Play

            Start Puck with its icon. To play from this folder without installing, run `{{executable}}`. Neither needs a
            network. {{joining}}

            ## Your things

            Characters, worlds and settings are kept in the `saves` folder of your Puck folder
            ({{(windows ? "`%LOCALAPPDATA%\\Puck`" : "`~/.local/share/Puck`")}}), one folder for each channel, and the log of each run in `logs`. Updates,
            rollbacks and uninstalling leave both alone. This folder, run without installing, keeps its saves in
            `saves/unpacked`.

            ## When something goes wrong

            `{{setup}} --report` packs the logs of your last runs into one file to send. It holds no saves, keys or
            passwords. `{{setup}} --uninstall` removes Puck and leaves your saves.

            Built from commit `{{commit}}`{{((extensions.Count == 0) ? string.Empty : $" with {string.Join(separator: ", ", values: extensions)}")}}; `player.json` records how.
            """;

        File.WriteAllText(path: Path.Combine(path1: output, path2: "README.md"), contents: text.ReplaceLineEndings(replacementText: "\n") + "\n");
    }
    private static void ReportSizes(string output) {
        static long Bytes(string path) => (Directory.Exists(path: path)
            ? Directory.EnumerateFiles(path: path, searchOption: SearchOption.AllDirectories, searchPattern: "*").Sum(selector: static file => new FileInfo(fileName: file).Length)
            : 0L);

        var cache = Path.Combine(path1: output, path2: CacheName);
        string[] parts = ["worlds", "derived", LauncherName, "extensions", LogsName];
        var named = parts.Select(selector: part => Path.Combine(path1: output, path2: part)).Append(element: cache).ToHashSet(comparer: Puck.Abstractions.PuckPaths.Comparer);
        var engine = Directory.EnumerateFileSystemEntries(path: output)
            .Where(predicate: path => !named.Contains(item: path) && !string.Equals(a: Path.GetFileName(path: path), b: MarkerName, comparisonType: StringComparison.Ordinal))
            .Sum(selector: path => (File.Exists(path: path) ? new FileInfo(fileName: path).Length : Bytes(path: path)));

        Console.WriteLine(value: $"{Verb}: engine {Megabytes(bytes: engine)}");
        foreach (var part in parts) {
            Console.WriteLine(value: $"{Verb}: {part}/ {Megabytes(bytes: Bytes(path: Path.Combine(path1: output, path2: part)))}");
        }
        if (Directory.Exists(path: cache)) {
            foreach (var part in Directory.EnumerateDirectories(path: cache).Order(comparer: StringComparer.Ordinal)) {
                Console.WriteLine(value: $"{Verb}: {CacheName}/{Path.GetFileName(path: part)}/ {Megabytes(bytes: Bytes(path: part))}");
            }
        }
        Console.WriteLine(value: $"{Verb}: total {Megabytes(bytes: Bytes(path: output))} in {CliPaths.ToDisplay(fullPath: output)}");

        static string Megabytes(long bytes) => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{(bytes / 1048576.0):F1} MiB ({bytes:N0} bytes)");
    }
}
