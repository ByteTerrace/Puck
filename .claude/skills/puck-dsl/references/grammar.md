# `.puck` core grammar

The authoritative source is
[`Puck.Transpiler/README.md`](../../../../src/Puck.Transpiler/README.md); this
reference distills it for quick lookup while authoring. Verify a surprising
edge case against that README or the parser itself before relying on it.

## Documents and blocks

```
identifier [target] [name] { statements }   // a structural block; up to two leading tokens name it
identifier [ elem, elem2 ]                    // an array property
identifier: expression                        // a scalar property
identifier(k: v, k2: v2)                      // a call-expression statement
identifier                                    // a bare flag statement, only where nothing else could follow
```

A container value prints as a block and a scalar always takes a colon, at
every depth and inside an object literal too. A colon in front of `{`/`[`
(`host: {`, `palette: [`) reads as the container without it: one node, printed
without the colon. Inside an object literal an array member prints as
`{ name: "lit", pixels ["00000000", "11111111"] }`. A name or a call that
merely produces a container keeps its colon (`origin: bounds`,
`pixels: map(range(0, 8), row => "00000000")`); a call's named argument keeps
its colon too (`worldPoint(point: [0, 1, 0])`), being call syntax rather than a
statement.

A section holding only its rows is the array of them: `kits [ … ]`,
`looks: map(…)`, `assignment []` lower to `{ "rows": [ … ] }`. The block form
`kits { rows [ … ] }` is **PUCK123**; a section that also authors a policy
member keeps its block (`looks { assignment { … } rows [ … ] }`).

## Names

One rule, `Puck.State.IdentifierSpelling`, for every Puck language (document
grammar, expression spelling, pattern/cell-set/state spellings):

| Class | Characters |
|---|---|
| identifier start | ASCII letter or `_` |
| identifier part | ASCII letter, ASCII digit, or `_` |
| name | identifier, optionally opened by the `$` sigil (`$value`, `$replace`) |

- `$` only opens a name: `a$b` is two tokens, `$"…"` is an interpolated string.
- Any other name is quoted: `"seat-1"` in the document grammar, `` `seat-1` ``
  in an expression. Non-ASCII names (`"größe"`) are quoted too.
- A position's reservations (statement keywords, reserved call names, pattern
  words `any`/`empty`/`except`/`none`, dotted paths, `$x:seg`
  continuations) layer on the rule as that position's own set. They never add
  a character class.
- Keywords are contextual. In the document, a plain block or an object,
  `name:`, `name {` and `name [` are members whatever the name spells
  (`template: "…"`, `when ["Grounded"]`, `local: 0.5`): the document reader's
  keyword readers (`let`, `for`, `use`, `import`, `export`, `module`,
  `template`, `rule`, `request`, `watchMemory`) decline before `:`, `{` or
  `[`. A construct body (rule, scope, decision, option, effect) opens a
  statement with a keyword only from `PuckParser.ConstructBodyKeywords`, and
  reads `name:` as a member whatever the name spells; a member written as a
  block there (`name {`, `name [`) spelling one prints quoted
  (`PrintPropertyName(construct: true)`).
- Every printer prints a name bare exactly when the bare spelling reads back as
  that name and the position doesn't reserve it. `IdentifierSpellingLawTests`
  (State) and `IdentifierAgreementLawTests` (World.Transpiler) gate it, over
  `tests/Shared/IdentifierCorpus.cs` with `tests/Shared/SpellingLaws.cs`. A new
  printer position gets a row in one of those law classes.
- Never add a `char.IsLetter` check or another identifier predicate. Call
  `IdentifierSpelling`. A document-name printer, the decompiler included, calls
  `PuckPrinter.PrintName` or `PuckPrinter.PrintPropertyName` rather than deciding
  quoting itself, and a printer of a name inside an expression calls
  `ExpressionSpelling.PrintName` (`quoted: true` for a literal row no binding may
  capture) rather than wrapping backquotes by hand.

## Row declarations: `table`/`slot`/`pile`/`grid`

```
table name [family] [: Enum] [modifier(...)]* { key = value [modifier(...)]* ... }
table name [family] [: Enum] [modifier(...)]* = array-or-object
slot name [family] [: Enum] [= value] [modifier(...)]*
pile name [family] of tokenRow [modifier(...)]* { token ... }
grid name [family] [: Enum] [modifier(...)]* [{ key = value ... }]
```

`name` is an identifier or an interpolation (`$"pile{z}Of"`, the node's `NameExpression`); `[family]` is a family
bracket with an optional `as i` (the node's `MemberIndex`), which binds each member's family index for its modifiers,
cells and value. A cell body (`table`/`grid`) holds `key = value` entries (`StateCellEntryNode`, a statement), computed
keys (`$"…" = v`, `[expr] = v`, its `KeyExpression`), and `let`/`for`/`if` producing more, parsed by
`PuckParser.ParseCellBody`; `DocumentLowering.ExpandCellBody` flattens it and `DocumentLowering.ResolveDeclarationName`
settles a computed name.

A schema-agnostic grammar shape (`Ast/StateDeclarationNodes.cs`, `Parsing/PuckParser.StateDeclarations.cs`): a name,
an optional `: Enum` (the node's `Enum`; a cell-kind word there is PUCK107, since the kind is inferred, and a cell
computed from data that may be whole, a caller's positions, is written `toFixed(...)` to keep its row Fixed), an optional
bare-identifier reference (`pile`'s `of tokenRow`), zero or more
`name(args)` modifier calls, and an optional `{ }` body of `key = value` cell entries (`table`/`grid`) or bare
`token` entries (`pile`). The core parses the shape only; which kind names, modifier names, and locations are legal
is the owning vocabulary's answer. `puck.world.definition.v1`'s `state.world` is the one vocabulary use today —
grammar, lowering, defaults, and PUCK049–PUCK066 refusals are in
[`Puck.World.Transpiler/README.md`](../../../../src/Puck.World.Transpiler/README.md#state-declarations).

## `let`, `template`, `import`/`export`

```
let name = expression                          // compile-time constant, lexically scoped
template name(param, param2 = default) { }     // parametric block; defaults may reference earlier params
import "name" [as alias]
export read|action|binding name, name2         // names may wrap across indented lines
```

An import has one spelling: the name of a source or document beside the
importer, never its file (`import "skies"`, `import "../standard/quality"`). A file
spelling (`import "skies.puck"`, `import "theme.world.json"`) is **PUCK121**.
What the import brings in is the named file's to say, never the spelling's
(`IDocumentVocabulary.TryResolveImport`):

- a **module library**, a `.puck` source that emits no document (only `let`,
  `template`, `module`, `import` and `test` at its top level, no `schema:`, no
  `basis:`, no `world`), hands its `let` and `template` declarations to the
  importer's compile, under `alias.` when the import has one;
- anything else is a **document**: the import lowers to an `imports` entry, and
  the document's sections compose over the basis at load, refining or appending
  its keyed rows. A document's own `let`s and templates stay its own.

A library imports only libraries: a document imported from a library would
compose into nothing, so the import walk refuses it by name (PUCK017).

A template expands rules, rows and whole sections, but an `enum` it emits does
not bind its members as constants: the emitter indexes enum declarations from
the source's own statements before templates expand
(`WorldDocumentEmitter.IndexTypesAndDerivedState`), so a template body reading
`MoveKind.Castle` folds only when the expanding source declares that enum itself
(`worlds/games/chess.puck`'s header shows the pattern). An `enum` block inside a
template body is not carried into the document at all, so a row naming it is
refused (PUCK119); a template declares its enum as a `state { enums [ { name:
"…", members ["…"] } ] }` row instead (`chaseCamera` in
`worlds/standard/camera.puck`). Two blocks of one
section in one source (a template's `views { }` beside another) do not merge
deeply: a later block's member replaces the same member of an earlier one (a
second `seatControl` drops the first's `boom`), so a template carries the whole
member it writes.

Each `let`'s unit conversion is checked separately per destination field.
Duplicate declarations, missing/duplicate template arguments, unknown
templates, cyclic bindings, integer overflow, and non-finite results all
produce diagnostics. A `let`/`for` name resolves to its bound value wherever it
appears in an expression, so it is never mistaken for a machine or state name.

## Units

`m cm mm s ms min h hz deg rad % pct lx lm cd nit K`, and compounds joined by
`/` and raised by `^` against the digits (`8m/s`, `9.8m/s^2`); `let x: unit = v`
annotates a value's unit. What each is worth lives in the core
(`UnitConversion`); *which* field of a given vocabulary is dimensioned is that
vocabulary's own table. The dimension of each expression a field receives is
checked (`DocumentDimensions`): a value proven to carry another dimension than
its field's is **PUCK025**, one carrying a dimension into a field the table
doesn't cover **PUCK024**, two dimensions meeting where they must agree (a sum,
a comparison, a trigonometric argument, an annotation) **PUCK137**.
`schedule <row> in <delay>` takes any value expression the call
form's `delaySeconds` argument takes (a number with or without a unit, a name, a
template parameter, arithmetic), converts it against that same field, and lowers
to the same effect as `scheduleState(state: <row>, delaySeconds: <delay>)`.

## Strings

```
"braid"                    // plain — never interpolates, whatever it contains
$"braid-{leg}-{i}"          // interpolated: {expr} holes; {{ and }} for a literal brace
"""
    multi
    line
    """                      // raw — no escape processing at all
$"""
    {title}
    """                      // raw AND interpolated
```

A raw string's closing-fence indentation is stripped from every content line
when the opening fence ends its own line and the closing fence begins its own
line, so the text reads at the indentation it is authored at.

## Indexing

```
rows[1]
named["beta"]
named.beta
"B=Y..w"[2]
```

An array takes a whole-number index, an object a string key, and a string a
whole-number index that reads one UTF-16 unit as a one-character string. An
object's member also reads as `object.member`, on a `let` or on any compile-time
object. Each must resolve at compile time or the read is **PUCK043**. The `[` must be adjacent
(no line break) to what it indexes — an array literal's own elements are
newline-separated with no comma, so a `[` opening the next line is always the
next element, never an index on the line above:

```
let grid = [
    [0, 1]      // element 0 of grid
    [2, 3]      // element 1 of grid — NOT an index into element 0
]

grid[1][0]      // adjacent brackets on one line -> 2
```

## `for`, compile-time only

```
for i in range(0, 12) {
    shape Superellipsoid $"braid-0-{i}" { position: braid0Position[i] }
}

for (leg, i) in ["front-left", "front-right", "rear-left", "rear-right"] {
    shape Cylinder $"leg-{leg}" { id: 40 + i }
}
```

`DocumentLowering.ExpandFor` runs the loop while lowering and emits its body
once per element in place — the document carries the statements produced,
never the loop. A `for` in a `stabilize` body stamps one member rule per
element, and so does a template called there. A `for` inside a rule body, a
workflow step's body, or an effect list (`if` branch, `transaction`,
`onFailure`, `claim`, `for each`) repeats statements in place. World locals
must precede the first gate or effect: use a local-only loop followed by an
effect-only loop when both are needed. `local $"name{i}"` names each iteration's local, and a `when`,
`decision` or nested `rule` inside it is **PUCK114**. `Item`/`Index` are bound
as locals for one iteration and never leak. The sequence must be an array known
at compile time or the `for` is **PUCK044**; a body that assigns a field
instead of emitting a row is **PUCK046**; nesting past the expansion ceiling is
**PUCK047**. A test's `given` takes a `for` over its cell lines (a bound name read in a key, `row[item]`, and in a value), and its `when` a `for` or `repeat n { }` over its steps (a bound name substituted into a command line as `{item}`); each expands to the lines written out. This is
distinct from a cartridge rule's `repeat`, a play-time loop with a compile-time
count in 1..255.

## Scalar functions come from `Puck.State`

`squareRoot`, `sine`, `cosine`, `absolute`, `ceiling`, `floor`, `clamp`,
`minimum`, `maximum`, `floorDivide`, `floorModulo`, `floorDivideModulo`,
`divideRemainder`, `power`, `modularPower`, `modularInverse`,
`greatestCommonDivisor`, `extendedGreatestCommonDivisor`,
`leastCommonMultiple`, `setBitCount`, `binomialCoefficient`, `primeAt`,
`hexIndex`, `mortonIndex`, `hilbertIndex`, `pair`, `pairMinimum`, `pairMaximum`,
and the rest are not declared in the transpiler — they come from
`Puck.State.ExpressionVocabulary`, the same table a compiled rule runs
against, so a name can never mean one thing in a rule and another (or nothing)
in a document:

- The integer/bit/lattice/combinatorial family delegates exactly to the
  engine's own `ExpressionArithmetic` rather than being reimplemented, so
  integers are exact in both evaluators and can never disagree.
- A pair value carries two signed components, each in
  −1,518,500,249..1,518,500,249; `floorDivideModulo`, `divideRemainder` and
  `extendedGreatestCommonDivisor` return one, read back with `pairX`/`pairY`,
  and a component outside that range is refused like any domain fault.
- Everything else the document language folds (`sine`, `squareRoot`, `round`,
  ...) uses `double`; whole-number inputs to integer-preserving functions keep
  signed 64-bit precision. The folded number is document DATA baked into JSON
  at compile time — never simulation state — so quantizing it to the rule
  language's `Q48.16` fixed point would only lose precision for no gain.
- An infix operator folds as its `ExpressionOperators` row means it over the
  reals (the rule language's `Fixed` reading, at the document's precision):
  whole operands with a whole result go through `ExpressionArithmetic`'s Int
  arm, and only a non-whole `/` of two whole numbers parts from an `Int` rule
  (`7 / 2` is `3.5`). `OperatorTableLawTests` holds both readings to the rule
  evaluator.
- `condition ? whenTrue : whenFalse` lowers only the arm it takes; the
  untaken arm is never evaluated, and an arm may hold any value.
- A name the document language cannot fold this way is refused **by name**
  (`the rule language evaluates '<name>'; the document language does not fold
  it`), never reported as unknown.

## Collection builtins and lambdas

Evaluated **while lowering** — a document carries the array produced, never
the call. A lambda (`item => expr`, `(item, index) => expr`, `reduce`'s
`(running, item) => expr`) is an argument to one of these, or to a `function` or
template whose body calls it ([passing a function](../../../../docs/reference/dsl.md#passing-a-function));
a lambda read as a value is **PUCK042**, an unevaluable call is **PUCK041**.

| Builtin | Reads | Lambda |
|---|---|---|
| `range(start, end)` | two whole numbers, end never below start; end excluded | — |
| `length(value)` | array, object, or string | — |
| `scalars(text)` | a string | —; its Unicode scalar values in order, the numbers a `Text` input event carries, so a word a rule judges a character at a time is authored as the word |
| `concat(a, b, ...)` | any number of arrays/values | — |
| `map(array, lambda)` | an array | item, or item+index |
| `flatMap(array, lambda)` | an array | item, or item+index; an array result is spliced in, anything else is one item (the `reduce(array, [], (all, x) => concat(all, …))` fold without recopying) |
| `filter(array, lambda)` | an array | item, or item+index; kept when truthy |
| `reduce(array, seed, lambda)` | an array and a seed | running value + item |
| `distinct(array)` | an array | — |
| `sort(array[, lambda])` | an array | item, projecting the sort key |
| `groupBy(array, lambda)` | an array | item, or item+index, projecting the group key |
| `any` / `all` / `count(array[, lambda])` | an array | item, or item+index; truthy tests (`any`, `all` stop at the answer), `count` how many |
| `sum(array[, lambda])` | an array | optional projection; added as `+` adds, so numeric arrays add element-wise; 0 when empty |
| `scan(array[, lambda])` | an array | optional projection; the running totals, one more than the array: `scan([3, 4, 5])` is `[0, 3, 7, 12]` |
| `dot(a, b)` | two numeric arrays of one length | — |
| `contains(array, value)`, `indexOf(array, value or lambda)`, `find(array, lambda)` | an array | 1 or 0; the position or -1; the item or `null` |
| `zip(a, b, ...)`, `reverse(array)`, `slice(array, start, end)`, `join(array, separator)` | arrays | — ; `slice` clamps and counts a negative bound from the end |
| `minimum(array)`, `maximum(array)` | an array of numbers | — (two arguments are the scalar functions) |

`distinct` compares by value (structural hashing), keeping the first
occurrence. `sort` is stable and total over a mixed array: numbers order
before strings before booleans before everything else. `groupBy` yields an
object keyed by the lambda's result, in first-seen key order. A lambda
parameter shadows a same-named `let` for the length of one application. The
builtin names apply in compile-time value positions; a call that names an argument
(`all(predicates: [...])`) is a vocabulary arm's, never a list builtin. A call constructing a
declared document arm takes its meaning from that position: array `sort(...)`
and a world's `sort` transform coexist. Statement-position calls likewise
belong to their own vocabulary (a cartridge's `map` step is untouched).

The list folds take a lambda too and work in a rule as well as a value:

| Fold | Written out as |
|---|---|
| `sum(list, x => e)` | `e0 + e1 + …` (`0` when empty) |
| `count(list, x => p)` | the truths of `p` added (a comparison as written, else `p != 0`) |
| `any(list, x => p)` / `all(list, x => p)` | `p0 or p1 …` (`0`) / `p0 and p1 …` (`1`) |
| `minimum(list, x => e)` / `maximum(list, x => e)` | nested two-argument calls; an empty list is refused |
| `first(list, x => c, otherwise)` | `c0 ? x0 : (c1 ? x1 : … : otherwise)` |
| `first(list, x => c, x => v, otherwise)` | `c0 ? v0 : (c1 ? v1 : … : otherwise)` |

`let name = value in body` names a value for one expression (`let a = 1 in let b = a + 1 in a * b`); in a rule a
state-reading value read more than once is refused unless it is a plain read (write a rule `local`).

## Comparisons are 1 or 0

The rule language's conditional (`c ? a : b`, loosest and right-associative, and
the only spelling of a choice), its infix operators (`?? or and == != < <= > >= | ^ & << >> >>> + - * / %`),
and its prefix operators (`not`, `-` and `~`; there is no prefix `+`), member access, calls, arrays, objects, ranges (`a..b`),
colors (`#rrggbb[aa]`), unit-suffixed numbers. Both parsers read the infix
operators and their binding from `Puck.State.ExpressionOperators` (the
`Binding` column, left-associative), so a `let` and a rule group the
same text the same way; the range sits between the bitwise operators and
the shifts. `& | ^ << >> >>> ~` read whole numbers and fold through
`ExpressionArithmetic`; a zero divisor under `/` or `%` and a shift count
outside 0..63 are refused. Never add an operator or a precedence level to the
document parser alone: add the row to the table. Two
strings compare with `==` and `!=` only. A comparison yields `1`/`0`, never a
JSON boolean — the rule language has no
boolean either. `filter`'s lambda, a conditional's condition, and a `for`'s reads
all use the same truth test: a number is true when non-zero, a string when
non-empty, a present container is true, an absent value is false.

World gates use the same expression grammar. `not` binds below comparisons,
then `and`, then `or`; bitwise operators bind above comparisons. Zero and
absence are false. Logical operators yield Int 0/1; `and` and `or` skip an
unneeded right operand, including its faults. Kind suffixes are refused;
state and earlier locals supply kinds, and an unconstrained decimal literal
such as `1.0` selects Fixed. Expressions continue across newlines after an
operator or inside parentheses and brackets.

## Control flow, call gates, and compound assignment are cross-vocabulary

The core parses `if`/`else if`/`else`, `repeat`/`break`, call-form gates
(`key(left, held)`), and compound assignment (`+= -= *= /= %= &= |= ^= <<=
>>=`) for **every** vocabulary. Whether a given vocabulary's rule shape can
carry them is that vocabulary's own answer:

| Code | Refusal |
|---|---|
| PUCK037 | Control flow (`repeat`/`break`, or `if` in a vocabulary whose rule shape has nothing to lower it onto) in a rule shape that can't carry it. |
| PUCK038 | A cartridge-only `key(...)` gate in a world rule. |

The world vocabulary's rule body lowers `if`/`else if`/`else` to the state
engine's conditional effect (`ActionEffect.If`), reusing the `when` gate's own
expression lowering for the condition — see the [world transpiler
guide](../../../../src/Puck.World.Transpiler/README.md#rules). `repeat`/`break`
have nothing to lower onto there, so PUCK037 fires for them, naming the
rule's `forEach` as the alternative. Its effects carry `=` (`setState`) and
`+=` and `-=` (`addState`, with a negated operand for subtraction). Other
compound operators lower to `setState` over the corresponding expression.
A computed destination key is evaluated once at the effect, after preceding effects.
Cartridge rules support all three, `if`/`repeat`/`break` (`rom-forge` owns
that grammar).

## Compilation limits

One compilation admits at most 4,000,000 source characters, 1,000,000
elements per collection, 64 levels of source nesting or active evaluation, and
4,000,000 work units across evaluation, expansion, and output copies (checked
before bulk allocation; exceeding one is **PUCK047**). The nesting limit counts
evaluation within one binding (`DocumentEvaluationBudget.Detach`): a `let` or
template argument counts its own nesting from zero wherever it is first read, so
a chain of lets that read each other never adds to its reader's depth, and a
document compiles the same however deeply another imports it. The thread's stack
is guarded apart from the count, also as PUCK047. Both vocabulary
emitters accept a cancellation token. Objects compare independently of
property order; integer comparison, sorting, group keys, and integer functions
preserve values above 2^53.

## Grammar that bites: detail

The rest of the contracts [the skill](../SKILL.md#grammar-that-bites) lists, in
the order they appear there. Each is read when its construct is in play.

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
  ([one program, one row](../../rendering/references/authored-shading.md#one-program-one-row)).
  Refusals are `PUCK126`–`PUCK130`; ordinary
  recursion and invalid compile-time ranges retain the core's codes. See
  [the rendering contract](../../rendering/references/authored-shading.md).

- **Aliases lower to one name.** `sqrt`, `abs`, `sin`, `cos`, `asin`, `acos`, `atan`, `atan2`, `hypot`, `ceil` and `pow` are `ExpressionVocabulary.Aliases`,
  read as their canonical names by both languages, and a shade program reads either spelling too (`sine` is `sin`,
  `squareRoot` is `sqrt`; `WorldShadeLowering.Spellings` derives the table from the aliases, so none is retyped);
  `fract`/`frac` are the document's (`DocumentBuiltins.Canonical`). `min`/`max` stay the rule language's reductions:
  a document value spells them `minimum`/`maximum`, a shade program reads both. **One `function` serves a document
  value and a shade program** when it uses only words both read (the operators, `let … in`, `floor`, `round`, `sign`,
  `fraction`, `clamp`, `hypotenuse`, `logarithm`, `pi`, `.x` to `.w` and `v[0]` to `v[3]`); the words that differ are
  the stamp and the shade operations (shade only), the collection builtins, text, records and the integer family
  (document only), and `length`, which counts an array's elements and is a shade vector's norm
  ([the reference](../../../../docs/reference/dsl.md#one-function-a-value-and-a-shade-program)). A value that hides a
  function of its name (a template parameter, a `let`) is refused when called, naming both
  (`DocumentLowering.ValueCalledAsFunction`).

- **A fold over a compile-time list unrolls, in a value or a rule.** `sum`, `count`, `any`, `all`, `minimum`,
  `maximum` (`name(list, x => term)`) and `first` (`first(list, x => cond, otherwise)`,
  `first(list, x => cond, x => value, otherwise)`) over a list literal, a `let`, a parameter or a collection builtin
  are written out as the chain an author would paste (`ListFolds`, the one shape both languages build): a document
  value evaluates it step by step (`ListFolds.Fold` over `DocumentFoldSteps`, so no evaluation depth grows with the list),
  and a rule operand folds each step as it is written out. Arithmetic chains keep one running value and preserve
  the fault order of the written-out expression. A rule operand's body may read state (`OperandBinder.Expand`, after function inlining and
  before constant folding), so the lowered rule equals the hand-written one. The lambda marks the fold: `count(hand)`,
  `any(row, x -> …)`, `minimum(a, b)` and a gate's `all [...]` keep their meanings. An element stands as a binding of
  it is written (a number as a literal, a name or text as an atom), a record only through its members. Never paste a
  term per seat, pile or direction.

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
  ([testing a world](../../../../docs/authoring/testing-a-world.md#crossing-into-another-document)).
  `given`, `when` and `expect` each take a compile-time `for` (`for i in range(0, 12) { lakeAt[i] > 0.399 }` is twelve
  expectations), and a `test` stands inside a `template` a document calls, so worlds running one scenario share one set of
  claims (`worlds/debug/water-arc-claims.puck`). A block naming a document no reference of the world reaches is `PUCK105` in
  every compile (`puck compile`, `puck lint`, the language server), checked by
  the reference walk `puck test` stages with (`WorldCompileSession.ReachDocuments`).
  `puck lint <dir>` reports a library `let` or template no linted source reads.

- **Spellings that mean the same compile to one document.** The
  spelling-equivalence corpus
  (`tests/Puck.World.Transpiler.Tests/SpellingEquivalence/`) holds each pair; a
  new spelling lands with its pair, and a pair that fails is a compiler defect.
  Known and closed walls live in the
  [author walls log](../../../../docs/authoring/author-walls.md).
  Constant folding has one home, the rule compiler
  ([constant folding](../../../../docs/reference/state/expressions.md#constant-folding-and-faults)).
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
