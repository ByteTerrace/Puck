# State and the authoring language: decisions

The choices behind [the state and language programme](../plans/state-and-language.md),
each with the problem it answers and what follows from it. A current contract
lives in the manual; a decision here is why the contract has the shape it has.

## The rebuild

**D1 — One store.** The old substrate held state three ways: a document, a
frame over it, and per-transform copies. A columnar `StateArena` is the
runtime truth for every cell in the document lane and the per-participant
lanes; the document's row list is its serialization, produced by export and
consumed by import; a hypothetical is a journal scope on the same arena, and
installing a mutation is committing one. Search, the browser session, and the
server run the same code over the same structure, so there is no second row
store, no frame host distinct from the host, and no transform with a
document-path twin. A host-owned row is one a document project declares as
served by a named facet: the arena holds its descriptor and no columns, a rule that reads
it names the facet in its needs, no rule writes it, the arena hash excludes
it, and its owner (the server, for the physics lattice) folds it into the
world hash itself. Only `Lattice` and `Slot` shapes may be host-owned, because
a host can serve those without an ordering contract; other shapes wait for a
case.

**D2 — One cell representation and one shape axis.** One enumeration
describes what a cell is, not four. `CellValue` is a closed union with one case per
`CellKind`, written to the repository's `[Union]` pattern so "what is a union
here" stays one grep, and the arena stores each kind in its own column set. A
vector case carries opaque bytes, with the typed view owned by
`Puck.State.Vectors`. `RowShape` (`Slot`, `Keyed`, `Ordered`, `Lattice`,
`Ring`) is derived once from the authored domain and is the only shape
enumeration; the participant role is a field on the descriptor. `StateEnum`
joins the document model, so a symbolic value is validated on write and
decompiles to its member name.

**D3 — Capabilities are types.** A rule reaches a host through typed facets,
never booleans or self-reported lists. `IStateReader` carries only what every host
answers (the arena, the catalog, the tick pair, the bound-key context, the
per-evaluation scratch) and one question, whether the host advertises a facet.
A document project declares its facets as interfaces; an operand or effect
that needs one names it in its type and receives it as a typed argument, so a
fact cannot reach a facet it did not declare and the compiler records a rule's
needs from those type arguments alone. Admitting a rule to a host compares its
needs against the host's advertisement and refuses by facet name; the same
needs drive scheduling.

**D4 — A rule firing is atomic.** One firing is one gate opening for one
iteration binding, and every effect it produces lands in one journal scope
that commits when every required effect succeeds and rewinds otherwise, with
the rewind one counted refusal naming the effect. The edge latch records the
crossing either way. An arm that leaves the arena is queued during the scope
and preflighted before it commits, in the order the arms fire, each against
what the arms before it would leave. Such an arm is one of two kinds, and the
atomic promise covers one. A transactional arm (a placement or HUD row) is
committed with the firing in two phases: the host prepares the firing's
transactional arms as one unit before the scope commits, where every gate that
can refuse them runs and a refusal rewinds the firing, and installs the
prepared unit after the commit through a step that cannot refuse. A delivered
arm (a cue, a pose, a body motion, a save) fires after the commit; a delivery
that refuses is one counted refusal that undoes nothing and stops no later
delivery, and the promise does not cover it. One class cannot serve both:
rollback can be promised only for an effect whose install is prepared before
the commit and cannot refuse after it. A `transaction` is a savepoint
inside the firing: a refusal inside it rewinds the savepoint, `onFailure` runs
in the firing's scope, later siblings continue, and the firing commits if they
succeed; a refusal inside `onFailure` or a later sibling rewinds the whole
firing. There is no `attempt` group: the inventory found no shipped rule with
a refusable transform at a non-first position, and the six candidates were
partial firing by accident.

**D4a — One publication boundary, and one proposal behind it.** A value written
in the arena reaches everything outside it through one routine, which installs
the rows that moved and then settles every consumer that keeps its own copy of
a value: the routine a value mutation also ends in. A consumer is added there,
never to one of the doors a value can arrive through. What a publication
installs is composed by a step that installs nothing, and a preflight judges
that same proposal, an open scope's writes included, so what a firing was
judged against is what its commit installs. Its cost follows the rows that
moved, by per-row versions, and not what the document declares.

**D5 — Ordinal addressing at runtime.** A compiled read or write addresses a
row ordinal and an interned cell key; a key minted at runtime is interned in
mint order, which is deterministic, and exported as an ordinary cell. Names
appear in exactly two places: the catalog that resolves them at compile time
and the replay and console boundary that renders them back.

**D6 — One comparison semantics.** Gates, bindings, and effect sources lower
through one value source and compare exactly: an Int cell against a fractional
literal widens to the fixed carrier, so `score > 2.5` means `score >= 3`, the
compiler folds it to that form before the program runs, and `puck lint` prints
the folded form. `compareState` and `compareValue` are two spellings of one
comparison. No shipped source compared fractionally against an Int cell, so
nothing argued for a looser rule.

**D7 — One expression IR.** Operand syntax binds to `ExpressionProgram`, the
postfix program a world document holds. A kinded constant fold compiles the
same syntax to that program and uses the rule compiler's arithmetic.

The rule compile context owns a typed program graph for its catalog. `ProgramGraph`
interns operations by kind, immediate, resolved operands and ordered children.
`CompiledProgram` derives the postfix view for analysis from those nodes.
`ProgramClosures` emits executable nodes from the graph. `ProgramReuse` assigns
a frame slot when an earlier evaluation of a stable subexpression dominates a
later use and the subexpression costs more than the store and load replacing it:
three or more nodes, or one cell read that resolves its key through the key
table. The slot carries the raw result, halt and absence provenance.
Branch bodies, bound calls, and fold members open their own regions. The gate
can reuse a completed expression across the two sides of one comparison.
`RuleEvaluator.ReadSources` can reuse a completed source while gathering the
inputs to one effect. A fresh set of source reads follows every effect, since
proposals can change arena values before the firing commits.
A rule `local` is a slot the evaluator fills when a Level gate first reads it
(before an Edge gate), or when the firing opens, and lowering always emits it as
written: `local x = e` read by a gate's later condition costs what `e` written
there does, since a gate that closes earlier never computes it. A `let` read more than
once, or inside a fold, keeps its binding too. The rule compiler alone places a
*bound read* across authored locals, lexical bindings, and direct uses
(`RuleCompiler.CompilePlaced`), because
only it holds the facts that decide whether a read may move: every arm's write
set (`IRuleEffect.CollectWrites`, which reaches every cell of a row that evicts),
the rows an arena recomputes from a written row (`StateCatalog.DerivedRows`), how
a read selects its row and key, and its absence and fault policy. A bound read is
one read of a fixed document row's cell, under a literal key or the binding's own
`$each` or `$member` key, that no effect of the rule can write. It is never
absent and never faults, and no write lands between the setup and any read, so
it answers the same at every use. A `local` or a `let` holding one bound read,
and a `local` or a `let` holding another binding (an alias, propagated first),
compile alike. The compiler prices a layout that reads in place, the authored
slots, and layouts that share reads in slots. It tries reads in row and key
order. `CompiledRule.CostBreakdown` prices the resulting program, including
the cost of a fold body for each cell its row can hold and the phase where each
local runs. A slot for a read the check already needs can add a load to that
check when it reduces total work. A slot for a read only the firing needs must
keep the check at or below its former price. The price follows the meaning,
and it must be: the tick allowance carries rules by price
(`RuleTickAllowance`, `WorldRuleHost.Spread`), so a unit between two spellings of
one rule would change which rules fire on a metered tick. A local over a read
that can be absent or fault (a computed key, a family selection) is not a `let`'s
meaning: absence idles the rule at its setup, where the `let`'s read refuses its
effect, so it keeps its slot. A substituted read is the local's own compiled
operand, never reprinted syntax, so no enclosing binder captures it, and a
consumer that answers absence (`??`, `isAbsent`) reads an authored local's
unheld cell as zero. A lexical read carries the initializer's absence provenance
to its own consumer. Only a use that reads zero for an unheld cell can share a
rule slot. A key binding keeps the local ordinal it addresses. `RuleExtension`
keeps every local ordinal visible to its declaration and declares its additional
write and restore reach and the phase that evaluates its locals. Its final
compile runs once and the compiler checks the returned effects against that
reach. Placement runs after composition and the authored locals' validation.
A literal read of the sole cell of a slot row uses its position. A literal key
in a keyed row pays for the slot map lookup a cold or invalid plan needs. A key
fact prices its own resolution (`IRuleKey.ResolveCost`). A live zone selector
with a pre-gate check carries any lexical initializers needed by that check.
`ExpressionOperators` supplies operator spelling, arity, kinds and cost to
the parser, compiler, folder, printer and evaluator. The world decompiler
prints programs as source through `ExpressionSpelling`. The cartridge format
uses canonical infix at its document boundary.

**D8 — Projects by concern, one layer.** `Puck.State` holds the model, arena,
catalog, reader, hash, the authored rule vocabulary, the expression IR's data
model, the fact base types and the four families, and the enums `Puck.Physics`
shares; `Puck.State.Rules` the front ends, folder, compiler, evaluator, latch,
budget, and dataflow; `Puck.State.Generators`, `Puck.State.Vectors`, and
`Puck.State.Search` what their names say; `Puck.State.Topology` the board-query
and pattern-automaton layer over an arena — rays and board shapes through one
span kernel, and the compiled pattern machine's walk over an arena-read
word. Compiled lattice adjacency, tilings, and the pattern
algebra's own authored tree stay in core: a lattice row's column layout, a
board's inverse recompute, and a `.puck` pattern's infix parse and print each
read that declaration from inside `Puck.State` itself, so moving it would put
a core file's own compile or import path on a reference to the project meant
to depend on core, not the reverse. Each project declares the engine-services
layer and the reference graph is a DAG the architecture gate checks: core
references only abstractions, assets, and maths; topology, vectors, and
generators reference core; rules references those; search references rules.
Nothing in `src/Puck.World*` names a state type it did not name before except
through the facets of D3. Topology never references generators: a Penrose
patch takes its drawn start tile as a value.

Body action and shaping gates also compile to `GateToken[]` and run through
`RuleEvaluation.Decide`. `ActionGateOperand` reads the host's `IActionGateFacts` facet; the World
resolves its body vocabulary and validates its scope in `BodyActionSpecFactory.CompileGate`
and `WorldDefinitionValidator`. A scoped vocabulary can disable core predicate fallback,
so only its registered leaves compile; Boolean structure and short-circuit lowering stay
in `RuleCompiler`. The lane's recency slots are allocated before lowering, in authored order,
and pure fact reads leave the same state whether evaluated eagerly or skipped.

**D9 — The extension seam keeps its four families.** `OperandFamily`,
`EffectFamily`, `KeyFamily`, and `PredicateFamily` keep their registration
shape and JSON discriminators. A family's compiled fact declares the facet it
reads, an effect fires against the arena, an irreversible arm declares itself
and is deferred to commit, and no family declares `AllowsTransaction`, because
every firing is a scope.

**D10 — Every world has an authored source.** A world is authored as `.puck`,
and a `.world.json` is a cache that `puck compile` derives from it
([a derived product is a cache](engine-design.md#a-derived-product-is-a-cache-never-the-truth)).
The lowered shape changes where the model does, with no read-side tolerance for
an old one. The tracked `.world.json` files that remain are quarantined under
`experimental/`, fixtures whose subject is the JSON document shape itself
(`tests/Puck.World.Tests/RoundTripDocuments`, the Dashboard portal's workspace),
or documents that still owe a `.puck` source compiled when needed:
the browser-parity presentation document is a
world in its own right, not a shape fixture.

**D11 — Rule groups are runtime constructs.** A fixpoint group evaluates its
members one pass per tick and closes when a pass changes no row version in its
write set, with an authored pass ceiling whose breach is a counted refusal
naming the group; a staged group holds a cursor over ordered steps that
advances when a step's effects commit, stalls on a refusal unless the step
declares `skip`, starts on an authored trigger, and has a terminal stage.
Group progress is checkpoint state beside the latch, hashed with it, never a
row. `stabilize` and `workflow` lower to these groups, and generated rows
carry a mark (D13) so those spellings stop refusing.

**D12 — Families are catalog ranges, and reductions fold.** A declared family
compiles to a contiguous ordinal range, so a live family index is an arena
read and a bounds check, and `$zones[i]` resolves through a family rather than
a per-rule string list; ordered and keyed member rows are admitted, and a cell
set over such a family is its members' current keys. The IR has a `Fold`
instruction that reduces a family in O(n) at evaluation, priced as n times its
subprogram, so `all`, `any`, `count`, and `sum` never unroll into tokens.

**D13 — Generated state is not authored state.** A row the runtime or a
lowering synthesizes carries a `Generated` mark; console listings, HUD
bindings, the decompiler, and the schema treat it as implementation detail,
while the hash and checkpoint still cover it.

**D14 — Boolean-closed algebras, spelled once, over three carriers.** The
compiled pattern already compiles sequence, choice, intersection, complement,
and bounded repetition by Brzozowski derivatives into a bounded machine over
at most 32 numeric symbol classes, with no external regex engine. The same
operator vocabulary spells patterns in `.puck`, cell sets (a family, a board, a
zone, or a filter over one), and match facets read from one derivative walk.
A match walks its word from the first letter on every read and keeps
nothing between reads: each read re-reads the whole word off the arena, so a
remembered prefix state would save only steps that cost no more than the read
that precedes them.

**D15 — Verification is replay of exported state, not hash equality.** With
one execution path there is nothing to compare against itself, and the
arena's hash differs from the frame's by construction. The comparable
artifact is the canonical exported state document after a fixed scripted
input sequence, replayed at a fixed code version: `puck test --reproduce` runs
a world twice and compares the exports byte for byte. A deliberate change to
the operator table or to the state's meaning moves the export and is
re-recorded in the change that makes it (AGENTS.md rule 4). Work units are
exact, because they are counted, not timed. Wall time is a measurement read on
a quiet machine, useful as a before-and-after comparison within one change,
and never a recorded threshold a later run must stay within.

**Search.** A position is keyed over the rows its plan names, not the whole
arena; a tree job's draw seed is an authored plan field; chance nodes and
per-seat scores refuse by name until their package lands.

## Capacities

**K1 — Two real limits, one semantic allowance.** Per-document memory bounds
and one deterministic semantic work allowance refuse work for a reason an author
can inspect. A count survives only when it names the storage it sizes or the
allowance share it bounds. Admission, execution, search, and reports use that
one allowance; a unit that cannot fit refuses atomically or resumes from a
complete continuation at a defined boundary. Physical headroom is measured
separately and never chooses authoritative prices from the executing host.

**K2 — A buffer sized by a document is heap, grown once.** No `stackalloc` is
sized by a topology's cell count, a token count, or an expression's length
times its nesting; 4,096 cells is 96 KiB on the stack and sixteen times that
is 1.5 MiB. Scratch is leased from the arena's own growing buffers
(`ArenaScratch`, a `ScratchContext`), returned in order so a nested evaluation never writes over its
caller's, and is covered by the allocation laws after warm-up. It is the
arena's own rather than `ArrayPool<T>.Shared` because leases nest by element
type: an expression that calls a function or folds a family rents a second
value stack while the first is open. The shared pool serves only the first
rental of a size class from its thread-local slot and takes a per-core locked
stack for the rest, which measures about four times a depth-indexed buffer for
three nested 64-word leases. A single small lease is about twice the cost, and
leases of thousands of elements cost the same either way, because clearing
them dominates.

The [engine job-system plan](../plans/engine-job-system.md#per-job-and-per-partition-scratch) extends
K2's single-owner scratch contract: fixed partitions independent of worker
count, declared read epochs, partition-owned scratch and explicit borrowing
and handoff, stable commit, allocation, key-minting and draw order, and snapshots
only at publication boundaries. Residency, caches, and jobs reserve from one
physical byte-accounting owner rather than adding competing budgets.

**K2a — The memory bound is trait-admitted storage, in bytes.**
`ArenaLayout.ColumnsOf` reserves optional columns only for declared traits:
text, clocks and behavior, visibility and observation, draw cursors, phases,
and row-shape links. There is no per-slot provenance column. Layout bytes count
the columns actually admitted, indexes, vectors, and bounded reference payloads;
`StateArena.Bytes` adds bounded declaration and live visibility payloads.
Pair pools allocate `MaxLive` slots with explicit endpoints, rather than the
Cartesian endpoint universe (`StateCatalog`). Layout overflow refuses before
allocation, and construction, import, growth, and writes all enforce the byte
bound. See [byte accounting](../reference/state/arena.md#byte-accounting).

The journal has its own byte ceiling, including retained overwritten payloads.
It is checked between effects: an effect completes its member writes, then a
firing over the ceiling refuses and rewinds atomically.

**K3 — A set of cells wider than a word lives in a board row.** An expression
value stays one 64-bit word and the bit operators stay generic Int operators.
A cell set over a board of any size is a board row, one cell per cell,
combined with `boardCombine` and the cell-set algebra at a width taken from
its topology. `$board:mask`, `writeSet` from an Int cell, and the search's
`Legal` row remain the convenience for boards of at most 64 cells and say so.
No second value kind enters the expression language.

**K4 — Generator drawn masks stay 256 wide.** They are a format in three
places and nothing presses on them.

**K5 — A match answers where, never what.** The pattern algebra keeps its
bounded derivative machine with intersection and complement, so it gains no
captures. A match reports the position and length it matched at, and a rule
reads the cells at offsets from that position.

**K5a — Token-set writes are pool iteration.** `for each` snapshots the pool's
original live, generation-checked handles, and a typed field condition selects
the noun to rewrite. The matching writes share the rule firing's atomic scope,
so a later refusal restores them together. `writeSet` stays a board-cell
operation; giving it a second token mode would duplicate the pool iterator and
its lifetime rules. Separate noun rules remain separate firings in game
authorship.

**K6 — Undo is scoped and admitted.** A retained journal segment belongs to a
declared set of rows. A turn that wrote outside the set cannot be undone, and
a group that declares undo may hold no irreversible arm and no host-owned
write, refused at load. The retained ring is state: hashed, checkpointed, and
dropped by a relayout. Undo carries no engine policy of its own: who may undo
is the gate of the rule that fires `rewindGroup`, so one world lets the player
undo, another requires both seats, and a third never opens the gate. Depth is
bounded in bytes by the journal ceiling, refused at load naming both figures
when a declared depth's worst-case turns cannot fit; there is no separate
count of turns.

**The document journal's undo is the acting principal's own, admitted as its
edits were.** `world.undo` and `world.redo` toggle only entries the acting
principal authored, so a seat may run them and a binding may name them. The
authority asks of the step what it asked of each edit: every mutation it
toggles passes the one admission door again, so a principal whose grant was
narrowed can no longer undo what it can no longer write, and a recipient undoes
only a write whose whole footprint it still reads. A source edit can rebuild
any section, so undoing one needs the operator and Mutate over every section.
This is the document's edit history, not K6's rule-scoped journal, whose gate
stays the author's rule.

**An undo's restored document passes the one install door.** A full undo
stages the document it restores as a load and a mutation stage theirs
(`WorldDocument.TryStageInstall`), so it refuses, before live state changes,
what they refuse: an enabled addon row with no addon host, more derived face
screens than the boot reserved, a render envelope that does not fit, an input
mode selection its owners cannot take, and a state section that does not load
into an arena. Undo once skipped the first four and threw part-way through an
install on the fifth. Each refusal is right: the document undo restores was
live once, so one of these holds only when something outside the journal
changed since (the host lost its addon host, or one of the World's own entries
replayed differently), and installing that document would leave the world in a
state no other door allows. The step undoes nothing and says why. A replay that
fails for a principal who is not the operator is told only that a later edit no
longer applies, since the entry that failed may be another principal's.

A pending retained segment may span ticks; an ordinary arena journal scope never
does. Settled passes with no retained writes consume no history. A successful
rewind suppresses its group for the rest of that tick. Pool reservations count
the columns their mutation doors can reach; ordinary rows also reserve their
mutable metadata. Checkpoint imports use the same storage plan.

**Pool body bindings are logical enum mappings.** One `properties.carriers`
declaration maps every member of a pool field's enum to a named inhabited
placement, a local seat, or detachment. It compiles to field and placement
ordinals. The live generation supplies the current field value; a released
instance cannot retain an attachment. Generation-pinned document attachments and
raw physical body-index fields have no parallel runtime path.

**Every ceiling is per document, counted after modules expand.** A module
used twice counts its rows twice; a pool counts its rows once and its capacity
in the budget; the refusal names the module instance that crossed the ceiling.

**A rule's working value is a `local`.** `bind` collides with the input
system's bindings and chords, authored in the same sources, and `let` is the
language's compile-time constant, so a `let` inside a rule would read as
evaluated at compile time. Declare it with `local name = expression` and read it
by its bare name. The compiler assigns its scratch slot in declaration order.

**Go ships at 19×19.** A 9×9 answer would rest on the 256-cell set the pattern
algebra lowered to; C2 widened that carrier for reasons of its own. The game
station plays the full board ([the rules](../../worlds/standard/games/go/rules.puck)
and [the station](../../worlds/standard/games/go/station.puck)), and Go does not
wait on engine work.

## The language

**P1 — The document is the truth; a surface owes it two things.** Every
construct that writes an authored row or value lowers to the document and
prints back from it, and `compile(print(compile(source)))` equals
`compile(source)`; such a construct without a printer is not admitted. Two
things print from a document, and nothing else does: `world.save`, which writes
a changed value or a new row into the source that authors it and leaves every
other character as written, and `puck decompile`, which imports a hand-written
JSON document no source authors. Neither ever prints a row a construct
generated: a save refuses an edit to one by name, and a hand-written document
holds none. So a construct that generates rows (`ground`, `test`, a
composition's `world`, `border` and `door`, an aliased `use`) is written in
source alone, like the compile-time layer, and prints back from nothing; a
generated name it leaves in a document is refused by name. A rule scope's
members are authored rules under a joined name and still print back. Nothing
else about a surface is a contract: names, keywords, and shapes change freely,
rewritten across the sources with no alias.

**P2 — Two layers, reshaped differently.** The vocabulary layer (`rule`,
`table`, `pattern`, `local`, a gate, an operand) is a projection of the
document and reshapes by changing its one description. The compile-time layer
(`let`, `module`, `for`, `function`, imports, units) exists only
in the source, is evaluated away, and reshapes by rewriting the syntax tree. A
decompiled document shows the expansion; a saved one keeps the layer as
written, since a save edits only the changed nodes.

**P3 — Formatting is printing.** The formatter parses a source and prints its
tree, comments and blank lines included, so it cannot produce a source that
means something else. A formatter that splits `next{12}` across lines stops
the source compiling, and one that unindents a wrapped `export` list silently
empties it.

**P4 — Operands are grammar.** The colon channels (`$reduce:count:…`,
`$match:…:distance[…]`, `$history:row:age`, `$bind:`) were strings the state
compiler parsed, and where authors met literal-only arguments. They become
function forms in the source and structured nodes in the document, so nothing
anywhere is a string with its own grammar.

**P4a — A string is text.** A call argument that holds a name, a cell key, a
value expression or an enumeration word is written bare, and one that holds
text is a string literal; the document model says which, so no list of
members is kept beside it. The same holds for an object literal's property
and a block's property line: lowering carries the model type each value
fills, so a member is classified where it stands rather than by the call
that happens to hold it. Two spellings of one argument made every reader
carry both and let the quoted one hold a grammar of its own (`"$local:x"`),
which is what P4 retired everywhere else. An interpolated string computes a
token, never a program: a loop mints `piece{i}`, which no bare word can say,
so the string is a name's or a key's whole value, or an atom inside a bare
expression (`pieceCell[$"piece{i}"]`). An expression built as text was a
second spelling of every expression, read in the document's dialect, opaque
to the tools that read a bare one, and open to whatever syntax a hole
computed; an atom's result is one name or one number by construction. A
compile-time binding is read by its own name inside a bare operand and
shadows a row of the same name; an enumeration word is never shadowed, and
one bare word that is a key is never a binding. The innermost binding wins: a
rule's `local`, a lambda's parameter and a pool binding hide a document
constant of the same name where they are in scope, for lowering, hover and
go-to-definition alike (`SyntaxScopes`). Inside a rule, a spliced rule
template's parameters and a compile-time loop's variables are inner to the
rule's locals, so a template body reads its parameters first, then the
calling rule's locals, then document constants (`DocumentScope.RuleBinders`).

**P4b — Where a binding's text stands decides what it is.** Templates pass a
row to their rules by its name, so a compile-time binding holding text names a
row in a rule. The same binding also carries plain choices (`stock: "sealed"`),
and the rule reads which one it is from the place it is read: compared by `==`
or `!=` with a text literal, or written to a `Text` row, it is its text, and the
comparison folds at compile time; read anywhere else (bare, indexed, folded, as
an effect's row, or compared with a number) it names the row its text spells.
An interpolated string in a comparison stays a computed name, so the row a
binding names is still reachable there (`$"{mood}" == "calm"`). The rows a
world declares never decide the reading: a template's rows carry computed
names known only once the whole world has lowered, so a rule asking which rows
exist would read one way or the other depending on where its call stands, and
would change meaning when an unrelated row of the same name appeared. The text
literal is what makes the comparison one of text, as the destination's kind
makes an assignment one, so the two readings follow one principle
([the reference](../reference/dsl.md#a-binding-that-holds-text-in-a-rule)).

**P5 — One door.** Every consumer that compiles a source calls the same entry
point with the same options; a harness that compiles a source differently
from `puck compile` hides the difference until a game uses the construct it
touches.

**The shape the other plans demand is a module language over a closed
vocabulary.** Eight plans need composition, five need sources of hundreds to
thousands of rows, three need costs and errors traced back to the authored
line. So: modules with typed parameters and export lists, instantiated under
an alias with names rewritten locally, nesting; functions and modules
compile-time, total, and evaluated away, while a cartridge procedure is a
document row that exists at run time; generators legal wherever a list is;
payload by reference; records and pools; and kept out, a second scripting
language inside state, game nouns in the grammar (they are libraries), cost
refusals, and a graph language.

**Construct distance.** A built-in construct maps to one document member and
prints back locally. Sugar that would need to recognize a cluster of rows
means the document lacks a member, and the member is added (`ruleGroups`,
`pools`). Anything larger is a module.

**Two kinds of instance.** A module instance exists at compile time, fixed in
the document, its rows copied per alias, costing document size. A pool
instance exists at run time, claimed and released, one set of keyed rows with
a capacity, its rules written once and run per live instance, costing per-tick
work bounded by the capacity. They compose: a module may declare a pool and
take one as a parameter. Claim and release are effects, whether the cause is
a join or a rule, and the firing rule's gate is the authority. An unclaimed
instance is absent, not empty.

**Pool storage uses fixed identity slots.** Single pools reserve their declared
slots; pair pools reserve `MaxLive` slots with explicit left and right endpoint
columns. Endpoint-universe size validates possible relationships but does not
size storage. Claim and release never shift another instance. Handles include
generation, snapshots visit live slots in order, and free-slot scans and
dependent-pair release remain bounded, charged work.

**Pool generations are continuation state.** Releasing a slot advances its
generation even while the slot is dead. The arena hash therefore includes the
generated generation row: a reclaimed generation-one handle and a fresh
generation-zero handle have different future stale-handle behavior and are not
the same simulation state. Replay, checkpoint, and rewind preserve that row.
Tests that compare logical live contents may project the live set, but the
authoritative hash never discards allocator continuation.

**Latch bindings always hash both generation lanes.** A latch distinguishes a
released instance from its replacement even when their slot and visible values
agree. Its canonical binding shape includes left and right generations for every
entry; ordinary bindings use zero. Keeping one shape avoids a world-dependent
hash format. Reordering insertion does not change the latch hash.

**Nothing runs inside another world.** Worlds link by federation; modules nest
at compile time; a link (`border`, `door`) is one declaration generating both
halves; each world has its own budget. What follows a player is what
`identity { }` declares, because the owned identity is what the hand-off
already carries, so nothing is marked as travelling.

**The spellings.** Statements are keyword-led blocks: the keyword at the start
of a line is what the construct table, a diagnostic, and a reader key on, and
composability comes from parameter kinds (`Module`, `Pool`, `Row`, `Gate`).
The alternative, every declaration a value (`let cabinet = module(…) => { }`),
is more uniform but makes every line an expression to evaluate before knowing
what it declares. `template` folds into `module`: `use` with an alias
instances, without one stamps; `import` brings names into scope and `use`
makes instances. A rule over a pool names its instance on the rule line,
because the name is what the body reads. A source with `world` statements
emits several documents and one with none emits one; there is no separate
file kind.

**Tests are worlds.** A `test` block lowers to a generated document, so the
runner is the engine's own boot, verdicts are state, a failing test is a
world one can open, and the same test through both hosts is the parity check.
C# keeps the engine laws; a shipped game's behavior is pinned in its own
language.

**An import's export surface is its own, never transitive.** A document that
imports another does not automatically re-export what that inner import
exported: the inner document's `exports` are consumed and stripped when the
outer document composes (`WorldModuleExports.TryTake`), so the outer document's
host binds only what the outer document explicitly names in its own `exports`
(or `export` statements, which merge with `exports { … }` blocks).

- *Options weighed.* (1) **Explicit surface** (chosen): an import exposes only
  what it exports itself; forwarding an inner import's name is an explicit
  re-export (such as `worlds/standard/standard.puck` re-exporting `skin`'s
  `crt`, and `worlds/standard/walker.puck` re-exporting it again).
  (2) **Transitive surface**: an import automatically unions its own imports'
  `exports` into its own.
- *Attack closed.* Transitive authority leakage (confused deputy across module
  boundaries). At MMO scale, a district or casino kit imports internal helpers
  (locks, timers, bank ledgers, camera springs) that export `actions` or `reads`
  so the kit itself can drive them. Making exports transitive would hand every
  host and sibling import write authority over those internal helpers with no
  way for the kit to encapsulate them. Explicit re-export keeps every import a
  capability boundary; merging repeated `exports { … }` blocks and admitting
  `export` inside templates removes the intra-document boilerplate without
  weakening the cross-import boundary.

**One export rule for `use` and imports (owner).** The owner's ruling:
"Enforce for both: one rule for `use` and imports. A module that writes no
`exports` becomes private. Instances that read unexported names must add them
to the kit's `exports`, and the refusal names which ones." A `use … as`
instance's host reads only what the module exports, exactly as a document
import's host does, and a module without `exports` exposes nothing to either.
Today the `use` expansion (`WorldDocumentEmitter`) validates a module's exports
against its declarations and strips them without enforcing them on the host;
the build is open in [module ownership and contracts](../plans/open-items.md#module-ownership-and-contracts).

Author-facing work belongs to the existing language packages. Their remaining
cross-host and scenario gaps live in [the state and language plan](../plans/state-and-language.md).

### The importer chooses which fragments supply defaults

A world stands on its own and builds from the modules it imports. The official
world imports the gallery set alongside the day and exposure modules. The set
supplies a studio look, and the day changes its air and key light. The importer
can write individual disputed values in its own body or mark the set import
with `defaults` and let ordinary imports refine it.

The precedence belongs to each import site. Treating the last import as the
winner would make moving an import change unrelated settings. Marking individual
values as defaults in their defining module would require authors to change that
module before reusing it in a new context. Explicit tiers keep the neutral
default. Peers must agree or the importing body must settle the named conflict.
The mechanism supplies no look or setting. It uses the ordinary overlay rules
between tiers, including keyed row refinement.

An import is a module that binds only what it exports, whichever tier it
sits in, so a world composing another world's pieces reaches only their exports
(the authors' worlds compose the gallery that way). The exception is a
`defaults` import of a world by a document that is that world: the imported
document writes a `documentId`, and the importer writes the same one or none.
That is the world refined (its tests, its saved deltas, the resume wrapper),
which reads the world's own names, so it lends the importer, and the imports
beside it, every name it declares. Identity marks the relationship rather than
the tier, because a `defaults` import of another world's pieces only orders
values and must keep their encapsulation. A fragment such as `gallery/set`
writes no `documentId`, so no importer, with an identity or without one,
reaches past its exports. One import form with two tiers carries both relationships,
so a document names everything it composes in one ordered list.

Enums travel with the document that defines them. Before lowering a world, the
compiler reads the enum definitions supplied by its imports, so the
ordinal used by a rule comes from the vocabulary the world composes. Keeping
each enum declaration in its owning module lets the module and its callers
share one member order. An enum is a declaration, so a library declares one at
its top level and hands it to its importers with its templates, transitively
and under any alias: the standard's chess rules import their vocabulary
(`games/chess/types.puck`), and a world that imports the rules names
`PieceKind.Queen` in its own rows with that one import. See [document imports](../reference/dsl.md#composing-document-imports).

### Ergonomic is optimal

The owner's ruling: cost depends on what a document means, never on how it is
spelled. A `for`/`map`, a template, a fold or a `let` costs no more than the
hand-unrolled, pasted or literal form it replaces, so no author ever writes a
clumsier form for speed. The surface language may keep several spellings where
each helps authors, but all lower to one canonical form: the compiled document
and its derived identities (bake, rule program, instance buckets). Uniformity
lives there, so it never constrains expression, and a capability is removed
only when nothing an author could want is lost. A spelling that costs more is a
compiler or engine defect, never a style note.

After lowering finishes, compiled JSON puts each object's `$type` discriminator
first and orders its other members by ordinal name. Arrays retain their order.

Confidence comes from three instruments:

- a spelling-equivalence corpus, in which pairs that mean the same compile to
  identical documents, identities and counted work. A pair whose canonical form
  is decided by the rule compiler compares compiled rules and their prices
  instead (a `rule-` pair): a `local` stays in the document as written, and the
  compiler decides whether its read is written in place, so a `local` and a
  `let` over one cell's read differ as documents and agree as programs;
- cost attributed in `world.budget` to what the author wrote;
- a log of where authors (the games, the debug world, agents authoring from
  prompts) hit walls or reach for clumsy forms.

**The designs the owner chose from the debug world's audit.** An audit of the
debug world's sources listed the gaps (G1 to G17), and the owner chose the
recommendation in every case. Each lowers to the existing canonical form and
is proved by a spelling-equivalence pair
(`tests/Puck.World.Transpiler.Tests/SpellingEquivalence/`):

- **G1, G2:** `base with { ... }`, shallow, from a library `let`.
- **G3, G8:** `function name(p) = expression`, inlined into values and gates.
- **G7:** a total such as a world's body capacity is derived by the engine,
  and the hand-summed totals go.
- **G13:** canonical form first: a zero member that means none is omitted.
- **G14:** constants fold; a template's body splices into a rule body.
- **G15:** a `let`'s object refuses a quoted enum word (PUCK110).
- **G16 (the owner's ruling, confirmed):** a creation's mirrored halves are
  written once, each limb a template over `side`, with nothing new in the
  language. The owner kept side templates as one general mechanism already in
  use everywhere, and declined a `mirror` construct over a set of shape rows,
  which would have emitted the reflected copies at compile time, though three
  lanes had hand-mirrored three creatures. The Moth's body (`pilotArm` and
  `pilotLeg` in `worlds/gallery/avatars/moth/body.puck`) and the power suit
  (`suitArm` and `suitLeg` in
  `worlds/standard/equipment/power-suit/chassis-shapes.puck`) are written this
  way, and so is every later creature. The [modeling authoring
  plan](../plans/modeling-authoring.md#the-decisions) records the decision
  beside its other designs.
- **G17:** one lowering for a write whatever names its row, key or value: an
  interpolated name is a write target wherever a literal is, a local or a
  `for` variable resolves in every argument of a call form as it does in the
  sugar, a compile-time string on a right side is text, and the export list
  takes the backquoted name.

G7 is the one still open, in [the state and language plan](../plans/state-and-language.md#s9--the-authoring-consensus).

### One arithmetic

A compile-time expression means what the same expression means written where
it lands. The language has one arithmetic, the rule evaluator's
(`ExpressionArithmetic`), run at compile time by the rule compiler's constant
folder in the kind of the place: `7 / 2` is 3 where an Int is read and 3.5
where a Fixed is, whether it is written there or read through a `let`. A `let`
therefore carries its expression, and each place that reads it gives it a kind:
a rule operand receives the expression itself, so the rule compiler decides it
as it decides one written in place, and a cell's value in a row of kind Int or
Fixed folds in that kind. A rule operand evaluates a binding once per kind,
at the first read of that kind in each evaluation of the declaring scope.
An element of a compile-time array or record read
into such a place carries its expression the same way. The expression a let
carries has no kind, so it is closed once per compile and kept beside the let's
value (`DocumentWritten`): every place of a kind, template expansion and
importing document that reads the let shares that closing, and a call the let's
value already evaluated is not evaluated again for it. Every place the document
itself reads (a size, a range bound, an index) holds a real and keeps the
document's real arithmetic, so a count computed from real geometry floors a real
quotient. A let whose real arithmetic has no value is no error until a place
reads it, since a place of a kind may give it a value or fault differently; and
a row that writes no kind takes Int from a whole value only where Int arithmetic
gives that value, so the kind inferred holds the value it was inferred from. The
enforcer is structural: every kinded fold goes through
`RuleCompiler.TryFoldConstant`, so there is no second evaluator to disagree with
the first.

### A function is passed and inlined

A `function`'s or a template's parameter may be given a function, which the body
calls as `f(x)`: a lambda, a declared function or builtin named bare, a parameter or `let`
holding one, or a call of a function whose body is a lambda, which captures that
call's arguments. Every call inlines the function's body where it stands, in a
document value, shade program, rule operand or cartridge operand. The passed
form compiles to the same result as the expanded expression.
`DocumentLowering.CallableOf` is the one walk from a name or an expression to
the function it stands for. `InlineCall` guards expansion by declaration.

- *Options weighed.* (1) Function values that inline (chosen). (2) Lambdas only
  as collection builtins' arguments, so a function's data travels as a record or
  flattened parameters: the gallery tree's bark took six `flute*` parameters
  through `barkSurface` and `treeBarkRow` to say where its hollows are. (3)
  Functions first-class at run time, held in the document or a GPU program.
- *Evidence.* A shade `relief` and `gradient` already took a lambda, and the
  shade lowering already followed a name to one, so (2) was a wall where the
  machinery stood. With (1), wood.puck's `barkFace` takes `hollows` and
  limbs.puck's `braidFlutes` makes it; bark rows that pass none fold the
  hollow to zero and carry no flute arithmetic in their programs.
- *Attacks closed.* A function never recurs, however it is handed on:
  `ExpandFunction` refuses a call of a declaration already expanding, keyed by
  the declaration node, so `h(h)` under any name is refused by name rather than
  by a depth limit. A function read as a value is PUCK042, which says it is
  inlined where called. (3) would put a second evaluator in the document and the
  GPU program; nothing needs one while every function a document passes is known
  at compile time.
- *Limits.* Each destination admits its own operations. A passed builtin
  follows the destination's rules for a direct call.
- *Ruling.* Ergonomic is optimal, above.

**Expansion, expression evaluation and binding evaluation share a nesting budget.**
`DocumentEvaluationBudget.Expand` counts active expansions of templates,
loops and conditionals. `Enter` counts nested expression evaluation and
`Detach` adds a binding level to the same budget. Memoized bindings and
inferred dimensions report the additional depth their evaluation reached.
`RunLowering` reserves the stack needed to enforce those limits on every host.

### The authoring consensus

The owner asked for the language to genuinely improve, with big changes
welcome: "Our main goal is for the language to truly grow and improve." The
work and its order are [S9](../plans/state-and-language.md#s9--the-authoring-consensus).

- **One expression language.** A gate is any expression; `and`, `or` and `not`
  are operators. The predicate grammar, the kind suffix and the
  `((e) == 1 : Int)` idiom go; `compareState` and `compareValue` are the
  emitter's lowering choice. Truth conversion, short-circuiting, absence and
  kind inference are specified before the old grammar is deleted, and only
  provable 0/1 uses of `&`/`|` migrate.
- **A local reads where it is written.** A rule's locals evaluate in the order
  the source shows, or a reading the source would mislead is refused.
- **One bracket rule.** `row.key` is a literal key and `row[expr]` evaluates its
  expression. Names resolve lexically, a function only in call position, and an
  unknown bare word is an error, never a literal key.
- **Every condition is that expression**: HUD visibility, placement responses
  and element text included.
- **`self` is the body a condition is for (owner).** In an action it is the
  actor, in a HUD or binding the seat's body, in a camera or view the body it
  follows; a sweep's binding stays `each`, and a binding of the same name
  shadows it. It replaces `$body` and the `"state.<row>.$body"` path, and an
  action's effects are rule assignments (`space = 0` lowers to `setState`).
- **A seat's bindings and HUD are named, never chosen by position (owner).**
  `playerDefaults { bindings: <overlay> hud: <panel> }` names them; with one
  overlay or panel declared it is the one, and with several and none named
  the compile refuses, listing them. Import order decides nothing, as the
  defaults tiers below already rule for values.
- **Compound assignment in world rules.** `-=` lowers to `addState` with a
  negated operand, keeping `+=`'s envelope; the destination key is evaluated
  once.
- **Names, not numbers.** Bodies, spawns, kits, cameras, machines and screens
  are named by the feature that declares them and allocated by the compiler;
  built-in reads become dot reads on named subjects (`liftCar.y`).
- **One composition construct (owner).** `template` folds into `module`; `use`
  instantiates and `import` brings declarations only. A feature is one module,
  owning its sections and identities, and can be instantiated twice. The owner
  confirmed it ("Template folds into module."): the corpus's templates become
  modules and the `template` keyword goes.
- **A compile-time `if` is decided by what it reads (owner).** An `if` in a rule
  body whose condition reads only compile-time names expands at compile time,
  as `for` does, and may hold locals and nested rule statements; one whose
  condition reads state stays a runtime conditional. No keyword marks the
  difference ("Allowed implicitly.").
- **Tests say what a player does and when a claim holds.** Steps are typed
  calls on the existing verbs, checked against their signatures; a bare
  expectation holds at the end and `eventually` marks one that holds on some
  tick, reporting its witness tick.
- **No JSON showing through.** Keywords are contextual, sections take arrays
  directly, and noise fields take defaults. A colon in front of a literal
  container reads as the container (`palette: [ ]` is `palette [ ]`), one node
  the printer writes without the colon, so neither spelling is refused
  (ergonomic is optimal); a binding keeps its colon.
- **State sugar is complete**, so no source writes `row { }`; `: Kind` is
  always allowed.
- **One rule grammar for worlds and cartridges**, each target refusing what its
  machine cannot do. Cartridge rules take whole expressions over compiler
  temporaries, and their variables are `slot`s.
- **One world-authored authorization declaration** produces an addon's requests
  and its grants. An imported addon's requests never authorize themselves.
- **Creation shapes share the world's axes** and take unit-bearing rotations.
- **`function`**: compile-time, inlined, non-recursive; a parameter may take a
  function ([a function is passed and inlined](#a-function-is-passed-and-inlined)).
- **Saving edits the source.** `world.save` rewrites the source tree, so a save
  keeps `let`, `for` and modules. That work decided P1's printer: a save prints
  only changed values and new authored rows, so the decompiler's read-back of
  generated rows (ground, test, composition links) went, and P1 now covers the
  constructs that write authored rows. The printer wraps long lines. A save
  keeps the simulation's state as authored, so promoting live cells to seeds is
  its own verb: `world.save.state <table>...` writes only the named plain data
  tables the loaded root authors, and refuses a generated, imported or computed
  one by name.
- **`sql { }` is deleted.** It is a second spelling of rows and rules that never
  printed back.

### A value follows its clocks by nesting keys

A keyed scalar's key may hold keys of its own on another clock, so one value
follows as many clocks as its keys nest. Exposure by altitude is keys on the
viewer's height whose ground keys hold the day's keys
([exposure.puck](../../worlds/gallery/exposure.puck)). Each axis is an authored
`timeline.clocks` row (a tick, a state row, the viewer's distance from a point
or along an axis), so a new axis is never engine work.

- **Options weighed.** A second track joined to the first by add, multiply,
  maximum or minimum is a vocabulary of its own, for scalars only and one level
  deep. An expression clock over other
  clocks would read clock names through the state IR, whose names the module
  namespace renames as state rows, and would add a second presentation
  evaluator. A signal graph of named curve rows would move every composed value
  away from the field it fills. Nesting needs no new vocabulary and no new
  evaluator: a key's value is read by the bindable's own converter, and the
  mirror resolves a nested key through the same keyed read.
- **What it gives up.** A nested table blends between its keys, so the exact
  maximum of two curves is not a spelling. The debug world's uses are blends
  that reach the same values on the ground and at the seam.
- **Section keys.** A member that keys a field itself keeps its keys over a
  section's keys on that field (`WorldRenderKeys`), so a world overrides one
  field of a template's day cycle by keying it, and nests the template's own
  curve (`skies.puck`'s `sunIlluminance`, `nightStars`) where it wants the day.
- **Invariant and its door.** Every reader resolves a nested key through
  `WorldStateMirror.Keyed`; every nested clock is found by `WorldKeyedValues`
  (the validator's key times, the projection's clock list) and
  `WorldClockReads.Note`. A rate and an ordered value refuse nesting, since
  neither has a sound reading of two clocks.

### Physical units are checked dimensions

A unit an author writes gives a value a physical dimension: `3m`, `8m/s`,
`9.8m/s^2`, `lm/m^2`, or an annotation, `let reach: m = 3`. The compiler
infers the dimension of each expression a field receives from its syntax: a
product multiplies dimensions, a sum, a comparison, a choice and
`minimum`/`maximum`/`clamp` need agreeing dimensions, a rounding keeps its
argument's, and `sine` and `cosine` take an angle or a pure number. A bare
number is free: it takes the dimension of what it is added to and is read in
its field's own unit, as it always was. A value whose proven dimension is not
its field's is PUCK025, one carrying a dimension into a field that admits none
is PUCK024, and two dimensions meeting where they must agree are PUCK137.

- **Why a field table alone is not enough.** Converting each unit-bearing
  literal against the field it sits in checks the literal, not the value: it
  admits `2m * 3m` into a length, refuses `cosine(60deg)` inside a position, and
  has no way to write a speed.
- **Zero runtime cost.** The check reads syntax and changes no number; a unit
  converts to its canonical unit where it is written (metres, seconds, lumens,
  candela, kelvin; an angle in degrees where its field holds degrees and in
  radians everywhere else, which is the only unit a field's context decides).
- **Where it stops.** Anything the rules do not cover (a member read, a record,
  a call to an author's `function`, a collection builtin) infers as unknown and
  is never refused, so the check refuses only what it has proven wrong. Each
  model member's dimension (including compound dimensions such as `m/s` and
  `rad/s`) comes from `WorldModelShape` / `[DocumentUnit]` carried through
  lowering; template and function parameter annotations and creation-local unit
  `u` remain [open items](../plans/open-items.md#authoring-units).
- **Door.** `DocumentDimensions` is the one judge, called by
  `DocumentLowering.Evaluate` once per expression a field receives;
  `UnitConversion` is the one table of what a unit measures and is worth.

### One region, written once

A place is a placement's region, and every system that covers an area names that
placement rather than copying its box: a navigation area marks the ground under
it (`placement`), and a navigation domain takes its whole extent from it
(`region`, grown by `margin` on every side), so moving a district is one edit
([city.puck](../../experimental/debug-world/city.puck)).

- **Options weighed.** A compile-time `let` holding the box and handed to a
  place template and a domain template would also make it one edit, but the
  compiled document would hold copies, so a live edit to the placement (World
  Studio dragging a zone, `world.row.set`) would leave the ground behind, and a
  tool reading the document could not see the relation. A reference keeps one
  truth at run time, as the navigation areas already did.
- **The derivation.** A region-bound domain's corner is the region's floor plan
  less the margin, its width and depth the plan plus twice the margin in cells,
  and a surface searches its ground over the region's whole height (the baseline
  at its centre, the band its half height). The region must be a static, unturned
  box on the domain's cell grid; anything else is refused by name.
- **Door.** `WorldNavigationDomains.Of` resolves every domain, and every reader of
  a domain's extent (the population's compiled domains, the validator, the flock
  and motion checks) reads it there; the section no longer offers its rows
  unresolved.
- **Not yet covered.** An ambient audio bed is a sphere with its own centre and
  radius, and no residency region exists; each takes the same `region` reference
  when it is built ([open items](../plans/open-items.md#authoring-units)).

### Expression semantics

A condition converts its result to truth: numeric zero and absence are false;
nonzero Int and Fixed values are true. `and`, `or` and `not` produce Int 0 or 1.
`and` reads its right operand only when the left is true; `or` reads it only
when the left is false. A skipped operand neither reads state nor faults.
Their operands may use different numeric kinds, and arithmetic over mixed kinds
widens as [numeric kinds](#numeric-kinds) states. Both operands must still name declared values
at compile time. Other arithmetic keeps its existing absence propagation; use `??` to
provide a missing value or `isAbsent` to test it.

A fault in an evaluated gate conjunct closes the whole gate, under negation and
disjunction too, through the shared gate evaluator. Ordinary rules, group
triggers and conditional effects obey the same verdict. Thus `(not (1 / a > 0))
!= 0` and its printed truth condition both stay closed with `a = 0`, reporting
`Arithmetic`; printing cannot turn a failed comparison into a firing.
A fault is not a false: closing the gate means the rule does not fire, never
that the gate read false. So anything that remembers a verdict keeps the last
one it read successfully. An `Edge` rule whose gate faults neither fires nor
re-arms (treating the fault as false would re-arm it and fire on recovery), and
a world decision that faults keeps its choice and its interrupt edge and runs
no `onNoChoice` (treating the fault as "no choice" would turn it into an
answer). An effect that faults refuses the whole firing, except inside a
`transaction`: there the fault is a refusal of the savepoint as D4 describes,
so the savepoint rewinds, its `onFailure` runs and the firing can commit; a
fault in `onFailure` refuses the whole firing. `onFailure` is the authored
refusal arm, not a reading of the fault as false. A firing's
verdict covers everything the firing decides: the arena scope, the edge latch,
a decision's choice and the arms it queued commit through one door after the
verdict is in, or not at all.

The mechanism is [one outcome, one evaluator and one journal](#rule-faults),
with its precise behavior and examples in
[Reads and expressions](../reference/state/expressions.md#constant-folding-and-faults),
[Rules and firing](../reference/state/rules.md#make-a-firing-atomic) and
[the host boundary](../reference/state/hosting.md#the-install-boundary).
The printer elides a numeric truth test only when its operand reparses as the
identical test. Explicit compound expression boundaries remain, because fact
comparisons have special absence and infinity semantics.

From weakest to strongest, operators bind as: conditional `?:`, `??`, `or`,
`and`, prefix `not`, equality, ordering, `|`, `^`, `&`, shifts, addition and
subtraction, multiplication and division, arithmetic prefix operators. Thus
`mask & flag != 0` compares the masked value, and `not x == y` negates the
comparison. Parentheses override that order.

State declarations and earlier locals determine operand kinds. Numeric
literals take the expression's carrier; an Int carrier rounds them to even,
while a comparison against an Int cell keeps its exact threshold. Comparisons
and truth operators yield Int even when they read Fixed operands. An unconstrained
integral expression infers Int; a decimal spelling such as `1.0` selects Fixed
for an unconstrained expression. A gate converts its result to truth without
a kind annotation.
Rule locals run in declaration order before the rule's gate and effects, so a
local may stand anywhere in the body and the gate and every effect read every
local. A local may read earlier locals, never a later declaration or itself
(PUCK146, which names both locals as written), which keeps the runtime's
evaluation order visible where it matters: between locals.

### Numeric kinds

Int and Fixed (Q48.16) meet in one rule: a conversion the compiler inserts
never loses precision, so it either is exact or is refused by name.

**Row kind (owner).** `table x: Fixed { a = 2 }` and `table x { a = toFixed(2) }`
lower to the same row and value. An annotation allows a value of its own kind or
one that widens exactly to it. The formatter and decompiler put the kind in the
header, where it applies to every cell and still describes an empty table.

- **Int widens to Fixed implicitly.** Wherever Fixed is expected (a write, a
  record field, a function argument, an arm or operand beside a Fixed value,
  either side of a comparison), the Int value is shifted left 16 bits exactly,
  without floating point, and a value past Q48.16's range faults instead of
  wrapping (`RuleCompiler.ImplicitConversion`, `ExpressionArithmetic.TryUnary`).
- **Fixed never narrows implicitly.** An Int destination refuses a Fixed value,
  a fractional literal included, and the refusal names `toInt(value)`, which
  truncates toward zero. Truncation is the precision change, so the author
  writes it.
- **Fixed context reaches the operations under it.** A Fixed destination,
  comparison operand or arithmetic operand computes its numeric subexpressions
  in Fixed before they run, so `clock >= (h / 24)` keeps the day fraction when
  `h` is Int. An Int quotient truncates only in Int context. Discrete
  operations are boundaries: an Int-only function (`pair`, the bit functions),
  a comparison, a truth operator and an explicit `toInt` compute in Int, and
  only their result widens.
- **Mixed comparisons compare exactly.** An Int and a Fixed side compare in
  Fixed under every spelling: `compareValue`, an expression, and a
  `compareState` between two cells. A `compareState` between two cells whose
  kinds differ and are not Int and Fixed (a Text or Bool cell against any other
  kind) has no common kind and is refused as `ComparandKindMismatch`. A lone
  fractional literal against an Int side stays
  D6's exact integer comparison, including under a declared Int `compareValue`,
  so `score < 0.5` is `score <= 0` in both spellings.

The reasoning: widening is exact and deterministic, so admitting it costs
nothing and removes `toFixed` noise from every mixed formula, while a context
that silently truncated (computing `h / 24` in Int and then widening the zero)
would move a gate without the author seeing why. A program whose reads and
destination share one kind computes in that kind, and where kinds mix, the only
implicit change of value is toward the exact answer.

### Rule faults

Every authored evaluation returns an `Outcome`; the fault is a case of that
value, rather than a status register beside it. `Outcome` and `Resolved<T>`
default to faulted and expose their value only through `TryFinite` or
`TryNamed`. Absence is a separate value: truth operators convert it to false,
`isAbsent` and `??` answer it, and other consuming arithmetic returns absence.
At a gate comparison, both source programs run before combining their answers;
a fault on either side takes precedence over absence and stops the gate
before negation or disjunction. A fault is absorbing, rather than an unknown
that Boolean logic can recover. `RuleEvaluation.Decide` owns that combination.

The old status-register approach required two channels to agree by convention.
A nested success could overwrite a shared fault variable, the register lived
on an arena that installation could replace, every deciding caller had to
remember to poll it, and a read-side flag could not order latch and decision
writes. The correction removes those mechanisms: the evaluator
(`RuleExpressions.Evaluate`) returns each child outcome as a value, and `RuleEvaluator.Commit` reads the
proposal's `FiringDecision` once. Faulted and fires are distinct cases, with
no faulted-and-fires combination.

There is one token interpreter. `RuleExpressions.Evaluate` takes an
`EvaluationFrame`; `EvaluateDetached` enters the same loop for the closed
consumer list in `OutcomeDetachedAllowlist`. Computed addresses lower into
tokens ahead of the operand, and `RuleExpressions.ReadOperand` resolves all
declared `IRuleOperand.Addresses` before handing the operand `ResolvedKey`
values. A failed address cannot become a successful read through a second
evaluator. `RuleExpressions.FoldWord` likewise owns per-token pattern programs,
including host match read-back. Pricing follows those executed tokens through
`RuleWorkBudget.ExpressionCost`; computing an address must cost its actual
work, even when correcting that price makes a document exceed its budget.
An ergonomic spelling and its unrolled equivalent owe the same work.

Atomicity covers everything a firing decides, not only cells. Latch bits,
decision bindings and group progress enlist through `IJournalParticipant`
and `ArenaJournal.RecordParticipant`; `StateArena.Rewind` restores all of
them at every nesting depth. A separate proposal copy installed at commit
would not restore a child firing when its parent search or savepoint rewinds,
and would make the state library know host-private decision types. The generic
journal participant avoids both problems. A `transaction` handles its body's
fault as a savepoint refusal and then runs its authored failure arm; a fault
in that arm still refuses the whole firing.

`RuleEvaluator.FireEffects` keeps a decision's binding, common effects and
option effects in one scope, using `IFiringPrelude` and `IFiringContinuation`.
The continuation checks the pair against what the common effects propose to
install, rather than today's population. `WorldRuleHost.ProposedPairLive`
composes queued document rows and calls `WorldPopulation.ReconcileKeeps` with
the open arena. `WorldPopulation.Reconcile` runs over live or forecast slots,
so structural reconciliation, cell-driven counts and census clamping have
one implementation. The forecast precedes the option's own consequences and
assumes counts settled at this commit; actual tick publication can occur later.
The [host reference](../reference/state/hosting.md#the-install-boundary)
owns those limits and the W11 examples.

The arena commit is the rollback boundary. Arms declare sources and reuse
`EffectFiring.Values` at preflight and delivery, so delivery evaluates nothing
against an arena a document install may have replaced. Input selections
prepare while refusal can rewind and apply after commit without refusal
(`WorldServer.ValidateStateTransaction`, `WorldServer.CommitStateTransaction`).
Transactional installation is non-refusing by contract; delivered effects can
refuse only as counted failures that undo nothing. A throw past commit remains
an authority defect, not something a second rollback mechanism can conceal.
Proposals are serial, under the tick's authority gate, and do not cross
snapshot publication; parallel execution would need partition-owned journals
and scratch plus an ordered merge.

Types alone cannot stop a caller ignoring `TryFinite`'s bool or treating every
verdict except open as closed. `OutcomeAnalyzer` in `Puck.Analyzers` supplies
the compiler-symbol checks: `OUTCOME001` refuses discarded outcomes,
`OUTCOME002` refuses unchecked extraction and one-case verdict tests,
`OUTCOME003` closes detached evaluation to its allowlist, and `OUTCOME004`
refuses address resolution inside an operand. These are Roslyn build errors,
not a `puck scan` rule. The [analyzer reference](../reference/state/hosting.md#outcomes-analyzer)
owns exemptions and limits: a stored bool never read, a literal arena read,
wrong finite arithmetic or a detached consumer's incorrect fault arm still
needs review. A default frame is refused at runtime, not made unforgeable.

The behavioral witnesses are indexed in
[Rule-fault examples](../reference/state/rules.md#rule-fault-examples).
[The rule-faults packet](../plans/open-items.md#rule-faults) holds the remaining generation, scratch,
source-timing and measurement work only.

### The state review

The owner asked for a critical review of the state system as a whole, beside a
usage audit of where the engine misuses or bypasses it. The work is
[S10](../plans/state-and-language.md#s10--the-state-review). No determinism
defect was found; the weaknesses are structural and economic.

- **One live store.** The arena is the only live gameplay state, read through
  one reader and published from the journal's changed positions. A definition
  holds declarations and seeds and is materialized only at export and edit
  boundaries; a checkpoint snapshots the arena itself. Traits a live read needs
  move into the catalog or columns, so no tick reads the document. Opaque
  machines and native cores keep their own snapshot owners.
- **One write door.** Rules, addons and host cell operations commit through one
  grant-checked transaction that carries a batch and is atomic; post-commit
  deliveries (sound, network) are named as such. Reads use bound handles, and
  every addon read and change delivery is checked against per-recipient
  disclosure. A bound address never caches authorization.
- **Readback answers from the reader's projection.** Query existence, candidate
  counts and row summaries carry only disclosed cells. `Omit` hides counts too;
  authoritative arena sizes and hashes are operator diagnostics. Pattern
  readback uses that same projection for its word and attribute dependencies,
  rather than refusing based on the presence of withheld cells.
- **Appearance chosen by state is a projection,** never a document edit:
  placement responses and deals derive from state, and only colliders whose
  geometry changes are updated.
- **Charge what is used.** No column is reserved or priced on a row that does
  not declare its trait; the unused provenance column goes; a growable row
  charges its growth deterministically; relationships do not reserve a
  Cartesian universe; removing or evicting a cell never materializes or shifts
  more than it must.
- **One deterministic work allowance,** priced by what a world declares and
  does ([costing](#costing)), refusing atomically or resuming across ticks, beside memory and
  journal bounds. The uncertified reference-cycle model is deleted. Measured
  per-world reports establish headroom against 16.7 ms; they do not replace
  deterministic refusal, which untrusted mods require.
- **Everything that steers the future is hashed and checkpointed with it**:
  input-hold history, edge histories, portal occupancy, the machine-binding
  memo, the music clock, and a running addon's continuation (gameplay
  continuation in arena rows, or its guest captured), so a live modded world can
  checkpoint.
- **Rewind restores a complete continuation**: rows, pool generations, owned
  latches and progress, draws and an explicit clock policy. Firing scopes stay
  for speculation, gameplay undo is rebuilt on that bundle, document-edit undo
  stays distinct, and `world.history` stays the editor's time travel.
  Scoped row reservations rewind through the full snapshot relayout mechanism;
  growth after capture is reversible, including a zero-capacity keyed row.
  Refusal leaves no active drive or partial first recording behind.
- **Entities are records in pools**: the one entity noun, with a reference cell
  kind persisting pool, slot and generation, `forEach` over a pool, in-place
  reloads, and native integer-indexed storage instead of string-keyed
  generated rows. Seats are entities too: a rule can evaluate per seat with
  `$seat` bound.
- **Edges are values** (`previous`, `rose`, `fell`) with specified sampling,
  absence and undo semantics, stored only for rows read that way; a facet a
  rule reads is versioned so the rule can skip; rule order an author relies on
  is an explicit phase or dependency.
- **Key names are reclaimed** deterministically once nothing references them,
  with generation-safe identifiers.
- **The row stops being a kitchen sink**: rare traits are optional facets stored
  where declared, and disclosure policy is evaluated per recipient while its
  future-affecting inputs stay authoritative state.

## Rule evaluation is proportional to change

Authored rules run in document order, and the order is the semantics: a
committed firing is visible to the next rule's gate. The engine makes that
order cheap without changing it: a rule's schedule names what its judgement
depends on, the host versions what it owns, and a change pushes the rules that
read it onto a due list, so a tick visits the rules something moved for and
not every rule ([the state reference](../reference/state/analysis.md#skip-rules-whose-inputs-havent-changed)
describes each part as it runs).

**The invariant.** An evaluation the scheduler elides is one the in-place
evaluation would reproduce bit for bit, and a sweep the due list leaves alone
is one the in-place sweep would reproduce: the same bindings, the same verdict
for each, the same latch and the same `maxFirings` spend. Two doors enforce
it, both reading one declaration, the rule's `RuleSchedule`:

- `RuleEvaluator.VersionsMatch` keeps a verdict only when the schedule is not
  volatile, the tick is before the verdict's deadline, and every dependency the
  schedule names reports the version captured with the verdict.
- `RuleDueList.Follow` turns the same declaration into the readers a move
  reaches, and the two feeds (`Drain`, `ApplyFactMoves`) route by that index
  and nothing else. Each dependency carries its granularity: a row by how the
  judgement reaches its cells (`RowReach`), a host fact by the scope it is read
  for (one scope, the body bound to `$each`, or the whole source,
  `FactRead.Whole`, which any move of the source reaches), and what decides a
  sweep's bindings by a declaration of its own (`SweepSet`, below).

A dependency a schedule cannot name keeps it volatile, and a volatile rule is
judged every tick. Nothing the scheduler keeps enters the state hash
(`RuleLatch.AppendStateHash` folds only the edge bits), so every cache can be
dropped at any time without moving a hash.

**Where the guarantee rests.**

- A judgement is the locals, live rows and gate, never the effects
  (`RuleDataflow.CollectJudgement`), so a schedule's completeness rests on that
  walk reaching every operand a judgement reads, nested programs included. A
  new operand that evaluates a program of its own needs the walk extended
  (`RuleDataflow.CollectOperandFacts`).
- Every row version moves through one door, `StateArena.BumpRowVersion`, which
  feeds the due list; adoption marks every row moved.
- A sweep's binding set is a dependency like any read. An in-place sweep
  judges a key that joined, so an Edge over it can fire with no gate input
  moving, and closes the edge bit of a key that left (`RuleLatch.EndSweep`),
  which the state hash reads. So whoever chooses a sweep's bindings declares
  what the choice reads as the schedule's `SweepSet`, in one place per kind:
  `RuleEvaluator.SetOf` for a keyed row, a row family and the live bodies, a
  host iteration's `RuleIteration.TrySchedule`, and `IRuleOwner.TryScheduleSet`
  for a rule kind a host evaluates itself. The declaration's builder has no
  member that leaves the granularity unsaid: a row is named for its members
  (`SetReach.Members`: only a key joining, leaving or moving changes the set)
  or for its values too (`SetReach.Values`: an interaction's carriers are the
  bodies whose tag cell reads nonzero, so a held cell's write changes its
  pairs), and a host fact for one scope or for its whole source. A kind that
  declares nothing is swept every tick.
- A move of a set makes a rule due in full, except a sweep over bodies: its
  next visit compares the bodies it binds with the bodies its last visit bound
  (`RuleDueList.SnapshotLive`), judges the ones that joined and closes the
  bindings of the ones that left, so a set move has only to bring that visit
  about. Who moved is never taken from what a feed reported, and a body whose
  departure is reported while its sweep runs is closed by the next tick's
  visit, where the in-place sweep's end closes it.
- A firing ceiling couples a sweep's bindings: a binding is judged only while
  the bindings before it have spent fewer than `maxFirings`. A binding the due
  list leaves alone must therefore answer idle, so a binding whose outcome
  spent under a ceiling stays due (`RuleEvaluator.SweepBinding`), a settled
  Level firing included: it is met every tick, answers fired through the
  version door without running, and is counted.
- A host fact's version is derived from the value its read answers, never
  recorded by a writer: `WorldRuleHost.RefreshFacts` marks the facts stale, and
  the next read compares each body's pose, facts and liveness with the last
  derivation, so no door that moves a body can forget a version. The evaluator
  refreshes before each family's walk and after any firing that delivered an
  arm, the only rule-time work that changes host state. The placement table's
  version moves at its one writer (`WorldPopulation.RebuildPlacementOrdinalTable`).
- A replaced arena, or a latch whose scheduler caches were forgotten
  (`RuleLatch.SchedulerEpoch`), marks every rule due.
- A deadline is every gate comparison of an affine tick expression with a side
  that reads no tick, wherever it sits in the gate (`RuleDeadline.Find`): a
  gate is a Boolean function of its comparisons, so while none of them flips
  and no read moves its answer stands, and the wake is the earliest flip. A
  pace written `$tick >= since + pace` inside an `or` costs nothing until it
  comes, where a counter a rule bumps every tick wakes every reader every
  tick. The affine proof bounds every varying intermediate's
  carrier and keeps an absent input closed until a dependency moves or a
  carrier runs out. An unproven wake gives tick 0, which no skip trusts. An
  affine tick equality can fire for a single tick, so the firing allowance
  always judges it on the tick it is due.

**Considered, and set aside.**

- *A Rete network over cells* is a second evaluator beside
  `RuleEvaluation.Decide`, stores partial matches for gates that are a few
  comparisons, and has no answer for effects with refusal and rewind. Rows are
  already the join keys, and row versions give the delta without the memories.
- *Rules as a dataflow (differential) program*: effects are imperative writes
  under a journal with refusal, transforms and irreversible arms, and
  expressing them as operators over difference collections changes what an
  author writes.
- *Declared-access parallelism with reordering* (Bevy, Unity) changes
  rule-read semantics and needs a per-partition journal, key minting and pool
  claims. It is the later path once the kit-transaction redesign lands, with
  the hazard analysis (`RuleHazards`) as its conflict graph.
- *Wall-clock budgets per rule*: a timing is not deterministic and not
  comparable across machines; the sheet prices in work units.
- *DBSP's delta idea, kept as open work and not set aside.* The state-of-the-art
  audit placed version-pushed rule scheduling ahead of the engines it compared, and
  proposed one extension: per-key versions in the moved feed, so a keyed sweep's
  due set is the keys that changed. It applies the delta to the due list and
  leaves the evaluator alone, so it does not meet the objection to a
  differential program above ([the plan](../plans/state-and-language.md)
  holds the step).
- *Speculating the due list's gates on the pool*, committing in order, costs a
  fork's dispatch and join, a partition-owned evaluation context and
  version-validated reuse. On the debug world most evaluations that still run
  belong to volatile rules or fire, so only a few tens of non-firing versioned
  gates a tick remain, which is less than the fork. It is revisited when
  `world.budget.rules --spent` shows hundreds of non-firing versioned
  evaluations a tick in a world that needs them; any speculation reuses
  `RuleSchedule` and `VersionsMatch`, never a second dependency map.

## Rules over sets

**Decided.** "For every member of a set where a condition holds" is one rule
with a `forEach:` naming the set and a `when` naming the condition. The rule is
compiled once and priced once, with the set's priced size as its multiplier;
each member is one binding of `$each` (and of the `each` participant
reference), judged in a defined order and latched on its own, so an Edge fires
once per member's crossing. The sets are the ones the engine already sweeps,
each with one compiled home:

| Set | Spelling | Order | Priced at |
|---|---|---|---|
| A keyed row's keys | `forEach: row` | cell order | the row's room (`RuleCompileContext.RowCapacity`) |
| A zone table's entries | `forEach: $zones` | table order | the entries |
| Every live body | `forEach: $bodies` | ascending body index | the body capacity |
| Every body a player holds (a local seat's, an admitted visitor's) | `forEach: $players` | ascending body index | `localSeats + networkPlayers` (`WorldPlayerIteration`) |
| The bodies inside a place | `forEach: region(placement)` | ascending body index | the region's `capacity` (`WorldRegionIteration`) |
| One step's input events | `forEach: inputEvents(owner)` | admission order | the events one step admits (`WorldInputIteration`) |
| A pool's live instances | `rule name for each x in pool` | slot order | the pool's capacity |

A host adds a set by compiling a `RuleIteration` (`RuleCompileContext.CompileIteration`),
never by adding a second sweep to the evaluator. A set whose keys are body
indices says so (`RuleIteration.BindsBodies`), and the due list then visits it
per body, as it visits `$bodies`: a move of one body's fact, or of the cell its
key names, reaches that body's binding alone, a move for a body outside the set
the sweep last bound reaches nothing, and a move of the set itself (its
`TrySchedule` dependencies) reaches the bodies that joined or left it. So a
rule about a place costs, tick by tick, one visit when an occupant does
something or a body comes or goes, never one per body that moved anywhere. A
channel read for the body bound to `$each` moves by that body
(`WorldRuleHost.DeriveChannels`), so a press or a toggle is judged for the
player whose input moved.

**Options weighed.**

| Option | What it is | What it closes | What it leaves open |
|---|---|---|---|
| A. One rule per member, generated by a compile-time `for` | A copy of the rule for each body index or seat, a literal in each | Nothing new to build | N lines priced N times; a member the loop's range misses (a visitor admitted into a slot the loop did not assume) is never judged; a rule that names a seat as a literal is refused in a world with fewer seats |
| B. A new `for every x in set where c` statement | A second spelling with its own lowering | Reads as the quantifier | A second implementation of `forEach` (rule 7); every set still needs a host source |
| C. `forEach: $bodies` with the condition in the gate | One rule, every live body | One line | Priced at the body capacity (hundreds) for a set of a dozen; judges NPCs a channel read already answers zero for |
| D. `forEach:` over the set the rule is about | This decision | One line per rule, priced at the set it is about; members found wherever the population put them | A set the engine does not name is a host `RuleIteration` to write |

**Why.** The quantifier already existed as `forEach:` with one evaluator path
(`RuleEvaluator.EvaluateRule`'s sweep and `RuleEvaluator.SweepBodies` on the due
list), one latch key per binding (`RuleEvaluator.SweepLatchKey`) and one
pricing (`RuleWorkBudget.Contributor`). What the per-member copies lacked was a
set to name: the bodies players hold (`$players`) and the bodies standing in
reach of a plate or door (`region(placement)`, its reach a region placement,
`worlds/standard/reach.puck`). Option B would spell the same thing twice; option C
prices a rule about a dozen players at the whole population.

**Attacks it closes.** A visitor is a member of `$players` in whichever slot
admission placed it (`WorldPopulation.TryAdmitRemotePeer`: one of `bodies.arrivals.bodies`, or the lowest free peer body),
so every press and toggle answers every player, where a range of literal body
indices answers only the slots it names. A press in a place is judged for the
bodies in reach, so a crowd elsewhere costs nothing. The order is the body index
or the row's cell order, never arrival or hash order, so two runs bind the same
members in the same order (rule 4).

**The state a member keeps follows the same set.** A row keyed by the bodies
players hold declares no cell and no capacity: the rule that sweeps `$players`
reads `row[$each] ?? <resting value>` (a cell read on the left of `??` reads a cell
the row does not hold as absent, so the resting value stands until the first
write, where every other read takes it as 0) and writes `row[$each]`, and the write mints
the body's cell, for a number and for a text alike (`ArenaEffectHost.ApplyCell`
reaches `StateArena.TryWriteOrMint` for a text and `TryWriteLiveOrMint` for a
number, both minting through one arm), growing the row when it is full. A row seeded for a count of
bodies, or sized by one, names the number of players a world can hold, and a body
beyond it either reads absent in a comparison that then never fires or has its text
write refused. `worlds/standard/player-rows.puck` holds the declaration forms. A rule
that sweeps such a row's keys (`forEach: lockOn`) judges only the bodies that have
written it, so a rule about every player sweeps `$players`. A cell stays where it is
when a body is released, so a rule that needs a resting value on a new occupant
restores it on release.

**Evidence.** `world.budget.rules` and `world.budget.rules --spent` on a headless
debug world price and count each rule over a set as one line;
the old debug world's `experimental/debug-world/moon-door-tests.puck` (the doors and the beacon switch, prior art),
`worlds/gallery/gallery-tests.puck` (the lift's car buttons) and
`experimental/debug-world/suit-tests.puck` (a second seat's toggle, prior art) passed and reproduced.

**Enforcement.** A sweep's set is collected through one door per kind
(`RuleEvaluator.EachKeys` in place, `RuleEvaluator.CollectSweptBodies` on the due
list, both reading the same `RuleIteration.Collect`), and the scheduled and the
in-place sweep name each binding's latch entry through `SweepLatchKey`, so the
replay with every schedule off (`puck test --reproduce`) compares the same
bindings. A scoped replay reads a `$players` rule's `$each` write as a write to
a player's body, which reaches its scope only through a scope body a player can
hold (`WorldScopedReplayRuntime`), so a scope of pieces is not refused for the
players' toggles. A set names its own source: `$players` schedules who holds
each body (`IWorldPlayers.SchedulePlayers`, the host's occupant source, which
compares liveness, the principal and whether a player holds the body), never
the live bodies, since a body a visitor leaves and a stand-in takes stays live.
What nothing enforces: that a set's `TrySchedule` names everything its `Collect`
reads. A set that left a dependency out would be a wrong skip the replay
catches, not one the compiler refuses. `DueListParityLawTests` and
`RuleScheduleParityLawTests` run one script scheduled and in place for a set
held by value, a fact read for a named body, the players, a body retired while
its sweep runs and a settled firing under a ceiling.

**Rulings it rests on.** Ergonomic is optimal (one rule costs what one rule
does); Puck code over engine code (the rule stays authored, the engine only
names the set); find the system before building one (AGENTS.md rule 7).

## Costing

The compiled semantic operations share one deterministic allowance. Compose
setup, every check, firing, failed speculative work, rewind, search restart and
cancellation at their actual execution boundaries. Search consumes an aggregate
allowance with deterministic partition shares. Reserve a bounded unit before
execution; if it cannot fit, refuse atomically or resume from a complete
continuation. Unmodeled work and overflow remain explicit refusals.

Reports identify contributors and measured storage; quiet-machine measurements
show runtime headroom separately on the debug world. Reference-throughput
constants and a calibrated reference-cycle admission model are removed. Host
timing never changes simulation admission, ordering, or results.

**A world is admitted on a realistic tick, and a tick that runs over spreads
its work** (the owner's ruling). The static sheet's total, which charges one
change at every line in the same tick, is neither a true bound nor what a tick
does, and an honest worst case (every player acting at every station at once)
would refuse worlds whose real ticks spend a small share of the budget. So
admission prices the realistic tick: the change-driven schedule with each
input changing as play actually changes it. At run time the evaluator counts
each tick's spend in work units against a deterministic allowance. When a tick
would pass it, the remaining due work carries to the next ticks in a fixed
order instead of the world being refused at load. Only a world whose sustained
spend cannot keep up is reported. The allowance is a document constant derived
from the slowest supported device's calibration, never host timing, so every
machine defers identically and determinism holds.

As built: the realistic tick is what recurs on every tick of play (lines judged
in place or over a read that moves with time, and the firings motion drives)
through the exclusion tree, plus the dearest answer any one line gives the
changes a tick can bring: one change in each independent member of a swept row
family, or at each body that moves when the line reads each body's own pose
(`RuleCostCalibration.Price`). Charging one change once under-prices a world of
independent instances playing at once, and charging a per-body pose read as
recurring over-prices it by every resting body, since the due list judges only
the bodies that moved. The allowance is the budget less the
recurring judgements and host passes (`WorldRuleTimePricing.FiringAllowancePicoseconds`),
and it meters firings alone, and only those that moved something or refused:
those are the firings an in-place evaluation runs too, in the same order, so the
tick carries at the same firing with schedules on or off and the reproduce replay
holds. Judging every binding was the other option for metering, rejected because
a due list judges fewer bindings than the replay, so the two would pass the
allowance at different points. Enforcement: one charge point
(`RuleEvaluator.EvaluateOnceCore`) and one carry predicate serve both walks, and
`puck test --reproduce` compares them; `worlds/debug/rule-spread-tests.puck`
scripts a burst that carries over several ticks. What it does not cover: the
judgements a carrying tick already made are not metered, and a change that
cascades through several lines is priced at its dearest line, the rest spreading.

**A price reads declarations, never members.** Every price reads a row's room
through one door, `RuleCompileContext.RowCapacity`, and the answer is a
function of declarations alone: a slot is one cell, a lattice its topology's
cells, a ring its length, and a keyed or ordered row its declared capacity, or,
with none, the engine's `StateCapacity.MaxCellsPerRow`, bounded for a row keyed
over a token domain by the domain row's own room. Storage stays lazy: an
uncapped row reserves its seeds and the arena grows it on demand, charging the
copy, but a growth never moves a price, so the work sheet is computed once per
compilation and an arena growth is judged against what that sheet leaves.

The options weighed:

- *Price at the current reservation* (what a row holds or the arena has grown
  it to). Rejected: whole-document validation re-prices on every install, and a
  definition carries live members at every export and edit boundary, so a
  hidden row's size would move the sheet, a search job's allowance and minimum
  (text a recipient is told) and whether a public row's growth is admitted, and
  a world's cost would depend on what it has run rather than on what its author
  wrote.
- *Require a capacity on every row a price reads.* Rejected by the "ergonomic
  is optimal" ruling: an author whose row fits at the ceiling, or whose row is
  keyed over a capped domain, would write a number that changes nothing.
- *Fix a capacity from the authored seeds at compile time.* Rejected: the seeds
  a validator sees are the live members, so the capacity would need its own
  recorded copy, and it changes meaning by spelling (seeding one example cell
  would cap a growing row at one, while an empty row grows to the ceiling).
- *Price at the ceiling the row may grow to.* Chosen. Omitting a capacity means
  "up to the engine ceiling", and costs that, so two spellings of one meaning
  cost the same; a keyed-over row takes its domain's bound with nothing
  written. At MMO scale a world's cost is a fixed property of its documents, so
  a shard can be admitted, budgeted and placed before it runs.

What it costs authors: a rule that iterates or folds an uncapped row, or a
search that keys on one, is priced at the ceiling; the refusal names each row
priced there for want of a capacity (`WorldRuleWorkBudget.RowsAtCeiling`) and
says to author its capacity or key it over a capped domain. The rows that need
one are the few a price actually walks: in the debug world, per-body rows a
rule iterates, the card, stone and move tables, and record-like tables a search
keys on. A record-like table of fixed fields states its field count by hand; a
spelling that derives it from the fields is
[open](../plans/open-items.md#language-and-authoring).

**A rule is priced by what changes: a tick at rest plus one change.** The
evaluator judges a binding only when something it reads moved (a due list per
rule and per binding of a keyed sweep), and the sheet prices each such line by
the same reading: the bindings judged and fired on a tick at rest, where time
passes and bodies move but no state cell and no event-like fact changes, plus
the bindings one change reaches (`RuleResponse.Of`,
[analysis](../reference/state/analysis.md#price-by-change)). The worst tick,
every binding of every line judged and firing, is reported beside it and
never refused. The city's sheet, 1,920 citizens and 100 vehicles, fell from
3.25 million units to 0.50 million under it, against a ceiling of 4.25
million, and a 1,800-tick run of it spent 3,200 units a tick where it had
spent 909,000.

The options weighed:

- *Keys times worst case* (every binding of every line judged and firing every
  tick). Rejected: it is true of no tick a change-driven evaluator runs but
  the first, and a world of thousands of rules over thousands of bodies is
  refused by it whatever it does. The city's dispatch rule alone was priced at
  2.04 million units, as if all 1,920 citizens set out every tick, when each
  sets out about ten times a day.
- *A sound bound on one tick's change.* None exists below the worst case: every
  group's schedule can turn over on one tick, and does at boot. A static
  analysis that proved otherwise would have to know how fast a clock runs and
  where bodies walk.
- *An enforced cap* (the sweep stops at a declared number, as `maxFirings`
  does, or a region binds only so many occupants). Sound, and kept as
  `maxFirings` for an author who wants the batching. Rejected as the price's
  basis: it changes what a rule means under load (a crossing's fifth queued
  vehicle would drive through), and by "ergonomic is optimal" a rule written
  plainly must not cost more than the same rule with a cap written on it.
- *Admit only what recurs, and meter the rest.* Rejected as the whole answer:
  a line that answers a change would be free on the sheet, and nothing would
  refuse a document of ten thousand of them.
- *A tick at rest plus one change per line.* Chosen. What recurs every tick is
  priced in full; each line is charged its answer to one move of one thing it
  reads, so the sheet grows with every line and with how far one change
  reaches (one binding for `row[$each]`, every binding for a shared cell, an
  even share through an index). It is an expectation, stated as one, with the
  worst tick printed beside it and `world.budget.rules --spent` reading what a
  run spent.

What it costs authors: a Level rule that fires every tick its gate holds is
priced as that. A rule that moves a state machine is priced by change when its
firing closes its own gate in a shape the compiler reads
(`RuleResponse.ClosesItself`), or when it is an Edge; a rule about a place
sweeps the place's occupants (`forEach: region(placement)`) rather than testing
every body's position, which is judged every tick. `world.budget.rules --why`
names which case a line fell under.

Enforcement: the sheet and the due list read one judgement walk
(`RuleDataflow.CollectJudgement`), so they agree on what a line reads; what
rests is one predicate per row and per fact, and the world host throws for a
fact the sheet prices at rest that it cannot version
(`WorldRuleHost.TryScheduleFact`). What it does not cover: the one-change
assumption itself, which nothing enforces, and a firing that refuses every tick,
which is priced as if it had landed.

Enforcement: `RowCapacity` is the only room a price reads, and no context can be
pointed at a live layout. What it does not cover: growth work and memory
admission (`ArenaReservation.Price`, which prices only the rows a growth changes,
the arena byte and retained-journal ceilings, and the validator's vector-byte and
undo-byte checks) still read reservations, the remaining instance of the class
([disclosure](../plans/disclosure.md)).

## Finite solves keep the structure that makes them cheap

**The thesis.** Authors declare legal outcomes and preferences; the engine keeps
enough of the problem's structure to choose an exact algorithm, applies the
answer through the rule journal, and reproduces it after a checkpoint restore.
A general search is the fallback, not the default. The thesis fails for a model
if specialization silently changes its legal outcomes, if a work limit is read
as an infeasibility verdict, or if a non-authoritative cache changes the
published answer. Whether it saves time is a separate claim, decided per
workload.

**What is built.** One `solveFinite` transform compiles to three plans
([the reference](../reference/state/transforms.md#solve-finite-compatibility-constraints)):
binary compatibility by propagation and bounded search
(`FiniteConstraintPlan.Solve`), weighted assignment by primal-dual matching
(`WeightedAssignment`, `worlds/debug/labs/formation.puck`) and one pick per
group under a shared capacity by a dynamic programme (`ChoiceKnapsack`,
`worlds/debug/labs/loadout.puck`). The author states the model's shape; the
compiler does not infer it from arbitrary predicates, and a relation a plan
cannot honour (a coupling between two selected targets, a negative weight) is a
compile diagnostic, never a silently dropped constraint.

**The invariants and what enforces them.**

- An answer reaches the arena only after the independent verifier certifies it
  (`ChoiceKnapsack.Satisfies`, `WeightedAssignment.Verify`, the compatibility
  plan's recheck). A count or an index never gates an answer: it selects among
  answers the verifier then certifies.
- Exhaustion is not infeasibility. A spent budget refuses the firing (or records
  verdict 2 in a `refusal` slot) and never claims impossibility; a stale witness
  is not certified as current without a recheck.
- The assignment's certificate (the matching and its dual labels) is
  authoritative state in a `ruleOwned` row, not a cache. The world compiler
  requires that designation, and the mutation doors refuse external cell edits,
  row replacement and removal, and submitted transforms on it. A warm repair can
  pick a different equally good assignment than a cold solve, so replay restores
  the certificate rather than re-deriving it; the knapsack's tie-break is
  history-independent and needs none.
- Repair rides the rule journal: a solve opens a journal scope only with a
  complete candidate to check and publish, and never leaves the arena partially
  assigned across ticks.

**Counting and alternatives.** "Best, and how many reach it" is the same table
read in a paired algebra. The knapsack carries a count beside each value in its
one table (`ties`, `variant`). The compatibility search counts by exhaustion
under its own budget (`FiniteConstraintPlan.Count`). Counting optimal
assignments is the permanent of the tight subgraph, which no lowering of the
matching gives, so the assignment reports turns to equally good alternatives
(`WeightedAssignment.Turn`, `alternatives`) rather than a ranking.

**What stays open** is in the
[language and authoring packet](../plans/open-items.md#language-and-authoring):
the target-hardware reading of repair against cold solves (the dense headless
fixture showed fewer solver operations but a worse p95, so repair is not
promoted on its median or work count), a cost objective for the compatibility
model, and a typed constraint model shared across models once a second
independent workload forces one.

## Games

**Known games only, one exception.** The rules of each are public, so
"correct" needs no design discussion; Ribbon is original because no known game
uses an aperiodic board, and states its complete rules. A game that needs a
construct the transpiler refuses waits for the package that lands it; no
package authors a hand-rolled substitute. Word spy resolves its embeddings
through `puck embed` with the fixture generator, never a network service.

**Three games are scheduled and six deferred.** Go, tetromino, and rulepush
carry the constructs the forcing world cannot reach on its own; the rest are
scheduled unchanged when a capability they force is otherwise unproven.

## Unbiased bounded draws and raw cursors

State ranges, random transfers and shuffles share Maths' Lemire rejection
mapping. Fixed result consumption is withdrawn: a cursor counts actual raw
words for every source, including rejected words, so seeking remains exact
without replaying earlier results. Batches return their raw cursor delta.
A bounded selection has a priced 64-word attempt budget and refuses atomically
if exhausted; it never falls back to a biased result. Scripted range values
compile to accepted raw preimages, so their authored prefix costs one word
per value. Corrected outputs and persisted raw cursor values may change; no
path preserves the previous biased mapping.

## Disclosure

What a recipient may learn of a world, and the structures that hold it. The
open steps (the acquisition wall, writable scopes, the last duplicate read
adapters, the red team and the presentation side) are in
[the disclosure plan](../plans/disclosure.md).

### What is guaranteed, and to whom

**The guarantee.** To a recipient the policy excludes from a cell, the world is
indistinguishable from the same world without that cell, in everything the
engine answers at tick granularity: content, structure (slots, offsets, order,
reservations), counts, identity (ids, keys), and the timing of change, including
every document version, revision and sequence the recipient is shown, the size
and number of deliveries it receives per tick, and the lifetime of its streams.
The three hidden policies set what an admitted reader of a row learns about the
cells it may not read (`HiddenCells.Omit`, `Count`, `Placeholder`, in
`StateVisibility`); the guarantee is stated against what the policy permits, so
under `Count` the count is disclosed by the author's choice, and nothing else
is.

**Outside the guarantee, best effort.** Wall-clock and machine-resource
channels: how long a tick, a delivery or a composition takes, garbage
collection, CPU and memory, and the arena's shared byte ceiling
(`ArenaCapacity.MaxBytes`), which a growth refusal reads truthfully whether
hidden rows or public ones filled it, and the in-session history's memory
ceiling, which evicts early only when the window does not fit it. The engine
does not promise these carry nothing; it keeps the diagnostics that read them
for the operator (`host.frames`, `host.memory`, `world.counters`,
`world.gpu-timing`, `world.collision.probe`, `world.rate`, all
`CommandAudience.Operator`), since they carry nothing a player needs, and it
keeps hidden-dependent work proportional to change so the channel stays narrow
([a delta is a difference of views](#a-delta-is-a-difference-of-views-owned-by-the-stream)).

**Who is trusted.** The engine's own C# is trusted code: the authority's
program, its sinks and codecs, the composition roots. The structural guards
make it impossible for trusted code to reach the authority by omission (a verb,
a module or a sink that never knew it owed a check cannot compile), and they
make the compliant path the shortest one to write. They do not defend against
trusted code that deliberately captures a definition in a lambda or reads a
property by reflection; that is review, and the guards are shaped so such code
has nowhere ordinary to stand
([the compiler holds the line](../plans/disclosure.md#6-the-compiler-holds-the-line)).
Rules are the authority's program: a rule that copies a hidden value into a
public cell is an authored disclosure, like a screen the author binds to a
hidden row. Search cannot widen its inputs' audiences; a reveal is an explicit
rule write.

**A field grid is disclosed whole or not at all.** A recipient's document
carries a field only when it reads the field's row whole
(`WorldStateDisclosure.FieldProjection`), its stream hands on that field's
lattice runs untouched and nothing of any field it does not read whole
(`WorldFieldStream`), and admitting or dropping a field changes the disclosed
document, which owes the stream a primer carrying every field it now reads
(`WorldDeliveryCursor.Completion`). Per-cell field disclosure is not offered:
the validator refuses a cell policy on a field row or on an ordered zone over
one. Any later need for it is designed then, with recipient-side images, so
that what a stream hands on never depends on cells its recipient cannot read.

### One capability: the recipient's view

The invariant: every recipient read derives from its live
`WorldRecipientView` at the server-minted ceiling; reading never advances a
`WorldDeliveryCursor`. `WorldStateReadView` remains a console adapter, with its
definition and value reads delegated to that capability, until
[the plan's step 6](../plans/disclosure.md#the-build-order) deletes it.
Session capabilities retain their admission tier and recheck live Observe.
Host resource/work measurements in `world.budget` remain Host reads; recipient
budgets count only the disclosed document. Search output audiences must be
enclosed by every dependency of candidate generation, judging and scoring,
checked before execution and before landing against live policy.
`SymmetryOperand.CollectReads` includes both the primary row and the other-node
cell, so search and transform control checks cover either input. Replica field
declarations pass through `WorldStateDisclosure.FieldProjection` in `Disclose`,
which the definition image cache also uses. Presentation observations carry an
explicit slot/keyed storage domain and authored capacity, independent of which
cells are disclosed. The compiler wall against new authority-reading callers
belongs to the plan's D0b1.

Authority diagnostics (`world.budget.rules`, `world.inspect`, `world.cost`,
`world.contacts`, `world.collision.status`, `world.rigid`, `world.explain`,
`world.interactions`, `world.fields`, `world.rule.hazards`, `world.patterns`,
`world.tables`, `world.topology`, `world.flock`, `world.navigation`,
`world.debug-view report` and `goto`, and diagnostic finding picks) are
operator reads. Their counts, work and revisions cannot be reconstructed from
a recipient's view. A `world.debug-view` mode stays bindable for anyone: it
selects what the local screen draws, and a seat's `colliders` or `contacts`
selection answers the mode without the report's summary (the debug world's
`gallery.view` and `range.tiers` commands call it). Standard seat controls do
not bind the operator inspector or the debug view. The journal and the save
snapshot are the authority's edit history and its whole document: `world.save`
is an operator verb (it writes the authority document, withheld cells
included, to a host path and answers its byte count), and a recipient's
`world.status` omits `session-drift` and `dirty`, whose journal length moves
with an operator's hidden-only edit. `WorldGrants.IsOperator` is the live
operator predicate.

**The design.** `WorldRecipientView` is the one object every per-recipient
answer is derived from: reads, write admission and refusal, placements and
their layout, projections, deltas and diagnostics. It lives in
`Puck.World.Schema` beside `WorldProjection`, is constructed over a definition,
an arena, a principal and a **ceiling** (the recipient's admission tier and
whether it observes right now), and is minted for the live world only by the
server, from an ingress-stamped carrier (a `CommandContext`, a
`SubmissionEnvelope`, an attached session or addon), never from a bare
`Principal`. The view is stateless: it reads the live store at every call and
holds no delivery state (that is the stream's,
[below](#a-delta-is-a-difference-of-views-owned-by-the-stream)). Step 6 of the
plan deletes `WorldStateReadView` and `WorldStateDisclosure`, whose members
become the view's. It offers:

- `Definition`: what the recipient may hold of the document at its ceiling:
  at `Replica`, the document with every withheld cell removed, storage metadata
  stripped whether or not anything is withheld now, and every dealt and
  responsive placement re-read from the disclosed rows
  ([the physical layout](#the-physical-layout-follows-the-hidden-policy)); at
  `Presentation`, the hydrated projection and nothing more; at `Frames`, or
  while the recipient's Observe grant is revoked, `WorldProjection.Undisclosed`.
  That is what a delivery stream holds; a session's read door refuses before it
  mints a view whenever its query door would (`WorldServer.ReadView`), so a read
  never answers a session the query door refuses. The ceiling is the view's; no
  member takes a tier, so a caller can lower nothing and raise nothing.
- `ReadsWhole(row)` and `Discloses(row, key)`: the policy questions. A read of
  a withheld cell and of an absent cell answer identically, as absent.
- `Observations(presented)`, `Placements`, `FieldRegions` and `Project`, with
  no `recipient`, `unrestricted` or `tier` argument because the view is the
  recipient at its ceiling.
- `Image(row)`: the recipient's complete observable image of one row (its
  readable cells, and under `Count` the hidden count, under `Placeholder` the
  backs in order), the unit deltas are computed over.
- `Admits` and `Refusal`: the write-door decision
  ([below](#a-writer-that-cannot-read-a-row-whole-cannot-write-it)) and the one
  refusal text, worded alike for withheld and absent.
- `Fingerprint`: the batch guards' basis, computed over the view's rows and
  placements, so a guard can only ever name what its proposer may read.

The operator's view (`Principal.Console`) and the world's own (`Principal.World`)
are the authority: `Definition` is the live export, `ReadsWhole` is always true.
A measurement that sizes for every possible recipient asks for the widest view;
both are minted only through the operator door.

**The rule the view makes structural:** `Principal? recipient`, `unrestricted`
and `tier` disappear from every composer's and codec's signature, which step 6
completes. A method that takes a `WorldDefinition` and a `StateArena` is the
authority's own and composes for nobody; a method that composes for someone
takes a `WorldRecipientView`, and the only way to name a recipient is to hold
its view.

**Why:** the reviews' doors had one shape: a path reaches `server.Definition`
or `server.Arena`, composes something for a recipient, and omits or
re-implements the policy question. `WorldStateReadView` proved the shape of the
fix for console verbs (`ConsoleDisclosureLawTests` sweeps every console module
verb as a non-reader), and the doors it did not cover were the doors that
leaked. One object that every per-recipient answer derives from is the only
arrangement where a new door inherits the check instead of owing it. It is
also the one-implementation ruling applied: the row and cell read predicates,
the writer-withholding checks, the timeline's predicate and the two batch
guards were seven readings of one question, which the view answers once; step
6 removes the last duplicate readers. The ceiling is in the view because the
session's tier and its live Observe grant are restrictions on the recipient,
not on the row, and a view that did not carry them would hand a Presentation
session the definition.

### A recipient is anyone the authority is not

Every principal but `Console` and `World` is a recipient: a local seat, a peer,
a session, an addon, an agent participant, a federated traveller. A seat's
console session, its writes and its refusals go through its view exactly as a
peer's do.

**A local screen draws as its seats (owner).** The owner's ruling: "Draw as its
seats: with one seat, the screen shows that seat's disclosed view, so hidden
hands stay hidden on the couch as they do remotely. The operator keeps the full
view." A player alone at a local game station is then dealt backs for every
hand but their own, the computers' included, as a player joined from another
machine is, and the operator's view stays the whole document. The boot client
draws the operator's view today; drawing a local screen as the recipient its
seats are is open in
[the disclosure plan](../plans/disclosure.md#a-local-screen-draws-as-its-seats).

**Why:** a principal that is a recipient for reads and the authority for writes
is a contradiction a reviewer finds every time. Local trust is not a property
of the seat principal: the same seat principal arrives over MCP, a schedule row
or a session, and those are not the room. Which principals are the authority is
decided by kind here; the plan's
[decision 3a](../plans/disclosure.md#3a-a-declaration-is-judged-inside-a-scope-its-declarer-reads-whole)
designs it as a grant the world gives, so a couch player's own world or a
hosted world's remote owner can be its operator.

### A writer that cannot read a row whole cannot write it

The invariant: a recipient's mutation or guard cannot inspect or change a row
its declared policy does not disclose whole. `WorldRecipientView.Admits`
decides before grants and composition at
`WorldDocument.TryAdmitCompleteMutation`; detached composition rechecks the
same capability against each preceding batch member. Addon binds and typed
writes use that same row policy. Whole-document rebuild is authority-only at
its apply door, as well as an operator-only console verb.

The whole-document write doors are closed the same way. `world.load`,
`world.reload` and `world.reset` are operator verbs, and
`WorldDocument.ApplyRebuild` refuses a recipient before inspecting the source.
Undo is the acting principal's own (`WorldPersistence.ApplyUndo`): it toggles
only entries that principal authored, and each mutation among them passes
`WorldDocument.TryAdmitCompleteMutation` again, the door that admitted it, so a
recipient undoes only a write whose whole footprint it still reads. Undoing a
source edit keeps the operator and every-section Mutate gate. What a recipient
is told names no other principal's edit: a conflict names the row its own edit
wrote, and an empty history and a failed replay read the same whatever else the
journal holds. One bit remains: a step refused for a conflict or a failed
replay tells its author that some later edit stands on a row it wrote, a row it
reads whole.

A sealed bid is a write into a row the writer may not read. An earlier draft
admitted such writes blind (a pure `Set`, one `accepted` receipt, the
resolution private). No receipt discipline survives the write's public
effects: in a row at capacity, a blind `Set` evicts position zero (the arena's
member eviction) or refuses at capacity, and whether the writer's own readable
cell survives tells it whether a hidden cell was there; the typed completion
carries the real decision and version to forwarded links and peers; an atomic
batch mixing the blind write with a public marker reveals the private failure
through its rollback; and the addon's bound write resolves an existing key
before writing (`WorldAddonRuntime`'s cell writes), so an absent key and a
hidden one answer apart or the bid is silently lost.

**The design.** For a recipient and a row `ReadsWhole` denies it, every
mutation whose declared write footprint holds the row is refused by policy,
before anything else is looked at and with one text whatever the key: `'<row>'
is not disclosed to <principal>`. That covers `UpsertStateCell` (Set and Add),
`RemoveStateCell`, `UpsertStateRow`, `TransformState` and `Generate` naming the
row, a write into a row keyed over it as a token domain, a write into the
domain a row keyed over it reads, an incoming declaration naming it as its
domain, audience, board source or phase protocol, a transform resolving to it
by a live key, a zone's domain or a pool field, a placement whose own inputs,
parent chain or dealt-child ids depend on it, a batch holding any of them or an
`ExpectedCells` guard that reads it or an `ExpectedSpatialReads` guard while any
placement a spatial read could observe depends on it, whatever the region (the
whole batch refuses, as one member's refusal refuses a batch), and an addon's
bind or write of a cell in it, which answers one verdict, `NotDisclosed`, for a
hidden key and an absent one. The refusal is the actual outcome, so the typed
completion (`Refused`, code `world.mutation.undisclosed`, the one text), the
replay tape's recorded outcome and the echo all say the same thing and nothing
else, and the recipient is shown its own stream's version
([below](#a-delta-is-a-difference-of-views-owned-by-the-stream)), never the
authority's.

**The write door neither depends on observing nor names a row the writer did
not.** Policy is the writer's declared readership, while a delivery ceiling and
a live Observe grant restrict what its stream carries; so the door
(`WorldServer.WriteView`) mints every principal's capability at the policy's own
tier, and the view's write questions read policy alone (`WritesWhole`, the read
question without the ceiling). A session admitted at `Frames` writes a public
row the operator grants it Edit over, and nothing it is refused reads its
observation. A name no row holds is refused exactly as a withheld row is (the
key table's rule, below, applied to row names), so a recipient replaces a row it
reads whole and adds none; and the refusal names only what the submission
spelled: a placement, machine or kit by its own name, a transform by its first
subject, a spatial guard as `placements`, never a row the footprint derived. A
guard over the whole document is refused by its shape, as `state`, since
whether any declaration withholds from its proposer would otherwise decide it.
Enforcement: `WorldRecipientMutations.Admits` alone assigns the refusal name,
and the view's derived-footprint checks (`AdmitsPlacement`, `AdmitsSpatial`,
`AdmitsInstalled`, `AdmitsTransform`) return no name to assign. Where it stops:
the footprint relation is declared structure, so a write into a public row is
still refused while some row keyed over it is withheld, which tells a recipient
below `Replica` that such a declaration exists, never its name
([open in the security review](../plans/open-items.md#security-review)).
`SessionWriteDoorLawTests` and the harness law
`AWriteIntoAWithheldRowIsEchoedAsAWriteIntoAnAbsentOne` hold it.

The view's `Admits(mutation)` is the one predicate, used by
`TryAdmitCompleteMutation` ahead of grants, by the compose arms, by
`WorldServer.WriteStateCell` and the addon runtime's bind, and by the forwarded
submission door.

One store is neither a row's members nor a declaration: the arena's key table
(`StateArena.Keys`), which every row shares and which grows whenever any row,
hidden ones included, mints a name. A door that answers one way for a name the
table resolves and another for a name it does not is an oracle over every row's
history. Both arms of the remove door answer the arena's text
(`StateArena.MissingCellReason`). The rule for a door: a name the table does not
resolve is answered exactly as a resolved key the row does not hold, so a read
answers absent, a write refuses as absent, and nothing mints a key on a
recipient's behalf.

**A replacement admits what it replaces.** An upsert of an existing row and a
removal both carry the installed row's footprint beside the incoming one's,
through one admission path: composition keeps what the installed row's state
decides (a deal template's dealt children, present or absent) and validation
judges it against the replacement, so a footprint over the incoming
declaration alone would let that verdict read the hidden deal. A placement
write admits the installed placement's inputs (its deal and variants rows), its
parent chain and the template every id on that chain spells
(`WorldRecipientView.AdmitsPlacement`); a machine write admits the rows every
memory binding of the incoming and the installed machine reads or writes
(`WorldRecipientView.AdmitsInstalled`), since a binding copies a cell into
hardware a screen may show; a kit write admits the rows its actions name, the
same way.

**Authoring the program is the authority's.** Rules and interactions are the
world's program: they compile against the whole document, read any row through
expressions and fire as `Principal.World`, which the grant table admits
structurally. A recipient who may author one can copy a hidden cell into a
public row outright, and even a refused authoring was answered by the hidden
state: the rule compiler refuses a literal key the row neither holds nor
declares (`StateCellUndeclared`), so a seat's rule reading `vault[x]` asked
whether the hidden row held `x`; and a rule that ate work allowance made the
search re-pricing print a minimum that counts a hidden score row's cells. A
footprint cannot be declared for a program short of compiling it, which is the
step that leaks. So `WorldRecipientMutations.Admits` refuses every recipient
mutation of a program section (`WorldSectionFacts.IsProgram`) by its kind,
before anything compiles, with the one refusal text naming the section; the
operator and the authority keep it. The same predicate refuses an untrusted
Mutate grant over a program section, and the seeded seat grants leave program
sections out. Search jobs have no mutation kind: they change only through a
whole-document rebuild, an operator verb. A section whose content touches state
through rows it names (machine bindings, a kit's redraws) stays open to
recipients and admits those rows as its footprint. Pricing reads declarations
only: every price reads a row's room through `RuleCompileContext.RowCapacity`,
which answers an uncapped row's ceiling (its token domain's, or the engine's),
never its cells, so no door that moves a hidden row's members moves the work
sheet or a search's allowance ([costing](#costing)). An arena growth's work and
memory admission still read reservations
([open](../plans/disclosure.md#open-items)).

**What the footprint costs.** Nothing per recipient per tick: `DependentRows`
is computed once per catalog beside `ContainingZones`, and an admission reads a
handful of flags. A legitimate write pays one new refusal: a recipient may not
write a public domain while some row keyed over it is withheld from it, because
the arena's commit check would otherwise read that row's members to decide the
write. The games' seat writes (per-seat inboxes, request slots) sit in
footprints of their own. `cellVisibility: true` is a restriction a recipient's
writes meet, never a way to publish a row: the debug world's granaries feed
rows are plain public rows for that reason.

**Sealed bids are authored.** The writer writes a row it reads whole and
nobody else does (a per-writer row with `visibility { readers [<writer>] }`),
and a rule moves the value into the authority-only row and clears the inbox.
The writer's receipt is an ordinary receipt on its own row; the moment of the
move, the count of bids and their values are the authority's. The standard
package carries the pattern as a template (`sealedInbox`, one row per seat
with `collectSealed` and `receiveSealed` rule templates, in
`worlds/standard/sealed.puck`), so an author imports it rather than rebuilding
it. The auction supplies its deadline and purse rule; the standard templates
move the offer, clear it and advance the private receipt in one firing. Row
policy and cell-policy storage are distinct: a row's `visibility` admits its
readers whole unless a seeded cell declares a policy or `cellVisibility: true`
reserves those policies even while empty.

**Why:** the owner's ruling to prefer the fix at the cause and the lead's
direction to prefer the simpler sound design. A write a writer cannot read the
result of is a read-modify-write whose public effect depends on the secret; no
receipt wording changes the effect. Refusing by policy has one outcome, which
is why it survives every consumer of outcomes (echo, typed completion, addon
reply, replay) without a split between what the recipient is told and what
happened. The authored inbox gives the game what blind writes promised, on rows
the engine can reason about.

### The write door's footprint is derived

The invariant: for a recipient, every name a submission spells, at any
position, is admitted through `WorldRecipientView.Admits(string)`, which
refuses a name no row or set holds exactly as it refuses a withheld one; and a
name it spells is admitted only while every state name in the declared
relations around it reads whole. The one enforcing place is
`WorldRecipientMutations.Admits`, which every recipient door calls (complete
admission, live state commands, detached composition and its batch members,
the console's row verbs before they submit). What makes it structural is where
the names come from:

- `WorldMutationNames` walks a mutation's members by reflection. A document
  model member (a placement, a row declaration, a transform, a HUD element) is
  read through the name registry's grammar (`WorldSpelledNames.Collect`, over
  `WorldModuleNamespace.Respell`, the same reader the import rewrite uses), and
  the vocabulary's own string members are entries of its `Fields` or
  `Exclusions`. `WorldMutationNames.Uncovered` names any member that is neither
  and could hold a name: text, and any value the walk cannot read member by
  member (a struct holding text, a dictionary, raw JSON). A machine's
  configuration is read through the host's catalog
  (`WorldModuleNamespace.RespellMachineReferences`, the provider's
  `MachineFieldRole` reference fields), which the server hands every write
  capability it mints (`WorldRecipientView.MachineCatalog`). `puck registry
  --check` reports each unclassified text position. The schema generator reads
  each property's declared namespace and spelling or its literal or local
  meaning. Both runtime doors read that classification from the generated
  model shape.
- A row's declared relations are `WorldRowDeclarationNames`: every state name
  each row's declaration spells, its cells' own audience policies included
  (values and keys removed), and the reverse. It extends
  `StateCatalog.DependentRows` from token domains to every registered position:
  a live audience, a derived board's token and code rows, a knowledge row's
  source, mask and positions, a phase protocol, a witness.
  `WorldRecipientView.Admits` closes it transitively over the rows that depend
  on the written one (a row spelling or keyed over a dependent is reached as the
  dependent is), and a declared set is reached as a row is.
- A replacement or removal admits every state name the installed value spells
  (`WorldRecipientView.AdmitsInstalled`). A keyed section's installed row is
  found under the key composition matches it by, read from the same table
  composition keys every upsert and removal through (`WorldRowKeys`), so the two
  cannot drift; a row whose key is bound to a state cell is a footprint of every
  write to its section, since the door never reads the cell. A section a write
  replaces whole (`Set*`) is its footprint too. Every other kind names where its
  footprint is judged (`WorldRecipientMutations.JudgedElsewhere`): a placement
  adds its parent chain and dealt template, and a transform that does not
  resolve is refused, since resolution may already have read the row it stopped
  at.
- A refusal over a derived footprint, at the door or in a state transaction's
  binding validation, names the submission's own subject
  (`WorldRecipientMutations.RefusalSubject`), and a typed cell write or an
  addon's answers it as not disclosed, so every door answers it as it answers a
  write into a withheld row.
- A guard over the document (an expected definition, an empty state-row
  selection included, named inputs, a spatial read) is answered only for a
  recipient whose read door hands it a replica document; a session below
  `Replica` is refused by the guard's shape.

`WriteDoorFootprintLawTests` holds it from the code: for every model value a
mutation outside a program section submits, it enumerates every state name
position the registry reaches in that type (`WorldNameRegistry.SitesUnder`),
builds a value spelling the probe there alone, and requires the same refusal
naming the probe from a world where the probe row is withheld, one where it
holds other cells and one where it is absent, with the row public as the
control. It also requires every kind to be classified (resolved or judged
elsewhere), and every kind that resolves an installed value to be refused alike
when that value binds the probe: a keyed row behind a decoy at the first list
position, so a lookup by position fails it, and a section replaced whole.
`WriteDoorNoninterferenceLawTests` runs a small world's values and every
vocabulary entry end to end through a live server, and refuses an uncovered
mutation member. What the footprint still reads past is open in
[the plan](../plans/disclosure.md#write-door-footprint-checkpoint).

### A recipient's state write is validated only as far as its rows reach

The invariant: the verdict on a recipient's state transaction reads the rows it
wrote, the declarations, and the units whose bound values read a written row
(each admitted whole first), and nothing else, so a unit the write does not
name cannot refuse it (an identity-bound row aside, in
[the plan](../plans/disclosure.md#bound-write-validation-checkpoint)). The
enforcing place is `WorldServer.ValidateStateTransaction`, which every state
write passes (the prepared mutation, the console's cell door, an addon's cell
writes, a rule firing): every writer runs `TryValidateWrittenBindings`, a
recipient through the transaction's `StateReadAccess`. Each written row a
document value binds is acquired through that access (a row the recipient
cannot read whole faults it, and `WorldPreparedMutation` publishes the neutral
refusal); `WorldStateDocumentValues.TryCheckBound` checks every value bound to
that row reads the cell the write left, reading no other row; and every unit
whose values bind it is validated whole, with every check its partition makes
of it: every row its values bind is acquired through the access first, which
admits it from declarations alone and faults otherwise, then the unit is
resolved to literals at `DeliveryTime`, the one clock every read of the
validation takes, and judged. `WorldDefinitionValidator.TryValidateBoundUnits`
runs the same partition validators whole-document admission uses. It judges
placements with their parent chains, and creations, screens, curves, probes
and looks by row. The sky stack and look assignment each have a section unit.
A dealt child is judged by its template, since children exist only for
members, and `WorldStateDocumentValues.TryCheckBound` reads only the written
row's holders: it never enters the state section or a dealt child, and a
malformed reference on another unit, which cannot name the row, is not its
business. The refusal names only the written row, never a document path, whose
indices can count hidden placements; a fault answers as the door does for a
withheld row, through a mutation, a typed cell write and an addon's cell write
alike
(`BoundWriteValidationNoninterferenceLawTests.AWriteReachingAUnitThatReadsAWithheldRowIsRefusedAsAWithheldRowIs`).
The holders and units a row reaches are indexed once per document, so a
write costs the units it reaches and walks nothing else. The authority (a rule
firing, the operator, an addon's batch) is judged the same way without the
access; a value bound outside every registered unit is judged for it by its
holders alone, as a clock moves one each tick unjudged, so no ordinary
authority write compiles and prices the whole document on the tick.

A hidden unit an authority path leaves unable to read its row (a clock that
skips binding validation, or a direct arena write) therefore answers nothing to
a recipient's write into another bound row.
`BoundWriteValidationNoninterferenceLawTests` holds it: it finds each hidden
bound unit by the walk the server uses, leaves its row valid in one world and
unreadable in the other, and requires the recipient's write into the public
bound row to be applied alike in both, with the hidden row's own holders
refusing it in the second as the control that the hidden state is real.
`WriteDoorNoninterferenceLawTests.ARemovalFromADomainAHiddenRowIsKeyedOverAnswersAlikeWhateverThatRowHolds`
answers a cell removal, a cell set and a row removal alike for an empty hidden
row, one holding the removed key and one holding another, with a public keyed
row as the admitted control.
`ARecipientWriteRunsEveryCheckOfTheUnitItBindsNotItsGeometryAlone` holds the
other side: a zero mirror normal written through a bound row is refused by the
placement's own mirror check, which judges the authority's write the same way.

### Document validation is partitioned by the unit each check reads

The invariant: a document change is judged by the units it reaches and nothing
else, and a unit is reached exactly when the change moves a part its partition
owns or a part it reads. The enforcing places are one table and one runner.
`WorldDefinitionValidator.Partitions` lists every partition with the parts it
owns and the parts it reads (`WorldDocumentInput`, the parts the document-read
recording already names); its own check at first use refuses a part with no
owner or two. `WorldDefinitionValidator.TryValidateChange` derives the units an
edit reaches from `WorldDocumentInputs.Changed` and the table, never from a list
a caller keeps, and whole-document validation is the same runner over every
unit, so the two cannot drift. Each partition run is recorded through
`WorldDocumentReads`, and a read past the partition's declared parts refuses
the document by the partition's name, so a validator that starts reading
something new fails the first validation that exercises it.

The table includes row partitions for creations, placements, screens, curves,
probes and looks. Placement validation follows parent and surface-target
dependencies, and a creation edit reaches placements that use it. The
`document` partition owns cross-row declarations and reservations. A creation
row whose change differs in what shading reads alone
(`WorldPrototype.DiffersInShadingAlone`) is private to its row: no other
partition reads a palette's colours, so a palette edit validates one unit. A
full install whose mutation leaves state alone keeps the installed state
section and live arena when their catalog still matches
(`WorldDocument.NameStateEdit`). `StateArena.ToRow` reuses unchanged exported
rows, and a second validation after arena settlement compares against the
already validated proposal.

Every document mutation (`WorldDocument.TryValidateMutationCandidate`, which
`TryStageDocument` and `world.row.set` use) and the presentation and fallback
reload paths validate through the runner, for recipients and the authority
alike: when the live document was admitted, the units an edit does not reach
read nothing it moved, so the verdict equals the whole-document one. A full
mutation passes its admission for the selected catalog to machine preparation
(`WorldDefinitionValidator.TryAdmitChange`). `ValidationPartitionLawTests`
holds the table's coverage, the required bound-write validators, and the
isolation of palette edits and placement moves beside invalid neighbours.
`world.boot.validations` counts units; a whole validation counts every unit of
the document (`WorldDefinitionValidator.UnitsIn`). Where the partitioning stops
is open in [the plan](../plans/disclosure.md#validation-partition-checkpoint).

### The physical layout follows the hidden policy

Source-row membership owns the presence of dealt children. A placement-only
removal or undo is reconciled on that tick's deal sweep, independently of any
later hidden-only edit: `WorldTick.SweepPlacementDeals` includes the installed
placement projection in its skip decision and retains only the projection its
own install leaves, so every template rechecks child-only edits through the
`Deal` allocator and `WorldPlacementDeal.Reconcile`, including public
membership with a restricted variant row.

A dealt child stands on its slot, and the authority's slot is history (the
lowest slot free when the cell arrived). A reader shown a visible card at slot 1
would learn a hidden card holds slot 0, and a card lifted out of its slot stands
wherever that slot puts it.

- **A child stores its displacement; one resolver composes its slot.** A dealt
  child's `position` is its displacement from its slot (zero as the deal stamps
  it, a lift or a turn once a mover writes one), and its local frame is the
  slot's offset, computed in fixed point from the authored distribution and the
  world seed, plus that displacement
  (`WorldPlacementFrameCompilation.LocalFrame`). The frame table, the spatial
  index and canonical surface frames all resolve a parent chain through that one
  composition. The row's C# `position` carrier is `WorldPlacementTranslation`,
  an opaque value with no vector getter or outward conversion: reading its
  components or using it as a position does not compile. Audio emission anchors,
  slice framing, animated roots and editor nudges read resolved frames too;
  an animated registration requires the delivery's frame table. The slot's
  offset never passes through a float and no reader recovers a displacement by
  subtracting one. A mover writes displacement: reflow's candidates go through
  the inverse (`StoredPosition`) directly into exact Q48.16 storage, whose JSON
  numbers round trip without binary32 narrowing; world-space editor edits use
  `WithWorldPosition`, which undoes the parent and slot through the same
  inverse. A position upsert writes the row's `position` member, which is the
  displacement.
- **Re-dealing in the view, transforms included.** For a template whose dealt
  row the view does not read whole, the kept cells are dealt in the disclosed
  row's cell order into slots `0..n-1`, and each kept child changes only its
  slot (`WorldStateDisclosure.DisclosedPlacements`): it keeps its displacement,
  yaw and scale, which are its own, and its frame is the re-dealt slot's exact
  offset plus that displacement. Nothing of the authority's slot reaches it, not
  even the rounding a float would give that slot's offset (a step of
  `128 + 2^-16` metres rounds at slot 3 and not at slot 0). Zero, one and many
  hidden cells give one layout, and a lifted card is shown lifted from the slot
  the reader is dealt. A placement authored under a child the view is not shown
  is absent with it. The view's placements are the ones `world.placements`, the
  wire projection, `world.reflow.preview` and every spatial fingerprint read for
  that recipient.
- **A hidden face is masked whichever row hides it.** A template whose variant
  row the view does not read whole is in the reading even when its dealt row is
  read whole: its children keep their slots (a row the view reads whole shaped
  them) and each child whose variant cell the view may not read shows the
  template's own prototype. Both the dealt and the variant row are recorded as
  rows the placements read, by declaration.
- **A restricted template's subtree carries only what the re-deal discloses.**
  A template whose dealt or variant row can withhold from any principal (a
  non-public row policy, a cell policy its storage admits, or a containing
  ordered zone's), its dealt children and every placement authored under them
  carry only the members the re-deal already discloses: the identity, parent
  and slot, the prototype the disclosed face selects, the transform the deal
  stamps, and presentation composed over it (`distribution`, `mirror`,
  `surface`). Every other member is refused by name
  (`WorldPlacementDeal.UndisclosingMembers`, an allowlist read from the
  generated model shape, applied by `WorldDefinitionValidator` in
  whole-document validation over each placement's parent chain and in the
  sweep's `TryValidateDealtChildren`). Its children's transforms are their
  displacements, so `preserve.transform` is admitted on it. A hidden child then
  has no collider, no clearance, no region, no body and no light, so no body,
  reflow, probe or spatial guard can meet it, and a visible child's physical
  absence tells nothing because no placement in the subtree is physical. The
  table, the felt and the public piles stay solid as ordinary placements; the
  cards are posed.
- **`Placeholder` is a look, not a thing.** Under `hidden: Placeholder` the
  view deals an anonymous child for each hidden cell at its place in the
  re-deal (the row's order, which the policy discloses, never the authority's
  slot, which hidden arrivals shape), with the template's own prototype and no
  variant: positions and count are what the policy discloses, and a reader the
  row's own policy excludes is shown no backs, as its observation shows none.
  Its id is `<template>/$back$<slot>` (`WorldPlacementDeal.PlaceholderId`,
  minted through `GeneratedName`, with no key in it; a placement id may not
  carry `:`), stable while the hidden cell holds that place. It is not a
  target: a pick on it answers the template's id (`WorldPickTarget` holds
  `WorldPlacementDeal.PickedId`), and a submission naming it is refused by name
  as a placeholder before policy (`WorldRecipientMutations.NamesPlaceholder`,
  code `world.mutation.placeholder`), because the authority has no such row.
  Under `Count` placements are as under `Omit`; the count travels in the
  observation row's `HiddenCount`.

**Why:** renumbering on the authority is rejected for the reason
`WorldPlacementDeal` records: it would shuffle every later instance when a cell
leaves. Renumbering in the view costs nothing on the authority and is a pure
function of the disclosed row because a child stores only what is its own: a
position that held `offsets[slot]` plus a displacement in one float would keep
the leak, and so would reconstructing the displacement by subtracting the
slot's offset from it, since the float's rounding depends on the slot. Storing
the displacement and composing the slot's fixed-point offset in the one frame
resolver costs one offset lookup per dealt child per frame compilation (the
region's literal offsets are derived once per distribution and seed, while
state-bound lattice steps bypass that cache and the caches retaining their
frames, `WorldPlacementDeal.Offsets`), and it is the same composition every
other parent-chain reader uses, so the view, the spatial index and the renderer
cannot disagree about where a card stands. A separate displacement member
beside `position` remains rejected: `WorldPlacementTranslation` replaces the
carrier of that one member, preserving state references and exact runtime
writes while making raw-vector reads unavailable. A spatial guard includes the
world seed, which positions both Noise/Scatter distributions and dealt slots
even when its census ids stay equal (`WorldDefinitionFingerprint.ComputeSpatial`).
A member that acts or shows at the authority's slot is an oracle no view can
close (a collider the authority solves against exists for every body in the
room), so nothing under the template may author one; that is a validator
refusal rather than a per-recipient collider, because the authority has one
collider set. The refusal is an allowlist rather than a list of physical facets
because every earlier gap was a member the list did not name (an inhabit on a
preserved child, a solid on a placement authored under a child): a member the
placement model gains is refused until someone decides it discloses nothing.
An interactive back would need recipient-scoped ids with generations and a
reverse translation into authority targets; a back the policy only shows is a
look, and a visible card's own id already works, so the physical form is
dropped rather than building that translation.

### A nested row is read through the rows it nests on

The invariant: a recipient reads a row whose advance nests on another
(`StateAdvance.By`) only as far as it reads every row on that chain. The nested
row's value, and the base and epoch it settles to whenever an ancestor's line
moves, are functions of those lines, so any reading of it (its replica cells, an
observation, a clock anchor, a flattened document value, a scene drawn from it)
is a reading of each ancestor. A row may still declare a wider policy than its
parent; the narrower one governs what its readers are shown.

What enforces it is one closure every consumer reads. `StateCatalog.AdvanceChain`
names each row's chain once per catalog, from declarations, nearest parent
first and as deep as a read follows:

- `WorldStateDisclosure.Observer` answers every disclosure question through it:
  `ReadsWhole` asks it of every row on the chain, and `CanRead` and `AdmitsRow`
  ask whether the recipient may read each ancestor's slot cell. The replica
  document, observations, row images, the write door, scene sharing, the
  refusals of hidden clocks and bindings and flattened values all ask the
  observer, so none of them walks the chain or can miss it.
- `WorldDisclosureImages` files each ancestor among a row's dependencies, so a
  change to an ancestor's policy or line asks the row's mask again and names
  the row as moved.
- The presentation manifest closes its scene rows and observed rows over the
  chain, and `WorldProjection.PresentedRows` closes every presented row and
  every row that crosses by its own policy over it, so a recipient handed a
  nested row is handed the parents it needs to evaluate it.

The same composition reads only what a projection carries. A read in a section
the projection does not carry (the theme and the interface surfaces,
`WorldPresentationLayer.Local`) is neither observed, anchored nor refused for a
recipient, and a state clock's row is a scene row only when a scene part keys
on the clock.

**Why:** each check that walked a parent chain itself covered one consumer, and
the consumers it did not cover leaked the parent: a scene shared with a
recipient the parent withheld from, a clock anchor carrying the parent's rate,
and a nested row's observation crossing without the parent it needs. One
closure answered by the observer leaves a new consumer nothing to re-walk.

### A delta is a difference of views, owned by the stream

The invariant: `WorldDeliveryCursor` alone owns the hashes and sequence of a
stream's delivered images. `WorldRecipientView` reads live sources at its fixed
ceiling; neither a read nor the world-owned `WorldDisclosureImages` table
changes a cursor. Images copy vector bytes. Committed value and clock writes
carry interned key bits; membership, order and audience changes conservatively
invalidate a whole row. The shared table indexes `readersFrom` and
containing-zone dependencies at installation and after structural changes.
Resource measurements are visible only in the operator's `world.budget` answer.

The image invariant: **an audience is handed a row image only if the image was
built from the store under that audience's own disclosure mask.** Five things
enforce it.

- **The mask is the only thing an image knows about its audience.** A mask is
  everything an audience answers about one row: whether the row reaches its
  ceiling, whether it reads the row whole, and otherwise whether the row's own
  policy admits it and whether it may read each held cell. The mask type is
  private to `WorldDisclosureImages`, so no other code can make one, and
  `WorldDisclosureImages.Pass`, which writes a row's bytes and builds its
  image, takes the store, the row and a mask, and no view, observer or
  principal. The compiler keeps anything else about the audience out of an
  image and out of its digest.
- **One walk decides what a reader is shown.** `WorldStateDisclosure.VisitRow`
  is the only walk of a row's cells for disclosure. The bytes, the image's
  cells and its observation are collected by that one walk in one pass, and a
  one-off observation (`WorldStateDisclosure.Compose`) takes the same walk
  with a live observer. An image carries the digest of the bytes written
  beside it, and `WorldDisclosureImages.Image` refuses one whose digest is not
  the composition's.
- **A row is read through a key tied to its view.**
  `WorldDisclosureImages.Audience` is the only maker of an
  `WorldDisclosureImages.AudienceKey`, which names the view it was taken for,
  so a caller cannot read a row for one view under another's audience. A key
  taken before the store moved is taken again where it is used, which also
  brings the table current to a replaced arena or policy index. The policy
  index is keyed by `StateArena.PolicyGeneration`, which every write that can
  change a policy moves, scoped, committed or rewound, so it is walked only when
  a policy can have changed and never describes policies the store no longer
  holds.
  `WorldDisclosureImages.Reading` is the one place a kept mask is asked for,
  and it shares a row's composition between two audiences only when their mask
  bytes are equal; a hash of the mask only narrows the search.
- **No image crosses a write on the strength of a digest.** A composition
  holds the canonical bytes' SHA-256 digest and, once a delivery asked for it,
  the image. Every write of the composition drops the image
  (`WorldDisclosureImages.Written`), whether or not the digest moved, so the
  image an audience is handed was built from the store as it stands. A digest
  decides only whether a stream is sent a row again: a stream whose digest
  stands keeps the image it already holds.
- **An open journal scope reads the store and keeps nothing.** Row versions
  and the policy revision settle when the outermost scope commits, so inside
  one nothing the table keeps can be told current. Every reading then
  (`WorldDisclosureImages.Unsettled` for a row, and the definition, scene,
  placement and key-list readings behind `WorldDisclosureImages.Settled`) asks
  the observer now, reads the store as it stands and writes no kept state, so
  a rewind leaves the table as the scope found it. `StateArena.ComputeHash`
  treats an open scope the same way.

The guarantee stops at two places, both held by review. An audience's mask for
a row is kept while the row's version and its dependencies' versions stand,
which is right only while every answer in the mask has one of them as its
witness (`WorldDisclosureImages.Reading` lists them). And the key proof below
extends a kept mask across a write that named no key the audience reads. A
digest that left a field out could only leave a stream holding a stale value
it was entitled to read, never hand it another audience's:
`DisclosureImageLawTests` checks that two readings share a digest exactly when
the recipient is handed the same cells and observation, over every kind of
write a row takes.

Implementation choices:

- Audience classes are the current policy-admission bit vector, tier and
  authority bypass. An authority reads storage metadata that a recipient with
  the same current admission bits cannot read on a declaration that can
  withhold cells, so their definition caches must remain separate;
  policy dependencies include containing ordered zones and their `readersFrom`
  rows. Structural and audience writes rebuild that index. The world owns it;
  a cursor holds only hashes, sequence and any pending observation headers.
- Replica definitions carry readable cells. Their immediate snapshot primers
  carry every restricted row's observation header in `DocumentCellDelta.Observation`,
  including a zero hidden count under `Omit`, `Count` or `Placeholder`. Every
  replica stream, a session's and a federation peer's alike, completes a later
  document by one decision (`WorldDeliveryCursor.Completion`). A whole-document
  delivery (a shape change, a jump, a cut or a resumed span) takes the same
  non-consuming primer. A state delivery whose frame moved (a deal, a zone
  move) replaces the reader's arena but keeps its bodies and field cells, so it
  owes only the headers the definition cannot carry: the cursor keeps them owed
  (`WorldDeliveryCursor.OwesRows`) until a snapshot's rows advance through it,
  which is the tick's own snapshot when it follows the delivery
  (`WorldServer.SnapshotFollows`; a peer samples that tick whatever its cadence)
  and otherwise a primer of the body table alone
  (`WorldDocument.BuildPrimerSnapshot` without cells), sent at once so no quiet
  tick shows a row without its header. A replacement that changes the reader's
  fields (`WorldFieldsSection.KeepsCells`) takes the whole primer. A grant or
  revocation leaves the document as it was, so it is delivered as a state
  delivery, never a whole document: each stream re-discloses only when its
  recipient's operator authority or Observe hold moved. A Resume already inside
  a snapshot uses that snapshot rather than rebuilding its borrowed carrier.
  Later count, order and deletion changes compare the complete image.
- A key-skip proof covers only its current change window. A cached image still
  current at a window boundary may use the next window's keys; an image whose
  version already differs must recompose. Before any change carrier is bound,
  no key skip is available. Presentation physical fields use the same admitted
  rows as their field projection, and an unchanged disclosed definition still
  checks the feed's carried state-clock anchors.
- Typed receipts use the actor's sole attached delivery cursor. With no stream,
  or several streams at different ceilings and no stream identity on the
  submission, the sequence is zero. They never borrow an authority counter or
  choose a higher-fidelity stream. The activation identity remains the world's.
- A traveller compares against the projection its sink last delivered, with
  the feed's held clock anchors and sequence. The raw definition reference is
  only an invalidation hint for when to compare content. Route, live principal,
  admission tier and Observe grant checks still apply on every delivery.
- Presentation feeds retain shared typed observation rows, removing state from
  their retained JSON diff tree. A read may warm the shared image cache but
  changes neither a cursor nor a feed. A changed typed reference is only an
  invalidation hint: the transient state diff must contain a semantic change
  before the cursor advances, even after an obsolete image is reclaimed. The
  stream's own bookkeeping is never such a change: a whole composition is
  diffed under the held projection's revision and seal
  (`WorldProjectionFeed.ComposeWhole`), so one that a hidden-only change forced
  (an install that brings a new cell policy, which moves every audience key)
  delivers nothing when the recipient is shown nothing new.
  The earlier composer overloads remain for existing callers until the read
  and retirement steps migrate them.
- The shared table's work/byte counters are visible only in the operator's
  budget and `world.counters world.disclosure`; a recipient receives a fixed
  message in their place. Snapshot cadence alone does not advance a document
  sequence; delivered document, state-image and anchor changes do.
- A stream's document identity is a digest of the audience's frame (the
  disclosed document less its state rows) and every row's image and cell-free
  skeleton, all functions of the recipient's view. Between two moves of
  `StateArena.DisclosureRevision` a row changes only by a keyed cell write
  (`StateArena.MarkVersion` names the keyed columns; every other write moves the
  revision), so a cell-only tick refreshes the image digests of the rows it
  wrote, and a row whose structure moved (`StateArena.RowStructureVersion`)
  also refreshes its skeleton. A row's image digest is taken from the store
  without building the image, and the identity is a value
  (`Sha256Digest`), so a tick that only identifies a stream's document
  allocates nothing; `WorldDisclosureImages.Definition` builds the document's
  cells when a delivery carries it. For a holding-only source
  change, `WorldDisclosureImages` can patch a directly projected placement
  when its live response reads are whole and the frame's other disclosure
  inputs still agree. The placement section reuses the canonical digests of
  unchanged rows. Other source changes, a changed policy index, or a changed
  withheld row the placements read trigger a fresh composition.

`DeliveryReviewLawTests` checks physical deltas at both tiers, administrative
and missed-window readable writes, clock corrections without source
observations, whole-row storage metadata, policy-shaped replica primers, and a
deal's frame move completed by the tick's snapshot alone into the mirror a fresh
primer gives, for a session and for a federation peer whose cadence skips that
tick, beside a grant that re-delivers no document. Its restore cases check a
document replacement outside the tick, where no ordinary snapshot follows to
repair missing observation headers.

**The design.** Two objects. The view
([above](#one-capability-the-recipients-view)) composes; a
`WorldDeliveryCursor`, owned by each delivery stream (a session sink, a
federation projection sink, each traveller stream of one principal), remembers
what that stream delivered. The cursor holds, per row the recipient does not
read whole, the row's last delivered `Image`; images are immutable and shared
by disclosure mask in one table, so two streams or two recipients disclosed
the same cells of a row hold one copy. For a row the recipient reads whole the
cursor holds only the keys the row had (`WorldDisclosureImages.Members`, one
list for every stream), which is all a later loss is decided from, so a value
write to such a row costs the cursor nothing. The cursor also holds the
recipient-scoped **sequence**: the version the recipient is shown.

A tick's delivery for a stream:

- For a row the recipient reads whole, the snapshot's own replacement passes
  through.
- For a restricted row the tick touched, the view composes the recipient's
  `Image` of the row (readable cells with their values; under `Count` the
  hidden count; under `Placeholder` the backs in order), hashes it, and sends a
  replacement only when the hash differs from the cursor's; a removed readable
  key, a changed count and a moved back all differ, and a hidden-only change
  under `Omit` does not. The image is the whole observable row, so no changed
  key needs classifying after it is gone.
- A policy move (a `readersFrom` row written, an ordered zone moved) marks the
  rows that depend on it through an index built at each install, not a scan of
  every row per tick.
- A delivery is the only thing that advances a cursor: a definition delivery
  stores the hashes of every image it carried; a snapshot delivery stores the
  hashes it replaced. Composing a view for a read, a query, a prototype
  authorization or a diagnostic touches no cursor. A `Resume` after a withheld
  span is a definition delivery of the view's `Definition` through the cursor,
  like any other.
- **Metadata is the recipient's.** The version a recipient is shown, on
  deliveries, on typed mutation outcomes and in projection provenance, is its
  cursor's sequence, which advances only when the stream delivers; the
  authority's install sequence and `Population.Revision` never cross to a
  recipient. A definition install whose projection for a recipient is equal
  to what its cursor last delivered delivers nothing and invalidates nothing;
  a traveller stream's validity compares the recipient's projection identity,
  its admission and its route, never the authority definition by reference.
  Delivery count and size per tick are then functions of the recipient's view
  alone. `WorldSessionSink` and `WorldPeerHost` still stamp
  `Population.Revision` on a stream whose view hides bodies; that is open in
  [the security review](../plans/open-items.md#security-review).

**Cost.** The change carrier holds the set of keys each tick changed, so a
restricted row is recomposed only when one of its readable keys, its count or
its placeholder order can have moved, and otherwise skipped without a compare.
An audience class is the set of policies that admit the recipient, and its
mask for a row is cached by (row, audience class), so a thousand spectators
with the same rights take it once. A row's composition is shared by mask, so
audiences of different classes that are disclosed the same cells of a row
(every seat but its owner, over a private hand) compose it once between them,
and a row everyone reads whole has one composition. The retained state per
stream is an image per restricted row; the shared image table holds one copy
per distinct mask. The measurement that sizes this: N spectator sessions on a
restricted row of M readable vectors with one hidden cell written every tick,
read in `world.budget` as per-tick disclosure work and bytes, with no
per-recipient arena, no per-recipient JSON tree for state, and the presentation
feed's whole-projection diff bounded by the same shared images.

**Why:** a comparator-with-forget design cannot be seeded by its callers
without each caller remembering to, which is the door-by-door pattern again,
and one image per principal cannot serve two streams of one principal or
survive a read composing the same view: the cursor is the stream's because the
delivery is the stream's. Defining the delta over the recipient's complete
image rather than over readable keys is what keeps `Count` and `Placeholder`
live and makes deletion a difference like any other. Recipient-scoped sequence
numbers are the only way a version can be shown to a recipient at all under
the guarantee; the authority's counter counts hidden installs. The vector
aliasing finding disappears with the private, shared, immutable images.

### A field a recipient sees whole steps on the recipient

The owner's direction, agreed by the RTX 2060 and Steam Machine sessions: a
field grid a recipient may see whole is replicated by its inputs, not its
outputs. Fields are deterministic fixed-point programs (rule 4), so a recipient
holding the same state and the same inputs steps the same cells; for a diffusing
field, where every cell changes every tick, sending outputs costs the grid each
tick while sending inputs costs only what moved it. The rules that make it sound:

- **The inputs are explicit and closed.** A tick's input record names the
  authority's rule writes as their resulting cell writes (never re-run on the
  recipient) and the body-coupled reactions (`Emit`, `Expose`) as cells and
  amounts at the authority's exact tick, never body identities and never the
  recipient's interpolated or predicted bodies. The recipient steps tick T only
  once it holds T's whole record, an empty one included, and applies inputs in
  the authority's order, because saturating fixed-point writes do not commute.
  Any seeded stream position a step reads belongs to the snapshot and the hash.
- **It follows disclosure.** A stencil reads neighbours, so stepping a field
  reveals every cell the step reads. Only a field the recipient's view reads
  whole goes by inputs; a field with any withheld cell keeps output delivery.
  The mode is decided by the view, not by an author switch, and the input stream
  is shared per disclosure class (`WorldImageClasses`), not built per recipient.
  Inputs carrying cells and amounts reveal no more than the whole field's
  outputs would.
- **It is gated on equal step identity.** Rule 4 promises bit-identity at one
  code version, so the mode needs the field's rule program hash and the engine's
  step version to match on both sides. A mismatch past that gate is a defect to
  count and report: the recipient is corrected once, and a field that mismatches
  repeatedly falls back to output delivery for that recipient rather than
  looping on corrections.
- **The check and the correction are block-shaped.** Per-block hashes, combined,
  on the blocks the quiescent-block stepping uses, so the periodic check costs
  the changed blocks and a mismatch resends blocks, not the grid. A recipient
  more than a few ticks behind takes a block snapshot instead of stepping the
  backlog; a field entering a recipient's interest arrives as a join snapshot.
- **The recipient never runs ahead.** Prediction keeps reading the last
  authoritative field state, as it reads delivered cells today.
- **The cost lands where the work is.** The step moves to every recipient, so it
  runs on tick jobs, never the frame thread; a recipient steps only the fields of
  regions it holds resident, which matters because every world a portal shows
  would otherwise step its fields too; and it lands with quiescent-block
  stepping, so a settled field costs nothing to step.

Field state that goes by outputs travels as runs keyed by field ordinal and is
applied once per delivery; both modes share that one apply path.

### A body shows each reader the face its disclosure allows

A token that is a body on a holodeck can carry hidden information on it: a
hidden-rank game's piece shows its rank to its owner and a blank face to
everyone else. **The invariant:** the face a reader is drawn depends only on
cells that reader may read; a reader withheld a piece's rank is never sent it,
in state or in the placement rows that pick what is drawn.

**The door.** A face is a placement that rides the body (`attach { placement:
<body's placement> }`) and responds to state: its `respond` entries pick the
creation it shows by comparing the hidden row's cell (`rank[piece] == r`), and
its authored prototype is the face every other reader sees. Every recipient's
placements pass `WorldStateDisclosure.DisclosedPlacements`, which hands a
responding row to a reader with the holding bit of every entry over a cell the
reader may not read cleared (`WorldPlacementResponse.Disclosed`); the reader's
presentation draws `ShownPrototypeId` from that holding, so the face the
authority chose never reaches a reader who may not read the row it read. A
revealed rank is a public row the same face, or a second face on the body's
other side, responds to. A body's own look stays the same for every reader, and
its collider is its kit's, so nothing a hidden cell picks moves the
simulation. `WorldPlacementAudiences.Varies` counts a responding row over a
withholding row as varying. A rigid attached face draws as a riding copy
(`WorldRigidAssets.Rides`), one copy for each audience a shared residency
serves, each tagged with its audience at placement and at every frame's pack
(`WorldRigidAssets.PackRiding`), so a viewer overlaid on another's residency
draws its own face and never the host's. The setup is the seat's too: a side's
swaps and, while it arranges, its cursor are rows its seat alone reads, and the
seat's audience row names the chair's holder only while the station shows the
game. **Where it
stops:** the shown face is decided only for the reader's own stream. A local
screen draws the operator's view until [a local screen draws as its
seats](../plans/disclosure.md#a-local-screen-draws-as-its-seats), so two seats
on one machine see both armies' ranks, as they see both Crazy Eights hands; a
rule that writes a hidden cell into a public row declassifies it, as every rule
write may.

### A rule that plays for a reader reads as that reader

A computer playing an empty chair in a hidden-information game must decide from
what that chair's seat may know, never from the other side's hidden rows.
Rules are the authority's program and read any row, so "the computer's rules
remember not to read it" is a convention, not a guarantee.

**The invariant.** While a binding of a rule that declares `audience:` is
evaluated, the arena serves it no row withheld from any reader of that
binding's audience: not to read, not to write, and not to ask whether the row
moved. The audience is the readers a Text row lists, as a row declaring
`readersFrom` that row admits them; a family names one such row per family
index, and in a sweep over a row family the binding of index `m` decides for
member `m`. An evaluation that asks for a withheld row decides nothing: its
firing rewinds, its latch keeps the verdict it last held, and the refusal is
counted against the rule (`RuleEffectRefusal.WithheldFromAudience`).

**The door is the arena.** A guarantee read off the compiled rule would rest
on every fact naming every row its body reads, and a fact that left one out
would break it silently. This one rests on no fact. `StateArena.ExchangeFence`
installs an `ArenaFence`, and while one is installed every member of the arena
that names a row (by ordinal, in a set, through a pool, an instance handle or
an undo group) asks the fence first, and for a row it withholds throws
`StateFenceException` before it reads or writes anything. A member that reads or replaces the whole store (a hash, an export, a
snapshot, a load) serves a fenced arena nothing, and a feed (`TryReadMoves`,
`TryReadCellMoves`, `FlagOpenRows`) leaves out the rows the fence withholds.
Whatever asks, an operand, an effect's write door, a transform's kernel, a
host's fact reading a row, a cache following a row's generation, reaches a row
only through those members, so none can leave a read out. One law calls every
public member of the arena under a fence and fails for a member that serves a
withheld row or is not listed as naming none
(`ArenaFenceLawTests.EveryMemberThatNamesARowRefusesAWithheldOne`), so a member
added later is judged or is classified.

**What admits a row** is declarations alone (`ArenaFence.Judge`): the row's
declared policy encloses every audience of the fence
(`StateVisibility.Encloses`); so does every ordered zone containing the row's
tokens, which decides who may see where a token lies, the token domain the row
is keyed over, which a mint into it consults, and every row its clock is nested
on (`StateCatalog.AdvanceChain`), whose line its live value follows; and none
of them may carry cell policies of its own. A paced fold's walk rows
(`StatePace`) are authority-only so no stream carries them, and are judged as
the paced row they serve. Each arena resolves a fence to one bit a row over the
declarations it holds, and again when it adopts others, so a redeclared policy
is followed without a recompile.

**A row is served for writing on the terms it is served for reading.** A write
door answers from what its row holds (an add's overflow, a text edit's length,
a mint past capacity or outside its domain, a remove of an absent cell, an
exhausted draw, a zone's move), and a committed write moves the row's version
only when the value differed, which a fixpoint pass, a schedule and an undo
turn then ask about. One predicate covers all of it, and matches what a player
is held to: a player's mutation may name only rows its view admits. A rule that
must leave something where its audience cannot read writes a row its audience
can, and a rule declaring no audience carries it on.

**One door installs the fence for each visit, and one for each binding.**
`RuleEvaluator.EvaluateRule` is the door every visit of a rule enters, whoever
asks for it: an in-place walk, a due list (`VisitDue`), a group's pass, a
search's judge over its twin, and a host's own evaluation of a rule kind it
claims (a decision, an interaction), which runs inside it. It installs the
fence every binding's readers pass (`RuleAudience.Every`), which covers the
sweep's key set and a bounded source's keys. `RuleEvaluator.EvaluateOnce`, the
door every binding is evaluated through, installs that binding's own member's
fence (`RuleAudience.FenceFor`), so a family audience's binding reads its own
member's private rows; a swept member's key set is read under that member's
fence too. Bindings under a firing ceiling (`maxFirings`) are coupled, since a
later one fires only if few enough earlier ones did, so each runs under
`Every`. A group any member of which declares an audience runs whole under the
join of those members' fences (`CompiledRuleGroup.Fence`): its trigger and
locals, its undo turn's books, every member's visit, and a fixpoint pass's
question of whether its write set moved. Each of these (a visit, a binding, a
due sweep, a group's tick and a run's guard) installs its fence through one
method, `RuleEvaluator.UnderFence`, which puts the arena back as it found it
whatever ends the work and answers whether the arena refused the work a row,
by an exception or by a refusal a handler swallowed.

**Why it leaks nothing.**

- A refusal is decided by which row is asked for and by declarations, never by
  a value. A cell policy is a value a command changes, so a row whose cells may
  carry one is withheld by its declaration and no policy value is ever read to
  judge.
- Which row is asked for rests only on rows already served. Until the first
  refusal an evaluation has seen its rule's program, the tick, and rows the
  fence admitted, so that it reaches a withheld row at all, and which one, is a
  function of what its audience may read.
- Nothing computed after a refusal survives it. The exception unwinds to the
  door; the firing's scope rewinds with everything it wrote and queued
  (`Commit` with a faulted proposal); the latch entry is left as it stood and
  no verdict stands for a schedule. `StateArena.FenceFaulted` latches the
  refusal, and a firing reads it before it commits, so a handler that swallowed
  the exception changes nothing.
- The books kept beside an evaluation reach no decision. The due list's drain,
  a family snapshot's check, and the host's work at a firing's commit or rewind
  (its publication, a document it installs, its facts' versions) run with the
  fence lifted (`LiftFence`), since they follow every rule's rows. They decide
  only whether a binding is judged again, and judging a binding again whose
  inputs stand reproduces its verdict: evaluating every binding every tick is
  what a schedule stands for (`RuleEvaluator.SchedulingEnabled`), and a replay
  runs both and compares the state. The stand checks a binding makes of its own
  verdict (`VersionsMatch`, `CaptureVersions`) are inside the fence and judged
  as reads.

**What it costs.** With no fence installed, each row-taking member of the arena
pays one field load and a branch never taken. Under a fence it also tests one
bit. A fenced binding pays two exchanges, each a reference swap once the arena
holds the fence's rows. Nothing allocates. A refusal costs an exception, which
only a rule reaching past its audience pays.

**The compiler refuses early what the compiled form shows.**
`RuleAudience.Require` judges, by the same `ArenaFence.Judge`, every row the
compiled rule names (`RuleDataflow.CollectDecisions`: its reads and its
writes). Each access carries the scope of the bindings that make it
(`CellAccess.Member`, the family index of the only bindings that make it, or -1
for any), so an access meets the one binding class of its index, or every class
when its scope is any or the bindings are coupled; an access at an index the
sweep never binds is never made (`CompiledRule.Binds`). The group compiler
judges the trigger, its locals, its undo rows and every member's accesses
against each member's audience, coupled, and a rewinding rule against its
group's rows once they are bound. This is the author's early, located refusal
(`ReadsPastAudience`), exact wherever the compiled form names the row. It is
not the guarantee: a row it does not show is refused by the arena when it is
asked for.

**Where it stops.**

- **Rows only.** A read through a world fact beyond rows (bodies, fields,
  placements, hosted screens) is not judged, since what it discloses depends on
  what each recipient's view holds (`WorldRuleDisclosure`); [the open
  item](../plans/disclosure.md#open-items) covers it and the rows whose cells
  carry their own policies, which a fence withholds whole.
- **Members that name no row.** The journal's entries, the key table, the
  layout (a growable row's reserved room included) and the arena's move and
  revision counters are the scheduler's and the host's books. No fact reads
  them, but a fact is handed the whole arena (`IStateReader.Arena`), so that is
  a convention the fence does not enforce; the same open item carries
  narrowing what a fact is handed.
- **A derived board is its own row.** What the arena derives into a board from
  its tokens and codes rows is that board's content, served by the board's
  declaration, as the wire serves it.
- **A rewind is judged by its group's rows.** Whether the group kept a turn to
  rewind also rests on what the group's own members decided; that is the
  group's output, as a member's write is.
- **A rule's write declassifies.** A rule that copies a row it may read into a
  wider row has disclosed it, as every rule write may; a computer's scratch
  rows take the seat's audience.
- **The shared work budget.** A sweep carried to the next tick when the tick's
  rule allowance runs out is a resource channel, like the arena's byte ceiling.
- **One evaluation holds the arena at a time.** A host serves no other reader
  while its tick runs, so a fence installed for a binding judges that binding's
  work alone; a commit that replaces the arena leaves the retired one unfenced
  and the live one fenced.

The hidden-rank game's computer
(`worlds/standard/games/hidden-ranks/rules.puck`) declares it on every rule
that weighs or arranges for a side.

---

[Decisions](README.md) · [The programme](../plans/state-and-language.md)
