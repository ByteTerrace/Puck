# Machines and cartridges

Hosted emulator cabinets (`Puck.World.Machines`) and the `puck.cartridge.v1` authoring/forge pipeline. Settled choices live in [machines-and-cartridges decisions](../decisions/machines-and-cartridges.md); NES/Famicom core work is in [Humble Gaming Deck](humble-gaming-deck.md).

## The cabinet module

In place: cable endpoints on machine rows, detached display removal, named link members, `route.ports`, `machine.operation`, `machine.state`, extended memory bindings (`> 0xFFFF`, checked conversion, failure semantics), `MachineEngineDescriptor`, explicit `running` flag, `AddMachineEngine` and `WorldMachineCatalog.From`, and `IMachineContentAdmissionPolicy` / `GamingBrickContentPolicies`.

Open:
1. **Display identity:** replace `WorldScreen.Index` with authored screen `Name` and one derived GPU slot catalog (explicit screens, creation faces, authoring headroom); let routes name a machine instance and cable groups name machines rather than screen indices.
2. **Hardware consumers:** add the generic schema-validated rule effect invoking machine operations; move direct predicates and addon memory watches from screen index to named machine instance; add byte-order and device-operation access to bindings; enforce independent capacity budgets (instances, guest memory, queued work, watches, links, outputs) refusing before allocation.
3. **Boot-anchored reproduction:** emit a neutral execution/content receipt (provider closure, canonical config, firmware/content/compiler/output pins, snapshot format) refused on mismatch before advancing; support checkpointing applied screen operations, live coupled links and enabled rewind history so replay tapes can arm after tick 0.
4. **Cabinet pricing:** price cabinet emulation in the tick work budget ([C1](state-and-language.md#c1--ceilings-as-prices)) and schedule stepping under the [engine job system](engine-job-system.md), counting only authoritative state (seats, bindings, engagements — never viewers) as observations.

## Cabinet authoring & optional distribution

- **Reusable cabinet module:** author one parameterized cabinet module in `worlds/standard/` (machine, display, route, optional speaker) proven by placing it twice under two aliases in `worlds/debug` with zero shared state/controls/slots, and settle the three UX details (no repetitive wiring, source switch releases/retargets held input, empty/failed/stopped clearly distinguished).
- **Optional distribution:** remove direct brick and forge project references from `src/Puck.World/Puck.World.csproj`, move `TuneMachineSource` and `ForgeCommandModule` brick/forge coupling behind extension contracts, prove a brick-free build boots ordinary screens and a third-party provider, and re-run the external local-feed NuGet consumer proof.
- **Firmware & content policy:** wire a production consumer and operator-authority selection for `GamingBrickContentPolicies` with reload/restore/replay laws; finish AGB BIOS service qualification (stateful sequences, sound, MultiBoot) and investigate the `A.gba` render failure.

## Cartridge program model, ingestion & library

1. **Program model (five stages, verified on both HGB and AGB before the next):**
   - *Memory model:* typed regions (records, record arrays), indirect base/offset/field operands; dissolve `VariableCount`/`ArrayCount`/`ArrayLength`/`ArrayByteCount`.
   - *Procedures & banked code:* parameterized bodies with stack bounds, call-graph bank partitioning with trampolines; replace `RuleCount` with per-bank code bytes (`CartridgeCapacityException`).
   - *Interrupts & cycle budgets:* declared vblank/hblank/timer/serial/joypad bodies with verified cycle budgets; delete `raster` and vblank queue paths.
   - *ROM residency, codecs & real save:* far-read bank/offset tables, asset decompression codecs, banked save RAM (delete `SaveByteCount`), paged tile sets.
   - *Arithmetic completion:* total 16×16 multiply, divide (zero divisor -> 0) and 32-bit intermediates on both targets.
2. **Asset ingestion:** `puck` verbs converting images, maps and audio into hash-pinned referenced assets; tabular formatter layout for bulk tables.
3. **Content library (`worlds/standard/`):** reusable `.puck` modules for text, camera-driven tilemap streaming, entity dispatch, battle math and audio driver; fix deep module-in-import-in-`for` diagnostics, cubic `let`-array re-lowering, and array-valued `let` vector property lowering.

## Emulator, cartridge & remote-screen gaps

- **HGB Post corpus failures:** resolve the ~1,999 failing cases across 14 external corpus stages in `Puck.HumbleGamingBrick.Post` (gambatte, GBMicrotest, AGE, wilbertpol, mealybug, SameSuite, blargg `oam_bug`/`7-timing_effect`, `cgb-acid-hell`, `firstwhite`, `scxly`, `strikethrough`, `bully`) by emulator fixes, never expectation ledgers.
- **Committed replacements for removed commercial-ROM stages:** (1) model GBA multiplayer SIOCNT SD/SI ready lines (`AgbSerialController.PackSioControl`) with a polling micro-ROM; (2) add a game-shaped interrupt-driven CGB–AGB link handshake with retries; (3) expand committed timer/DMA/PPU conformance tests; (4) build independent functional checks for bundled firmware.
- **Cartridge language & validator gaps:** add serial `send`/`receive` link steps in both native compilers; allow indexing a compile-time record member (`drill.left[0]`) in operand grammar; validate sound note names (`>= C2`) in `forge.check` before `ApuNotePeriod`.
- **Battery runtime & HGD bug:** shorten the slowest self-contained stages (`queued-host-time-travel`, `bundled-firmware`, `boot-rom-handoff`, `queued-host-memory-access`) by reducing emulated frame counts while keeping checks; confirm with a test whether `HgdMachine` reset retains a latched bus write.
- **Remote machine video & input:** (1) carry `QueuedMachineWorker.StepSegment` records on world delivery to run replica hosts; (2) stream authority-staged frames (pixels, sequence, stamp) into viewer-side frame queues; (3) author per-machine disclosure defaulting to streamed; (4) stamp audio on the same clock.
- **Display-rate verification, runahead & unchanged sources:** test real 45 Hz and 120 Hz presentation bursts on a Deck television once capture burst overhead is low; advance `MachineTimeTravel` runahead lookahead per segment part (`QueuedMachineWorker.CompleteSegment`); allow paused machine sources (`HasNewImage == false`) to stand unchanged in `RenderGraphRuntime.CollectUnchanged`.

---

[Plans](README.md) · [Humble Gaming Deck](humble-gaming-deck.md) · [Decisions](../decisions/machines-and-cartridges.md)
