---
name: rom-forge
description: "Authors and compiles Puck cartridges (puck.cartridge.v1, *.cgb.puck, *.dmg.puck, *.agb.puck, forge.play, forge.open, puck compile --validate), native compilers, cost. Emulator core is gaming-bricks."
---

# ROM documents and native compilers

A map of cartridge authoring: where it lives, the contracts that bite, and how
to see a cartridge run. When this file and the code disagree, the code wins and
this file is corrected in the same change.

## Where things live

| Thing | Where |
|---|---|
| The `puck.cartridge.v1` model, validation, canonicalization, the `CartridgeDraft` editor, `ICartridgeCompiler`, the cost model | `src/Puck.GamingBricks.Forge` (`CartridgeDocuments`, `CartridgeValidation`, `CartridgeCost`, `CartridgeLimits`); its README has the source contract |
| The cartridge `.puck` vocabulary | `src/Puck.GamingBricks.Transpiler` |
| Native SM83 compiler for the cgb and dmg targets (code, 2bpp tiles, maps, palettes or shade registers) | `HgbCartridgeCompiler` in `src/Puck.HumbleGamingBrick.Forge` |
| Native AGB compiler (Thumb code, mode-0 4bpp graphics) | `AgbCartridgeCompiler` in `src/Puck.AdvancedGamingBrick.Forge` |
| Native Deck compiler for the hgd target (6502 code, NROM/MMC1/MMC3 banking, its own sound streams) | `DeckCartridgeCompiler`, `DeckCartridgeEmitter`, `DeckSoundCompiler` in `src/Puck.HumbleGamingDeck.Forge`; assembled by `DeckProgram` |
| Target-independent lowering every compiler shares: gate composition, if/repeat/break, state, array and save layout | `CartridgeRuleLowering`, `CartridgeStateLayout` in the shared forge package |
| Shared audio compilation | `AudioDocumentCompiler`, `ApuNotePeriod` in the shared forge package; `TuneRom.Build` for world audio |
| Boot ROMs | `BootRomBuilder`, `BootDivPrediction`, `BootRomLayout` in `Puck.HumbleGamingBrick`; the native ARM7TDMI firmware in [`Puck.AdvancedGamingBrick/Firmware`](../../../src/Puck.AdvancedGamingBrick/Firmware/README.md) |
| The in-engine console | `src/Puck.World/ForgeCommandModule.cs` (`forge.new/open/show/set/remove/undo/check/build/save/export/play`) |
| Shipped sources | `worlds/<package>/cartridges/<target>/*.<target>.puck` in the package whose machines load them (the gallery's games in `worlds/gallery/cartridges`, the test cartridges in `worlds/debug/cartridges`; one folder per target, `cgb/`, `dmg/` and `agb/`, and `deck/` for `*.hgd.puck` beside the `.deck` selections, which a world lists in a machine's `contentFolders`), authored source only; `shared/` holds the modules several targets import, each declaring `schema: "puck.cartridge.v1"` so a world-source walk of the package never takes it for a world module |

Every compiler consumes the same rules, variables, sprites and input conditions, through
`CartridgeRuleLowering`: a compiler supplies labels, jumps, one comparison, a counted loop's
three moves and its hardware steps, never a second copy of the control flow.
Source data determines behavior: never add a game-name switch or copy gameplay
into a C# template. `Puck.GamingBricks.Forge` depends on Abstractions, Assets and
`Puck.State`, never on World.

## From source to a running cartridge

1. Edit the `.puck` source.
2. `puck compile <name>.cgb.puck --output .claude/scratch/<lane>-cartridge.cartridge.json --validate`.
   `--validate` runs `CartridgeDocuments.Validate` over the lowered JSON;
   lowering alone proves only that the source was well formed. This is a
   lane's finish line: a lane boots no World (AGENTS.md), so steps 3 and 4 go
   in its hand-back as a verification request.
3. In a running `Puck.World` (a gallery root, whose rental and toybox stations
   host the bricks and the Deck, never the debug world), `forge.open
   <file>.cartridge.json` loads the compiled JSON (the scratch output of step 2)
   as the console's draft, then `forge.play <screen-index> <play>.cartridge.json`
   hot-loads the draft into a screen, where `<play>` is a file directly in one of
   the target machine's `contentFolders` (`*.cartridge.json` is git-ignored
   under `worlds/`). In a gallery root only the toybox's Deck stations name
   folders (`toyboxLibrary`, so `worlds/gallery/cartridges/deck/`); the rental
   bricks name none, so `forge.play` refuses there and a cgb or agb cartridge is
   seen through the machine's configured content path instead (below). The console cannot
   compile `.puck`, so `forge.open` reads JSON only.
   `forge.play` needs a draft first (`forge: create or open a draft first`
   otherwise), and its path is an output: it writes the draft's canonical source
   there, then inserts it through the screen's named machine
   (`WorldMachineCommandModule.InsertContent`), and refuses a path not ending in
   `.cartridge.json`. A screen with no declared machine refuses; the path must
   be a file in one of that machine's `contentFolders`, as every mount must, and
   the play needs Control over the screen and the machine. Failed draft edits
   leave the draft intact; check, save, build, export and play always validate.
   A machine's configured content path may instead name the `.puck` source, as
   the gallery's rental bricks do (`brickMachine` in
   `worlds/standard/machines.puck`); the source's imports resolve and it
   compiles at bind.
4. Look at it with `world.screenshot`. Cartridges are verified in a
   world, never in a bespoke driver.

`puck decompile <name>.cartridge.json --output <name>.cgb.puck` turns a document
back into source; the source it writes compiles back to the same bytes.

Cartridge JSON twins are derived caches (AGENTS.md): never commit them or
compare a run against them. Commit the authored source, compile into scratch
when needed, and keep semantic compile/decompile round trips over freshly
compiled documents.

A prepared cartridge (image, source hash and symbols) is a derived product too:
`CartridgeContentProvider.Prepare` keeps it in `DerivedBytes`, one cache per
native compiler keyed by the canonical JSON's content pin and the compiler's
reachable code, so a bind of an unchanged cartridge compiles nothing and stderr
counts the hit (`[derived] cartridge-<engine> ...`). A player build's baking
boots fill that cache under its `--cache-dir` (`puck world player`). Lowering a
`.puck` source to that JSON still runs at each bind; only the native compile is
cached.

## Contracts that bite

- **Cartridge rules admit what world rules refuse.** `repeat <n> as <name> { }`
  with `break`, call-form gates (`key(<button>, held|pressed|released)`) and
  every compound assignment are legal in a cartridge rule. World rules also
  admit compound assignment; loops and cartridge call-form gates are
  **PUCK037** and **PUCK038** there. `key(...)` is a gate only,
  not an operand. A `repeat` index name must be a declared variable.
- **Rule bodies are step trees** (`set`/`if`/`repeat`/`break`/`map`/`blit`/
  `play`/`stop`/`save`/`load`). An operand is a `Puck.State.ExpressionProgram`;
  `CartridgeExpressions.Reads` is the admitted operation subset and anything
  outside it is refused at its own spelling.
- **Targets differ; validation says how.** cgb, dmg, agb and hgd; byte and two-byte
  state; ROM banking only on hgd, whose `board` (nrom, mmc1, mmc3, or absent for the
  smallest that fits) the compiler places data across. Consult the validator before calling a feature
  portable. The light sensor `$light` exists only on `cgb`.
- **Colour is per-palette:** up to 8 palettes on cgb and 16 on agb,
  `mapPalettes` per background cell, a sprite picks an object palette. The dmg
  target validates like cgb but shades monochrome: every cell from the first
  background palette whatever it selects, a sprite from the first or second
  object palette by its palette's low bit, each colour reduced to one of four
  shades by its luma (`CartridgeGraphics.MonochromePalette`); a fade is a
  table of shade registers. A dmg image runs at single speed, so it sustains
  half the cgb work per frame (`CartridgeCostProfile.Monochrome`).
- **One game, several targets: a shared module.** A cartridge source may
  `import` a `.puck` module; its templates and constants come in
  (`CartridgeDocumentEmitter.LowerSource`, which `puck compile`, the language
  server and the round-trip test use), never rows. The game lives once as a
  template in `worlds/gallery/cartridges/shared/` (`tetromino.puck`), and each target's source
  imports it, declares `target` and `palettes`, and calls it. A module contributes no standalone document.
- **A Color-only image cannot run on the DMG.** The cgb image arms the speed
  switch and executes STOP, which parks a monochrome processor until a key is
  pressed, and it writes palette memory and video bank one, which the DMG does
  not have. Port the source to `target: "dmg"` instead.
- **Text over a moving world is the panel's own map.** A map step with
  `surface: "panel"` writes the declared window's map, not the background's;
  long text lives in an array past 256 elements, read through a wide slot
  (`text[cursor]`, `cursor += 1`), since a byte index reaches only the first
  256 (`CartridgeExpressions.ReadsWide`). Shared content such as the learning
  games' glyphs (`worlds/standard/learning/text.puck`) and questions
  (`worlds/debug/learning/`) is a library a cartridge imports by relative path; value functions and compile-time record
  members read in operands (`CartridgeOperand.FromOperand`), but an operand
  cannot index a record member directly (`drill.left[0]` is a parse error),
  so write a function (`lowest(drill.left)`).
- **Map writes land a frame late on both targets:** they queue and drain in the
  next vertical blank. Validation bounds a frame's map writes to the queue's 24
  entries.
- **A sound is a music track or a one-shot effect.** A track is one to four
  voice parts, one to a channel, and validation refuses an effect on any voice
  a track occupies, since the effect would cut that part off. An effect may sit
  only on the pulse-1, noise or wave voice (never pulse 2), so with music on
  pulse 1 and pulse 2 the choices are an effect on noise or wave, or moving the
  music part off pulse 1 and the effect onto it.
- **Keep the two sound drivers in register sync.** Stream step widths are
  `duration` plus five register bytes for pulse one and wave, four for pulse two
  and noise; `AgbSoundDriver` maps the same registers to the AGB's legacy sound
  ports.
- **Saves.** `AgbSaveModule` needs its identifier text in the image or nothing
  persists; saves persist every byte.
- **The Deck (hgd) is its own picture.** Palette entries are master-palette
  indices 0-63, four palettes a bank, colour zero shared. The map wraps at 256 by
  240 (rows 30-31 never show) and a cell's palette colours its 2x2 quadrant, so
  align coloured regions to even rows and columns. No panel or raster rows: draw a
  box into the map (the Moth Valley cartridge paints its question over the sky).
  The wave voice is the triangle and carries no waveform. A save needs mmc1 or mmc3.
  `DeckCartridgeEmitter`'s remarks hold the memory map and the frame.

## Cost is measured, never estimated

`CartridgeCost` prices a document in abstract work units against
`CartridgeCostProfile`'s per-target weights; `CartridgeDocuments.Estimate`
reports the frame bound and nothing refuses on it. Cost is advice, never a gate:
do not add a cost refusal, because the one hard refusal is capacity
(`CartridgeCapacityException`, an image that outgrew its machine). Weights come from
`puck cartridge-cost`, which boots `CartridgeCostMeasurement`'s probe documents
on each target's machine. Never hand-count an emitter's instructions into a weight or
adjust a weight to make a document fit; a new primitive is measured by adding
its shape to `CartridgeCostMeasurement.Shapes`. An unmeasured primitive prices
as `CostBound.Unmodeled`, which poisons the whole estimate. Never compare unit
totals across targets. A blit repaints with the display off, so frames stop
advancing while it runs; `CartridgeLimits.BlitCellCount` bounds its size.

## Boot ROMs

The Deck's original diagnostic programs use authored `.deck` selections, prepared by
`DeckContentProvider` at boot. Their native `.nes` bytes live only in the derived cache;
`puck cartridges deck --output <dir>` exports them. `DerivedBytes` uses the shared
`CodeClosure` walker (also used by the mesh bake and `CompiledWorldChunks`) and `ContentAddressedStore`: generator code and explicit inputs key
each product, corrupt or absent objects derive again, and stderr counts hits, misses and
derivation milliseconds. No committed image is compared against.

`BootRomBuilder.Build(ConsoleModel)` emits each revision's boot program. The
handoff counter (`BootDivPrediction`'s tables) is the contract, pinned from
outside by the `boot-rom-handoff` Post stage against the mooneye `boot_div-*`
cartridges; never move a table value to make a boot agree with it. The builder
solves its straight-line tail against the emitted image; never hand-count
instruction timings into its constants. `HgbFirmware.GetImage` derives and calibrates
images in process on a cache miss, with generator code and revision as its key.
The generator and shared SM83 emitter live in the core package, so direct embedding
needs no Forge dependency. `puck firmware hgb --output <dir>` exports cached or
freshly derived images; there is no committed image or verify mode.

The AGB BIOS derives from C and ARM sources through `AgbFirmwareCompiler` and
`DerivedBytes`, keyed by sources, deriving code and LLVM identity. A miss needs
clang and ld.lld from [machine setup](../../../docs/development/contributing.md#setting-up-a-machine),
found by `ChildProcess.FindExecutable` (PATH, standard installations and the
setup's tool directory overrides, shared with DXC and Rust guests); a missing
compiler's diagnostic links that setup (`ToolchainBuild.Setup`).
`puck firmware agb` exports through that same path. Player publishing and
`world prepare` ship prewarmed caches, so players need neither tool. No binary
or verify mode compares with repository bytes.

## Seeing it work

- Compile a cartridge and play it in a world (above). A build alone is not a
  play test; the lead drives the real host (`puck-world`) from a lane's
  verification request.
- The cartridge suites are `tests/Puck.AdvancedGamingBrick.Forge.Tests`
  (`CartridgeCompilerTests`, `CartridgeMemoryTests` and the per-feature
  `Cartridge*Tests` run cartridges on both real emulators),
  `tests/Puck.GamingBricks.Transpiler.Tests` (the round trip) and
  `tests/Puck.HumbleGamingBrick.Forge.Tests` (boot ROM and bundle container).
  No change owes them while AGENTS.md lifts test requirements. Where one
  shows an exact result running cannot, a lane whose brief names it builds the
  project (`dotnet build <project> -c Release -nodeReuse:false`) and runs the
  classes it reaches (`dotnet test <project> -c Release --no-build
  --filter-class "*<Class>"`); otherwise it files the run as a verification
  request. Whole suites are the lead's batch pass (AGENTS.md).
- **Settle out of OAM DMA before reading the bus.** A fixed stepping boundary
  can land inside OAM DMA, where WRAM reads 0xFF. Every SM83 verifier calls
  `VerifyMachineSettle.SettleOutOfOamDma` after stepping frames; use
  `Framework.VerifyMachineDriver`, which already does.
- **Wait on the observable fact, not a duration.** `RunFramesUntil` advances
  until a condition holds and fails at a frame cap. Reach a shared starting
  position once and hand it out with `VerifyMachineDriver.Snapshot`/`Restore`.

[references/backend-contracts.md](references/backend-contracts.md) holds memory
addresses, register bits and the cgb/dmg and agb compilers' instruction-level
behavior; the Deck's memory map and frame are in `DeckCartridgeEmitter`'s remarks.

## Route adjacent work

| Skill | Route there for |
|---|---|
| [`puck-dsl`](../puck-dsl/SKILL.md) | `.puck` grammar, the compile/lint/format verbs, PUCKnnn diagnostics. |
| [`gaming-bricks`](../gaming-bricks/SKILL.md) | Emulator core behavior, firmware identity and the Post batteries. |
| [`puck-world`](../puck-world/SKILL.md) | Driving the World over stdin; screens and authority. |
