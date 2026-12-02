---
name: puck-dsl
description: "Maps the .puck language: grammar, let/template/for, map/range, compile/decompile/lint/format, PUCKnnn errors, rule forms (repeat, +=). Use for any .puck edit or JSON conversion. Shapes: sdf-authoring."
---

# The `.puck` authoring language

`.puck` is the one authoring language behind two document vocabularies:
`puck.world.definition.v1` (`Puck.World.Transpiler`) and `puck.cartridge.v1`
(`Puck.GamingBricks.Transpiler`). Both ride one schema-agnostic core,
[`Puck.Transpiler`](../../../src/Puck.Transpiler/README.md): parser, printer,
lowering, diagnostics, module resolver and unit arithmetic. This skill maps that
core and its CLI loop; what a block means is the vocabulary skill's (see the
routing table). When this file and the code disagree, the code wins and this
file is corrected in the same change.

## Where things live

| Thing | Where |
|---|---|
| Parser, printer, lowering, diagnostics | `src/Puck.Transpiler` (`Parsing/PuckParser*.cs`, `Formatting/PuckPrinter*.cs`, `Lowering/DocumentLowering*.cs` and `DocumentBuiltins.cs`, `Diagnostics/PuckDiagnosticCodes.cs`) |
| The syntax tree and everything that walks it | `src/Puck.Transpiler/Ast`: a node record's node-typed properties are its children, and `SyntaxNode.Children` and `MapChildren` are generated from them (`SyntaxChildrenGenerator` in `Puck.Analyzers`), so a new property reaches every walk, the rewriter and the trivia pass when it compiles; `SyntaxScopes.Binds` is the one description of what a node binds for its children (the import rewriter, hover, go-to-definition); `Parsing/SourceLexemes.End` is the one string, backquote and comment scanner |
| Evaluated values and their ownership | `DocumentLowering.Evaluate` says whether a value is owned (built by this evaluation, every node beneath it included) or borrowed (a binding's, a cache's, a vocabulary's); it enters a container only through `DocumentEvaluationBudget.Take`, which moves an owned value and copies a borrowed one, charging the same either way. A builtin moves the elements of an owned list (`DocumentBuiltins.Lent`); `DocumentScope.TryReadBinding` reads a binding without a copy, `TryLowerBinding` answers a copy to place. A scope's constants, template arguments and locals are `DocumentBindings` frames: a lambda call, loop iteration or derived scope adds a frame (`WithLocal`, `Constants.Derive()`, `With`) and never copies a table |
| Kept evaluations | `DocumentKeptEvaluations`, the one door a document-level `function` call with value arguments and a document-level `let`'s value pass: each is recorded with every name it read (`DocumentBindings` reports each lookup outside the evaluation's own bindings, `DocumentScope` each binding value), kept in the compile session (`WorldCompileSession.Kept`), and served to a later compile while every read still finds what it found. Anything else a lowering reads (a vocabulary's own `TryLowerValue`, a position `IDocumentVocabulary.KeepsAt` refuses, a source-map write, a module instance, a diagnostic) leaves the evaluation unkept; a new read of compile state goes through the scope or taints (`DocumentKeptEvaluations.Taint`). A function's body and a binding's own expression register nothing in the source map under the member that read them |
| World vocabulary, its linter and language server | `src/Puck.World.Transpiler` (`Vocabulary/` describes every construct once; `Validation/PuckLinter*.cs`; `Lsp/`) |
| World compile contract | `src/Puck.World.Transpiler/WorldCompileSession.cs`, the one door every host compiles, composes, loads and diagnoses through (it holds library parses by content in `Puck.Transpiler.Modules.PuckSourceTable`, held compiles, and each editor buffer's latest compile), over the internal stage order in `WorldCompiler.cs`; `WorldDocumentMembers.cs` walks the emitted document along `WorldModelShape`: it refuses unconsumed members (naming the nearest declared members through `DocumentNearestNames`), lowers authored pins to canonical document identities, and writes each typed value's canonical form (float spelling, rotation sign, convex profile start, zero-is-absent shape members, a write's `value`/`fromState`, model member order) |
| Cartridge vocabulary | `src/Puck.GamingBricks.Transpiler` |
| Expression vocabulary (operators, named functions) | `Puck.State.ExpressionOperators`, `Puck.State.ExpressionVocabulary` |
| CLI verbs | `src/Puck.Cli.Worlds` (`Transpiler/`: compile, decompile, lint, lsp, migrate, embed; `Test/`; `Vocabulary/`), `src/Puck.Cli.Format` (format) |
| Shipped sources | the world packages, `worlds/<id>/` (the debug world: `worlds/debug/**/*.puck`, cartridges under `worlds/debug/cartridges/`), `src/Puck.World.Transpiler/Samples/`; the quarantined worlds under `experimental/` are prior art |

A document's `schema:` field selects its vocabulary, never the filename.

## Grammar that bites

- `presenting "frame" { … }` at the document root assigns the placements,
  looks, declared screens and lights emitted by its statements to that
  placement's presentation. A template call inside the block contributes
  its rows too. `view.frame <placement> off|on` switches the subtree in the
  local session. Spatial parents and attached children follow automatically.

- **Authored material programs.** A palette's `shade` calls a `shade template`
  or holds `surface`, `light` and `compose` blocks. Parameters are runtime slots
  unless marked `structural`; loop ranges, shape descriptors and indexed lane
  selectors require structural values. `WorldShadeLowering` uses the core's
  expansion and recursion guard. It emits the canonical graph admitted by
  `SdfShadeProgram`, with typed stamp reads, live-read flags and checked cost.
  `lanes.slot[index]` and `lanes.world[index]` lower to the same reads as the
  named lanes. A list that composes no program (`shade []`) adds nothing, and the row keeps the world's default. A
  function parameter holds data, so a shade template call passed through one reaches the `shade` as data and is
  refused by name (PUCK126); write the shade where the row is written. A list (`shade [base.shade, terrain(...)]`) composes programs in
  order into one: an element is a template call, a block, or an admitted program
  read as a value (a row's `shade`; an absent one adds nothing), a later
  element's output replaces an earlier one's, and its surface phase reads what
  the earlier ones wrote as `material.*` and `surface.normal`. A list field is
  spelled without the colon, as every list is. A structural argument reaches the
  template as its expression: a function's scalar parameter works, a member of a
  record parameter does not. A `shade` value lowers to its program's key, and the
  document's root `shades` table holds each distinct program once, so a style on a
  hundred rows costs one program and a hundred keys
  ([one program, one row](../rendering/references/authored-shading.md#one-program-one-row)).
  Refusals are `PUCK126`–`PUCK130`; ordinary
  recursion and invalid compile-time ranges retain the core's codes. See
  [the rendering contract](../rendering/references/authored-shading.md).

- A keyed row layered over a basis may carry `$before: "target-name"` to lead a
  surviving row, including from an imported fragment. `WorldDocumentBasis.MergeList`
  consumes it after drops and appends; missing targets and cyclic positions refuse.
  Ordinary rows keep their order. This is document composition, not a runtime hold option.

- **One printed form per shape, at every depth.** A literal container prints as
  a block with no colon (`host { }`, `cameras [ ]`, `variables [ ]`,
  `arrays [ ]`), inside an object literal too
  (`{ name: "lit", pixels ["00000000", "11111111"] }`). A scalar always takes a colon
  (`name: "cursor"`, `initial: 0`). A colon in front of `{` or `[`
  (`palette: [ ]`) reads as the container without it: one node, which
  `puck format` prints without the colon. A value written as a call or a name
  keeps its colon even when it produces a container:
  `pixels: map(range(0, 8), row => "00000000")`, `origin: bounds`.
- `let name = expr` is a compile-time constant (admitted at top level, inside
  templates, blocks, `prototypes`/`placements`/`state.world` sections, and `for`
  bodies); `base with overrides` derives a record from an object using either an
  object literal (`{ member: value }`) or any expression evaluating to an object
  (shallow: members replaced or added, a nested override spelled by nesting,
  `speed: kit.speed with { value: 5 }`) and lowers to the object written out;
  `function name(p, q = d) = expr` names a value or a guard, inlined where it is
  called (a document value, a gate, an effect), never recursive;
  `template name(p, q = d) { }` a parametric block (admitting `enum` and
  `export` inside its body); `rule template name(p) { }` a block of rule-body
  statements (locals, `when`, `if`, effects) a rule body calls and splices
  (`worlds/standard/contexts/tabletop.puck`'s `seatPress`); `import "name" [{ a, b }] [as alias]`,
  `export` (at top level of a library to declare its non-transitive public surface,
  or with a facet / `exports { … }` on a document, whose repeated blocks merge facet lists), and
  `use m as a(args)` compose modules. An aliased library's template or rule
  template is called as a statement by its qualified name (`m.sized(size: 7)`),
  as its function is in an expression. An import's export surface is explicit,
  never transitive across nested imports. `table` and `pile` admit
  `capacity(auto)` to lower to their authored entries' count.
- **A template body's block, rule or row-declaration name is a parameter
  reference only when bare.** `shape Box base { }` takes the value bound to `base`;
  `shape Box "base" { }` is the literal name, whatever the template's parameters
  are called. Only a statement directly in the template body is renamed
  (`DocumentLowering.Rename`); a `table`/`slot`/`pile`/`grid` renames only to a
  text binding.
- **A row declaration's name may be computed, and its body may loop.**
  `table`/`slot`/`pile`/`grid` take an interpolated name (`pile $"down{z}Of"[n] of
  cards capacity(z - 1)` in a `for`), a family bracket takes `as i` binding each
  member's index (`table markOf[n] as s { $"{ids[s]}-held" = 1 }`), and a cell body
  takes `let`/`for`/`if` and computed keys (`$"…" = v`, `[expr] = v`). A table's
  `= value` is an array or an object (keys in order); another value is PUCK053.
  So a hand-built `row { name: $"…" kind: … cells: map(…) }` or a raw `families [ ]`
  list is a defect in waiting: write the declaration
  ([dsl reference](../../../docs/reference/dsl.md#row-declarations-tableslotpilegrid)).
  The one exception is a family of rows a declaration cannot spell (a board with an
  `inverse` or its own topology, a tally): a `for` of `row { }` beside a `families`
  entry in the `state` block (worlds/games/chess.puck's `chessBoardGrids`). A rule
  reads a family member by index wherever it reads a row: `turn[$member]` over
  `slot turn[n]`, a member's literal cell `move[$member].from`, a reserved channel's
  argument `board(mask, board[$member], 1, 6)`
  ([analysis](../../../docs/reference/state/analysis.md#visit-only-the-rules-that-are-due)).
- **An import names, never spells a file.** `import "skies"`, not
  `import "skies.puck"` (**PUCK121**). The named file decides what comes in: a
  module library (a source emitting no document) hands over its `let`s and
  templates; anything else is a document the importer composes at load, whose
  own `let`s stay its own. A library importing a document is refused (PUCK017).
  A source of imports alone hands over nothing of its own, so it is a document
  fragment that composes what it imports, not a library (`worlds/standard/standard.puck`).
- **A compile-time list library exists**: `any`, `all`, `count`, `sum`, `scan` (running totals, one more than the list),
  `dot`, `contains`, `indexOf`, `find`, `zip`, `reverse`, `slice`, `join`, and `minimum(list)`/`maximum(list)`
  (`DocumentBuiltins.Lists.cs`; `DocumentBuiltins.Collections` lists each with its signature). Reach for them before a
  `length(filter(…))` or a `reduce` prefix sum. `scan(lengths)[i]` is where item `i` starts. A shade program reads `fraction`,
  `clamp` and `pi` too (`WorldShadeLowering`), so none is written by hand. Of `any`, `all`, `count`, `sum`, `minimum` and
  `maximum`, the library holds only the lambda-free forms (`sum(array)`); written with a lambda each is a `ListFolds` fold
  (below), never evaluated a second way.
- **Compile-time `for` generates rows and list elements; builtins transform values.**
  `for i in range(0, n) { }` and `for (item, index) in [...] { }` expand at
  compile time — both in statement/section position (emitting rows) and directly
  inside `[ ... ]` (flattening produced elements into the list, with optional
  local `let`s). Collection builtins (`range`, `length`, `scalars`, `concat`, `map`,
  `flatMap`, `filter`, `reduce`, `distinct`, `sort`, `groupBy`) take lambdas
  (`i => 0`); a flatten is `flatMap(rows, r => [..])`, never a `reduce` over `concat`. An array of n zeros is `map(range(0, n), i => 0)` or `[for i in range(0, n) { 0 }]`; it runs once
  at compile time, the compiled JSON still holds every value, and play-time
  behavior is unchanged. A lambda read as a value is **PUCK042**; an unevaluable
  call **PUCK041**; a `for` over something not known at compile time
  **PUCK044**.
  `range(start, end)` stops before its end: `range(1, 4)` is 1, 2 and 3, and `range(0, n)` holds n values.
- **A function or template parameter may take a function**, which its body
  calls as `f(x)`: a lambda, a declared function or builtin named bare, a name holding
  one, or a call of a function whose body is a lambda (a closure over that
  call's arguments: limbs.puck's `braidFlutes` makes wood.puck's `barkFace`
  `hollows`). One walk resolves them, `DocumentLowering.CallableNamed`/
  `CallableOf` (`IsCallable` evaluates nothing), and each call inlines the
  body in document values, shade programs, rules and cartridges. A vocabulary's
  lazily bound argument derives from `DocumentBoundExpression` so the walk sees
  through it. `ExpandFunction` keys its recursion refusal by the declaration
  node, so a function handed on under another name is still refused
  ([dsl reference](../../../docs/reference/dsl.md#passing-a-function)).
- **Expansion has one depth guard.** `DocumentEvaluationBudget.Expand`
  counts active templates, loops and conditionals across vocabulary dispatch.
  `Enter` counts nested expression evaluation, including lazy argument reads.
  Both report PUCK047. The evaluation bound also applies on browser WebAssembly.
  Every `for` body binds its own `let`s (a shade program's loop excepted, whose `let`s are runtime values).
- **A fold over a compile-time list unrolls, in a value or a rule.** `sum`, `count`, `any`, `all`, `minimum`,
  `maximum` (`name(list, x => term)`) and `first` (`first(list, x => cond, otherwise)`,
  `first(list, x => cond, x => value, otherwise)`) over a list literal, a `let`, a parameter or a collection builtin
  are written out as the chain an author would paste (`ListFolds`, the one shape both languages build): a document
  value evaluates it step by step (`ListFolds.Fold` over `DocumentFoldSteps`, so no evaluation depth grows with the list),
  and a rule operand folds each step as it is written out and refuses by name a chain past
  `RuleCapacity.MaxExpressionTokens`. A rule operand's body may read state (`OperandBinder.Expand`, after function inlining and
  before constant folding), so the lowered rule equals the hand-written one. The lambda marks the fold: `count(hand)`,
  `any(row, x -> …)`, `minimum(a, b)` and a gate's `all [...]` keep their meanings. An element stands as a binding of
  it is written (a number as a literal, a name or text as an atom), a record only through its members. Never paste a
  term per seat, pile or direction.
- **`let name = value in body` names a value for one expression** (a document value, a function body, a rule
  operand). In a rule a compile-time value binds like a fold's element; a state-reading value is substituted only
  where the body reads it once or it is a plain read, else it is refused with the fix, a rule `local`
  (`OperandBinder.ExpandLet`). A long chain prints one binding a line.
- **A walk over rule-operand syntax rides `ExpressionSpelling.MapSourceChildren` and `SourceChildren`** (printed
  order, identity kept when nothing changes; `MapSourceAtoms` renumbers atoms), so a new source node
  (`SourceList`, `SourceLet`) is taught once; only walks that change form or scope per child (the rewriter, the
  linter, `IsCompileTime`) switch over the nodes themselves.
- **`if cond { } else { }` in document or section position emits one branch's rows**
  (`DocumentLowering.ExpandConditionalStatements`, the one expansion every section calls); a branch may hold `let`s
  and, unlike a `for` body, field assignments, so one member of a row can be conditional. A row written or left out is
  an `if`, never `for k in range(0, cond ? 1 : 0)`. A rule body's `if` is the rule's own, evaluated when it runs.
- **An optional parameter defaults to `null`** (`template pier(foot = null)`) and is tested with
  `foot != null`: `==` and `!=` compare any two values (two numbers as numbers, anything else by value), so a
  template never fakes an absent value with `[]` and `length(x) == 2`. A Fixed row written as an object takes
  numbers (`value: start`), which the compiler writes as the decimal text the row holds.
- **Rotation and vector builtins** (`DocumentVectors`): `rotate(axis, degrees)` gives a quaternion `[x, y, z, w]`,
  `compose(outer, inner, ...)` multiplies them (the last turns a point first), `rotatePoint(rotation, point)`,
  `polarPoint(radius, degrees, y)` and `fraction(x)`. Angles read in degrees (`DocumentDimensions.DegreesArgument`), so a
  radians value is `a * 1rad`. `+ - * /` on numeric arrays are element-wise, and a number scales an array.
- **A section written twice composes; a member set twice is PUCK140.** A second `render { }` (or any block or property of
  one object) appends its arrays, merges its objects and refuses a member both set, at the later writing
  (`DocumentLowering.AssignMember`, the one door for a lowered member), so no writing replaces another silently.
  `state.world` declaration blocks compose the same way (a template's `world { }` beside the document's own appends
  its rows, a row name unique across them); only the array form beside a block is PUCK050
  (`WorldDocumentEmitter.LowerStateWorldBlock`).
- **A clock's name is bare**, as its `state:` reference is (`clocks [{ name: fiber, state: fiber }]`); a quoted one
  is PUCK110 (`WorldCallArguments.FormOf`, `Declares` of kind Clock or State). Write the state row it follows bare too
  (`name: fiber`), which the state section admits.
- **Aliases lower to one name.** `sqrt`, `abs`, `sin`, `cos`, `asin`, `acos`, `atan`, `atan2`, `hypot`, `ceil` and `pow` are `ExpressionVocabulary.Aliases`,
  read as their canonical names by both languages, and a shade program reads either spelling too (`sine` is `sin`,
  `squareRoot` is `sqrt`; `WorldShadeLowering.Spellings` derives the table from the aliases, so none is retyped);
  `fract`/`frac` are the document's (`DocumentBuiltins.Canonical`). `min`/`max` stay the rule language's reductions:
  a document value spells them `minimum`/`maximum`, a shade program reads both. **One `function` serves a document
  value and a shade program** when it uses only words both read (the operators, `let … in`, `floor`, `round`, `sign`,
  `fraction`, `clamp`, `hypotenuse`, `logarithm`, `pi`, `.x` to `.w` and `v[0]` to `v[3]`); the words that differ are
  the stamp and the shade operations (shade only), the collection builtins, text, records and the integer family
  (document only), and `length`, which counts an array's elements and is a shade vector's norm
  ([the reference](../../../docs/reference/dsl.md#one-function-a-value-and-a-shade-program)). A value that hides a
  function of its name (a template parameter, a `let`) is refused when called, naming both
  (`DocumentLowering.ValueCalledAsFunction`).
- **A `for` inside a rule body unrolls into the body.** A loop
  over an n-element array that declares `local $"name{i}" = …` compiles to a
  rule carrying n separate locals, `name0` through `name<n-1>`, each with its
  element substituted as a literal; the document holds no loop. Later
  statements read each local by its resolved name, and each is priced like a
  hand-written local. A `for` reads any compile-time array: a `let`, a
  literal, or a builtin's result.
  World locals precede every gate and effect and evaluate in declaration
  order. A late declaration is refused; move it before the first gate or
  effect to make its pre-effect read explicit. A header `when`
  (`rule "x" when … { }`) stands after the body's leading locals. A local
  hides a document constant of the same name inside its rule: the innermost
  binding wins, in lowering, hover and go-to-definition. A spliced `rule
  template`'s parameters and a rule-body `for`'s variables are inner to the
  rule's locals (`DocumentScope.RuleBinders`).
  A rule has one gate and one decision, so a `when`, `decision` or nested
  `rule` inside a rule-body `for` is **PUCK114**; write the condition in the
  rule's own `when`, or in an `if` inside the loop.
- **A sweep source is a row, a reserved word or a call.** `forEach: hand`
  sweeps a keyed row's keys, `forEach: $bodies` the live bodies and
  `forEach: $players` the bodies players hold (a seat's or a visitor's), so a
  rule about every member of a set is one rule, never a compile-time `for` that
  copies it per seat, visitor or body index
  ([the decision](../../../docs/decisions/state-and-language.md#rules-over-sets)). A reserved
  channel that takes arguments is written as a call, as a gate's fact is:
  `forEach: region(crossing.approach)` sweeps the bodies inside a placement's
  region and `forEach: inputEvents(seat)` a step's input events. Each argument
  is a compile-time value (a literal, a constant, a template parameter's
  member), and the document holds the colon spelling (`$region:<id>`), which
  also still parses.
- **An effect names its row one way.** An assignment, `remove`, `schedule`,
  `push`, `draw`, `deal` and `shuffle` all read their row as a target and lower it
  through `ResolveEffectTarget`: a template parameter or loop variable holding a
  name is that row, as are `$"hand{s}"`, a module instance's `alias.row` and a
  `$zones[index]` selector; `claim` and `for each` take a binding holding the
  pool's name. `deal count from a to b` reads its count as a value.
- **Units are checked dimensions.** Suffixes (`m cm mm s ms min h hz deg rad %
  pct lx lm cd nit K`) and compounds written against the digits (`8m/s`,
  `9.8m/s^2`) give a value a dimension, and `let reach: m = 3`, parameter
  annotations (`template lift(height: m = 2)`, `function half(span: m): m = ...`)
  annotate one (a bare number is read in the unit). `DocumentDimensions.CheckField` infers
  each expression a field receives from its syntax (products multiply; sums,
  comparisons, choices and `minimum`/`maximum`/`clamp` must agree; `sine` and
  `cosine` take an angle; a bare number is free; anything else is unknown and
  never refused). A proven wrong dimension for the field is **PUCK025**, a
  dimension in a field the vocabulary does not dimension **PUCK024**, two
  dimensions meeting where they must agree **PUCK137**. A unit converts where
  it is written (`UnitConversion`, the one table); only an angle depends on its
  field (degrees in a degrees field, radians elsewhere)
  ([dsl reference](../../../docs/reference/dsl.md#units-and-dimensions)).
- **A scalar's key may nest keys on another clock**, so a value following two
  inputs is a table written where it is used; there is no `combine`/`with`
  ([dsl reference](../../../docs/reference/dsl.md#values-keyed-on-clocks)).
- Strings: plain `"..."`, interpolated `$"...{expr}..."`, raw `"""..."""`, raw
  interpolated `$"""..."""`. An interpolated string computes a name, key,
  number or text, never an expression (**PUCK112**). Backquote a name the bare
  form cannot carry (`` `seat-1` ``).
  Holes carry ordinary expressions, including nested interpolations and object braces; their quotes need no outer
  escaping. `SourceLexemes.HoleEnd` owns their boundaries for readers and editor services; the printer escapes only literal runs.
- **Fixed context reaches numeric operands before evaluation.** `RuleCompiler.CompileInstructions` propagates
  context through numeric subexpressions before folding; `CompileComparisonCarrier` recompiles comparison sides
  in their common kind. `FoldKindFree` requires both numeric readings to agree before substituting a constant.
  `RuleCompiler.ImplicitConversion` checks expression slots, direct row and field copies and host arguments.
  It lowers promotion of Int reads to `ExpressionOp.ToFixed`, evaluated by
  `ExpressionArithmetic.TryUnary` with an exact checked shift. Fixed needs explicit `toInt(value)` to truncate
  toward zero; it never narrows implicitly.
- **Hashes have one authored spelling.** Write `hash: auto` for automatic
  hashing, or `hash: "sha256/<64 lowercase hex>"` for a digest. Quoted `"auto"`,
  bare digests and `sha256-64/` pins are refused by name during compilation.
  A null document hash carries no pin: decompilation omits that member, rather
  than inventing an empty digest or an automatic hash.
  Font pins cover the font bytes; canonical document rows (creations, patches, tunes,
  music and tables) pin their canonical document, whose compiled identity is
  still the canonicalizer's digest. A tune, patch, music or table row takes
  `hash: auto` too: the compiler loads the row's `source` beside the document and
  writes the canonical digest (`WorldAssetRowLoader.TryCanonicalHash`, applied in
  `WorldDocumentMembers`); a creation's pin is omitted instead, which resolves to
  the computed hash. The printer restores the authored prefix.
- Generated names use `$` inside a document and `~` in file names
  (`Puck.State.GeneratedName`); an author name using them is **PUCK113**.
- **Control flow is core-parsed; each vocabulary decides what its rule shape
  carries.** The parser accepts `if`/`else`, `repeat`/`break`, call-form gates
  and compound assignment for every vocabulary. A world rule lowers `if`/`else`
  to a conditional effect, but its body is straight-line, so `repeat` and
  `break` have nothing to lower onto (**PUCK037**). The refusal names the
  alternative: a rule already runs once per matching subject, so iterate with
  the rule's `forEach`; a fixed count unrolls with a compile-time `for`, or
  folds into one effect (`x += 3`). A world rule carries `=` (`setState`) and
  `+=` and `-=` (`addState`, negating subtraction's operand). Other compound
  operators lower to `setState` over an expression; a computed destination key
  is evaluated once when that effect runs. A cartridge-only `key(...)` gate in a world is
  **PUCK038**. Cartridge rules admit `if`, `repeat`, `break`, `key(...)` gates
  and compound assignment.
- **A `test`'s `expect` reads one world, or names the document it reads.** A line
  reads the booted world; a block named for a sibling document the world
  references (`garden { bodyState(body, 0, size) == 0.25 }`) is judged in the
  instance a crossing starts there, passes on any tick the claim holds, and fails
  when nothing crossed. An absent body reads every register as 0, so a claim of
  `0` there also claims presence
  ([testing a world](../../../docs/authoring/testing-a-world.md#crossing-into-another-document)).
  `given`, `when` and `expect` each take a compile-time `for` (`for i in range(0, 12) { lakeAt[i] > 0.399 }` is twelve
  expectations), and a `test` stands inside a `template` a document calls, so worlds running one scenario share one set of
  claims (`worlds/debug/water-arc-claims.puck`). A block naming a document no reference of the world reaches is `PUCK105` in
  every compile (`puck compile`, `puck lint`, the language server), checked by
  the reference walk `puck test` stages with (`WorldCompileSession.ReachDocuments`).
  `puck lint <dir>` reports a library `let` or template no linted source reads.
- **`allow CODE "why"` acknowledges a deliberate warning or note** over the
  statement on the next line (a row, a `let`, a template call), never an error.
  It changes nothing in the document; an unknown code, a missing reason or
  nothing to cover is **PUCK124**. A diagnostic is reported against the file and
  line that authored it, an imported library's or a basis's included (with the
  use site attached as related information in the language server), and
  `puck lint <dir>` prints one placed in another file once.
- **Spellings that mean the same compile to one document.** The
  spelling-equivalence corpus
  (`tests/Puck.World.Transpiler.Tests/SpellingEquivalence/`) holds each pair; a
  new spelling lands with its pair, and a pair that fails is a compiler defect.
  Known and closed walls live in the
  [author walls log](../../../docs/authoring/author-walls.md).
  Constant folding has one home, the rule compiler
  ([constant folding](../../../docs/reference/state/expressions.md#constant-folding-and-faults)).
  Before lowering, the transpiler substitutes only what every numeric kind
  agrees on: a name bound to a number, an enum member, a negated literal, an
  operator over whole literals (`RuleCompiler.FoldKindFree` folds it in an Int
  and a Fixed carrier and keeps it only when both agree), and a choice on a
  whole constant condition whose other arm is a number. A fractional expression (which needs explicit `toInt`
  at an Int destination), an Int quotient and anything that faults stay as
  written, and the rule compiler folds them at the destination's kind,
  keeping a refusal even in a choice's unselected arm (a choice evaluates both
  arms; `and`, `or` and `if` short-circuit). An `if` or `when` constants decide
  is the branch it chooses, and a template's family registers as a document's
  does. `CompiledValueSource.FromExpression` turns a program that folded to one
  constant into that literal and a lone read into that read, so `.puck` and
  JSON spellings, and `compareValue` and `compareState`, compile and price
  alike.
- Gates (`when`, `if`, `expect`) accept ordinary expressions. Zero and absence
  are false; nonzero numeric values are true. `and` and `or` short-circuit;
  `not` negates truth. They yield Int 0/1 and bind below comparisons. Bitwise
  `&`/`|` bind above comparisons. `compareState(...)` and `compareValue(...)`
  in a source gate are refused by name; write a comparison such as `left == right`.
  A comparison in a document value is `1` or `0` too, and a member the model
  types `bool` reads it as truth (`WorldDocumentMembers`), so `holdable: (k == 0)`
  needs no `? true : false` and a counted flag needs no `? 1 : 0`.
- **One bracket rule.** `row.key` names a literal key; `row[expression]`
  evaluates. Names in brackets resolve lexically, so an unknown bare word is
  an error. A key compile-time constants decide (`slot[k + 1]` with
  `let k = 1`) lowers to the literal key (`slot[2]`), priced and refused as
  that literal is. Use `row["key"]` for a quoted literal key. A bare word in a key
  argument (`setState(key: slot, …)`, `fromKey: lit`) is that literal key unless a
  `let`, parameter or loop variable of the name is in scope, whose value is then the
  key, as inside brackets; a text written to a Text row through a compile-time
  record (`ink[k] = look.lit`) is that text, never a row read. Read a local as `name`,
  never `local(name)`; use `row[x]`, never `row[(x)]` or `row[slot[$value]]`.
  Functions are recognized only in call position, so a local may be named `sign`. A document value's `name[i]` reads
  a state family's member only where no local or constant binds `name`: the binding wins, as the innermost binding
  does everywhere (`WorldDocumentVocabulary.TryLowerValue`).

[references/grammar.md](references/grammar.md) has the full grammar with
examples; [references/diagnostics.md](references/diagnostics.md) the codes
authors hit most. `PuckDiagnosticCodes.cs` declares every code once, with its
meaning as the XML doc comment.

## The creation frame migration

A creation is authored in the engine's frame, `puck.creation.v2`
([sdf-authoring](../sdf-authoring/SKILL.md#the-creation-frame)). Validation
refuses a `puck.creation.v1` creation, written in the retired author frame, by
name. A branch that still holds one runs, after merging the integration tip,
`puck migrate frame worlds` (the whole tree, so it sees every template a
creation reads): it converts every `v1` creation and leaves `v2` ones alone, and
proves each document draws as before. The rule it applies, by hand when it
refuses a construct:

- Every position, `joint`, swing `pivot` and `axis`, slide `axis`, effector
  `direction` and `offset`, camera position, clip slide and turn axis, symmetry
  fold `normal`, unridden text run or volume position, and prototype `mesh`
  vertex negates its x and z: a literal element by element (`[a, b, c]` becomes
  `[-a, b, -c]`, and `(0 - e)` becomes `e`), anything else as `v * [-1, 1, -1]`.
  A state binding (`"state.row"`) is left alone.
- Every rotation `q` of those rows becomes the half turn followed by it,
  `compose(rotate([0, 1, 0], 180), q)` (a literal `[x, y, z, w]` folds to
  `[z, w, -x, -y]`, a yaw `rotate([0, 1, 0], d)` to `d + 180`), and a row that
  had none gains `rotation: rotate([0, 1, 0], 180)`.
- A shape that cannot tell its own half turn apart (a sphere, box, cylinder,
  capsule, cone, torus, plane, ellipsoid, superellipsoid, or a rectangular,
  elliptic or trapezoid prism, with no paint, face, riding run, camera, chain,
  frame or framed palette layer reading its axes) takes the conjugate instead:
  the rotation's x and z negated, so an unrotated box stays unrotated.
- Fold origins, insets, curve points, scalars and a shape-ridden run or volume
  stay as they are, and `schema` becomes `"puck.creation.v2"`.

The verb and the `v1` refusal retire once no branch holds a `v1` creation
([open items](../../../docs/plans/open-items.md#beside-the-queue)).

## Authoring a console command

A console command composed from existing verbs is a `commands` row, never C#
work ([the ruling](../puck-world/SKILL.md#contracts-that-bite)). The row lowers
through the generic value path (no sugar); its full contract is
[document-authored commands](../../../docs/reference/commands.md#document-authored-commands):

```text
commands [
  {
    name: "gallery.show"                  // namespaced; never an engine verb's name
    help: "Stands a body at the gallery and picks a layout."
    parameters [
      { name: "layout", kind: Choice, values ["play", "front"], default: "play" }
      { name: "body", kind: Body, default: "0" }  // a default is written as typed
    ]
    lines [
      "body.pose spawn:gallery {body}"    // {name} substitutes; {{ and }} are literal braces
      "view.override layout {layout}"
    ]
  }
]
```

- Kinds: `Text` (default), `Number`, `Integer`, `Choice` (`values`), `Body`
  (0..4095), `Spawn` (a `spawnPoints` id). Arguments are positional plain
  tokens; required parameters come first; every parameter appears in a line.
- A line's first token (the verb) is literal; it may be another authored
  command (no loops) or any verb a binding may name. Operator verbs,
  unbindable verbs (`quit`, `world.save`, `storage.*`), engine-verb names and
  verbs no boot shape registers are refused by `puck compile --validate`
  (against the catalog `puck verbs` generates) and again when the World
  validates the document (boot, `world.reload`). A rendered-only verb
  (`world.debug-view`, `world.slice`) is fine in a line: a headless boot
  admits it and refuses only that line when it runs ("not available in this
  host"). The catalog is regenerated with `puck verbs` after a verb changes,
  which the lead runs ([puck-world](../puck-world/SKILL.md#contracts-that-bite)).
- `commands` is keyed by `name`, so each imported document authors its own
  rows. Bind one like any verb (`command: "debug.go", text: "chess"`), or run
  `run <name> [args]`. In a running World (the lead's, from a verification
  request) `help --names <prefix>` lists it, and the command answers its lines'
  output.

## The verbs

```text
puck format <file> --check
puck lint <file> --strict
puck compile <file>                   # writes <source>.world.json (and its .puckb) or <source>.cartridge.json beside the source; all derived, never committed
puck compile <file> --validate        # a world source writes nothing without --output; a cartridge source still writes its JSON beside it
puck test <path-or-dir>               # boots each test block headless, one verdict a line
puck eval <file> "<expression>"       # a compile-time value in the file's scope, printed as Puck
puck declarations puck <file> <name>  # where a name in that scope was declared
puck references puck <file> <name>    # declaration and uses, including importers
```

- Compilation refuses unknown document members by name, including members
  supplied through templates and bound objects. Converter-owned values retain
  their own shape rules, and reserved document extension keys remain data.
  `puck compile --validate` additionally runs the engine's semantic validation.
  `--output` names the destination; a world source declaring `world` entries
  writes one document per declaration and reads `--output` as a directory.
  A world document also gets its compiled world (`.puckb`) beside it.
  `--tree` mirrors a directory of sources. The edit loop is the World's source watch and the language server; the compile verb has no watch mode.
- `puck decompile` is **one-way**: `let`, `template` and `for` never come back.
  Decompile once to import one hand-written JSON document, then edit the
  `.puck`. A row a `ground`, `test`, `border`, `door` or aliased `use`
  generated is refused by name: those are written in source, never printed
  from a document ([decision P1](../../../docs/decisions/state-and-language.md#the-language)).
- `puck format` prints `.puck` through `PuckPrinter` (two-space indent, lines
  broken past 120 columns, no options). A list of numbers written one to a line
  prints on one line when it fits and in filled rows otherwise; strings and
  rows of several elements keep the author's lines; the language server and `puck
  decompile` print through the same printer. Formatting is a fixed point and
  never moves a compiled document; reformat sources after a printer change.
- `puck lsp` serves completion, hover, go-to-definition, code actions, symbols,
  formatting and diagnostics (grouping findings by the file that authored them
  with the use site as related information).
- `puck migrate <name> <path> [--check]` applies one registered source rewrite
  and proves each rewritten source compiles to the document it did before.
  A syntax migration must also visit retained write-target operands
  (`RowRefNode.Operand`), including keys nested inside them. Compile the
  composed entry document after migrating modules: isolated module checks can
  miss a literal key accidentally resolving to another module's row.
- `puck embed lock <path>` resolves authored `embed(...)` text into committed
  `.embeddings.json` lock files.
- `puck vocabulary [--check]` regenerates the world vocabulary page.
- **Adding a member to a world document type** (a property of `WorldDefinition` or anything it reaches) is
  one annotation and one command. A `string`, `CellName`, `StateChannelRef` or `ExpressionProgram` member
  carries `[DocumentName(kind, role)]` when its text spells a name the document resolves, or
  `[DocumentText("what the text is")]` when it is literal or local text. Then
  `puck schema --bootstrap` regenerates every generated product from the source model without waiting
  for a rebuild: the JSON schemas, the portal's TypeScript, `WorldModelShape.generated.cs` and
  `docs/world-name-registry.md`. A member that lacks its annotation refuses the whole run before anything
  is written, naming the member and the fix. Rebuild afterwards. Until then a build of
  `Puck.World.Schema` fails with `PUCKSCHEMA001`, which names this command. `puck schema --check` and
  `puck registry --check` verify the tree; stage the regenerated files, since a check holds them to the index.

**Source and generated documents.** Cartridge JSON twins and compiled world
documents are derived caches (AGENTS.md, "Shipped derived products"), never
committed or byte-compared against a saved copy. Compile the authored sources
when needed; semantic round trips compare fresh compilations. Imported modules contribute templates, not standalone documents.
A world source also has no committed document: the build compiles it. `--world foo.puck` boots straight from source,
`world.reload` recompiles it, and `world.save` writes each live edit into the
source that authors it, an import's row in the import and a value read from a
`let` in that `let`, keeping everything else as written; generated rows refuse
by name, and simulation `state` stays as authored.

After editing a world, `puck compile <file> --validate` checks it without
booting. Any agent runs it on a gallery root, a lab or a world based on them,
never on `worlds/debug/debug.puck` or a world with `basis: "debug"`. A run that
boots the World is the lead's
([puck-world](../puck-world/SKILL.md#the-live-world-and-where-proof-runs)).
Verify a cartridge in a world through `rom-forge`.

## Route adjacent work

| Skill | Route there for |
|---|---|
| `puck-world` | World-document sugar (`rule`/`decision`/effects, `forEach`), section rules, world refusals, booting `--world`. |
| `sdf-authoring` | Creation shapes, materials and rigs in `.puck`. |
| `input` | What `channels`, `inputModes`, `inputHistory`, `inputPatterns` and `bindingOverlays` rows mean. |
| `state` | What `state`, `rules` and `search` compile to: the arena, the rule compiler's refusals, faults and transforms. |
| `dashboard` | World Studio, which edits `.puck` through this language server running in the browser engine. |
| `rom-forge` | The cartridge vocabulary and the compile/`forge.play` loop. |
| `gaming-bricks` | Emulator behavior once a cartridge is compiled. |
| `symbol-analysis`, `content-search` | C# semantics and text search; `.puck` name resolution goes through `puck lint` or the language server. |
