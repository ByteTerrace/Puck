# Language research: types, incremental tooling, modules (Claude)

Brief `lang-research-claude`, one of the research round's family reports. It
compares answers from other languages with what Puck's compiler does today,
read from the source as it stands on the integration branch. Each finding gives what the technique is,
the evidence, what it would mean for Puck and what it costs. A claim marked
*unverified* could not be checked against a primary source or the code.

The `puck eval` and definition/usage queries are another lane's work, and this
report does not redesign them.

## What Puck has today

Several pieces the brief asks about already exist in part. A proposal that
ignores them would build a second implementation (rule 7).

- **Units are checked dimensions already.** `DocumentDimensions`
  (`src/Puck.Transpiler/Lowering/DocumentDimensions.cs`) infers a dimension
  for each expression a field receives. A value has one of three states:
  `Unknown`, `Free` (a bare number) or `Known`. The check refuses only what it
  has proven wrong. `let reach: m = 3` annotates a binding. Two gaps are open
  ([open items, authoring units](../open-items.md#authoring-units)): template
  and function parameters take no unit annotation, and the field table
  classifies fields by name (`WorldDocumentEmitterUnits.Classify`), not from
  the model.
- **Module parameters have a small closed set of kinds.**
  `PuckParser.cs:713-716` reads `p: Kind` only when the declaration is a
  `module` (`isModule`). `DocumentLowering.ValidateModuleArgument`
  (`DocumentLowering.cs:2232-2245`) admits `Point`, `Angle`, `Asset`, `Pool`,
  `Row`, `Gate` and `Module exporting a, b`. A `template` or `function`
  parameter is a name and a default and nothing else (`TemplateParameterNode`,
  `Ast/SyntaxNodes.cs:253`). That makes two annotation grammars: `let x: m`
  for units and `p: Point` for kinds.
- **`record` is a state layout, not a compile-time type.**
  `RecordDeclarationNode` (`Ast/StateDeclarationNodes.cs:378`) declares
  simulation state rows. A compile-time object (`let lookStation = { aim […],
  halfHeight: 0.8653, … }`) has no declared shape.
- **A misspelled member reads as nothing, silently.** Reading a member of an
  object binding returns `null` when the member is absent
  (`DocumentLowering.cs:244-247`, and `:261-264` for any computed object). An
  optional parameter's absence is also `null` (`template pier(foot = null)`,
  puck-dsl skill), so `look.halfHeigth` and an intentionally absent member
  cannot be told apart. A dotted name whose head is not a binding or module
  instance lowers to its own text (`DocumentLowering.cs:253`). The document
  walk does refuse unknown *document* members late, with nearest names
  (`WorldDocumentMembers.cs:226`, PUCK136), but that is the emitted JSON, not
  the compile-time value an author mistyped. *Unverified:* how often a
  misspelled read today ends as a silent default rather than a later refusal;
  that depends on the field it reaches.
- **Library imports are wholesale and transitive.** `ModuleResolver.CollectModules`
  (`Modules/ModuleResolver.cs:462-490`) copies every `let` and `template` of an
  imported library into the importer, with the library's own imports'
  declarations spliced in first (`:481-489`). A document's `exports` are
  explicitly *not* transitive ([decision](../../decisions/state-and-language.md#the-language),
  "An import's export surface is its own"), but a library's declarations are.
  The import walk charges each library its whole source length
  (`:396-399`), whatever the importer reads. `worlds/gallery/building/lifts.puck`
  imports `shell` (1,947 lines, 140 top-level `let`/`template`/`function`
  lines) and receives those plus `shell`'s six imports.
- **Parses are content-addressed; expansions are not.** `PuckSourceTable` holds
  a parse by the digest of the file's bytes. `WorldCompileSession` holds a
  compile by the code it reaches (`CompilerIdentity`). Within one compile,
  `WorldShadeLowering` keys a shade program by its template and evaluated
  arguments (`CacheKeyOf`). Across compiles, no `let` or template expansion is
  kept. The [authoring loop plan](../iteration/authoring-loop.md#compiling-in-proportion-to-the-edit)
  measured 96% of a warm compile after lowering and chose per-row deltas and
  partitioned validation (layers 1 and 2) before per-declaration expansions
  (layer 3, build step 10).
- **Limits are checked where they are hit, not where they are caused.**
  `DocumentEvaluationBudget.Expand` refuses past depth 64 at the span of the
  65th nested template expansion (an inlined function spends none), with the
  use site as related information when a library's template threw. It keeps
  no chain of the frames that led there. The shade cap (PUCK129) is checked in
  `SdfShadeProgram.Compiler` after the whole program is assembled
  (`Puck.SignedDistance/Shading/SdfShadeProgram.Compiler.cs:84`, `:120`,
  `:147`), and `WorldShadeLowering.Lower` reports it at the `shade`
  expression's span (`WorldShadeLowering.cs:100-105`). Neither names which
  template, loop or list element grew the program.
- **The formatter reads the author's layout.** `PuckPrinter.Expressions.cs`
  decides breaks from parsed trivia (`Trivia.MultiLine`, `Trivia.OnNewLine`,
  lines 12-20, 122-127, 154, 234) as well as from width (`FitsOnOneLine`). A
  break the printer adds for width is parsed on the next run as an authored
  line break and can take the other branch. That is the likely cause of the
  open defect "`puck format` is not idempotent" ([open items](../open-items.md),
  the `shell.puck` second run). *Unverified* as the specific cause of that
  case; it is the mechanism the code shows.
- **The language server syncs whole buffers.** `PuckLanguageServer.cs:1630`
  advertises `textDocumentSync = 1` (full). No measurement says parsing is the
  editor's bottleneck.

## 1. Types for a configuration and scene language

### 1.1 Closed record shapes by default (CUE, Nickel, Pkl, KCL)

**What it is.** Four configuration languages that fill the niche `.puck`
fills agree: a record checked against a schema refuses a field the schema does
not declare.

- CUE: "Closed structs can only be unified with structs that have fields
  permitted by the closed struct"; a definition is closed, and an extra field
  is "field not allowed" ([CUE tour, closed structs](https://cuelang.org/docs/tour/types/closed/)).
- Nickel: record contracts are closed by default, an extra or misspelled field
  is an "extra field" error, and `, ..` opens one
  ([Nickel manual, contracts](https://nickel-lang.org/user-manual/contracts)).
- Pkl: "When a typed object is amended, its properties can be overridden or
  amended, but new properties cannot be added"
  ([Pkl language reference](https://pkl-lang.org/main/current/language-reference/index.html)).
- KCL: "configuring undefined attributes will trigger a compilation error"
  ([KCL tour](https://www.kcl-lang.io/docs/reference/lang/tour)).

Jsonnet is the counter-example: dynamically typed, with object `assert`s that
"are only checked if one or more of an object's fields are evaluated"
([Jsonnet reference](https://jsonnet.org/ref/language.html)). Its users meet
exactly the late, silent failures the brief lists.

**For Puck.** Two steps, the first needing no new syntax.

1. *Inferred shapes.* An object literal bound by `let`, a template default, or
   a `with` derivation has a shape the compiler already holds: its member
   names. Reading a member a known shape lacks becomes an error at the read,
   with the nearest names (`DocumentNearestNames` already ranks them for
   PUCK136). The two `null` returns at `DocumentLowering.cs:247` and `:264`
   become refusals, and the bare-text fallback at `:253` becomes "no binding
   named `lookStaton`" when its head resolves to nothing. An intended optional
   read needs a spelling that says so. `??` already exists ([expression
   semantics](../../decisions/state-and-language.md#expression-semantics)), so
   `look.fill ?? 1` reads a member that may be absent and plain `look.fill`
   claims it is present. This is the Nickel open/closed split put in the
   reader's hands rather than the type's.
2. *Declared shapes.* A `type` declaration (`type Look = { aim: Point,
   halfHeight: m, fill: number = 1 }`) reuses the existing kinds (`Point`,
   `Angle`, `Asset`, `Row`, `Gate`, `Pool`, `Module`) and the unit names as
   member types. It checks where a value is bound (a `let`, a parameter) and
   supplies defaults, as Pkl's typed objects and KCL's schemas do. It lowers to
   nothing: it is compile-time layer only (P2), so the document, its cost and
   its identities are unchanged ([ergonomic is optimal](../../decisions/state-and-language.md#ergonomic-is-optimal)).

The name `record` is taken by state layouts. Either the compile-time
declaration takes another keyword (`type`, `shape`), or `record` becomes one
concept with two uses. The second is attractive, since a state record's fields
are a shape too, but it is a decision for the language lane, not this report.

**Cost.** Step 1 is a change to two `case` arms plus a sweep of `worlds/` for
reads that rely on absence. That sweep is the real cost and its size is
*unverified*; `puck migrate` already proves a rewrite compiles to the same
document, so the sweep can rewrite `x.m` to `x.m ?? null` where a corpus
compile shows the read was absent. Step 2 is a parser arm, a checker over
evaluated JSON values (shapes are checked on values, since every compile-time
value is evaluated anyway), and printer support (P1, P3).

### 1.2 One annotation grammar, gradual by default (Luau)

**What it is.** Luau's checker is gradual and per file: `--!nocheck`,
`--!nonstrict` (the default) and `--!strict`, and it is "structural by default"
([Luau types](https://luau.org/types)). Unannotated code still runs; an
annotation buys checking where it is written.

**For Puck.** `DocumentDimensions` already has the right philosophy (Unknown is
never refused). What Puck lacks is one place to write a type. Make `name:
Type` legal on every binder (`let`, `template` and `function` parameters,
`function` results, `for` variables) with one grammar, where `Type` is a unit
(`m`, `m/s`), a kind (`Point`), a declared shape, or a list of one
(`[Point]`). The module-only parse at `PuckParser.cs:713` and the `let`-only
unit annotation fold into it. This closes the open item that template and
function parameters take no unit, and lets a `function`'s result carry a
dimension, which `DocumentDimensions` today infers as Unknown.

No strict mode is needed at first. Checking happens where an annotation or an
inferred shape exists; Puck's per-file pragma would be `allow`, which already
acknowledges deliberate warnings.

**Cost.** A parser change in the binder paths, `TemplateParameterNode` gaining
a `Type`, one checker that dispatches on the type's form to the existing
judges (`DocumentDimensions.ReadsInUnit`, `ValidateModuleArgument`, the shape
checker). Medium. It removes code: two annotation parsers become one.

### 1.3 Coordinate frames as types (euclid, F# units)

**What it is.** Rust's `euclid` tags each point and vector with a phantom unit
"useful to prevent mixing values from different spaces", and a transform
carries both ends, `Transform3D<f32, WorldSpace, ScreenSpace>`
([euclid docs](https://docs.rs/euclid/latest/euclid/)). F# units of measure
are checked at compile time and "eliminated, so the units are lost at run
time", generic over a unit parameter (`float<'u>`), and conversions are
constants with units (`cmPerMeter : float<cm/m>`)
([F# units of measure](https://learn.microsoft.com/en-us/dotnet/fsharp/language-reference/units-of-measure)).

**The Puck failure it would have caught.** The commit that made station views
scale once says: "A station terminal's view was scaled twice. The camera program's placement step scales an anchored
offset by the anchor's composed scale, and shape-station.puck also multiplied
centre and halfHeight by displayScale. The station camera now passes plinth
units." The source comment now says the aim "and the half height are in the
plinth's own units" (`worlds/gallery/shape-station.puck`). The knowledge that a
camera's anchored offset is in the anchor's scaled frame lived in C# and in a
comment, and nothing connected them.

**For Puck.** The cheapest exact fix reuses the dimension checker rather than
adding a frame system. A length measured in a placement's own scaled axes is a
different unit from a metre, exactly as F#'s `cm` differs from `m`:

- the vocabulary classifies an anchored offset field as *local length* (call
  it `u`, one unit of the anchor's composed scale) instead of metres;
- a placement's `scale` has dimension `m/u`;
- `displayScale * halfHeight` written into a `u` field then infers `m`, not
  `u`, and is PUCK025, with the fix "this field is already scaled by its
  anchor".

A bare number stays free, so existing sources are unaffected until someone
writes a unit or multiplies by a dimensioned scale. This needs the field table
derived from the model (the open item's second bullet): `WorldModelShape`
would carry each member's dimension and frame, set where the C# member is
declared, much as `[DocumentName]` already annotates names. A full frame
system, with frame names as types and transforms as values (euclid's Src and
Dst), is the general answer. It would pay when authors compose transforms in
`.puck` (rigs, `rotatePoint`, `compose`). It is not needed to close this
class of defect and should wait for a second failure that units cannot catch.

**Cost.** The local-length unit and a model-derived field table: medium, and
the field-table half is already an open item. A frame type system: large;
defer.

### 1.4 Contracts with blame, and laziness (Nickel, Jsonnet)

**What it is.** Nickel checks contracts lazily and "tries to blame the most
specific location": a failure inside a record points at the offending value,
not at the record ([Nickel contracts](https://nickel-lang.org/user-manual/contracts)).

**For Puck.** Puck's bindings are already lazy and evaluated once
(`DocumentEvaluationBudget.Detach`, "A binding is evaluated once, wherever it
is first read"). So a shape or unit check placed at a binding must report at
the binding's own span and name the reader as related information. Otherwise a
default's error surfaces at whichever read happened first, which is the "far
from its cause" problem again. The language server already groups findings by
the file that authored them with the use site attached; the type checker
should use the same placement.

**Cost.** Small, if designed in from the start.

### 1.5 Content-addressed definitions (Unison)

**What it is.** Unison identifies each definition by "a hash of its syntax
tree"; names are "separately stored metadata that don't affect the function's
hash", so results "can be cached permanently" and a rename changes only a
name's pointer ([Unison, the big idea](https://www.unison-lang.org/docs/the-big-idea/)).

**For Puck.** As a language design, it does not fit: P1 makes the document,
not the code base, the truth, and `world.save` writes back into named source.
As a cache key, it fits exactly, and is how build step 10 (keep template
expansions) should key each expansion: the hash of the declaration's tree with
its free names resolved to *their* hashes, plus the evaluated arguments. A
rename then leaves every key unchanged, and an edit to a comment or whitespace
in a library changes no key, which today's byte-digest of a whole file
(`PuckSourceTable`) cannot give.

**Cost.** A canonical tree hash over the AST (the generated
`SyntaxNode.Children` walk gives it for free in shape) and name resolution
before hashing. Medium, and only worth doing as part of step 10.

## 2. Incremental compilation and editor tooling

### 2.1 Demand-driven queries with early cutoff (Salsa, rust-analyzer)

**What it is.** Salsa memoizes "tracked functions" over "inputs", re-validates
them when inputs change, and when a re-executed query returns a value equal to
the old one it can "*backdate* the result, meaning that we say that, even
though the inputs changed, the output didn't", so dependants do not rerun
([Salsa overview](https://salsa-rs.github.io/salsa/overview.html),
[the red-green algorithm](https://salsa-rs.github.io/salsa/reference/algorithm.html)).
rust-analyzer adds *durability*: library inputs are marked durable, so an
edit to user code does not revalidate queries that read only libraries; before
it, revalidating standard library queries cost roughly 300 ms after each edit
([durable incrementality](https://rust-analyzer.github.io/blog/2023/07/24/durable-incrementality.html)).

**For Puck.** The authoring-loop plan weighed this design and declined a
query-compiler rewrite, because 96% of the warm compile came after lowering.
The evidence still supports that order, and nothing found here overturns it.
Two ideas are worth taking without the rewrite:

- *Early cutoff is already the design.* "A source whose document is unchanged
  stops there" (layer 1) is backdating at the granularity of a source. The
  same idea should apply at the library interface (see 3.1): if an edit to
  `shell.puck` leaves the values of the declarations `lifts.puck` reads
  unchanged, `lifts.puck` should not lower again. That needs the importer to
  record which declarations it read, which per-declaration expansions (step
  10) record anyway.
- *Durability for the standard package.* `CompileInputs` proves a held product
  with "at most a stat per input per pass". A source under `worlds/standard/`
  that the author is not editing could be marked durable while the watch sees
  no change there, so an edit pass in `worlds/debug/` skips even those stats.
  This is a small gain, and only worth taking if `world.iteration` shows the
  stats matter. *Unverified* whether they do.

The pain the brief names, "validating the gallery recompiles everything", is
layer 2 (validation of what the delta reaches) and build step 5, both planned.
The language work should not compete with them.

**Cost.** Interface-level cutoff: small once step 10 exists. Durability: small.
A Salsa-style rewrite of lowering: large, and not justified by the profile.

### 2.2 Red-green trees (Roslyn)

**What it is.** Roslyn's green nodes are immutable, hold no parent and only
their width, so an edit rebuilds "only the portions of the green tree that
were affected by the edit"; red nodes add parents and positions on demand
([Eric Lippert, red-green trees](https://ericlippert.com/2012/06/08/red-green-trees/)).

**For Puck.** Puck's AST records carry absolute `Offset`, `Line` and `Column`
(every node in `Ast/SyntaxNodes.cs`), so no subtree can be reused after an
edit above it. Red-green would allow incremental reparsing and incremental
text sync in the language server. Nothing measured says parsing is slow: the
largest sources are around 2,000 lines, and the parse table already reuses
unchanged files. Recommend no change until an editor profile shows parse time.
If one does, the generated child walk (`SyntaxChildrenGenerator`) is where
widths instead of offsets would be introduced once for every node.

**Cost.** Large (every node's position model). Not recommended now.

### 2.3 Hot reload that stays exact

Puck's guard is the incremental-equals-clean law
(`IncrementalCompositionLawTests`) over an edit corpus. The plan names the
dangerous direction itself: "A missed dependency serves a stale row and
nothing reports it." Tests run only on their corpus. A Puck-native addition:
in a debug World, compare every Nth reload's incremental result against a
clean compile on a background thread, and report any difference through
`world.iteration` with the rows that differ. That makes the law a property of
real edits, not only the corpus. Content-keyed expansions (1.5) make the clean
compile cheaper to run as well. *Unverified:* whether any other engine or
compiler does this as a shipping check; it is offered as a Puck design, not a
borrowed one.

**Cost.** Small: the clean compile already exists; the work is scheduling it
off the frame and diffing.

### 2.4 Limits that name their cause

**What it is.** Nickel's blame (1.4) is one answer; another is the macro and
template backtrace C++, Rust and Nix print when an expansion fails.
*Unverified* as a citation in this round; the pattern is common and is offered
on its merits.

**For Puck.**

- *PUCK047 depth.* `DocumentEvaluationBudget.Expand` already receives the span
  of every nested template expansion. Keeping those spans on a small stack (it is at
  most 64 deep) lets the refusal list the chain, outermost first, as related
  information: template `a` (its file and line), then the `for` inside it, then
  `let b`, and so on. Recursion then shows as a repeated frame, which is the usual
  cause.
- *PUCK129 shade capacity.* The shade compiler counts instructions, live slots
  and phase work, but only the total is reported. Carrying each instruction's
  source span from `WorldShadeLowering` into `SdfShadeProgram.Compiler` lets
  the refusal name the three largest contributors with their counts ("the
  `for` at terrain.puck:40 contributes 212 of 256 instructions"). The same
  numbers should appear in hover before the cap is reached, as a cost the
  author can see while writing, which the [costing
  decision](../../decisions/state-and-language.md#costing) already does for
  rules through `world.budget`.
- *Per-library work.* The work budget (64M units) is one number per compile.
  Charging it per `DefinitionPath` would let a refusal say which library spent
  the work, and is the basis for per-module budgets (3.4).

**Cost.** Small for PUCK047, medium for PUCK129 (spans through the shade
compiler), small for per-library charging.

### 2.5 A formatter with a fixed point (Black, Prettier)

**What it is.** Black reformats from the tree and ignores existing layout,
with one explicit, reversible signal: a "magic trailing comma" makes Black
"always explode your collection into one item per line", and deleting it
collapses the collection again. In `--safe` mode (the default) Black checks
that the output's AST equals the input's and also runs a "formatting stability
check" ([Black code style](https://black.readthedocs.io/en/stable/the_black_code_style/current_style.html),
[Black usage](https://black.readthedocs.io/en/stable/usage_and_configuration/the_basics.html)).
Prettier keeps an object multi-line when the source has a newline after `{`,
and calls this "a workaround, not a feature", because once an object is
multi-line "Prettier won't collapse it back"; Prettier "avoids *non-reversible*
formatting like that" ([Prettier rationale](https://prettier.io/docs/rationale)).

**For Puck.** The printer reads author layout in several places (listed in
"What Puck has today"). The rule both projects arrive at is that every layout
signal the printer reads must be one it writes back unchanged. A break the
printer inserts for width must not be read as an authored break on the next
run. Two changes:

1. *A stability check inside `puck format`*: print, reparse, print again; if
   the two prints differ, report the first differing line as a printer defect
   rather than writing a file that will move again. This turns the open
   defect into a reproducible failure on the first file that shows it, and it
   costs one extra print per file.
2. *Reversible signals only.* Decide which authored layouts are intent (a
   column of strings that is a picture; a list written one to a line) and give
   each a signal the printer itself reproduces, such as Black's trailing
   comma, instead of reading "was this on a new line". A width-driven break
   then never feeds back.

The separate open item that `puck format --check` drifts on whitespace against
`.editorconfig` is a settings defect, not a layout one, and is left to that
item.

**Cost.** The check: small. Reversible signals: medium, plus one reformat
sweep of `worlds/`.

## 3. Modules, capabilities and safe sharing

### 3.1 Interfaces, not file contents (WIT)

**What it is.** A WebAssembly component's WIT *world* lists what it imports
and what it exports; "Roughly, a world describes the contract of a component."
Interfaces are named sets of types and functions; records, variants and
resources are their data
([WIT reference](https://component-model.bytecodealliance.org/design/wit.html)).

**For Puck.** A library's surface today is every `let` and `template` in it,
plus every one its imports bring, spliced into the importer
(`ModuleResolver.cs:481-489`). That is the transitivity the decision register
refused for documents, applied to libraries anyway. Proposal:

- A library's surface is the declarations it marks `export` (the keyword
  already exists for documents), or all of its own declarations if it marks
  none, but never its imports' unless it re-exports them. This matches the
  document rule and the decision's reasoning (confused deputy across module
  boundaries).
- `import "shell" { stationCamera, lookStation }` brings named declarations;
  `import "shell" as s` keeps today's qualified form. The import walk charges
  and copies only the declarations reached from what was named, not the whole
  source length (`ModuleResolver.cs:396-399`).
- The library's exported declarations with their types (1.2) are its
  interface. The interface's digest is the early-cutoff key of 2.1: an edit
  inside `shell.puck` that changes no exported value does not relower its
  importers.

`lifts.puck` imports `shell` to reach a few names and receives 140 lines of
declarations plus six libraries'. With selective imports, its compile reads
what it uses, the language server's completion list shrinks to the same, and
a name collision between two unaliased libraries becomes impossible to hit by
accident.

**Cost.** Medium: the import walk, the parser's import form, a `puck migrate`
rewrite that adds the names each importer actually reads (the reference
queries the other lane is building give exactly that list), and the printer.

### 3.2 Default-deny authority for shared code (Deno, and its gap)

**What it is.** Deno runs with no file, network, environment or subprocess
access unless granted, with scoped grants such as `--allow-read=./data`. But
"All code executing on the same thread shares the same privilege level": an
imported module has whatever the program was granted
([Deno security](https://docs.deno.com/runtime/fundamentals/security/)).

**For Puck.** Compile-time Puck code has no ambient authority to restrict: it
reads only sources the import graph names and does no I/O. Its authority is
what a template *emits*. A template from a shared package called in a world
can emit any section the importer could write: rules that write any state row,
`commands`, cameras, grants. That is Deno's same-privilege gap at the level of
document sections. A Puck-native capability is a section grant on the import:

```text
import "vendor/lamp" emits { placements, creations, lights }
```

A template from that import that emits a section outside its grant, or a rule
that writes a row the importer did not pass it, is refused at compile time and
names the import. Rows the template receives as `Row` or `Pool` parameters
(existing kinds) are the object-capability form: authority to write a row is
the reference to it, passed explicitly. The existing addon authorization
("an imported addon's requests never authorize themselves") is the runtime
counterpart, and the two should read alike.

Within the repository this is low-stakes; every source is the team's. It
matters once authors share packages, which the MMO aim implies. It is ranked
accordingly below.

**Cost.** Medium: the emitted sections are known at lowering, so the check is
a filter at `DocumentLowering.AssignMember` (the one door for a lowered
member) keyed by the template's `DefinitionPath`.

### 3.3 Integrity-pinned imports and totality (Dhall)

**What it is.** Dhall is total, so an expression that type-checks finishes
evaluating, and its only outside interaction is importing; an import pinned by
the semantic hash of its normal form "can never successfully return a
different expression"
([Dhall safety guarantees](https://github.com/dhall-lang/dhall-lang/wiki/Safety-guarantees)).

**For Puck.** Puck's compile-time layer is already total in the sense that
matters: functions are non-recursive, recursion is refused, and the budget
bounds the rest. That is worth stating as a guarantee in the decision register,
since it is what makes evaluating shared code safe. Pinning is the part
missing for shared packages. Puck already spells asset digests
(`hash: "sha256/…"`) and computes canonical digests for rows; an import from
outside the repository should take the same `hash:` and pin the semantic
digest (the content-addressed tree of 1.5), so a reformatted but identical
package still matches.

**Cost.** Small once 1.5 exists; nothing to do until there is an external
package source.

### 3.4 Resource budgets per module (Luau)

**What it is.** Luau's sandbox gives each script its own globals table,
marks builtins read-only, and lets the host install an interrupt the VM calls
regularly to stop runaway scripts; memory is unlimited unless the host
configures a limit ([Luau sandboxing](https://luau.org/sandbox)).

**For Puck.** Puck's runtime answer is better than an interrupt: rules are
priced statically (the work sheet, `world.budget`). Two extensions follow:

- *Compile time.* Charge the evaluation budget per library (2.4), and let an
  import carry a work limit, so a shared package cannot spend the importer's
  whole 64M-unit budget.
- *Run time.* Attribute the priced rule work to the module instance that
  emitted it, and let a module declare a budget that the compile refuses to
  exceed, the way a shade program has a capacity. *Unverified* whether the work
  sheet can attribute per instance today; it attributes cost to authored rows,
  and module instances rename rows under an alias, so the attribution may
  already be recoverable from row names.

**Cost.** Compile-time: small. Run-time: medium, and depends on the work
sheet's attribution.

## Puck-native combinations

Three ideas above work better together than apart.

- **Units, shapes and frames are one checker.** A declared shape's members
  are unit types; a frame is a unit (1.3); a kind is a type. One annotation
  grammar (1.2) feeds one checker that delegates to the judges that exist.
  The result is what F#, Pkl and euclid each give, in one place, with zero
  run-time cost because the compile-time layer is evaluated away.
- **The interface is the cache key.** Typed exports (1.2, 3.1), hashed as
  trees (1.5), are both the safe-sharing boundary and the early-cutoff point
  for incremental compiles (2.1). One structure serves security, tooling and
  speed.
- **Cost is visible before it is a refusal.** Spans carried through the shade
  compiler and the budget (2.4) power both the refusal and the hover, so the
  author sees "212 of 256" while writing, not only when it fails.

## The five changes to make first

1. **Closed shapes for compile-time objects.** A read of a member a known
   object lacks refuses at the read with nearest names; `??` marks an optional
   read; a dotted name with an unresolved head refuses. This closes the
   silent-misspelling hole (`DocumentLowering.cs:247`, `:253`, `:264`) that
   every author, agents included, hits. It is the cheapest change here with
   the widest reach, and needs no new syntax.
2. **One annotation grammar, `name: Type`, on every binder,** where a type is
   a unit, a kind or a declared shape. It folds the module-only kind parse and
   the `let`-only unit annotation into one, closes the open units item for
   parameters and function results, and is the base everything else in this
   list builds on.
3. **Local length as a unit, with the field table derived from the model.**
   An anchored offset is in `u`, a placement's scale is `m/u`, and the station
   camera's double scaling (1.3) becomes PUCK025. It reuses
   `DocumentDimensions` entirely, and finishes the open item that already asks
   for model-derived field dimensions.
4. **Limits that name their cause.** A depth refusal lists its chain of
   frames; a shade capacity refusal names its largest contributors by span; the
   budget is charged per library. Small changes, and they turn the two limits
   the session hit far from their cause into errors that point at the line to
   change.
5. **Library interfaces: explicit, non-transitive exports and selective
   imports,** charged by what is reached. This makes library imports follow
   the rule the decision register already set for documents, shrinks what each
   compile and completion list carries, and gives build step 10 its
   early-cutoff key. Section grants for shared code (3.2) build on it when
   packages travel beyond the repository.

The formatter stability check (2.5, first half) is small enough to land with
any of these and should not wait for a ranking; it is left off the list only
because it fixes a defect rather than changing the language.
