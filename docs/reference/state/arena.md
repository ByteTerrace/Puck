# The state arena

The state arena is where a simulation's values live while it runs. This article
explains how `StateArena` lays rows out, how a compiled address reaches a cell,
how journal scopes let you try a change and take it back, and what the arena
hashes, exports, and charges against its memory ceiling. It's written for host
developers who drive the arena from C#, and for authors who want to know why a
document is refused for size or why a candidate move leaves no trace.

## How the arena stores state

Take the small card and board game this manual uses throughout. It declares an
Int slot `coins`, a keyed row `pieceCell` that maps each piece to a board cell,
an ordered pile `hand`, a `board` row over an 8×8 grid topology, and a `units`
pool whose records carry an `hp` field. The document describes those rows. The
arena stores their values.

A **state arena** is a columnar store: instead of keeping one object per row, it
keeps one column for every combination of lane, row shape, and cell kind, and
gives each row a run of **cell slots** inside the column that matches it. A
freshly built arena lays each column out as one contiguous run. `coins` sits in the Int slot column, `pieceCell` in the Int keyed column,
`hand` in the Bool ordered column, and `board` in the Int lattice column. Beside
those value columns, the arena keeps a column for every piece of runtime state a
cell can carry: a presence bit, the key that occupies a slot, clock epochs,
a visibility restriction, and so on. `ArenaColumn` names each of
them.

Every row belongs to one of three **lanes**:

| Lane | Owner | Example |
|---|---|---|
| `Document` | The world document. Every authored row, plus the rows a pool generates for its fields. | `coins`, `pieceCell`, `board`, the rows behind `units.hp` |
| `Participant` | One seat in the session. Each slot holds one value per participant ordinal. | A per-player score counter |
| `Identity` | One durable identity. Each slot holds one value per identity ordinal. | A timer that follows a player across sessions |

Participant and identity slots are declared once and answer for every ordinal
the lane admits. `ArenaOptions` sets how many ordinals each lane holds (256 by
default). A host admits an ordinal with `TryJoin` and releases it with
`TryLeave`, which zeroes or clears every slot that ordinal answers.

A row whose `HostOwned` mark is set gets a descriptor and no columns. The arena
answers `false` to every read of it and refuses every write, because a host
facet serves that row instead. For the row shapes and cell kinds themselves, see
[Rows, cells, and values](data-model.md).

Keyed and ordered rows keep their order in links between stable cell slots.
Removing a member changes its neighbors and clears that slot. A FIFO eviction
reuses the victim's slot for the appended member. Neither operation copies the
other cells' values or metadata. Positional reads use a derived view of the links;
key reads keep their direct slot index. Pools retain their fixed identity slots. A pair pool reserves `MaxLive` slots and
stores the two endpoint slots beside each live pair; it never reserves the
Cartesian product of the endpoint capacities. Claims choose the lowest free
storage slot, refuse duplicate endpoints, and journal endpoint membership.

## From declarations to storage

The arena is built in three steps: compile the section into a catalog, lay out
columns for that catalog, then load the section's authored values. The following
diagram shows that path, and the export path back to rows.

```mermaid
flowchart LR
    Section["State section<br/>(authored rows)"] --> Catalog["StateCatalog<br/>(descriptors, handles, keys)"]
    Catalog --> Layout["ArenaLayout<br/>(column plan)"]
    Section --> Load["Load authored values"]
    Layout --> Arena["StateArena<br/>(columns)"]
    Load --> Arena
    Arena --> Export["ToRows()<br/>(StateRow list)"]
```

`StateCatalog.Compile` turns the section into descriptors. `ArenaLayout.Build`
assigns each row its column and cell slots. The `StateArena` constructor seeds
the columns from the section and admits every authored value through the same
check a write uses. If the document authors a value that no write could store,
construction fails, and the reason names the row and cell. `ToRows` reads the
columns back out as the row list a section serializes.

The initial layout is a function of the catalog and the authored rows. Optional columns
reserve storage only on rows declaring their trait, including traits on seed
cells. A metadata write cannot introduce a trait that the row does not hold;
changing that declaration requires a relayout. Two hosts that
load the same document lay it out identically. The state hash folds each row by
its logical positions, never by where its slots stand, so it compares across
machines whatever growth has moved.

A keyed row without an explicit capacity reserves its seed count, including zero.
When a mint needs more room, the arena proposes twice the current room (one from
zero), up to the row's cell ceiling. Memory, retained-journal storage, and the
tick's work allowance must all admit the proposal before a key or cell changes.
Vector byte ceilings apply to the reserved room, both at load and on growth.

Growing a row moves only that row (`StateArena.PlaceRow`, the one door a row's
placement changes through). The row grows in place when its slots end where the
arena's cell section ends, and otherwise moves to the end, leaving a gap no row
owns; every other row keeps its slots and its generation. The journal, the
change window and the undo groups re-address only the moved row's entries,
through one rule (`IArenaEntryMap`). A shrink, which a scope restore or a
rewind makes, drops the positions past the row's new capacity. A rewound turn
gives its rows' room back as one restore reservation, admitted before any write
is rewound and landed after them; a turn's writes only grow rows, so an imported
turn that would grow a row, or leave a member past the room it restores, is
refused at validation. The change
window reports the row opaque, an undo group holding one loses its turns
([rule groups](rule-groups.md#rewind-a-turn)), and the journal never holds one. A
checkpoint carries the compact placement a fresh build would give the same
capacities, and restoring one reclaims the gaps. Every checkpoint restore
installs that compact layout and passes the same admission and charge as a
growth, whether or not the arena's rows already sat compactly. The arena's backing storage
grows by doubling, so a resize is paid ahead by the growth that makes it due
(`StateArena.BackingCopiesPerSlot`).

Admission is a function of logical state and input only. A live arena whose rows
grew in place and its compact restored twin hold the same state in different
placements, so placement never decides what a tick admits. The price
(`ArenaReservation.Price`) is read from the rows a change touches, their
capacities and declarations and the entries the arena records, as the dearest
way the change can run wherever those rows sit: a growth is priced as a move, and
a reservation's steps are priced together, each against the largest undo
reservation any of them can leave a group holding, so a price is never below
the work it admits. The retained journal ceiling is held against that same peak
holding, not the one the reservation ends at: a restore that grows one row of a
group before it shrinks another holds both rows' turns between its steps.

A price is charged to one of two accounts (`ArenaReservation.Account`,
`StateArena.PriceCharged`). Play's account takes the growth a write, mint or
row load needs. The administrative account takes the host's own work: every
restore (a scope image, a checkpoint, a rewound undo turn), and play's changes
while the host replays or applies them outside a tick of play
(`StateArena.Administer`: a recovered journal tail, an edit applied while the
world stands). Each account is admitted through the same door and priced by
the same rule; only the account debited differs. A host reads only the prices
committed; the work the storage actually performed (`StateArena.ReservationWorkCharged`) is
measurement for `puck bench calibrate rules` and never decides an admission.

The arena itself sets no ceiling on either account beyond its memory, vector and
retained journal ceilings: with no host admission (`StateArena.GrowthAdmission`)
set, every reservation those admit lands. A world's rule host
(`WorldRuleHost.AdmitGrowth`) holds both accounts to the growth its rules time
budget leaves a tick, which the world authors as `simulation.rulePercent`
(`WorldSimulationDefaults.RulePercent`, 25 by default). Play spends that
allowance across the tick and is charged twice what it commits, since each of
its reservations may need rolling back with every one before it. An
administrative reservation is judged alone, once, against the same allowance,
and never draws on play's, so play in the tick of a scope restore admits the
same growth in a scoped recording and its replays whatever room the restore
found, and a journal tail many ticks long recovers one reservation at a time. The price is
what the changed row copies, clears and re-addresses, and a possible rollback,
never the size of the whole arena, held against what the ceiling leaves after the
world's work sheet; the sheet already
prices the row at the
ceiling it may grow to ([prices read declarations](analysis.md#prices-read-declarations)),
so a growth never reprices it. `forEach` and reductions walk the admitted room.
Reservation changes are journaled,
so a refused firing or rewind restores them. Exports carry `reservedCapacity` for
growable rows so a checkpoint preserves the same reservation and future admission.
Exports also carry `cellSlots` when members occupy different physical slots than
their logical positions, so retained undo resumes over the same addresses.
Growth invalidates borrowed vector views; carry their values before reserving room.

### The catalog and its descriptors

A **catalog** (`StateCatalog`) is the compiled, immutable description of one
section. It holds no values. For each declaration it holds a `StateDescriptor`
that records:

- the declaration's name and its `StateLane`;
- its `RowShape` (`Slot`, `Keyed`, `Ordered`, `Lattice`, or `Ring`), which
  `RowShapes.FromDomain` derives from the row's `StateDomain`;
- the `CellKind` its values are stored in;
- its `StateParticipantRole` (`Counter` or `Timer` on a lane slot, `None` on a
  document row);
- whether a lowering generated it and whether a host facet owns it;
- its ordinal within its lane.

Descriptor ordinals are assigned in document, participant, then identity
declaration order. The catalog also holds each lane's extent as a
`StateLaneDescriptor`, the declared enums, each declared family resolved to a
`RowFamily` (the contiguous ordinal range of its member rows), the compiled
pools, and a `CellKeyTable` of the key names the declarations spell.

### Handles and their lifetime

A **handle** (`StateHandle`) is a catalog-bound reference to one descriptor. A
compiler resolves a name once, keeps the handle, and reads through the catalog
indexer on the tick path instead of looking the name up again. The handle knows
which catalog minted it. Presented to another catalog, `TryGetDescriptor`
answers `false` and the indexer throws.

A handle lives as long as its catalog. If a document update changes only
values, the declaration shape is unchanged, the host can keep the catalog, and
every handle stays valid. `StateCatalog.MatchesShape` answers that question for
a candidate section without allocating. A change to the declaration shape (a row added, removed, reordered, or
given a new kind) produces a replacement catalog, and the old handles are
refused. Pool instance handles follow the same rule; see
[Records, pools, and handles](records-and-pools.md).

Handles are minted only for rows the rule compiler has proved present, and a
host that installs a document recompiles every rule against it. An installed
document therefore never holds a rule whose handle addresses a vanished row, so
a handle read that fails throws instead of returning a neutral value.

## Cell keys and the key ledger

Cells are addressed by row and key. The key `rook` in `pieceCell[rook]` is
interned: a `CellKeyTable` maps each distinct name to a `CellKey`, and compiled
reads and writes carry the `CellKey` instead of the string. Interning is global
to a table, so the name `rook` used by three rows occupies one entry.

There are two tables to keep apart:

- `StateCatalog.Keys` holds the compiler's symbols: every key the declarations
  spell, plus any literal a rule compiler binds later.
- `StateArena.Keys` is the arena's own table. It starts with the authored names
  sealed when the catalog was built and owns every name added at run time.

A runtime operation that creates a cell, such as appending a card to `hand` or
minting a new key in a keyed row, **mints** its name into the arena's table.
Reads never mint; they resolve names that already exist. A compiler literal that
no runtime operation has admitted stays a compiler symbol, costs the arena
nothing, and doesn't enter its hash. Because of that, building an arena before
or after a rule binds a new literal produces the same state. Compiled keys still
resolve by name in an arena built before the compiler added them. Runtime
callers resolve and render keys through `StateArena.Keys`.

The arena's table is a **key ledger**: once a name is committed, it stays
reserved for the arena's lifetime, even after the last cell using it is
removed. Two limits bound the ledger. `StateCapacity.MaxCellKeys` (65,536)
bounds the number of distinct names, and each retained name charges 96 bytes
plus two bytes per UTF-16 code unit against the arena's byte ceiling. A mint
that would cross either limit is refused, and the reason names the limit.

A **speculative mint** is one made inside a journal scope. Rewinding the scope
releases the name, its bytes, and its place in the ledger, and any `CellKey`
returned by that mint stops resolving. A later mint may reuse the same ordinal,
but it carries a new generation, so the old key never revives. Committing the
outermost scope keeps the name for good.

Hashing the ledger costs constant time. The arena folds the retained name count
and a wrapping sum of per-name digests, and the sum changes only when a name is
admitted or released, so no sorting or allocation happens at hash time. Ring
slot names are compiled addresses and aren't ledger reservations.

The ledger and the byte total belong to no row, so an operation depends on them
only when it reaches a check against the shared ceilings: a mint of a name the
ledger doesn't hold, a row growing its reservation, or a cell visibility
stored. Each of those checks passes one door, `StateArena.FitsCeilings`, which
reports the room it left to the `ArenaHeadroomWatch` registered through
`StateArena.WatchHeadroom`. A refusal that no byte or name count describes (a
vector or journal ceiling, or the host's growth admission) reports through
`StateArena.RefuseHeadroom`. Work during which nothing reported didn't depend
on either total. A search job reads its watch to keep its walk while other
rows mint ([restarts and time](search.md#restarts-and-time)).

## Read a cell

Suppose a host wants to know where the rook stands. It resolves `pieceCell` to a
row ordinal and `rook` to a key once, then reads.

| Method | What it answers |
|---|---|
| `TryRead(row, key, out CellValue)` | The stored value in the row's own kind, resolving the cell once. |
| `TryReadLive(row, key, in ArenaTime, out CellValue)` | The value a rule sees at that time: stored value advanced or rotated by the cell's trait. |
| `TryReadLiveNumber(row, key, in ArenaTime, out long)` | The same live value as a number, without building a carrier. |
| `TryReadAt(row, position, out CellValue)` | The stored cell at one position: a pile position, a lattice cell ordinal, a ring slot, or a declaration position. |
| `TryReadLiveNumberAt(row, position, in ArenaTime, out long)` | The live number at one position. |
| `TryReadRawAt(row, position, out long)` | The stored number at one position, for a ring slot or a board cell, which no trait can govern. |
| `TryReadBoard(row, Span<long>)` | Every cell of a lattice row by cell ordinal, with the row's `Empty` value for absent cells. |
| `ReadWord(row, …)` | A row's values as the word a pattern walks. |
| `CellCount(row)`, `TryNextCell(row, ref cursor, out key)` | How many cells a row holds, and each held cell in member order (storage-slot order for boards, rings, and pools). |
| `TryNextLiveNumber(row, ref cursor, in ArenaTime, out key, out long)` | The same walk, with each held cell's live number read from the slot the walk found. |

A live read applies `StateAdvance` and `StateCycle` and never eases a
`StateDynamics` cell, so rules and search read stored truth. Every read a rule,
transform, operand, or search makes of a cell that can carry a trait is a live
read at the evaluation's `ArenaTime`, and every write it makes to such a cell
goes through `TryWriteLive`, which rebases the cell's clock. The stored reads
serve checkpoints, exports, hashes, and text or vector cells, whose stored value
is the live one. How each trait
computes its value is explained in [Row and cell behavior](traits.md). Pool rows
aren't read positionally; they're read through instance handles.

The catalog compiles row defaults and per-key trait declarations once. A live
read combines that lookup with the arena's behavior override; it does not scan
the seed cells. Retuning a trait replaces the catalog, while changing a stored
value or its live override keeps bound handles valid.

`StateReader` is the (row, key) → value computation over a list of `StateRow`
records, the installed document's rows, instead of the arena's columns. It
applies the same traits, adds the eased read (`TryReadEased`) a presentation
binding uses, and computes reductions and arg-extrema. Console read-backs,
presentation bindings, and validators read through it; rule evaluation reads the
arena.

When a cell is missing, each read answers the way its shape defines:

- A lattice cell that was never written reads as the row's `Empty` value. The
  presence bit still tells an authored cell holding the empty value apart from
  a cell that holds nothing.
- A declared keyed cell that the row doesn't currently hold reads as integer
  zero in a rule.
- A dynamic key that names nothing, such as the last card of an empty `hand`,
  reads as absent. [Reads and expressions](expressions.md) explains how an
  expression handles an absent read.

## Write a cell

A numeric write names a row ordinal, a key, an operand, and a `StateWriteKind`
of `Set` or `Add`. This fragment assumes `coins` and `slot` were resolved as the
example in [Journal scopes](#journal-scopes) shows:

```csharp
var admitted = arena.TryWrite(
    rowOrdinal: coins.Ordinal,
    key: slot,
    operand: -3L,
    write: StateWriteKind.Add,
    reason: out var reason
);
```

Every value entering a row passes through `StateRowShape.TryAdmitWrite`. That
includes a rule's write, a mint, a ring push, the landing of a transfer, a board
combine, an imported row, and the section a construction seeds from. It checks
the row's envelope, its overflow policy, and its enum, so every path agrees on
what a row accepts. [Row and cell behavior](traits.md) describes those checks.
A refused write leaves the cell unchanged and returns the reason, naming the row
and cell.

A few writes are refused before admission:

- A write to a pool's generated row, which only the pool's own claim, release,
  and field writes may change.
- A numeric write to a `Text` or `Vector` row, which take `TryWriteText` and
  `TryWriteVector`.
- A cell write to a participant or identity slot, which takes `TryWriteSlot`
  with a lane ordinal, or to a ring, which only takes `TryPush`.
- A write to a host-owned row, or to a board derived from token and code rows
  through `StateInverse`. The arena recomputes a derived board whenever either
  source row changes, and after every load.

Other write methods cover the runtime state beside values: clocks, behavior
overrides, provenance, visibility, observations, draw cursors, drawn masks, ring
history cursors, and phase sequences. Membership changes use `TryMint`,
`TryInsert`, `TryRemove`, `TryPush`, `TryTransfer`, `TryTransferEnd`, and
`TryReorder`. `TryMintEvicting` mints like `TryMint` and also names the cell
that a full evicting row dropped to make room.

A write that should create its cell when the cell is missing uses
`TryWriteOrMint`, which writes a value of any kind through the stored door, or
`TryWriteLiveOrMint`, which writes a number through `TryWriteLive` and so
rebases a traited cell. Either one mints only when a keyed or ordered row holds
no cell under the key and the row stores the kind the door writes. Any other
shape, and a kind the row does not store, is refused by the write door, which
names the address or the kind. When the cell already exists and the write is
refused, the refusal gives the write's own reason, such as the envelope, and
never a mint's.

## Journal scopes

A **journal scope** is a region of writes you can keep or take back as a unit.
While a scope is open, every write records the column position it overwrote and
the value that was there. Committing keeps the writes. Rewinding restores every
recorded position, newest first, so a cell written twice in one scope returns to
what it held before the first write.

This example tries a purchase, checks the result, and takes it back. It assumes
a section that declares `coins`:

```csharp
var catalog = StateCatalog.Compile(section: section);
var arena = new StateArena(
    catalog: catalog,
    section: section,
    time: ArenaTime.Origin
);

_ = catalog.TryResolve(
    handle: out var coins,
    lane: StateLane.Document,
    name: "coins"
);
_ = arena.Keys.TryResolve(
    key: out var slot,
    name: StateRowShape.SlotKey
);

var before = arena.ComputeHash();
var mark = arena.BeginScope();

if (!arena.TryWrite(
    key: slot,
    operand: -3L,
    reason: out var reason,
    rowOrdinal: coins.Ordinal,
    write: StateWriteKind.Add
)) {
    Console.WriteLine(value: reason);
}

arena.Rewind(mark: mark);
Debug.Assert(condition: (arena.ComputeHash() == before));
```

1. `BeginScope` opens a scope and returns its mark.
2. `TryWrite` changes `coins` and records the old value in the journal.
3. `Rewind` restores the old value and closes the scope.
4. The hash after the rewind equals the hash before the scope opened.

The following diagram shows how scopes close. A scope must close with the mark
that opened it, innermost first, and `EnsureCloses` refuses any other mark
before anything moves.

```mermaid
stateDiagram-v2
    [*] --> Settled
    Settled --> Open: BeginScope
    Open --> Nested: BeginScope (savepoint)
    Nested --> Open: Commit or Rewind inner mark
    Open --> Settled: Commit outermost (keep writes, settle versions)
    Open --> Settled: Rewind outermost (restore writes, release keys)
```

### Nest scopes as savepoints

Scopes nest. An inner scope works as a **savepoint**: a rule evaluator opens one
around each firing, so a refused firing rewinds its own writes while the outer
scope continues and later commits. Committing an inner scope folds its record
into the enclosing one. The writes become final when the outermost scope
commits, and the arena discards the record at that point, since no open scope
remains that could roll them back.

A rewind does more than restore values. It rebuilds the key-to-slot index of
every row whose membership it restored, releases keys first interned inside the
scope, and returns the visibility bytes and vector snapshot space the scope used.
Topology and ring addresses are resolved from the live key and layout. A closed
scope keeps no reference to the text, visibility, or provenance it recorded.

A write made while no scope is open isn't journaled and can't be rewound.

### The journal ceiling

The journal's record is bounded by `ArenaCapacity.MaxJournalBytes` (16 MiB). The
record counts 24 bytes per entry, every vector component it snapshotted, and the
payload of every overwritten reference it keeps alive: a replaced string costs
32 bytes plus two per UTF-16 code unit, and a replaced visibility its measured
size. The rule evaluator checks the ceiling between effects, so the record may
pass it by the writes of the one effect that crossed. That firing is then
refused with `RuleEffectRefusal.JournalCeiling` and rewound.
`ArenaJournal.OverCeiling` reads the record as it stands, so rewinding a
savepoint that brings the record back under the ceiling clears it.

The journal's buffers grow to the largest scope the arena has run and are then
reused, so a scalar write, scope, and rewind allocate nothing after warm-up.
The record of overwritten positions holds no reference: each entry's column,
index and number, the snapshotted vector components and the participants' words
are native memory. An overwritten text, visibility, observation or placement
goes into a managed log beside the record, in write order, and the entry names
its place there. A commit or rewind cuts both at the same mark, and a rewind
restores the exact reference the write replaced.

## Evaluate a candidate

A **candidate** is one proposed change that the compiled rules judge without
leaving it installed. It answers questions such as "what would happen if the
rook moved to cell 12?" A candidate is a journal scope on the live arena. The
evaluator opens a scope, applies the move, runs the rules, reads the result, and
rewinds. Only the cells the candidate touched are recorded, so the cost of
judging a candidate follows what it changes, whatever the size of the state.

Search and scoped judges build on this. How search orders and bounds its
candidates is covered in [Search](search.md), and what a host must provide to
evaluate inside a scope is covered in
[Host and extend the state engine](hosting.md).

## Row versions and generations

The arena keeps three counters per row. Each answers a different question, and
they aren't interchangeable.

| Counter | Moves when | Use it to |
|---|---|---|
| `RowVersion` | A committed change leaves the row's bytes different from what they held when the outermost scope opened, or an unscoped write changes a byte. | Prove a row's content unchanged between two evaluations. |
| `RowGeneration` | Any mutation of the row, including a write of the same value and a rewind, and any mutation of a row its clock nests on (`StateCatalog.NestedClocks`). | Invalidate a cached answer derived from the row's storage, or from its live numbers at fixed clocks. |
| `RowStructureVersion` | A move of `RowVersion` that changed anything but a held cell's value, clock, behaviour or observation stamp: the row's members, their order, a cursor, a drawn mask, a cell's audience. | Prove a row holds the same cells in the same order, whatever their values. |

A **structure version** takes a value no row has held before each time it
moves, so two rows never share one. It moves through the same door that marks
a row whole in `ChangedKeys` and moves `DisclosureRevision`, so the three agree
on which writes are structural. A reader that keeps a row's keys, or anything
else that no cell value can change, compares it instead of `RowVersion` and is
not disturbed by a value write.

One counter covers the whole arena's audience policies.
`StateArena.PolicyGeneration` moves on every write that can change what the
policies are: a cell's own audience, or the members, order or cursors of a row
whose storage carries cell audiences, whether the write commits, sits inside an
open scope or is put back by a rewind, and on every adoption of another store's
rows. It never repeats a value, so an index of the declared and cell policies,
the zones containing each row and the rows a policy reads its readers from,
taken at one value, is exact while the value stands, inside a scope as outside
one. `WorldDisclosureImages` walks its policy index only when it moves, and a
value write or a membership change in a row without cell audiences never moves
it.

A **generation** says only that the row was mutated. A reader that keeps
something derived per lane ordinal (a body's kit, look and size from its own
registers) follows the cell-level form instead: `StateArena.WatchLaneTouches`
registers an `ArenaLaneTouches` over some lane rows, and the watch collects the
ordinals whose slots were touched since the reader last drained it, a write
inside an open scope, a write of the value already held and a rewind included.
A change no ordinal describes (a restored image, a relayout) reads as
`ArenaLaneTouches.Whole`, and so does a watch no arena holds, so a reader that
never registers again rederives everything rather than missing a touch. For the
writes of the open scopes alone, `CollectOpenLaneOrdinals` answers the lane
ordinals and `TryCollectOpenKeys` the keys of keyed rows, both read from the
journal.

A **row version** is a change counter. Versions settle when the
outermost scope commits: the arena walks the record from the end, compares each
position's final value with the value it held when the scope opened, and moves
the version of each row that differs. Writing a value and then writing it back,
a no-op write, and a rewound scope all leave the version where it was. While
scopes are open, `FlagOpenRows` reports which rows they've written, since those
rows may differ from what their version last proved.

A committed change outside every scope can't be rewound, and passes one door,
`StateArena.MarkOutOfScope`: an unscoped write, a turn rewind
(`TryRewindGroup`) and a scoped replay restore (`RestoreScope`). The door marks
the row for delivery, which is all `CopyChangedRows` and publication read, moves
its version once per change, makes the row opaque to an open change window, and
ends the rewind of every undo group holding the row, except the group a rewind
is restoring. A writer that skipped it would change state that no session
receives. An unscoped write passes the door after its bytes land, as a commit
settles after its scope's writes, so the move it reports names the slot as the
write leaves it: a projection import that replaces a slot's key names the key
that left and the one that joined.

A nested row's live numbers read its parent's line (`StateAdvance.By`), so a
cache keyed on the nested row's generation and the clocks must hear the parent's
changes too. A write that moves the parent's line settles the nested rows first
(`SettleNested`), which writes them; a load, restore or projection import of the
parent alone writes nothing of theirs, so every parent generation move also
moves the generation of each row nested on it, at every depth.

An unchanged version proves that stored values are unchanged. It doesn't prove
that a tick-dependent or host-dependent read gives the same answer. Construction
starts every counter at zero, and a relayout moves each counter above every
value any row held before. `IStateReader.TryRowVersion` exposes the version to a
rule evaluator; how the scheduler uses it is in
[Rule analysis, scheduling, and work budgets](analysis.md).

A version never returns to a value it held, so a row that is changed and
changed back reads as moved twice. `StateArena.RowContent` answers a number
that names the row's content instead: it is the row's version, except that a
commit which changed nothing about the row but its numbers, and left them
exactly as they stood at one of the row's last few versions, answers that
version again. The arena remembers a row's numbers only for a row of at most
`StateArena.MaxRememberedCells` numeric cells with no value-over-time trait,
and only while nothing else about the row changes: a membership, clock, text
or policy change, a write outside a scope and a restore each empty the row's
memory, so a remembered content is always one the row held with nothing but its
numbers changed since. Equal numbers prove equal content, as equal versions do;
the number is not ordered, so compare it for equality and never sum or order
it. A rule schedule captures and compares a whole schedule's rows in one call
(`StateArena.CaptureContent`, `ContentMatches`), so a row one rule clears and
the next rebuilds every tick keeps its readers' verdicts.
Nothing hashes, exports or checkpoints it.

### Keep an aggregate over a row by its changes

An answer folded over every number of a row (a product, a sum, a distribution,
an index by key) is kept by `ArenaRowMirror`, which hands a fold
(`IArenaRowFold`) only the cells whose numbers changed since the last read: each
key with the number it lost and the number it took. `ArenaRowAggregate` wraps a
mirror and a fold for readers on several threads. The `bagOdds` and
`fingerprint` operands are built on it, so is every row fold (`sum`, `count`,
`all`, `any`, `argmin`, `argmax`) whose body reads only its member
(`FoldAggregate`, below), and so is the `components` transform, which follows
each row it reads and writes by key
([transforms](transforms.md#group-a-graph-with-components)).

The mirror keeps the number it last handed the fold under each key. At each
sync it compares that copy with the row at three sets of keys:

- the cells the committed change door reported since its last read
  (`TryReadCellMoves`, after `WatchCellMoves`), and the members it reported
  joining or leaving;
- the keys the open scopes touch now (`TryCollectOpenKeys` with `ignoreOrder`);
- the keys they touched at the last sync, which a rewind may since have taken
  back with nothing reported.

The door takes a change beyond a held cell's value as the whole row, and says
why (`ArenaCellMoveKind`). A member that joined or left is named (`Member`):
every way a key joins or leaves a member row writes its slot's `MemberKey`, and
a value appearing on or leaving a held member writes its `Presence`. A move of
the members' links, ends or count, or of a slot no member holds once the
commit lands, is `Slots`, and changes no member's number by itself, so the
mirror passes over it. A rule's due list and the publication carrier take every
such move as the whole row: the carrier marks the row whole for every kind but
`Cell`, and the due list asks only `ArenaCellMove.NamesCell`.

When the keys can't be named, the mirror walks the row once and still hands
the fold only the differences. That happens when a change reaches the row that
no narrower kind describes (a restore, a cursor), the feed overflowed, or an
open scope changed the row in a way no key describes. It also walks when the
distinct keys named outnumber the row's cells, since the walk is then the
cheaper way. A new arena, a row with a value-over-time trait, a change set
larger than the row, or a fold that refuses a change rebuilds the fold from the
row. The mirror reads a named key as the walk would (`TryReadHeldNumber`), so a
member whose value is absent is held in both, as its stored zero.

Readers on several threads may share an arena that no writer holds, so
everything a read derives and stores in the arena is safe to derive at once.
The watch flags `WatchCellMoves` sets are sized with the layout's rows, so two
first reads on different rows each set their own. A linked row's position view
is published together with the generation it answers for, and only once filled,
so no reader trusts a view another reader has not finished.

Three properties make the kept answer equal to a full recompute:

- **One door.** Every committed change to a held cell passes `MarkVersion` or
  `MarkOutOfScope`, and both report it to the feed. Every uncommitted change is
  in the journal. A change the mirror can't see would have to bypass both,
  which would also hide it from publication and the rule schedule.
- **An inductive copy.** After each sync the copy equals the row by key, and it
  differs from the row's committed numbers only at the keys it keeps pending,
  so the next sync's key set covers every key whose number can differ.
- **Exact folds.** A fold's change is the exact inverse of its add: the bag
  distribution divides by `(1 + y x^v)` in wrapping integer words, where
  division undoes multiplication exactly (`BagDrawAccumulator`), and the
  fingerprint multiplies by the field inverse. So a fold reached by changes
  equals the fold rebuilt from the same multiset, and determinism holds
  because both depend only on the multiset.

A row fold is kept this way only when its body reads nothing but its member
(`ProgramNode.ReadsOnlyMember`, set by the closure builder from each node's
kind and its operands; a read, a call argument, a call or a nested fold clears
it). The body is then a function of the member, scored once as each number
joins or leaves. The ordered walk stays the definition: the kept answer is
given only where it can't depend on the order, and the walk answers the rest.

- A sum refuses where some prefix of the walk leaves the carrier. Every
  prefix lies between the sum of the negative terms and the sum of the positive
  terms, kept exactly in 128 bits. While both fit the carrier no prefix can
  refuse; when the whole sum doesn't fit, the last prefix refuses. Between the
  two, the walk decides.
- `argmin` and `argmax` keep each (score, member) pair sorted. A tie for the
  winning score between different members is the walk's, which keeps the
  first member it reaches.
- A body that faults anywhere, and an absent body that some earlier member
  could beat to the stop (a zero for `all`, a nonzero for `any`, an overflow
  for `sum`), are the walk's too. `count` with an absent member is absent.

`IncrementalAggregateLawTests` compares both operands, a counting fold and nine
row folds with a recompute after every edit of a seeded sequence of writes,
mints, removals, reorders, positional inserts and nested scopes. The folds'
oracle is the ordered walk, written out in the test. It also checks a slot
freed and taken again by an equal value in one commit, where only the slot's
key moved; a projection import that replaces a slot's key and one that takes a
free slot; a fold over a nested clock after its parent alone is reloaded; and,
over many fresh arenas, first reads racing on different rows and walks racing
on one cold linked row.

## State hashing

`ComputeHash` folds the whole arena into one 64-bit `ProbeHash` value. It's how two
hosts, or a replay and its recording, prove they hold the same state.

The value is a combination of digests: each row folds into its own digest
(`RowDigest`, every column's positions the row owns, in column order), each
segment of `HashSegmentRows` (32) consecutive rows folds its rows' digests, and
the arena folds the segment digests, then the positions no row owns (the lane
roster), the key ledger and the undo history. A row's digest is cached by its
`RowVersion`, so a tick that wrote three rows refolds three; inside an open
scope, where versions have not settled, the whole arena folds afresh. A write
that changes a row's bytes without moving its version would leave its digest
stale, so `RecomputeHash` returns the same value with nothing cached, and a
verification run (`puck test --reproduce`, the first count of `--workers`)
compares the two every tick. Between those runs `CheckDigests` samples the
cache: it refolds the next row in rotation against its cached digest and the
next segment from its rows' cached digests, and on a mismatch drops the cache
and names what disagreed; a world host samples on every authority hash. A row
refold invalidates its segment, whether `ComputeHash` or a standalone
`RowDigest` read took it. The arena is not thread-safe, and the cache would
keep a fold taken beside a write, so a caller excludes writers while it hashes
(a world host hashes under its authority gate). `RowDigestFolds` counts the
row folds.

What the hash covers:

- Every column of every lane, with each column's own ordinal folded between
  runs. The fold reads each position's logical value, so
  a clock that was never written hashes the same as one written back to zero.
  A row's digest (`AddRowTo`) folds its content and not its catalog ordinal; a
  segment frames each row by its position. A row keeps its digest when a
  re-declared catalog moves it, so a scoped replay's recorded hashes survive
  that edit.
- Member keys by name digest in slot order, independent of intern ordinals. Two
  rows with the same fields fold the same regardless of the order their keys
  were allocated in, while the order of a pile's members stays part of its
  content.
- The key ledger's name count and digest sum, because an orphan name still
  affects which future mints are admitted.
- The retained undo history of rule groups, when undo is configured.

What the hash leaves out:

- Host-owned rows. They have no columns, and their facet hashes what it serves.
- Scratch storage, journal buffers, and caches. They save work without changing
  any answer.

`ComputeColumnHash` folds one column alone, and `AddRowTo` folds everything the
arena stores for one row into a running hash. A caller that keys a cache by a
set of rows folds each row through `AddRowTo` rather than reading values back.

### The bytes of one cell

`WriteCell` appends the canonical bytes of one stored cell to a buffer: its
key's name, whether it holds a value, the value, its behaviour override, its
clock, its observation stamp, its own audience restriction and the trait it
declares for itself. Two cells write the same bytes exactly when a reader of
both is shown the same cell, whichever arena, key table or slot holds each.
`TryNextCellSlot` walks a row's held cells as `TryNextCell` does and answers
each one's slot, and `WriteBehavior` writes a trait. A caller that must
identify what part of a row a reader is shown, such as a world's disclosure,
walks the row and writes the cells that reader may read, then digests the
buffer. It allocates nothing, where an export (`ToRow`) builds the row's
records. The bytes are for comparing and hashing; nothing parses them back.

## Export, import, relayout, and checkpoints

### Export and import

Definitions hold declarations and seeds. A running world reads columns through
`StateReader`; it never exports a second live row list for each tick. The
committed journal marks changed rows for publication. A world whose arena takes
a new layout publishes every document row whole in its next tick snapshot
(`WorldServer.TakeWholeCells`): a reader rebuilds its rows from the delivered
definition, which holds declarations and seeds, so a cell the arena carried
across and nothing writes again would otherwise read its declaration. `CaptureSnapshot` retains
columns, capacities and key names directly, and `RestoreSnapshot` binds stored
key ordinals to the restored catalog. Export is for document edits and explicit
read-back or save boundaries.

`ToRows` exports the document lane as the `StateRow` list a section serializes,
in catalog ordinal order. Each row's declaration (kind, envelope, domain,
traits, visibility) is carried from the row the arena was built over; only what
the arena stores is read back out of the columns. A host-owned row exports its
declaration alone, and a cell whose clock is all zeros exports no clock. Pool
rows are left out of `ToRows`; `ToPools` and `ToPairPools` export the pools with
their allocator state.

`TryLoad` is the inverse. It replaces the stored state of every row the list
names and keeps what the arena holds for every row the list omits. Every
refusal is decided before one byte moves: a row the catalog doesn't declare, a
kind or shape disagreement, a vector of the wrong width, a key no position
addresses, a duplicate key, or a value the row wouldn't admit. A refused load
interns no key names. A loaded cell with a timed behavior and no clock of its
own starts its clock at the load time. Derived boards are recomputed after the
load, whatever the list carried for them. `TryValidateLoad` runs the same
checks without changing anything.

Export followed by import is the identity over every row and cell field. A ring
is a useful case to keep in mind: `TryNextCell` visits its physical slots, while
`ReadWord` reads its history from the oldest push to the newest, and exporting
and rebuilding a ring keeps both its key ledger and its hash.

### Relayout

`TryRelayout` rebuilds the arena over a re-declared section and its new
catalog, carrying every value across by row name and cell key:

- A row both declarations carry keeps its values. A row the new declaration
  drops loses them. A row only the new declaration carries holds what the
  section seeds it with.
- A change to a row's kind or shape fails the relayout, and the reason names
  the row. Every carried value passes the same admission check a write uses. If
  the re-declared row won't admit a value, the relayout fails with a reason that
  names the row and cell, and the arena stays as it was.
- The whole committed key ledger crosses by name, orphan names included.
- The participant and identity lanes cross whole, because they belong to the
  host's session. `CopyLanesTo` copies them into an arena built fresh instead.
- Relayout waits for the outermost scope to close, because journal positions
  are layout-relative.

The per-row key-to-slot index and the change-walk scratch are rebuilt. Spans
handed out by `TryReadVector` alias storage the relayout replaces, runtime keys
must be resolved again through the new key table, and compiled keys stay usable
only if the new layout uses their source catalog. Retained undo history is
cleared.

### Checkpoints

A checkpoint captures what's needed to continue from where the arena stood.
The native snapshot is independent of row serialization. A complete checkpoint is:

1. `CaptureSnapshot`: admitted capacities, numeric and reference columns,
   vector storage and the complete key ledger, including orphan names.
2. The declarations the layout was compiled from. `RestoreSnapshot` restores
   the image into a detached twin of the arena first, and judges it there by the
   load validation and the relation check a seeded arena passes at creation; it
   rebinds stored member keys by name when the catalog's intern order differs.
   Refusal leaves the arena as it was. The
   restore is a committed change outside any scope over every row, so it ends
   every retained undo turn the arena held, as a scope restore ends those over
   its rows; the checkpoint's own history is imported after it.
3. The retained undo history (`ExportUndoSnapshot`), when rule groups keep
   one. See [Rule groups and turn undo](rule-groups.md).

A full snapshot, a scoped image and an undo history each restore raw column
positions, and each passes every position through the same admission before
writing it: a member key names an interned key, a member link and a member
count stay inside the row's capacity, a bit column holds 0 or 1, a cell behavior
is a defined one, text stays under the text ceiling, and a visibility passes its
storage limits. Whether a cell's value suits its row's declaration is checked
by the importer each door runs: the full restore's load validation, and the
undo history's row admission.

## Scoped replay images

`CaptureScope` retains selected plain document rows, their reservations, ring and
draw cursors, and stored cell metadata. `RestoreScope` restores their captured
reservations through the same admitted change of room a growth takes, so rows
outside the scope keep their slots. The restore is admitted when it runs, on the
administrative account, against the totals it leaves: its rows' room and the
image's visibility payloads in place of theirs, whether or not any room changes.
It never draws on play's allowance for the tick. An empty keyed
row without an explicit capacity can grow from zero to one cell and rewind to
empty; growth in an unrelated row stays live. Selected keys keep their arena-local
identities and newly interned names remain available to unrelated live state.
`CarryScope` moves an image to a replacement arena that declares the same rows,
matching its rows by name and its member keys by key name, and answers null when
the replacement lacks a row or a key; the host decides that the rows'
declarations agree before it carries one.

Validation checks the complete image against the layout it will restore before
changing any live column: its inventory, and every position's value under the
checkpoint admission above. It admits no change of room, so validating a
checkpoint's scope image never consults a host's admission. Timed, vector, host-owned and pool rows require a wider
continuation and are refused by name at capture. World replay cancellation or
refusal ends the active drive and discards an incomplete first recording, leaving
the runtime idle and checkpointable.

## Byte accounting

An arena has a single memory ceiling, `ArenaCapacity.MaxBytes` (64 MiB), and
everything a document's state occupies counts against it. `StateArena.Bytes` is
the measure checked against the ceiling, and `world.state` in Puck.World prints
the two side by side.

`ArenaLayout.Bytes` is the reservation the layout makes up front:

- each column over the rows that declare it, plus an eight-byte change stamp
  and a flag per reserved position for version settling; optional columns and
  their settle arrays allocate separately for each row when first written;
- the row, key-to-slot, and pool-occupancy indexes, and a fixed allowance per
  row for its layout record, counters, and key map;
- vector components;
- a text for every slot of a `Text` row at its 1,024-character ceiling.

It counts each row's reserved capacity. The gaps a moved row leaves and the
slack of the doubling backing storage are not counted. Because a row's earlier
rooms sum to less than its current one, the cell and vector sections span at
most about twice what the rows reserve, and the backing storage at most twice
the sections, until a checkpoint restore compacts the arena.

`StateArena.Bytes` adds what the arena retains beyond the layout:

- **Visibility payloads.** A visibility restriction admits at most 32 explicit
  readers, each at most 256 characters, and a `readersFrom` name at most
  `SafeName.MaxLength` (244) characters. The arena copies reader lists into
  immutable, tightly sized storage, so later edits by the caller can't change
  the admitted policy or its charge. It charges the actual bounded payload
  rather than reserving the largest policy for every cell. A cell's visibility
  is charged twice, since the declaration snapshot and the live column each
  retain it; a row's visibility is charged once.
- **Key names.** The key ledger's charge, described above.

A section that lays out past the ceiling is refused at the row that crossed it.
Construction, imports, and visibility writes refuse a total past the ceiling,
and an import is measured as a whole before any row changes. Key mints draw on
whatever the layout and visibility leave.

The counts beside the byte ceiling, such as `StateCapacity.MaxRows` (8,192 rows
per section), bound what one declaration may ask for and name the storage they
size. They're engine constants: none is a preallocated buffer, and a world
can't set its own. Several content areas that each fit comfortably on their own
can together pass a ceiling once they're merged into one document. When that
happens, the fix is to raise the engine constant that was hit, instead of
cutting one area to fit. [Limits and capacities](limits.md) lists every
ceiling.

### Where the bytes live

Every column that holds no reference is native memory the collector never
scans: numbers, member keys, presence bits, member links, clock fields,
counters, cursors, lane slots and drawn masks. So are the journal's record and
the arena's scratch leases of reference-free elements. Text, visibility and
observation columns stay managed, and so do vector components, because a vector
read lends the arena's own storage as memory to a value its reader may keep. A
host charges the native storage to its memory account by setting
`ArenaMemory.Account` before it builds an arena; Puck.World charges it to the
`state-arenas` owner that `host.memory` lists. `StateArena.Dispose` frees the
native storage at once. An arena dropped without it frees the same storage once
the collector finds it unreachable, so a holder disposes an arena only when it
drops it within one call, as a temporary.

## Serve only what an audience may read

`ExchangeFence` installs an `ArenaFence`, the readers an evaluation plays for,
and answers the fence it replaced, which the caller installs again when its
work ends. While a fence is installed, every member that names a row (by
ordinal, in a set, through a pool, an instance handle or an undo group) serves
it, to read or to write, only when every audience of the fence may read the row
by declaration; otherwise it throws `StateFenceException` before it reads or
writes anything, and latches `FenceFaulted` until `TakeFenceFault`. A member
that reads or replaces the whole store (a hash, an export, a snapshot, a load)
serves a fenced arena nothing, and the feeds (`TryReadMoves`,
`TryReadCellMoves`, `FlagOpenRows`) leave out the rows the fence withholds.
`Commit` and `Rewind` name no row and run whatever fence is installed.

`ArenaFence.Judge` admits a row from declarations alone: its policy, every
ordered zone containing its tokens, the token domain it is keyed over and every
row its clock is nested on must enclose every audience, and none of them may
carry cell policies. The arena
resolves a fence to one bit a row, once for the declarations it holds, so an
unfenced read pays one field load and a branch and a fenced one a bit test
more. The rule evaluator is the one caller
(a rule that plays for a reader).

## Rules for addressing shortcuts

On the tick path, the arena reaches cells by ordinal and interned key instead of
looking names up. These shortcuts follow a few rules, and any new shortcut has
to follow them too:

- **State stays bit-identical.** A shortcut changes only how a read reaches a
  value. The state hash of any world at any tick is the same with or without
  it, because determinism fixes the mapping from document and input to state.
- **Rules don't know the layout.** A compiled rule knows the catalog it was
  compiled against and nothing about how the arena lays rows out. Anything that
  depends on the layout lives in the layout and is rebuilt with it.
- **Every boundary sees the live values.** Rules read the arena. Plain addon cell
  writes reach presentation bindings through snapshot values; console read-backs,
  exports, checkpoints and document edits materialize immutable rows when needed.
  Declaration-only host work uses `WorldServer.Configuration`, which does not export values.
- **Absence reads the same way.** A board cell equal to the row's `Empty` value
  reads as present only when the row authored it, a declared keyed cell the row
  doesn't hold reads as integer zero, and an empty zone endpoint reads as absent.
- **Each caller uses one entry point.** A tick-path caller that reads by
  ordinal doesn't also keep a name-keyed call for the same read. The name-keyed
  entry points serve console read-backs, presentation bindings, and validators,
  which run outside the tick. A walk that reads what it visits takes the value
  from the slot it found (`TryNextLiveNumber`), never by resolving the key it
  was handed back to that slot.
- **A key spells an integer one way.** The integer a key's name spells is its
  canonical decimal (`Puck.Abstractions.CanonicalDecimal`): `7` and `-3`, never
  `007`, `+7` or `-0`. `CellKeyTable.TryKeyInteger` reads it from a per-key
  cache and is the exact inverse of `TryResolveIndex`, so a lattice cell, a
  ring slot, a body index and a participant key all agree on which key names
  which integer.

For the reasoning behind this design, see
State and the authoring language: decisions.

## Limitations

- The arena, its key table, and its scratch storage aren't synchronized. The
  thread that owns the arena performs every mutation and every evaluation.
- A write made while no scope is open can't be rewound. Open a scope before any
  change you might need to take back.
- A relayout can't run while a scope is open, and it invalidates runtime keys,
  vector spans, and retained undo history.
- `RowVersion` proves stored bytes unchanged; it says nothing about reads that
  depend on the tick or on a host facet.
- Exported rows don't carry orphan key names. A checkpoint that omits the key
  ledger restores to a different hash.

## Key types

| Type | Project | Purpose |
|---|---|---|
| `StateArena` | Puck.State | The columnar store: reads, writes, scopes, counters, hashing, export, and import. |
| `StateCatalog` | Puck.State | The compiled, immutable description of a section's declarations. |
| `StateDescriptor` | Puck.State | One declaration's lane, shape, kind, role, and marks. |
| `StateHandle` | Puck.State | A catalog-bound reference to one descriptor. |
| `StateLaneDescriptor` | Puck.State | The ordinal extent of one lane in a catalog. |
| `RowShape`, `RowShapes` | Puck.State | The storage shape axis, derived from a row's domain. |
| `CellKey`, `CellKeyTable` | Puck.State | Interned cell keys and the tables that mint them. |
| `ArenaLayout`, `ArenaRowLayout`, `ArenaColumnRange` | Puck.State | The column plan and each row's place in it. |
| `ArenaColumn` | Puck.State | The storage columns a journal entry names. |
| `ArenaJournal`, `ArenaJournalEntry` | Puck.State | The undo record of open scopes. |
| `ArenaCapacity`, `ArenaOptions` | Puck.State | The arena's byte and journal ceilings, and its lane widths. |
| `ArenaTime` | Puck.State | The tick pair and dynamics rows a live read or write evaluates against. |
| `ArenaScratch` | Puck.State | Working buffers an evaluation borrows and returns. |
| `ArenaMemory` | Puck.State | The memory account an arena's native columns, journal record and scratch leases are charged to. |
| `StateReader` | Puck.State | The (row, key) → value computation over a document's rows. |
| `IStateReader` | Puck.State | What every host answers during evaluation, including the arena and the tick pair. |

## Next steps

- [Topologies and boards](topologies.md): how lattice rows get their cells and
  adjacency.
- [Reads and expressions](expressions.md): how a rule reads the arena.
- [Host and extend the state engine](hosting.md): how a host wires the arena
  into its own mutation boundary.

## See also

- [Rows, cells, and values](data-model.md)
- [Rule groups and turn undo](rule-groups.md)
- [Limits and capacities](limits.md)
