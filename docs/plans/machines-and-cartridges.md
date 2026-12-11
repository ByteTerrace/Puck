# Machines and cartridges

Hosted emulator cabinets (`Puck.World.Machines`) and the `puck.cartridge.v1` authoring/forge pipeline. Settled choices live in [machines-and-cartridges decisions](../decisions/machines-and-cartridges.md); NES/Famicom core work is in [Humble Gaming Deck](humble-gaming-deck.md).

## The cabinet module

1. **Display identity:** a screen carries an optional authored name (`WorldScreen.Name`), which grants and `body.engage` resolve as `screen:<name>`, but `WorldScreen.Index` still identifies a screen everywhere else. Make the name the identity, with one derived GPU slot catalog (explicit screens, creation faces, authoring headroom); let routes name a machine instance and cable groups name machines rather than screen indices.
2. **Hardware consumers:** add the generic schema-validated rule effect invoking machine operations; move direct predicates and addon memory watches from screen index to named machine instance; add byte-order and device-operation access to bindings; enforce independent capacity budgets (instances, guest memory, queued work, watches, links, outputs) refusing before allocation.
3. **Boot-anchored reproduction:** emit a neutral execution/content receipt (provider closure, canonical config, firmware/content/compiler/output pins, snapshot format) refused on mismatch before advancing; support checkpointing applied screen operations, live coupled links and enabled rewind history so replay tapes can arm after tick 0.
4. **Cabinet pricing:** price cabinet emulation in the tick work budget ([C1](state-and-language.md#c1--ceilings-as-prices)) and in `world.budget`, attributing a circuit's cycles to what the author placed, and schedule independent machines' stepping in parallel under the [engine job system](engine-job-system.md), off the frame thread, counting only authoritative state (seats, bindings, engagements — never viewers) as observations.

*Check:* two aliased cabinets with independent controls and state; a passive monitor grants no control; slot reuse cannot retarget a command; a coupled group advances with no display; raw and symbolic reads and writes, an Advanced address above `0xFFFF`, a real device side effect, failed-read versus valid-zero, generation replacement, and capacity refusal before allocation. For the module as a whole: `puck_world_start` boots `worlds/debug` and a `puck_exec` read of `machine.state` shows every device running; two aliased cabinets share no names, render slots, inputs, memory bindings, link groups or machine state; a feed change on one preserves the other's execution; a passive monitor of either grants nothing.

## Cabinet authoring & optional distribution

- **Reusable cabinet module:** `worlds/standard/machines.puck` hands importers a machine row per engine (`brickMachine`, `advancedBrickMachine`, `deckMachine`), each engine's picture and the pad and route a seat wears, and each world still wires its own screens. Author on it one parameterized cabinet module (machine, display, route, optional speaker) proven by placing it twice under two aliases in `worlds/debug` with zero shared state/controls/slots, and settle the three UX details (no repetitive wiring, source switch releases/retargets held input, empty/failed/stopped clearly distinguished). *Check:* placing the cabinet is one statement; two aliases work; insert, reset, eject and source selection have explicit effects; failed content, empty content, stopped execution, missing signal and faults are distinguishable in the real app, including multi-seat control and live save and reload.
- **Optional distribution:** remove direct brick and forge project references from `src/Puck.World/Puck.World.csproj`, move `TuneMachineSource` and `ForgeCommandModule` brick/forge coupling behind extension contracts, prove a brick-free build boots ordinary screens and a third-party provider, and re-run the external local-feed NuGet consumer proof. *Check:* a build with no bundled brick dependencies boots ordinary sources and a non-brick provider; the resolved dependency closure is checked; compiler references prove retired APIs have no callers; the package consumer proof passes.
- **Firmware & content policy:** wire a production consumer and operator-authority selection for `GamingBrickContentPolicies` with reload/restore/replay laws; finish AGB BIOS service qualification (stateful sequences, sound, MultiBoot) and investigate the `A.gba` render failure. *Check:* raw ROM rejection, relabeled input, changed source or output pins, valid new user-authored content, allowlist acceptance and rejection, and a denied replacement retaining the running device; missing licensed assets produce explicit skips, never a claim the path passed.

## Cartridge program model, ingestion & library

1. **Program model (five stages, verified on both HGB and AGB before the next):**
   - *Memory model:* typed regions (records, record arrays), indirect base/offset/field operands; dissolve `VariableCount`/`ArrayCount`/`ArrayLength`/`ArrayByteCount`.
   - *Procedures & banked code:* parameterized bodies with stack bounds, call-graph bank partitioning with trampolines; replace `RuleCount` with per-bank code bytes (`CartridgeCapacityException`).
   - *Interrupts & cycle budgets:* declared vblank/hblank/timer/serial/joypad bodies with verified cycle budgets; delete `raster` and vblank queue paths.
   - *ROM residency, codecs & real save:* far-read bank/offset tables, asset decompression codecs, banked save RAM (delete `SaveByteCount`), paged tile sets.
   - *Arithmetic completion:* total 16×16 multiply, divide (zero divisor -> 0) and 32-bit intermediates on both targets.
   - *Check:* the stage proofs; the round-trip gate over committed sources; the determinism gate (repeated runs match per backend, the backends agree on normalized authored state at matched frame boundaries, independent expected values cover arithmetic, guards, storage and persistence).
2. **Asset ingestion:** `puck` verbs converting images, maps and audio into hash-pinned referenced assets; tabular formatter layout for bulk tables. *Check:* the retail-shaped cartridge's tiles, maps and audio arrive by reference; the committed source is logic, not payload.
3. **Content library (`worlds/standard/`):** reusable `.puck` modules for text, camera-driven tilemap streaming, entity dispatch, battle math and audio driver; fix deep module-in-import-in-`for` diagnostics, cubic `let`-array re-lowering, and array-valued `let` vector property lowering. *Check:* the right cabinet's cartridge plays a retail-shaped game through the library on both machines under the determinism gate.

## Emulator, cartridge & remote-screen gaps

- **HGB Post corpus failures:** resolve the ~1,999 failing cases across 14 external corpus stages in `Puck.HumbleGamingBrick.Post` (gambatte, GBMicrotest, AGE, wilbertpol, mealybug, SameSuite, blargg `oam_bug`/`7-timing_effect`, `cgb-acid-hell`, `firstwhite`, `scxly`, `strikethrough`, `bully`) by emulator fixes, never expectation ledgers.
- **Committed replacements for removed commercial-ROM stages:** (1) model GBA multiplayer SIOCNT SD/SI ready lines (`AgbSerialController.PackSioControl`) with a polling micro-ROM; (2) add a game-shaped interrupt-driven CGB–AGB link handshake with retries; (3) expand committed timer/DMA/PPU conformance tests; (4) build independent functional checks for bundled firmware.
- **Cartridge language & validator gaps:** add serial `send`/`receive` link steps in both native compilers; allow indexing a compile-time record member (`drill.left[0]`) in operand grammar; validate sound note names (`>= C2`) in `forge.check` before `ApuNotePeriod`.
- **Battery runtime & HGD bug:** shorten the slowest self-contained stages (`queued-host-time-travel`, `bundled-firmware`, `boot-rom-handoff`, `queued-host-memory-access`) by reducing emulated frame counts while keeping checks; confirm with a test whether `HgdMachine` reset retains a latched bus write.
- **Remote machine video & input:** (1) carry `QueuedMachineWorker.StepSegment` records on world delivery to run replica hosts (check: the replica's `CaptureCheckpoint` equals the authority's after every segment over a scripted engagement); (2) stream authority-staged frames (pixels, sequence, stamp) into viewer-side frame queues (check: `shownFrames` over `nativeFrames` is about one to one on the viewer while the authority's worker is the only one running the core); (3) author per-machine disclosure defaulting to streamed (check: a viewer of a streamed machine holds no cartridge bytes and no core); (4) stamp audio on the same clock so a viewer's sound follows its picture.
- **Display-rate verification, runahead & unchanged sources:** test real 45 Hz and 120 Hz presentation bursts on a Deck television once capture burst overhead is low; advance `MachineTimeTravel` runahead lookahead per segment part (`QueuedMachineWorker.CompleteSegment`); allow paused machine sources (`HasNewImage == false`) to stand unchanged in `RenderGraphRuntime.CollectUnchanged`.
- [medium] A machine's screen judders when a frame spans several ticks (`MachineVideoSourceUpload`'s pick among queued native frames): read it again once the frame holds its bar.
- [low] A running machine that has produced no frame yet refuses its readers (`MachineVideoSourceUpload`).

## Machines as authored logic

An author uses many hosted brick machines as programmable logic, as builders use redstone; the circuit is the author's, and the engine supplies scheduling, wiring, dormancy and cost. Next: measure a brick fleet inside a running World, then design step-until-change wiring and its pricing.

- **Measure** brick machines inside a running World on the lead machine and the Steam Deck, at full speed and as mostly-dormant circuits, beside the fleet's throughput (`MachineFleetStepper`'s bare benchmark assumed the whole CPU).
- **Pricing and scheduling** are [the cabinet module](#the-cabinet-module)'s item 4: machine work in `world.budget`, attributed to what the author placed, and independent machines stepped in parallel through the job system.
- **Step until change:** a quiescence-driven step with a bounded cycle budget per tick, on the existing snapshot, restore, fork and dormancy.
- **Wiring:** one machine's output to another's input as authored data (`LinkSession` connects bricks), deterministic within the tick, with a cycle order under which serial and parallel agree.

---

[Plans](README.md) · [Humble Gaming Deck](humble-gaming-deck.md) · [Decisions](../decisions/machines-and-cartridges.md)
