# Cartridge Forge and puck.cartridge.v1 authoring

Players author ROMs as `.puck` sources lowering to `puck.cartridge.v1` documents. This package owns
the source model, validation, canonical source hash, JSON Pointer editor, and
compiler contract. It has no World or platform dependency. The
[HGB compiler](../hgb/forge.md) emits CGB and DMG cartridges;
the [AGB compiler](../agb/forge.md) emits AGB
cartridges. The exported bytes run on their native emulators without a managed
game interpreter. There are no embedded sample games.

`ICartridgeCompiler` implements the neutral `IMachineContentProvider` contract
from `Puck.Abstractions.Machines`. The native providers recognize cartridge .puck sources and JSON documents,
resolve source imports beside the resolved content path, validate and compile the document, and exports source identity, named
bus addresses, and the `puck.cartridge.v1` format marker only after successful
preparation. Generic machine hosts consume `PreparedMachineContent` without
referencing this package or its cartridge schema. Each forge registers its
engine and provider as an `IPuckExtension` contribution, whether a host composes
it as a built-in or discovers it installed; see [Extensions](../../reference/extensions.md).

## Author inside the engine

Open Puck's console. The same commands work through process stdin, including
a headless host. `help forge.set` describes an individual command.

```text
forge.new cgb PLAYER
forge.set /variables/- {"name":"x","initial":32}
forge.set /tiles/- {"name":"block","pixels":["11111111","11111111","11111111","11111111","11111111","11111111","11111111","11111111"]}
forge.set /sprites/- {"name":"player","tile":"1","x":"x","y":"40","visible":"1"}
forge.set /rules/- {"name":"move","when":{"$type":"compareValue","left":"$key:right:held","comparison":"Equal","right":"1","kind":"Int"},"body":[{"kind":"set","target":{"state":"x"},"operation":"Add","value":"1"}]}
forge.show /rules
forge.check
forge.build
forge.save player.cartridge.json
forge.export player.gbc
forge.play 0 player.cartridge.json
```

This creates a movable tile sprite. The blank document starts with one blank
tile, an empty map, explicit palettes, and no behavior. Authors supply their
own rules and art. Screen 0 must already be declared in the world, and the
acting author must hold Control over it. `forge.play` writes canonical source
and submits it through the machine's content provider, preserving the source
hash and symbols at bind. The server reports acceptance or refusal. Existing
engagement and pad mappings provide player input.

`forge.new agb PLAYER` starts an AGB source instead, and `forge.new dmg PLAYER` a monochrome one. To change an existing
CGB source to AGB, set `/target` to `"agb"` and widen each palette under `/palettes/background` and
`/palettes/object` to 16 RGB555 integers. Check target-specific features before building.

| Command | Effect |
|---|---|
| `forge.new <cgb|dmg|agb> <title>` | Replace this author's draft with explicit blank source. |
| `forge.open <source-path>` | Replace the draft with validated JSON from disk. |
| `forge.show [pointer]` | Read the whole draft or a subtree as JSON. |
| `forge.set <pointer> <json>` | Set a field/element; a final `/-` appends an array element. |
| `forge.remove <pointer>` | Remove an existing field/element. |
| `forge.undo` | Swap with the previous edit; invoking again redoes it. |
| `forge.check` | Validate source and report its canonical hash. |
| `forge.build` | Compile in memory; report target, ROM size, hash and variable addresses. |
| `forge.save <source-path>` | Atomically write validated canonical JSON. |
| `forge.export <rom-path>` | Compile and atomically write ROM bytes. |
| `forge.play <screen-index> <source.cartridge.json>` | Save canonical source and submit a normal authoritative insert. |

Paths are explicit, relative to the host working directory unless absolute.
Their parent directories must exist. Save/export replace an existing file.
Drafts belong to each acting local console or seat; they are local editor state,
not a replicated world mutation. Save before starting another draft or leaving
the host. A failed edit/load preserves the previous draft. Drafts may be
temporarily invalid; check, save, build, export and play all validate. No
environment variable controls authoring or compilation.

Pointers use RFC 6901 (`/tiles/1/pixels/0`, with `~0` for `~` and `~1` for `/`).
JSON strings keep their quotes, for example `forge.set /title "MY GAME"`.
Array indices must exist unless appending; unknown fields and references are
refused at validation. Source files are bounded to 1 MiB and nesting to 32.

## Boot a document from a world screen

A world's `screens[].source` of `$type: machine` may name a source document
directly: a `contentPath` naming a cartridge document is parsed and compiled at
bind through the engine's own compiler (`gaming-brick` uses
`HgbCartridgeCompiler`, `advanced-gaming-brick` uses `AgbCartridgeCompiler`)
and the compiled bytes boot exactly as an exported ROM does. `screen.state
<index>` echoes `cartridge <path> hash <canonical source hash> rom <image
hash>`. A document this package's validator or a compiler refuses faults the
slot with the same message `forge.check` would print; an engine with no
compiler refuses the path when the world document validates. The shipped
cartridges under `worlds/gallery/cartridges/` and `worlds/debug/cartridges/` are the worked examples.

A source may `import` a module library, named without its `.puck` suffix, for
the templates and constants it declares; nothing else in the module becomes part
of the cartridge. That is how one game serves several targets:
`cartridges/shared/tetromino.puck` holds the game as `template tetromino()`, and
`cgb/tetromino.cgb.puck` and `dmg/tetromino.dmg.puck` each
`import "../shared/tetromino"`, declare their `target` and `palettes`, and call
`tetromino()`. `puck compile` resolves imports beside the source; a module
compiles to no document of its own. A module may live outside the cartridge
folders: the learning games import their text contract from the standard
package (`import "../../../standard/learning/text"`) and their questions and
clues from the debug world's own (`import "../../learning/questions"`).

The source's compile-time language reaches into operands. A value function
(`function solidAt(x, y) = ...`) is written out where a rule, gate, sprite field
or step argument calls it, its compile-time parts evaluated and its reads of
machine state kept; a member of a compile-time record (`adaptation.gain`) reads
as its value; and a rule's interpolated name (`rule $"wander{i}" { }`) names
each rule a compile-time `for` generates. A record bound by a `let` keeps its
own members' values even where a member shares a sprite field's name
(`{ x: 64 }`): only the document's own expression fields carry an expression's
spelling.

## Source contract

These top-level fields are required, though an array may be empty where a row
below says "up to": `schema`, `target`, `title`, `gameCode`, `palettes`,
`tiles`, `map`, `variables`, `arrays`, `screens`, `layers`, `raster`, `sounds`,
`rules`, `sprites`, `scrollX` and `scrollY`. `mapPalettes`, `scene`, `save`,
`bitmap`, `affine`, `clock`, `window` and `tallSprites` are optional. `forge.show` prints a complete starting
document; applications can obtain the same data with `CartridgeDocuments.Create`.

| Field | Meaning and limits |
|---|---|
| `schema` | Exactly `puck.cartridge.v1`. |
| `target` | `cgb`, `dmg`, `agb` or `hgd`. `cgb` uses the Color hardware at double speed and its image refuses to run on a DMG; `dmg` builds for the monochrome machine at single speed, which a Color machine also runs in its compatibility mode; `hgd` builds a 6502 image for the [Humble Gaming Deck](../hgd/README.md#compiled-cartridges). |
| `board` | Optional, `hgd` only: `nrom`, `mmc1` or `mmc3`. Absent lets the compiler pick the smallest board the image fits. A battery `save` needs `mmc1` or `mmc3`. |
| `title` | 1–12 printable ASCII characters, canonicalized to uppercase. |
| `gameCode` | Four ASCII characters; used by the AGB header. |
| `palettes` | `{background,object}`, each 1–8 palettes on CGB and DMG, 1–16 on AGB or 1–4 on HGD. A palette is 4 RGB555 integers on CGB and DMG, 16 on AGB, and 4 master-palette indices (0–63) on HGD, where colour zero of every palette is the first background palette's first colour. DMG shades each colour by its luma into one of four greys, the background from the first palette and sprites from the first two. Object color zero is transparent. |
| `tiles` | 1–256 named 8×8 tiles. Each `pixels` array has eight strings of eight hexadecimal palette indices. Sprite color zero is transparent. |
| `map` | Exactly 1024 tile indices, row-major over a 32×32 background. |
| `mapPalettes` | Optional 1024 background palette indices, one per cell. Absent means every cell is on palette zero. DMG accepts every per-cell selection (here, a map step's `palette`, a screen's `palettes`) and shades every cell from palette zero. |
| `bitmap` | Optional `{clear}` per-pixel drawing surface, 240 by 160, one byte per pixel indexing the background palette bank read as one flat run of 256 colours. It replaces the tile background entirely, so it cannot share a document with a panel, a turning background or extra layers; sprites still draw over it. `clear` is the colour it is filled with each frame, or absent to leave it as drawn. AGB only. |
| `layers` | Up to 2 `{map,mapPalettes,scrollX,scrollY,priority,visible}` scrolling backgrounds behind the document's own, each with its own 32×32 map and scroll. `priority` is 0 (nearest) through 3. A turning background occupies the nearer of the two hardware surfaces, so declaring one leaves room for a single layer. AGB only. |
| `window` | Optional `{map,mapPalettes,x,y,visible}` panel drawn over the background from its corner down and right, out of its own 32×32 map. |
| `raster` | Up to 8 `{line,scrollX,scrollY}` rows in ascending scanline order, each setting the scroll for the band from its line to the picture's foot. `line` is 1–143; line zero is the document's own scroll. |
| `clock` | Optional naming of state slots a `clock` step fills from the cartridge's real-time clock. `seconds`, `minutes` and `hours` work on every target. The rest do not, because the two machine families carry different devices: `days` is a count of days since the cartridge started and is cgb and dmg only, while `day`, `month` and `year` are a calendar date and are agb only. |
| `affine` | Optional `{map,angle,scale,centreX,centreY,visible}` background that rotates and scales. Angle is a turn in 256 steps, scale is sixteenths (16 = life size). AGB only. |
| `tallSprites` | Draws sprites 8×16; a sprite's tile index then names a pair and its low bit is ignored. |
| `variables` | Up to 128 `{name,initial,max}` unsigned slots. `max` selects the representation and bounds the initial value, 1 through 65535; absent is 255. A slot whose ceiling fits a byte spends one byte, a wider one spends two, little-endian. Wide slots precede byte slots, keeping halfwords aligned; compilation exposes their addresses by name. Arithmetic wraps modulo 256 or 65536 according to storage width. Assignment, `Add`, `Subtract` and comparisons support wide slots; byte destinations and composed byte expressions refuse wide reads and literals above 255. |
| `scene` | Optional name of a declared variable whose value partitions a frame. Every rule guarded by one equality of it against a constant belongs to that value's scene, and at most one scene's rules run per frame. The frame snapshots it before any rule evaluates, so a rule that writes it names the NEXT frame's scene: a phase machine no longer has to name its successor in a staging variable adopted by a trailing ungated rule, and the estimate charges the dearest scene wherever the write sits. |
| `arrays` | Up to 32 named `{name,initial}` byte runs, 7168 bytes in total. `initial` fixes the length, from 1 up to that budget. A byte index reaches an array's first 256 elements; a two-byte index, a bare read of a wide slot or a literal past 255, reaches all of it, so a long text bank is read through a wide cursor (`text[cursor]`, `cursor += 1`). |
| `screens` | Up to 16 named `{name,width,tiles,palettes}` rectangles, at most 120 tiles, painted by a blit step. `palettes` is optional and gives one background palette index per tile. |
| `sounds` | Up to 8 named sounds, each exactly one of `music` (1–4 `{voice,part,waveform}` voice parts, one to a channel, each part a looping audio document), `effect` (a one-shot on the pulse-1, noise or wave voice, with `frames` per row, and a 32-entry `waveform` for the wave voice), or `sample` (signed 8-bit recorded audio; AGB only). A voice any track's part occupies is refused to every effect, so an effect can never cut a line of the music off. |
| `save` | Optional `{version,variables,arrays}` battery-backed state, at most 72 bytes. Variables contribute their full one- or two-byte representation; arrays contribute all elements. |
| `rules` | Up to 1024 `{name,body,when}` rules; a gate reaches at most 8 comparisons however it composes them, and one body holds at most 64 steps nested at most 8 deep. Rules cost CODE, which the image's own windows bound, so the real refusal is `CartridgeCapacityException`; declaring `scene` is what keeps per-frame work flat as the count grows. |
| `sprites` | Up to 40 `{name,tile,x,y,visible,palette}` 8×8 sprites. Every value field is an expression; `palette` is optional and selects an object palette (on DMG, its low bit picks the first or second). |
| `scrollX`, `scrollY` | Background offsets in pixels, each an expression. |

Names are unique within each collection, case-sensitive, 1–64 ASCII letters,
digits, underscores or hyphens, and an array may not reuse a variable's name.
Initial values run 0 through the slot's declared ceiling.

A value is an `ExpressionProgram`—the engine's own expression, spelled infix:

```json
"42"
"score"
"field[cursor]"
"(score + bonus) * 2"
"minimum(hp, damage)"
"lives > 0 ? speed : 0"
"$key:right:held"
"$light"
```

`CartridgeExpressions.Reads` is the admitted subset: the arithmetic and bitwise
operations, the six comparisons (each yielding 1 or 0), `minimum`, `maximum`,
`clamp`, the conditional (`c ? a : b`), `sign` and bitwise complement. An operation the rule language
evaluates and a cartridge does not—a hex lattice, a Hilbert index, a prime—is
refused by that name rather than reported as unknown. Every step evaluates in the
operand width, so a byte expression wraps modulo 256 at each operation and a
sub-expression does not widen because it is nested. An expression carries at most
64 tokens and holds at most 8 values at once; the machine spends its own stack on
what is in flight.

An index is itself an expression, so `field[pointers[cursor] + 1]` nests. An index
at or beyond the array's length reads zero and discards a write, which keeps every
access total rather than trapping. A button reads through `$key:<button>:<mode>`,
yielding 1 while it satisfies the mode—so input composes under `any` and `not`
like any other operand rather than being a condition kind conjunction alone can
reach. The light sensor reads through `$light`, yielding 1 while the machine's
infrared receiver sees light—a light gun aimed at a pixel the picture shows at
least half bright, or a linked machine's lamp—and 0 otherwise. Only the `cgb`
target has a receiver, so validation refuses the read on `agb`.

A write destination names its state and, for an element, the index it is keyed by:
`{"state":"score"}` or `{"state":"field","key":"cursor"}`. A key is a bare number,
a bare cell read, or `$expr:` followed by the index's infix spelling.

A gate is an `ActionPredicate`: a `compareValue` of two expressions, or those
composed through `all`, `any` and `not`. An absent gate holds every frame.

```json
{"$type":"compareValue","left":"score","comparison":"GreaterOrEqual","right":"10","kind":"Int"}
{"$type":"any","predicates":[{"$type":"compareValue","left":"$key:left:held","comparison":"Equal","right":"1","kind":"Int"}]}
{"$type":"not","predicate":{"$type":"compareValue","left":"paused","comparison":"Equal","right":"1","kind":"Int"}}
```

A cartridge compares whole numbers, so `kind` is always `Int`; the fixed-point
domain has no representation on either machine and is refused by name.

A rule body is a tree of steps, not a flat list. Each step is one of:

```json
{"kind":"set","target":{"state":"score"},"operation":"Add","value":"1"}
{"kind":"if","when":{...},"then":[...],"else":[...]}
{"kind":"repeat","count":18,"index":"row","body":[...]}
{"kind":"break"}
{"kind":"map","row":"y","column":"x","tile":"3","palette":"colour"}
{"kind":"map","row":"2","column":"1","tile":"text[cursor]","surface":"panel"}
{"kind":"blit","screen":"panel","row":"0","column":"0"}
{"kind":"play","sound":"theme"}
{"kind":"stop"}
{"kind":"fade","amount":"dim","toward":"black"}
{"kind":"blend","surface":"panel","weight":"alpha"}
{"kind":"play","sound":"pluck","rate":"notes[row]"}
{"kind":"plot","row":"y","column":"x","colour":"3"}
{"kind":"save"}
{"kind":"load"}
```

A `map` step writes one cell at run time, tile and colour together: a cell of
the scrolling background, or with `surface` set to `panel` a cell of the
declared window's own map, which is how a status line or a text box over the
moving world is drawn. The background is `surface`'s default, and the panel
needs a declared `window`. Its optional `palette` picks the background palette the cell is drawn through, so
what stands in a cell decides its colour rather than where the cell is. Writes
are queued and land together in the next frame's vertical blank, so a cell
changed this frame appears the frame after. The queue holds 24 entries, and validation bounds a frame's map
writes to that rather than letting the queue drop one: loops multiply, and branch
arms count once because only one runs. A blit repaints a whole named screen with
the display off; its row and column are literal expressions. Because no vertical blank
arrives while the display is off, a blit suspends frame production rather than
merely costing work, which is why a screen is capped at 120 tiles—measured, the
frame counter stalls entirely near 168.

A `raster` row changes the scroll part way down the picture, which is what puts a
fixed status panel over a scrolling world or drives layers at different speeds.
The Color machine takes a scanline-match interrupt and writes the registers in
the horizontal blank before the band's first line; the advanced machine has no
interrupt handler when it direct-boots, so it feeds the same registers from a
table through a horizontal-blank transfer instead. Rows republish in the
vertical blank on the advanced machine, so a change there shows on the following
frame exactly as a map write does.

A `play` of a recorded sound takes an optional `rate`: the playback rate in
sixty-fourths of the recording's own, so 64 plays it as recorded, 128 an octave
up and 32 an octave down. One recording therefore serves a whole instrument's
range, and a rate read from an array makes an ordinary rule into a sequencer—
there is no tracker primitive, and none is needed. A rate of zero sounds
nothing rather than holding one sample forever. Rates are refused on music and
effect sounds, which take their pitch from their own rows.

`play` starts a named sound. A track starts every one of its parts together,
each replacing whatever its voice was playing and each looping on its own
length, so a four-row bass sits under a thirty-two-row melody without being
padded out. An effect runs on a voice no track claims and ends on its own
terminator; a sample takes one of four mixer voices. `stop` silences every voice
the cartridge's music occupies.

Nothing in the hardware reserves a voice for music or for one-shots: what
separates them is that a track's voice carries a loop start and a one-shot's
does not. The four voices are `pulse1`, `pulse2`, `wave` and `noise`; a part on
`wave` carries the 32-entry `waveform` it plays through, and no other voice
may.

A `sample` needs the AGB target: that machine streams recorded audio through a
timer-clocked transfer into a mixer the cartridge runs every frame, and the CGB
target has no digital sound hardware to stream into. Every other sound kind runs
on both. `save` writes the declared state to the cartridge's
battery-backed window behind a magic, version and checksum header, and `load`
restores it—a block that fails any of those checks leaves the state at its
authored initial values, so a fresh cartridge and a corrupted one behave alike.
`CartridgeStateLayout` computes each declared variable's native byte offset,
width and initial value from the validated document for both that persistence
and each target's own boot-time initialization.

Both run on either target. One compiled track drives both machines: the advanced
machine's legacy programmable-sound channel exposes the same four registers the
humble machine's does, so a document's audio does not change with its target. The
save block carries the same magic, version and checksum on both, though the stored
bytes live in each machine's own save window and a saved game does not travel
between them.

The estimate charges rules that cannot share a frame only once. Rules each
guarded by one equality of the same variable against a different constant are
alternatives, so the dearest of them is charged rather than all—which is what a
phase machine is, and summing it would report several times what any frame
really costs. For an INFERRED guard the saving depends on the guard holding
still: anything that writes that variable between the first of those rules and
the last gives it up, so a phase names its successor in a second variable and one
ungated rule, placed after every arm, adopts it. Declaring the variable as
`scene` removes that condition entirely—the frame compares every guard on it
against a snapshot taken before any rule runs, so the partition holds wherever
the write sits and the advance step can live inside its own arm.

Compilation refuses a document only for what makes the image wrong—a shape the
machine has no room for—never for what makes it slow. A cartridge that misses
frames still runs, and the machine absorbs that already, so the per-frame work is
reported rather than refused: `CartridgeDocuments.Estimate` returns the estimate
and the target's reservation, and an author over it gets a slower cartridge, not
a wall. An image that outgrows its machine's windows raises
`CartridgeCapacityException` naming what overran.

A `plot` sets one pixel of the declared `bitmap` to a palette entry. Coordinates
run from the top left, and a plot outside the surface is dropped rather than
wrapping onto another row. The surface's memory takes no single-byte write, so
each plot reads and rebuilds the halfword holding its pixel; two plots on the
same halfword therefore do not disturb each other.

A `blend` makes one surface translucent over whatever is drawn beneath it.
`surface` names `background`, `panel`, `middle`, `far`, `sprites` or `backdrop`
— `middle` and `far` being the two surfaces behind the document's own background,
which a turning background and the declared layers fill nearest first, and the
last two being every sprite and the colour behind everything—and `weight` is
the translucent surface's share in sixteenths, so 16 is opaque and 0 leaves only
what is below. Weights past 16 are held at 16 rather than wrapping. It is an
`agb` step: the Color machine has no blend unit, and its `fade` works by rebaking
palettes, which cannot mix two surfaces because a palette entry knows nothing
about what is drawn beneath it. A `blend` and a `fade` share one hardware
register, so the later step in a frame is the one that takes effect.

A `repeat` writes `index` with the iteration number and runs `body` `count`
times. The count is a literal in 1..255, never a variable, so the work a frame
can do stays bounded by inspection. A `break` leaves the innermost `repeat` and
is refused outside one; because it skips the increment, the index is left at the
iteration that broke, while a loop that finishes leaves it at `count`. A step
carrying a field belonging to another kind is refused rather than ignored.

Each frame samples input, evaluates rules in array order, then updates
presentation. A rule's gate must hold; an absent one always holds. Steps execute
immediately in order, so later steps and rules see earlier writes. There are no
hidden states or game-type switches.

Buttons are `a`, `b`, `start`, `select`, `up`, `down`, `left`, `right`. Modes are
`held`, `pressed`, `released`. Comparisons are unsigned and are named from the
engine's own vocabulary (the comparison subset of `Puck.State.ExpressionOp`, `ExpressionComparisons.All`): `Equal`,
`NotEqual`, `Less`, `LessOrEqual`, `Greater`, `GreaterOrEqual`. An action is
`{"target":{"state":"score"},"operation":"Add","value":"1"}`.
Operations are named from the engine's opcodes (`Puck.State.ExpressionOp`):
`Add`, `Subtract`, `Multiply`, `Divide`, `Remainder`, `BitAnd`, `BitOr`, `BitXor`,
`ShiftLeft` and `ShiftRight`; an ABSENT operation assigns, which is the one
combination no opcode spells. Byte arithmetic is unsigned and wraps modulo 256 on
every target; wide assignment, addition and subtraction use sixteen bits. A runtime zero divisor yields zero and a runtime shift of eight or more
yields zero, so no operand can trap; the literal forms of both are refused at
validation instead. A sprite with zero visibility, an invalid runtime
tile index, or a top-left position outside the native viewport is hidden.
The viewports are 160×144 and 240×160 pixels respectively.

The compiler enforces code/data capacity, and validation bounds the VRAM write queue with saturating arithmetic.
Scene guards read the frame snapshot even inside array indices. Inferred exclusive guards lose that discount
when a direct write, saved-state load or clock read can change their variable.
`CartridgeEffects` finds those writes — including the implicit ones a `load` or
`clock` step makes to save-state or clock variables — for both the capacity
analysis and this guard discount, so an implicit write is never mistaken for an
exclusive guard's safety.
`CartridgeCost` advises on per-frame work. That model counts abstract work units—one unit is an
eleventh of a `set` step writing a literal to a variable—and compares the
total against a per-frame reservation. The weights are measured, not estimated:
[`puck cartridge-cost`](../../reference/cli.md#puck-cartridge-costcartridge-cost-measurement)
boots `CartridgeCostMeasurement`'s probe documents on the emulated Color and Advanced machines and reports the
largest per-frame iteration count each sustains at full frame rate, and cost per
iteration is inversely proportional to that. Each target has its own weights and reservation;
changing `/target` can change the estimate and observed cadence. Cross-target unit totals are not comparable.

A primitive with no measured weight prices as `Unmodeled`, leaving the document without usable cost advice.
Cost alone does not refuse compilation, so a probe past a reservation still
compiles and simply misses frames. Adding a primitive therefore means measuring
it: add its shape to `CartridgeCostMeasurement.Shapes`, run `puck cartridge-cost`,
and fold the reported capacities into the weights. CGB exports are 32 KiB; AGB exports are
64 KiB. Source hashes identify canonical source; they are distinct from the
engine's hash of exported ROM bytes. `CartridgeCompilation.Variables` and `.Arrays` map source names to native
memory addresses for debugging and memory watches.

This version supports background maps written at run time, byte and wide state,
addressable byte arrays, sprites, cartridge audio and battery-backed state on every
target. The hgd target's `board` selects banked ROM, and its compiler places data in
the banks; visual editing is not yet part of this document schema. A blit compiles and runs on every target;
its display-off interval is not priced as ordinary frame work. Existing Tune audio
documents retain their separate compiler. These boundaries are explicit so
an editor cannot silently discard unsupported authored data.

## Embed an editor or compiler

Reference `ByteTerrace.Puck.GamingBricks.Forge` and the desired target package.
Keep a `CartridgeDraft`, edit it, then call `Check()` and
`ICartridgeCompiler.Compile(document)`. Both compilers are stateless; input data
alone determines emitted bytes. The caller owns filesystem I/O and machine
lifetime. No World service registration, process launch, BIOS download or
external compiler is required.

`LabelTable` is the shared machine-code label bookkeeping—allocate an id,
bind it to a byte offset, resolve it at fixup time, and refuse a branch naming
a label nothing bound. Both `Sm83Emitter` and `ThumbEmitter` hold one; the
fixup lists and patch encodings stay per-instruction-set.

The document compilers emit programs without a firmware dependency. The hosted
engines provide their own bundled firmware and `forge.play` uses their cold-boot
defaults. Fast boot remains an explicit engine option and retains firmware
services. A retail BIOS/hardware boot needs an appropriate supplied logo;
the lower-level AGB builder accepts one, but the source compiler does not claim
retail-boot compatibility. Firmware belongs to the machine, not the cartridge.

Run the native compiler/editor and emitter tests with:

```powershell
dotnet test tests/Puck.AdvancedGamingBrick.Forge.Tests -c Release
dotnet test tests/Puck.HumbleGamingBrick.Forge.Tests -c Release
```

## Documentation

- [Machine emulation manual](../README.md)
- [Cartridge format](cartridge-format.md)
- [Engine overview](../../overview.md)
- [Contributing to Puck](../../development/contributing.md)
- [API reference](../../api/index.md)
