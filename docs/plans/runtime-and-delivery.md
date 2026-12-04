# Runtime and delivery

End-to-end delivery from authored `worlds/<id>/` asset packages through derived caches, the player build and channel, hosted release pairs, and the presentation view. Settled choices live in [runtime-and-delivery decisions](../decisions/runtime-and-delivery.md).

## Asset packages

`puck.asset-package.v1` resolution (`--world <folder>`), `puck compile --tree`, `puck official`, `puck azure` and `puck world player` exist. Remaining steps:
1. Supply window title and icon from `manifest.json` (`branding/` copies in package); refuse world overrides.
2. Scope `puck official` per package (`<out>/<id>/<channel>/manifest.json`) over a shared `objects/sha256` store, reading identity, channels and publication base from the manifest.
3. Have the release manifest pin package content and required extensions so desktop artifacts carry no bundled content (replacing today's content-bearing player folder).
4. Write and test the external-package authoring procedure from an empty folder to a booting world.

## The player build and its channel

`puck world player`, `puck world caches produce/fetch`, composite ReadyToRun publish, and the Azure `player` release job exist. Remaining steps:
1. **Consumer mesh-set reading and fill cost.** Run the next player release on the RTX 2060 across both backends at rest and over the benchmark route (`world.counters sdf.mesh-cache`, target zero `rungs-missed`, `groups-baked` limited to rule-generated dynamic geometry). Address three fill issues: (a) residencies unseen from authored spawn points need a spawn or fill door; (b) `SdfMeshCachePolicy.Ladder` fill runs slow under frame-budget pacing because tick-locked fill stalls on `SdfWorldResidency.MeshesPending`; (c) bound ladder finest tiers by reachable camera distance so full sets stop tripling demand-set bytes.
2. **First boot after update.** Measure cold first-boot time (`world.iteration` `first`/`shaded`) and driver pipeline compilation count on the RTX 2060; if slow, pre-compile device pipelines once during installer update apply.
3. **Update download size.** Measure bytes fetched per release; weigh splitting framework and Puck composite ReadyToRun images (today one ~291 MB image rewritten on every Puck change) against JIT count.
4. **Remaining JIT methods.** Capture a JIT event trace on the installed build's boot to attribute the ~4,100 remaining JIT methods by assembly and check whether any compile on the frame thread after frame 1.
5. **Attributable consumer readings.** Include release version, cache-set identities (`PlayerBuildLayout.RecordName`, `update.status`), backend, size and device table in consumer readings, and confirm `gc-verbose` attaches to the self-contained installed process.
6. **Linux player release.** Publish a `linux-x64` player release with a Vulkan cache set from a Linux runner for Steam Deck testing once the RTX 4070 meets its bars.

## The ROM and firmware ledger

`roms/manifest.json` (`puck.roms.v1`), `puck roms` (`--check`, `fetch`, `locate <id>`) and `CorpusManifest`:
1. Split `firmware` entries by origin (hand-authored replacement source stays in git with license; program-generated firmware derives on demand with `--verify` deleted; prewarmed for player builds). Move open conformance suites into `corpus` entries and delete the three `corpora.json` files. Add `external` entries for local-only user images.
2. Make `puck roms --check` fail on any tracked ROM extension or valid GB/GBA header absent from the ledger or a product manifest; key corpus cache by manifest hash.
3. Accept ledger ids alongside paths in `--bios`, `--accuracy-suite`, `--boot`, `bios=` and `firmware.path` from one local store, skipping explicitly when absent.

## Compiled worlds

`<name>.puckb` container (`PbakBundle`) and `DEFN` chunk exist (`CompiledWorldChunks` keyed by `CodeClosure`).
- **Container gaps:** store a local validation receipt to skip re-validation on local hits; record neighbour/CPU inputs via `ReadInput`; wire hosted async load, replay drive, checkpoints and instance starts; evict deleted documents from the per-user compiled-world cache.
- **Shader package key:** add the packaging code's call-graph fingerprint to `ShaderPackager.KeyOf` so a packager code edit misses stale packages.
- **Paused chunks (`PLCE`, `SOLD`, `NAVB`, `TOPO`, `POPL`, `TBLS`, `RULE`, `ROMS`, `WASM`, `FONT`, `SCNE`, `AUDI`):** build only after a boot/edit profile proves a real saving; remove duplicated derivations (channels, distribution offsets, double solid builds) regardless.

## The presentation view

Presentation state values (`WorldDocumentStateView`, `WorldStateMirror`, `IWorldStateView`) and `FieldRegions` hydration exist. Five cuts remain in dependency order:
1. **Conformance law and disclosure round trip.** Verify colocated and encode/decode `WorldProjection` views answer every query identically across all shipped worlds, ticks, recipients and cell kinds (`Compose` / `TryToDefinition`).
2. **Static sections as disclosure decisions.** Decide and wire compose/hydrate arms for `Curves`, `Markers`, `SeatModes`, `Text`, `Theme`, `Icons` and world seed (`Generation`).
3. **Target registers and authoring envelope.** Either disclose `TargetRegisters` statically or move cone lock resolution to the authority; recompute unauthored envelope limits (`Authoring.MaxPlacementScale`, headroom, `DerivedFaceScreens`) from disclosed rows.
4. **Bound state as per-recipient observations.** Deliver presentation-manifest rows via filtered observation regions (shared public region, per-recipient restricted regions); bring `BindableScalar` and `BindableColor` under `WorldStateDisclosure.ValidateBindings`; refuse ordered-zone dynamic audiences at validation.
5. **Primary client onto the view; produce reads no server state.** Route `WorldOutputHub` / `WorldClient` through a zero-copy filtered colocated view (whole-document capability reserved for console, capture, save, boot). Publish `IWorldAdjacencySource` as an immutable tick snapshot, resolve `WorldScreenBinder` machine/instance tables once per tick, move all other `server.Definition`/`Grants`/`Population`/`Machines` reads off produce, and guard with `[Conditional("DEBUG")]` assertions around produce.
- **Gated prototype — still views on client change records:** only if the [produce breakdown](engine-job-system.md#frame-thread-measurements-owed) shows capturing unchanged shown views is a real cost, track a secondary change vector (accounting for clock-driven skies and pre-pack changes, keeping boot-world capture and the frame-standing decision intact) and audit every skip against a full capture/pack.

## Release pairs (frozen until first shipped release)

Maintenance and recovery sequence landed. Remaining work once a release ships:
- Group-scoped restore refusing unreconcilable external transfers/durable effects; preservation rules for non-metadata definition deltas (`WorldReleaseCoordinator.FindDefinitionResetAsync` resets scratch state today).
- `puck world release qualify` over packaged images and Azure acceptance, including boot-anchored qualification for uncheckpointed machine state (applied screen operations, live coupled links, enabled rewind history).
- Fix `AzureCommand.DeployWorldReleaseAsync` exit codes so `world release deploy` and `rollback` return 1 on failed check and 2 on refusal (matching `qualify`).

## Evidence package (last, against one candidate)

Audit duplicated metadata across `CartridgeStateLayout` and `CartridgeEffects`, run CGB/AGB and language-tool regression matrices plus bounded large-input lowering/cancellation measurements, and verify one packaged `Puck.World` candidate end-to-end (save, open, build, export, play, named machine ops, restart persistence, refusals, clean shutdown).

## No-GC runtime direction (long-term foundation)

`MemoryAccount` and `OwnedBuffer` are in. When a custom bare-metal host removes stock .NET GC from hot paths, preserve `OwnedBuffer` oversize ownership and `MemoryAccount` reservation contracts over `mimalloc` without relying on GC finalization.

---

[Plans](README.md) · [Decisions](../decisions/runtime-and-delivery.md) · [Open items](open-items.md#delivery-launcher-and-ci)
