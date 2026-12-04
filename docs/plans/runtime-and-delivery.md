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
1. **Consumer mesh-set reading and fill cost.** Run the next player release on the RTX 2060 across both backends at rest and over the benchmark route (`world.counters sdf.mesh-cache`, target zero `rungs-missed`, `groups-baked` limited to rule-generated dynamic geometry; *check:* the 2060's route reads zero `rungs-missed`, and its `groups-baked` are all geometry a rule made). Address three fill issues: (a) residencies unseen from authored spawn points need a spawn or fill door; (b) `SdfMeshCachePolicy.Ladder` fill runs slow under frame-budget pacing because tick-locked fill stalls on `SdfWorldResidency.MeshesPending`; (c) bound ladder finest tiers by reachable camera distance so full sets stop tripling demand-set bytes.
2. **First boot after update.** Measure cold first-boot time (`world.iteration` `first`/`shaded`) and driver pipeline compilation count on the RTX 2060; if slow, pre-compile device pipelines once during installer update apply. *Check:* the reading names the first boot's wait and its pipeline count, and the second boot of the same release builds no pipeline.
3. **Update download size.** Measure bytes fetched per release; weigh splitting framework and Puck composite ReadyToRun images (today one ~291 MB image rewritten on every Puck change) against JIT count. *Check:* the update's fetched bytes and the JIT count at `world.status`, both reported per release.
4. **Remaining JIT methods.** Capture a JIT event trace on the installed build's boot to attribute the ~4,100 remaining JIT methods by assembly and check whether any compile on the frame thread after frame 1. *Check:* the trace's methods are grouped by assembly and by whether the frame thread compiled them.
5. **Attributable consumer readings.** Include release version, cache-set identities (`PlayerBuildLayout.RecordName`, `update.status`), backend, size and device table in consumer readings, and confirm `gc-verbose` attaches to the self-contained installed process. *Check:* one reading from the 2060 carries each of those, and its trace opens.
6. **Linux player release.** Publish a `linux-x64` player release with a Vulkan cache set from a Linux runner for Steam Deck testing once the RTX 4070 meets its bars. *Check:* the channel lists a `linux-x64` release whose Vulkan set matches its build's identity.

*Check for the channel as a whole:* the release a push to `main` produces installs on the RTX 2060 machine through the player channel, updates in place when the next one lands, and boots on both backends with no source build, no cartridge compile and zero groups baked.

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
- Fix `AzureCommand.DeployWorldReleaseAsync` exit codes so `world release deploy` and `rollback` return 1 on failed check and 2 on refusal (matching `qualify`).

*Check:* A-to-B deployment, play under B, B-to-A rollback, and continuation under A preserve inventory, identity, population, clocks, random state, supported machine state, live edits, and completed transfers, compared before the next tick; unsupported state, a conflicting authored row, a missing predecessor image, an unresolved external transfer, or a stale fence produces a named refusal and no partial installation; failure at each durable phase, a delayed old writer, and a retry after runner loss preserve exclusive ownership; a post-commit failure never auto-recovers to an older save. The operator exercise (prepare B, deploy B, inspect status, play, roll back, reconnect, verify progress) completes through the supported CLI with no manual blob edits, and repeats with an interrupted deployment and an interrupted rollback.

## Evidence package (last, against one candidate)

Audit duplicated metadata across `CartridgeStateLayout` and `CartridgeEffects`, run CGB/AGB and language-tool regression matrices plus bounded large-input lowering/cancellation measurements, and verify one packaged `Puck.World` candidate end-to-end (save, open, build, export, play, named machine ops, restart persistence, refusals, clean shutdown).

## No-GC runtime direction (long-term foundation)

`MemoryAccount` and `OwnedBuffer` are in. When a custom bare-metal host removes stock .NET GC from hot paths, preserve `OwnedBuffer` oversize ownership and `MemoryAccount` reservation contracts over `mimalloc` without relying on GC finalization.

---

[Plans](README.md) · [Decisions](../decisions/runtime-and-delivery.md) · [Open items](open-items.md#delivery-launcher-and-ci)
