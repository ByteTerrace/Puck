# Puck.World.Transpiler

`WorldCompiler` expands the source module layer before emitting the world document. `import` loads modules and their lexical constants
without copying a fragment's ordinary rows; `use` binds typed arguments, expands the selected module, and applies
the schema-owned name registry to aliased instances so declarations and internal references stay paired. Expansion
shares the normal compile-time depth and work budgets. Diagnostics retain the defining source path, while source-map
origins retain both that path and the nested module-instance chain.

A composition source declares several `world name = module(...)` outputs, then connects them at the root. `border
a.east, b.west { height: 16m }` derives the two frames from each world's unique `ground` block; use
`a.floor.east` when a world has several grounds. A pitched boundary writes its frame explicitly with `center`,
`yaw`, `pitch`, `width`, and `height`. Optional `hysteresis` widens the ownership deadband on both reciprocal rows;
the runtime still enforces its larger derived safety floor. `door a.arch1, b.arrival` requires `arch1` to resolve to
a real placement face and `arrival` to a spawn point; it writes the destination/reference pair on both sides and a
return arch in `b`. Every generated reference names the sibling `<world>.world.json` output.

`ground floor { center [0, 0, 0] size [12m, 12m] }` emits an ordinary solid box placement and supplies the
compile-time side geometry used by borders. Under `use patch as wing`, the ground's placement is `wing$floor` and its
generated prototype `wing$ground$floor`, like every name the instance declares, and a border names it through the
alias (`west.wing.floor.east`), so two aliased uses of one module stand two grounds. `spawn arrival { at [0, 0, 4m] yaw: 0deg }` emits an ordinary spawn
point. Their composition-only descriptors are removed before canonical JSON is returned.

The `puck.world.definition.v1` VOCABULARY for the `.puck` authoring language: it compiles a parsed document to world JSON
and decompiles the other way. The language itself—parser, syntax tree, diagnostics, formatter, import resolver,
unit arithmetic—is [`Puck.Transpiler`](../Puck.Transpiler/README.md), which knows no schema at all. `.puck` is an
authoring layer: JSON stays the wire form and the checked-in source of every shipped world.

## Pipeline

`Puck.Transpiler`'s `PuckParser` (source → syntax tree) → `Lowering/WorldDocumentEmitter.cs` (tree → JSON) /
`Decompiler/WorldDecompiler.cs` (JSON → tree → source) → `Validation/{PuckLinter,WorldSemanticValidator}.cs` →
`Lsp/PuckLanguageServer.cs` (editor integration). The core's `ModuleResolver` composes `import`s.

[`WorldCompileSession`](WorldCompileSession.cs) is the one entry point into that pipeline, and every host holds one:
the CLI's verbs, the World's boot, reload and source watch, the language server and the browser engine.
`WorldCompileSession.Shared` is the process's. `Compile` and `CompileFile` are source text in, canonical document
out, having parsed with this vocabulary, walked the import graph
(`ImportHandling` picks validate or neither) and resolved authored vector text against the
`.embeddings.json` lock beside the source. `asset "path"` additionally checks the `<stem>.assets.json` lock beside the root
source; explicit refresh prepares pins without writing until the caller saves after validation. See
pinning file assets for the CLI workflow.
Pass `allowMultiple: true` to consume composition outputs through `WorldCompilation.Worlds`; each output owns
its JSON and source map. `RequireJson` refuses an ambiguous composition.
`WorldCompilation.TestWorlds` carries the generated world each `test` block asked for, beside — never inside —
the documents above: a source compiles to the same bytes whether or not it, or a module it uses, writes tests.
A block with no `with` clause is added to the document it stands in; one with a subject stands that module up on
its own under the test's arguments; and a block written inside a `module` body is carried to every `use` and
every `world name = module(arguments)`, restated there under that instantiation's arguments and named for the
instance, once per distinct instantiation. A block with no `with` clause at the root of a source that emits
worlds by name is the composed run: one document per world, carried as `WorldTestWorld.Json` for the first
declared one and `WorldTestWorld.Siblings` for the rest, with that first document's `schedule.instances` arming
them and its `references` rows repointed at the generated file names. In a test about one world, a block named
for a sibling document in `expect` (`garden { … }`) is not lowered into that world: `WorldTestWorld.Foreign`
carries each such line as a `WorldTestForeign`, which `puck test` lowers into the sibling document once it has
composed it (`TryApply`). Booting them is `puck test`'s, not this assembly's. The CLI writes each declared world
beside the source, or into the directory named by `--output`. `WorldCompiler`, which orders the stages, and
`WorldDocumentEmitter`'s lowering are internal to this assembly and reached only through a session, so `puck compile`,
`puck lint`, `puck embed`, the language server, the game's boot path, the composition and every test harness run the
same stages in the same order rather than each assembling its own. The import walk reads every library through the
session's parses (`Puck.Transpiler.Modules.PuckSourceTable`), held by the digest of the library's bytes, so a library
every source imports is parsed once per process; `world.boot.puck-parses` counts the parses a compile actually made.
The cartridge vocabulary is this one's peer and lowers through `CartridgeDocumentEmitter`, whose import walk reads
through the same `PuckSourceTable.Shared`.

`WorldStaging` composes generated test worlds and composition worlds beside their
source before relocating their file references to the staging directory. A font
whose relative path would become absolute across drives is copied into that
directory's content-addressed asset store. Its declared hash stays unchanged,
so staging preserves the runtime hash check. Same-drive references stay relative,
and fonts with an authored absolute path remain invalid. The staging directory
owns the copied bytes along with its sibling world documents.
When a test or federation run follows references such as `../b/mid`, staging
finds the source directories' common ancestor before publishing any files.
It mirrors that tree inside the run directory and returns the resulting entry
path. A relative reference can therefore climb without writing above the run.
The composer's optional `WorldDocumentOrigins` follows the winning source field
through import merges, aliases and tombstones, so staging checks the
effective font's original spelling; an overridden or dropped font contributes
neither an asset read nor a new refusal.

A door that needs only a source's documents compiles through the session's `TryCompile` instead: the game's boot
loader, the composition every import reads through (and so `world.reload`), and `puck test`'s compile of
the source its tests generate worlds from. Document compiles omit test lowering; `puck test` requests a distinct entry
with tests included, and asks for it unheld (`hold: false`), so each source's generated worlds live only while it is
staged. An editor buffer compiles through `CompileBuffer`, which holds the latest compile of each buffer by its path
and text, so a diagnosis, a hover and a completion over one unchanged buffer compile it once. A compile reads the file system only through `Puck.Assets.CompileInputs`, which
records every fact it learned — the bytes of the source, of each module the import walk read, of the embedding and
asset locks and of every hashed asset, every path it only probed, absent or present, and every directory whose
names it resolved an import in — and a held compile is served again only while every one of those facts still holds,
so editing a module recompiles exactly the sources that import it and nothing is compiled twice unchanged.
`WorldCompilation.Inputs` retains those facts even when an editor or CLI compiles the root directly.
`WorldCompiledSource.From` snapshots its output and facts for a view of the session rooted at it
(`WithRoot`) to compose without lowering that root again. The composer still resolves the current carrier, compares the supplied document's bytes and checks every
original input fact. An unsaved buffer records its own text, so it cannot claim the different file on disk as its
provenance. Supplying a completed root is not a compile-cache lookup and adds no cache-hit count.
The same store holds composed images with the original source-chain bytes and the complete input facts, so an
unchanged boot can skip the import merge too. Its identity includes the resolved path, source kind and
catalog fingerprint; its persisted header includes the compiler identity and format shape. Both kinds stream
through the atomic writer while computing the checksum, without staging the entry in a second byte buffer.

A single-document compile without tests records the source and output byte positions of directly
authored strings classified as literal text by the schema. On a later edit the compiler restores the
old tokens in the changed source and checks the complete file digest. Every other file fact must still
hold. The compiler can then emit just the changed strings and adjust their positions.

For generic root sections, the compiler also indexes closed scalar expressions, including arithmetic
and interpolated text, and their transitive local bindings. The compiler resolves lexical references
to check that each binding's readers belong to the indexed set. Each edit reparses the source and
checks the remaining statements in order, together with every other file fact. A changed binding
lowers with its affected readers. Mixed sections can replace individual scalar values.

A section written entirely by these properties can gain, lose or reorder properties. The section
itself can be inserted, removed or moved when it has exclusive ownership of its output key. A
document made entirely of these sections and their bindings can also introduce, rename or remove
bindings. The emitter restores canonical key order and copies unchanged sections directly from
their previous byte ranges. Replacements use ordinary lowering and model conversion. A changed
binding with other readers, a key collision, an import change outside the proved literal edits,
a diagnostic or insufficient remaining evaluation budget takes the full compile path. Requests
for source maps also use a full compilation.
`world.boot.declarations-lowered` counts root statements submitted to lowering, including bindings.
`world.boot.declarations-emitted` counts expanded root statements sent to the emitter, excluding bindings.

A persisted literal edit reads the old indexed values for the proof and streams unchanged ranges
straight into the new document. A prepared file revision also holds an independent record of the
composition's import reads and root member digests. When the imports still stand and only a section
of opaque text written exclusively by the root has changed, the reader can take the new section
directly from the compiled bytes. Its content pin covers the new root digest and every original
import digest in chain order. For a root override of a presentation or timeout setting, the receipt
can retain the root and merged host or population sections up to 32 KiB each. It accepts an edit
only if the same scalar position was already overridden by the root and all other setup inputs
still match. The same model parser, preparation guards and authority checks apply.

When the imports and root shape still match, the composer compares each changed section's declarations
and ordered references before reusing the layer's namespace walk. A changed name repeats the walk.
`world.boot.compiled-literals` counts the values emitted from the proved edits.
`world.boot.composition-walks-shared` counts the edited layers that kept their walk.

A document name resolves through one index per directory,
[`Composition/WorldSourceIndex`](Composition/WorldSourceIndex.cs): each `.world.json` document carries the name it
spells and each `.puck` source exactly the names it emits (`WorldCompilation.EmittedNames`), whatever its stem, read
from its parse alone (`WorldSourceDeclaration`) — never a compile, since a compile reads its own imports through the
same index. A source emits nothing when it names no schema, declares no world, and holds only `let`,
`template`/`module`, `import` and `test` blocks at its top level (a module library); each world it declares
when it declares any; and its stem otherwise. The lowering admits a world only as the parse reads it, declared at the
top level under a written name, so the index and every compile agree by construction, and a law holds them to agree
over every tracked source. The composer, `puck assemble worlds` and the official build all resolve names through it.
Resolving a name reads the directory's listing and every source there through `CompileInputs`, so a compile that
resolved an import is served again only while no file there was added, removed or renamed in any letter case and no
source there changed its bytes; the index holds each parsed declaration by the digest of the bytes it came from. Held compiles live in memory and, once a host calls
`Persist` (the game and the CLI name `compilations` in the per-user Puck directory), on disk under an identity of the
compiler's own assembly closure, so a later process compiles nothing an earlier one compiled. That identity names the
entry file together with the source's key, its full path spelled with `/` and case-folded where the file system
ignores case, so different builds sharing the directory keep their own entries instead of evicting each other's. A
write keeps the directory to `MaxPersistedEntries` entries and removes the temporary files an interrupted write left.
Concurrent misses on one source compile it once, the rest waiting for that compile, and every file fact a compile
records is a full path. A failed compile is never held. Each compile and each answer counts under the `world.boot` work source (`world.boot.compiles`,
`world.boot.puck-cache-hits`). The session's `TryLoadForAdmission` admits a compiled single-document source exactly as
the game boots one. A persisted entry's file facts are proved from the start of the entry, before the rest is read or
its digest checked.

Within a compile the session keeps finer products too (`WorldCompileSession.Kept`, a `DocumentKeptEvaluations`): every
call of a document-level `function` with value arguments and every document-level `let`'s value, each with a record of
what it read, so a later compile, an edit's included, is served each one whose reads still stand and evaluates again
only what read what the edit changed. A record's reads include every annotation it read through its key (the document's
directory, whether tests are emitted, the embedding lock) and every file it read through `CompileInputs`, so a record
kept for one root is served to another only where those answer alike. A served compile is the compile a session holding nothing makes, byte for byte
and work unit for work unit (`IncrementalCompositionLawTests`); `world.boot.kept-served` and `world.boot.kept-work`
count what was served.

A process that has finished compiling lets go of all of it: `ReleaseBetweenLoads` drops the session's held compiles,
its kept evaluations and its table's parses (later loads read them again, from the persistent directory where it has
them), and `WorldDefinitionFileSource.ForgetComposedDocuments` the composed images. A player calls both after its boot,
and `puck assemble player` once its composing is done, before the boots it waits on for hours. The lowering's stack lane
keeps nothing of a finished compile either: a lane's call lets go of what it read and returned (`StackLane`), and a
thread's spare recorders keep no storage a large evaluation grew (`KeptRecorderMemoryLawTests`).

A cold source compile composes its imports to read inherited enum declarations.
The composer attributes that work to `world.boot.compile-documents-read`,
`world.boot.compile-compositions` and `world.boot.compile-compositions-shared`.
These counts have class `pacing`, since a held compile skips the work. The
admission's ordinary document-read, composition and shared-composition counts are also `pacing`, since a held
composed image skips that work. Admission parsing, validation and rule-compilation counts stay deterministic.

## The construct table

Every construct of this vocabulary is described once, in
[`Vocabulary/`](Vocabulary/): its keyword, the members it carries with their
kinds and defaults, the document member it lowers to, and what the printer
requires before it may print a document node back as that construct.
`Puck.Transpiler`'s parser asks it which modifiers a declaration writes bare,
`Decompiler/`'s sugar guards take their admitted and required key sets from it,
`Lsp/`'s completion and hover are generated from it, and `puck generate vocabulary`
writes [the manual's table](../../docs/reference/world-vocabulary.md) from it
(`puck generate vocabulary --check` fails on drift). Adding a member to a construct is
one edit there; the sections below narrate what those rows mean.

## Grammar

### Documents and blocks

```puck
schema: "puck.world.definition.v1"

let name = expression                 // compile-time constant
template name(param, param2 = default) { ... }
import "name" [as alias] [defaults]     // a library's lets and templates, or a document composed in (never "name.puck"); defaults: the document this one refines
export read|action|binding name, name2       // names may wrap onto lines indented under the keyword;
                                             // a facet word alone on its line is an empty exported array

identifier [target] [name] { statements }   // a structural block; up to two leading tokens name it
identifier [ elem, elem2 ]                    // an array property (outside a rule body — see below)
identifier: expression                       // a property whose value is a SCALAR
identifier(k: v, k2: v2)                      // a call expression statement
identifier                                    // a bare flag statement, only where nothing else could follow on
                                               // the line (e.g. a placement row's bare `solid`, standing in for
                                               // `solid { margin: 0 }`)
```

A container value is printed as a block and a scalar takes a colon—`host { }`, `cameras [ ]`, `documentId: "puck"`
—at every depth and inside an object literal too. A colon in front of a `{` or a `[` (`host: { }`, `palette: [ ]`)
reads as the container written without it: both spellings parse to one node, and the printer writes the form
without the colon. A name that merely stands for a container keeps its colon (`origin: bounds`), and a call's named
argument keeps its colon too (`worldPoint(point: [0, 1, 0])`), being call syntax rather than a statement.

A section whose model holds a `rows` list beside optional policy members (`kits`, `looks`, `placements`,
`captures`, `schedule`, `navigation`, a deal's `assignment`) takes the array of its rows directly when it authors
nothing else: `kits [ { name: "kart", … } ]` lowers to `"kits": { "rows": [ … ] }`, and `looks: map(…)` fills
`looks.rows` (`WorldSectionRows`). A block holding only `rows` is refused (PUCK123); one that also authors a policy
member keeps its block (`looks { assignment { … } rows [ … ] }`), and the decompiler prints the array form exactly
when the rows are all a section holds.

Expressions: the rule language's infix operators, grouped by the binding the operator table
(`Puck.State.ExpressionOperators`) gives them ([Comparisons are 1 or 0](../../docs/reference/dsl.md#comparisons-are-1-or-0)), `.` member access, `(...)` calls,
`[a, b]` arrays, `{ k: v }` objects, `a..b` ranges, `#rrggbb[aa]` colors, and number literals with an optional unit
suffix (`s ms hz rad deg m mm cm % pct` and compounds such as `m/s`, `rad/s`), every one of which is checked against
the target model member's `[DocumentUnit]` contract carried through lowering (`WorldDocumentVocabulary.ClassifyDestination`;
what the suffix is worth is the core's `UnitConversion`)—a unit on a model member that admits none is PUCK024 and a
unit the member's own dimension does not admit is PUCK025, so no suffix ever converts a value silently. Plain
compile-time `let` objects carry no model destination, so units, `hash`, and `shade` lowering apply only once a value
lands on a model member with that contract. A call `name(k: v, ...)` lowers to `{"$type":"name","k":v,...}`—the
universal escape hatch for any `$type` object; positional args are special-cased only for `orbit`/`fov`.

A member has one spelling, and the document model decides which. Lowering carries the model type each value
fills — the document at the root, a generic block's member, a call's arm, an argument's or a property's own type,
a list reduced to its element — and `WorldCallArguments` (`Puck.World.Schema`) reads the member from it: one the
name registry gives a `Names`, `Key` or `Expression` role, or one typed `StateChannelRef`, `CellName` or
`ExpressionProgram`, is written bare in the same grammar a sugar line uses; an enumeration member is one bare
word, in any case the document reads; a `string` member is text and takes a string literal. A holder's own
`name` declares it and is written as its construct writes it. The rule holds in a call's arguments, in an object
literal's properties and on a block's property lines alike.

```puck
setState(state: mancalaBoard, key: 6, expression: final0)
transform sort(row: heartsHand, by: [{ row: heartsRank, descending: false }])
designate(key: $each, register: "companion", targetKey: $right)
designate(key: $each, kind: Point, register: "errand", placement: office, position: [0, 0, 2])
designate(key: $each, kind: Point, register: "errand", pointX: marketX, pointY: 0, pointZ: marketZ)

rule "advance" {
  mode: Level
  forEach: pieceCode
}
```

A plain string literal where a member is written bare is PUCK110, a bare word where one is text is PUCK111, and
both name the spelling to write. A colon channel written bare is PUCK106, as it is on a sugar line.

An interpolated string computes one name, one key, one number or text at compile time, and never an expression.
As a member's whole value it computes that member's name, key or text: `key: $"piece{i}"`,
`forEach: $"heartsHand{seat}"`. Inside a bare expression or key it is an atom, read as the one token it
computes wherever a name or a number may stand, so what it computes adds no syntax to the text around it and
is never read again as a binding, an enumeration word or a family:

```puck
setState(state: hp, expression: pieceCell[$"piece{i}"] != aiBefore[$"piece{i}"])
setState(state: hp, expression: $"distance{seat}"[pieceCell[$each]] + goalCamp[$"{seat}"])
setState(state: seen, key: card, expression: board(cellOf, surface, placement, $"card{card}"))
```

A result that is not one bare name is read backquoted, so `$"placement:card{card}"` names that one key. An
expression written as an interpolated string is PUCK112, and the message names the bare spelling. A sugar line
holds its operands as text alone and reads no atom; the line's call form does.

A computed state reference to a pool field is materialized as the
same structured reference as a bare field; this also applies to references inside bound objects and lists.
The empty string names nothing and stays `""`. A name that is not one bare word is backquoted, the operand
grammar's own quoting, which has no escape: a state row or cell key cannot hold a backquote, and any other name
holding one is written as an interpolated string instead.

A bare expression or a computed key resolves compile-time bindings before it names rows, so a `let` that
shares a row's name shadows the row: give the binding another name. `row.key` names a literal cell key;
`row[expression]` evaluates its expression. Thus `deck[card]` reads the lexical value `card`, and an unknown
bare name is an error. A string names a literal key: `deck["card"]`. Read a local by its name, including
inside brackets; a function name denotes a function only when followed by a call. The old `local(name)`,
`row[(expression)]` wrapper and `row[slot[$value]]` workaround are refused with their replacements.
One bare word in a name's
position reads a binding only where
the binding holds a name or a list of names, and a word an enumeration member admits is that word even where a
binding shares it. `d["name"]` over a compile-time binding is a compile-time read whose value is the operand.
An interaction object binding is lowered in its destination's reference context, keeping its defining constants.
Its contextual result is never reused as a cached plain-data value;
reading the binding elsewhere first cannot change which fields an interaction expression reads.

A construct with a lowering of its own — `state`, `placements`, `prototypes`, `shapes`, `views`, `materials`,
`addons`, `cartridge` — reads its own grammar and stands at no position, so nothing inside it is classified. A
rule's own property lines, its decision's and an option's are classified against their model types. An
interaction binds the instance on each side as `left` and `right`, so its effects write a pool field
`right.hits` as a rule writes a claimed instance's; the `{ binding, field }` object is refused. Arms that share
a discriminator agree on every member they share, which `ArgumentSpellingLawTests` holds,
`MemberSpellingLawTests` holds the rule at each position, and `OperandAtomLawTests` holds what an interpolated
string computes and where an atom stands.

The core language's `[a]`/`["k"]` indexing, `for`, and `$"..."`/`"""..."""` string forms are ordinary parts of this
grammar too—a world document is where they earn their keep: a rigged part authors one `positions`/`rotations`
array per bone and a `for i in range(0, n) { shape ... $"name-{i}" { position: positions[i] } }` to place one shape
per element, rather than n hand-written blocks. They are the core's, not this vocabulary's own, so their rules
(compile-time-only sequences, no escapes in a raw string, `[` adjacency) are [`Puck.Transpiler`](../Puck.Transpiler/README.md)'s to state.

### `when` gates

`when`, `if`, and `expect` take ordinary expressions. Numeric zero and absence are false;
nonzero values are true. `and`, `or`, and `not` return Int 0/1; `and` and `or` skip an
unneeded right operand. Their precedence is below comparisons, while bitwise operators
bind above comparisons. See the [operator table](../../docs/reference/dsl.md#comparisons-are-1-or-0).

The emitter chooses `compareState` for a simple state comparison and `compareValue` for
an expression comparison. Numeric kinds are inferred; `: Int` and `as Int` are refused.
The decompiler prints expressions, retaining the document call form only where sugar
would change the document's structure.
### Rules

A rule's own spelling, the effect statements its body admits, and the decision block's members are rows of
[the construct table](../../docs/reference/world-vocabulary.md) — read each construct's `Grammar` there rather
than a second copy here. What those rows mean, and what the lowering refuses, is below.

`if`/`else if`/`else` lowers to the state engine's conditional effect (`"$type": "if"`): `condition` through
the same predicate lowering `when` uses, `then` for the branch a true condition fires, and `else` (omitted when
absent) for the alternative. An `else if` chain is one nested `if` node per level—the parser's own shape for both
an authored `else if Gate { }` and an authored `else { if Gate { } }`—so a chain of any length lowers, formats, and
decompiles the same way a single branch does, with no separate case anywhere. A `transaction` may sit inside an
`if`'s branch when the `if` is not itself already inside one (transactions still never nest—PUCK019); `repeat` and
`break` still have nothing to lower onto in a straight-line rule body and stay refused as PUCK037.

A compile-time `for`, `if`, `let` or rule template inside a rule or step body, or inside any effect list, is
expanded before the body lowers (`DocumentLowering.ExpandBody`): the rule carries the locals and effects each
iteration produced, lowered under that iteration's bindings, so the rule compiler and the work sheet see only
ordinary statements. Locals evaluate in declaration order before the gate and effects, so a gate or effect may stand
anywhere; a local that reads a local declared after it, or itself, is PUCK146. A local declared in a loop takes an
interpolated name (`local $"fit{t}"`) and later statements read its resolved name. A `when`, a `decision` or a
nested `rule` inside such a loop is PUCK114.

`row[key]` (a *row reference*) is read as one span—a name plus zero or more adjacent `[...]` groups—and
resolved through `ExpressionSpelling` to exactly one state-read token; a literal key may equally be spelled
`row.key` (one dot on an unreserved, unquoted name—more than one is a parse error), which parses to the identical
token. `row[key] = rhs`/`row.key = rhs` only means a cell
assignment inside a rule/transaction/option/onFailure/onNoChoice body—the same `identifier[...]` outside such a
body still means the existing inline-array-property sugar. An `rhs` is a string literal (`Text`), a number carrying
the `s` unit (`ValueSeconds`), or opaque operand text the lowering stage classifies into `Value` /
`FromState`+`FromKey` / a verbatim `Expression`.

### Decisions

Compound assignment is admitted in world rules. `-=` adds the negated operand,
preserving `+=`'s envelope behavior. `*=`, `/=`, `%=`, `&=`, `|=`, `^=`, `<<=`
and `>>=` set the corresponding expression's value. A computed destination key
is evaluated once when that effect runs, after all preceding effects.

`decision`, `option`, `interrupt` and `onNoChoice` are rows of
[the construct table](../../docs/reference/world-vocabulary.md). `periodSeconds` and each option's `score` are
required.

### Shapes, placements, and prototypes

`shape Type "name" { ... }`, `placements { policy { ... } placement "id" { ... } }`, and
`prototypes { prototype "id" { document { ... } } }` are ordinary named/targeted blocks—no dedicated grammar
beyond the bare flag statement above (`solid` inside a `placement` row). `prototypes` admits `prototype` rows only
(it lowers to a bare array, with no object for a property to land on) and `placements` admits `placement` rows and
plain properties; anything else inside either is PUCK036, never dropped. The values each elides, and the values the
emitter fills back in, are one table: `Lowering/WorldDocumentRowDefaults`.

A `prototype`'s `document` is an ordinary nested block: `Lowering/WorldDocumentEmitter.LowerBlock`'s general case
lowers it like any other block, so a `shape` statement inside it reaches `LowerShapeBlock` the same way one at a
creation document's own root does, and `Decompiler/WorldDecompiler.DecompileNamedBlock` routes a nested `shapes`
array back through the same shape sugar on the way out. A `prototypes` row's identity (`WorldPrototype.Id`) is the
block's quoted name, the same way `WorldPlacement.Id` is a `placement` row's; a row with no `id`, or a
`document.shapes` row with no `type` (a defaults-merge patch that only names the facets it overrides on a base
document's shape, by `id` alone), cannot round-trip through the block grammar and falls back to the generic value
path for the whole `prototypes` array or the whole `shapes` array respectively, rather than guessing.

`ShapeDocument.Group` carries no default in that table: the authored corpus omits the key on some shapes and
carries it on others, so filling one on lowering would add a key the source does not have. (The engine cannot tell
the two apart—`CreationCanonicalizer` normalizes an absent `group` and an explicit `0` to the same value—but
round-trip fidelity is the constraint here, not engine semantics.) It passes through both directions
unconditionally, like `material` or `parent`.

### Seeded placement candidates

`blueNoisePoints(width, depth, minSpacing, seed, worldSeed)` evaluates through
`ProgressiveBlueNoise.SampleRegion2D` and `blueNoisePoints3D(width, height, depth,
minSpacing, seed, worldSeed)` through `SampleRegion3D`, the fixed-point progressive
blue-noise samplers. Each returns local position arrays for ordinary `map`, `filter` and
`for`, so eligibility, roads, species and variation remain authored content. The call
does not create play-time work. The normal compilation budget bounds generated
collections before allocation. Streamed scatter (`scatter { }` on a placement) is the one
way to scatter copies at play time.

```puck
let candidates = blueNoisePoints(width: 160, depth: 160, minSpacing: 16, seed: 317, worldSeed: 9)
let admitted = filter(candidates, p => p[0] * p[0] + p[2] * p[2] < 300)
placements {
  for (point, i) in admitted {
    placement $"scatter-{i}" {
      prototype: "marker"
      position: point
    }
  }
}
```

### State declarations

`state.world` is authored as an array (`world [ {...}, {...} ]`) or as a declaration block (`world { ... }`), and
every writing of it composes, either form beside the other (a template's array beside the document's block): their
rows append in order, and a row name declared twice across them is PUCK051. Only `state.world` accepts declarations; `state.body`/`state.identity` are unrelated per-participant
slot lanes, and `table`/`slot`/`pile`/`grid` anywhere else in the document (including `state.body`/`state.identity`)
is PUCK049. Inside the block, five statements are admitted — `table`, `slot`, `pile`, `grid` and `row`, each a row
of [the construct table](../../docs/reference/world-vocabulary.md), which carries every modifier each one takes.

Author an explicit `state.lattices` array, if any, before `world { }` in the same `state { }` block: a `grid`
declaration's duplicate-topology check (PUCK066) only sees `state.lattices` entries already present at its own
point in the document, and appends its own topology there.

`Kind` — `Int`, `Fixed`, `Bool`, or `Text` for `table`/`slot`; `grid` admits only `Int`/`Bool` (a board's own
`StateRow.Kind` ceiling). A pile always has `Bool` cells. See [row declarations](../../docs/reference/dsl.md#row-declarations-tableslotpilegrid)
for annotations and inference. `StateRowKinds.Canonical` gives direct cell conversions and header annotations one
spelling. The emitter checks each cell against the resolved row kind. A `local`
spells no kind either and the document carries none: the rule compiler takes the kind its expression compiles under,
which the rows it reads decide (`Int` for an expression over `Int` rows, a fractional literal compared against one
included; `Fixed` over `Fixed` rows; `Fixed` for constants alone that hold a fraction); `local name : Int`/`Fixed` is
PUCK108. A type name other than a cell kind names the enum the row's cells are drawn from, as a record
field's type does (`slot left: Element = Air`): the row is `Int`, carries `enum`, and the enum reaches
`state.enums` through the same `MaterializeRuntimeEnum` a record field and an explicit `row { enum: Element }`
use, and a world document carries every enum it declares there (`MaterializeDeclaredEnums`). A document
lowers against the enums from its document imports (`WorldCompiler` reads them through the
session's composition, and the compile tracks the files it reads) and the enums its library imports hand it: a library's
top-level `enum` is a declaration like its templates (`WorldSourceDeclaration`), which `ModuleResolver.CollectModules`
brings in ahead of the importer's own statements, never renamed, so `RegisterDirectEnums` registers it and
`MaterializeDeclaredEnums` carries it into the importer's `state.enums`. Each defining fragment supplies its
runtime enums. A name no enum it can see declares stays on the row
or field, and the validation of the composed world refuses one the composed section does not hold as PUCK119 at the
line that names it (the engine words that refusal once, `WorldDefinitionValidator.UndeclaredRowEnum` and
`UndeclaredRecordFieldEnum`); a record's name there is PUCK107, pointing at `pool`. All four are core grammar (`Ast/StateDeclarationNodes.cs`,
`Parsing/PuckParser.StateDeclarations.cs`) — the parser knows only the shape (a name, zero or more `name(args)`
modifier calls, and an optional `{ ... }*` body: `key = value modifiers*` cell entries for `table`/`grid`, bare
`token` entries for `pile`); it assigns no meaning to a modifier or keyword name, so a second document vocabulary
could reuse the same grammar for its own row-shaped declarations without touching the core.

**Computed names and cells.** A declaration's name is a bare identifier or an interpolation (`table $"judgeGrade{s}"`),
family brackets included, and inside a template a bare name that is one of the template's text bindings takes its
value, as a block's name does (`template seatCells(name) { table name … }`). Quoted names are literal at any depth.
A cell body admits `let`, `for` and `if` around its
entries and a computed key (`$"{station.id}-card{k}" = k`, or `[expression] = value` by the one bracket rule), so
`table pick { for s in stations { [s.id] = 0 } }` writes the cells a hand-built row's `cells: map(…)` wrote.
`DocumentLowering.ResolveDeclarationName` settles a computed name and `DocumentLowering.ExpandCellBody` flattens a
body, each the one door its section's expansion (`DocumentLowering.ExpandBody`) and the template renamer pass, so a
generated declaration lowers exactly as one written out. A table's `= value` is an array, keyed `0`, `1`, … in order,
or an object, keyed by its members in order (`table prices = { apple: 2, pear: 3 }`, or any computed object); a
pile's is an array of its starting token keys; any other value is PUCK053, never dropped. A key or name that
evaluates to no text is PUCK048.
`Lowering/WorldDocumentEmitter.State.cs` is the one place that interprets `table`/`slot`/`pile`/`grid` for
`puck.world.definition.v1`, and refuses every case below by name. `table`/`slot`'s own keyword-vs-property
disambiguation (a name on the same line as the keyword) also covers `grid`; `pile` disambiguates on a name and the
bare keyword `of` on the same line instead.

**Lowering, one declaration to one row.** A `table` emits `"domain": {"$type": "keys"}` only when it has no cells,
no capacity, no explicit `domain(...)` modifier, and no `phase(...)` modifier, the one shape `StateRow.InferDomain`
would otherwise read as a slot; any other table already establishes its domain, exactly as the explicit row form does.
A `table`'s cells populate `"cells"` (omitted when the table has none); a
`slot`'s `= value` populates the row-level `"value"` sugar (omitted when the slot has none, leaving the row to gain
its cell from a later write, exactly as an authored `value`-less explicit row does). Every authored `WorldStateRow`
and `StateCell` trait is admitted as a modifier through `WorldConstructs` and lowered against `WorldModelShape`:
boolean flags (`evicts`, `ruleOwned`, `gatesDrive`, `cellVisibility`, written bare or with a boolean expression),
references (`space`, `embeds`, `phaseOf`, `valuesFrom`, `witness`), ranges (`bounds(minimum..maximum, overflow:)`),
rates (`advance(perSecond: rate)` or exact `advance(perSecondNumerator: n, perSecondDenominator: d)`), and structured
traits (`domain`, `dynamics`, `cycle`, `draw`, `field`, `visibility`, `knowledge`, `phase`, `inverse`, `verdict`,
`follows`; plus `dynamics`, `cycle`, `visibility`, `observation` on cells). A single positional expression evaluating
to `null` omits the modifier so templates can forward optional traits without wrapping the whole declaration. `capacity(n)` (table/pile only —
PUCK055 on a `slot`, since a slot is always exactly one cell) emits `"capacity"`. `bounds(minimum..maximum,
overflow:)` emits `"min"`/`"max"`/`"overflow"` (the last only when `Saturate`; `Refuse`
is the wire default and, matching how an explicit row would spell it, is never written). `advance`
emits `"advance": {"perSecondNumerator": n, "perSecondDenominator": d}`, the exact reduced fraction — see the rate
rule below. `bounds`/`advance` are refused (PUCK055) on a `Bool`/`Text` row or cell, matching `StateRow`'s own
Int/Fixed-only envelope and behavior. `behavior(none)` (cell-only) emits `"behavior": "None"`; combined with the
same cell's own `advance`, `dynamics`, or `cycle`, or repeated, it is PUCK056. A value/bound literal is converted per the row's kind exactly
as the explicit form spells it: a plain number for `Int`, `true`/`false` for `Bool`, a plain string for `Text`, and
— `Fixed`'s convention throughout the engine — a decimal-text JSON STRING, never raw Q48.16 bits (parsed through
`FixedQ4816.TryParse`, reprinted through `FixedQ4816.ToString()`, so `10.0` and `10` both emit `"10"`). A literal
that does not fit the row's kind (a fraction on `Int`, a non-boolean on `Bool`, an unparseable decimal on `Fixed`)
is PUCK053.

**Piles, one row over another row's keys.** A `pile name of tokenRow` emits `"kind": "Bool"` and
`"domain": {"$type": "keysOf", "row": tokenRow, "ordered": true}` — the ordered-membership shape a `deck`/`hand`
row already carries explicitly. Each bare `token` in the body becomes one cell `{"key": token, "value": true}`, in
written order — a pile's cells are never anything but presence flags, so there is no `= value` to spell. `of`
names the row supplying the token domain; the reference is checked once the whole `state.world` block is known
(so a pile may name a `table` declared later in the same block), refusing an unknown row (PUCK059) or one that is
not a plain token-domain row — `EffectiveDomain is StateDomain.Keys`, the shape an ordinary `table` with cells
infers (PUCK060). `capacity(n)` behaves exactly as a table's own: smaller than the authored token count is PUCK054;
greater than the token domain's own declared `capacity` is PUCK062, since a pile can never hold more members than its
domain provides — a domain `table` with no `capacity` of its own has no such ceiling to check against (its own true
ceiling is `StateCapacity.MaxCellsPerRow`, the same default every uncapped row carries; its currently authored cells
are only its initial population, never a ceiling). A repeated token is PUCK061.

**Grids, a board and its topology in one declaration.** A `grid name` mints TWO artifacts from one
statement: a `state.lattices` `Grid` topology named identically to the row (`dimensions(width:, depth:)` is
required; `wrap`/`cellSize`/`origin`/`band` map straight onto `LatticeTopology.Grid`'s own fields, each omitted
from the JSON at its default exactly as an explicit topology would be hand-authored), and the row itself, over
`"domain": {"$type": "cellsOf", "topology": name, "empty": v}` (`empty` omitted at its kind's zero — a raw `long`
on the wire regardless of `Kind`, so a `Bool` grid's `empty(true)` still lowers to the numeric `1`
`StateDomain.CellsOf.Empty` requires). `dimensions`/`wrap`/`cellSize`/`origin`/`band`/`empty` are the only fields a
`grid` declaration ever generates on the topology or the domain — for custom `directions`/`elementAliases` or a second
board over the same topology, author a `table` with `domain(cellsOf(topology: ...))` alongside a hand-authored
`state.lattices` entry. A `{ "cellOrdinal" = value ... }` body populates `"cells"` with literal topology-ordinal keys (quoted,
since a bare identifier can't spell a number); a key that is not a whole number inside `0..width*depth-1` is
PUCK064, and a repeated key is PUCK061. `positions(tokenRow)` sets `"valuesFrom"` on `tokenRow` — checked the same
way `pile`'s `of` is, refusing an unknown row (PUCK059) or one that is not an integer `keysOf` row (PUCK060).
`inverse(tokens:, codes:)` sets `"inverse": {"tokens":, "codes":}` on the grid's own row (see
[`StateInverse`](../Puck.State/StateInverse.cs) — the derived-board shape the debug world's chess `board` row
uses), refusing an authored cell body in the same declaration (PUCK065, since a derived board is never also
authored) and, once both rows are known, an unknown tokens/codes row (PUCK059) or one of the wrong shape or whose
keys disagree in count or order (PUCK060). `bounds(...)` behaves exactly as a table/slot's own, legal only when
`Kind` is `Int`. A `Kind` other than `Int`/`Bool` is PUCK063. Reusing a topology name a `state.lattices` entry
already carries at this point in the document (an earlier `grid`, or an explicit array authored earlier in the
same `state { }` block) is PUCK066.

**Rates reduce exactly.** An integer `perSecond` rate is numerator `n`, denominator `1`. A directly authored decimal
rate reduces from the author's own digits, never from a `double`'s raw bits: the lexer keeps a fractional literal's
exact source text (sign, digits, exponent) alongside the `double` it also parses for ordinary arithmetic, and that
text is parsed straight into an unscaled `BigInteger` and a base-10 scale with no intermediate `double` rounding
step in between. That unscaled value and scale are reduced by their GCD, and the result kept only when both the
reduced numerator and denominator fit in 64 bits — otherwise PUCK058. Because a finite decimal's denominator is
always a power of 2 and 5, this succeeds for every rate an author would plausibly type as a literal, at whatever
precision they typed it; it can only fail for a magnitude whose scale pushes the reduced denominator past
`long.MaxValue` (roughly beyond 18 decimal digits of scale). A rate reached only as an already-folded `double` — an
identifier, or any other compile-time expression rather than a bare literal — reduces from that double's own
shortest round-trip text instead, since no more precise source survives once the value has actually been computed
in `double`.

**Refusals**, each a source-spanned diagnostic in `PuckDiagnosticCodes` (declared in `Puck.Transpiler`, since the
shape is core, though every one of these particular messages is raised by the world vocabulary):

| Code | Refuses |
|---|---|
| PUCK005 | An unrecognized `Kind` (`UnknownKindAnnotation`, shared with the rest of the language). |
| PUCK049 | `table`/`slot`/`pile`/`grid` outside `state.world`. |
| PUCK051 | A duplicate row name across the writings of one `state.world` (array form and declaration blocks alike), or a duplicate cell key in one table/grid. |
| PUCK052 | A row name or cell/token key carrying the reserved `$` prefix. |
| PUCK113 | A declared name carrying `$` past its first character or `~` anywhere — the [generated-name](../../docs/reference/dsl.md#generated-names) spellings — or a world or source file name carrying `~`. Raised once the document lowers, for every declaration the name registry lists, every row `id`, every declared cell key and every reference or destination `name` the compiler did not generate itself, and where a rule scope, `stabilize` group or `workflow` names what it holds. |
| PUCK115 | An `enum` member spelled like a `let` or a module parameter in the same scope, or a bare read of a member two enums declare (`Rook` in both `Piece` and `Tower`). A bare member reads as its ordinal, so it cannot keep a second meaning; rename one, or read the member qualified by its enum's name. A member of an enum the basis declares is refused at the `basis` line. |
| PUCK116 | A placement id carrying `:` (it separates a channel's arguments, `$region:<placementId>`) or spelled exactly `$each` (the token `placement:$each` binds to a rule's `forEach` key), on a `placements` row or an `upsertPlacement` effect. The loader and the live mutation door refuse the same ids by name (`WorldPlacement.TryValidateId`). |
| PUCK117 | A module alias spelled like a row, pool, `let` or module parameter of the scope that uses it (`slot a` beside `use room as a()`). The scope reads a name the instance declares as `a.name`, which would also spell a cell or member of `a`; rename one. |
| PUCK119 | A `table`/`slot`/`grid` written `: Enum`, a `row { enum: Enum }`, or a record field `field: Enum` naming an enum the composed world does not declare, at the line that names it. |
| PUCK120 | A graph instance's bound parameter not written `parameter pass.member = value` inside its `graph` block: the statement outside one, one member bound twice, or a raw `parameters { }` block. |
| PUCK053 | A default/bound literal that does not fit the row's kind. |
| PUCK054 | `capacity(n)` smaller than the table's/pile's own authored cell/token count. |
| PUCK055 | A modifier the declaration's shape or kind refuses — `bounds`/`advance` on `Bool`/`Text`, `capacity` on a `slot`. |
| PUCK056 | More than one behavior — a repeated `bounds`/`advance`/`capacity`, or a cell combining `advance` with `behavior(none)`. |
| PUCK057 | An unrecognized modifier name, or an argument shape the modifier itself refuses. |
| PUCK058 | An `advance(perSecond: ...)` rate that does not reduce to an exact 64-bit fraction. |
| PUCK059 | A `pile`'s `of`, or a `grid`'s `positions`/`inverse`, naming a row that does not exist. |
| PUCK060 | A `pile`'s `of`, or a `grid`'s `positions`/`inverse`, naming a row of the wrong shape. |
| PUCK061 | A repeated token in a `pile`'s body, or a repeated cell key in a `grid`'s body. |
| PUCK062 | A `pile`'s `capacity(n)` greater than its token domain's own token count. |
| PUCK063 | A `grid` declared with a `Kind` other than `Int`/`Bool`. |
| PUCK064 | A `grid` cell key that is not a whole-number topology cell ordinal inside `0..width*depth-1`. |
| PUCK065 | A `grid` combining `inverse(...)` with an authored cell body. |
| PUCK066 | A `grid` reusing a topology name `state.lattices` already carries at that point in the document. |

**Composition.** `let`, `template`, and compile-time `for` compose exactly as they do everywhere else in the
language, because a declaration's name, kind, and every modifier argument are ordinary expressions the core
evaluates before `WorldDocumentEmitter.State.cs` ever sees them: `let cap = 8` then `capacity(cap)`, a `template`
whose body is a `table`/`slot`/`row` statement expanded once per call, or `for (item, index) in rows { slot
$"meter-{index}" : Int = item }` to mint one slot per element — the emitted rows are indistinguishable from ones
written by hand. A `let` or `template` parameter referenced only inside a modifier argument or a cell's value is
recognized as used by the linter's reference scan, not reported as dead (`Validation/PuckLinter.cs`).

**`row { }`** is the escape hatch: an ordinary nested block, lowered exactly like any other (`LowerBlockToObject`),
so every explicit `StateRow` field — `dynamics`, `cycle`, `draw`, `visibility`, `knowledge`, `phase`, `phaseOf`,
`valuesFrom`, `inverse`, `evicts`, `gatesDrive`, `field`, or any combination `table`/`slot`/`pile`/`grid` do not
sugar (a second board over a topology a `grid` already declared, or a `pile`/board with a non-identifier name) — is
authored the same way it always has been, nested one level deeper inside `world { }` instead of as one element of
the `world [ ]` array.

## Vector embeddings and spaces

`state.world` supports vector state, semantic embedding spaces, and companion offline lock files (`.embeddings.json`).

- **Embedding spaces**: declared via `spaces { space <name> { model: "...", revision: "...", dimensions: <d> } }`. Dimensions must be in `[8, 1024]`.
- **Vector tables and slots**: `table <name> space(<name>) [capacity(<n>)] [evicts]` and `slot <name> space(<name>) = "literal text"` — the `space(...)` modifier is what infers the `Vector` kind (see [State declarations](#state-declarations) above).
- **`embeds(targetRow)`**: applied to Text tables (inferred from their own string cell values, e.g. `table lines embeds(lineVectors)`), automatically coupling text entries to companion vector rows sharing the same keys.
- **Vector literals & lock resolution**: authored string values in vector slots or `embed("...")` rule expressions are resolved into unit-normalized signed 8-bit vectors (`sbyte[]`, radius 127) using committed companion `.embeddings.json` lock files generated by `puck embed`.

### Embedding diagnostics

| Code | Severity | Refusal |
|---|---|---|
| PUCK077 | Error | Embedding space is malformed: unknown or missing property, dimensions outside `[8, 1024]`, duplicate space name, or more spaces than `StateCapacity.MaxVectorSpaces` (64). |
| PUCK078 | Error | Vector row names no space and document has no default, names an undeclared space, or a non-Vector row declares a space. |
| PUCK079 | Error | Authored text in a vector slot or `embed(...)` has no lock entry; run `puck embed lock`. |
| PUCK080 | Error | Lock file's model, revision, or dimensions differ from the declared space; run `puck embed lock`. |
| PUCK081 | Error | Vector literal is not valid base64url, has a component count other than its space's dimensions, contains prohibited -128, or fails unit sphere admission, wherever it is written. |
| PUCK082 | Error | Vector literal or `embed(...)` appears where no vector value is admitted. |
| PUCK083 | Error | Vector row capacity × dimensions exceeds per-row cell ceiling or section budget. |
| PUCK084 | Error | Vector operation names a non-vector operand, mixes spaces, or provides invalid arguments to `nearest` / `remember`. |
| PUCK085 | Error | An `embed(...)` expression cannot determine its embedding space because no operand, destination, or default space is available. |
| PUCK086 | Error | `embeds(...)` appears on something other than a Text table, or names a colliding row name. |
| PUCK087 | Error | `mix` term count or weight is out of range, or a term weight is zero. |
| PUCK088 | Error | Vector filter `where` is not a keyed Bool row, or `exclude` condition is malformed. |
| PUCK_LINT_010 | Warning | A literal `mix` term weight's share is below 1/64 (weight stall); consider `mean` over a history table instead. |

## Patterns

`pattern <name> : <Kind> { … }` declares one `patterns` row. Its body carries an optional `attribute:` or `value:`
(the word's source, the second as an infix expression evaluated once per token), an optional `maxStates:` budget, a
`symbols { }` block whose entries are `name = value` or `name = low..high`, and a `match:` language:

```puck
pattern solitaireKlondikeRun : Int {
  value: "solitaireKlondikeFace[$token] * (solitaireKlondikeRank[$token] == solitaireKlondikeRank[$previous] - 1)"
  symbols {
    face = 1..2
    next = 2
  }
  match: face next*
}
```

The match language is `Puck.State.PatternSpelling`, loosest operator first: `|` choice, `&` intersection,
juxtaposition sequence, `~` complement, and the postfix repetitions `*`, `+`, `?`, `{m}`, `{m, n}`. Its atoms are
`any` (one token of any value), `empty` (the empty word), `none` (no word at all), `except(sym)`, and a symbol
name — quoted (`"any"`) when it collides with one of those words.

The declaration is compiled while it lowers, so a refusal names the line that declared it.

Rules query one with `match(pattern, row, direction, facet[, occurrence])[origin]`
for a board ray, or `match(pattern, row, facet[, occurrence])` for an ordered or
keyed word. The `at` and `length` facets select a zero-based occurrence; `at`
returns its board cell (or word offset), while `length` returns its matched
length. Both scan by start and retain overlapping matches.

| Code | Severity | Refusal |
|---|---|---|
| PUCK097 | Error | A `match:` language, a symbol's value band, a pattern kind, or a name the pattern algebra refuses. |
| PUCK098 | Error | The derivative machine needs more states than the row budgets, or the budget is outside `1..256`. |

## Cell sets

The same operator vocabulary spells a set over the positions of a board, a zone, or a family through
`Puck.State.CellSetSpelling`. `set <name>: <expression>` declares one `sets` row:

```puck
set liberties: board(grid, 0..0) & ~zone(stones, 1..1)
```

Operators loosest first: `|` union, `&` intersection, `~` complement, with parentheses. The atoms are `all`,
`none`, and the three sources `board(row, low..high)`, `zone(row, low..high)` and `family(name, low..high)`, the
range being the inclusive band a position's value must fall in.

Every source in one expression must agree on a width, because complement is relative to it:

| Source | Positions | Width |
|---|---|---|
| `board(row, …)` | the lattice row's topology cells | the row's cell capacity |
| `zone(row, …)` | the ordered or keyed row's own positions | the row's cell capacity |
| `family(name, …)`, slot members | the family's member rows | the family's member count |
| `family(name, …)`, ordered or keyed members | the members' token domain's keys | the token domain's size |

A family whose members are ordered or keyed rows therefore stands over the tokens, not over the members: a token is
in the set when some member row holds it with a value inside the band, so such a set combines with any other source
over the same token domain and with none of a different width. A family that mixes slot members with ordered or
keyed ones, or whose members stand over different token domains, has no one carrier and is refused.

A transform that reads a set of positions names a declared set bare, the way it names a board row:
`transform boardCombine(row: marked, operation: Copy, left: liberties)` or
`transform writeSet(row: grid, set: liberties, value: 0)`. What the set reads as there is described in
[Read a declared set](../../docs/reference/state/topologies.md#read-a-declared-set).

| Code | Severity | Refusal |
|---|---|---|
| PUCK101 | Error | A `set` declaration the cell-set algebra refuses. |

## Rule groups

`stabilize` and `workflow` each lower to one `ruleGroups` row plus the rules it claims, named
`<group>$<rule>` — a [generated name](../../docs/reference/dsl.md#generated-names), which no author-written
rule can spell:

```puck
stabilize settleBoard maxPasses(32) until board.unstable == 0 {
    rule "collapse" {
        board.unstable = 0
    }
}

workflow turn {
    step beginTurn {
        board.unstable = 1
    }

    step endTurn skip {
        board.unstable = 0
    }
}
```

A `stabilize` body is a rule scope: its `when`, `local` and property statements apply to every member, and each
`rule` block is one member. `maxPasses(N)` is the pass ceiling whose breach is one counted refusal naming the
group; `until G` arms the group while `G` reads false, so it lowers as that gate's negation. A fixpoint group with
no `until` re-arms after a breach and starts a fresh set of passes on the next tick — nothing else could lift a
latched breach, and a cascade that did not settle inside one tick is what `stabilize` is for.

A `workflow` step's body IS one rule's body, so its `when` and effect statements are written directly and a `rule`
block inside a step is refused. `skip` after a step's name advances the cursor past that step's own refusal instead
of stalling on it. `repeatStep` and `forEachStep` still parse and are refused: a staged cursor advances one step per
committed firing and carries neither a repeat nor an iteration of its own.

| Code | Severity | Refusal |
|---|---|---|
| PUCK099 | Error | A malformed pass ceiling, a group with no member, or a step shape a staged cursor does not carry. |

## Families

`table`/`slot`/`pile`/`grid` take a bracketed family declaration after the row name. `[N]` is a count: N rows named
`<name>0`..`<name>N-1`, referenced as `<name>[i]` and lowered to a numbered row plus a per-rule `zones` list. A
bracketed member list instead declares the family in the document's own `state.families` member and keeps the
`<name>[i]` spelling for the rule compiler to resolve:

```puck
table Pile[0, 2..12]
```

A member list is either index ranges — where an index nothing names is a gap that selects no row — or member rows
named outright (`table Pile["stock", "waste"]`), never a mix of the two, because a named row carries no
family index to select it by.

`as` after the bracket binds a name to each member's family index, which the member's modifiers, cells and value read,
so members that differ by index are still one declaration and stay consecutive rows, as a family's members must:

```puck
table solitaireMarkerOf[count] as s capacity(2) {
  $"{stations[s].id}-cursor" = 0
  $"{stations[s].id}-held" = 1
}
```

A family's name may be computed like any declaration's (`pile $"klondikeDown{z}Of"[count] … capacity(z - 1)` inside a
`for`). A family written where its name is known before lowering (at a document's or a template body's top level, or
in a block) is indexed before anything lowers, so a reference above it resolves; one a loop or a branch declares
registers when its section expands it (`WorldDocumentEmitter.ExpandFamily`), before its members lower.

| Code | Severity | Refusal |
|---|---|---|
| PUCK102 | Error | A duplicate member index, a descending range, or a member list that mixes named rows with indices. |

## Decompiling

A name the compiler generated never prints as an authored name, which PUCK113 would refuse:
`Decompiler/WorldDecompiler.GeneratedNames.cs` prints a rule or group whose name joins scopes (`outer$inner`)
inside one `rules` scope per part, and any other generated-form name — a `ground`'s, a `test` world's, a
composition link's, an aliased module instance's, a pool's catalog row, an identity row, a hand-written document
spelling one — throws `WorldDecompileRefusedException` naming it. Those constructs are written in source alone: a
save edits the source around them and refuses an edit to a row they generate.

`WorldDecompiler.Decompile` opens every file with a one-time-import header comment (`let`/`template` cannot be
recovered on a re-run) and inverts `rules`/`shapes`/`placements`/`prototypes` into the sugar above, eliding a
`shape`'s `blend`/`smooth`/`rotation`/`scale`/`id` and a `placement`'s `yawDegrees`/`scale`/`solid` only on an exact
match to their emitter-side defaults. A shape's `name` elides onto the block's quoted-name syntax only when it is a
string; an authored JSON `null` (distinct from an absent key—a shape's own bounding box, say) has no such spelling
and prints as an ordinary `name: null` property instead, alongside the unnamed header form. Anywhere else in the
document, any object carrying a `$type` key—every
`ActionPredicate`/`ActionEffect`/`StateTransform` shape the dedicated sugar does not cover, and any
`Puck.World.Schema` extension arm—prints as `type(k: v, ...)` call-form rather than a brace object with a literal
`$type` key.

`state.world` always decompiles as the declaration block, printing each row as `table`/`slot` sugar when the WHOLE
row is representable without loss (`Decompiler/WorldDecompiler.State.cs`'s `CanSugarStateRow`: only the members
`table`/`slot` can spell, an `advance` rate that reduces to one literal, and — for a table's cells — only `key`,
`value`, `advance`, `behavior`) and falling back to `row { }` (the explicit form, printed through the same
`DecompileNamedBlock` any other nested block uses) otherwise — a partial sugar is never printed, matching the
"whole row or the escape hatch" rule every other sugar in this file follows.
An empty non-`Int` row also stays explicit because omitted-kind sugar has no authored value from which to recover
`Fixed`, `Bool`, `Text`, or `Vector`; an explicitly empty `cells` array follows the same rule.

`CanSugarPileRow` sugars an ordered `keysOf` row of boolean-`true` cells as `pile`, printing each cell's key as a
bare `token`. A pile's body always lowers to a `cells` array (`{ }` to `"cells": []`), so a row with no `cells`
member falls back to `row { }`. `CanSugarGridRow` sugars a `cellsOf` board as `grid` only when it is the SOLE `state.world` row lying
over its topology (a topology two board rows share, such as the debug world's chess `board`/`lastLegal`/`plan` over
`chessBoard`, falls every one of those rows back to `row { }` — one `grid` statement mints one topology and one
occupancy row) and that topology carries nothing outside `name`/`origin`/`cellSize`/`width`/`depth`/`wrap`/`band`
(a topology authoring `directions`/`elementAliases` never sugars). `positions(...)` reprints the first OTHER row
whose `valuesFrom` names this topology, in document order; a topology more than one row's `valuesFrom` reaches
prints only that first one this way, and every other such row keeps its own `valuesFrom` and decompiles
independently (never lost, never duplicated). `lattices` itself prints only the topologies no `grid` sugar
consumed, omitted entirely when every entry was consumed.

The conditional effect (`"$type": "if"`) decompiles as `if Gate { }`, `then`/`else` printed through the same
per-effect dispatch as a rule's own body. `if`'s condition position is mandatory Gate grammar with no property-style
fallback the way a rule's own `gate` has (below): the core parser reads `if(...)` at statement position as this same
if-statement grammar, never as a generic call the way every other effect verb is, so there is no text a condition the
sugar cannot safely reproduce could be printed as that would both preserve its shape and reparse at all. Decompiling
such a document fails outright rather than emitting a `.puck` source that recompiles to a different predicate or does
not reparse. An `else` holding exactly one nested `if` prints as `else if Gate { }` rather than opening a fresh
`else { }` around it; either spelling recompiles to the identical JSON, so this is a readability choice, not a
correctness one.

A `when`/`gate:` predicate or a `row[key]`-shaped effect target that would not parse back to the same tree falls
back to the safer spelling instead of guessing: a rule's `gate` (an ordinary rule-body property) prints as
`gate: <call-form>` whenever any `compareValue` in it has a `left` starting with `(` (`ParseAtom` would otherwise
read that opening paren as a parenthesized sub-gate, not the start of the predicate's own operand—a real shape in
this corpus's own board-legality binds) or any `all`/`any` in it has fewer than two children (the parser's own
`and`/`or` accumulation never produces that wrapper from source text, so it has no bare-sugar spelling at all); a
`setState`/`addState`/`push`/`remove`/`schedule` effect prints as call-form whenever its `state`/`key`
target does not round-trip through `ExpressionSpelling.Print`/`TryParse` unchanged (a `key` shaped like `$expr:X[Y]`
is the confirmed case—printing strips the `$expr:` prefix, but reparsing then reads `X[Y]` as a `$cell:`
indirection instead), or whenever its `expression` field is a single token `ExpressionSpelling` would classify as a
bare `value`/`fromState` and the compiler's own RHS classifier would therefore never leave under `expression`.
An option's gate and a decision's `interrupt` take the same test and the same way out, spelled `gate: <call-form>`
and `interrupt: <call-form>`, both of which the option and decision bodies accept as ordinary properties.

A `compareState` carrying both `value` and `comparandState` (`ActionPredicate.CompareState` admits exactly one)
also stays call-form rather than having one of the two silently dropped, and so does a `comparison` or `kind`
spelled in any casing but its own enum member name—the engine's converter accepts those, but the sugar can only
reprint the canonical spelling, which would change the document.

Every sugar spelling reprints the WHOLE node or does not apply: any key it has no slot for—an effect's `target`,
a second right-hand-side key, a prototype row's non-object `document`—sends the node to call-form. A key present
with an explicit JSON null counts (`SetState.Value` and `CompareState.Value` carry no
`JsonIgnore(WhenWritingNull)`, so an engine-serialized document does carry `"value": null` beside a `fromState` or
an `expression`), and a `compareState` whose only comparand key is an explicit null likewise, since the sugar has
no text that recompiles to a null comparand.

## Diagnostics

New codes: PUCK002 (operand failed `ExpressionSpelling.TryParse`), PUCK003 (a row reference wasn't exactly one
state read), PUCK005 (an unknown declared kind), PUCK006 (never
emitted: a `local`'s kind is inferred, never required), PUCK007 (`local` missing its initializer), PUCK009 (an `rhs` shape the target effect's fields can't carry—a string
on `addState`/`push`, seconds on `push`), PUCK011 (`rule`
missing its name), PUCK012 (a second `when` in one rule/option), PUCK013 (`option`/`decision` structure: a missing
name or a missing `score`), PUCK014 (`onFailure` used more than once on one `transaction`), PUCK019 (nested
`transaction`), PUCK026 (a rule with no effect statements), PUCK028 (a placement authoring both the bare `solid`
flag and an explicit `solid { }`), PUCK029 (`decision` missing `periodSeconds`), PUCK035 (import composition
refused), PUCK036 (a statement inside `prototypes`/`placements` that the section's grammar cannot carry), PUCK037
(`repeat`/`break`—not `if`, which lowers to the conditional effect above—has nothing to lower onto in this
vocabulary's straight-line rule body), PUCK100 (a rule whose name position is a bound template parameter's own identifier, so
every instantiation would mint the same name — write `rule $"…{param}"` instead), PUCK103 (a `transform` written
with a result label; the destination is the call's own argument, so write `transform call(...)`), PUCK104 (a
`test` declaration's own shape — a body member that is not `given`/`when`/`expect`, one of those twice or out of
order, no expectation, a `with` subject naming a template rather than a module, a test outside the root of the
document or module body it is about, or two tests generating one world), PUCK105 (a line inside a `test` block a generated test world cannot carry — a `given` line that is not a
cell assignment to a literal, a `when` step that is neither `ticks <n>` nor `seat<n> [refused ["text"]]: <command line>`, a step
acting as something other than a seat, a command outside the scheduled step vocabulary, or a world-addressing
fault: a line naming no world at a composition root, a world the source does not declare, a world block written
inside another or in a test about one world, a `ticks` step inside a world block, or a step addressing another
world with a verb whose grammar carries no world token), PUCK107 (a
`table`/`slot`/`grid` declaration still spells its kind explicitly — the kind is inferred, see
[State declarations](#state-declarations) above), PUCK108 (a `local` still spells its kind explicitly — the kind is
inferred from its expression). The `table`/`slot`/`pile`/`grid` declaration refusals (PUCK049–PUCK066) are listed in
[State declarations](#state-declarations) above.

Compilation refuses unknown document members as PUCK030, including members supplied by templates and bound
objects, whether or not semantic validation is requested. Reserved document extension keys remain data, and
converter-owned values follow their converter's shape. Authored hashes are `hash: auto` or
`hash: "sha256/<64 lowercase hex>"`; quoted `"auto"`, bare digests and `sha256-64/` pins are refused by name.
Font pins cover font bytes. Canonical asset rows (creations, patches, tunes, music and tables) carry their canonicalizer's
digest in the compiled document; the decompiler restores its authored prefix.
A null document hash carries no pin, so decompilation omits the member.

The engine's validation of a composed world reports each semantic refusal as PUCK030 (an error), a row or record field
naming an undeclared enum as PUCK119, and each check it deferred to
the host that runs the world — a machine engine, post-process package or probe kind the diagnosing host carries no
catalog for — as PUCK118, an information notice that never fails a compile or a composition.

`PUCK008`/`PUCK013`/`PUCK014` also cover a rule-body-only keyword found where an ordinary statement belongs
(`option "x" { }` outside a `decision`, `push x = 1` outside a rule), named at the keyword's own span.

Every code is declared once in `Puck.Transpiler`'s `Diagnostics/PuckDiagnosticCodes`; report sites name a constant, never a literal.

Unit-dimension validation (PUCK024/PUCK025), the shape-type check (PUCK027), and the reference-resolution lint
family (PUCK_LINT_005 onward) live in the lowering/lint stages, not the parser.

## Reference-resolution lint

`Validation/PuckLinter.LintReferences` walks the LOWERED JSON (not the AST) for candidate reference sites, but a
document naming `imports` builds its name catalog from the WHOLE composed import graph
(the session's composition, rooted beside the `sourcePath` argument—the same composition
`WorldSemanticValidator.ValidateComposedWorld` and the game boot path run) rather than from the document alone, so a
name only an import supplies resolves correctly. It still only ever WALKS the document's own tree, never
the composed one (whose merged array order no longer lines up with the caller's `SourceMap`), so a reported
finding's JSON pointer always belongs to the document's own source. Whether an unresolvable name is REPORTED turns
on `WorldSemanticValidator.IsRootDocument` instead: a ROOT declares `schema: "puck.world.definition.v1"`, and every other
document is a MODULE—a fragment some other, unknown root may import—so a name a module
cannot resolve standalone is never a finding; it may be a name that root supplies. (`imports` alone does not make a
root: a module may import sibling modules.) `puck lint` and `puck compile` apply the same test before
composing and validating a document as a world. The one check that ignores this distinction entirely is shape-parent resolution: it is
scoped to sibling shapes in the same `shapes` array, a purely local scope no import or importer could change, so it
always runs and always reports. Every other check is Information severity; the shape-parent check is Warning:

- `PUCK_LINT_005`—a state row's name that resolves to no declared `state.*[].name` row, wherever the document
  holds one. The sites are not listed here: `WorldNameRegistry` registers every member that carries a state or zone
  name, `WorldModuleNamespace.Visit` walks the lowered tree by the document model's own types and hands each one
  back, and the lint reads it by its registered role—a name or a list of names, an expression (its IR's state
  reads, folds and vector cells, or infix text parsed by `ExpressionSpelling`), a `$expr:` cell key, a
  `state.<row>` binding, or a template's `{state.<row>}` placeholders. [The registry's
  rendering](../../docs/world-name-registry.md) is the list. A `state`/`comparandState`/`fromState` field the
  registry excludes sits at body scope and names a per-body slot; it resolves against the same catalog, which
  holds every lane's names.
- `PUCK_LINT_006`—a `prototypeId` that resolves to no `prototypes[].id`.
- `PUCK_LINT_007`—a placement row's `parent`, or a `Region` interaction's `right`, that resolves to no
  `placements.rows[].id`.
- `PUCK_LINT_008`—a `camera`/`spawnPoint` reference that resolves to no `cameras[].name`/`spawnPoints[].id`.
- `PUCK_LINT_009`—a `$`-prefixed operand name one edit apart from a `RuleFacts` channel prefix (`$tabl:` for
  `$table:`)—deliberately narrow: a real extension prefix (`$board`, `$physics`, ...) sits far from every
  `RuleFacts` name and is never flagged. Purely local (a fixed known-prefix list, never the document's own
  catalog), so it runs for a module exactly as it does for a root.
- `PUCK034` (Warning)—a `shape`'s `parent` that resolves to no sibling `name` in the SAME `shapes` array.

`$`-prefixed and dotted (import-alias) names are never checked against a declared-row set.

## Editor tooling

The [VS Code extension](../../editors/vscode/README.md) starts this server through `puck lsp` when a Puck document opens. Its setup guide covers CLI paths, packaging, and restarting the server. World Studio runs the same server inside the browser engine ([Puck.World.Browser](../Puck.World.Browser/README.md)).

`Lsp/PuckLanguageServer.cs` separates the protocol from its transport. `Handle(message, send)` takes one JSON-RPC
message and hands every message it writes in reply to `send`, in order; a message that is not JSON, or whose
handling throws, is answered with a `window/logMessage` and the session stays open. `RunAsync(input, output)` is the
stdio host `puck lsp` runs. `Lsp/LspFraming.cs` is the protocol's base framing — a `Content-Length` header block,
then exactly that many UTF-8 body bytes — and the one implementation of it: the stdio host reads and writes through
it, and so does any client that drives the server over its streams. A stream that ends inside a message, or a header
with no positive length, is refused with `InvalidDataException`; the host treats that as the end of the session.

### When diagnostics run

A diagnosis runs in two tiers (`Validation/WorldSourceDiagnostics.cs`). The source tier (`DiagnoseSource`) is the
compile: parse, import walk, lowering and lint, reading the source and the modules it imports. The semantic tier
(`DiagnoseSemantic`) composes the world through its runtime imports and runs the engine's validation and
the reference lint over the source tier's own compilation; it runs only when the source tier reported no error, and
costs as much as the composed world is large. How deep a session goes is the client's choice, read from
`initialize`'s `initializationOptions.diagnostics`: `"source"` runs the source tier alone, and anything else, or
nothing, runs both (`PuckDiagnosticDepth.Full`), which is what VS Code and `puck lsp` get. World Studio runs its
language worker at `"source"` and takes the semantic tier from its world worker.

An edit (`didOpen`, `didChange`) records the text and its version and marks the document pending; it never
diagnoses, so a request that arrives right behind the edit that flushed it (completion, hover, semantic tokens,
formatting, document symbols) answers at once from the latest text and never waits on a diagnosis. Pending work runs
while the input is quiet, one unit at a time, most recently marked first (`Lsp/PuckLanguageServer.Diagnostics.cs`):
`TakePendingDiagnosis` takes the next unit — a document's source tier at its latest text, or the semantic tier its
current source tier left pending — `Diagnose` runs it without touching server state, and `CompleteDiagnosis`
publishes it only when the document has not been marked again since the snapshot, so a superseded version is never
diagnosed to publication and a stale result is never published. At full depth a clean source tier publishes and
leaves its semantic tier pending as a unit of its own, so requests interleave between the two; that unit's publish
carries both tiers' diagnostics, and an edit before it runs forgets it. `RunPendingDiagnosis` takes, runs and
completes one unit. A `publishDiagnostics` carries the version it diagnosed, which a client that drops a mismatched
version (CodeMirror's) relies on.

The stdio host reads ahead of handling and handles each message as soon as it is read. It runs a unit only while no
read message waits, off its read loop, and cancels it through its `CancellationToken` the moment a message marks that
document again; when the input ends, the pending work runs before the loop ends. The browser engine's worker cannot
interrupt a running call, so it runs one unit per quiet turn (`LspIdle`) instead. Marking a document also marks
every open document that read it through an import at its last diagnosis that parsed, directly or
through another open document, behind the edited one, so the edited document is diagnosed first.
`SourceDiagnoses` and `SemanticDiagnoses` count the units run; `LspDiagnosticSchedulingTests` holds the policy to
counts: a burst of edits then quiet is one source-tier unit (and one semantic-tier unit at full depth) at the last
version, requests during pending work run none, an edit between the tiers forgets the superseded semantic tier, and a
superseded result is never published.

The stdio host's diagnosis on the thread pool and its read loop's own compiles (hover and completion lower the open
document) run side by side without serializing, because everything both reach is safe to share: the composed-image
cache is a concurrent dictionary of immutable entries, the compile cache re-checks every file fact before it serves a
held compile and compiles one source once however many callers miss on it, every process counter is
`Interlocked`, per-document caches are `ConditionalWeakTable`s, the schema, vocabulary and
construct tables are `Lazy` or built once and only read, evaluation scratch and the printer's and lowering's ambient
state are `[ThreadStatic]`, and the local document source is installed once under a lock. The server's own document
state is touched only on the loop; a unit reads its snapshot alone. `ConcurrentDiagnosisLawTests` runs diagnoses and
loop-style compiles side by side and holds every result to the same work run alone, and holds the stdio host to
returning only after the diagnosis it started has; `WorldCompileSessionConcurrencyLawTests` races misses, edits,
persisted reads and writes against one directory-backed cache.

### Semantic tokens

`textDocument/semanticTokens/full` (`Lsp/PuckSemanticTokens.cs`) colours a source by role — property, variable,
keyword, function, type, string, number, enum member, operator, comment, with a `declaration` modifier on the name a
`let`, `for`, `template`, `module` or composition `world` declares — the roles the extension's TextMate grammar
distinguishes. Lexical boundaries are the parser's own: strings, raw strings, backquoted names and comments end where
`SourceLexemes.End` says, identifiers are `IdentifierSpelling`'s, an interpolation's literal runs are strings while
its hole braces are keywords and its expression is classified as code, and a unit suffix is one `UnitConversion`
accepts, and an operator is one token however many characters spell it, the infix ones read from the operator table
(`Puck.State.ExpressionOperators`), so `>>>` is never three `>`. A statement's first word is a construct keyword when
a name or string follows it and a member when `{` or `[` follows after a space; a word followed by `:` is a member
anywhere except the row a `slot`, `table` or `grid` declares, whose `: Enum` leaves it the name it is without one.
Brackets, braces and separators carry no
token, so an editor's bracket colouring keeps them. Classification is lexical and never fails on a source mid-edit; it
does not resolve what a name refers to. Tokens are encoded one line per piece, so a multi-line string or comment
needs no client support for multi-line tokens. `SemanticTokenTests` holds every token of every sample inside its text
and free of overlap, and pins the roles case by case.

The diagnostics the server publishes and the ones `puck lint` prints are both
`Validation/WorldSourceDiagnostics`: a compile through `WorldCompiler.Compile` and the lint (the source tier), then
the engine's validation of the composed world when the document is a root and the reference lint (the semantic
tier). `puck lint` always runs both, and adds for a root the checks `puck compile` makes of what a running
World would refuse once it starts (`WorldReachChecks`: its tests' expectations and every document its references
reach, `WorldSemanticValidator.ValidateRuntimeReach`), which an editor's diagnosis leaves out for their cost. A buffer
with no file path
cannot compose an import, so a document naming one is diagnosed no further than its lowering; a
document naming none is validated as it stands. A source in another vocabulary is parsed with that vocabulary and
handed to the dispatcher the host supplied, which is how a cartridge is diagnosed.

A finding raised after lowering carries a JSON pointer, which the source map turns into a line. The lowering
registers every element an author writes at its own pointer — a `rule`, each object in an array written element by
element (`rules [ { … } ]`, `patterns [ … ]`, `state { world [ … ] }`), the lattice a `grid` declares — so a finding about one element lands on the construct that wrote it. The validation of a composed world names paths into the composed document, where a
import's rows come ahead of the root's own, so `WorldSemanticValidator` traces each path back into
the root's own lowered document before reading the map (`WorldDocumentBasis.TraceToLayer`, following each list row
by the key its merge used): a finding about the root's k-th row lands on that row whatever its imports contribute
(`BasisCompositionLawTests`). A finding about a row only a runtime import supplied traces to no node of
the root and reports without a span.

`WorldSourceEdits` also uses these spans when a live edit is saved. It prints
only changed authored values through `WorldDecompiler`, retains neighboring
expressions and comments, and recompiles the result. A value read bare from a
top-level `let` is written in the `let` when nothing else reads it, and at its
own node otherwise; a changed row is edited inside, a removed one leaves with
its lines, and a new one is printed in the source's layout at the list's end.
Nested values keep their final array positions when repeated properties append
rows. Structural edits fall back to the enclosing authored node, retaining text
outside its span. `WorldSourceSave` composes the source tree with scalar origins
(`WorldDocumentOrigins`), so each change is made in the document that authors
it, an import as readily as the saved root, and a new row joins the
document that authors the rest of its list, or the root. The simulation's
`state` and a placement's response mask keep their authored values. The edited
documents are composed in memory and proved against the snapshot before the
atomic writes. Generated rows refuse at their owning construct. The [World guide](../Puck.World/README.md#the-world-as-data) describes
the save workflow.

`Lsp/PuckLanguageServer.cs` offers completion for the gate/effect/rule keywords (`if`/`else` included), `table`/
`slot`/`pile`/`grid`/`row` and their `bounds`/`advance`/`capacity`/`behavior`/`dimensions`/`wrap`/`cellSize`/
`origin`/`band`/`empty`/`positions`/`inverse` modifiers, and the `Puck.State` predicate/effect/`CellKind`
discriminators; hover on a declared `state` row name (its `kind`, and `capacity`/`domain` when present) and on a
declared enum's name, wherever it is written, including a row's `: Enum` (its members), both via a best-effort lower
of the open document, and on each declaration keyword and modifier itself; and `documentSymbol`
entries for `rule` blocks (with `when`/`local`/`decision` children) and for a `state.world` declaration block (with
`table`/`slot`/`pile`/`grid`/`row` children — a table's own cell keys and a pile's own tokens as their children in
turn).

A completion request positioned right after a dot-access read (`vitals.`, or a partly-typed `vitals.he`) completes
the named table's own cell keys instead of the generic keyword list. The row name comes from the raw line text, not
a clean parse—the surrounding statement is very often still incomplete while this fires—and the lookup itself first
tries an ordinary parse and falls back to truncating the buffer at the cursor and synthesizing the closing
braces/brackets/parens it is still owed, so an unclosed rule or block being typed for the first time still resolves
far enough to see its declared rows.

Hover also shows declarations for document-level `let` constants, templates (including parameter defaults),
import aliases, template and lambda parameters, loop variables, and rule locals. Loop parameters and rule locals
are resolved within their enclosing scope, which hover finds through `SyntaxWalk.PathAt`, so a name inside a `when`
gate or an effect resolves as one written anywhere else does. Contiguous `//` comments immediately above a declaration accompany
its popup. Collection functions show their signatures and behavior; scalar function arity, domain, and operation
come from `Puck.State.ExpressionVocabulary`. Declaration cards quote source rather than evaluating it, so units
and expressions remain as authored and recoverable declarations still work while the document has syntax errors.
Operation names (including `worldPoint`, `anchor`, and `lookAt`), fields, and named-operation-argument hover follow the generated World schema, including embedded creation documents,
palette arrays, noise blocks, and shape rows. Popups carry the owning field description, type, declared default,
enum choices, and accepted DSL units when applicable. Shape primitive and blend names show their enum documentation.
Creation descriptions come from the authoring model XML comments; no editor-specific copy of the field list is maintained.
Comments, string contents, and whitespace do not trigger symbol hover. Imported member definitions and inferred
expression result types are not resolved by these cards.

Formatting is printing: `Puck.Transpiler`'s `PuckPrinter` parses a source and prints its tree, and the language
server's formatting request and `puck format` are the same pass and write the same text; the editor's `tabSize` and
`insertSpaces` are ignored. Reader and printer share one escape grammar
(`Parsing/PuckStrings.cs`) - a backslash, a quote, `n`, `r`, `t`, `0`, a `uXXXX` code unit, and a backslash in
front of anything else refused - so the printer writes only what the reader reads back and a formatted source
cannot mean something else. A raw fence carries no escapes and is printed back as a fence whenever it reads
back exactly. Layout is the printer's own — `PuckPrinter.IndentWidth` (two) spaces, Egyptian braces, one statement per line, and a
line that would pass `PuckPrinter.LineWidth` (120) broken after its operators or inside its brackets — except for what the parse
carries in as trivia: every comment keeps its line, a run of blank lines keeps its length, an array, object or
argument list keeps the line breaks and the line-end commas its author wrote, a numeric literal keeps its base, and
a name keeps its bare-or-quoted spelling. Indexed targets retain their parsed operands, so printing never
reinterprets a bracket expression as a literal key. One comment moves: one written inside a construct's header, between its
first word and its `{`, since a `//` left in place would swallow the brace — it prints above the statement, and a
`/* */` written after the header's name prints right after the first word. A document that does not parse has no tree to
print, so the editor keeps what is being typed and `puck format` reports the failure rather than writing a file.

Unused-binding analysis follows references in loops, array indexing, lambda bodies, interpolated strings, and exports.

## Documentation

`WorldCostAnalysis.Generate` analyzes a standalone successful source compilation
without installing an arena. Contributor locations retain the defining file,
line, and module instance from the compiler's source map. `Attach` applies that
map to an existing report over the exact same expanded document without
recompiling or changing its costs. Sources still naming a runtime import
need document composition before cost analysis; their partial contents cannot
stand in for the composed world's budget.

📚 [Worlds and federation](../../docs/overview.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
