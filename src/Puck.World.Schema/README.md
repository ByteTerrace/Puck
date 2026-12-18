# Puck.World.Schema

Puck.World.Schema defines the world data model: `puck.world.definition.v1`, the
versioned JSON document family that describes a world and a player—plus the
two egress families, `puck.world.projection.v1` (`WorldProjection.cs`) and
`puck.world.counterpart-attestation.v1` (`WorldCounterpartAttestation.cs`), which are what
a world hands a peer instead of itself. It also carries `puck.counters.report.v1`
(`WorldCountersReport.cs`), the report
[`puck bench counters`](../../docs/reference/cli.md#puck-bench-counters)
writes about a World run, so it shares the document context's strictness and
schema generation. It contains no rendering, no input
handling, and no server logic; it exists so the data the simulation runs on
remains independent of presentation. It also carries the
document-embedded vocabulary that a document's own rows type themselves
against—the admission section's entries/grants/disclosure tier, and the
channel/intent vector a document's motion and kit rows compile against—even
though those types keep the `Puck.World.Protocol` namespace their move here
did not rename (see "Namespace note" below).
[`Puck.World.Protocol`](../Puck.World.Protocol/README.md) is the wire
vocabulary layered on top of this document model; the runtime that folds
against both is [`Puck.World.Server`](../Puck.World.Server/README.md); the
process that composes everything is [`Puck.World`](../Puck.World/README.md).

Named `machines` rows carry an instance name, engine identifier, versioned provider
`configuration`, `running` flag, and optional ordered `memory` bindings. The host's
selected machine catalog validates provider fields; parsing without it preserves
the data and reports deferred provider checks. Configuration uses ordinary DSL
blocks and arrays. `WorldNameRegistry` includes machine and binding declarations
and each binding's state-row reference, so import aliases rewrite those names.
Hardware addresses are unsigned; formats, access modes, update policy, and
conversion policy are explicit. Construction resolves content symbols and checks
the actual runtime's hardware capabilities before admission.

## Discrete boards, cards, and turns

The discrete substrate shares `state.lattices` with physical fields. Declare a
`state.lattices` entry `$type: "grid"`, `"ring"`, `"hex"`, `"graph"`, or `"tiling"` (`Puck.State.LatticeTopology`'s
discrete cases—a `"box"` case exists too, for a 3-layer discrete board; the document's own
`"field"` case is `WorldFieldTopology`, registered through `WorldJsonVocabulary`) and bind an
integer/boolean row through `domain: { "$type": "cellsOf", "topology": "map", "empty": 0 }`. Only
a `"field"` lattice creates physical field storage, and a world may declare any number of named physical field
regions within the aggregate byte budgets. Each discrete topology admits 4096 cells, and a world's discrete
topologies hold at most 262,144 cells together (`TopologyCompilation.MaxDocumentCells`); a row of any domain may author a
capacity up to 4096 cells, and a slot or keys row that authors none gets 128. What all of a document's state may
occupy together is one figure in bytes, `ArenaCapacity.MaxBytes` (64 MiB): the arena's layout measures every column
at its full width, and a document that lays out past the ceiling is refused at the row that crossed. `world.state`
prints the measure beside the ceiling.

A `cellsOf` row may declare itself derived rather than authored:
`inverse: { "tokens": "pieceCell", "codes": "pieceCode" }` (`Puck.State.StateInverse`) names a keyed
integer row whose values name cells of the board's own topology and a row of the same shape giving each
token's code. The board's cell at `c` is the code of the LAST token—in `tokens`'s own cell order—whose
value names `c`; two tokens naming the same cell is not an authoring error, the later one in row order simply
wins and the earlier one's code is absent from the board. The board is never written directly—an
`UpsertStateCell`/`UpsertStateRow` targeting it, live or authored, is refused by name; write `tokens`/`codes`
instead, and `Puck.State.StateArena` recomputes the board's cells on every keyed write to either row and on
every load, so the journaled document already carries them. A candidate inside a journal scope keeps the same
answer: a write to `tokens` rewrites only the moved token's own two board cells.

The inverse declaration also proves a storage contract at validation and arena construction: every value admitted
by `codes` (after its `min`/`max` envelope and optional enum are intersected) must be admitted by the board's own
envelope and enum, and the board's `cellsOf.empty` value must be admitted by both. An incompatible declaration is
refused before state is loaded; keep the two rows' numeric and symbolic domains aligned when changing a board.

Grid keys are decimal `y * width + x` ordinals. Directions are `N`, `NE`, `E`,
`SE`, `S`, `SW`, `W`, `NW`; `wrap` is `None`, `X`, `Y`, or `Both`. Rings use
`width` cells, `depth: 1`, and `forward`/`backward`, with implicit wrapping.
Hexes use `radius` over `Puck.Maths.HexagonalIndex`: ordinal `i` is index `i`
(rings outward from the origin, consecutive ordinals adjacent), its
`(q, r)` are Eisenstein coordinates, and cell `(q, r)` sits at origin +
cellSize · (q − r/2, 0, r·√3/2). Hex directions are
`HexagonalCoordinate.Direction(0..5)`, counterclockwise from +q, which on the
board reads `E`, `SE`, `SW`, `W`, `NW`, `NE`—the same order `hexNeighbor`
counts. A graph is its adjacency table authored directly: `cells: [{id,
centre}]` (centre relative to `origin`, world units; ordinal `i` is
`cells[i]`), `directions: [{name, opposite}]` (a symmetric link names
itself), and `edges: [{from, to, direction, oneWay?}]`—an edge fills the
source's slot along its direction and, unless `oneWay`, the destination's slot
along the opposite, so a cell with k neighbours spreads its edges over k
distinct directions; a territory map, a star board (Nine Men's Morris),
or a tiling a tool emits. `$board:cellOf` resolves the nearest centre within
half a `cellSize`; `$board:offset` refuses a graph (there is no axis); its
symmetry group is the identity, so `$board:canonical` is the plain fingerprint.
A `tiling` (`family`, `radius`) is a graph generated at boot—`triangular`,
`kagome` (3.6.3.6), `truncatedSquare` (4.8.8), `rhombitrihexagonal` (3.4.6.4),
`truncatedHexagonal` (3.12.12), `elongatedTriangular` (3.3.3.4.4),
`truncatedTrihexagonal` (4.6.12), or `penrose` (P3 rhombs)—of every tile whose
centre lies within `radius` edge lengths of the origin, `cellSize` being the edge
length; ordinal 0 is the tile at the origin and ordinals grow outward, directions
are the edge normals by angle (`a0`, `a30`, … counterclockwise from +X, opposite
being +180°), and a position resolves to the nearest tile centre within half an
edge. The two snub tilings (3.3.4.3.4, 3.3.3.3.6) are not generated.
All shapes still carry the registry's required `origin` and `cellSize` fields.
Missing board entries read as the declared `empty` value. Wrapped scans stop
before revisiting their origin.

The compass/space-direction names above are each kind's DEFAULT—the
vocabulary it compiles when the topology authors no `directions`—never a
fixed table. A topology's own `directions` (an array of `{"name", "x", "y",
"z"}` steps) replaces that default WHOLESALE: `$board:neighbour`/`attacks`/
`$match:...:<direction>` and every other direction
token resolve against ONLY the authored list once one is declared. Grid/Hex/
Ring name planar steps as `x`/`y`; only `Box` may declare a nonzero `z`
(a layer step); a `Ring` (which has no second axis) refuses a nonzero `y`.
Every step's own negation must appear as another entry (so
the opposite-direction table above always closes), names and steps must be
distinct, the zero step is refused, and on a wrapped axis (a `Ring` always
wraps X) a step's magnitude must be under that axis' own width or depth—the
modulo wrap formula folds a step at or past the extent onto the wrong cell or
onto itself, so validation refuses it rather than leaving it to resolve
silently wrong; 1..64 entries are admitted (the bit width of the `long` mask
`$match:`'s direction-mask facet packs one bit per direction into). A
4-connected grid (orthogonal moves only) or a leaper's own named reach are
authored this way rather than composed from raw `$board:offset` deltas. A
physical field topology admits no `directions` at all—there is no discrete
adjacency to name.

Rule operands accept these bounded channels:

| Channel | Result |
|---|---|
| `$board:neighbour:<row>:<direction>` | Neighbour ordinal, or -1 at the edge |
| `$board:jumpDistance:<row>:<target>` or `$board:jumpDistance:<row>:cell:<targetRow>:<targetKey>` | Fewest non-capturing hops over occupied neighbours onto empty cells, changing direction as needed; the moving source is vacated. The live target is an integer cell ordinal, and an absent or out-of-range target returns -1. Returns 0 for the source, -1 when unreachable. Visits each cell once, works on boards wider than 64 cells. |
| `$board:pathCost:<row>:<target>:<maxCost>:<maxVisits>` or `$board:pathCost:<row>:cell:<targetRow>:<targetKey>:<maxCost>:<maxVisits>` | Minimum terrain entry cost to the literal `<target>` cell, or to whichever cell `<targetRow>`.`<targetKey>` holds at evaluation time; -1 when unreachable/unaffordable, -2 when the visit budget is exhausted |
| `$board:mask:<row>:<min>:<max>` | The 64-bit cell-set mask of cells whose value lies in min..max (bit c is cell ordinal c); the topology holds at most 64 cells |
| `$board:canonical:<row>` | The least 64-bit fingerprint of the whole board's values over every element, for boards of any size: pushed into a history ring, repetition up to symmetry is a pattern |
| `$board:fingerprint:<row>` | The 64-bit fingerprint of the whole board's values through the identity alone: the canonical fold's identity term, so a mirror image reads a different value. Go's ko check pushes it into a history ring to tell an exact position apart |
| `$board:cellOf:<row>:<bodyRef>` | The Grid cell a body's resolved world position falls in, or -1 |
| `$board:engaged:<row>:<player>` | 1 while the player sits at the tabletop whose board facet anchors the row's topology (its control applications name that placement), 0 otherwise; `board(engaged, <row>, <player>)`. `<player>` is a 1-based local seat or any body reference, `chair:<row>:<side>` naming whoever holds that chair, a local seat or a remote peer alike; a body no human occupies reads 0 |
| `$board:pointer:<row>:<player>` | The cell the player's pointer ray (`PlayerIntent.SourceRay`) meets on the board's playing surface (its board facet's `surface`), in fixed point, or -1 for no player, no ray or a miss; `board(pointer, <row>, <player>)`. The player need not sit at the board: an engagement is asked of `engaged` and `side` alone |
| `$board:side:<row>:<player>` | The side of the board the player plays from: the chair it holds, else the edge of the authored chair nearest its body (`engage.seats`; every edge when absent): 0 its -Z edge, 1 +X, 2 +Z, 3 -X (`WorldTabletopFrame.SeatSide`), or -1 for no player; `board(side, <row>, <player>)`. The standard seat library's `seatStepCell` turns a player's ahead and right presses into a cell step by it |
| `$board:offset:<row>:<dx>:<dz>` | The cell reached by an arbitrary (dx, dz) grid step from the key cell, or -1 |
| `$board:component:<row>:<min>:<max>:<maxVisits>` | The size of the connected component (along the topology's directions) of cells whose value lies in min..max that contains the key cell; 0 when the key cell is outside the range, -2 when the budget of settled cells runs out |
| `$board:boundary:<row>:<min>:<max>:<boundaryMin>:<boundaryMax>:<maxVisits>` | The count of distinct cells adjacent to that component whose value lies in boundaryMin..boundaryMax (`1:1:0:0:<n>` counts the empty cells around a component of 1s on an empty-is-0 board), on the same terms |
| `$board:boundaryAt:<row>:<min>:<max>:<boundaryMin>:<boundaryMax>:<maxVisits>` | The boundary a value in min..max placed on the empty key cell would have—the distinct cells in boundaryMin..boundaryMax beside the component it joins, the key cell excluded; -1 when the key cell is not empty |
| `$board:enclosedAt:<row>:<min>:<max>:<boundaryMin>:<boundaryMax>:<maxVisits>` | The cells of the components in min..max beside the empty key cell whose only boundary cell is that cell—what a value placed there encloses. `clearEnclosed` is the transform that sweeps them once the value lands |
| `$board:attacks:<row>:<min>:<max>:<directions>` | 1 when walking any of 1..4 comma-separated directions from the key cell finds, before any other occupied cell, one whose value lies in min..max; 0 otherwise. A single-direction first-blocker rule, unioned over the authored directions and filtered to a range—a slider's reach at one square in one call |
| `$match:<pattern>:<row>:<direction>:cell` | The first cell one step past the longest accepted prefix of the ray from the key cell in `direction`—the first cell the pattern REJECTS—or -1 when the whole ray is accepted |
| `$match:<pattern>:<row>:<direction>:distance` | The step count to that cell, or -1 on the same terms |
| `$phase:<row>` | The row's own generation—the same value a `PhaseGuard` checks against it |
| `$clock:<music>:phaseError` | Signed tick distance from the world's musical clock's current position to the nearest beat: `elapsed mod ticksPerBeat`, or that minus `ticksPerBeat` past half a beat (tied toward "past"). `music` must name the document's declared `music` row. |
| `$clock:<music>:beat`, `bar`, `beatInBar` | The clock's current beat and bar index since the music began, and the zero-based beat within its bar |
| `$clock:<music>:phaseErrorAt\|beatAt\|barAt\|beatInBarAt:<owner>:<channel>:<kind>:<occurrence>` | The same values for one input event, at its captured time plus the owner's calibration: the phase error in fixed seconds, and the nearest beat's index, bar and place in the bar. Absent when the event is not retained or recorded no music coordinates ([clock operands](../../docs/reference/audio.md#clock-operands)) |

A ray's first-blocker cell/distance is a `$match:` facet, not a `$board:`
channel—the identical ray walk read through the pattern engine, generalized
from "first cell not equal to the board's empty sentinel" to any authored
pattern (see "Patterns" below); an `n`-in-a-row check composes the same way,
reading a run-length pattern with the plain accept facet or `prefix`. A
rhythm hit window is an authored `compareState` range over `$clock:…:phaseError`
—never a dedicated effect or asset family.

Board operands use the ordinary predicate/source `key` for their origin,
including the existing `$cell:` dynamic-key form; `cellOf` accepts no
key—it takes a `bodyRef` in its place, the same `body:<n>`/
`argmax:<row>`/`argmin:<row>`/`cell:<row>:<key>` vocabulary `$distance:`/
`$los:`/`$nearest:` read. Both `cellOf` and `offset` answer for a `Grid` or a
`Hex` topology—a grid resolves world positions against its rectangular
frame and steps `offset` in `(dx, dz)`; a hex rounds to the nearest lattice
point and steps in `(dq, dr)` (`CompiledTopology.TryCellOf`/`TryOffset`/
`CellCentre`); a `Ring` row refuses them by name at compile.
A `Box` topology is `width` by `layers` by `depth` cells with the 26 space
directions: the grid's eight compass names in the layer, each prefixed `U`
or `D` for the layer above or below, and `U`/`D` alone; ordinals run
`(layer * depth + z) * width + x`, and `layerHeight` resolves a body's Y to
its layer the way `cellSize` resolves X and Z. Rays, masks under 64
cells, patterns, and path search apply to it unchanged; an `n`-in-a-row
check over a 4x4x4 cube is one 64-bit mask, or a run-length pattern read
with `$match:`.
Every discrete topology carries its point group, derived from its shape and
never authored, ALL of it one signed-axis-permutation spelling: an element
carries axis `A` to output position `k` with sign `S`, spelled `"+x-y+z"`
(letter per axis, sign first). A square grid's eight elements are
`identity`, `-x-z`, `-x+z`, `+x-z`, `+z+x`, `+z-x`, `-z+x`, `-z-x` (letters
`xz`, its two planar axes); a rectangle the four without quarter turns; a
hex board's twelve are the signed permutations of its cube coordinates
`(q, r, s)` (letters `qrs`) that keep `q + r + s == 0`—a bare permutation
or the same permutation negated throughout; a box the signed axis
permutations its equal extents admit (48 for a cube, 16 for a square prism,
8 otherwise, letters `xyz`); a ring the identity alone. A topology may
additionally author `elementAliases` (`[{"name": "rot90", "element":
"-z+x"}]`)—friendlier names an author may use interchangeably with the
canonical spelling wherever an element name is read; `world.topology` always
echoes the canonical form, plus every authored alias
(`aliases=rot90=-z+x`, or `aliases=none`). `world.topology <topology>
[<cell>]` lists every element and a cell's image under each—see the
`boardImage` (`topology`, `element`) expression op for how a rule authored
from one side's view reads the other side's position through `rot180`
inside an expression; `writeSet` composes the same carried mask back onto
a board.
A grid's `band` is the vertical half-extent about its origin's Y a position
must lie within for `cellOf` to answer a cell; 0 (the default) answers any
height, so a table's board authors a band and a piece on the floor beneath
it reads as off the board.
`offset` is the arbitrary-`(dx, dz)` sibling of `neighbour`'s fixed eight
directions—what a leaper (a piece whose reach is not a ray)
authors its geometry against.
Path search uses all topology neighbours, including grid diagonals, at the
destination cell's entry cost. Negative terrain is impassable. Equal-cost
nodes settle by ordinal; the visit bound counts settled nodes. A path budget
refusal is distinct from proof that no route exists.

`state.enums` declares symbolic value domains and `state.families` groups
consecutively declared rows under one name; an `Int` row names an enum through
its own `enum` member, and a write outside that enum's range is refused by name.
See [Enums](../../docs/reference/state/data-model.md#enums).

A plain keyed row with a declared `capacity` IS the stable token-identity
domain—no dedicated facet, just `StateDomain.Keys` (`Domain` omitted or
`{"$type": "keys"}`). Another row's `domain: {"$type": "keysOf", "row":
"cards"}` restricts its keys to that domain's; `valuesFrom` additionally
restricts integer positions to a named topology. A `domain: {"$type": "keysOf",
"row": "cards", "ordered": true}` row contains boolean membership cells. The
"every token belongs to exactly one zone" invariant is not engine law—it is
an authored rule (the garden's `poker-card-conservation` is one `compareValue`
gate summing `$reduce:count:` over every zone against the domain row's own count).
Cell order is pile order; two cards with equal ranks still have different
keys. Drawn-generator masks
are separate from these piles: each `drawnMasks` mask is four 64-bit words,
serialized as exactly 64 hexadecimal digits, and supports 256 drawn entries.

The closed `transformState` effect and transaction step carry one of `transfer`,
`setRay`, `pushRay`, `shuffle`, `sort`, `writeSet`, `boardCombine`, `arrange`,
`clearEnclosed`, `observe`, or the vector transforms `mix`, `mean`, `nearest`, and
`remember`. `clearEnclosed`
(`row`, `from`, `lower`, `upper`, optional `boundaryLower` and `boundaryUpper`) writes the board's empty value over every
component valued lower..upper beside the cell `from` names (a literal cell or
any dynamic key spelling) that has no liberty in the boundary range. Both
boundary bounds default to the board's empty value. Use the same bounds in
`$board:enclosedAt` to predict the capture before the value lands. `arrange` (`row`,
`from`, `fromKey`) reorders an ordered zone of at most 20 tokens into the
arrangement at the Lehmer rank read from an integer cell, rank 0 being the token
domain's own order—the inverse of `$reduce:arrangementRank`. `writeSet` (`row`, `set`, `setKey`,
`value`) writes one value into every cell of a board (at most 64 cells) whose
bit is set in a cell-set mask read from an integer cell—the one board-writing
form for a set built from `$board:mask`, `boardShift`/`boardImage`, and the
plain bit operators (`bitAnd`/`bitOr`/`bitXor`/`bitNot` compose two boards'
masks): populate a scratch
integer row with the composed expression, then `writeSet` it onto the board.
`setKey` may be a literal, or any dynamic key spelling a write accepts (a
binding token, a registered key family, an expression key, or a `$cell:` cell
indirection), resolved live before the write submits—a rule gated on the
held token paints `plan` from `legal[$cell:held:token]` after a `boardCombine
clear`, with no per-game code.
`boardCombine` (`row`, `operation`, `left`, `right`, `direction`, `element`,
`value`) is the same set algebra over boards of any size, one journaled
mutation per operation: `copy`, `fill`, `clear`, `and`, `or`, `xor`, `andNot`,
`not`, `shift` (along a direction, the move `boardShift` makes), and `image`
(through a point-group element, the move `boardImage` makes), every board over
one topology; a cell is a member when its value is not its board's `empty`,
members are written as `value`, and the rest read as empty. `copy` instead
preserves every source value, including the source's empty value when the
target declares a different one. Frames and live mutations use the same
`BoardCombination` kernel. A 19×19 board's
attack map is three `boardCombine`s where an 8×8's is one expression. The same
operation travels as the `TransformState` document mutation. A transform
composes a new row and one journal entry—that is what a mutation is; the read
path (operands, expressions, board queries, pattern words) is what allocates
nothing on the tick.
Transfers preserve keys and accept
`Key`, `First`, `Last`, `Random`, or `Slice` selectors; random selection names a
redrawable integer `streamDraw` site, and `count` (1..4096) moves that many
tokens in one mutation, each selected afresh from what remains, so a deal is
one journal entry; `Slice` moves the keyed token and every token after it as
one run, in order (a solitaire column from a card to its top), and onto the
same zone rotates that run to the other end. In rules, a transfer's `key` accepts
the same dynamic spellings as a state write, resolved before each transaction
step, and its `from` and `to` may be live zones: a rule declares a `zones`
table (ordered zones over one token domain, in index order; an empty entry
answers no index) and any row position in it—a `compareState` `state`, a
`$reduce:`/`$match:` row, a `$zone:` endpoint's zone, a transfer end, an
expression's row—spells `$zones[<index>]` with an infix key as the index
(`game[from]`, `$each`, `$local:<name>`, an expression), so one authored rule
serves every pile of a game; `forEach: "$zones"` visits the table's own
indices (`forEach: "$bodies"` visits every live body in ascending index order,
the facet `ILiveBodies` the world rule host serves, and `forEach: "$players"`
every body a player holds, `IWorldPlayers`), and an evaluation whose live index selects no entry reads its gate
closed (the table's gaps say which piles the rule is for; `world.rule.trace`
lists what each spelling selected). `$zone:<ordered-zone>:first|last` selects
an endpoint's original string key from the active store; an empty zone's
endpoint names no cell—no comparison holds against it and a write it
addresses refuses by name. Direct transform mutations carry literal keys. A cursor
advances only with the committed transfer. `setRay` (`row`, `from`, `direction`, `pattern`, `value`) walks a ray from
its origin and writes the longest run its named `patterns` row accepts—the
same compiled machine and prefix semantics `$match` reads, landed back on the
board instead of read as a fact; a bracket capture is authored as
`plus(opponent) . symbol(own)`, and it excludes the origin and refuses an
empty accepted prefix.
Moving a token along an affordable route is ordinary authoring, not a dedicated
transform: a gate compares a live `$board:pathCost` (its target read from
another row's cell, so the destination itself can move between evaluations)
against a live allowance, and a `transaction` debits the allowance by that
same expression while clearing the token's old occupancy/terrain cells and
setting its new position, occupancy, and terrain cells—the transaction's own
all-or-nothing commit is what makes the pathfind, the debit, and the occupancy
move atomic, with no board-writing transform of its own required.
`shuffle` reorders an ordered zone, or any other keyed row, in place by one
Fisher-Yates pass over a redrawable integer `streamDraw` site, consuming one
sample per position after the first (a 52-card deck advances the cursor by
51), so one transaction shuffles a whole deck and a replay deals the same
order.
Every written row requires edit authority. Transaction preflight leaves no
partial transfer, ray, cursor, allowance, or phase change after refusal.

A `phase` row is a guarded submission stamp: nothing but its own generation
(`sequence`, read back by `$phase:<row>`). `PhaseGuard` (`row`,
`sequence`, `participant`) is checked against a `TransformState` mutation's
declared phase row before the transform composes, and a guarded mutation's
success advances that row's generation by one in the same step—the guard
both admits and completes, so authoring several ungated moves before one ends
a turn is a matter of leaving those rows' `phaseOf` unset and reserving it for
the one row that should end it. `participant` names another actor on whose
behalf the mutation runs; only the world program may set it. Whose turn it
is, rounds, ready/skipped bitsets, and deadlines carry no engine support any
more—a world authors them as ordinary rows (a counter, a bitset board, a
keyed "active" row) written by the same generic effects every other row uses,
and gates them with ordinary rule conditions. Rows with `phaseOf` require the
corresponding guard on external gameplay transforms. Grant those players the
`TransformState` mutation kind, leaving document authoring to the authority.
A guard does not grant access to another player's units.

`visibility: {}` opts a row into public literal observations. `readers` limits
that audience to canonical authenticated principals; `readers: []` retains it
at the authority; `readersFrom` names a keyed text row whose cell texts are
tokens admitted beside `readers`, so a rule widens the audience by writing a
token (a showdown reveals a hand) and narrows it by clearing one. Row and cell restrictions intersect. What a hidden entry
leaves behind is the row's `visibility.hidden` policy: `Omit` (the default)
drops it with its key and pile position; `Count` reports only `hiddenCount`
on the observed row; `Placeholder` keeps each hidden entry in pile order as an
anonymous `hidden: true` cell with no key, value, text, or stamp, the card
back an opponent's hand shows. Token attributes inherit their containing
zone's restrictions. An absent policy preserves the existing
absence of raw state from presentation documents. This is an observation
payload, not a partial executable authority document. `StateObservations(row)`
queries require `observe state:<row>` and apply the submission's stamped
principal. Public federation observers receive public observations;
`Replica` is an explicitly trusted authority tier and retains the full document.
Presentation bindings into restricted state fail closed before flattening.

For remembered fog, a board's `knowledge: { "source": "truth", "mask": "sight" }`
names a compatible source board and boolean visibility board. An authority-only
`observe` transform copies currently visible values, stamps their last-seen
tick, and marks previously known cells outside sight as no longer visible.
Unseen cells remain absent; remembered values never refresh from hidden truth.
Rules author the visibility mask and refresh cadence. This does not generate
line of sight or render a tactical UI automatically.

A `patterns` row is a regular language over cell values, compiled once at
validation into a deterministic table the `$match:<pattern>:<row>[:<direction>]`
operand runs allocation-free, one indexed step per token (a zone or keyed
word reads whole, or from the token the operand's `key` names to the end of
the row—a solitaire column from a card to its top; a pattern's `value`
expression reads the current token as `$token` and the one before it as
`$previous`, the absent cell on the first, so "one rank lower in the same
suit" is `(rank[$token] == rank[$previous] - 1) * (suit[$token] == suit[$previous])`): `symbols` name value
ranges in the pattern's `kind` (overlaps refine into letters; at most 32
symbols, 64 letters) and `pattern` is the closed node vocabulary `symbol`,
`any`, `except`, `empty` (the empty word), `none` (the empty language),
`sequence`, `choice`, `all` (intersection), `not` (complement), `optional`,
`star`, `plus`, `repeat` (`min`..`max`, at most 128), matched against the
whole word. The machine's states are the pattern's
Brzozowski derivatives, kept canonical by similarity, so stars, complements,
and intersections are exact at any word length; `maxStates` (1..1024, default
64) is the state budget the compile refuses past, by name, at validation. The
word is a board ray from the operand key's origin (exclusive) in the named
direction, an ordered zone's cells read through the pattern's `attribute` row
in pile order or through its `value` expression (evaluated once per token in
the pattern's kind, where a state token keyed `$token` reads that token's cell
of any row keyed over the zone's domain, so `suit * 16 + rank` makes a
straight flush one word over one alphabet), or a keyed numeric row's own
cells; acceptance is always 1 or
0, and a board origin that names no cell reads the empty word. A trailing
`prefix` facet answers the length of the longest accepted prefix instead
(-1 when none), which is Reversi's flip count on a ray; a board source may
name `any` in place of a direction, answering the mask of accepting
directions (bit d for direction ordinal d) or, with a trailing `count`, how
many. `world.match` walks one word at the console and narrates every step:
value, letter, state, verdict. A row declaring `domain: { "$type": "ring", "capacity": 1..4096, "empty": ... }`
is a ring of the last pushed values, the temporal twin of a ray: the
`pushState` effect (exactly one of `value`, `fromState`, or `expression`)
appends to it and advances its `historyCursor`;
`$history:<row>:<age>` reads the value `age` pushes ago (0 is the latest,
`empty` past what the ring holds); `$match:<pattern>:<row>` reads the ring
oldest first, so a combo, a rhythm window, or "three claims then silence" is
one pattern. `world.state <row>` echoes capacity, cursor, and how much of
the ring is held. `sort` reorders `row` stably by `by`, one or more distinct
numeric keys (`row`, `descending`) in precedence order, each priced on the work
sheet: over an ordered zone the keys are token attributes sharing the zone's
token domain, and naming the target row as the sole key orders a keyed or
ordered numeric row by its own values. A stable sort is what turns a
multiset question into a regular one: Reversi's
flank is `them+ me` on a ray, a straight is five consecutive rank symbols over
a sorted hand, a five-dice large straight is a `choice` of two sequences over a
sorted tray. `world.patterns` echoes each compiled table; `world.budget`
carries the states and the word cap.

See [Keep draws private](../../docs/reference/state/generators.md#keep-draws-private)
for declaring a private stream and saving or replaying its draws.

**The tabletop primitive.** A placement's `board` facet (`WorldPlacementBoard`)
anchors a discrete `Grid` topology's own world-space frame (its declared
`origin`/`cellSize`—no separate frame member) to a physical row/body-based
game. `cellSize` is the divisor `$board:cellOf` resolves world positions
against, so `TopologyCompilation.TryValidate` refuses a `Grid` whose
`cellSize` does not quantize to a positive Q48.16 value, or whose `origin`
does not fit one, at document validation rather than at the per-tick rule
path. `topology` names the anchored Grid; `occupancy` names the board row the
engine reads back; `turn`/`verdict`/`move`/`plan` are author-named convenience
rows a `world.tabletop` read-back echoes together, never engine-interpreted—
any tabletop game names whichever it needs. A topology is carried by at most
one placement (validated). `enforcement` (`WorldBoardEnforcement`, default
`record`) is the one engine-side, game-agnostic reaction to `verdict` refusing
a move: `record` is the behaviour above (a rejected candidate stands, undone by
nothing); `return` poses the mover—the body whose `$board:cellOf` reads
`move`'s `to` cell—back onto `move`'s `from` cell, on the tick `verdict`
transitions from `accept` (default 1, the value that reads as legal) to any
other value. The transition is an edge, not a level: a `verdict` left sitting
at its refusing value returns the mover exactly once, and the engine remembers
the last `verdict` it saw per board binding to detect it, so the remembered
value folds into the state hash and the checkpoint. `return` requires both
`move` and `verdict` to be authored (validated).

**Pointing at a board.** A board facet's `surface` is the height above its
topology's origin of the plane a pointer ray picks a cell on. Any player's ray
picks on it (`board(pointer, <row>, <player>)`), seated at the board or looking
at it through a camera of its own, as an overhead seat does
([`overhead.puck`](../../worlds/standard/overhead.puck)); a world with a board
is a world whose seats send their pointer rays.

**Sitting down at a tabletop.** A board facet's optional `engage` block
(`WorldTabletopEngage`: `channel`, `radius`, `pitch`, `margin`,
`seats`) makes the table engageable like a device. The seat's context button (`channel`,
a declared channel, the debug world's `interact`) within `radius` of the
board's centre composes a capturing `control placement:<id>` application, so the
avatar stands still, and the same button leaves (the context-button probe,
nearest target first, screens and tabletops together; several seats may sit at
one table). A seat sits in the authored chair (`seats`, each a `yawDegrees` facing
in whole quarter turns, as a spawn point faces) that faces where it stands most
squarely, so a board laid out for one player's view reads the right way round
wherever the player walks up; absent, every edge is a chair. Seated, the seat's camera eases to the board view
(`WorldTabletopFraming`): the whole board from the side of the chair it sits in,
at `pitch` degrees above the horizontal with `margin` metres around it, and the
seat's binding context family `engagement` reads `tabletop`, so a world's
context row can give it the table's controls. The game stays rules: they read
the seat's channels and the three `$board:` seat operands above
(`engaged`, `pointer`, `side`), the pointer meeting the board's `surface`
plane, all in fixed point from the document, the seat's
application set, its body and its ray (`WorldTabletopFrame`). A game station's
holodeck chess is the worked game ([`game-station.md`](../../worlds/gallery/game-station.md)). The shipped
`body.carry` facet (`WorldCarry`) is a
separate primitive: it picks up a rigid body, never a placement or board. The
bridge from rigid bodies to this row is authored, not built
in: a world rule reads each piece's `$board:cellOf:<occupancy row>:body:<n>`
on `$physics:quiescent`'s rising edge (a settle, never every tick) and writes
its code into the occupancy row at that resolved cell—see the
chess library's [`rules.puck`](../../worlds/standard/games/chess/rules.puck) judge (`chessJudge`) for the worked pattern (retain the accepted
board while clearing and deriving fresh occupancy, detect which single piece
moved between two occupied board cells—a piece whose cell resolves to no
cell, before or after (captured, lifted off, knocked clear), never itself
qualifies as the mover, so its own disappearance is never ruled legal or
illegal by its own color—then a verdict any authored predicate—occupancy, turn order,
a `$match:…:cell`/`$board:offset` movement-geometry check—may set to 0
without touching the mover; a legal verdict alone advances turn and adopts the
new position into `lastLegal`). The debug world's chess table authors the default
`record` enforcement: an illegal move is recorded and never undone by the
engine—see `enforcement` above for the `return` alternative. Every top-level
`setState`/`addState`/etc. effect preflights and applies on its own; only an
explicit `transaction` groups writes atomically. A `body.pose` reposition
is a kinematic write: one that leaves the piece resting on its support (its
authored resting height) does not itself disturb the rigid census and leaves
the board unrevised, while one that drops the piece onto or above its
support un-rests it and crosses `$physics:quiescent`'s Edge on settle with no
impulse needed at all—pair a resting-height pose with a negligible
`body.impulse` (or drive the whole move by impulse) to trigger a derive
without relying on drop height. Wake a piece along its own up axis where
the kit's rigid friction is high—a horizontal wake couples into spin under
Coulomb/rolling friction and can drift the piece across a cell boundary
before the census re-quiesces. `physics(quiescent)` is population-wide.
`physics(quiescent, "<scope>")` restricts the same census to the bodies of
that authored replay scope or keyed placement roster: active, uncarried rigid
bodies must be resting; other bodies contribute nothing. A game station's
holodeck chess reads its pieces' roster this way (`physics(quiescent,
"pieceCode")`), so a settling body at another station cannot delay its judge.

The shipped chess module uses `$board:mask` to locate a candidate's source and
destination. Four lossless bit planes encode the cell alphabet; their before/after
mask differences detect every changed cell;
the candidate's at most four affected cells are then checked directly, with all
changes outside that footprint counted as mismatches. The result catches changes
that occupancy masks alone cannot see.
Local bindings hold geometry and attack intermediates; empty-ray patterns and
board attack queries supply slider reach. Accepted state is distinct from the
physical observation, so incomplete or rejected arrangements never replace the
legal baseline. Acceptance commits its bookkeeping in one transaction. See the
[chess authoring notes](../Puck.World/README.md#the-world-as-data) for promotion,
castling rights, duplicate occupancy, and diagnostic limitations.

The [tabletop state fixture](../../experimental/tests/Puck.World.Canaries/tabletop-state/fixture.puck)
and its [positive script](../../experimental/tests/Puck.World.Canaries/tabletop-state/positive.script.txt)
exercise movement, pile order, ray flips, phase progression, and replay through
the real headless application. The [control script](../../experimental/tests/Puck.World.Canaries/tabletop-state/discriminating.script.txt)
checks that an occupied destination spends nothing. Complex scoring remains
an addon concern; these operators introduce no scripts, recursion, or open loops.

A `keysOf` row that authors no `capacity` is priced at the 4096-cell row
ceiling by every transform and sweep that addresses it—an attribute row keyed
over a small domain (a poker hand's `rank`/`suit`, 52 cards) that omits
`capacity` makes every `sort` by it and every rule sweeping it pay that
ceiling rather than its own size, and dropping the
attribute row's own `keysOf` domain entirely (to save that budget) makes its
cells resolve through no zone-scoped visibility at all, reading fully public
regardless of the zone's own disclosure. Author `capacity` on a `keysOf` row
to both price and disclose it correctly.

Each imported game under `Assets/worlds/games/` is a document fragment,
composed through ordinary `imports` (see "Document composition" below) rather
than `defaults` imports: one document refining another cannot express "several
independent slices of one document" without imposing an artificial order
between unrelated games, while sibling imports can, because they are
collision-checked rather than silently overridden—a same-name member of an
object or of a same-key row, or an unkeyed list, two games both declare refuses
by name unless the importing file's own body restates it. Content genuinely shared between two
games' documents (`billiardsColors`, read by both billiards and bowling)
stays substrate in the importing file rather than being forced under either
game's own arbitrary ownership. `ModularTransform` stays a C# concern rather
than an author-facing matrix; a quasicrystal inflation arrives as a
generator draw source, the same seam the tiling generators below already
use, not as authored linear-algebra content. A walker's own capsule reach
already exceeds a 0.2 m board cell, so no body can stand on a table-scaled
board itself without risking contact—an author keeps a walking kit at a
standoff beside the table and moves pieces by console verb or rule rather
than by having the body touch the board.

## The dependency firewall

`Puck.World.Schema` references only `Puck.Abstractions`, `Puck.Assets`,
`Puck.Attestation`, `Puck.Commands`, `Puck.Hosting`, `Puck.Maths`,
`Puck.Physics`, `Puck.State`, `Puck.Text`, and `Puck.World.Authoring` (see
`Puck.World.Schema.csproj`). An architecture lane profile in
`build/Architecture.props` enforces the absences that matter: no GPU backend,
no presentation project, no `Puck.Overlays`, no `Puck.Input`, no
`Puck.World.Protocol`, and no `Puck.World.Server`. Adding a forbidden
reference fails the build with a `PUCKARCH` diagnostic naming the arrival
path.

The state and rule engine beneath the document is
[`Puck.State`](../../docs/reference/state.md): the section contract (`IStateSection`),
the row/cell substrate, the traits, the domains, the topologies, the generators,
the patterns, the catalog, and the reader all live there with no world name.
What stays here is what names a world: the document's own section and row
(`WorldStateSection`/`WorldStateRow`—the `body`/`identity` slot lanes and the
`gatesDrive`/`field` traits), the physical lattice case (`WorldFieldTopology`),
the placement-anchored topology find (`WorldTopologyCompilation`), the
definition-anchored reader (`WorldStateReader`), the disclosure composer over
principals (`WorldStateDisclosure`), the boot-only draw sites
(`WorldDrawSites`), the asset row loader (`WorldAssetRowLoader`), and the JSON seam
that adds the document's arms to the engine's polymorphic bases
(`WorldJsonContext` over `WorldJsonSourceContext`, `WorldJsonVocabulary`).

Several validation/serialization paths genuinely need knowledge this project is
denied. Each crosses through a static injection point every composition root
wires with a module initializer before `Main` runs—one shared method,
`Puck.World.WorldSchemaVocabularyHooks.Install` (`Puck.World.Vocabulary`), called by
`WorldDataHookInstaller` (`Puck.World`), `CliWorldVocabulary` (`Puck.Cli.Worlds`), `WorldSiloDataHookInstaller`
(`Puck.World.Silo`), and `TestHookInstaller` (`tests/Puck.World.Transpiler.Tests`), so a
seam one process wires and another does not cannot exist:

- `BindingVocabularyHook.cs` lints a composed binding overlay against the live
  command/channel vocabulary (which needs `Puck.Input`).
- `InputSourceVocabularyHook.cs` answers whether a string names a declared
  physical control—the id a `bindingBar.slotSet` entry and an `icons.badges`
  row are keyed by, resolved against `Puck.Input.InputSourceVocabulary`.
- `GamepadFamilyVocabularyHook.cs` answers whether a badge override's family
  name is a declared `Puck.Input.Devices.GamepadType` member.
- `ContextFamilyVocabularyHook.cs` supplies the built-in context-family names an
  authored `seatModes` family must not collide with, derived from
  `Puck.World.WorldContextFamilies.Families` rather than mirrored here.
- `MutationKindVocabularyHook.cs` round-trips a `MutationKindMask` field
  (`WorldGrant.KindMask`) by NAME (`verbs:UpsertStateCell,RemoveStateCell`)
  against `WorldMutationKindCatalog`, which lives in `Puck.World.Protocol`,
  downstream of this project.
- `WorldPostProcessVocabularyHook.cs` answers whether a `views.post[].package`
  id names a post-process package in the host's render graph package catalog
  (`Puck.Shaders.RenderGraphPackageCatalog.Engine`, which `Puck.World.Client`
  reaches directly).
- `WorldProbeVocabularyHook.cs` checks a `probes[].kind` key against the
  catalog in `Puck.World.Server`; that catalog arrives as a parameter to the
  shared installer, since `Puck.World.Client` does not reference
  `Puck.World.Server`.

Every validation path is covered without this project ever naming `Puck.Input`,
`Puck.World.Client`, or `Puck.World.Protocol`.

## Namespace note

A handful of files carry the `Puck.World.Protocol` namespace despite
physically living in this project: `ChannelPolicy.cs`, `ClosedBitset.cs`,
`ControlApplication.cs`, `MutationKindMask.cs`, `MutationKindVocabularyHook.cs`,
`PlayerIntent.cs`, `WorldAdmission.cs`, `WorldAdmissionDoor.cs`,
`WorldCapabilityRequests.cs`, `WorldDocumentWriteMask.cs`,
`WorldEntityAddress.cs`, `WorldGrant.cs`, `Grantee.cs`, and
`PrincipalTokens.cs`. These types are document-embedded (a grant row, its
grantee, a channel value ride inside `WorldDefinition` itself), so they
live beside the document model while every caller spells them
`Puck.World.Protocol.WorldGrant` and so on.

## `puck.world.definition.v1`—the world definition

`WorldDefinition.cs` is one aggregate record with a section record per concern;
the section list is the `WorldSection` enum in `WorldGrant.cs` (kits,
screens, machines, cameras, spawns, motion, population, render, addons,
bindings, creations, placements, authoring, speakers, tunes, patches, audio,
collision, host, views, looks, grants, hud, state, input hold, rules,
groups, properties, interactions, player defaults, probes,
dynamics, curves, tables). Worlds live as data
in asset packages under `worlds/` (the debug world is `worlds/debug/`). The quarantined island is
`experimental/src/Puck.World/Assets/worlds/puck.world.json` (the island), a `basis` delta over `standard.puck`;
`pipeline.puck` and `moth-courtyard.puck` are diagnostic scenes a
`--world` argument names. Its districts—`dive`, `kart`, `jump`, `studio`,
`arena`, `arcade`, `granaries`—are imported `puck.world.definition.v1` module
fragments under `worlds/modules/` (see `modules/README.md`); tabletop games
live as imported fragments under `worlds/games/`. The corner shards
(`quilt-nw`, `quilt-ne`, `quilt-se`, `quilt-sw`, plus `quilt-nw-gap`) under
`worlds/shards/` are non-game adjacency/federation stress content, each a
`basis` delta over the island (see "Document composition" below). The movement platform
every kit rides is documented on its kit's `WorldMotion`
row (`Speed`/`Turn`, `MoveFrame`, `Facing` (the rate a body turns toward its
push, and the speed below which it turns at once), the up-axis steering ceilings
`upTurn` (field/contact) and the obstruction-witness latch `obstruction`
(displacement/idleThreshold/graceSeconds)—both default to the engine's own
rates; `WorldTurn.MaxPitch` is the drive frame's own pitch clamp; `groundSnap` is
the downward reach within which a grounded walker follows a surface (0.3 m
by default, scaled with the body, zero disables it); `stepHeight` is the tallest riser a grounded walker
walks up onto, scaled with the body, zero by default and never negative; `plane` (`WorldMotionPlane`: a `normal`
and an `offset` along it) is a plane of the world the kit's bodies move in, held at the one door every move of a
body goes through, so no push, impulse or carrier takes a body out of it, and absent by default), the
frame its MoveAdvance/MoveStrafe channel rows are authored in
(`channels[].frame`, `ChannelFrame`: `World` raw, `Camera` camera-relative,
`Heading` body-relative with `Turn` steering—the stick's
`player.move` is camera-framed by its own definition, so keyboard-in-heading
beside stick-in-camera is one document), and the seat rig's own `dynamics` op
(a named `dynamics` row shaping the boom ease). Beside `holds`, the motion row's
`shaping` table admits a row carrying an `across` facet—the anisotropic drive
decomposition (longitudinal accel/reversalRate/coast via `along`, lateral
convergence via `across`, a held drift row authored ahead of the ordinary one,
`Turn`'s own speed-scaled steering authority, optional pitched flight)
`ShapeVelocity` reads against the heading whichever frame op resolved it
(`ResolveDriveFrame` for a kart, `ResolveYawAttitudeAndPlanarFrame` for a
wheeled body under `walk`), its throttle the advance along that heading of the
target `ComputePlanarTargetVelocity` resolves. A kart is the same motion
row plus an `across` shaping row exactly as a swimmer is the same motion row
plus a `Medium` hold row; a program selecting `ShapeVelocity` against a kit
authoring no shaping row refuses by the `Shaping` tuning facet's name. An
omitted engage/release/reversalRate/lateral rate means exact convergence,
while an explicit rate must be positive; drive-only reversalRate/backwardSpeed
values are refused on a whole-vector row. The loader resolves the `--world` document (a package's entry through
`WorldPackageManifest.cs`; there is no default world) and refuses a missing,
unreadable, or invalid file by name; `WorldDefinitionLoader.cs` owns that
boundary.

Creations carrying timeline frames or drivers render placements through the
animated stamp pool. Driver-only scenery can read presentation time and shared
world state without a body. These placements use the same registration limits
and static-facet restrictions as timeline animation: no distribution, mirror,
creation noise, portal surfaces or response-driven prototype swaps.

**Static surface placement.** `WorldPlacement.Surface` derives each occurrence root from
explicitly named static contact geometry. `WorldPlacementStamp.Resolve` is the one
canonical fixed-point occurrence stream for rendering, collision, query fields,
picking and the scene census; an undistributed, unmirrored accepted root also
supplies its resolved placement frame. Distributions keep their group frame,
including gravity sources: filtering to one survivor never selects a new group root. Projection keeps
the authored orientation, and does not imply normal alignment. See
`WorldPlacementSurface` for the authored ray, normal-facing admission and miss
policy, and `WorldPlacementStamp.TryValidateSurface` for source restrictions.

Selected contact documents, their canonical frames/distributions/scales and margins,
the candidate row and world seed are derivation inputs. A changed selected source
replaces dependent plans and retained contact/emission identities; camera motion and
unrelated state roots do no projection. `CodeDerivedTable` retires cached generations
after code updates. `world.boot` exposes actual projection rays, normal samples,
admission/rejection, field/plan derivations and created occurrence payload; these are
work/storage observations, not additional simulation state or a process-memory total.
A rejected candidate does not renumber surviving shared-instance identities.

**Placement facets.** A `WorldPlacement` row (the `placements` section) is a
creation stamp plus optional facets—`Solid`, `Emission`, `Inhabit`,
`FaceSources`, `Region` (`WorldPlacementRegion`): a NAMED VOLUME, a
sphere or an oriented box in the placement's resolved frame (`WorldPlacementRegion.ShapeAt`), addressed by the
placement's own `Id`, that `Server/WorldEventFeed.cs` watches for body
enter/exit edges (see `WorldEventFeed` for delivery to addons); and
`Attach` (`WorldPlacementAttach`, new): binds the row's resolved world pose to
a live population body's transform (0-based entity index, the SAME indexing
`WorldAnchor.Entity`/`body:<n>` use) plus an authored local offset rotated
into the body's own frame. Two derivations off the one facet: the
authoritative fixed-point resolve
(`Server/WorldPlacementAttachment.TryResolve`, what the `world.attachments`
read-back calls), and the rendered pose—presentation float over the client's
interpolated body pose, packed every frame by `Client/WorldCreationInstances.cs`, so
the row visibly RIDES its body. An attached row therefore draws through the
live creation storage rather than as a static stamp (Client/WorldPlacementStamper.IsStaticStamp). It allocates actual motion slots without a registration ceiling; authored Position/YawDegrees become inert. `Region`, `Solid` (under the
analytic contact provider), and `Emission` all read the resolved DYNAMIC pose
instead of refusing outright (`Server/WorldEventFeed.CollectRegions`,
`Server/WorldColliderSet.RefreshAttached`,
`Client/WorldAnchorPoses`)—an equipped item's
aura, hitbox, or voice tracks the carrier, and an inactive carrier makes the
facet contribute/sense/sound nothing rather than at a stale point.
`Distribution`/`Mirror` (static-stamp-only) and `Inhabit` (a row cannot both
spawn its own bodies and ride another's) stay refused, and `Solid` stays
refused under the FIELD contact provider (it compiles every solid row's
geometry once into one SDF program, never rebuilt per tick). `Inhabit.Count`
(`WorldPlacementInhabitCount`) is an authored literal or a `{"row", "key"}`
cell reference naming a declared Int row—a cell reference is bounded (never
statically checked) to the world's peer capacity and validated only for the
row's kind and key shape; `Server/WorldPopulation.ReconcileInhabitCounts`
admits and retires the live census to track the cell.
`Contribution` (`WorldPlacementContribution`) makes the row a SLOT: the host
authors the frame (`Tenure`—`Presence`/`Endowed`—plus `SlotCreationId`, the
watched `Link` adjacency row name, and `GraceSeconds`), and a federation partner
fills it with a creation of their own through an ordinary `UpsertPlacement`.
`Contributor` and `RetractDeadlineTick` are SERVER-STAMPED: the compose arm
(`Server/WorldTick.Contributions.cs`) reads the contributor off the submitting
principal and refuses a payload that names either, and the per-tick presence
sweep owns the deadline. An unfilled slot shows its own `SlotCreationId`, so
there is no creationless placement to represent—the validator pins the pair
(`WorldDefinitionValidator.Contribution.cs`): unfilled requires
`creationId == slotCreationId`, filled requires them to differ. Read back with
`world.contributions`.
`Respond` (`WorldPlacementResponse` rows) is a STATE-DRIVEN prototype swap: an
ordered list of `{When, PrototypeId}` entries, each `When` a lattice-field
condition (the SAME `WorldFieldCondition` grammar a `fields.reactions`
Transform/Expose condition uses, tested at the placement's own coupled lattice
cell, `Puck.Physics.Fields.FieldLattice.TryBodyCellOf`) or a state-cell
condition. The per-tick sweep (`Server/WorldTick.Responses.cs`, run right after
the field lattice steps) tests every entry and records which held in the row's
`Holding` (`WorldResponseHolding`, the set of held entries as machine words, so a
row lists as many entries as `WorldResponseCapacity.MaxEntries` admits) through
the response selection install. The
authored `PrototypeId` is never overwritten: the row shows the first holding
entry (`ShownPrototypeId`, which every draw and collide consumer reads), and its
authored prototype once none holds. Refused alongside
`Inhabit`/`FaceSources`, and every candidate prototype (the row's own and every
entry's) must be a declared creation; an animated one draws through the stamp
pool while the row shows it. Read back with
`world.responses`.
`Pointer` (`WorldPointerSurface`) is a rectangle in the row's frame that a
seat's pointer ray maps onto (`MappingIn`, over the row's resolved frame), with
named `WorldPointerRegion` rectangles; the `$pointer:` rule operand names the
row by its id and hit-tests a region or a list region's row. Refused on an
attached row.
`Deal` (`WorldPlacementDeal`) makes the row a template whose instances are
dealt from a keyed `state.world` row of any cell kind: one child placement per
cell, named `<template>/<cellKey>`, parented to the template at an offset of
the template's own `Distribution` region (Lattice, Noise or Hex—a Disc
or Points region is refused by name; the region must materialize at least the
row's capacity, refused quoting both), carrying the template's prototype,
`Solid`, `Grip`, `Region`, and `Emission`. A `hex(cellSize, radius)` region
(`WorldDistributionRegion.Hex`) lays its instances on a hex disk in
`HexagonalIndex` order, instance `i` where a `hex` topology of the same radius
and cell size centres cell `i` (both through `HexagonalCoordinate.PlanarCentre`).
`deal.slots` (`WorldDealSlots`) says where a cell's child stands: `Free`, the
default, takes the lowest free slot and keeps it while the cell stays; `Key`
stands it at the slot its key names as a decimal ordinal, so a board keyed by
cell ordinal over a hex region stands each child on its own cell whichever cells
are present, a key past the region deals nothing (counted as overflow), and a
reader shown fewer cells sees the rest at the same slots, with no placeholder
back for a withheld cell. `Key` is refused beside `reflow`. `deal.variants` names a second keyed
row read at the same key and maps its cell's text (an integer cell spelled as
text) to the prototype the child shows; every map value must resolve to a
declared, non-animated creation. The template renders nothing and collides
with nothing itself (`Client/WorldPlacementStamper.IsStaticStamp`,
`Server/WorldColliderSet`, `Server/WorldSolidField`, `Server/WorldEventFeed.CollectRegions`
all skip it), and is exempt from the distributed-parent refusal
(`WorldPlacementFrameCompilation`). Refused alongside `Inhabit`/`Attach`/
`Respond`/`Mirror`/`FaceSources`. An authored placement id spelling the child
separator `/` is refused by name; only the per-tick sweep
(`Server/WorldTick.Deals.cs`) mints one. Every placement id, dealt or authored,
is refused by name when it carries `:` or is exactly `$each`, since a channel
names a placement by id (`WorldPlacement.TryValidateId`). Read back with `world.placements`;
`world.budget` counts every template's offsets beside the static instances.
`Solid` compiles the same creation-shape transform chain the renderer emits.
The field provider evaluates that SDF geometry directly; the analytic provider
materializes exact isotropically scaled spheres and conservative world-axis
bounds for every other finite primitive copy, capped document-wide by
`WorldPlacementPolicy.MaxSolidPlacementColliders`. Authored body colliders
compile here into `Puck.Physics`' fixed collider vocabulary; contact geometry
does not live in the document assembly. A solid's `passes` (`WorldSolid.Passes`)
name body counter registers: a body holding any of them nonzero meets none of
the row's colliders and every other body meets them all, decided on the
authority from the moving body's own registers. A solid's `from`
(`WorldSolid.From`) is the side it is met from, a direction in the row's own
frame: a body meets the row only while it stands clear of it on that side, its
lowest point along the direction no lower than the row's highest, and passes
through it otherwise, so `from [0, 1, 0]` is a platform a body jumps up through
and lands on. The authority decides it from the body's pose at the start of
each of its steps (`WorldColliderSet.PassedSides`), within the contact skin, so
a body standing on the row keeps meeting it. A convex collider is measured to
its support point and a field collider to its frame's box. A row with passes
or a side is kept live by row (`WorldPlacementStamp.CollidesLive`), the set one
body's sweep can leave a row out of (`WorldColliderSet.HoldPasses`, opened only
by `WorldPopulation.HoldPasses`). The validator refuses a pass that names no
declared counter, a repeated one, more than `WorldSolid.MaxPassRegisters`
distinct registers across the document, a `from` that is zero or not finite,
and passes or a side on a screen's slab.
`WorldAddonRow` similarly gained `MemoryWatches` (`WorldAddonMemoryWatch`
rows: `Screen`/`Address`/`Length`)—the machine-memory-watch event family's
addon-scoped declaration.

**Document composition.** A world file may name `imports`—an ORDERED list of
entries, each `{"document": "<path>"}` resolved against its own directory,
optionally `"as": "<alias>"` (`WorldImport`). An entry carrying
`"defaults": true` names a document the file refines; the others let several
files each own one disjoint slice of a world (one per game in the garden).
Composition applies the defaults imports, the ordinary imports, and the file's
own body in order. Each tier folds its imports in list order. Across layers, authored members override, omitted members inherit, an
authored `null` clears, `$type`-changed union objects replace wholesale, and
an object carrying `"$replace": true` replaces wholesale with its member order and literal nulls preserved
(the marker is consumed). The inverse diff uses this when merging cannot reproduce an object's key order.
Identity-keyed row lists (the first of `id`/`name`/`key`/`index` on every row of
both sides—`key` covers a state row's own `cells`—or a grant row's
`grantee`+`capability`+`subject` triple) merge by key with
`{"…", "$drop": true}` tombstones and a leading `{"$replace": true}` marker for
wholesale replacement. Between a layer and the one above it that relationship is
a refine (the upper row always wins); between two imports in the same tier it is a
collision—a same-name member of an object or of a same-key row (whose other
members combine), or the same unkeyed list, authored by both refuses by name UNLESS the importing file's own body also declares that
same path (the explicit resolution; two imports merely agreeing on an inherited
value, e.g. through a shared import, never collides, and an empty list authors no
row to collide with). `WorldDocumentBasis.cs`
owns the merge, the import fold (`TryMergeImports`), and the inverse diff;
`WorldDefinitionFileSource.cs` resolves the whole import graph (depth-capped,
cycles refused by name) on every file load—boot, `world.load`/`world.reload`,
replay re-drives, and neighbour resolution—strips the consumed `imports`
member, and hands the composed tree to the one strict parse → migrate →
validate gate, so a live document never carries it and every wire egress is
self-contained. A
derived document's content pin folds each distinct document's SHA-256 digest in
first-read order (`TryComposeChainBytes`), so a template or import edit moves every dependent
pin. Callers that need the effective scalar's authored file, JSON pointer and
original value supply `WorldDocumentOrigins` to composition. The existing merge
carries that sidecar through retained fields and file-path relocation; overwritten
or tombstoned fields contribute no effective origin. Origins retain immutable
source scalars and serialize them on demand; weak node keys never retain a
superseded merge tree. Annotated images share those origin records with their
readers; an unannotated image must recompose for a provenance reader. No
provenance is serialized into the world document.

The file composer owns each tree it parses, including a cache hit's fresh parse.
`WorldDocumentBasis.TryMergeInto` applies successive layers to that accumulator,
retaining inherited subtrees in place and indexing keyed rows. Only a caller
requesting the pre-body stack forks a snapshot. The public `TryMerge` clones its
basis before entering the same mutation path, preserving independent inputs and
results; cached images store bytes, never caller-owned mutable trees.

`world.save` preserves the derivation of the file it overwrites
(`SavePreservingImports`): the delta is taken against the canonical form of the
composed imports, so a row the save left alone stays out of it, and it
is proved before anything lands by composing the bytes to be written through
the same composer a load uses and comparing the parsed result with the saved
definition. A delta that composition refuses (a host restating a row its import
does not export) or that parses to anything else degrades to a flat save with a
named note. `world.status` echoes the source file's imports;
`world.imports` prints the whole resolved composition stack in merge order, each
file paired with the alias it composed under and the top-level keys its own JSON
declares. A partial template or
import fragment cannot boot on its own (the validator names its missing
sections). The work a load does is counted by `WorldBootWork`, the `world.boot`
`IWorkCounterSource` a host registers: documents read and loaded, merges and
merges answered from a held image, strict parses, validations, rule
compilations, neighbour resolutions, curve derivations, shape-program builds
and asset loads, beside the `.puck` compiles and compile-cache answers
`Puck.World.Transpiler` counts, and the compiled-world hits and chunk
derivations a boot's [compiled world](../../docs/overview.md)
(`CompiledWorld`, `CompiledWorldCache`, `CompiledWorldChunks`) counts. The
compile-cache, compiled-world and physical asset-read/preparation counts depend
on held products, so they are pacing-class; the remaining kinds follow their
`WorldBootWork` declarations. The loaders are static, so they count into the
ledger a flow attributes (`WorldBootWork.Attribute`) or else the process
ledger; a law attributes its own. `IWorldDocumentSource` generalizes import
composition onto any byte-level document source, so storage sync
(`Puck.World.Server`'s `WorldStorageDocumentSource`, over a flat
`puck/worlds/basis/` cloud namespace) composes a synced delta exactly like a
directory load does. The wire still never carries an import-bearing document: a
live document's `Imports` are always `null` (stripped at load), so nothing
reaches the wire un-flattened regardless.

**Name registry and aliased imports.** A model property declares its module namespace, spelling and export facet with
`DocumentNameAttribute`. `DocumentTextAttribute` identifies literal text and names that
belong to another vocabulary. Bindable values carry their state binding through their
type. The schema generator embeds these classifications in `WorldModelShape`, including
the converter-backed expression instruction arms. After changing the model, run `puck generate schema --bootstrap`,
which regenerates the schemas, the model table and [the name positions](../../docs/world-name-registry.md)
from the source model in one run, then rebuild. A text member with no classification refuses that run,
naming the member and the annotation, and a build of this project whose model table lacks a public
property fails with `PUCKSCHEMA001`. `puck generate schema --check` reports unclassified text and checks the
generated reference against the compiled model.
`WorldModuleNamespace.cs` reads the same registry at compose time: an import
entry carrying `as` qualifies every name its fragment declares by the alias,
`<alias>$<name>` (`GeneratedName.Qualify`, the generated spelling no author
name can carry, so a host's own name never collides with one), and rewrites
every other registered site to match—bare name positions, the name positions of
a reserved `$` channel's colon segments, `$cell:`/`cell:`/`$expr:` key
spellings, infix and postfix expressions, and `state.<row>` bindings—while a
name the fragment does not declare stays as written, so a fragment still
addresses its host's rows. A placement and a prototype each live in their own
namespace, so a module's placement `gate` never renames a host row `gate` the
module reads. The engine's own words are never renamed, whatever a module
declares: a function an expression calls (`max(…)`), and each channel argument
its grammar reads as an operation, facet or body-reference kind
(`$reduce:max:<row>`, `$distance:body:0:body:1`, `$fact:<bodyRef>:Airborne`).
Every reserved channel is a row of the rewrite's channel table, which carries
its grammar; `WorldModuleNamespace.DescribesChannel` names them, and a spelling
the table does not hold is left as written. An alias is a bare identifier (letter or underscore, then letters, digits, and
underscores), refused by name otherwise. The same fragment composes twice under
two aliases (`experimental/tests/Puck.World.Fixtures/twin-tictactoe-host.puck`),
and an entry with no `as` composes its names unchanged.

**Exports: a module's names are private by default.** Every import is a module
except a `defaults` import of a world by a document that is that world (the
imported document writes a `documentId`, and the importer writes the same one or
none), which lends the importer and the imports beside it every name it
declares. A module
document may carry an `exports` record (`WorldExports.cs`) with three lists—`reads`,
`actions`, `bindings`—each naming declarations of the module as the module
spells them. Everything the module declares and does not list is internal to
it: at compose time (`WorldModuleExports.cs`, in the same pass that prefixes an
alias) every other layer of the composition—the importing file's own body,
its `defaults` imports, each sibling import—is walked over the same registry, and the
first registered site spelling a module's private name refuses by name, quoting
the site's JSON path, the module, and the export list that would admit it. The
list a site binds through is the registry field's facet
(`WorldNameField.Facet`, the `Facet` column of the generated table): a state
effect's destination, a transform's target row or zone, a generate row, a field
write, and a placement board's `occupancy` are `actions`; a HUD element or
template, an overlay predicate, a camera program scalar, and a binding wheel or
bar row are `bindings`; every other read position—a gate, a comparand, an
expression operand, a `$cell:` key, a domain, a zone table, a board facet's
`topology`/`turn`/`verdict`/`move`/`plan`—is `reads`. A module's own
references to its own names are never checked, nor is a name the checked layer
itself declares. Under an aliased import the export lists are prefixed with the
declarations, so a host binds an exported action by its alias-qualified name
(`a$tttMoveCell`). An export naming nothing the module declares, or listed
twice, refuses; a document loaded as a world with `exports` still on it refuses
at validation, since nothing imported it. The record is stripped from the
composed tree, so a live document never carries it; `world.imports` prints each
layer's `exports[...]` as authored.

**The validator is the one thick gate.** `WorldDefinitionValidator.cs` runs
over the entire composed candidate document—at boot, on every live mutation,
and on a whole-document swap—so builders and mutation appliers never repeat
semantic checks. The add-a-field procedure (model, validator, serializer
registration, verify by running) is in
[`docs/contributing.md`](../../docs/contributing.md).

**Serialization** (`WorldDefinitionSerialization.cs`): `WorldJsonContext` is a
System.Text.Json source-generated context—camelCase member names, enums by
name through strict converters (an unknown or numeric enum token is a parse
error, not a silent default), literal vectors/quaternions as
`[x, y]`/`[x, y, z]`/`[x, y, z, w]` arrays,
and `$type`-discriminated polymorphic hierarchies for screen sources, cameras,
scene rows, speakers, and anchors. Parsing is strict everywhere below the
document root: `UnmappedMemberHandling = Disallow` makes an unmapped member on
any nested row a hard load failure naming the member and the row type. Only the
root carries a `[JsonExtensionData]` `Extensions` bag, governed by
`Puck.World.DocumentExtensionsPolicy`: a reserved-prefix key
(`$` or `_`) round-trips untouched, and any other unknown root key is a hard
load failure.

**The model shape** (`WorldModelShape.cs`): every type reachable from
`WorldDefinition`, with its serializer members, its `$type` arms (the ones
`WorldJsonVocabulary` adds included) and its element type, as a generated
table (`WorldModelShape.generated.cs`). The walks that read the model without
serializing it (`WorldCallArguments` for the language's call-argument forms,
`WorldModuleNamespace.Visit` for the aliased-import rewrite and the channel
spelling, and `WorldNameRegistry.Walk` for name registration) read this table.
Its generated member getters also read document values without reflective
property access. `puck
schema` writes it from the resolver's own description of the model and `puck
schema --check` fails when the two disagree.

If a model rename makes the checked-in getters uncompilable, an existing CLI
copy can run `schema --bootstrap`. Its private build omits the generated table,
accepts only the schema verb and refuses any table read; the existing reflective
generator then writes the current shape. Rebuild normally afterwards. The
[CLI reference](../../docs/reference/cli.md#puck-generate-schemaworlddef-json-schema)
owns the bootstrap options and failure logs.

**Identity conventions.** Every row is addressed by a stable string id, with
two exceptions: screens are position-addressed by index, and grant rows are
keyed by their `(grantee, capability, subject)` triple, because a grant IS
that triple. `GrantSubject`, `Grantee` and `Principal` serialize as the same compact
tokens the console grammar uses (`body:1`, `addon:default`) through their own
JSON converters.

**Canonical write-back.** The `world.save` verb writes the authored document,
not the effective one, in canonical form—stable member order, invariant-culture
numbers, LF line endings, one trailing newline. Every section is serialized
from its `*Raw` member, so a section the document omits stays omitted: its
effective accessor's resolution (`WorldAudioDefaults.Absent`, say, whose zero
speaker radius the validator refuses in an authored section) never reaches the
file. A top-level member the document does not author is left out rather than
written as `null`. The session state a save folds in (`WorldSessionCapture`
for what the server owns, `WorldSessionLevers.Fold` for the presentation
levers) lands in a section the document authors, and a section the session
left alone is written as authored. Moved render ceilings, per-view quality
(`views.quality`) and editor values create their valid section when the document
omits it; session pins never fold. `WorldSaveAuthoredDocumentLawTests` saves
every shipped world, every world document under `experimental/tests/Puck.World.Fixtures`,
and every canary world that way and proves each one boots
again to the definition it was loaded as. One value moves on an otherwise
untouched world: an advancing `state` row/cell (`Advance`) settles to its live
computed value with its projected epoch reset to 0 (see "The `state` document"
below), because some ticks always elapse before a save can be requested.

### Groups (`WorldGroups.cs`)

A `groups` section declares `WorldGroupKind` policy bundles—never a size
label: a kind's role→capability map (`WorldGroupRole`, naming the
`WorldCapability` set a member acting under that role may be granted through
the group's `group:<id>` principal), its `WorldGroupLifetime`
(`Ephemeral` auto-dissolves a runtime group the moment a leave/kick empties
it, checked only once it held at least one member; `Persistent` survives at
zero members until explicitly removed—an authored row is always re-seeded
from the document regardless of this field, so it can never dissolve out from
under its own declaration), its `WorldGroupEvictionPolicy` (`Remove` drops
only the kicked member's row; `Disband` removes the whole group), and its
per-kind member `Capacity`. Each `WorldGroup` row tracks a monotonic
`Revision` and a `NextJoinOrdinal` that only ever advances—a departed
member's ordinal is never reissued. The substrate-wide ceilings are
`WorldGroupCapacity.MaxGroups` (128 groups per world) and
`MaxMembersPerGroup` (64 members per group, the population ceiling every
kind's own `Capacity` is bounded within), enforced in
`WorldDefinitionValidator.Admission.cs`.

## Owned identity worlds

A person or character is an ordinary `puck.world.definition.v1` document carrying an
`identity` row and durable `state` rows. Multiple identities are multiple owned
worlds; there is no player-document family or aggregate catalog. The runtime
stores them independently beneath the selected state root's `owned-worlds`
directory.

**Facts.** An identity carries one keyed `int` row of facts on its own
document—`identity.facts` (`WorldIdentityFacts`: `{state, capacity}`,
`identity-facts` holding 64 when the section authors none) names the row and
bounds it; the row is minted on the first write and validated as a keyed `int`
row whose `capacity` is that one number. A fact is a key and an integer, and
what a key means is the reading world's own rule to author. A world receives
facts through one reserved body-scope row it declares in `state.world` when it
wants them at all: a keyed `int` row named `identity` (`WorldIdentityFactLane`)
whose cells are keyed `<bodyIndex>-<fact>`; a world declaring none refuses
every fact effect and channel by name at compile. The lane carries no
`advance`, `dynamics` or `cycle` trait on the row or any cell: the validator
and the rule compiler (`IdentityLaneTraited`) refuse one by name through
`WorldIdentityFactLane.TryAdmitTraits`, so the value a rule reads is the stored
value the server compares and persists. The `setIdentityFact` effect
(`{key: <body>, fact, value | expression}`, the body spelled as every other
body-addressed effect spells it) writes the body's lane cell and the identity's
own row together; the `$identity:<bodyRef>:<fact>` channel reads the lane, 0
for a fact never written or a body driving under no identity; the HUD binds a
lane cell as `state.identity.<bodyIndex>-<fact>` like any other keyed cell. The
server mirrors the identity into the lane when a seat binds one and zeroes the
lane when the seat unbinds (`Puck.World.Server`'s `WorldRuleHost.IdentityFacts.cs`);
`identity.facts` echoes the identity's row and `identity.fact.set` writes one
from the console.

**Bindings compose in layers.** A seat's effective binding document is the
world's `bindingOverlays` rows in order (a `basis` chain supplies earlier rows
and an import refines or appends them—the standard's
`worlds/standard/controls.puck` carries the on-foot movement document, and the
`experimental/debug-world/controls.puck` the old debug world imported (prior art) added the binding bar and the play wheel;
the engine itself ships none, and a world authoring none binds nothing), then the seat's owned identity
world's `bindingOverlays`, then live session rebinds—merged by
`WorldBindingComposer.cs` with explicit keys (chord rows on the group plus
the ordered chord; a later layer's row for the same key overrides, wholesale
when the meaning differs and entry-by-source when both name the same page;
modifiers on id, a later layer's modifier under a new id that shares a source
with an earlier one absorbing it and rewriting every chord that held it;
`contexts` rows—`{family, state, group}`, deriving a seat's active group
from published engine state—on the `(family, state)` pair, a later layer
overriding in place and new keys appending). The engine names no group: it
publishes facts (`roster`, `engagement`, `layout`) and the document's `contexts` rows say which
group each selects; a seat with no matching row resolves in the first row's
group, and `player.bind` lands on the seat's active group's resting page. A
`bindingOverlays` entry's own `when` (`WorldPlacementResponseCondition.StateCondition`
—the placement response facet's state-cell shape, reused rather than a second
reading of "compare a state cell") composes it only while the condition holds;
absent, the layer always composes (today's behavior). The reveal's carrier: a
retail basis delta adds an overlay gated on an identity fact, so the seat's
controls swap the tick the fact is set, re-evaluated whenever the routed
definition changes, never per frame.
The merged document compiles once per change through the binding stack in
`Puck.Commands` (`BindingProfile.Compile`—deliberately public and shared,
never copied here), and there is exactly one consumer of the compiled result,
so no second authoring grammar or dispatch path exists. The live `help` text
of `player.bind` and `player.bindings` documents the console surface.

## The HUD document

`WorldHud.cs` holds the `hud` section: panels of elements, each element bound
to a value through `HudBindingVocabulary`—a closed vocabulary (`world.tick`,
`world.fps`, `seat.<n>.position.*`, `population.active`, `history.cursor`,
`history.window`, `state.<row>`, `state.<row>.<key>`, `reading.<name>`,
`recent.<name>`), refused by name outside
it—and each panel carrying its
draw band (`WorldHudLayer`: under, over, or replace) as a document property.
`state.<row>` binds the row's own SLOT cell (unchanged); `state.<row>.<key>`
binds one named cell in ANY row shape, with a gauge's fraction still read from
the ROW's own declared `min`/`max` (cells carry no envelope of their own)—
the split on the FIRST dot after `state.` is unambiguous because a row/cell
name can never itself hold a dot (`CellName`, below).
`state.bodyState.<slot>.<body>` binds one body's action-state slot by its
population index (a fighter's `fightHealth` on a shared screen), through the
slot's body-state row (`WorldBodyStateReads.BindingRow`) keyed by the body,
the row a look's render lane reads from the snapshots. `HudValidation.cs`
gates capacities, ids, and—for a `state.*` binding—that the named row (and,
for the cell form, the named cell) actually exists in the document's own
`state` section, or, for the body-state form, that the slot is declared in
`state.body` or `state.identity`. An owned identity world may carry the same HUD and binding
primitives as any other world.

`reading.<name>` resolves a registered `PresentationReadings` source and
`recent.<name>` exposes its recent values. Unknown runtime names are absent;
registered sources without a measurement are unmeasured, distinct from a
present zero. A `Plot` element requires a recent binding and authors its
`plotSamples`, `plotMin`/`plotMax`, and optional `plotReference` or
`plotReferenceBinding` (a reading binding). `HudRowValidation.ValidateElements`
bounds the sum of requested samples per panel by
`WorldHudCapacity.MaxPlotSamplesPerPanel`; `WorldOverlayCapacity.FromSchema`
passes that reservation to the renderer independently of ordinary element
costs. The plot draws recent samples oldest to newest, right-aligned in a
partially filled window, and clips values to its authored range.

A `Text` element may carry a `Template` instead of a `Binding`—literal text
interleaved with `{token}` placeholders, each token the SAME closed
`HudBindingVocabulary` a `Binding` speaks (`HudTemplate.TryParse` in
`WorldHud.cs`; `{{`/`}}` escape a literal brace). `Binding` and `Template` are
refused together on one element (`hud.TemplateBindingConflict`); every
placeholder is validated the same way a plain `Binding` is (closed vocabulary,
plus—for `state.*`—the document's own row/cell existence), refusing by
name (`hud.UnknownTemplatePlaceholder`) at the first bad one, and a malformed
brace/escape sequence refuses as `hud.MalformedTemplate`. `HudTemplate.TryParse`
is the ONLY thing that reads this grammar: `Puck.Overlays` (the render-time
writer) cannot reference this project, so `Puck.World`'s `WorldHudFeed` parses
on the structure rebuild and hands the writer PRE-PARSED runs rather than a
string—the same direction `WorldHudCapacity`'s ceilings travel: the
composition root hands `Puck.Overlays` an `OverlayCapacity` built from them
(`Puck.World.Client.WorldOverlayCapacity.FromSchema()`), never a restated
number.

## Medium fields—a fluid free surface, as lattice content

A `state.world` row's `field` trait may carry a `medium` facet
(`WorldLatticeMedium`, `WorldFields.cs`): the row's value times its
`heightScale`, over the lattice origin, is a fluid free surface every active
body samples at its coupled cell each tick (the same coupling
`Puck.Physics.Fields.FieldLattice.TryBodyCellOf` resolves for `emit`/`expose`). No document
authors a global waterline any more—a medium is lattice content like any
other field, so it can vary by region, rise and fall under a reaction, or be
absent entirely (a body outside every medium field's footprint floats
against nothing). `medium` refuses without a `heightScale` greater than
zero—a surface-less medium is meaningless. A kit's `bond: "Medium"` hold row
is the live consumer—its law reads the surface
`WorldPopulation.SampleFieldInputs` samples onto each body that advances, every tick—
and a hover kit's float-over height remains a later, not-yet-built consumer.
`world.status` echoes the declared medium field names (`none` when there is
no medium row).

## The `gravity` section—acceleration, not geometry

`WorldGravity.cs` holds the optional `gravity` section. `uniform` is a constant
acceleration vector in world units per second squared. Static point sources may
be authored either as explicit `attractors` (`placementId` plus mass), or as
designer-facing `points` (`placementId`, positive `surfaceGravity`, positive
`referenceRadius`). A point row promises the named acceleration at the named
radius after the section's Plummer `softeningLength` is applied; the thick
validator lowers that promise through the fixed Q48.16 kernel and refuses an
underflow or overflow before the server boots. The compiled source order is
explicit attractors followed by points, each in authored order.

The `gravitationalConstant` may remain zero for a uniform-only field, but must
be positive when `points` is nonempty. A positive constant also activates the
global body-to-body solve when no static source is authored: bodies remain both
sources and targets, and a lone body participates with the solver's zero answer
rather than silently falling back to the held row's own gravity. A placement may appear in only one source
row across both spellings. Point authoring never reads a placement's solid or
SDF: its transform locates the source, while geometry and acceleration remain
separate decisions. `world.gravity` reads authored values, derived point masses,
and the last solver work counters back; `world.budget` includes the static
source count and last evaluation counts.

Optional `areas` add bounded local influences without introducing another
physics system. Each row rides a placement and declares `priority`, explicit
`Combine` or `Replace`, an analytic `$type` bound (`sphere` with `radius`, or a
yaw-local `box` with `halfExtents`), and an acceleration `$type`:

| `$type` | Pulls toward | Members |
|---|---|---|
| `directional` | nowhere: a placement-local vector | `value` |
| `radial` | the placement origin, at a constant magnitude | `magnitude` |
| `axial` | the line through the origin along `axis` | `magnitude`, `axis` (default the placement's Y) |
| `planar` | the plane through the origin across `normal`, from either side | `magnitude`, `normal` (default the placement's Y) |
| `point` | the origin, as a uniform ball pulls: `surfaceGravity` at `referenceRadius`, the inverse square of the distance beyond it and in proportion to it inside | `surfaceGravity`, `referenceRadius` |
| `surface` | the nearest solid surface: against the contact field's gradient at the body | `magnitude` |

Every magnitude but a directional vector is signed: a negative one pushes away,
which holds a body to the inside of a tube or a shell. A `surface` area asks the
world's contact provider for the gradient, so the world selects
`GradientDerivedUp` in `collision.requirements`; the validator refuses the area
otherwise. Bounds include their boundary and scale with the placement;
directional vectors and the axial and planar directions rotate with its yaw.
When the placement carries `attach`, the area follows the same authoritative
fixed-point body pose as its region, collider, and emission. An inactive
carrier contributes no area.

An area's weight shapes how it joins the fold. `blend` is the depth inside the
bound over which the weight rises smoothly from nothing at the bound to one; at
a weight between the two a `Replace` area mixes its answer with the accumulated
one in that proportion and a `Combine` area adds that share. Three optional
bindings read `Fixed` slot rows once a solve: `weight` multiplies the weight
(clamped to zero through one; zero takes the area out of the fold), `scale`
multiplies the acceleration (minus one turns it about), and `vector` (`x`, `y`,
`z`, three rows) supplies a directional area's vector. Each is a row of its
own, so each may be a followed row.

`orbits` are closed-form conics, each about a placement
(`WorldGravityOrbit`, `FixedConicOrbit`): a semi-major axis, an eccentricity
below `FixedConicOrbit.MaxEccentricity`, the three plane angles, a period of
whole engine ticks and a phase. The phase at an engine tick is one integer
division, so a position is computed for any tick directly. A row naming
`bodyIndex` moves that body along the orbit each tick as continuous motion
while its `riding` row reads nonzero (absent rides always); a body found away
from its orbit closes on it at `joinSpeed`. Orbits are placed in authored
order, so an orbit about a placement attached to a rider is authored after the
rider's own.

`tides` are far masses (`WorldGravityTide`): each names a placement or an orbit
for its centre, states its mass as `surfaceGravity` at `referenceRadius`, and
may name a `scale` row. The runtime forms one tidal tensor a solve at
`tideOrigin` (a placement; absent is the world's origin) and adds its product
with each body's offset from that origin; a source's whole pull is never
added. Tides add to an authored field, so the validator refuses them in a
section that authors no uniform, area or source.

A placement may name a `parent` placement: its `position` and `yawDegrees`
are then a local offset and heading in the parent's resolved frame—the
parent's yaw rotates the offset before the parent's position is added, and
yaw adds—resolved once at compile (`WorldPlacementFrameCompilation`,
`WorldDefinition.PlacementFrames`) and read by every consumer of a
placement's world transform (colliders, stamps, spawn poses, region and
emission facets, the client stamper, adjacency). A parent must be a declared
placement other than the row itself, must not close a cycle, and carries no
`distribution`, `mirror`, or `scale` other than 1. A Grid topology in
`state.lattices` that a placement's `board` facet names takes its world
origin from that placement's resolved frame plus its own, now local,
`origin` (translation only; the grid's axes stay world-aligned), so a board
and everything parented to its placement move together.

For each body, the runtime starts with uniform plus the existing global solve,
then folds matching areas in ascending `(priority, authored row index)` order.
`Combine` adds; `Replace` assigns, so a higher-priority or later equal-priority
Replace wins. A zero directional Replace deliberately authors a zero-G pocket,
and exact cancellation or the center of a radial area remains an authored zero
answer rather than falling back to the held row's own gravity. In an areas-only world, a body
outside every area does not participate and retains that same fallback. The cap is
64 areas; `world.gravity` echoes the compiled order and last area checks/matches,
and `world.budget` reports declared areas per target plus those live counters.
Every global/uniform/area addition saturates componentwise at the Q48.16 extrema
rather than wrapping direction; a later Replace still resets the accumulated value.
The tide is added last, to every body.

An area's bound stays analytic: a sphere or a box. Per-body masks are not
authored.

## The `metadata` section—free-form author-facing facts

`WorldMetadata.cs` holds the optional `metadata` section (`WorldMetadataSection`):
`title`, `description`, `authors` (each an optional UUID `oid`, checked with
`WorldObjectId.IsValid`), `tags`, and a `custom` bag typed
`IDictionary<string, JsonElement>`—an author scratch space nothing here reads
or dispatches on. This is deliberately NOT `Extensions` (below): `Extensions`
is a typo catcher—any unrecognized top-level key is a hard load failure—
while `metadata` is the ordinary, named, validated home for content an author
actually wants. `custom` follows `WorldDocumentBasis`'s generic nested-object
merge rule, with the same two carve-outs every nested object under a `basis`
delta observes: a key literally named `$drop`/`$replace` refuses at
validation, and an authored JSON `null` deletes the inherited key rather than
storing a literal null. `title`/`description` cross to a Presentation-tier
peer as `WorldProjectedMetadata`; `authors`/`tags`/`custom` never do (see "The
egress documents" below). The section carries no mutation dispatch axis and no
grant subject—boot-authored data, read back with `world.metadata`.

## The `state` document—genre-neutral game state, one CELL substrate

`WorldState.cs` holds the `state` section (`WorldStateSection`, the document's
`IStateSection`): named rows (`WorldStateRow`—a `Puck.State.StateRow` plus the
`gatesDrive` and `field` traits only a world reads) over one typed-value CELL
substrate (`StateCell`, `CellKind`—
`int`/`fixed`/`bool`/`text`, never float, the determinism contract), capped
at `StateCapacity.MaxRows` rows and `MaxTextValueLength` characters per
text cell. A SLOT (the common one-value case) is a row with exactly one
cell keyed by the reserved `StateRowShape.SlotKey`; a KEYED row carries
author-chosen keys—**a slot is a table with one key**, one mechanism under
ONE authored spelling (`WorldStateRowJsonConverter` in
`WorldDefinitionSerialization.cs`):

```json
{"name":.., "kind":"Int"|"Fixed"|"Bool"|"Text",
 "value":..              // sugar for one cell keyed "$value"
 "cells":[{"key":..,"value":..}],   // ... OR the keyed form; never both
 "min":.., "max":.., "capacity":.., "overflow":"Refuse"|"Saturate"}
```

`StateCatalog.Compile` turns this authored inventory into immutable typed
descriptors for runtime processors. Each descriptor records its ownership lane
(`Document`, `Participant`, or `Identity`—the document's `world`, `body`, and
`identity` lanes), storage shape (`slot`, `keyed`, or `lattice`),
value kind, one stable catalog ordinal, and its document-order ordinal within
the lane. A processor resolves `(lane, name)` once to a `StateHandle`, then
indexes that same catalog by the catalog-bound handle instead of repeating
string lookup during execution. `WorldDefinition.StateCatalog` is the
non-serialized compiled view. Definitions sharing one `StateRaw` share that
view; value-only updates through `WithWorldState` retain it when the declaration
shape is unchanged, so processor handles remain live across ordinary state
writes. A name, lane, storage-shape, value-kind, or order change produces a new
catalog, and that catalog refuses handles minted by the previous instance. The
catalog changes no state value, document spelling, or storage implementation.

`kind` is required; `value` and `cells` are two optional fields, not two
`$type` discriminators—a row carrying both, or a `value` beside a
`capacity`, is refused by name, and the canonical writer emits `value` back
for a slot-shaped row so a load→save round-trip is byte-identical. There is
no `$type` and no `rows` member; either refuses as an unmapped
member like any other unknown field, and the addon mutation decoder speaks
this identical grammar rather than forking one of its own. `name` and every
cell `key` are `CellName` (`Puck.State`'s `SafeName.cs`)—a validated type that
CANNOT hold an empty, unsafe, dotted or backquoted value, refusing at JSON
parse (naming the offending character) rather than at whole-document
validation; the dot-free rule is what makes the `state.<row>.<key>` HUD
binding grammar unambiguous, since neither half of that token can itself
contain the separator, and the backquote-free rule lets an expression write
every row and key in its escape-free backquotes. Declaring `min` zero
is what a "timer" meant before the table primitive's separate
`counter`/`timer` vocabulary reconciled into this same four-token `CellKind`
(a counter IS `fixed`; a timer IS `int` + `min: 0`). A row-wide `Min`/
`Max` are each INDEPENDENTLY optional—a one-sided range (a floor with no
ceiling, or the reverse) is legal, and when both are declared `Min` must be
less than `Max`. `overflow` (`Refuse`, the default, or `Saturate`) says what a
write leaving that range—or a genuine 64-bit arithmetic overflow, even on a
row declaring no range at all—does: refuse it by name, or clamp it to the
crossed bound (or to the storage limit on a side with no declared bound).
`StateRowShape.TryAdmitWrite` is the one method every write path decides through.
Both `min`/`max` and `overflow` are legitimate only on `Int`/`Fixed` rows. A
HUD gauge bound to `state.<row>` (the slot form)
or `state.<row>.<key>` (the cell form) reads that declared range off the ROW
either way—a plain `state.<row>` binding on a KEYED row (no single cell to
show) draws empty, the same "unbound gauge" precedent (see the HUD section
above and `HudBindingVocabulary`). Fixed-kind values are
DECIMAL text everywhere a human reads or writes them (document JSON,
console verb arguments, addon mutation payloads, validator refusal text,
read-backs)—never raw Q48.16 bits; only the per-cell mutation payload and
the addon ABI channel convention stay raw. A row's whole shape mutates
through `WorldMutation.UpsertStateRow`/`RemoveStateRow`; one cell mutates
through `WorldMutation.UpsertStateCell`/`RemoveStateCell` (works on ANY row,
slot or keyed—pass `SlotKey` to reach a one-value row's own cell). Every
mutation pair here is checked TWICE: the standard `Mutate`/`section:state`
hold, plus a second, row-scoped `Edit`/`state:<name>` hold
(`GrantSubjectKind.State`; one row has one subject)—narrower authority
than any other section, deliberately, since a `state` row is genre-authored
game data an operator may want to hand out per-row (score to one addon,
inventory to another) rather than all-or-nothing per section. That `Edit`
row may additionally carry a `MutationKindMask` (`WorldGrant.KindMask`),
narrowing further to WHICH of the state section's mutation kinds it admits
(`UpsertStateRow`, `RemoveStateRow`, `UpsertStateCell`, `RemoveStateCell`,
`Generate`, `TransformState`, `Batch`)—the difference
between bumping a row and redefining it, and (with `verbs:Generate`) between
REDRAWING a draw site and re-authoring it.

**One READ seam over the whole section.** `WorldDefinitionRows.FindStateRow` is
the one row-find (ordinal, allocation-free, beside `FindCreation`/`FindPlacement`
/`FindKit`/`FindSpawnPoint`), and `WorldStateReader.TryRead(definition, rowName,
key, tick, engineTick, out row, out rawValue, out text)` is the one (row, key) →
raw-value read. Every live read routes through it: a rule's gate comparand and
live copy operand, a rule effect's read-modify-write, the `world.state` console
read-backs at every grain, the HUD `state.<row>`/`state.<row>.<key>` binding, and
the `UpsertStateCell` Add compose arm—so no two of them can drift in which cell a
pair names, or in what that cell currently holds. A null `key` means the row's
slot cell; an unknown row returns `false`, while a known row with no such cell
returns `true` with a null `rawValue`, because a rule effect treats an absent
cell as zero but an absent ROW as nothing to write. `tick` and `engineTick`
carry two independent instants the read answers AS OF (the server's completed
tick/engine tick authoritatively, the last delivered snapshot's own tick/engine
tick on the client): `tick` is what a `dynamics`/`cycle` row's value is computed
at, and `engineTick` is what an ADVANCE row's value is computed at (below)—the
two never share a coordinate, since simulation rate and engine rate move
independently. The reader hands back a RAW value rather than a
`StateCell` for exactly that reason: a computed value has no stored cell to
hand back, and minting one per read would allocate on the per-frame HUD path.
The whole-document validator
deliberately stays off this seam: it builds a name-keyed map once per walk, and
a linear scan per lookup would make validation quadratic. So do the durable
identity-document reads (`WorldIdentity`, `Server/WorldOwnedWorlds`)—an
identity document has no server and no tick/engine tick, so it has nothing
honest to pass and an advance row it carries reads FROZEN at its stored base;
folding them on is a design decision about what identity state means over
time, not a consolidation.

## `state.lattices`—fields folded into state

A lattice is not a separate section: `state.lattices` (`LatticeTopology`, whose
physical case is the document's `WorldFieldTopology`—name, origin, `cellSize`, `width`×`depth`×`layers`, `stepEveryTicks`,
`reactions`) plus a `domain: {"$type": "cellsOf", "topology": …}` and a
`field` trait on ordinary `fixed`-kind `state.world` rows
(`WorldStateFieldTrait`—`initial`/`min`/`max`, optional
`heightScale`/`color`, `paint`; the topology itself lives on `domain`, shared
with a discrete board's own `cellsOf` case) is the whole spelling.
`WorldFieldsSection.Compile(state)` assembles one runtime composite per physical topology
(`WorldDefinition.FieldRegions`, cached, never an authored member); `ToStateSection`
is its inverse, for the projection reconstruction that must hand a client-side
definition the same lattice through the identical state section the compile
reads. Presentation composition first filters rows through the live recipient
reader policies. An admitted row retains its authored initial value and paint;
reactions cross only when every referenced field and state row is readable by
that recipient, and a travel input crosses only when its source is readable.
The owner rules that seed data is often a public game feature: the author's
visibility policy decides disclosure, without blanket seed stripping.
Current physical values arrive through checked
snapshot deltas, addressed by region and field names even when disclosure changes
their local ordinals. A cell write against a lattice row (`world.state.cell.set`) refuses
through whole-document revalidation—a lattice row's cells are simulation
state, never authored cells.

Each physical topology is an independent region: its name is its stable identity;
its origin, cell size, extents and cadence govern only rows whose `domain.topology`
names it. Reactions resolve field names inside that region. No `spillRow` means
sealed edges; sources, drains and any exchange are explicit world content.
Snapshots, primers and checkpoints carry region and field names; hashes include
those identities and the physical topology inputs.

A region can author `travelResistance` as a nonnegative literal or `{ "row": "name" }`
referencing a scalar Fixed row. Before body integration, the first region in
document order containing the body's fixed position supplies `r`; travel speed
is multiplied by `1 / (1 + max(0, r))`. Bounds are half open on all three axes;
outside every region the factor is one. The input is derived again each tick.
Use an authored state row to drive it and presentation bindings together.

The full physical-cell primer is limited by `WorldFieldCapacity.MaxSnapshotBytes`
(24 MiB, reserving 8 MiB of a federation frame for the rest of the snapshot).
Height fields share the current sampled-surface buffer's 64 MiB resident budget;
validation refuses excess bytes rather than dropping a surface. There is no
one-region limit. Per-region representation and reaction bounds still apply.

Start, stop, intensity and reset compose ordinary scalar state, reactions,
`paintField` rules and document-authored `commands`. Stop can set source intensity
to zero while retained fields continue reacting; reset is a separate explicit
rule. [The two-region scenario](../../scenarios/physical-regions.puck) demonstrates
the controls and runs with `puck test scenarios/physical-regions.puck --reproduce --jobs 1`.
Field rows bind whole arrays through `state.<row>` with their own region's cell
count; scalar controls use the ordinary `state.<row>` binding grammar. Rules read
physical cells through the host-owned operand seam, including literal indices in
`0..cellCount-1`; they never read the arena's empty host-owned columns.

**Paint** (`WorldLatticeFill`, `$type`-discriminated) seeds a row before its
first step: `rect` (a world-space box takes one value), `noise` (fixed-point
hash-lattice fBm over the cell index, thresholded into smooth patches),
`scatter` (one jittered disc per `spacing`-cell block, integer-hash offset),
and `draw` (every cell drawn from a numeric authored-randomness source—the
per-cell lattice draw). Every hash decision is integer-hash + `FixedQ4816`
arithmetic, so a fill is bit-identical on every machine and backend; every
hash fill's own `Seed` folds with `generation.worldSeed`, so the world's one
reroll lever moves the terrain.

A `draw` fill (`{ "$type": "draw", "source": … | "generator": … }`, at most one
per row, numeric sources only) is one whole-field pass of the row's own draw
stream, seeded through the same ladder as a state-row site under the row's
`state.<row>` descriptor: cell `k`, in cell-index order, takes the sample a site
at the preceding result's reported raw cursor would draw, with a weighted source's mask threaded cell to
cell—so a `weightedNumeric` bag in `restartOnExhaustion` mode draws its
units across the field and restarts as it goes, and outcome `multiplicity`s make
a field carry exactly N cells of a value per pass. The row's `drawCursor`/
`drawnMasks` name the pass currently painted; `world.generate <row>` advances
them by the whole pass's actual raw-word consumption and repaints. The draw occupies its authored
position in `paint`: it overwrites earlier fills and later fills overwrite it.
Boot, whole-document rebuild/load/reset, and an undo that rewinds the draw
position repaint the pass the document names, so restored state lands on the
field it last drew without resetting unrelated reaction-evolved rows.
Reactions then evolve the drawn cells like any other paint. `world.state`
echoes `draw source=… fill=lattice cursor=<n> masks=…` on the row line.

**Reactions** (`WorldReaction`, `$type`-discriminated, applied in document
order every `stepEveryTicks`): `diffuse` (each cell moves a fraction toward its
face-neighbour mean), `decay` (`v -= v·rate`), `transform` (where every `when`
condition holds at a cell, apply every `then` write—ignition, melting,
evaporation, and freezing are rows of this shape), `emit` (every active body
tagged nonzero in a keyed row deposits into the field cell it stands in),
`expose` (writes 1/0 into a keyed row per body by a field test at the body's
cell—the bridge to body-level chemistry), and `flow` (moves a field downhill,
mass-conserving, over the combined surface height of itself plus its `over`
terrain fields; each cell donates an equal share of its previous-step value to
each of the lattice's active-axis directions, and an optional `spillRow`
catches what an edge cell would otherwise send past the lattice boundary—
without one, edges are walls). A reaction scalar
(`WorldLatticeScalar`) is a JSON number or `{"row": "name"}` naming a scalar
`fixed`-kind state row's slot, read fresh every step—a season or
weather-intensity row modulates chemistry live with no new reaction kind; an
unwritten referenced row reads `0`, so a row-gated reaction is inert until
something writes it. A row-driven `diffuse`/`decay`/`flow` rate clamps to
`[0, 1]`.

`WorldFieldProgram.Compile` is the typed reaction-program view over that same
spelling, not a second graph language. It resolves lattice rows and
scalar/tag/output state dependencies once into
`WorldFieldHandle`/`StateHandle` values, exposes its canonical
`StateCatalog`, quantizes literal scalars to `FixedQ4816` at the compiler
boundary, preserves reaction order as stable node order, and exposes immutable
canonical read/write sets plus the dependency DAG they imply and exact
cell-node/full-cell/body-pass cost classes. It is consumed alongside
`WorldDefinition.FieldRegions`, which remains the complete topology, paint,
initialization, and display composite. `WorldDefinition.FieldPrograms` is the
cached non-serialized door: unrelated definition edits and value-only state
updates preserve compatible program handles, while a field declaration or
reaction-program change creates a replacement. This is the shared reaction
boundary an editor, inspector, scheduler, and future runtime lowering consume;
nodes own no hidden state or random stream. The authoritative lattice executes
those nodes directly; it does not recompile reaction rows into a private
second form. A live reaction-only replacement installs a new compatible
program without reseeding cells, while topology, cadence, or field-envelope
changes refuse with restart guidance rather than attempting an implicit cell
migration. `world.fields` appends the installed node order, dependency edges,
and cell/body pass counts to its ordinary lattice statistics.

A row with `heightScale` IS geometry: its value raises a solid column above the
lattice origin (unioned with the authored solids for contact) that the
renderer shows as a height field (`SdfHeightField`: a baked reference displaced by the row's heights as it is
drawn), coloured by `color`. Capacity
(`WorldFieldCapacity`): `MaxCells` 262,144 (width × depth × layers, so a full
eight-row primer fits the federation wire's 32 MiB frame), `MaxFields` 8,
`MaxExtent` 1024 per axis, `MaxLayers` 128, `MaxSurfaceCells` (a
height-bearing row's XZ footprint, so its baked reference fits one sampled
lattice), `MaxSurfaceBytes` (every drawn surface's reference voxels and heights
together), `MaxReactions` 64 and `MaxTransformTerms` 64. The lattice's
`cellSize` must quantize to a positive Q48.16 value that keeps the lattice solid's
contact reach (`FieldLatticeSolid.ReachCells`, 2 cells) inside Q48.16, or the
document is refused. Read back with `world.fields`; the exact structural cost (cell count × compiled
full-cell passes, plus body capacity × body passes, at the authored cadence)
folds into `world.budget`.

## Authored randomness: SOURCE x SITE x MOMENT

Everything random in a document is one primitive with three parts, and they are
deliberately separable: a **source** is a shape, a **site** is a place that
draws, and a **moment** is when.

**The SOURCE family** (`StateGenerator`) is the document's whole randomness
vocabulary. `source` selects the shape: `markov` walks weighted alternatives per
context, each naming the context it moves INTO (that authored `next` is what
makes it a Markov process rather than independent draws—the context key IS the
process state) and is the only shape that writes TEXT and the only one that
EXHAUSTS per context; `uniformRange` draws one value over `[rangeMin, rangeMax]`;
`weightedNumeric` draws one value from an authored alias table and EXHAUSTS over
its outcome set under the same `mode` vocabulary (one `drawnMasks` mask—the
numeric shuffle bag); `streamDraw` yields one raw 32-bit draw; `symmetryOrbit`
draws one node index uniformly over an orbit of the symmetry lattice—the
thirty nodes of `ring` (0..7), or the orbit of `node` (0..239) under `word`
(the same one-to-eight-mirror word a `cycle` trait authors, or omitted for the
lattice's own cycle, so the node's ring)—and exhausts that orbit under `mode`
through the same one mask, so `withoutReplacement` on a ring is "every node of
the ring once per pass". An alternative or
outcome may declare `multiplicity`: under an exhausting mode it is that many
units per pass (an outcome that should come out twice per pass declares `2`),
under `withReplacement` it only scales the weight; a set's units total at most
256, one drawn-mask bit each. Each shape reads a disjoint field set, and a
foreign field is refused BY NAME rather than parsed and ignored—including
`bound` and `mode`, which are non-nullable and so are refused against their
declared defaults. A markov emission is one walk from `start` to a TERMINAL
context (one declaring no alternatives), refusing BY NAME at `bound` rather than
truncating; `mode` is `withReplacement`, `withoutReplacement` (drawn out →
refuse by name) or `restartOnExhaustion`; `uniformRange` and `streamDraw` refuse
a `mode`, having no entry set to exhaust. Caps live in `GeneratorCapacity`.
The alias table over a source's full entry set is built once per source instance
and held weakly beside it (`GeneratorEngine`'s compiled cache), so a site
drawn every tick pays the build once; a drawn-down pool mid-pass is rebuilt in
bounded stack storage per emission, with no heap table allocation and the same
exact alias mapping.

**A source holds no position.** It may be declared once in the optional
`generators` section (`GeneratorRow`: `name` + `generator`) and referenced
by any number of sites, or inlined at one site as sugar—the two spellings
compile to the identical record, so nothing is expressible one way and not the
other.

**The SITE facet** (`Draw`) declares that a value is drawn. It carries
exactly one of `source` (naming a declared row) or `generator` (an inline
source), plus `timing`. **One site type exists: `WorldStateRow.Draw`**—the
draw facet's single home. `bodies.capacityRow`/`host.backendRow` are plain
strings naming a state row, not sites of their own: they READ that row's
already-resolved slot, after row first-fills, rather than drawing anything
directly (see "Two boot-time reads, one site rule" below). The
CURSOR and the drawn MASKS live on the SITE (`WorldStateRow.DrawCursor`/
`DrawnMasks`), never on the source—which is exactly what lets two sites
reference one table and draw INDEPENDENT sequences. That independence is what
makes a reference safe: sharing a source shares its SHAPE and never its
position, so pointing a second site at an existing table cannot perturb the
first. Living in the DOCUMENT is the point: `WorldMutation.Generate` is a pure
function of (candidate, instance identity), so `world.undo` rewinds a draw
bit-identically with nothing to reconcile.

**The MOMENT** (`DrawTiming`) is `boot` (drawn once at first fill; a later
`generate` refuses by name), `tickPeriod`, or `event`. The latter two both stay
redrawable through the SAME `Generate` mutation (ordinal 49); the actual cadence
or gate is spelled with the ordinary `rules` vocabulary (a `$tick`-scheduled Edge
rule, an event-flag-gated one), so timing costs NO mutation ordinal.

**The seed ladder is four rungs** (`GeneratorEngine.ComputeSeedState`), each
LENGTH-DELIMITED before its bytes so no two rung sequences can fold to one
pre-image: the engine constant (so this system's streams cannot collide with any
other seeded system by accident), `generation.worldSeed` (the author's one
reroll-the-world lever), the running INSTANCE identity (so three instances of one
document draw differently, each reproducibly), and the SITE DESCRIPTOR (what
separates two sites). The descriptor is an IDENTITY, never a position: a
positional ordinal is read off the LIVE site set, which moves whenever a settled
facet clears, a `world.row.remove state` retires a draw row, or an `UpsertStateRow`
adds one—silently re-pointing a live site's stream while its cursor kept
counting. The `Pcg32XshRr` stream id derives from the descriptor alone, masked
small so derived ids stay far inside the `2^62` band that primitive warns about.

**The engine SEEKS; it never replays.** Every cursor counts raw generator words,
including rejected words. `uniformRange` uses Maths' shared unbiased rejection
sampler, with at most 64 attempts per result and atomic refusal if its work
budget is exhausted. Resuming seeks directly to `skip + cursor`. Successful
single and batch draws report their actual raw advances; persist that delta,
never the number of results. Weighted and orbit draws use two words and Markov
emissions use two per token.

**A source may declare `extended`** (`GeneratorExtended`): an authored
`Pcg32Extended` table replacing that generator's own self-seeding, so the site
is k-dimensionally equidistributed rather than merely 1-dimensionally so.
`k` is a power of two in `[2, 4096]`; exactly one of `table` (the whole
extension table verbatim) or `script` (up to `k` values in the source's own
OUTPUT space, compiled to a table at boot resolution) is authored. A script
compiles as: word `i` is `wanted_i XOR base_i`, where `base_i` is the base
generator's own `i`-th raw draw (independent of table content) and `wanted_i`
is the raw draw the source's own sampling maps onto the scripted value; words
past the script are the self-seeded table's own. Only `streamDraw` and
`uniformRange` admit a script—the two sources whose scripted values map to one accepted raw
word with no drawn-mask state, so a wanted output maps back to a single raw
draw; `markov`, `weightedNumeric` and `symmetryOrbit` draw through an alias
table whose selection depends on the site's own drawn masks, so no script maps
back. The table is a pure function of (seed ladder, authored table/script,
cursor)—nothing new persists, and save/reload/undo resume exactly as an
ordinary site's do. `GeneratorEngine`'s compiled cache holds the built extended
generator beside the cursor it corresponds to, so a per-tick site draws in
place with no rebuild and no allocation; a cursor mismatch (a reload, an undo,
a checkpoint restore) rebuilds once. `Draw.skip` (non-negative, default `0`) is
an authored seek belonging to the same class as the seed: a rebuild advances by
`skip + cursor` rather than `cursor`, and never writes the
persisted cursor.

**One site type, never cleared.** Every draw site is a `WorldStateRow.Draw`
facet—the draw facet's single home. `WorldDrawBootResolver` fills a slot
row only while it carries no cell yet (first fill: process boot, or a fresh
`world.instance.start`), keeps the facet and cursor, and resumes on reload
rather than re-rolling a value the player already saw; nothing settles into a
bare literal and nothing is cleared. A KEYED row may be a site too—a dice
tray: its numeric source fills one sample per authored cell in ordinal key-name order at
its first fill (cursor zero), and `world.generate <row> [key ...]` /
`WorldMutation.Generate(row, keys)` redraws every cell or only the named ones
with the rest held, advancing the cursor by the raw words consumed. A text source
refuses a keyed site. `bodies.capacityRow`/
`host.backendRow` are boot-time READS layered over this, resolved AFTER every
row's first fill so a boot-drawn row is readable the same boot it draws:
`capacityRow` names a scalar `int` row, `backendRow` a scalar `text` row
(parsed through `WorldBackendTokens.Parse`, refusing a token naming no
backend—never an unnamed ordinal, which would silently re-point itself the
day an enum member is inserted). Each reads the row's slot into the ordinary
literal field (`bodies.capacity`/`host.backend`) and narrates the read on
stderr (`[world.draw: settled bodies.capacity instance=… -> …]`), but the ROW
stays the persisted evidence—its cursor and value survive in `world.state`.
Backend settlement clears `host.backendRow`, so a saved document carries the settled
backend literal. `host.backendRow` is XOR-by-presence against
`host.backend` (`WorldHostDefaults` is a class, so a null `Backend` is
honestly distinguishable from an authored one, and declaring both refuses by
name); `bodies.capacityRow` beside a literal `capacity` is legitimate instead
—`WorldBodiesDefaults` is a struct, so the row is simply the source of
truth and overwrites the literal on every fresh load, nothing shadowed
silently.

Numeric draw domains are checked against the state row's admissible range,
including its `min`/`max`, before sampling. A boot row consumer is proved over
its source's whole outcome set, not over the value one boot rolled, so the
verdict is independent of the world seed and the instance identity.

- `host.backendRow` enumerates every emission the named row's Markov source can
  produce (`GeneratorEngine.TryEnumerateEmissions`) and refuses by name any that
  names no backend, including a walk emitting more than one token. A source whose
  reachable graph can re-enter a context emits an unbounded language and refuses
  by name rather than being admitted on a truncated reading of it.
- `bodies.capacityRow` enumerates every census the named row's numeric source can
  produce (`GeneratorEngine.TryEnumerateOutcomes`), settles each into a candidate,
  and puts it through the whole document validator. The predicate is that
  validator rather than a hand-listed band, so the seat floor, `networkPlayers`,
  and every authored body index bound against capacity are each proved for each
  outcome. A source spanning more than `WorldBodiesLimits.MaxDrawnCensusOutcomes`
  distinct values, or an unbounded one such as `streamDraw`, refuses by name.

The settle-time reads still refuse an unreadable row and an unparsable token:
those are the door for a value the row carries by another route — an authored
literal cell, a checkpoint, a live write — whose single outcome no source check
can see.

**`host.journalDepth`** sets the number of document edits available to undo.
Omission uses `WorldHostDefaults.DefaultJournalDepth`. Explicit zero keeps
unbounded history. `WorldServer.FoldJournal` folds older entries into
the document base, with the World's own entries ahead of the first edit it
leaves.

**A row's trait is the default behavior of every cell it carries, including a
key a later write mints; a cell replaces that default wholesale, or opts out
with `"behavior": "None"`.** `EffectiveBehavior.Resolve(row, cell)` is the ONE
place every consumer — readers, the validator, rebase/settle, JSON
conversion, save capture — decides which of `advance`/`dynamics`/`cycle`, if
any, governs a cell (its own, else its row's default); `world.state` and the
HUD read through it identically. A cell may not combine its own trait with
`"behavior": "None"`, and neither is legitimate on the reserved slot key,
since a slot's one cell has no separate default of its own to override.
Timing state — the epoch, a dynamics follower's sampled position/velocity, a
cycle's carried substep remainder — lives on the CELL, in `clock`
(`StateCellClock`, `{epochTick?, epochEngineTick?, y0?, v0?, substepTicks?}`,
every field optional, a zero field left out, and the same form wherever a
clock travels: a row's cell, a pool value, a disclosed observation), never on
the trait: a key a write mints later starts
its own clock from the tick (and engine tick) it was created, and a slot
row's timing state is authored as a `clock` object beside its bare `value`
sugar. The two epochs are independent: `epochTick` is a simulation tick, read
by `dynamics`/`cycle`; `epochEngineTick` is an engine tick, read only by
`advance` (see below).

**A row may declare an ADVANCE** (`StateAdvance`): `perSecondNumerator`/
`perSecondDenominator` (an exact rate PER SECOND, in the row's own DISPLAYED
unit—for a `fixed` row `1/1` is `1.0` per second; may be negative for decay,
which mirrors the positive rate of equal magnitude rather than flooring the
signed quantity). Legitimate on an int/fixed row whatever its domain (slot or
keyed), never beside `draw`—a row is an authored-randomness draw site or a
continuous accumulator, never both. The stored cell is a BASE value; the READ
value is
`base + rate*(currentEngineTick-clock.epochEngineTick)/TicksPerSecond`,
computed lazily on every read via `Puck.Maths.DiscreteMeasure`'s exact
rational allocation (the per-second rate's own denominator folded together
with the engine's fixed 50,400-tick-per-second clock,
`FixedTickConversion.TicksPerSecond`)—nothing per-tick materializes and
nothing per-tick journals. Advance is evaluated against ENGINE ticks, never
simulation ticks, so a live change to the world's own `simulation.rateHz`
moves no epoch and skews no accumulation. An explicit write (`UpsertStateRow`,
or `UpsertStateCell` naming the cell) RE-BASES: the written value becomes the
new base and the clock's engine-tick epoch becomes the engine tick the write
applied at, in the arena the write composes through (`StateArena.TryWriteLive`
for a per-cell write, `StateArena.TrySettleRedeclared` for a whole-row one),
run for both a live apply and `world.undo`'s per-entry replay (keyed off the journal
entry's own RECORDED engine tick — every journal entry, in-memory and
durable, carries an engine tick beside its simulation tick) so undo rewinds
an advancing cell exactly like it rewinds a draw site's `drawCursor`. A
declared `min`/`max` envelope CLAMPS the computed value on every read without
rewriting the stored base—the read side of the envelope duality (a computed
value clamps; an explicit write is decided by `TryAdmitWrite`, refusing or
saturating per the row's `overflow` policy).

`StateAdvance.ComputeCurrentValue` is applied on reads by one evaluator, the
arena's live number read (`StateArena.TryReadLive` and its siblings, which hand
a nested advance the arena as the cells it reads its parent from), and that is
the whole design: both the name and compiled-handle read entrances, a rule's
`compareState`, a HUD gauge, `world.state`'s read-backs and the
`UpsertStateCell` **Add compose arm** all resolve through it, so a reader and a
writer can never disagree about what an advancing row holds. In particular an
`add` composes against the LIVE value and then re-bases—a regen row sitting at
a live 41 taking a `-10` lands on 31 and keeps advancing, where composing onto
the stored base would have landed on -10 and silently discarded everything
accumulated since the epoch. A row declared with no value carries no slot cell
at all, so a rule READING it refuses `StateCellUndeclared` until the first
write. `world.state`'s row line echoes the trait as
`advance=<num>/<den>/s@engineEpoch<n>`.

**`world.save` settles an advancing cell, in the serialized PROJECTION
only.** `clock.epochEngineTick` is SESSION-relative (an engine tick
count from process start), so writing it verbatim to a saved file left a
reloaded document reading FROZEN at its stored base until the NEW session's
own engine-tick counter climbed back past the OLD epoch. `Puck.World.Server`'s
`WorldSessionCapture.Capture` (the `world.save` fold) writes every
advancing cell's base as its LIVE computed value at the save's completed
engine tick, and projects `clock.epochEngineTick: 0`—so engine tick 0 of the
reloaded session already reads that value and keeps advancing immediately.
The LIVE in-memory document is never touched (a save is a snapshot, not a
mutation, exactly like every other session dimension this fold folds)—only
the bytes written to disk carry the settled base/clock.

**A KEYED row's own cells may instead advance INDEPENDENTLY** through
`StateCell.Advance`—the same `StateAdvance` shape, authored per cell instead
of inherited from the row:

```json
{"name":"threat","kind":"Fixed","capacity":8,
 "cells":[
   {"key":"body:0","value":"40.0","advance":{"perSecondNumerator":1,"perSecondDenominator":4}},
   {"key":"body:1","value":"10.0","advance":{"perSecondNumerator":-1,"perSecondDenominator":2},"clock":{"epochEngineTick":50400}}
 ]}
```

Each cell's stored `value` is its own BASE, accumulating from its own
`clock.epochEngineTick` at its own rate—a body's HP, threat, or resource
regenerates (or drains) on its own clock, independent of every other cell in
the same row. A cell's own `advance` (or `dynamics`/`cycle`) is legitimate
only on a NON-reserved cell key: the reserved slot key (`StateRowShape.SlotKey`)
has no separate default of its own to override—the two never both name the
same cell, so "which advance governs this cell" is never an open question. A
DRAW SITE's own bookkeeping is not reachable here at all: `drawCursor`/
`drawnMasks` are typed row FIELDS, never cells, so nothing can name them as
an accumulator. `EffectiveBehavior.Resolve` checks the cell's own trait
first and falls back to the row's default otherwise, so a slot row's
behavior is untouched. Because `RuleReads.Reduce` resolves
the row once and each candidate cell once through that identical known-cell
computation rather than repeating row/key scans or reading `StateCell.Value`
directly, a `$reduce:sum`/`$argmax:`/`$argmin:` rule operand over a table of
independently advancing cells sees every cell's LIVE value in one linear
pass. A per-cell VALUE write (`world.state.cell.set`, `UpsertStateCell`)
carries no advance payload of its own, so it PRESERVES whatever the cell
already declared (its own trait, or nothing — the row's default keeps
applying) and re-bases its clock to the write's tick (and engine tick). The
arena owns both: `StateArena.TryWriteLive` settles the ONE cell a per-cell
`UpsertStateCell` names, and `StateArena.TrySettleRedeclared` settles every
cell a whole-row `UpsertStateRow` carries, since it re-declares the whole
row — both for a live apply and for `world.undo`'s per-entry replay. A key a write mints later inherits the row's
default and starts its own clock from that tick (and engine tick). `world.state`'s
cell line echoes a cell's effective trait the same way the row line echoes
the row's: `advance=<num>/<den>/s@engineEpoch<n>`. A value that must wrap is
a `cycle` row (below), never an advance.

**A row or a cell may instead declare `dynamics`** (`StateDynamics`—`row`),
`advance`'s closed-form sibling: mutually exclusive with `advance`/`draw`/a
bare `value`, naming a `dynamics` section row whose pole-matched second-order
response `WorldStateReader.TryReadEased` evaluates lazily from the carrying
cell's own `clock.y0`/`v0` at the elapsed tick—no per-tick write. `y0` and
`v0` are ALWAYS raw Q48.16 continuous-state bits, including on an `int` row;
only the stored target and the final presented sample use the carrying row's
encoding. That preserves sub-unit position and velocity across an integer
target's rebase instead of quantizing the follower at every write. The
stored cell value stays the TRUTH the target; a write rebases the cell's
`clock` (the arena's own dynamics settle) the same way it rebases
`advance`—the live eased sample and a `Retarget` velocity kick become the new
`(y0, v0)` at the writing tick. `y0`/`v0` are authored and echoed in the
fixed spelling on every row kind (they are the follower's continuous state,
not the row's unit). `world.state` echoes
`dynamics=<row> y0=<v> v0=<v>@epoch<n> eased=<v>` beside `value=`.

**A row or a cell may instead declare `cycle`** (`StateCycle`—`word`,
`power`, `output`, `ticksPerStep`): the tick-indexed rotation, mutually
exclusive with `advance`/`dynamics`/`draw`/`lattice`. The value is a pure
function of the server tick through a generator of the symmetry lattice's
reflection group (`Puck.Maths.SymmetryWord`): `word` is one to eight mirror
nodes applied first to last, or omitted for the lattice's own thirty-step
cycle (`Puck.Maths.CyclicRotation`), and `power` (nonzero, default 1) is how
many applications one step is—with no word, powers 1, 7, 11 and 13 are the
cycle's four rotation planes. The loop's period is the generator's order,
derived from the word rather than authored: a word of order twelve is a
twelve-position dial, and `world.symmetry.word <mirror>... [node:<n>]` prints a
word's order and a node's orbit before it is authored. A word that moves no
node, a power of zero, and a power at or past the order are refused. One step
lasts `ticksPerStep` ticks from the carrying cell's own `clock.epochTick`.
`output` names what the cell reads: `Step` (0..order−1), `Node` or `Ring`
(the node's ring, 0..7) on an `int` row; `Turns` (`⌊step·2^16/order⌋` raw, so
it wraps once per loop the way a state clock reads its row), `Cos`, `Sin`
(the order's root of unity at the step), `ProjectionX` or `ProjectionY` on a
`fixed` row. The lattice outputs read through `Puck.Maths.SymmetryLattice`:
the stored value is the node (0..239) the orbit walk starts from, carried
`power` generator applications per step, and the projection outputs are that
node's point on the plane of eight concentric rings of thirty; the lattice's
own cycle never leaves a ring, so `Ring` is constant under it and moves only
under a word whose orbits cross rings. The stored cell value is the PHASE, in
the row's displayed unit (whole steps or a node index; a `fixed` row's phase
is the whole part of its value): an ordinary write under an UNCHANGED
effective cycle sets the phase and leaves the clock alone (a rule's
`setState` sets the phase, `addState` turns it by whole steps), and a
declared envelope clamps the computed value on every read as it does an
advancing cell's. Only a genuinely re-authored default or override — a fresh
key, a switch in or out of cycle, a parameter change — resettles the clock,
per the behavior transitions in
[Row and cell behavior](../../docs/reference/state/traits.md#re-authoring-settles-cells).
A cycling row
is refused as a `state:<row>` control context the same way an advancing one
is. `world.state` echoes
`cycle=<coxeter|[m,…]>^<power>:<output>/<ticksPerStep>@epoch<n> order=<order>`
beside the live `value=`, with `+<substepTicks>` appended after the epoch when
a settled document carries part of a step.
`world.save` settles a cycling cell in the serialized projection only: the
stored value becomes the current rotation index (or node), `clock.epochTick`
projects to `0`, and `clock.substepTicks` carries the elapsed portion of the
current step. A reload therefore preserves both the first value and the tick
of the next transition; `clock.substepTicks` is refused outside
`[0, ticksPerStep)`.

**A keyed `text`-kind row IS the text-table primitive**—an authored, named
collection of strings (flavor lines, names, phrases) a HUD `Binding` or
`Template` reads FROM (`state.<row>.<key>`, see "The HUD document" above). A
DRAWN string is a different shape—a text-kind DRAW SITE is scalar, redrawn in
place by `world.generate <row>` (above), never emitted into another row's cell.
No separate schema exists for this—deliberately: a second "table of
strings" concept beside the row/cell substrate would give one row two grant
subjects (see the `Edit` hold paragraph above). Per-cell live text
writes ride `world.state.cell.set <row> <key> <text...>` (a raw-tail verb,
spaces included, no quoting needed, when `<row>` is ALREADY LIVE as a
text-kind row—one verb for either kind, dispatching on the row's own
declared kind) or `world.row.set state <row-json>`'s whole-row form, the
general document-row door every section shares. The numeric and text writes are TEXT-kind/
numeric-kind siblings riding the SAME `UpsertStateCell` mutation kind (its
optional `Text` payload beside the numeric `Value`), never a second
mutation kind for the same per-cell write.

**A color field is a `#RRGGBB` literal or a `state.<row>[.<key>]` binding to a
text cell holding one**—the same grammar, read through the client's state
mirror like every presentation read of state (`WorldBakedColors`, whose slots
the presentation manifest registers at install): creation palette entries, a
height field's color, a screen text source's `foreground`/`background`. A
bound color moving rebuilds the program or rebakes the decal that baked it. `WorldDefinitionValidator` refuses a binding that
names no declared text cell, or one whose text is not a hex color; the
`CreationCanonicalizer` admits only the binding's syntax (a creation on its own
has no world to resolve against—the world validator resolves it at the
placement). A palette paint may instead list `inks` (1 to
`PalettePaintDocument.MaxInks` `#RRGGBB` literals): its `color` then names a
whole-number cell (Int or Bool) and the paint takes the ink that value numbers,
the first for a value off the list (`PalettePaintDocument.InkOf`), read through
the mirror's number slot (`WorldBakedColors.Whole`). A board's code row thereby
colours its paints directly, with no Text row a rule copies each ink into; the
world validator refuses an ink paint whose cell is not a declared Int or Bool
cell. `render.lighting`/`render.sky`/`render.environment` colors speak
`BindableColor` instead—the theme vocabulary's generalized form of the
identical binding grammar, which may also be keyed on a clock (a scalar's key
may hold keys of its own on another clock, so one value follows several clocks
as a table: `{ clock: altitude, keys [{ at: 0, value: dayFloor }, { at: 2250,
value: 11 }] }` with `dayFloor` keyed on the day, see
the decision; an accepted
`#RRGGBBAA` alpha is ignored; the render path is opaque), resolved at emit by
`WorldEnvironmentResolve` against the routed definition with no re-bake, so a cell write recolors the
sky on the next frame. Identity, profile, and `seatDefaults` neutral colors
stay literal: they persist per identity and travel between worlds. A bound
color is live—`world.state.cell.set colors sage #C0392B` re-registers
palettes and lighting on the delivery it composes.

**Spatial values may use the same state grammar.** World and embedded-creation
vector/quaternion fields accept their ordinary array or a `state.<row>[.<key>]`
reference to a text cell holding the matching JSON array. For example,
`"position": "state.spatial.zero3"` may read a cell whose value is
`"[0, 0, 0]"`, while an identity rotation reads `"[0, 0, 0, 1]"`. Resolution
happens after the complete world exists (in particular, an embedded creation
cannot resolve its containing world's state while parsing itself), and the reference remains
on the document value so canonical save writes the indirection back. A document
value never changes once built: resolving, binding or flattening one builds a
new value and copies only the path from the document's root to it, so a rejected
candidate cannot leak into the live creation through record-sharing, and every
row no reference reaches stays the same object.

**A server's installed document reads state live.** `WorldStateDocumentValues.BindLive`
gives each server its own projection: every referenced value is replaced by one
bound to the server's `WorldLiveValues`, which reads whichever arena the server
holds when the value is read, so an arena the server replaces needs no new
binding. A value already bound to that store is kept, and a row or section the
previous bind met is answered with what it became then without being entered,
so binding a candidate composed over the installed projection costs what the
composition replaced. The state section is never rewritten by a bind. A live
mutation touching a referenced row resolves that row's values against the
candidate's own state (`TryRefresh`) before validation.

**A client's delivered document reads only what it was delivered.** The server
delivers its own bound projection, so a client never keeps it: each sink that
receives documents (`WorldClient`, `WorldSessionMirror`) adopts every one
through its state view (`WorldDocumentStateView.Adopt`), which binds the same
document again to a `WorldLiveValues` of the sink's own, over the arena its
snapshots' cells fill and the tick it was last delivered; a document holding no
value bound elsewhere and bound to no arena is kept as it is. A value delivered
unchanged comes back as the copy adopted before, so comparing two delivered
documents by reference still sees only what changed. A sink's document is never
registered with `WorldStateReader.Bind`; only the server binds its own.

**Binding-group identifiers may be state-backed too.** A chord row, context
row, or wheel may name its group literally or with the same
`state.<row>[.<key>]` grammar. The referenced Text cell holds the group name
directly, so all linked rows can share one value—for example,
`"group": "state.bindingGroups.defaultActionGroup"`. Changing that cell
renames every consumer together, then recomposes and validates the complete
binding profile before the mutation is accepted.

**Every door that turns bytes into a live document resolves.**
`WorldStateDocumentValues.TryResolve` runs inside `WorldJsonPayload.TryParse`,
`WorldDefinitionSerialization.Deserialize`, and `WorldProjection.TryToDefinition`,
so a definition delivered across an authority transfer reads exactly like a
file-loaded one and an arriving seat's binding recompose sees resolved
identifiers. A projection carries no `state` section, so `WorldProjection.Compose`
flattens its egress—every reference answered from the composing authority's own
state and dropped (`WorldStateDocumentValues.TryFlatten`, which copies the paths to
the references and leaves the live document's authored reference as it is)—and a peer whose projection
still names a cell is refused by name at the decode door. Law suite:
`tests/Puck.World.Server.Tests/DeliveredDocumentIdentifierLawTests.cs`.

The resolver caches traversal metadata by runtime type and omits branches whose
sealed types cannot contain bound values. It still reads current document contents
on every walk, including mutable collections and polymorphic members. Types
in the document model use `WorldModelShape`'s generated getters. The graph
API also accepts caller-owned shapes: it binds their getters once, omitting
non-boxable properties, then invokes delegates on every walk. Reference
searches do not construct diagnostic paths; resolution and flattening retain their
named error paths. Every walk reuses one visited set per thread.
`CollectReferencedRows` names every referenced row in one walk, and a server
batch refreshes (`TryRefresh`) only the members whose rows the walk named. The
copy is the walker's own rewrite (`WorldDocumentWalker.Rewrite`): a record on a
path is copied through its own clone as `with` copies it, a value type's box is
copied, a list or dictionary is rebuilt, and anything else on a path refuses by
name. The traversal cases live in
`tests/Puck.World.Schema.Tests/WorldStateDocumentValuesLawTests.cs`.

**Reserved `$` names are ENGINE-MINTED ONLY.** A `$`-prefixed ROW name is refused
on every row a document declares (only the state catalog mints rows under the
prefix, a pool's `$pool$<pool>$live` family), and a `$`-prefixed CELL key is
refused unless it is exactly a key that row's shape mints (`$value` on a slot;
`$firedTick` and the named status key on a verdict row). The rule lives in `WorldDefinitionValidator`, which
runs at boot, at every live mutation and on every undo-replay entry—so a
hand-authored file and a console verb refuse by the same code rather than by one
door the other walks around.

### `tables`—static lookup data outside simulation state

A `tables` row is a `name`/`source`/`hash` reference to a `puck.table.v1`
document (`Puck.State`'s `TableDocument`, canonicalized by `TableCanonicalizer`),
loaded and hash-pinned at validation the way `music` rows are. The
document carries `kind` (`int` or `fixed`) and `entries` of integer `key` and
`value`; with `columns` declared, each entry carries `values`, one per column.
A rule reads it through `$table:<name>:<key>` (single-value) or
`$table:<name>:<column>:<key>`, where the key is an integer literal (proven
present at compile), a `$cell:<row>:<key>` indirection, the bound `$each` key,
or an int `$local:<name>`. Values are never written, never hashed into the tick,
never checkpointed; a dynamic key the table does not carry reads as absent, so
a comparison against it doesn't hold and records an `Arithmetic` refusal
(`world.rule.failures`) unless the expression answers it with `isAbsent` or `??`. `world.tables` echoes every table's name, kind,
entry count and columns. A lookup prices as 2 plus the log of the entry count.

## The `rules` document—the per-body action primitive, one level up

Validation can return a [WorldRuleCompilation](WorldRuleCompilation.cs) containing
its rules, interactions, and pinned tables. Server construction, mutation, and reload installation
reuse this result for the exact unchanged definition. Any recomposition that
produces another definition forces a fresh compile, which is why every loader
settles state rows before admission (see `WorldStateSettlement`). Rules, interactions,
and table compilation share one context; a catalog's shape alone never licenses
program reuse. Scalar and keyed behavior traits share field validation while
retaining their distinct placement and exclusivity checks.

`WorldDefinitionAdmission` carries the local validation proof separately from
`WorldRuleCompilation.Compile`, which compiles programs without proving document
admission. The receipt belongs to one preparation operation: its exact definition,
collection contents and selected machine catalog must remain unchanged.
The server and machine host refuse a receipt for a different
definition or catalog, even when catalog metadata fingerprints match. Embedded
checkpoint loads use `DeserializeForAdmission` to carry this proof into construction
and restoration; a distinct journal base still needs its own validation.

Full validation runs state expansion first. Independent sections and the
rule compiler can then share the job pool. Each section collects its own
reads, errors and deferred notices. The caller joins them in table order
before the document checks that depend on an empty error list. A narrow
edit can reach just one unit and runs inline.

An assembled PWLD carries an `ADMT` chunk with the source graph's ordered
digests, reusable member digests and the names of portable validation
partitions that passed on its settled DEFN. A [verified installation](../../docs/reference/world-folder-trust.md#installed-world-admission)
reads DEFN directly after checking the graph. This still decodes the compact
definition. It skips parsing and composing the authored JSON. Private draws
get fresh validation, and an override reruns the partitions that read
changed inputs. The document partition always runs, so every admission
gets its own programs and current host checks. A missing or stale proof
takes the ordinary file path.

File and composed-byte loaders expose `TryLoadForAdmission` and
`TryLoadFileForAdmission` to retain the final document's programs through boot, local
instance construction, and `world.load`/`world.reload` with the replay drive's re-read; the asynchronous entry returns the same receipt to a
hosted read. `TryLoadFileForAdmission` is the only door that admits a document file,
so the owned-world catalog, its cloud-sync gate and `puck creation stats` read through
it too (an owned world drawn for its own id); `WorldDefinitionFileSource.TryReadContentPin`
returns a file's content pin alone, for a caller comparing bytes against a recorded pin.
A refusal about an imported or basis document names it by file name (`WorldDocumentLabel`)
and a storage failure by its kind, never by the host's directory or an exception message
that quotes one; `TryLoadFileForAdmission` takes a `displayName` for a host (the owned-world
catalog) that must call the root document by something other than its path.

A document path names a document, not a file format: a `<name>.world.json` path whose
`<name>.puck` source stands beside it reads as the document that source lowers to
through the local document source (`WorldDefinitionFileSource.TryReadDocumentFile`, the
source winning over a document file beside it as it does for every name). Every door
that takes a document by name or path (a neighbour, a crossing's or a session screen's
destination, `WorldFileNeighbourResolver`) reads through it, so a world authored as a
source resolves exactly as the document it compiles to, and keeps the `.world.json`
name as its identity.
A release publishes a definition undrawn, since draws are instance state:
`WorldDefinitionLoader.TryReadPublishable` returns the parsed, undrawn document once a copy
drawn for the boot instance admits, and `puck assemble worlds --hosted`, `puck deployment`, the
official package scan and a release bootstrap read through it; `WorldDefinitionLoader.TryProvePublishable` is
that same proof for a definition already parsed, which a release metadata transition runs on both of its packages.
The loader's byte-level doors and the release store's read of its packages parse through
`WorldDefinitionLoader.TryParseBeside`, which takes the directory the document's relative paths resolve beside as a
required argument, since bytes carry no trace of it. Bytes, files, and asynchronous loads resolve boot draws, state-backed
document values, a caller's `overrides` rewrite of the loaded document, and state-row
settlement before full admission, in that order. A preflight uses the existing
generator and row validators for inputs that drawing can consume or replace; invalid
source domains and authored cells cannot be hidden by their sampled replacements.
Only the final document is fully validated and compiled. A state-only draw preserves
absent host and population sections. Ordinary file-source validation does not draw.
`TryCompleteAdmission` rechecks binding/input/context, icon, probe and render
vocabularies and neighbour claims after host services compose, using the existing
section validators without compiling rules or work analysis again. A hook delegate
can stay the same while its registry changes, so delegate identity is not evidence
that these checks remain valid. A boot override is applied through the loader's
`overrides` parameter, so the receipt names the overridden document and no receipt
is cleared.

The receipt retains validation's work sheet when available, and otherwise computes
its `WorkBudget` and contributor list on demand. It also owns lazy `Hazards` and
`CostReport` results. Server diagnostics, search planning, and the browser cost export
reuse the compiled programs; a replacement definition gets a fresh receipt.
Callers making several analysis requests pass the same compilation to
`WorldRuleHazards.Analyze`, `WorldRuleWorkBudget.Measure`, and
`WorldRuleWorkBudget.Contributors`. The definition overloads compile a fresh
receipt of the whole document, rules, groups and interactions together, so they
return the sheet admission holds against the ceiling; no path prices the rules
without the groups that bind a `rewindGroup`'s price, and search planning takes the
sheet its caller already measured.
The report identifies both the model and its evidence digest. Reference costs
remain unresolved while calibration is incomplete; heuristic work units never
certify a cycle deadline. See abstract-machine costing.

`WorldRules.cs` holds the optional `rules` section. A `WorldRule` is
`Puck.State`'s `Rule` (`Name, Gate, Effects, Mode, ForEach, Bindings`) plus the
`Decision` only a world evaluates, over the same `ActionPredicate`, `ActionEffect`
and `ActionTriggerMode` types a kit's per-body actions use. The compiler is
`Puck.State.Rules.RuleCompiler`; `WorldFactsCompiler` composes its public pieces
with the world's registered vocabulary and the decision compile, against a
`WorldFactsCompileContext` (the document's state section, its tables, patterns
and generators, topologies anchored through placement `board` facets, lattice
fill draws, placement ordinals, body references). `WorldFactsVocabulary` is the
one `RuleVocabulary` the world registers: an operand family for its reserved
channels (`WorldRuleFacts`—bodies, distance, line of sight, screens, links,
regions, the population, the music clock, `$board:cellOf`), one `EffectFamily`
per world arm of `WorldEffect` with explicit transaction and `if`-branch
admission, the four `WorldPredicate` body-program arms (which refuse in rule scope), and
the `$pair:` key. The same vocabulary's `ExtendJson` is what `WorldJsonVocabulary`
installs so those arms read and write under their `$type` discriminators. A
compiled rule is a `CompiledWorldFactsRule : CompiledRule` whose effects and
operands are `Puck.State.Rules`' compiled facts plus the world's own
(`WorldFactOperands.cs`, whose payloads are `WorldOperandKinds.cs`'s
`WorldOperandFact` classes, and `WorldFactEffects.cs` with `WorldPoseCellEffect.cs`;
`WorldEffectKinds.cs` prices a placement effect); the world's operands read
through `IWorldFacts`, the facet `WorldRuleHost` implements beside `IEffectHost`,
the host seam `Puck.State.Rules`' `RuleEvaluator` drives—the arena door a
`Mutation` applies through, the journal scopes a transaction composes under, the
world's own effect arms, and the decision and interaction kinds only the world
evaluates. Gates admit
`all`, `any`, `not`, `compareState`, and `compareValue`; they compile to a bounded postfix
Boolean program, so nested logic does not allocate or recurse during a tick.
Compile refusals travel in a `RuleException` carrying a
`RuleRefusal` (the rule compiler's) or a `WorldRuleRefusal`
(the world's arms).

### Decision policies

A rule's optional `decision` chooses among named alternatives. It uses the same
predicates, numeric expressions, effects, and `$each` binding as other rules:
filter out ineligible options, evaluate their scores, then select a winner.
For example, this rule writes a declared integer `activity` row when its choice
changes:

```json
{
  "name": "choose-activity",
  "effects": [],
  "decision": {
    "periodSeconds": 0.1,
    "commitmentSeconds": 0.5,
    "mode": "Weighted",
    "scoreKind": "Int",
    "seed": 7,
    "options": [
      {
        "name": "rest",
        "score": { "instructions": [{ "op": "Constant", "value": 1 }] },
        "effects": [{ "$type": "setState", "state": "activity", "value": 0 }]
      },
      {
        "name": "explore",
        "score": { "instructions": [{ "op": "Constant", "value": 3 }] },
        "effects": [{ "$type": "setState", "state": "activity", "value": 1 }]
      }
    ]
  }
}
```

`HighestScore` picks the greatest eligible score, including negative scores;
ties use option order. `Weighted` uses positive scores as relative weights.
Zero or negative weights cannot win, and an all-ineligible decision chooses
nothing. An invalid arithmetic expression excludes that option for that
reconsideration. `scoreKind` is `Int` or `Fixed` (the default); expression
operands must match it, without implicit numeric casts.

The first evaluation is immediate. Later evaluations wait `periodSeconds` and
the current choice's `commitmentSeconds`, rounded to the next simulation
boundary; they do not catch up by executing several choices in one step.
Durations must be exact whole engine-tick counts. The optional `interrupt`
predicate bypasses both timers on a **rising edge**, not every tick it remains
true. The current option losing its eligibility gate also bypasses both.
`incumbentBonus` adds a bounded preference for staying; in weighted mode it
does not revive a non-positive weight. Keeping the same choice does not renew
commitment or repeat entry effects.

Decision rules require ordinary rule mode `Level`; the choice policy owns
their timing. Common rule effects run before option effects, only on a
selection transition. Either list may be empty. `onNoChoice` runs when an
enabled decision first finds no choice, loses its choice, or its enclosing
gate closes while a choice is held. Closing that gate clears the choice, not
its random history. Selection records intent: effects keep ordinary
transaction/refusal semantics, so a selected option does not imply every
effect succeeded.

Each rule binding owns its reproducible random state. Other decisions and
their evaluation order do not consume its draws. A weighted choice with
multiple positive options draws one exact ticket below the total weight
(`BoundedRandomSampling.TrySampleWide`), so each option's probability is exactly
its weight over the total; its words are counted, rejected ones included, and a
ticket that exhausts the shared attempt budget keeps the standing choice. A
deterministic choice, no choice, or one positive option consumes no draws. Numeric aliases of the same `forEach` key evaluate once. A rule's
`forEach` iterates any keyed row: an integer key also binds the `each` body,
a non-integer key (a card or piece token) binds `$each` alone. Removing a
binding, replacing a body generation, or changing the source policy starts a
new decision episode; unrelated recompilation retains the episode and refreshes
its compiled state handles.

A rule's `locals` list names values computed once per evaluation, after the
`forEach` key and before the gate, in declared order: `{ "name", "kind"
(`int`/`fixed`), "expression" }`. A later local, the gate, and every effect
read one as `$local:<name>` wherever a state name is accepted; an earlier local
cannot, so the list is feed-forward by construction. The value lives on the
evaluation alone—an effect that changed the cells it was computed from does
not change it, which is what lets `min(damage, hp)` be dealt and then recoiled
from in the same rule. Each local expression prices into
`world.budget` like an effect's. A local that cannot evaluate closes the gate
for that evaluation and reports an `Arithmetic` refusal; so does a
`compareValue` conjunct whose expression faults—the conjunct reads false and
the refusal is counted, so `world.rule.failures` names a rule that stopped
firing on a domain fault instead of showing nothing. `world.rules` lists
each rule's locals by name and kind. The rule count itself has no ceiling of
its own: the per-tick work budget is the bound. That budget is worst-case but
not blind: rules whose gates pin the same literal cells to disjoint ranges (a
phase id, a mode, `hp <= 0` against `hp > 0`, a phase and a subphase) cannot
all fire on one tick without intervening writes, so the sheet prices their
firing effects as a trie of the cells they pin. At each cell it takes the
costliest values of that cell (the firing costs whose ranges
contain it, summed), one value plus one more per rule that can write that cell
during the tick (effects apply immediately, so a rule advancing the phase lets
the next phase's rules fire in the same tick), and lines pinning a further
cell nest under the lines pinning fewer. Setup and candidate checks, including
locals and closed gates, still sum across every rule. Firing costs for rules
whose ranges overlap, pin different cells, or have other gates still sum. A gate whose
comparisons pin a cell to an empty range can never hold and is refused by
name. `world.budget.rules` shows each line's pinned cells.

An option may expand into nearby individuals through `neighbors`. The enclosing
rule must name a numeric keyed `forEach` row whose keys identify observers.
Only this option's gate, score, and effects gain `left` (observer) and `right`
(candidate) body references, or `$left`/`$right` state keys; `$each` still names
the observer. Common effects, the enclosing gate, `interrupt`, `onNoChoice`,
and options without `neighbors` do not gain these bindings. Inactive or non-body
observer keys have no nearby candidates but can still choose a fixed option.

For example, inside an option, this declaration considers at most eight nearby
individuals from at most 32 inspected points per reconsideration:

```json
"neighbors": {
  "range": 20,
  "candidateBudget": 32,
  "maxCandidates": 8,
  "halfAngleDegrees": 180,
  "requiresLineOfSight": false,
  "retainCurrent": true
}
```

The option can score a keyed belief row for `left` (see "Keyed belief rows and
evidence dedup" below), then enter with
`{"$type":"designate","key":"$each","register":"companion","targetKey":"$right"}`.
The register must be declared, and a producer must consume it to cause movement.
A fixed "alone" option can clear the same register. This selects a movement
companion, not friendship or membership in a social group.

`maxCandidates` is 1..32, no greater than `candidateBudget`; the inspection
budget is 1..the body-capacity ceiling. Range is inclusive, from 1/65536 through
1,000,000 world units, and the forward half-angle is in (0,180]. Coincident
individuals remain perceptible. Each option uses a rotating sample of nearby
grid cells, then retains the nearest eligible sampled individuals. Self,
rejections, and repeated inspection of an incumbent all consume budget; this
is not a globally best-neighbor search. Decision sample phases reverse the low
bits within population-sized power-of-two blocks, exploring distant portions
first without consuming choice randomness. The spatial sampler separates cell
rotation from occupant rotation so a one-inspection budget cannot lock onto only
one residue class of occupants. Poses are frozen before ordinary rules
run. State gates and solid-field sight queries retain ordinary same-tick semantics.

By default, `retainCurrent` spends one inspection explicitly rechecking the
current individual. If perceptible and gate-eligible, it occupies one retained
slot; a budget of one may therefore spend all attention on that individual.
Disabling retention lets the rotating sample replace an unobserved incumbent.
Range, cone, and sight refresh on reconsideration, not every held tick. A lost
incarnation or closed candidate gate interrupts commitment immediately.
The selected incarnation, not just its body slot, is saved and hashed.

Within an option, stable body index breaks score ties and orders weighted
ticket intervals. Each individual is a separate weighted alternative: an option
with more eligible individuals can receive more total probability. The incumbent
bonus applies only to the exact option/individual pair. Switching individuals
repeats entry effects and renews commitment; retaining the same one does neither.
Perception scratch and range-level grids are reused; `world.decisions` exposes
image size, grid builds, inspections, score evaluations, sight tests, and limited
queries. `world.budget` charges candidate gates and expanded scores, even when
ordinary cadence would usually spread them across ticks. It also charges one
shared pose-image visit per population slot and, per grid rebuild, two point
visits (keying and grouping) plus the sort of the keyed points. A neighbours
option is charged the 27 cell lookups around its observer, the query's walk and
retained-neighbour heap over the candidate budget, a perception test and the
option's gate per candidate, a score per retained candidate, and the sort of the
retained choices. A line-of-sight test is a flat weight: the sphere trace behind
it spends a sample budget over the world's compiled solids, and neither that
program's length nor its step scale is a fact the document carries. The cost
sheet separately reports the maximum poses copied, distinct range-scale grids
rebuilt, and total grid points sorted. Those ceilings assume simultaneous
reconsideration; sharing a range scale does not charge a new grid per option or
observer. Work units are heuristic weights, not CPU time: whole-frame
performance still needs measurement.

`world.decisions` reports choices, last evaluated raw scores, timers, and draw
counts. `world.budget` includes all option gates/scores, the current-option and
interrupt checks, and the greatest effect branch in its conservative per-tick
cost. A policy has at most 32 options. Decision state is checkpointed and hashed;
render-frame timing never drives it. These are world-authority rules: using
them for limited creature knowledge requires scoring the creature's observed
state, not unrestricted world facts.

### Keyed belief rows and evidence dedup

An impression (what one individual has learned about another) is an ordinary
keyed state row, not a bespoke memory bank: one cell per observer, holding a
Fixed value in an authored range, updated by an ordinary `addState`/`setState`
expression that reads the row's own current value. There is no dedicated
policy section, effect, or fact family for this—it is the same keyed-row
vocabulary every other table in `state` uses, paying no schema cost of its own.

```json
{
  "name": "boneHolderTrust",
  "kind": "Fixed",
  "capacity": 64,
  "min": "0",
  "max": "1"
}
```

A rule blends new evidence toward the bound with an authored expression—
`(1 - trust) * rate` added to the row's own cell:

```json
{
  "$type": "addState",
  "state": "boneHolderTrust",
  "key": "$each",
  "expression": { "instructions": [
    { "op": "Constant", "value": 1 },
    { "op": "Operand", "name": "boneHolderTrust", "key": "$each" },
    { "op": "Subtract" },
    { "op": "Constant", "value": 0.3 },
    { "op": "Multiply" }
  ] }
}
```

A key that is only ever one body conflates every subject an observer's
impression has ever concerned into one cell—`boneHolderTrust[$each]` reads
"this individual's trust" with no way to say trust IN WHOM, so the subject
changing repoints the same accumulated trust at whoever holds it now instead
of keeping the two separate. `$pair:<bodyRefA>:<bodyRefB>` (a `key`,
`comparandKey`, or `fromKey` prefix, resolving through the same
`WorldRuleFacts.PairKeyPrefix` door every other dynamic key does) keys a row
by a genuine (observer, subject) pair instead: each half is the same
`body:<n>`/`argmax:<row>`/`argmin:<row>`/`cell:<row>:<key>`/`placement:<id>`/
bound-token grammar `$distance:`/`$los:` already spend their own halves on
(`placement:<id>` names the body inhabiting a placement, and `placement:$each`
—inside a `forEach` over a row whose every key is an inhabited placement's id
—the one the current key names, both resolved through a placement-ordinal
table rather than a string on the tick path), composed into
a directed `"<a>_<b>"` cell key—`(a, b)` and `(b, a)` name different cells.
`$pair:each:cell:boneHolder:0` reads or writes each observer's own trust in
whichever specific body it has most recently seen holding `boneHolder`'s cell
`0`, rather than one shared value per observer.

`compareValue` compares `left` and `right` expressions using a `comparison`
and one explicit `kind` (`Int` or `Fixed`, default Fixed); kind mismatches
refuse compilation and failed arithmetic closes the predicate. The one thing
an ordinary rule cannot express on its own is evidence deduplication: a
Level-mode rule re-evaluates its gate every tick it holds, so without a
freshness check a standing claim would re-blend the belief every tick rather
than once per event. There is no dedicated dedup primitive for this either—
pack the event's (origin, sequence) pair into one Int64 with `shiftLeft`/
`bitOr`, remember it in a companion Int cell, and gate on `compareValue`
against the live pair:

```json
{
  "$type": "compareValue",
  "comparison": "NotEqual",
  "kind": "Int",
  "left": { "instructions": [{ "op": "Operand", "name": "boneHolderClaimMark", "key": "$each" }] },
  "right": { "instructions": [
    { "op": "Operand", "name": "boneHolder" },
    { "op": "Constant", "value": 32 },
    { "op": "ShiftLeft" },
    { "op": "Operand", "name": "claimSeq" },
    { "op": "BitOr" }
  ] }
}
```

A companion `setState` records the packed pair into the marker cell once the
gate has admitted it, so a repeat of the same (origin, sequence) pair reads
false on the next tick. An Edge-mode rule or a Distance interaction needs no
such gate at all: the engine's own edge/per-pair latch already refuses a
re-fire while the gate stays continuously true, which is exactly why
witness-claim and hounds-meet-shaped rules never needed one—only a
Level-mode re-evaluation does. See
[`KeyedImpressionDedupLawTests`](../../tests/Puck.World.Server.Tests/KeyedImpressionDedupLawTests.cs)
for the worked proof, including a control row with no freshness gate that
keeps re-blending every tick.

A keyed belief row is a `state` row local to its own world like any other: an
individual's beliefs do not travel with it across a cross-world transfer.
A `Distance` interaction's own reach is `O(population²)` in the worst case, so
pricing its per-write cost conservatively against the work-unit ceiling can
exceed that ceiling at a plausible population even for one cheap write per
pair — a genuine cost, not something to hide behind a flat per-effect price.
A belief dimension whose only source is a `Distance` interaction at that scale
is retired rather than re-keyed onto the pair-key indirection above.

### World-rule state effects

The state effects are `setState`, `addState`, `pushState`, `transformState`,
`generate`, `removeStateCell`, `scheduleState`, `transaction`, `if`, the pool
effects `claim`, `release`, `forEachPool`, and `claimPair`, and `rewindGroup`.
Rules may also edit HUD panels or placements, save the session, pose or drive an
active body, set or clear one of its target registers, emit a gameplay cue, and
paint a bounded sphere into a live lattice field. Each effect keeps its native
runtime meaning: document and state changes use ordinary `WorldMutation`
admission, while save, pose, body, cue, and lattice effects use dedicated
deterministic paths. A body-only action such as `startTimer` still refuses at
world scope rather than being reinterpreted.

A market — a listing's escrow, an outbid's refund, a deadline's settle-or-
return, a house fee — is an ordinary composition of these effects over keyed
`state` rows: an escrow or refund is `addState`/`setState` (a literal, a live
copy, or a computed share), a deadline is `scheduleState` compared against
`$tick`, and a bid order is a `pushState` history ring. There is no bespoke
market mutation kind, no market-only compose arm, and no market-only
checkpoint finality barrier — a rule-authored settlement is an ordinary
journal entry, undoable like any other write.

Placement upsert/removal prices into `world.budget` through
`WorldPlacementEffectCost.Of`, derived from what the install actually
rebuilds (document write, population entry, and solid-field geometry) rather
than a flat number.

Predicates and effects address a (row, KEY) PAIR: an omitted `key` means the
row's slot cell, and `StateRowShape.IsKeyed` is the discriminator, so rules reach
keyed rows and not just scalars. `IsKeyed` is deliberately NOT `!IsSlot`—a row
carrying no cells at all is not a slot yet IS slot-addressable, because the first
write mints its slot cell exactly as `world.state.cell.set` does; `IsSlot` asks
whether a single value exists to READ, `IsKeyed` whether an omitted key can
ADDRESS one. A `compareState` may instead name a reserved
channel—`$tick` (the completed-tick counter), `$population` (the live
active-entry count), `$region:<placementId>` (that region's live occupant count),
`$machine:<screen>:<address>` (one live byte off a screen's booted machine),
`$reduce:<max|min|sum|count|arrangementRank|position>:<row>` (an aggregate over a row's cells; append
`:where:<filterRow>` to admit only keys whose numeric filter cell is nonzero, or
`:between:<lower>:<upper>` to filter live values by inclusive bounds; both compose
on the [state reduction contract](../../docs/reference/state/expressions.md#reductions), and neither applies to `arrangementRank`;
`arrangementRank` is an ordered zone's order as one integer—the Lehmer rank
relative to its token domain's order, over k! for k ≤ 20 tokens, -1 past that—
and the `arrange` transform is its inverse; `position` takes the operand's key and reads
its zero-based position among the row's cells, -1 when the row does not hold it),
`$symmetry:<function>[:<argument>]:<row>` (a cell holding a symmetry-lattice
node 0..239 read through `ring`, `antipode`, `canonicalRay`, `cycle:<steps>`,
`reflect:<node|cell:<row>[.<key>]>`, `orthogonal:<node|cell:…>` (1/0),
`innerProduct:<node|cell:…>` (the two roots' exact pairing, −2..2; 1 marks one
of a node's 56 neighbours at sixty degrees, so adjacency in the 240-node graph
is one comparison), or
`projectionX`/`projectionY`; the row is the last token and the operand's `key`
addresses the cell as usual; a cell holding no node reads −1, or 0 for
`orthogonal`, `innerProduct` and the projections—the door through which a
rule reaches the lattice's whole symmetry group; `world.symmetry <node> [other]`
reads the same maps back),
`$argmax:<row>`/`$argmin:<row>` (the active body naming a keyed row's extremal
cell—a 0-based entity index, or -1 for none; these also accept
`:where:<filterRow>`),
`$distance:<bodyRefA>:<bodyRefB>`/`$los:<bodyRefA>:<bodyRefB>` (live distance, or
1/0 line-of-sight, between two bodies named `body:<n>` or
`argmax:<row>`/`argmin:<row>`), `$parked:<bodyRef>` (one named body's
remaining reconnect-grace ticks, 0 when not parked or the reference resolves to
no live body—the SAME single-body-reference grammar as an argmax/argmin
token, so it composes with `$distance:`/`$argmax:` directly; see
`Server.WorldPopulation`'s park-with-grace remarks), `$upright:<bodyRef>`
(one named body's own up axis, rotated by its live orientation, dotted
against the world up its gravity opposes—1 exactly upright, falling toward
0 as it tips onto its side; an absent body reads the neutral 1, never a
computed value; the tabletop primitive's own use is gating a piece's board
occupancy derive so a knocked-over piece reads as displaced),
`$bodyPosition:<bodyRef>:x|y|z` (one world axis of a body's live position in
metres, fixed point, 0 for no live body; any other axis refuses as
`BodyPositionMalformed`; the debug world's `fall-recovery` rule sweeps
`forEach: $bodies` and gates a `pose` on it to stand any body that falls out of
the world on the floor below the valley sector it fell in),
`$kinematics:<bodyRef>:<witness>` (one witness of the body's own contact
phase, `WorldKinematicsWitness`: step-ups taken and refused, the tallest
rise, snaps, steps that left and met the ground, the current and longest
airborne and stuck runs in seconds, slope refusals, and the latest and deepest
push a solve still applied in metres; 0 for no live body; an unknown name
refuses as `KinematicsMalformed`),
`$engaged:<bodyRef>:<screen>` (1 while the body's participant holds a control
application onto that declared screen, captured or mirrored,
0 otherwise or for no live body; an undeclared screen refuses as
`EngagedMalformed`), and
`$link:<adjacencyName>` (simulation ticks since that `adjacencies` row last
received a delivered neighbour refresh, 0 when fresh and 0 forever when the row
authors no `livenessGraceSeconds`; the row name is proven at compile time, and
this is a federation seam—unrelated to machine cable linking, which is the
`Machine` source's own `cable` port), and `$channel:<seat>|<bodyRef>:<channelName>` (the
1-based LOCAL seat's or addressed human-occupied body's own folded value for a declared `channels[]` row—the
exact per-tick value settled from its drained `CommandSnapshot`,
riding the channel's own native fixed-point domain unchanged, so `1` already
means "fully pressed/1.0" with no rescale; 0 for an unseated, absent or non-human body), and
`$pointer:<seat>:<screenIndex>:x|y|on` (the 1-based local seat's pointer ray,
carried in its intent, mapped in fixed point through a `Simulation` screen's
row against a one-by-one source by `WorldScreenMappings.Normalized`: `x` and
`y` are the source-normalized fractions in `[0, 1)`, `on` is 1 while the ray
lands on the source, and all three read 0 otherwise; `press:<channelName>`
reads that seat's channel while its ray lands on the source; the participant
`any` in place of a seat reads the first participant allowed to point at the
screen whose ray lands on it, the local seats in order and then the live
sessions by ordinal, each holding `Control` over the screen, so a portal
viewer's forwarded input reads through the same operand; an unknown seat,
channel or screen, or a screen whose `route.input` is not `Simulation`, is
refused at compile time)—
folding time, population, occupancy, machine memory, aggregates,
reconnect-park state, federation liveness, and a local seat's own channel
value and pointer into the string channel `State` already carries rather than
a fact enum or a scheduler. `Mode` is `Level`
(fires every tick the gate holds) or `Edge` (fires once per crossing, re-arming
when the gate closes); a rule that writes a row almost always wants `Edge`.

`compareState`'s comparand is EITHER an authored `Value` OR a second
`(ComparandState, ComparandKey)` pair resolved through the SAME operand walk as
`(State, Key)`—including the reserved channels—never both, never neither, and
the two sides must resolve to the same cell kind (`int`/`fixed`/`bool`; a
mismatch refuses by name). One shared resolver (`ResolveOperand` at compile time,
`ReadWorldFact` at evaluation) reads both sides, so a name can never mean two
things across a comparison. This is the whole periodicity/cooldown/round-boundary
vocabulary—composition, not a new mechanism:

- **Every N ticks**: gate `$tick >= nextBeat` against an `int` schedule row the
  rule's own effect advances by N on fire (`addState nextBeat += N`), mode `Edge`.
  For N>=2 the advance lands synchronously and self-closes the gate the next tick;
  a period of exactly 1 wants `Level` (tick and schedule move in lockstep, so the
  gate never re-closes).
- **Cooldown**: `scheduleState` writes the current simulation tick plus a
  non-negative delay into an `int` row. Its seconds-to-ticks conversion uses the
  world's simulation rate and rounds up, so the deadline never opens early. Gate
  the ability on `$tick >= cooldownDue`; a companion effect can remove the keyed
  deadline after handling it.
- **Round boundary**: compare a `round` row against a DECLARED `roundLength` row
  (both same kind)—the cross-row spelling, exercising the kind match.

`setState`/`addState` accept exactly one source: a literal `Value`, an exact
engine-tick `ValueSeconds`, a live copy `(FromState, FromKey)`, or a numeric
`Expression`. A copy or expression operand is read fresh every firing through
the same `ResolveOperand`/`ReadWorldFact` path the comparand uses, and every
operand must match the destination's `int` or `fixed` kind. An expression is
authored either as an infix string—`"minimum(damage, hp[$each]) * 2 - armor"`,
C precedence over `+ - * / %`, `& | ^ ~`, `<< >> >>>`, `== != < <= > >=`, and
`c ? a : b`, the named forms as calls (`minimum(a, b)`, `clamp(v, lo, hi)`,
`setBitCount(m)`, `bitField(v, offset, width)`, `boardShift(m, topology,
direction)`, ...), a state read as its row name keyed `row[key]`—a bare name or number is the literal key,
`row[other[k]]` reads the key live from another cell, and any other expression (`row[from + 1]`, or
`row[(from)]` to read row `from`'s value as the key) compiles to an implicit int binding evaluated before the
gate (traced as `$key<n>`, counted against the rule's local ceiling).
Repeated identical expression-key spellings in the same binding scope share
one implicit local; declared locals keep their names, and every evaluation
recomputes its values. Row names are backquoted,
`` `seat-1` ``, when the name is not a bare identifier; a `$`-channel carries
its colons. A table read is indexed the same way (`$table:moves:power[$local:move]`
is `$table:moves:power:$local:move`). Nested brackets read a key from another
cell: `buffs[minion[$each]]` is the `$cell:minion:$each` indirection, a
two-hop join in one read. Literals may be decimal or `0x` hexadecimal.
The alternative spelling is a postfix `{ "instructions": [...] }` object, each
instruction naming its `op` and carrying that operation's own payload members.
The string is syntax only: it parses to exactly the tokens an author
could have written by hand (`ExpressionSpelling`, which lives with the
token vocabulary, the opcode enum, the arithmetic, and the state transforms in
`Puck.State`), the compiler proves and
folds successful constant subexpressions and prices the remaining program the
same way for both spellings, and the document writes back whichever
spelling it read. Expressions are
postfix token lists that provide constants, state or
reserved-channel reads, `add`, `subtract`, `multiply`, `divide`, `remainder`
(toward zero, spelled `%`; in `fixed` the raw remainder, so `2.5 % 1` is
`0.5`), `minimum`, `maximum`, `clamp`, the comparisons `equal`/`notEqual`/`less`/
`lessOrEqual`/`greater`/`greaterOrEqual` (two same-kind values in, `int` 1 or 0
out), `select` (condition, whenTrue, whenFalse—an `int` condition picks
between two same-kind branches, the inline conditional), and, in `int`
expressions only, `bitAnd`/`bitOr`/`bitXor`/`bitNot`/`shiftLeft`/`shiftRight`
(arithmetic)/`shiftRightLogical`/`rotateLeft`/`rotateRight` with counts 0..63,
the bit census `setBitCount`/`leadingZeroCount`/`trailingZeroCount` (64 for zero;
`63 - leadingZeroCount` is the integer log2, `trailingZeroCount` the lowest
occupied square), the piece walk `lowestSetBit`/`clearLowestSetBit`, and the
8x8 board symmetries `byteSwap` (rank mirror) and `reverseBits` (half turn);
`replicationMask(width)` and `repeatBits(pattern, width)` construct periodic
64-bit masks, with Int operands and strict block bounds described in
[Puck.State](../../docs/reference/state/expressions.md#periodic-bit-masks);
`parallelBitExtract`/`parallelBitDeposit` (pext/pdep: occupancy along a set
of squares as a dense index and back); `bitField` (value, offset, width) and
`bitInsert` (value, field, offset, width) for packed fields, refusing a
field that leaves the 64-bit carrier; and the topology-aware trio `boardShift`
(`topology`, `direction`), which moves every set bit of a cell mask to its
neighbour in that direction and drops a bit at the edge instead of wrapping,
`boardRay` (`topology`, `direction`), the union of a mask and every repeated
shift of it until the edge—a whole file, rank, or diagonal from one seed
bit, `boardRay(1, board, N)`, so no wrap constant is ever hand-written—
and `boardImage` (`topology`, `element`), which carries a cell mask through
one point-group element. Together with `$board:mask` and the plain bit
operators these are the one cell-set vocabulary: `$board:mask` of one side
shifted and masked against `$board:mask` of the other is an attack map in one
expression, and `$board:mask` piped through `boardImage` is how a rule
authored from one side's view reads the other side's position through
`rot180`—there is no separate read-and-image board query.
`negate`/`absolute` keep their operand's kind and refuse the carrier's minimum;
`sign` reads either kind and pushes `int` -1/0/1. The compiler proves
the stack's shape AND each slot's kind, so a comparison's `int` result may feed
a `select` inside a `fixed` expression but never an arithmetic operator of the
wrong kind. Runtime overflow, division by zero, a shift count outside 0..63,
or an inverted clamp range refuses the effect instead of producing a wrapped
or undefined result. This is
what closes the round-reset gap the comparand alone cannot: a rule REACTING to a
counter someone else advances (`compareState round != roundReflect`) can reset a
whole set of other rows to authored literals AND resync `roundReflect` to
`round`'s CURRENT value in the same firing (`setState roundReflect
fromState=round`) — a standing `addState roundReflect += 1` only tracks a
disciplined `+1` counter and desyncs silently (gate stuck open, no refusal) the
moment the counter advances by anything else or is set outright. When the rule
that ADVANCES the round is itself authored as a rule, the resets can just be more
effects in that SAME rule instead—a rule's `Effects` list is not limited to one
row write; the copy operand is for the decoupled case, where the resetting rule
is not the thing that changed the counter.

A literal and a copy are both exact write spellings. `Value` is a JSON decimal
number carried as `decimal`, so an integer such as 16777217 reaches compilation
unchanged; `fixed` literals lower through the invariant decimal parser rather
than binary floating point. The copy path likewise moves the source cell's bits
unchanged—an exact shift for `int`/`bool`, verbatim raw bits for `fixed`, no
float anywhere. An out-of-carrier literal refuses by the rule's name. An
`int` cell spans the whole signed 64-bit carrier and is compared, copied, and
computed as a raw `long` (a bitboard's bit 63 is an ordinary value); the few
readers that need a continuous quantity from an `int` cell (a symmetry node, a
dynamics target, a body-reference key) lift it through
`StateReader.LiftSaturating`, clamping at `FixedQ4816`'s integer band
rather than faulting.

Ordering is declaration order, on both sides: a later rule's copy operand reads
an earlier rule's same-tick write exactly as a later gate does. A rule firing is
atomic: its effects run in order in one journal scope, a later effect reads an
earlier one's write, and the first refusal rewinds the whole firing as one
counted refusal naming the effect. An effect that leaves the arena is queued
during the scope and preflighted, in order, before the scope commits. A document
row (a placement or HUD row) is transactional: the firing's rows are prepared as
one unit before the commit, a refusal there rewinds the firing, and the unit
installs after the commit as one mutation (a `Batch` when there are several). A
cue, pose, body motion, or `save` is delivered after the commit instead; a
delivery that refuses is one counted refusal that undoes nothing. The
state and language decisions (D4)
record why.

An explicit `transaction` is a savepoint inside the firing, with an optional
`onFailure` branch. A refusal inside it rewinds only the savepoint, `onFailure`
runs in the firing's own scope, and later siblings continue; with no
`onFailure`, or when `onFailure` or a later sibling refuses, the whole firing
rewinds. Both branches accept at most 256 steps and may
combine state cells, draw generation, HUD/placement mutations, poses, cues, body
effects, and field paints. Branches use ordinary `ActionEffect`
records, including text writes and expression-sourced history pushes. The
compiler rejects nested transactions.
`removeStateCell` lets the same transaction retire keyed membership cleanly.
An unresolved destination key refuses a write, schedule or remove inside a
transaction, even when the pointer spells a valid cell name no arena row holds.
Pool claim, pair claim and iteration bodies retain this strict behavior.

An `if` effect branches its own `then`/`else` effect lists on a predicate — the
same grammar a gate compiles. Both branches read the frame at the `if`'s own
position, so an earlier same-firing write is visible to the condition exactly
as a later effect's own operand would see it. A condition that cannot
evaluate runs neither branch and is reported the same way a failing top-level
effect is; its refusal rewinds the enclosing scope. A false condition with no
branch left to run is not a failure.
Each branch effect is its own boundary, on the same terms as a top-level
effect or, inside a `transaction`, any other step — a branch is not itself a
transaction. An `if` may sit inside a `transaction`; a `transaction` may sit
inside an `if` only when that `if` is not itself inside one, since
transactions never nest either way. `if` has no
body-scope meaning and refuses by name in a kit's per-body actions, whose
compiled instruction stream carries no branch of its own.

`emitCue` publishes a stable dotted token of at most 64 ASCII characters, an
optional payload of at most 256 UTF-16 code units, an optional body association,
and the simulation tick. An `audio.cues` row may bind either a published engine
event or a token emitted by one of the same document's rules. The desktop
composition root forwards the name and body position to that table; other
consumers may observe the presentation-neutral token.
Body effects accept literal or dynamically bound body keys and use the same
fixed-point instruction path as authored body actions. `paintField` clips a
sphere to the lattice, clamps every result to the field envelope, and caps its
radius at eight cells, bounding one firing to at most 4,913 candidate visits.

Rule execution admits at most 256 top-level effects per rule/interaction and
statically derived heuristic work units per tick, admitted in time against the tick's rule budget
(`WorldRuleTimePricing`: each device's `RuleCostCalibration`, the slowest device held to
`simulation.rulePercent` of the tick). There is no separate
ordinary-rule count ceiling. A line has three parts: setup, paid once per sweep;
check, paid once per evaluation whether or not the gate holds; and firing, paid
once per evaluation whose effects run. The cost includes gate/expression
operands, keyed scans, the `forEach` key snapshot, mutation rebuild weights,
nested transaction preflight, the insertion sort a reordering transform runs,
field-paint candidate visits, and flock-affinity expressions for every body's
worst-case simultaneous initial sample. A bound is a number, an operation nothing
prices, or an overflow; the last two survive every sum and product, fit no
ceiling, and are refused by what they are rather than admitted as a number.
Validation refuses a document above the aggregate ceiling, naming the three
costliest lines with their multipliers; `world.budget` prints the current rule,
interaction, evaluation-slot, and work-unit totals, and `world.budget.rules
[top]` lists every rule's and interaction's line—multiplier, setup, check,
firing, total, and the cell its firing effects price exclusively under—costliest
first, so the total is traceable to the rows that make it up. All candidate
checks sum even when firing effects are mutually exclusive. A `forEach` line's
multiplier is its row's capacity: a row left at the default room prices at 128
cells, a registry-sized row authors the capacity it needs. A rule's
`maxFirings` ends its sweep once that many bindings have fired, and its firings,
and the writes they count against exclusive cells, are priced at that number
(`firings=` on its `world.budget.rules` line); the debug world's batched Go
reads and its one-piece chess moves author it at what their gates already
admit. Interaction `range`
is an exact JSON decimal lowered directly to fixed point, with no binary32 round
trip. A distance interaction's setup gathers both carrier sets (a scan of each
tag row and a sort of its carriers) and tests every left against every right;
a carrier set is no larger than its tag row or the population. Its `neighbours`
(1..64) evaluates at most that many right carriers per left carrier—the nearest
first, ties by the lower body index—so the limit bounds the evaluations and adds
the selection it makes, and never removes a distance test.
`world.budget.rules --why <interaction>` prints those terms.

The portable costing brief
defines the proposed replacement. Its cycle schedule remains uncalibrated.
`WorldCostReport` exposes heuristic totals separately and reports unresolved
cycle bounds, including search work; it cannot yet certify an abstract
deadline. Its resource dimensions independently report the arena layout,
declaration visibility, and retained compiled-key bytes admitted under the
64 MiB arena ceiling, plus row, topology, body, cell-slot, vector, lane, and
draw-mask counts. The journal figure is its configured allowance, not allocated
memory. Scratch retention, a crossing effect's possible journal overrun,
runtime collections, compiled programs, fields, and host services remain
explicitly outside a total-memory bound. The ceilings above remain the current
validator policy.

Live effect failures are bounded diagnostics, not a Level-rule log flood.
`world.rule.failures` reports one fixed counter per refusal category plus its
latest tick, rule, effect, and concrete reason; stderr narrates only the first
occurrence of each category. To see WHY one rule did what it did,
`world.rule.trace <rule> [evaluations]` arms a capture of its next evaluations
(at most 256); after `world.wait`, `world.rule.trace` prints one line per
evaluation—the tick, the `forEach` key, every local's value, every gate
conjunct with the two values it compared and its verdict, whether the gate
held (and whether an edge rule was already held), and each effect's spelling,
computed value, and outcome: applied, refused with the reason, emitted, or
skipped because the write could not move its destination. The capture is an
observer—a traced run hashes identically to an untraced one—and
`world.rule.trace off` disarms it. With `replay.verify` to reach the tick, this
is the breakpoint. `world.rule.hazards` lists what the rules' document order
decides silently: an earlier rule reading a cell a later rule writes (it sees
the previous tick's value), and two rules writing one cell in a tick with a
set among them (the later wins, or a set discards an earlier add); a pair whose
gates pin one cell to disjoint ranges never fires together and is not listed.

The high-frequency `UpsertStateCell` path validates only the addressed mutable
cell and installs only value-derived state. Declaration-shape mutations retain
whole-document validation and rebuild the compiled rule/input/field surfaces;
a value-only rule, field scalar, or console write does not pay those
unrelated rebuild costs.

See `WorldRule`'s own remarks in `WorldRules.cs` for the edge-with-a-moving-
threshold reasoning in full.

The section is optional deliberately: a new REQUIRED section would refuse every
existing document at boot for declaring nothing. Authoring a rule is an ordinary
mutation (`UpsertWorldRule`/`RemoveWorldRule`, `Mutate`/`section:rules`); a
rule's own EFFECTS act as `Principal.World`, which the server's admission
predicate exempts STRUCTURALLY—the same standing a per-body `ActionEffect`
always had.

### Keyed belief rows and flock affinities

A flock profile can prefer particular neighbors without assigning one universal
friendship score. `cohesionAffinity` weights neighbors in the attraction centroid;
`alignmentAffinity` independently weights their headings. For example, add this
optional field to a kit producer's `flock` profile to follow whichever neighbor
the observer itself has come to trust in specifically (see "Keyed belief rows
and evidence dedup" above—`$pair:left:<bodyRefB>` reads the `left` observer's
own trust in the neighbor `<bodyRefB>` names, not one shared value per
observer):

```json
{
  "alignmentAffinity": {
    "instructions": [{ "op": "Operand", "name": "boneHolderTrust", "key": "$pair:left:cell:boneHolder:0" }]
  }
}
```

Expressions may combine Fixed state cells, reductions, and symmetry with
ordinary postfix arithmetic. `left` is the observer and `right` the sampled
neighbor; state keys use `$left`/`$right`. `each` is unavailable.
Movement-dependent world facts are refused so every body
reads the same state image during a movement pass.

Absent expressions give uniform weight one. Each result clamps to [0,1], with
arithmetic failure reading zero. Negative affection therefore means no cohesion
in this example, not repulsion. Authors can use arithmetic to remap a dimension,
or multiply by `Confidence` when unknown individuals should have no influence.
The expressions refresh with `updateSeconds` and keep the ordinary perception
limits: they neither grant omniscient sensing nor enlarge the inspected sample.
Zero affinity does not disable separation. These are relative mean weights;
the profile's outer `cohesion` and `alignment` still set each term's strength.
`world.flock` echoes the expressions and counters, and `world.budget` includes
their conservative cost in the shared rule budget (`WorldRuleTimePricing`).
Runtime sampling and checkpoint semantics live in the
[server reference](../Puck.World.Server/README.md#local-flock-steering).

### Crowd scale policies

The engine admits at most 4096 bodies. A kit's optional `autonomy` row gives
locally simulated non-human bodies independent `motionSeconds` and
`steeringSeconds` cadences (0..1 seconds; zero means every authority tick).
Bodies are deterministically phased and integrate the complete elapsed
engine-tick duration when due. A cadence need not be a whole number of
authority ticks: a body refreshes on the first tick at or past each slot of its
own cadence grid, so it refreshes at the authored rate on average, and each
refresh advances by the exact share of a second it covered. Human bodies, live sources, tapes, and pending
external input remain full-rate. `bodyContact: solid` requires full-rate motion;
large crowds that batch motion use the default `overlap` contact mode.

### A producer stands down: holds and possession

A body's producer (whatever its target source: a curve, a navigated route, a
designated register, a sensed target or a flock) stands down for a set of
reasons, `BodyProducerStandDown`, and runs again once none holds:

| Reason | Set by | Cleared by |
|---|---|---|
| `held` | a rule's `holdProducer(key: <body>)` | a rule's `releaseProducer(key: <body>)` |
| `possessed` | a participant whose control set names the body (`body.engage body:<n>`) and who holds Drive over it (`world.grant seatN drive body:<n>`) | the route dissolving (`body.disengage`) or the Drive grant going |

While its producer stands down the body stages the inert intent, as a body
naming no producer does, and coasts to rest under its motion program unless a
possessing participant drives it; its route, curve station and flock seed are
cleared, and a possessed body moves at the full rate. When the producer runs
again it starts from where the body stands, as selecting a producer does: a
curve follower joins its curve at the station nearest the body, a navigated body
routes again to its register's goal, a flock seeds again. A rule reads the
reasons with `producer(<bodyRef>, held|possessed|down)` (`$producer:`): a
schedule skips a possessed body with `producer(each, possessed) == 0`, and a
crossing holds and releases a vehicle on any route (the standard's
`vehicleCrossings`). Possession is settled at the end of each tick, after the
rules, so a rule reads it from the tick after the route reaches the body; a hold
is read from the firing that delivers it. Both reasons are part of the body's
checkpointed producer state, so a replay reproduces them. `holdProducer` and
`releaseProducer` are world-rule effects and refuse in a kit.

### Body scale

`bodies.scale` names a `state.body` Counter register (declared with a `range`
envelope whose `minimum` is strictly positive and whose `maximum` is no greater
than `authoring.maxPlacementScale`—the register's own envelope is the world's
declared scale envelope, and the render capacity probe's worst case must cover
the largest live body—refused by name otherwise) carrying each body's live
scale multiplier: absent (the default) leaves every body's
`Server.WorldBody.Scale` at `1` forever, at no per-tick cost. The register's
`initial` is the size a body is born at, and the envelope is the only place the
range is authored (`worlds/standard/size.puck` declares `size`, a tenth to one).

The register is the body's own state, so a body's size goes where the body
goes. A rule's `setBodyState` writes it; a crossing through a portal pair of
two sizes (`WorldFrameIsometry.TryScale`, in place in one world) multiplies it
by the pair's exact scale and refuses, by name, a size outside the envelope
before anything moves; a mapped crossing to another world carries it with the
body, so a destination declaring the same register under the same name lands
the traveller at the size it left in, clamped to the destination's own
envelope; a checkpoint restores it with the arena and a replay moves it at the
same tick. A pair of two sizes between two worlds is refused by name, since a
transfer carries the register unchanged and cannot apply the pair's scale to
it. A `Region` interaction (or a rule gated on the body's own position) that
writes the register writes only when the size changes: edge-triggered, one
write per entry, or level-triggered behind a gate that the register differs
from what it would write, as the standard's size field does
(`worlds/standard/size-field.puck`: a body's size is a function of its
progress along a path, `start * power(end / start, t)`, written every tick it
moves).

Growth is held to the room about the body. A tick's resync
(`WorldBody.SetScaleWithinClearance`) admits a larger size only where the
grown body, lifted 1/32 m clear of its floor, takes no push down its own up
and no more than 1/64 m of push in all from the static contact field; past
that it takes the largest size it fits (four halvings between the size it
holds and the size asked) and writes that size back into the register, so
the register, the collider and every observer agree. A body asked to grow
under a ceiling therefore stays small and grows on once it walks clear, never
pressed into its floor or thrown by the contact solve. Shrinking is always
admitted, and a crossing's resync takes the pair's size whole.

`WorldPopulation.SyncBodyCells` resyncs the `Scale` of each body whose
register was touched, at every state transaction's commit and once a tick after
the world rules (the last writer of a register in a tick), and every active
body's at the same `Install`/admission choke points
`WorldGrants.SyncState` resyncs its own drive gates at, after
`RestoreCheckpoint` (which rebuilds every body at the constructed default), when
a crossing lands a body, and right after an in-place crossing wrote it, so a
reused population slot—or a body a checkpoint restore or transfer just minted
fresh—never inherits a previous occupant's value nor sits at the unscaled
default the register itself disagrees with. `Scale` multiplies the body's
collider volumes (about its own root—contact resolution and hold probes/
standoff/reach alike), its resolved move speed and turn rate, a hold's own
gravity fall/rise magnitudes and its own vertical-channel envelope (including
a medium's idle/settle target), a wall
hold's travel speed, and a pull's own rate (`WorldBody.Hold.cs`)—so a shrunk body settles onto and
depenetrates from the ground at a proportionally gentler rate too, rather than
free-falling one tick of full-scale gravity into a collider whose own skin
margin it can no longer absorb—and, client-side, reading the same register
through the snapshot's body state (the `$bodyState:<register>` presentation row),
its composed render scale (`Client.WorldBodyStampCensus.ResolveStamp`)
and the seat chase camera's orbit distance and look-at height
(`Client.WorldFramePresenter.ResolveCamera`, scaled about the body's own root
so a shrunk body stays framed instead of shrinking to a speck on screen).
`body.where`'s `scale=` echo is the read-back. `WorldLook.Scale` is a
different, presentation-only per-look constant layered on top (appearance
only; it never touches collision or motion tuning)—the two multiply
together, never one standing in for the other.

Body-vs-body contact resolution (`WorldPopulation.ResolveDynamicContacts`),
overlap/collision events (`WorldEventFeed`), the cross-boundary continuum
trajectory (`WorldBody.ApplyContinuumTrajectory`), the adjacency sweep's LOCAL
side (`WorldAdjacencyContactField`), and the self-collision sweep
(`WorldBody.Step.cs`'s `ResolveProgramContacts`) all read each body's own
live-scaled collider volumes now (`WorldBody.ScaledColliderVolumes`), so a
shrunk body's contact with another body agrees with its contact with the
world. Only the adjacency sweep's REMOTE side (a neighbour authority's own
entities) still reads an unscaled collider—no delivered snapshot carries a
remote entity's live Scale on the wire yet.

A rigid facet (`Rigid` below) scales with the body too: mass ∝ `Scale`³
against the authored mass at scale 1 (so a bigger body of the same material is
heavier by its volume ratio), inertia ∝ `Scale`⁵, and the derived bounding
radius/centre of mass ∝ `Scale`—`Server.WorldBody.ScaleRigid` derives this
once per read from the compiled facet rather than re-deriving mass properties
from the collider every tick. Restitution, friction, rolling friction, and
both damping rates are dimensionless coefficients, unaffected by `Scale`. The
grounded rest-hold window's LINEAR speed threshold scales with the body (a
spatial rate, like a hold's own travel speed); its ANGULAR threshold does not
(a rotational rate carries no length dimension). `body.where` echoes a rigid
body's centre of mass as `com=`—see `Rigid` below.

`collision.gridCellSize` (default 0, else within
`[WorldCollision.MinGridCellSize, WorldCollision.MaxGridCellSize]`) is the
world-space cell edge of the distance grid the solid field bakes its program
into, so a query far from every surface reads a corner bound instead of
marching the program; 0 bakes no grid. Meaningful only when a requirement
selects field contact.

`collision.events` bounds overlap-event sensing without changing physical world
contact. `candidateBudget` limits inspected box-overlapping broadphase candidates per body,
`maxPairsPerBody` limits retained degree, and `beginBudget` limits new pairs per
tick. Established relationships are considered first. Setting
`maxPairsPerBody` to zero disables body-pair begin/end events. A pair is sensed
only when one of its bodies is listened: named by an observe grant that carries
an event budget, or every body under such a grant over the wildcard
(`WorldEventListeners`). A crowd no grant observes costs collision sensing
nothing.

`collision.bodyContacts` independently bounds body-to-body contact between
two `solid` kits and tunes the rigid solver. Its `candidateBudget` caps inspected
box-overlapping sweep pairs per body (default 32, maximum 256); `maxPairsPerBody`
caps the contacts incident to one body per tick (default 8, maximum 16) and sizes
the rigid contact registry, since a rigid body carries at most that many body
contacts plus its surface contact. Saturation omits later stable-index pairs, so
even a fully coincident 4096-body stadium has linear, authored work rather than an
accidental all-pairs frame. `rigidSubstepCeiling` (default 8, maximum 32) is the
rigid solver's substeps a tick; the contact softness is formed at that substep
width. `contactHertz`, `contactDampingRatio` and `contactSpeed` author its spring
frequency in hertz, dimensionless damping ratio and maximum push-out speed in
metres per second. All are non-negative, with neutral zero defaults; the standard
package chooses 30 Hz, 10 and 3 m/s. Frequency is clamped to one eighth of the
substep rate. A live retune rebuilds the solver's coefficients.
`rigidSubstepTravelFraction` (default 0.5, strictly positive) is the
fraction of a body's bounding radius its solved motion may depart from its
predicted motion before a guard sweep re-certifies it, floored by
`rigidSubstepMinimumTravel` (default 0.001 world units, strictly positive).
`rigidRestSpeed` (default 0.05, non-negative) and `rigidRestHoldSeconds` (default
0.25, non-negative) are the threshold and hold window that decide when a
supported rigid body's `Resting` fact latches; the threshold reads the speed of
the body's fastest point, its linear speed plus its angular speed times its
bounding radius, and scales with each body's own live `Scale` (see "Body scale"
above). `rigidPairRestitutionSpeed` (default 0.05, non-negative) is the closing
speed below which a rigid contact restitutes at zero rather than its pair's
coefficient, so bodies at rest never micro-bounce. See the
[server reference](../Puck.World.Server/README.md#rigid-dynamics-worldbodyrigidcs-worldpopulationrigidcs).

### Kit and look selected by a body's register

`kits.assignment` and `looks.assignment` each take an optional `select`, a list
of selectors (`WorldRowSelector`) keyed by `name`: `bodyState` names a
`state.body` Counter, and `cases` maps a whole-number register value to a kit or
look row (`{ value: 0, row: "pilot" }`). The selectors are read in order
(`WorldRowSelector.Match`), and the first whose register holds a value one of its
cases names picks the look the body wears, or the kit it runs, outranking the
sequence and, for a local seat, the seat kit; a body no selector picks for (a
fraction included) keeps what the sequence gives it. Because selectors are keyed
rows, a document importing another refines one of its selectors by name (the
debug world's `noclip.puck` refines `suit.puck`'s `form` selector to read its
`form` register) and adds its own beside them (the player module's companion roster dresses a
companion by its `companionKind` register, `worlds/standard/companion-roster.puck`).
The validator also refuses a selector with no name or a repeated one. A register is declared document-wide, so every
body holds it at its `initial`, props and pieces included: a case naming the
`initial` value would select every body, so a selector names only the values that
deviate (the default character's `suit` is born 1, the mech suit, and selects
only the other values, 0 among them for its unsuited form); a body
at the initial value keeps its sequence or seat kit and look. The
validator refuses, by name, a `bodyState` `state.body` does not declare, a Timer
register, an empty or repeated case value, a case value equal to the register's
`initial`, and a case row naming no kit or look.

The register is the body's own state, so the choice is the body's and goes
where the body goes. A kit action's `setState` and a world rule's
`setBodyState(key, state, value | expression)` write it (the rule effect
settles through the register's envelope inside the firing's journal scope, and
a kit refuses it by name, since a kit writes its own registers with
`setState`); a replay and `puck test --reproduce` move the choice at the same
tick. `WorldPopulation.SyncBodySelections` resolves it at the same choke points
as `bodies.scale`, once a tick after the world rules, and when a crossing
lands; a body whose kit moves recompiles it in place (pose, velocity and every
register kept), and a moved kit or look bumps the population revision, so the
client rebuilds and re-latches the body's stamp. A checkpoint carries the
register, not the selection, and the restore resolves it again. A mapped
crossing carries every register by name, so a destination declaring the same
register selects by the carried value before the traveller first advances
there, anonymous seats included. A look never changes a kit: a collider change
is the kit assignment's own mapping, authored beside the look's. `world.assign`
replaces the sequence and rows and keeps the authored `select`;
`world.population` echoes each assignment's selector and `world.looks` the
bodies each look holds. The debug world's suit toggle
(`worlds/debug/suit.puck`) selects both by a `suit` register, which the garden
and the night field declare too. The toggle is one rule over every player's
body (`forEach: $players`, `WorldPlayerIteration`), so a second seat or an
admitted visitor flips its own register with no further rule.

### Body sleep

`bodies.sleepAfterSeconds` (seconds that land on a whole engine tick, a multiple
of 1/800 s; 0, the default, never sleeps) is the idle floor a non-seat, non-rigid body clears before its motion
program and contact solve stop running. See the
[server reference](../Puck.World.Server/README.md) for the mechanism and its
wake conditions.

### Rigid dynamics (`WorldRigid.cs`)

A kit's optional `rigid` facet (`WorldRigid`: `mass`, `restitution`,
`friction`, `rollingResistance`, `linearDamping`, `angularDamping`) hands its
bodies to the rigid solver instead of a locomotion motion program—a passive
physical entity such as a billiard ball, a bowling pin, or a chess piece.
Rigid is a kit FACET, never a second body kind: any kit may carry it, and the
facet's presence alone is the switch.
`mass` is required and strictly positive; `restitution` lies in `[0, 1]`;
`friction` is a Coulomb coefficient at a contact point (non-negative, not
bounded by 1)—the SAME meaning against the static world and, as the pair's
average, against another rigid body; `rollingResistance` is a non-negative
lever in metres at scale one (each contact point resists rolling with a torque
of at most the lever times its normal force, and uses the lever as the patch
radius for torsional resistance about the contact normal); `linearDamping`/`angularDamping`
are non-negative per-second decay RATES (applied as `1 - rate·dt`, never a
flat per-tick fraction, so the same authored value decays identically at any
simulation rate). A rigid kit REQUIRES `collider` with one sphere, capsule,
box or ellipsoid volume (a single primitive from `fromCreation` is admitted) and
`bodyContact: solid` (a rigid body that never depenetrates is inert). Mass and
inertia derive from the collider's own shape and the authored mass through
`Puck.Maths.FixedMassProperties`—density and the inertia tensor are never
authored directly, matching the engine's derived-limits convention. The
validator also proves the authored coefficients and the collider-derived
room-scale mass/inertia fit the engine's fixed-point placements; values that
would quantize to zero, saturate, or overflow are refused before world boot.
A rigid body's transfer across worlds is refused by name, and a carrier
holding one refuses its own transfer rather than dropping what it holds. See
the
[server reference](../Puck.World.Server/README.md#rigid-dynamics-worldbodyrigidcs-worldpopulationrigidcs)
for integration, contact, checkpoint/hash coverage, and the transfer refusal
mechanism.

A kit's optional `carry` facet (`WorldCarry.cs`: `offset`,
`maxCarryFraction` default 1, `maxReach`) is a distinct facet
from `rigid`—presence lets a body pick up another one via
`body.carry`/`body.release` and a rule's `carryBody`/`releaseCarried`. `offset`
is the full-scale carry point in the carrier's own body-local axes and scales
with the carrier's live `Scale`; `maxCarryFraction` scales the carrier's own
mass (`WorldKit.OwnMass`: its rigid facet's mass, or a locomotion kit's
`inertialMass`, which `WorldKit.Mass`, gravitational, is not) into the
carry-mass ceiling `WorldBody.TryBeginCarry` compares a candidate's own
live-scaled `CarriedMass` against (a rigid body's mass, a walker's kit's
`inertialMass`, zero by default); `maxReach` bounds the carrier-to-target
distance the same call admits. All must fit the engine's fixed-point
representation (including the derived mass product); `maxReach` is strictly
positive after fixed-point compilation, and `inertialMass` and
`maxCarryFraction` are non-negative. A rigid kit authors no `inertialMass`. See the
[server reference](../Puck.World.Server/README.md#carry-as-attachment-worldbodycarrycs-worldpopulationcarrycs)
for the attachment mechanics.

### Tether (`WorldTether.cs`)

A kit's optional `tether` facet (`WorldTether` → `FixedWorldTether`) is a
further distinct facet from `rigid`/`carry`, presence-is-the-switch on the
same terms: it admits the kit's bodies to `body.attach`/`body.detach`/
`body.reel`, an aimed distance-cap rope a body throws along its own facing
and reels (`Puck.Physics.IContactField.TryNearestSurfaceAlongDirection`,
`Puck.Physics.FixedTetherConstraint`). Absent, those three channels refuse by
name for every body wearing the kit. `maxAnchorDistance` (non-negative) is
the aim ceiling—also the tether's rope length at attach, clamped to the
resolved anchor's actual distance; `aimHalfAngleDegrees` (`[0, 180]`) is the
aim-assist cone half-angle; `lengthRate` (non-negative) is the held reel
channel's world-units-per-second rate; `minLength` (non-negative) is the
reel-in floor; `releaseVelocityScale` (non-negative, default 1) scales the
body's velocity at the instant of detach. `attachChannel`/`detachChannel`/
`reelChannel` each name a declared composition channel (validated when
authored; a null lane is simply unreachable). `modeState` optionally names a
declared `state.body`/`state.identity` Counter slot the facet writes `1`
while attached and `0` otherwise—resolved to an ordinal at kit compile
time (never a runtime name scan), so the camera program's `select` op can key
off it like any other `state.<row>` value. A body's attach state is
`m_tether is not null` (`WorldBody.Tether.cs`)—there is no separate mode
enum. Read back with `body.tether` (per body: `[body.tether: body:<n>
attached=<yes|no> anchor=(x, y, z) rope=<length|n/a>]`) and per kit with
`world.kits` (`tether=none` for a kit that carries no rope). Surface holds
are not authored here—they are a kit's own `motion.holds` list.

## The `probes` section—probe and binding rows

`probes` is a list of `WorldProbe` rows (`WorldProbes.cs`): an `id`, a
registered `kind`, a `rateHz` ceiling (1..240), exactly one of `inputs` (the
kind's sockets by name, each bound to a `WorldFrameSource`) or a recorded
`track` document path, an opaque `config`, and the row's own `bindings`
(`WorldProbeBinding`—`axis`, `parameter`, or `control`, each naming one of the
enclosing probe's channels). A kind is checked against the registered vocabulary at load
(`WorldProbeVocabularyHook.IsRegisteredProbeKind`, a required hook installed
the same way `WorldPostProcessVocabularyHook`'s package check is); a channel
name is not—the manifest behind that hook is not reachable here, so a
binding's `channel` is checked only for presence, and by name once a kind's own
manifest is consulted at boot. An `axis` binding's `source` mints the bindable
input source `probe.<source>` (`Puck.Input.InputSources.Probe.Axis`); a
`parameter` binding's `target` is either a `post` pass's config field, naming
one of the document's own `views.post` rows, or another declared `probe` row's
config field; a
`control` binding's `control` field must name a
`WorldCameraControls` member. Like `music`, the section is
boot-authored only—no `WorldMutation` kind targets it and `world.row.set
probes` refuses by name enumerating siblings—though it does carry its own
`WorldSection.Probes` grant subject for a section-scoped hold.

## The `dynamics` section—the second-order personality table

`DynamicsRow` (`Puck.State/DynamicsRow.cs`): named `{name, f, zeta, r}` rows—the
t3ssel8r-style pole-matched second-order response every follower consumer
(a look's root/part followers, a camera boom, a grounded kit's planar
shaping, a `state` cell's eased read) names by `name` rather than authoring
inline. `f` (Hz, positive), `zeta` (damping ratio, non-negative), and `r`
(initial response) are validated against `Puck.State`'s `DynamicsLimits` ceilings
(`MaxFrequencyHz`, `MaxDamping`, `MinResponse`/`MaxResponse`). The section is
optional and every reference is nullable, so an unauthored world is
unchanged; every reference resolves through `Puck.State`'s `StateRows.FindDynamics`
and refuses a dangling name, and removing a still-referenced row is refused
naming the referrer. `DynamicsRow.Compiled` caches the row's
`Puck.Maths.SecondOrderDynamics` derivation per row instance
(`ConditionalWeakTable`) for the HUD's per-frame eased read; every other
consumer compiles its own follower from the same authored triple. Authored
with `world.row.set dynamics <row-json>` / `world.row.remove dynamics <name>`;
read back with `world.dynamics` (`Puck.World.Console`), which reports the
derived decay/oscillation/k3 constants through the identical fixed-point
derivation the simulation uses, plus a live reference count.

## The `curves` section—the engine's one curve system

`WorldCurveRow` (`WorldCurves.cs`): named rows, each authored in exactly one
of two forms and compiled to one form, `Puck.Maths.CompiledCurvatureSpline`:
three-dimensional cubic-Bézier segments in fixed point with an arc-length table
along the three-dimensional curve. Every consumer samples that one form through
its one sampler. The validator refuses a row with both forms or neither, by
name.

- **`knots`**, `{name, closed, knots}`: the curvature-first form for roads. An
  author declares intent per knot (position, tangent direction, signed
  curvature); `WorldCurveRow.Compiled` derives the cubic-Bézier tangent lengths
  that reproduce it exactly, via `Puck.Maths.CurvatureSpline.Compile` (Steven
  Wittens' curvature-continuous construction), so no control-point document
  shape ever ships. The elevation passes through every knot at one grade on
  both sides, so a climb has no kink at its knots, and a level stretch stays
  level (`CurvatureSpline.Compile` states the grade rule).
- **`points`**, `{name, closed, points, alpha}`: positions the curve passes
  through, compiled by `CurvatureSpline.CompileThroughPoints` as a centripetal
  Catmull-Rom spline (`alpha` 0.5 when omitted; 0 uniform, 1 chordal). No
  curvature solve runs, so the compile is cheap. At least two points (three
  closed), at most `WorldCurves.MaxKnots`, consecutive points at least
  `CurvatureSpline.MinChordLength` apart; a `knots` row authors no `alpha`.

A knot's optional `incomingCurvature` is the
curvature the segment arriving there reaches, so an arc can end into a
straight with its tangent continuous and its curvature jumping. A segment
whose end curvatures are both zero and whose tangents point along its chord
within one yaw raw (`CurvatureSpline.StraightHeadingToleranceRaw`) compiles
to the exact line, so a straight at a heading of π or ±π/2, which no Q16 yaw
holds exactly, compiles. Knot `tangentYaw`/`curvature` are validated against
`CurvatureSpline`'s own ceilings (`MaxCurvature`, `MaxCoordinate`), the ONE
source both the document validator and the compiled primitive read; row/knot
counts are validated against `WorldCurves`' own (`MaxKnots`, `MaxRows`). The
section is optional and every reference is nullable, so an unauthored world is
unchanged; every reference resolves through `WorldDefinitionRows.FindCurve`
and refuses a dangling name, and removing a still-referenced row is refused
naming the referrer. `WorldCurveRow.Compiled` caches the row's derivation per
row instance and shares it by shape across rows and instances—the same
derivation `WorldDefinitionValidator` runs at the door as its own last
compile-refusal gate, so a validated row always compiles again for free. Across
processes the compiled spline is a derived product (`DerivedBytes`), keyed by
the shape's fixed-point inputs and the code that compiles and encodes it, so a
process that validates or boots a curve an earlier one compiled reads it back;
`world.boot.curve-compiles` counts only the compiles that ran.
Authored with `world.row.set curves <row-json>` /
`world.row.remove curves <name>`; read back with `world.curves`
(`Puck.World.Console`), which reports every row's form and authored count (a
`points` row's alpha and points too), its compiled segment count and total arc
length, and a live reference count split by camera/follow consumer. Consumers,
all sampling the one compiled form: a camera program's `path` op (dollies the
eye/pivot along the curve by arc-length fraction, `Puck.World.Client`'s
`WorldCameraRigCompiler`), a body-motion program's `curve` target source
(`Puck.Physics.Motion.BodyTargetSource.CurveFollow`, `Puck.World.Server`'s
arc advance along the three-dimensional curve over the engine ticks each
producer step covers), a rig's `curve:<row>` wave (`WorldGaitDrivers`), and a
rule's `curvePoint`, `curveDirection`, `curveLength` and `curveStation` reads
(`WorldCurveOperand`). A follower joins its curve at the station nearest where
it stands in three dimensions when its producer is selected
(`CompiledCurvatureSpline.NearestStationRaw`), so bodies placed along one curve
keep their spacing.

## The `bodyMotionPrograms` section—operations and their parameters

A body-motion program (`BodyMotionProgram`) names the closed operations a kit
runs each tick, and carries the parameters of those operations beside them:
behaviour is authored as an operation or an operation's parameter on the
program, never as a switch on the kit. `target` parameterizes
`SenseNearestInCone`; `planarTarget` (`BodyPlanarTarget`: `strafe`,
`backward`, each a fraction of the move speed in `[0, 1]`, default 1)
parameterizes `ComputePlanarTargetVelocity`, which decomposes the commanded
target against the heading `ResolveYawAttitudeAndPlanarFrame` resolves and
scales its lateral part by `strafe` and a part opposing the heading by
`backward`. A camera-framed strafe seat, whose heading follows the camera,
therefore strafes and backpedals slower than it runs. The validator refuses a
value outside `[0, 1]` by its path, and compilation refuses `planarTarget` on a
program that does not select both operations (`ParameterUnknown`).
`body.motion [body]` echoes the program a body runs and its `planarTarget`.

## The `navigation` section—bounded routes over world truth

`navigation.domains` declares finite named grids consumed by a body-motion
program whose target source is `{ "$type": "navigated", "domain": "…",
"register": "…" }`. The register remains the authority-checked destination;
navigation only replaces the direct bearing with deterministic intermediate
waypoints. While the register is empty or cleared (`designate(kind: Clear)`),
or no route reaches it, the body holds still; a target source that states
`"fallback": "Roam"` (also on `designated`) roams by its kit's roam scalars
instead, and only such a producer may author them. `surface` domains sample ground from the world's SDF, enforce step
and slope limits, and bake both vertical capsule clearance and swept clearance
between adjacent cells from `maxStepHeight` above the foot up to the head. `volume` domains are collision-free 3D grids for
airborne or otherwise unconstrained actors. `medium` domains are 3D grids that
also name a `state.world` lattice row carrying `lattice.medium`; their solid
edges are baked, while whole-agent node and edge containment are re-read from
the live field so draining or moving fluid invalidates a cached route. A
medium agent's diameter may not exceed its field lattice cell size, keeping
that conservative neighboring-voxel clearance proof bounded.

A domain's extent is authored (`origin`, `width`, `depth`, and a surface's
`probeUp`/`probeDown` or a volume's `layers`) or named: `region` names a static
placement whose box region is the domain, so a place and the ground its walkers
route over are one box.
The region's floor plan grown by `margin` on every side gives the corner and
the cell counts, a surface searches its ground over the region's height (the
baseline at its centre, the band its half height above and below), and a
volume fills that height with layers. The region must be an unturned box on
the domain's cell grid, and the domain authors none of the extent it derives.
`WorldNavigationDomains.Of` resolves every domain, and every reader of an
extent reads it there. A `maxExpandedNodes` of zero searches every cell in one
route. The standard's `placeDomain` (`worlds/standard/domains.puck`) writes one;
the city's districts are each a `placeDomain` over their place.

All coordinates and tuning quantize once to `FixedQ4816`. A stable A* order
breaks equal costs by estimated cost and then node ordinal. `connectivity`
chooses 6, 18, or 26 neighbours for volume/medium domains; diagonal edges
cannot cut a blocked axis corner. `maxExpandedNodes` and `maxPathNodes` are
hard per-search/per-route limits, under global ceilings of 16 domains, 65,536
cells per domain, 262,144 cells per world, and 1,024 retained waypoints per
body. Route arrays allocate lazily only for bodies that actually navigate.
Validation also refuses a producer that stops outside `arrivalDistance`, has
no forward drive, or lacks the vertical channel/gain/consumer required by a
volume or medium route.
`world.navigation` reports compiled clear cells and budgets; `body.targets`
reports route status/waypoint/search work; `$nav:<bodyRef>:<hasPath|active|
arrived|unreachable|remaining>` exposes the same status to rules. A
designation that changes the register a body's navigated producer routes
toward (a rule's `designate`, `body.designate`) clears that body's route:
every facet reads 0 for the rest of the tick, `arrived` included, until the
producer reads the new goal on its next stage. A chain of Level rules
"at stop s and arrived, designate stop s+1" therefore advances one stop per
arrival, never round the whole loop in one tick. Navigation domains travel on presentation projections so a client seat program
can plan paths over the delivered world's geometry; authoritative AI producer
and motion-program declarations remain withheld.

## The `search` section—what the board would be

`search.jobs` declares jobs that judge hypothetical positions with the
document's own rules. A job names `tokens` (a keyed integer row whose values
are the cells of `board` its tokens stand on; a value that is no cell is a
token off the board, which the job leaves alone) and `board` (an integer board
over a discrete topology). Its `turn` and `verdict` slot rows derive from the
tabletop board binding anchoring `board` unless authored, and so does the
verdict value that accepts a candidate—the binding's `accept`, or 1 without
one.

`shapes` declares the candidate shapes the walk enumerates, ahead of token and
target/direction—absent or empty, the one default `relocate` shape with
`displace: true`, this section's original candidate: one own token relocating
to any other cell, evicting whatever stood there. The other shapes: `drop`
(a token whose value is off the board—see `tokens`'s remarks—enters any
cell no other token stands on), `jump` (`over`, a list of topology direction
names or the single-element list `["any"]` for every direction the topology
declares—the walked token steps two cells along one, over a token standing
on the intermediate cell, which leaves the board, onto an empty destination;
a direction with no such occupied intermediate, or whose destination is not
empty, is not a candidate. Past `maxHops` 1 (the default, this shape's
original single hop), one candidate chains 1..`maxHops` such hops as a single
move, never revisiting a cell of the chain and evicting nothing along the
way; the MonteCarlo method's own root-move decoder does not resolve a chained
candidate, so `maxHops` past 1 is refused with it), and `tandem` (`with`, a cell key of `tokens`—the
walked token relocates to the target and the named companion relocates by the
same lattice translation, `CompiledTopology.TryTranslation`: the axial step on
a grid, ring, hex, or box, provided its own destination is empty; a graph or
tiling has no translations and refuses the shape; no eviction of its own—the
minimal two-token primitive a castle's rook needs, not a general rule for every
companion's own reach). `relocate` with
`displace: false` leaves the standing token in place, so a judge rule that
reads two tokens sharing a cell decides the candidate itself. `promote`
(`codes`, an integer row keyed by the tokens; `to`, up to sixteen codes) relocates
the walked token onto any other cell, evicting what stood there, with its code
in `codes` changed to each offered value in turn—one candidate per (cell,
code); the judge decides where a code may change.

`relocate` with `moves` tries only the cells a token's move patterns reach
instead of every other cell. A pattern (`WorldSearchMove`) lists `offsets`
along the topology's own axes (`[dx, dz]` on a grid or ring, `[dq, dr]` on a
hex, `[dx, dz, dy]` on a box), each stepped up to `range` times (1, the
default, for a leaper; 0 to slide to the edge), a ray ending on the first cell
a token stands on, which it still reaches. `codes` limits a pattern to tokens
whose code in the shape's own `codes` row (an integer row keyed by the
tokens) is one of them, and `turn` to the turn slot's value; absent, a pattern
applies to every token or on every turn. A token no pattern applies to offers
no candidate. The patterns only narrow what the judge runs on, which decides
every move as before: a pattern that reaches more than the rules allow costs
judge runs, one that reaches less hides legal moves. Search charges for
preparing the reach bitset (`SearchShapePlan.MovePreparation`) separately from
testing it for each target. A graph or tiling has no translations and refuses
`moves`. The debug world's chess opponent authors one pattern set per piece
kind and side, so a one-ply reply judges a few dozen candidates where every
token on every cell was 2,048.

A job over piles names `zones` instead of `board`: ordered zones (`keysOf`
rows with `ordered`) over the token domain `tokens` names, whose ordinals are
the job's cells—a token's cell is the zone it stands in, `legal` masks and
`best.to` name zones, and the one shape is `transfer` (`selector`, `last` by
default or `first`: the end of its zone a token must stand at to move;
`insertFirst`, whether it lands first rather than last). Pile order is the
zones' own, so nothing but an end token ever moves and the judge reads the
pile a transfer landed on through the arena—`$reduce:count`, a key read,
`$reduce:arrangementRank`, a `$match` word—exactly as it reads the section.
A zone job authors `turn` and `verdict` itself (no board binding supplies
them), and paints no `reach`.

Outputs are ordinary rows the job writes when it finishes: `legal`, an integer
row keyed by the tokens receiving per token the mask of cells it may reach
(at most 64 cells or zones). `reach` and `counts` work for a board of any size:
`reach`, an integer board over the same topology as `board`, is painted with 1
at every cell the token `held` names (its ordinal in `tokens`) may reach and
its own empty value everywhere else—a value of `held` out of range paints
nothing—and `counts`, an integer row keyed by the tokens, receives per token
how many candidates it accepted. `reach` and `held` are authored together.

The job walks every (shape, token, target cell or direction) triple, in that
fixed order: it opens a journal scope on the server's own arena
(`ArenaSearchCandidate`), applies the shape's move inside it—a candidate whose
geometry the shape itself refuses (an occupied landing, an unoccupied jump
intermediate, an off-board companion) is skipped before judging, exactly like
the section's original target-equals-source skip—and evaluates the judge's
rules over the scoped arena through an `ArenaSearchEffectHost`: every rule that
is neither an interaction nor a decision and reads no world-only fact (a body's
cell, its uprightness, quiescence). A candidate is accepted when the verdict
reads `accept` and the turn changed. A rewound scope leaves the arena
byte-identical, so nothing hypothetical survives the walk. The job restarts
whenever any cell other than its own outputs changes, so a settling piece
restarts it every tick until the board rests.
This root walk is unconditional and exhaustive—it never prunes and never
skips a candidate whose geometry is valid—so `legal`/`reach`/`counts` are the
same whether or not the job searches deeper.

`depth` (default 1) and `score` ask what a position beyond the immediate ply is
worth. `score` is a value expression, stored like every other expression the
document holds as its `{ "instructions": [...] }` program (a `.puck` source
writes it as infix text, and the reader refuses it written as text by name),
compiled the same way a rule local is (`RuleCompiler.CompileExpression`) and
refused at validation if it
reads a fact only the world host answers—a scoped judge cannot evaluate one. It is
required whenever `depth` exceeds one, or `best` is authored. `best` is a
keyed integer row receiving the deepest completed depth's answer: `token` (the
mover's ordinal in `tokens`), `to` (its destination cell), and `score` (the
negamax value).

A job with a score iterative-deepens: for each depth from one up to the
authored `depth` in turn, the same root walk negamaxes every accepted
relocation to that depth—for each accepted root candidate, if plies remain
it recurses one more ply and negates the reply (the value is from the
perspective of the side that JUST MOVED, so an opponent's gain is this side's
loss); once no plies remain, `score` is evaluated directly on the arena after
the ply. A position with no accepted relocation scores `-SearchCapacity.
MateScore` for the side to move—a magnitude shifted down from
`long.MaxValue` so repeated negation and comparison across the deepest
authored search never overflows. Alpha-beta prunes every ply past the root
(the root itself never prunes, preserving the root outputs). The recursion runs
on an explicit stack—one journal scope per ply beyond the root, sized to
`depth - 1`—rather than the call stack, so a tick boundary can suspend it at
any node and a checkpoint carries it byte-for-byte (per-ply cursor, window, and
best-so-far). Depth
completes before landing: the running best is overwritten every pass, so
whatever it holds when the final depth finishes is that depth's answer.

`scores` is the n-seat reading of what a ply is worth, authored instead of
`score` (exactly one of the two, when a score is needed; `scores` is refused
with the `MonteCarlo` method, whose outcome backprop assumes two sides): a keyed
integer row, one cell per seat in `turn`'s own ordinal order, holding each
seat's own current score. A level maximizes the mover seat's own entry
rather than negating the reply—no seat's gain is assumed to be another's
loss (max-n)—so it descends the full window rather than pruning on another
seat's bound, and folding a value up to a non-root ply remembers the whole
vector (in that ply's own frame, since nothing else reads it once the ply's
candidates are its own) so the parent can read its own seat back out of it.

`method` picks how plies are compared by the one `score`: `negamax` (the
default, above) or `MonteCarlo`, for a game whose score is only a terminal outcome.
A `MonteCarlo` job tree-searches after its root walk: `iterations` (default 256)
rounds of UCB1 selection from the root, expansion that judges every candidate
of the leaf once and keeps the accepted ones as children (a pool of one node
more than the iterations, at most `SearchCapacity.TreeNodes`), a playout that draws candidates from the
job's own SplitMix64 stream seeded by the plan's `DrawSeed` (zero for every
world job)—never an RNG in simulation state—until nothing is accepted or the depth cap, then the score read there
from the side that just moved and folded back along the path with alternating
sign; it lands the most-visited root move in `best` with the mean score. A tree
step is a unit of the job's allowance like any other, and the whole tree, path,
frames, and seed ride the checkpoint and hash.

Search spends work, not nodes. One judge run costs the frame-evaluable judge
rules' work sheet, tallied like the tick's, so a judge rule's `maxFirings`
lowers every candidate's price too. `SearchCapacity.MaxWorkUnitsPerStep`, less every
job's worst-case fold of its input dependency rows (the stamp that tells it its inputs moved), is every
job's allowance, and those folds and audience checks, the job's upkeep, are
summed across the section and held with every job's resident bytes to the
search's budgets (`ArenaSearch.TryAdmit`), so a section is refused by its price,
never by how many jobs it declares. Position-key prices use only that job's plan
and judge rows; unrelated state is never folded or charged. A tick
steps one job with work to do (enabled, and its inputs moved, its walk open or
its answer not yet landed), the tick's turn picking which when several have it
(`ArenaSearch.Step`), and nothing carries to the next tick. Every unit of the walk has
a price: a cursor move, a candidate resolved and refused, a candidate applied,
judged, scored, keyed and folded, a chance outcome, a tree step. The walk
reserves its costliest unit before it runs any and yields when that no longer
fits, so a tick never spends past the allowance. A tick that resumes a job pays
to replay its open scopes, and one whose inputs moved pays for the restart,
both out of the same allowance. A job whose allowance cannot cover a restart, a
full replay and one unit would stall, so it is refused by that sum. A chance
ply is a ply like any other: it folds one outcome a unit, at the root or inside
the walk, and a checkpoint carries the outcomes it has folded. `nodes`
(1..`SearchCapacity.MaxNodesPerTick`) caps the candidates one tick judges,
for a job that should take longer than its allowance makes it. Job progress is
simulation state—it hashes and rides the checkpoint—and `world.search` lists
each job's phase, walk position, accepted count, judged count, node cap, judge
cost, allowance, the most any one tick has spent, the total spent since the
last restart, rule count, and (a job authoring a score) the depth it is
iterative-deepening through and the negamax answer the deepest completed pass
found. The best move a job lands names the cell its candidate lands on at every
depth.

## The egress documents—what leaves an authority

`WorldDisclosureTier` (`WorldAdmission.cs`) has three members:
`frames` (no document), `presentation`, `replica` (the world document verbatim,
hash-identical). An `admission` row authors it as `disclosure`; absent resolves
to `presentation` through `WorldAdmissionEntry.Tier`, and the door carries the
decision on `WorldAdmissionVerdict.Tier`. A `frames` row that mints grants
refuses by name—a peer with nothing to address them against.

`WorldProjection.Compose` is the one egress composer, answering `null` outside
`presentation` so a replica caller serializes the definition itself.
`WorldProjectionDocument` is not a `WorldDefinition` with holes: it is its own
record, and its member list IS the disclosure decision. It has no member for
`rules`, `grants`, `state`, `admission`, `generation`, `generators`,
`groups`, `properties`, `addons`, `storage`, `host`, `authoring`, `identity`,
`inputHold`, `targetRegisters`, `bodyMotionPrograms`, or `portals`, and its
`WorldProjectedKit` has none for a kit's `producers`/`actions`. `metadata`
crosses in reduced form—`WorldProjectedMetadata` carries `title`/
`description` only; `authors`, `tags`, and `custom` never cross.
`TryToDefinition` hydrates one back into a `WorldDefinition` with neutral defaults
for what was withheld, so no receiving consumer changed type. Because `state` is
one of the withheld sections, `Compose` sends a FLAT document—every
`state.<row>[.<key>]` value answered from the composing authority's own state and
the reference dropped—and `TryToDefinition` refuses a peer that still names a
cell. Placements cross as `WorldStateDisclosure.DisclosedPlacements` reads them
for the recipient: a dealt child is a reading of the cells it was dealt from, so a
template whose dealt row can withhold is re-dealt in the recipient's row order
(slots `0..n-1`, each child moved to its re-dealt slot with its own displacement,
which is all its `position` holds), a child whose dealt cell the recipient may not read is absent, or an
anonymous `$back$<slot>` under `hidden: Placeholder`, and one whose variant cell
it may not read shows the template's own prototype. A responsive placement whose `respond` conditions
read a row withholding a cell from the recipient crosses with its `holding` mask
cleared of every entry that reads a withheld cell, so it shows the first entry that
holds over what the recipient may read, else its authored prototype; a field entry
reads the lattice, which is not hidden state, and keeps its bit. `TryToDefinition`
carries the projection's `observations` into the hydrated document as plain
`state.world` rows of the disclosed cells, so a remote client reads its own hidden
rows as state. A disclosed vector row names its space, and the projection's
`spaces` carries the declaration of every space a disclosed vector row names (a
model, a revision, and a dimension count) and no other, so the row hydrates as a
vector row of that space. The projection's `timeline` carries the tick clocks and,
for each state clock a carried value keys on, an anchored clock holding a
`WorldClockAnchor` in place of the row; `WorldClockAnchorLedger` and
`WorldProjectionFeed` keep one recipient's anchors and deltas, dropping a held
anchor that stands ahead of the authority's tick (a history seek or a restored
checkpoint moved the authority back past it) and carrying what a fresh recipient
would be sent, and `WorldProjectionHold` is the receiving half. The
[worlds manual](../../docs/overview.md) states
the anchor rule.

`WorldCounterpartAttestation` is a neighbour's statement of its seam edges plus
the six `WorldOverlapTerms` the overlap derivation reads from its side.
`WorldCounterpartAttestationProtocol.TryVerify` verifies a signed claim against
the reading world's own `admission` keys and returns what it attests; it does
not yet bind the verified subject to the document the attestation names.
`WorldNeighbourResolutionKind.VerifiedAttested` is the arm a resolver may only
construct once it has made that binding itself—nothing in this repository
produces it today. `WorldNeighbourResolution.Attested` is how a resolver hands
one over without that verification (today's `WorldStorageNeighbourResolver`
composes this arm locally, unsigned). A derived
corner (`WorldDefinitionValidator.ValidateDerivedAdjacencyCorners`) names a
third authority, so it accepts only `Resolved` or `VerifiedAttested`—never a
plain `Attested` outcome, which proves an ordinary two-document adjacency only.

`WorldIdentityProjection` (`WorldIdentity.cs`) is everything an identity
discloses when it walks into another authority: id, name, colour, the two
motion rates, the crossing record pools `identity.travel` names, and the facts row
(`WorldIdentityFacts.Validate` admits a carried one). An empty row preserves
the owner's authored row name and capacity before its first fact. An identity rebuilt from
it (`WorldIdentity.FromProjection`) has no document; its records and facts are
its travelling state, and `WorldIdentity.TryAdopt` folds them back into the
owned identity on a durable colocated home arrival. Remote home adoption is
deferred because a remote incarnation claim is unauthenticated.
`WorldObserverDisclosure` (`bodies.disclosure`) is the per-observer
snapshot policy—the record lives here (document data); the evaluation over a
live `EntitySnapshot` (`WorldObserverDisclosureEvaluation.Discloses`) lives in
`Puck.World.Protocol`, since it operates on the wire snapshot shape. Its
`updateSeconds` member controls remote QUIC projection cadence only (default
0.03 s, zero for every authority tick); skipped field writes and continuity
hints are coalesced by the server sampler before delivery.

## Verifying a change here

Run `dotnet test tests/Puck.World.Schema.Tests -c Release` for document laws.
The solution build also runs architecture and XML-documentation diagnostics.
For changes to live document behavior, run `Puck.World` and round-trip the
affected document over stdin (`world.status`, `world.save`, `world.load`;
see [`Puck.World`'s README](../Puck.World/README.md) for the console). The
strict-parse contract (an unmapped nested member refuses by name; a root
reserved-prefix key survives) is proven in-process by
`tests/Puck.World.Schema.Tests/StrictParseLawTests.cs`. No committed battery covers
the HUD document—validate HUD
document changes by running the app; see
[HUD frame elements](../Puck.World/README.md#hud-frame-elements)
for the recipes.

## Documentation

📚 [Worlds and federation](../../docs/overview.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
