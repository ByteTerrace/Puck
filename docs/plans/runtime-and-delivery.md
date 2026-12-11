# Runtime and delivery

End-to-end delivery from authored `worlds/<id>/` asset packages through derived caches, the player build and channel, hosted release pairs, and the presentation view. Settled choices live in [runtime-and-delivery decisions](../decisions/runtime-and-delivery.md).

## Asset packages

`puck.asset-package.v1` resolution (`--world <folder>`), `puck compile --tree`, `puck official`, `puck azure` and `puck world player` exist. Remaining steps:
1. Supply window title and icon from `manifest.json` (`branding/` copies in package); refuse world overrides.
2. Scope `puck official` per package (`<out>/<id>/<channel>/manifest.json`) over a shared `objects/sha256` store, reading identity, channels and publication base from the manifest.
3. Have the release manifest pin package content and required extensions so desktop artifacts carry no bundled content (replacing today's content-bearing player folder).
4. Write and test the external-package authoring procedure from an empty folder to a booting world.

*Check:* `puck official build --worlds worlds/debug` then `puck official verify` passes; `puck azure build` produces a bundle with no hard-coded package name or channel. For the delivery as a whole: `puck_world_start` boots the debug package from its folder with `world`, and the same start without one refuses and names what it needs; every chunk derived fresh equals the chunk the cache holds, and a debug-world boot from its sources and from its compiled world agree on `stateHash` at a fixed tick.

## The player build and its channel

`puck world player`, `puck world caches produce/fetch`, composite ReadyToRun publish, and the Azure `player` release job exist. Remaining steps:
1. **Consumer mesh-set reading and fill cost.** Run the next player release on the RTX 2060 across both backends at rest and over the benchmark route (`world.counters sdf.mesh-cache`, target zero `rungs-missed`, `groups-baked` limited to rule-generated dynamic geometry; *check:* the 2060's route reads zero `rungs-missed`, and its `groups-baked` are all geometry a rule made). Address three fill issues: (a) residencies unseen from authored spawn points need a spawn or fill door; (b) `SdfMeshCachePolicy.Ladder` fill runs slow under frame-budget pacing because tick-locked fill stalls on `SdfWorldResidency.MeshesPending`, and under the ladder policy `world.wait ready` times out for the same reason; (c) bound ladder finest tiers by reachable camera distance so full sets stop tripling demand-set bytes.
2. **First boot after update.** Measure cold first-boot time (`world.iteration` `first`/`shaded`) and driver pipeline compilation count on the RTX 2060; if slow, pre-compile device pipelines once during installer update apply. *Check:* the reading names the first boot's wait and its pipeline count, and the second boot of the same release builds no pipeline.
3. **Update download size.** Measure bytes fetched per release. Composite ReadyToRun puts framework and Puck in one image of a few hundred megabytes (`Puck.World.r2r.dll`), re-downloaded whole on every engine change: read whether the framework's composite can compile apart while keeping precompiled generic instantiations, and otherwise weigh the download against the JIT count it saves. *Check:* the update's fetched bytes and the JIT count at `world.status`, both reported per release.
4. **Remaining JIT methods.** Capture a JIT event trace on the installed build's boot to attribute the ~4,100 remaining JIT methods by assembly and check whether any compile on the frame thread after frame 1. *Check:* the trace's methods are grouped by assembly and by whether the frame thread compiled them.
5. **Attributable consumer readings.** Include release version, cache-set identities (`PlayerBuildLayout.RecordName`, `update.status`), backend, size and device table in consumer readings, and confirm `gc-verbose` attaches to the self-contained installed process. *Check:* one reading from the 2060 carries each of those, and its trace opens.
6. **Linux player release.** Publish a `linux-x64` player release with a Vulkan cache set from a Linux runner for Steam Deck testing once the RTX 4070 meets its bars. *Check:* the channel lists a `linux-x64` release whose Vulkan set matches its build's identity.

*Check for the channel as a whole:* the release a push to `main` produces installs on the RTX 2060 machine through the player channel, updates in place when the next one lands, and boots on both backends with no source build, no cartridge compile and zero groups baked.

### The cache sets

The next release needs its cache sets (open items'
[the release](open-items.md#the-release), step 1) before the RTX 2060 boots it.

- [high] **The first cache-set upload is unproven.** Both backends' fills and
  all four target checks (`rtx2060@1920x1080`, `rtx4070@2560x1440`) have run
  complete on the 4070; owed before the 2060's reading is that set written to
  the deployment's storage (`puck world caches produce <folder> --host azure`,
  the lead's). `produce --host azure` signs in as the owner's Azure CLI
  account, which holds Storage Blob Data Contributor on the official-content
  container, limited to `public/puck/official/releases`, granted by hand
  outside the Bicep so the owner can remove it
  ([CI](../development/ci.md#the-player-channel)). The deployment is in the
  `byteterrace-mpn` subscription, not the CLI's default. The first `produce`
  from the commit pushed to `main` proves the upload; a GPU runner in CI would
  write under the publishing identity instead. Check: `rungs-missed` less
  `rungs-missed-live` is zero; an unsettled check names what holds each bake
  in `player.json`'s `unsettled` (`SdfMeshPathBake.DescribeUnsettled`), a
  missing one each tier in `missed`.
- [high] **The bake identity follows the emitted bytecode.**
  `SdfMeshBakeIdentity` hashes each backend's bytecode, so CI and the lead
  machine computed different D3D12 identities for one commit while Vulkan
  agreed, and DXIL and SPIR-V name two sets of the same meshes. Pin and verify
  the DXC both use, or hash the shader source and the compiler's identity.
  Naming a set by the kernels' source and compiler would also let one set
  serve both backends, halving the fill and the shipped bytes, if the
  backends' bakes agree within the still tolerance; measure that on one world
  first.
- [high] **A first player install downloads several gigabytes of baked
  meshes**, both backends' sets of the whole ladder
  ([decision](../decisions/runtime-and-delivery.md#the-player-channel)). Next:
  a set sized to what each target asks (step 1's bound on the finest tier),
  and an install taking only its own backend's set, weighed against a mesh
  being a cache a player could derive. At scale a hub of a dozen worlds cannot
  ship every set in one download: fetch a set by content pin when a door to
  its world opens (the shared product naming of [the cold bake](iteration.md)'s
  step 4).
- [medium] The fill cannot run on a CPU-only runner: WARP's identity matches,
  but the fill boots a window and bakes at a software pace. Needs a
  device-holding boot without a window and a bake fast enough for a CI job.
- [medium · unconfirmed] A D3D12 fill and a 2060 check lost the device with
  `DXGI_ERROR_INVALID_CALL` (first at `SdfMeshOcclusion.EnsureBuffers`'
  `CreatePlacedResource`) while another World held nearly all GPU memory; two
  `--debug-layers basic` boots reported nothing. Check: a D3D12 player build
  beside a World holding most of the GPU's memory, under `--debug-layers basic`.
- [medium] The launcher's install and update of a build carrying a whole set
  has not run under the stored policy.
- [high] The rim slope by the glacier draws as large flat facets up close on
  every build. The north-west sector is one static union group whose final
  lattice is capped (`SdfMeshPathBake.UnionFinal`): its mesh reads a 3.68 m
  cell (`puck mesh audit --prototype valley-north-west`), so no demanded tier
  refines near the eye. The terrain tiles lift it
  ([the terrain pass](terrain-pass.md), step 2, on the streaming plan's step
  10). Still to read: whether the glacier's own ice edges are the same limit
  (`--prototype glacier`).

## Deployment, launcher and CI

The order: [the release](open-items.md#the-release), the checks on the
deployed worker below, then the RTX 2060's hosted leg; then the silo's cold
activation, CI's steady state, the shader cache and the GC-hole retirement.

- [high, M1] **The next release from `main`**: no release has passed its
  public probe, and no player build has reached the 2060 through the hosted
  channel ([decision](../decisions/runtime-and-delivery.md#releases)). It runs
  for the first time the reconcile's skip of unchanged inputs, the
  one-Run-Command worker probe, the side-by-side qualification pairs and the
  `azure.monitor` sink, whose records must reach Application Insights'
  `traces` from a worker then deleted. Afterwards check that a Spot eviction
  recovers (`az vm simulate-eviction`) and that a worker rebooted in place
  comes back guarded (the `puck-world.service` unit runs no release guard on a
  reboot).
- [high] **A player without the Azure CLI signing in is unproven.** The
  channel ships `Puck.World.Azure` and `EntraSignIn` falls back to a
  system-browser credential with a persisted token cache
  (`EntraSignIn.InteractiveTokenAcquisitionTimeout`). Check: a clean install
  with no Azure CLI signs in through the browser and is admitted, and a second
  start renews without a prompt; if it prompts, persist the credential's
  `AuthenticationRecord` beside the cache.
- [medium] `Puck.Launcher.Setup.exe` carries no Authenticode signature; the
  channel's own signature covers the release, and an OS-level signature is the
  distributor's choice with a certificate the owner provides.
- [medium] **Release time**: the reconcile skip, worker probe and
  qualification pairs ([CI](../development/ci.md#azure-production-deployment))
  are unmeasured; weigh whether a bootstrap needs both qualification pairs, and
  whether reusing the worker VM beats a fresh one each deploy.
- [medium] A host refusing a release's admission gives no reason
  (`WorldSiloHost.PublishManagedReleaseAdmissionAsync`): carry it to the
  release's report.
- [medium] The host release installs `Puck.Mcp` twice (an assembly the CLI
  carries and `--extension src/Puck.Mcp` in `.github/workflows/azure.yml`),
  which can split a type across load contexts: install it once. CI's host
  smoke (`puck azure test-world-host`) does not boot the Azure blob store
  production runs.
- [low] An idle row keeps its retention failure count (`WorldSiloHost`'s
  `RetentionFailures`), so health can report an ended failure.
- [low] The CI publishing identity can read the stored TLS state under the
  owner's container: exclude that prefix from its role in the Template Spec.
- [low] Whether Caddy's MCP TLS front logs the load balancer's TCP probe of
  8443 as handshake noise is unverified.
- [low] Workers sharing one MCP hostname keep their own Caddy TLS state
  (`WorldHostTlsKeeper` reconciles every ten minutes), so both may renew. If
  many workers share a hostname, weigh a Caddy storage module making the store
  Caddy's live storage (`lnr0626/certmagic-azureblob`, MIT, young, needs a
  custom `xcaddy` build).
- [medium] A world whose checkpoint saved a running machine's image cannot
  activate when the host cannot prepare that machine (`WorldMachineHost`'s
  `CheckpointRestore.Validate`): bring the world up
  with that machine refused and keep its saved row in the next checkpoint.
- [medium] Cold silo activation spends most of its time in storage and
  definition admission before checkpoint decode (`WorldSiloHost`'s timers,
  `WorldAuthorityBlobStore`): profile cold against warm on a quiet machine. The
  host release is plain IL (`puck world host build` publishes the CLI without
  ReadyToRun).
- [low] A silo on Windows registers no precision waiter (`WorldSiloApplication`
  adds only Linux's), falling back to `HostWaits.Until`'s sleep loop: register
  it as `WorldBootComposition` does.
- [medium] A checkpoint carries the whole world document, twice once base and
  live differ (`WorldServerCheckpoint.DefinitionJson`, `BaseDefinitionJson`),
  and a silo re-uploads it every cadence. The hub plan's step H7e takes the
  documents out of the checkpoint codec, each consumer supplying its
  definition ([durable images](hub-and-saves.md#steps)); the silo's supply is
  documents stored by content hash beside the checkpoint.
- [low] The official tree (`puck official build --worlds worlds/debug`) ships
  only the package's own sources; carry the packages it imports, as
  `compile --tree worlds` does.
- [low] Outside the launcher's confinement: `ContentAddressedUpdateStager`
  deletes a corrupt cached object by path and `ContentAddressedStore` writes by
  path, both under `update.lock`.
- CI's steady state: one serial producer, then four shards; packing and
  publishing could overlap, and a shard could restore only its own assemblies'
  outputs ([CI](../development/ci.md#build-and-validate)).
- Finish the shared shader cache ([freshness](../reference/shaders.md#freshness)):
  no run has shown the restored Windows build, host release build and a
  repeated `shader-bytecode` job compiling nothing; a local cache evicts only on
  `puck shaders cache prune`; toolchain identity misses native-loader
  overrides.
- Retire the JIT GC-hole workaround: `DirectXCommandListRecorder.RecordBackBuffer`
  is compiled with `NoOptimization` until the SDK carries a fixed JIT
  ([toolchain cautions](../development/contributing.md#hardware-and-toolchain-cautions));
  on each SDK bump scan a running World's jitted methods first.

## The ROM and firmware ledger

`roms/manifest.json` (`puck.roms.v1`), `puck roms` (`--check`, `fetch`, `locate <id>`) and `CorpusManifest`:
1. Split `firmware` entries by origin (hand-authored replacement source stays in git with license; program-generated firmware derives on demand with `--verify` deleted; prewarmed for player builds). Move open conformance suites into `corpus` entries and delete the three `corpora.json` files. Add `external` entries for local-only user images.
2. Make `puck roms --check` fail on any tracked ROM extension or valid GB/GBA header absent from the ledger or a product manifest; key corpus cache by manifest hash.
3. Accept ledger ids alongside paths in `--bios`, `--accuracy-suite`, `--boot`, `bios=` and `firmware.path` from one local store, skipping explicitly when absent.

*Check:* a case-insensitive `puck search -M 0` for a commercial game's name (outside git history and `experimental/`) finds nothing; no test returns early on an environment variable; `puck roms --check` passes and fails on an unregistered ROM; both batteries fetch their corpora through the verb and run on committed and fetched sources alone.

## Compiled worlds

`<name>.puckb` container (`PbakBundle`) and `DEFN` chunk exist (`CompiledWorldChunks` keyed by `CodeClosure`). Every chunk that lands carries one check: for every shipped world, each product derived fresh equals the product loaded from the compiled world byte for byte.
- **Container gaps:** store a local validation receipt to skip re-validation on local hits; record neighbour/CPU inputs via `ReadInput`; wire hosted async load, replay drive, checkpoints and instance starts; evict deleted documents from the per-user compiled-world cache.
- **Shader package key:** add the packaging code's call-graph fingerprint to `ShaderPackager.KeyOf` so a packager code edit misses stale packages. *Check:* a packaging-code change misses the package stored under the earlier key and loads the rebuilt one.
- **Paused chunks (`PLCE`, `SOLD`, `NAVB`, `TOPO`, `POPL`, `TBLS`, `RULE`, `ROMS`, `WASM`, `FONT`, `SCNE`, `AUDI`):** build only after a boot/edit profile proves a real saving; remove duplicated derivations (channels, distribution offsets, double solid builds) regardless.

## The presentation view

Presentation state values (`WorldDocumentStateView`, `WorldStateMirror`, `IWorldStateView`) and `FieldRegions` hydration exist. Five cuts remain in dependency order:
1. **Conformance law and disclosure round trip.** Verify colocated and encode/decode `WorldProjection` views answer every query identically across all shipped worlds, ticks, recipients and cell kinds (`Compose` / `TryToDefinition`). *Check:* a composed projection carries the document's field regions and a hydrated one rebuilds the lattice; a disclosed observation of each cell kind survives the round trip; the conformance law is green over every shipped world and red when one member is broken.
2. **Static sections as disclosure decisions.** Decide and wire compose/hydrate arms for `Curves`, `Markers`, `SeatModes`, `Text`, `Theme`, `Icons` and world seed (`Generation`). *Check:* the conformance law extended per member; a presentation-tier peer draws marker chips, follows a camera path, binds a seat mode, lays out screen text and resolves theme tokens on the real executable.
3. **Target registers and authoring envelope.** Either disclose `TargetRegisters` statically or move cone lock resolution to the authority; recompute unauthored envelope limits (`Authoring.MaxPlacementScale`, headroom, `DerivedFaceScreens`) from disclosed rows. *Check:* a designation from a view-only client reaches the same subject the by-reference client picks, on the real executable; a peer sizes the same screen and placement reservations as the authority, for both the derived and the authored policy.
4. **Bound state as per-recipient observations.** Deliver presentation-manifest rows via filtered observation regions (shared public region, per-recipient restricted regions); bring `BindableScalar` and `BindableColor` under `WorldStateDisclosure.ValidateBindings`; refuse ordered-zone dynamic audiences at validation. *Check:* on the debug world, a HUD gauge bound to the opposing rank row draws its fallback, the owning seat's draws the value, and a rule writing the reveal row mid-run flips the first; `ValidateBindings` refuses a `BindableScalar` naming a restricted row; a `state.<row>` gauge resolves over a presentation-tier link on the real executable.
5. **Primary client onto the view; produce reads no server state.** Route `WorldOutputHub` / `WorldClient` through a zero-copy filtered colocated view (whole-document capability reserved for console, capture, save, boot). Publish `IWorldAdjacencySource` as an immutable tick snapshot, resolve `WorldScreenBinder` machine/instance tables once per tick, move all other `server.Definition`/`Grants`/`Population`/`Machines` reads off produce, and guard with `[Conditional("DEBUG")]` assertions around produce. *Check:* `puck references WorldDefinition` over `src/Puck.World.Client` names the view's own surface and the tool capability, nothing else; a debug build of the windowed debug World under the guard runs the sweep's tour, a cabinet engaged and reset, a `world.instance.stop` of a visible instance and a crossing and back with no throw; `puck sweep` exits 0 over the debug world; frame time and steady-state allocation at the colocated seam are unregressed over one authored workload.
- **Gated prototype — still views on client change records:** only if the [produce breakdown](engine-job-system.md#frame-thread-measurements-owed) shows capturing unchanged shown views is a real cost, track a secondary change vector (accounting for clock-driven skies and pre-pack changes, keeping boot-world capture and the frame-standing decision intact) and audit every skip against a full capture/pack. *Check:* for a world shown through a window or on a screen whose own scene is still, produce falls to upkeep with zero audit disagreements over the route (a running cartridge with a still camera, settling lighting, a sky over a quiet network, a state value easing on a quiet delivery, a view resumed after a long gap); captures are counted by residency and by cause with each consumer's changed inputs recorded; a settled view that captures for no recorded cause, or a skip the full decision would have redrawn, shows the claim false.

## Release pairs (frozen until first shipped release)

Maintenance and recovery sequence landed. Remaining work once a release ships:
- Group-scoped restore refusing unreconcilable external transfers/durable effects; preservation rules for non-metadata definition deltas (`WorldReleaseCoordinator.FindDefinitionResetAsync` resets scratch state today).
- `puck world release qualify` over packaged images and Azure acceptance, including boot-anchored qualification for uncheckpointed machine state (applied screen operations, live coupled links, enabled rewind history).
- Fix the exit codes of `world release deploy` and `rollback` so they return 1 on a failed check and 2 on a refusal (matching `qualify`): their actions in `WorldReleaseCommand` map every unsuccessful `WorldReleaseRunResult` to `CliExit.Failed`.

*Check:* A-to-B deployment, play under B, B-to-A rollback, and continuation under A preserve inventory, identity, population, clocks, random state, supported machine state, live edits, and completed transfers, compared before the next tick; unsupported state, a conflicting authored row, a missing predecessor image, an unresolved external transfer, or a stale fence produces a named refusal and no partial installation; failure at each durable phase, a delayed old writer, and a retry after runner loss preserve exclusive ownership; a post-commit failure never auto-recovers to an older save. The operator exercise (prepare B, deploy B, inspect status, play, roll back, reconnect, verify progress) completes through the supported CLI with no manual blob edits, and repeats with an interrupted deployment and an interrupted rollback.

## Evidence package (last, against one candidate)

Audit duplicated metadata across `CartridgeStateLayout` and `CartridgeEffects`, run CGB/AGB and language-tool regression matrices plus bounded large-input lowering/cancellation measurements, and verify one packaged `Puck.World` candidate end-to-end (save, open, build, export, play, named machine ops, restart persistence, refusals, clean shutdown).

## No-GC runtime direction (long-term foundation)

`MemoryAccount` and `OwnedBuffer` are in. When a custom bare-metal host removes stock .NET GC from hot paths, preserve `OwnedBuffer` oversize ownership and `MemoryAccount` reservation contracts over `mimalloc` without relying on GC finalization.

---

[Plans](README.md) · [Decisions](../decisions/runtime-and-delivery.md) · [Provider independence](open-items.md#provider-independence)
