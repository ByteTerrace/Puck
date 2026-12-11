# Reads and expressions

A rule needs answers before it can decide what to do. This article explains
how a rule reads state (a cell, the tick, a reduction, a table, a board) and how
it combines those reads in numeric expressions, from the infix text you write to
the value the evaluator produces, and includes the full function reference. It's
for authors writing rules in `.puck` and for host developers who compile or
evaluate expressions from C#.

## Follow a value from its source

An **operand** supplies one answer, such as a cell value, the current tick, or a
sum. An **expression** combines numeric answers. A rule's gate compares
expressions, and its locals and effects compute with them. Here's a rule from
the running card and board game:

```puck
rule "buy-card" {
  when coins >= 3 and $tick < deadline
  local price = minimum(coins, 3) + count(hand)
  local top = cards[zone(hand, last)] ?? 0
  coins = coins - price
  spent = spent + price + top
}
```

This fragment assumes Int slots `coins`, `deadline`, and `spent`, a keyed row
`cards` of card values, and an ordered pile `hand` over `cards`. It reads:

1. `coins` and `deadline`, two slot cells, and `$tick`, the completed-tick
   counter.
2. `count(hand)`, a reduction that counts the cards in the pile.
3. `cards[zone(hand, last)]`, the value of whichever card is last in the pile.
   `zone(hand, last)` is a dynamic key; when the pile is empty it names no
   cell, and `?? 0` supplies a fallback.
4. `price` and `top`, locals computed earlier in the same evaluation.

The following diagram shows the path from what you write to what the evaluator
reads.

```mermaid
flowchart LR
    Text["Infix text<br/>(.puck source)"] --> Program["ExpressionProgram<br/>(IR in the document)"]
    Program --> Compiler["Rule compiler<br/>(resolve, check kinds, fold)"]
    Compiler --> Tokens["Compiled tokens"]
    Reader["IStateReader<br/>(arena, tick)"] --> Evaluate["RuleExpressions<br/>(evaluate)"]
    Tokens --> Evaluate
    Evaluate --> Use["Gate, local,<br/>or effect value"]
```

Compilation resolves every name and checks every kind once, when the document
is installed. Evaluation asks the reader for live values at each firing. The same
compiled operand therefore reads the installed state or a candidate's changes
inside a journal scope, whichever the arena holds when it runs; see
[The state arena](arena.md).

## Choose the kind of read

Each read has a `.puck` spelling and the document spelling it lowers to. In the
world document, a plain row or cell name is a string, and every reserved channel
is an object with a `channel` and its `arguments`.

| `.puck` | Document | Reads |
|---|---|---|
| `coins` | `"coins"` | A slot's value. |
| `pieceCell[rook]` or `pieceCell.rook` | `name` and `key` | One keyed cell. |
| `$tick` | `{ "channel": "tick" }` | The completed simulation-tick counter. |
| `price` (a local's name) | `{ "channel": "local", "arguments": ["price"] }` | A value computed earlier in this evaluation. |
| `count(hand)`, `sum(row)`, `min(row)`, `max(row)` | `$reduce:count:hand` and so on | A reduction over a row's cells. See [Reductions](#reductions). |
| `count(units)` | `$reduce:count:units` | The number of live instances in a pool. |
| `reduce(arrangementRank, hand)` | `$reduce:arrangementRank:hand` | An ordered pile's order as one Lehmer rank. |
| `zone(hand, last)`, `zone(hand, first)` | `$zone:hand:last` | A dynamic key: the original key of the pile's endpoint member. |
| `history(recent, 0)` | `$history:recent:0` | A history ring by age; 0 is the newest push. |
| `table(moves, power)[move]` (`move` a local) | `$table:moves:power:$local:move` | A static table value. See [Tables](#tables). |
| `board(neighbour, board, E)[cell]` | `$board:neighbour:board:E` | A board query. See [Topologies and boards](topologies.md). |
| `match(line, board, E, distance)[cell]` | `$match:line:board:E:distance` | A pattern match. See [Patterns](patterns.md). |
| `phase(turn)` | `$phase:turn` | A phase row's generation. |
| `symmetry(ring, row)[key]` | `$symmetry:ring:row` | A symmetry-lattice node read through one of the lattice's maps. |
| `search(ply)` | `$search:ply` | The hypothetical search ply; 0 during live evaluation. |
| `piece.hp`, `units[0].hp` | `{ "binding": … }`, `{ "pool": … }` | A pool field through a binding or a static slot. See [Records, pools, and handles](records-and-pools.md). |

The `.puck` spellings follow one rule: a document channel `$name:a:b` is written
as the call `name(a, b)`. There are three refinements. A local is written by its
bare name, the four reductions take named options (`where:`, `atLeast:`,
`atMost:`), and `$tick`, which has no arguments, keeps its `$` spelling. Writing the
colon form in `.puck` is refused with diagnostic PUCK106, which names the call
spelling to use instead.

Puck.World adds host channels (body positions, line of sight, a music clock,
points along a `curves` row, and others) through the same mechanism. Those are
listed in [State in Puck.World](worlds.md). A channel's last argument may be an
expression of its own, as `history(recent, age + 1)` takes one; the curve reads
put their distance there, so `curvePoint(road, y, d)` lowers to
`$curvePoint:road:y:d` and reads the height `d` metres along the curve `road`. A rule can also select its row live from a
zone table with `$zones[index]`; see
[Serve several piles with one rule](rules.md#serve-several-piles-with-one-rule).

### Keys

A key names a cell inside a row. Inside brackets:

- A bare name is a literal key: `pieceCell[rook]`.
- A number is a numeric key: `board[9]`.
- A name indexed once more is an indirection, read live from that cell:
  `board[pieceCell[rook]]` is the board cell the rook stands on. The document
  spells it `$cell:pieceCell:rook`.
- A binding token reads the key bound for this evaluation: `$each` in a
  `forEach` rule, `$left` and `$right` in pairwise evaluation, and `$token` and
  `$previous` in a pattern's value expression.
- Any other expression computes the key: `board[(from + 1)]`. Its tokens run
  immediately before the operand that consumes the address; it uses no local slot.
- A local used as a key is written as the call `local(move)`, since a bare name
  in brackets is a literal key.

`row.key` is the same read as `row[key]` for a literal key. The dot form takes
a single dot on an unreserved, unquoted name. More than one dot, or a key
half that is itself reserved (`row.$each`), is a parse error that names the
fix. A dynamic key, a binding token, a local, or an expression needs brackets.
A reserved (`$`) name or a backquoted name never splits at a dot; its dotted
segments stay part of the name. A name containing characters an
[identifier](../dsl.md#names) can't hold, such as a hyphen or a non-ASCII
letter, is written in backquotes: `` `seat-1` ``. So is a row named like a
function or a fold (`` `count` ``), which a bare word would call. Backquotes
have no escape, so no name holds one and none is empty: a state row or cell
key refuses a backquote where it is declared, and an operand that would name
nothing is refused where it is built. Inside brackets nothing is reserved, so
`pieceCell[count]` is the literal key `count`.

The same dot also reads a pool field through a lexical binding (`piece.hp`).
One rule decides every dotted reference, however it is spelled: in an
expression, as a JSON `state` reference, or as a channel argument such as a
symmetry's `cell:` row. No row or cell name holds a dot, so the dot always joins
two names:
- when a pool binding with the first name is live where the reference is used,
  it reads that binding's field;
- otherwise it reads the cell of the declared state row with the first name.

A binding may not take a declared row's name, so the two readings never
compete. A dotted name that is neither is refused with both readings named.

A read of a cell the row doesn't declare is refused at compile time with
`RuleRefusal.StateCellUndeclared`, because an undeclared cell reads zero until
a write mints it, silently, and a misspelled key would read zero forever. A
read that states what an unheld cell means is exempt: the left side of `??` and
the operand of `isAbsent` ([Answer an absent read](#answer-an-absent-read)). So
`(open[0] ?? 0) == 1` compiles over a row keyed by body that declares no cell.
A row declares its authored cells, every cell of its topology, and
every key its token domain row declares, so a pile that starts empty still
answers `hand["c"]` when the pile's domain row declares `c`. A declared cell
that the row doesn't currently hold reads zero at run time, or absent where
`??` or `isAbsent` reads it. How each dynamic key resolves during an evaluation is described in
[Resolve a cell key](rules.md#resolve-a-cell-key).

### Channel objects in world JSON

A hand-written world document spells a reserved channel as an object:

```json
{ "channel": "reduce", "arguments": ["sum", "pieceCell", "where", "onBoard"] }
```

If present, `arguments` must be an array. Each element is a word (a string), a
number that fits `Decimal`, or an object whose only member is a `zone` or
`expression` holding an expression program. The reader refuses a
malformed shape, a number outside `Decimal`'s range, an unknown member, and a
plain string that spells a reserved channel; it never drops a field. Imported
fragments follow the same rules.

A pool field is `{ "binding": "piece", "field": "hp" }` for a lexical binding or
`{ "pool": "units", "slot": 0, "field": "hp" }` for a static slot.

## The expression pipeline

Every numeric expression in a world document, from a rule's gate to a pattern's
value expression, uses the same intermediate representation (IR): an
`ExpressionProgram`. Several types each handle one step along the way.

| Type | Project | Purpose |
|---|---|---|
| `ExpressionProgram`, `Instruction`, `Subprogram` | Puck.State | The postfix IR: instructions in evaluation order, plus the shared subprograms a fold or call indexes into. |
| `InstructionPayload` | Puck.State | What an instruction addresses beyond its operation: a constant, a state read, a board mask operation, a vector call, a fold, a call, or a call's argument. A closed union. |
| `ExpressionOp` | Puck.State | The operation code. |
| `ExpressionOperators`, `ExpressionOperator` | Puck.State | One row per operation: spelling, arity, kind signature, payload shape, and cost. The parser, compiler, constant folder, printer, and evaluator all read it. |
| `ExpressionSpelling` | Puck.State | Parses infix text to the IR and prints it back. It's syntax only; it doesn't evaluate. |
| `IdentifierSpelling` | Puck.State | The one identifier rule every Puck source language reads names by. See [Names](../dsl.md#names). |
| `ExpressionProgramJsonConverter` | Puck.State | Reads and writes the IR, the shape a world document holds. |
| `ExpressionSpellingJsonConverter` | Puck.State | Reads and writes a program as infix text, the shape a cartridge document holds. |
| `ExpressionVocabulary` | Puck.State | The named functions, projected from the operator table, which the `.puck` document language also reads. |
| `ExpressionArithmetic` | Puck.State | Evaluates Int and Q48.16 operations without per-operation allocation. |
| `RuleExpressions` | Puck.State.Rules | The evaluator that gates, locals, effect sources, and the constant folder all evaluate through, over each program's closure tree (`CompiledProgram`, `ProgramClosures`). |

Each operation has a single row in `ExpressionOperators`, so its spelling,
arity, and cost live in one place. Domain checks, such as division by zero,
remain in the evaluator. Evaluation allocates nothing once a program's tree is
built: values pass between nodes as return values, a call's arguments sit in
the calling node's frame, and an absence travels beside the value until a
consumer answers it. Each compiled token carries the step it lowers to and how
many values it consumes (`CompiledExpressionToken.Step`, `Consumes`), derived
from its operation and payload when the token is built; the tree builder reads
both, and a chain of binary operations becomes one node. A tree that would
recurse deeper than `ProgramClosures.MaxDepth` nodes, through every body it
reaches, faults (`Domain`) wherever it is evaluated, so no program's
evaluation outgrows a thread's stack.

An operand reads through the evaluation's `EvaluationFrame`, which asks the
host for its arena and clocks once per evaluation. A literal key of a fixed,
trait-free numeric row reads through a `CellReadPlan`, the slot
`StateArena.TryReadPlannedNumber` cached and checks against the row's
key-to-slot map on every read. A lattice or ring read through a computed
integer key reads the cell at that position (`StateArena.TryReadLiveNumberAt`)
rather than resolving the integer's spelling through the key table.

### The IR on the wire

A world document stores every expression as IR. An expression-valued member is an
object carrying `instructions`, each an object whose `op` names the operation
and whose other members are its payload, plus optional shared `subprograms`:

```json
{ "instructions": [ { "op": "Operand", "name": "coins" }, { "op": "Operand", "name": { "channel": "local", "arguments": ["price"] } }, { "op": "Subtract" } ] }
```

`puck compile` parses the infix text you write into this IR, and
`puck decompile` prints it back through `ExpressionSpelling`. Printing and
parsing again gives back the same program for everything the infix grammar can
spell. A cartridge document (`puck.cartridge.v1`) stores programs as infix
text instead, because its vocabulary is authored and read as text.

The ternary `? :` binds loosest, then `??`, `or`, `and`, `not`, equality,
relational comparison, `|`, `^`, `&`, shifts, `+` and `-`, then `*`,
`/`, and `%`, then the prefix `-` and `~`. Every level but the ternary's is the
`Binding` column of `ExpressionOperators`, which the document parser reads too. Literals are decimals (`12`, `0.25`) or
hexadecimal masks (`0xFF00`), and a leading minus folds into the literal. A
spelling is at most 16,384 characters and nests at most 256 levels deep. A run
of operators of one level (`a + b - c + …`) is one level however long it is.

> [!TIP]
> Bit operators bind above comparisons: `mask & 1 == 1` reads as
> `(mask & 1) == 1`. `not a == b` reads as `not (a == b)`.

`and`, `or`, and `not` convert numeric nonzero to true, and zero or absence to
false. They produce Int 0 or 1. `and` skips its right operand when the left is
false; `or` skips it when the left is true, including any fault in that operand.
These are the same expressions a `when`, `if`, or `expect` gate reads.

## Locals and their kinds

A `local` computes a value once per evaluation, in declaration order after any
`forEach` key is bound. It may read earlier locals. Declarations precede the
gate and effects. The evaluator reserves scratch for the compiled locals and
reuses it across firings. Computed keys evaluate where they are used.

In `.puck` you never write a local's kind; the compiler infers it, and a `: Int`
or `as Fixed` annotation is refused. Rows and earlier locals supply kinds.
An unconstrained integer literal selects Int; a decimal spelling such as
`1.0` selects Fixed. A literal can take its operation's numeric kind; state
values keep their own kind. A Fixed destination or operand propagates Fixed context through numeric
subexpressions before they run, so an Int quotient retains its fraction in that context.
Writes, field copies and function results use the same assignment check: Int widens by an exact 16-bit shift,
with overflow refused. Fixed requires explicit `toInt(value)` to become Int, truncating toward zero;
`toFixed(value)` explicitly requests widening. Either conversion preserves a value already in its result kind.

A local stores the expression's result kind. Comparisons, `sign`, and truth
operators produce Int while reading numeric operands in their own carriers.
Thus `1.5 == 1.5` and `sign(0.5)` bind the Int value 1. The operands of `and`
and `or` may have different numeric kinds.

A hand-written document may set `kind` on a local. The kind then becomes a
required result kind, which is how a destination that must be Fixed or Int
states it.

## Fold over a row

`all(row, x -> expr)`, `any`, `count`, and `sum` fold a row's cells in one pass.
The body becomes a subprogram of the enclosing program and runs once per cell,
with the cell in flight read by the binder's name:

```puck
local anyFar = any(pieceCell, c -> c > 3)
```

`all`, `any`, and `count` produce Int; `sum` produces the row's own kind and
requires the enclosing expression to compute in that kind. The folded row must
be Int or Fixed. A fold nests at most once, so one binder is in scope at a
time. The work sheet prices a fold as the row's capacity times its body's cost.
A fold whose body reads nothing but its binder is kept by the row's changes
instead of walked on every evaluation
([keep an aggregate](arena.md#keep-an-aggregate-over-a-row-by-its-changes)),
so that price is its worst case.

`argmin(row, x -> score)` and `argmax(row, x -> score)` choose a member: the
cell value whose score is least (or greatest), the first in the row's order on a
tie, in the row's own kind. A member whose score is absent is no candidate, and
a fold with no candidate is absent, so `argmin(…) ?? -1` names "none". The score
may be Int or Fixed.

Inside a fold over an Int row, the binder written bare in brackets keys another
row by the member: `x[i]` reads the cell of `x` whose key is the member `i`. So
a row of indices folds a whole table of records kept as rows keyed alike, and
one `argmin` finds the nearest point:

```puck
state {
  world {
    table points { "0" = 0, "1" = 1, "2" = 2 }
    table px { "0" = 1.0, "1" = 5.0, "2" = -3.0 }
    table pz { "0" = 0.0, "1" = 2.0, "2" = 1.0 }
    slot nearestX = 0.0
  }
}

rule "nearest" {
  local nearest = argmin(points, i -> (px[i] - 4) * (px[i] - 4) + pz[i] * pz[i]) ?? -1
  when nearest >= 0
  nearestX = px[nearest]
}
```

The document spells that key `$fold` (`RuleFacts.FoldMemberKey`). A key may
also be computed from the member: through another row (`worth[next[i]]`) or by
any expression (`worth[(i + 1) % 4]`). Its program runs in the body in front of
the read, as the bare member's one token does, and a program printed apart from
its fold spells the member `$fold`. A body that reads anything but its binder
is walked on every evaluation rather than kept by the row's changes, so it is
priced at the row's capacity times its cost.

`count(hand)` with no body is the reduction described in
[Reductions](#reductions); `count(hand, c -> c > 2)` is a fold.

### Weigh an arg fold over ticks

An `argmax` or `argmin` whose body is dear (a board query per member, over a
361-point board at a dozen tables) need not weigh every member in one tick.
`perTick: n` paces it: each firing weighs at most `n` members, and the answer
lands once the walk has weighed them all. A paced fold is the whole source of a
write into a cell of a `paced` table, with the value that lands when no member
scores:

```puck
state {
  world {
    table points capacity(auto) = map(range(0, 361), p => p)
    table choice capacity(12) paced = map(range(0, 12), t => -1)
  }
}

rule "think" {
  forEach: tables
  when thinking[$each] == 1
  choice[$each] = argmax(points, p -> worth(p), perTick: 8) ?? -1
}

rule "move" {
  forEach: tables
  when thinking[$each] == 1 and not isAbsent(choice[$each])
  play[$each] = choice[$each]
  thinking[$each] = 0
}
```

What a paced write does on each firing of its rule:

- **Not landed yet.** From the firing a walk begins until the firing it lands,
  the answer cell is unheld, so `isAbsent(choice[t])` reads "not landed yet" and
  `choice[t] ?? -1` answers it. The fallback after `??` is required, so a walk
  that met no scoring member still lands.
- **Landed.** The firing whose walk weighs the last member writes the best
  member (the first in the row's order on a tie, as the one-tick fold chooses),
  or the fallback when none scored.
- **Restart.** Every firing first stamps the fold's inputs as its binding reads
  them: the members' row, and every cell the body reads, a cell under a literal
  key or the binding's own key (`$each`, `$member`) by its value and any wider
  read by its row's content. A walk whose stamp differs from the one it began
  over begins again from the first member, so a landed answer is the one-tick
  fold's over the inputs as they stood through the whole walk. A walk restarted
  mid-sweep is as deterministic as any firing: the stamp is a function of the
  state alone.
- **Rest.** A landed answer whose inputs still stamp the same stands, and the
  firing does nothing. Once they move, the next firing unholds the answer and
  begins a walk. The rule's gate decides only when the walk advances: a closed
  gate pauses it, and a walk whose inputs did not move meanwhile resumes where
  it stood. A body that wants a walk discarded when something else changes reads
  that thing.

The walk's state lives in rows the catalog generates beside the paced table,
one a field (the next member position, whether a candidate was met, its score,
the member, the inputs' stamp), each keyed as the table is
(`StatePace`). They are arena state: they rewind with the firing's scope, hash
with the tick and travel in every checkpoint, and no host keeps a table of its
own. One binding owns one answer cell; two bindings writing the same cell
restart each other's walks.

A paced fold's body reads only state rules write, since the stamp must see
every input move: the tick, the search ply, a host fact or a row whose values
move with time is refused. `perTick` takes a whole number from 1, and is
refused on any fold but `argmin` and `argmax` and anywhere but the source of a
paced write. The one door is `PacedFoldEffect`, which the evaluator fires; the
work sheet prices one firing at what it runs: the stamp (a unit a cell, a
whole-row input at its capacity, the refold a moved row costs), `n` bodies, the
fallback, and a door for each of the six cells it writes, never the members'
row's capacity in bodies.

## Fold over a compile-time list

When a fold's first argument is a list the compiler knows (a list literal, a
`let` or template parameter holding a list, or a builtin such as `range(0, 4)`
or `map(...)`), the fold is written out at compile time: one term per element,
each the body with the element in place of the binder. The body may read any
state, so a fold over piles, seats or directions replaces the expression an
author would otherwise paste once per element:

```puck
freecellEmptyCells[$each] = sum(range(0, 4), k => count($"freecellPile{k}Of"[$each]) == 0)
shapeLegal = any([N, S, E, W], ray => match(chessRayEmpty, lastLegal, ray, cell)[move.to] == move.from)
local held = first(range(1, seats + 1), s => board(engaged, cells, s) == 1, 0)
```

| Fold | Written out as |
|---|---|
| `sum(list, x => e)` | `e0 + e1 + …`, or `0` for an empty list |
| `count(list, x => p)` | `p0 + p1 + …` over truth values: a comparison, `and`, `or` or `not` as written, anything else as `p != 0` |
| `any(list, x => p)` | `p0 or p1 or …`, or `0` |
| `all(list, x => p)` | `p0 and p1 and …`, or `1` |
| `minimum(list, x => e)`, `maximum(list, x => e)` | `minimum(minimum(e0, e1), e2)` and so on; an empty list is refused |
| `first(list, x => c, otherwise)` | `c0 ? x0 : (c1 ? x1 : … : otherwise)`, the first element whose condition holds |
| `first(list, x => c, x => v, otherwise)` | `c0 ? v0 : (c1 ? v1 : … : otherwise)` |

An element stands in the body as a binding of it is written: a number as its
literal, a name or text as that name, so `ray` above reads the direction `N`
and `$"freecellPile{k}Of"` names the pile. A record element is read through
its members (`chair[c.name] * c.side`), inside an interpolated name too
(`$"seat{c.side + 1}"[$each]`). The result is the expression written
out, so it is folded, priced and refused exactly as that expression is: the
lowered rule is identical to the hand-written one. The lambda is what makes a
call a list fold; `count(hand)` and `any(row, x -> x > 0)` over a row stay the
row folds above. The same calls evaluate in document values, where the body
reads only compile-time values.

## Name a value for one expression

`let name = value in body` names a value for the expression after `in`. Lets
chain, each reading the ones before it:

```puck
function loopGradient(keys, f) = let at = f * length(keys) in
let from = floor(at) in
let t = at - from in
loopItem(keys, from) * (1 - t) + loopItem(keys, from + 1) * t
```

In a document value the value is evaluated once. A value the compiler knows,
such as a constant or a list, binds as a fold's element does. In a rule, a value
that reads state and that the body reads once outside any fold is written in
place of the name. Any other keeps its binding, evaluated at its first read. One
that is a plain read, such as a local, a row or `row[$each]`, is written in place
unless a fold reads it, and one the rule's effects cannot move is placed by the
rule compiler exactly as a rule `local` holding that read is: in place, or in one
slot where that costs less, so the two spellings cost the same.

## Subprograms and calls

A rule operand can carry a large scalar function as a subprogram shared by its
call sites. Small functions and calls that specialize document data expand at
the call site. The document carries the body once, and each `Call` carries
initializers for its parameters. A parameter reads its initializer through the
same lexical binding as `let`, in the caller's scope, on its first read in each
numeric kind. A parameter the body skips adds no evaluation work.

A program can carry 64 callable subprograms (`RuleCapacity.MaxSubprograms`).
Lexical scopes and argument initializers have their own nesting bound. A call
can bind up to 16 arguments (`RuleExpressions.MaxArguments`). The rule compiler
refuses a call cycle and names the subprogram that closes it.
Sharing keeps a deep call chain small in the document, but its run time still
grows: a function that calls the level below twice doubles its work at each
level. To account for that, each body records how many tokens one call
evaluates. The compiler folds a constant subtree only when that count is small,
and the work sheet prices a chain at what it runs. Admission refuses
the rule when that count overflows.

Decompilation writes the function as a local lambda and prints each invocation
as a call. A `.puck` `derive` declaration is a compile-time substitution that
the document expands at each use.

## Answer an absent read

A read is **absent** when a dynamic key names no cell, such as the last card of
an empty pile or a table key the table doesn't carry. (`$previous` on a
pattern's first token is not absent: it reads the cell no row holds, which is
0.) A cell read written directly as the left side of `??` or as the operand of
`isAbsent` is also absent when its row doesn't hold the cell, so
`level[$each] ?? 1` reads 1 until a rule writes that body's cell, which is how a
row keyed by players states its resting value. Every other read takes an
unheld cell as 0. Two operations accept
an absent value:

- `isAbsent(operand)` produces 1 when the read is absent and 0 otherwise.
- `operand ?? fallback` evaluates the fallback only when the operand returns an absent value.

Truth operators convert absence to false: `not` of an absence is true, and
`and`/`or` use that conversion before short-circuiting. Other operations
consuming absence return `Outcome.Absent` from that program. Absence is a
value, never an arithmetic fault. At a comparison, both source programs run;
an absent left source cannot hide a fault in the right source
(`RuleEvaluation.Decide`). See W3 and W7 in
[the rule-fault examples](../../../worlds/debug/rule-faults-tests.puck).

## Constant folding and faults

After validating every token, the compiler evaluates each constant subexpression
once, using the same evaluator that runs at firing time. That includes calls on
literals, operations over a topology's fixed tables, and `not`, `and`, `or`,
`?:` and `??` over constants, each running only the operand it chooses, as it
does when the rule fires. Reads of live state,
fold members, and call arguments stay live, as do folds themselves. A subtree
longer than `RuleWorkBudget.MaxFoldSteps` (65,536 tokens) isn't folded; the work
sheet prices it instead.

An operation by its identity element leaves its live operand: `x + 0`, `0 + x`,
`x - 0`, `x * 1`, `1 * x`, `x / 1`, `x | 0`, `x ^ 0` and a shift or rotation by
0, where one is the raw value the operation's carrier encodes 1 as. Each of these
is exact on every value, so dropping it changes no result and keeps every fault
the operand has, and `x << 0` costs what `x` does.

A constant subexpression that fails keeps its failure if evaluation reaches it.
A choice evaluates its condition and then runs only the selected arm. For
example, `a != 0 ? 1 / a : 0` returns zero when `a` is zero. A skipped operand
contributes no state reads, absence, or faults. The work budget prices the
condition and the more expensive arm after folding.

This folder is the only one whose answer depends on a destination's kind: `5 / 2`
is 2 in an Int destination and 2.5 in a Fixed one, and an Int destination refuses
a Fixed value such as `0.5 + 0.5`. The `.puck` compiler substitutes a constant
before lowering only where no destination could read it otherwise
(`RuleCompiler.TryFoldContextFree`): a whole number its Int and Fixed readings
agree on, or the Fixed fold of arithmetic that is Fixed wherever it is read
(`4.5 * 1 + 0.05` is `4.55`, written as the shortest literal of its Q48.16 bits,
and a whole Fixed result as `toFixed(n)`). A source and a JSON document spelling
the same expression therefore compile to the same rule, and a constant costs what
its literal costs however it is spelled.

A value source that is a program (`CompiledValueSource.FromExpression`) is
canonical: a program the folder reduced to one constant is that literal, a lone
read in its own kind with no computed address is that read, and a rule local
bound to a constant reads as the constant. A constant spelling therefore costs
what its literal costs, and `compareValue(level, 6 / 2)` compiles and prices as
`compareState(level, 3)`. A lone read keeps a fact's semantics: a forever fact
compares as infinity and a copy of one skips, where a program computing with it
faults.

`Outcome` carries the answer as one of four `FaultCase` cases. Its default is
`Faulted` with `ExpressionFault.Domain`; a number is available only through
`Outcome.TryFinite`. `Fact` carries an outcome beside its cell kind, and
`Resolved<T>` carries an address resolution with `TryNamed` as its value access.

| Case | Meaning |
|---|---|
| `Finite` | A number in the carrier's encoding. |
| `Absent` | A dynamic address names nothing, or a table lacks the requested key. Each consumer answers absence where it occurs. |
| `Forever` | Positive infinity as a fact, which may be compared directly. Computing numerically with it returns `Faulted` with `ExpressionFault.Forever`. |
| `Faulted` | `ExpressionFault.Domain` for overflow, division by zero, an argument outside its domain, or an invalid stack result; `ExpressionFault.Forever` for numeric use of infinity. Faulting key, live-row-index, and ring-age arithmetic faults the read rather than producing absence. |

`ExpressionFault.Domain` and `ExpressionFault.Forever` describe faults, and a fault is a case of the answer: the
evaluator returns an `Outcome` (`RuleExpressions.Evaluate`), a nested call or
fold member's outcome is a value its caller combines, and a gate's verdict
(`RuleEvaluation.Decide`) is `Faulted` when any conjunct faulted. A rule's
judgement, a decision, a group trigger and a search step each read the outcome
or verdict in hand and decide nothing when it faulted. `Absent` is a value, not
a fault: each consumer answers it where it sits.

### One evaluator and resolved addresses

A program and a gate are never interpreted token by token. `CompiledProgram`
and `CompiledGate` hold the tokens every analysis reads, and lower them once,
at their first evaluation, to a tree of closures (`ProgramClosures`): each
token becomes the node that does its work, its operands become child nodes, an
operand's addresses and a comparison's kernel are resolved when the node is
built, and a gate's comparisons are leaves of the same tree. A program's tree
is kept per kind it is evaluated in; a call's body and a fold's member body
are the body program's own kept tree, shared by every site that reaches it.
`RuleExpressions.Evaluate` is the framed entry and `RuleEvaluation.Decide` the
gate's; `EvaluationFrame` names the reader and refuses a default frame at
runtime. Nested calls and folds return their own outcomes, so a successful
child cannot clear an outer fault. A fault ends the program before negation or
disjunction can recover it. Skipped short-circuit operands do not run. W8 in [the examples](../../../worlds/debug/rule-faults-tests.puck)
shows a nested success followed by a fault.

`IRuleOperand.Addresses` declares every address an operand reads.
`RuleExpressions.AppendFeeds` lowers computed keys, live-row indices and ring
ages into tokens before the operand; `RuleExpressions.ReadOperand` resolves
them and hands `IRuleOperand.Read` a span of `ResolvedKey` values. An address
that faults ends the read before the operand runs; one naming nothing reaches
the operand as unnamed. Operands evaluate no programs themselves. Computed
address tokens are priced once by `RuleWorkBudget.ExpressionCost`, including
the work a complex key actually runs. W2 and W3 exercise these read paths.
A pattern's per-token program uses the same evaluator through
`RuleExpressions.FoldWord`; see [Patterns](patterns.md#where-a-patterns-values-come-from).

`RuleExpressions.EvaluateDetached` is an entry to that same evaluator for
consumers outside a firing; its span form builds a tree for one evaluation of
tokens its caller rewrites (the constant folder, the bounds lowering). `OutcomeDetachedAllowlist` names the permitted files and
their fault handling: the constant folder leaves a non-finite subtree
unfolded, the bounds lowering (`RuleBounds`) answers unbounded for a program
with a non-finite assignment, a flock affinity counts failure and contributes
zero weight, and the browser refuses a non-finite read. Search scoring uses a framed evaluation
and returns its outcome to the search, rather than evaluating detached.
The [host reference](hosting.md#outcomes-analyzer) describes the build errors
that enforce these boundaries.

Arithmetic never wraps. Int addition, subtraction, and multiplication compute
the exact result and fail if it doesn't fit 64 bits. Int division truncates
toward zero. Fixed multiplication and division round the exact result once; see
[Deterministic numerics](../maths.md). A shift count must be 0 to 63.

## Function reference

Every function is defined over Int unless the table says otherwise. The names
are the exact spellings the parser accepts.

| Family | Functions | Kinds |
|---|---|---|
| Arithmetic | `+`, `-`, `*`, `/`, `%`, unary `-`, `minimum(a, b)`, `maximum(a, b)`, `clamp(value, min, max)`, `absolute(x)`, `floor(x)`, `ceiling(x)`, `round(x)`, `squareRoot(x)` | Int and Fixed |
| Sign and comparison | `sign(x)`; `==`, `!=`, `<`, `<=`, `>`, `>=` | Int or Fixed in, Int out |
| Selection | `condition ? whenTrue : whenFalse`, the one spelling, right-associative | An Int condition; arms of one kind |
| Absence | `isAbsent(operand)`, `operand ?? fallback` | See [Answer an absent read](#answer-an-absent-read) |
| Bits | `&`, `\|`, `^`, `~`, `<<`, `>>`, `>>>` (logical), `setBitCount`, `leadingZeroCount`, `trailingZeroCount`, `lowestSetBit`, `clearLowestSetBit`, `byteSwap`, `reverseBits`, `rotateLeft(value, count)`, `rotateRight(value, count)`, `parallelBitExtract(value, mask)`, `parallelBitDeposit(value, mask)`, `bitField(value, offset, width)`, `bitInsert(value, field, offset, width)` | Int |
| Periodic masks | `replicationMask(width)`, `repeatBits(pattern, width)` | Int |
| Board masks | `boardShift(mask, topology, direction)`, `boardRay(mask, topology, direction)`, `boardImage(mask, topology, element)`, `boardSlide(sliders, occupied, topology, direction)` | Int; topologies of at most 64 cells |
| Pairing | `pair(x, y)`, `pairX`, `pairY`, `pairSwap`, `pairMaximum`, `pairMinimum`, `pairSum`, `pairDifference`, `pairTranslate(p, delta)`, `pairScale(p, factor)` | Int |
| Morton order | `mortonIndex(x, y)`, `mortonX`, `mortonY` | Int |
| Hilbert order | `hilbertIndex(order, x, y)`, `hilbertX(order, index)`, `hilbertY(order, index)` | Int |
| Hex coordinates | `hexIndex(q, r)`, `hexQ`, `hexR`, `hexRadius`, `hexEuclideanSquared`, `hexDistance(a, b)`, `hexNeighbor(cell, direction)`, `hexRotate(cell, turns)`, `hexMirror`, `hexSwap`, `hexAdd`, `hexSubtract`, `hexMultiply`, `hexScale`, `hexTranslate(cell, dq, dr)` | Int |
| Square coordinates | `squareIndex(x, y)`, `squareX`, `squareY`, `squareRadius`, `squareLength`, `squareEuclideanSquared`, `squareDistance(a, b)`, `squareChebyshev(a, b)`, `squareNeighbor(cell, direction)`, `squareRotate(cell, turns)`, `squareMirror`, `squareSwap`, `squareAdd`, `squareSubtract`, `squareMultiply`, `squareScale`, `squareTranslate(cell, dx, dy)` | Int |
| Factors and cycles | `greatestCommonDivisor(a, b)`, `extendedGreatestCommonDivisor(a, b)`, `leastCommonMultiple(a, b)`, `simplestRatio(num, den, tolNum, tolDen)`, `floorDivide(a, b)`, `floorModulo(a, m)`, `floorDivideModulo(a, b)`, `divideRemainder(a, b)`, `cycleForward(a, b, m)`, `cycleDistance(a, b, m)` | Int |
| Display fractions | `simplestFraction(prob, tolerance)` | Fixed in, Int pair out |
| Powers and inverses | `power(base, exponent)` | Int and Fixed |
| Logarithms | `logarithm(value, base)` | Fixed |
| Modular powers and inverses | `modularPower(base, exponent, modulus)`, `modularInverse(value, modulus)` | Int |
| Sets and primes | `smallestMissing(mask)`, `isPrime(n)`, `primeAt(i)` | Int |
| Hashing | `hash(a, b, …)`, two or more arguments | Int |
| Combinations | `binomialCoefficient(n, k)`, `factorial(n)`, `subsetRank(n, mask)`, `subsetAt(n, k, rank)`, `subsetMember(n, k, rank, i)` | Int |
| Permutations | `arrangementRank(n, packed)`, `arrangementAt(n, rank)`, `arrangementMember(n, rank, i)` | Int |
| Layer sequences | `layer`, `layerOffset`, `layerStart`, `layerSize`, each `(indexOrLayer, start, step, seed)` | Int |
| Trigonometry | `sine(radians)`, `cosine(radians)`, `arcSine(x)`, `arcCosine(x)`, `arcTangent(x)`, `arcTangent2(y, x)` (radians), `hypotenuse(x, y)` | Fixed |
| Vectors | `dot`, `similarity`, `identical` | See [Vectors and embedding spaces](vectors.md) |

A **packed index** stores several coordinates or choices in one integer, which
is what the pairing, Morton, Hilbert, hex, square, and permutation families
produce and take apart. They expose operations from
[Deterministic numerics](../maths.md): the hex family works over
`HexagonalIndex` and the square family over `SquareIndex`.

These notes cover the details that affect results:

- `/` truncates toward zero and `%` keeps the sign of the dividend (a truncated
  remainder), while `floorDivide(a, b)` rounds toward negative infinity and
  `floorModulo(a, m)` is floored and takes the sign of `m`. Each pair satisfies
  its division identity for every sign: `a == b * (a / b) + a % b` and
  `a == b * floorDivide(a, b) + floorModulo(a, b)`. `cycleForward` and
  `cycleDistance` measure steps from `a` to `b` around a cycle of `m`.
- `floorDivideModulo(a, b)` and `divideRemainder(a, b)` return both halves of
  one division as a pair: `pairX` reads the quotient and `pairY` the modulo or
  remainder. Either fails when a half lies outside the pair's range.
- `power(base, exponent)` over Int squares and multiplies; a negative exponent
  fails, and so does a power that doesn't fit 64 bits. `power(0, 0)` is 1. Over
  Fixed it is the real power, any exponent of a positive base and a whole
  exponent of a negative one, rounded as `FixedQ4816.Pow` rounds; zero to a
  negative exponent and a negative base to a fraction fail. It is the geometric
  curve's one spelling: `start * power(end / start, t)` runs from `start` at
  `t = 0` to `end` at `t = 1`, multiplying by the same factor over every equal
  step of `t` (the standard's `sizeField`, `worlds/standard/size-field.puck`).
- `logarithm(value, base)` is the exponent `power` raises `base` to for
  `value`, so `logarithm(power(b, t), b)` is `t`. It takes a positive value and
  a positive base other than one, through `FixedQ4816.Log2`, and fails
  otherwise. It inverts the geometric curve: `t = logarithm(size / start, end /
  start)` (the standard's stair riser schedule, `stairStepHeight` in
  `worlds/standard/architecture.puck`).
- `modularPower(base, exponent, modulus)` reduces the base into `[0, modulus)`
  and forms every product in 128 bits, so it never overflows; the modulus must
  be positive and the exponent non-negative. `modularInverse(value, modulus)`
  answers in `[1, modulus)` by Pornin's binary extended GCD, which runs a fixed
  number of steps; it fails when the modulus is below 2 or `value` shares a
  factor with it.
- `extendedGreatestCommonDivisor(a, b)` returns the Bézout coefficients as the
  pair `(x, y)` with `a * x + b * y == greatestCommonDivisor(a, b)`, where `x`
  is the least-magnitude choice, in `[-|b|/2g, |b|/2g]`; the tie at `|b|/g = 2`
  takes `sign(a)` to minimize `|y|`. Read the divisor itself from
  `greatestCommonDivisor(a, b)`: rebuilding it as `a * pairX(p) + b * pairY(p)`
  overflows for large operands even when the divisor is small. An operand of
  −2^63 fails, as does a coefficient outside the pair's range.
- `simplestFraction(prob, tolerance)` (Fixed in, Int pair out) and
  `simplestRatio(num, den, tolNum, tolDen)` (Int in, Int pair out) find the
  least-denominator fraction within `±tolerance` via `Puck.Maths.SimplestRational`
  and pack `(numerator, denominator)` as a pair (`pairX` / `pairY`). Pair them
  with `odds(...)` or `bagOdds(...)` to display table odds such as `"1 in 6"`
  (`pairX` in `pairY`) or `"5 to 1"` (`pairY - pairX` to `pairX`). A zero
  tolerance returns the exact reduced fraction; a negative tolerance, a
  non-positive denominator, or a reduced component outside the pair range
  faults.
- `floor`, `ceiling`, and `round` are the identity on Int. On Fixed, `round`
  breaks ties to even, the same rule the document language uses.
- `squareRoot` takes the integer floor root on Int and a fixed root on Fixed; a
  negative argument fails.
- `squareRadius` and `squareChebyshev` use Chebyshev distance (the largest axis
  difference); `squareLength` and `squareDistance` use Manhattan distance (the
  sum of axis differences). Square neighbors are E, N, W, S, and square rotation
  turns by quarter turns.
- `smallestMissing(mask)` is the smallest non-negative integer whose bit is
  clear. `isPrime` is exact over the whole non-negative 64-bit range.
  `primeAt(i)` reads the first 256 primes, derived once. A next-prime or
  arbitrary n-th prime search belongs in a generator.
- `hash(a, b, …)` is a 64-bit hash of its arguments in order, the same on every
  machine: `hash(a, b)` folds both words into a `ProbeHash`, each word
  through SplitMix64's mixer (`InvertibleBitMix.Mix64`), and a
  longer call is the chain `hash(hash(a, b), c, …)`, one instruction per word
  after the first. Distinct tuples can share a hash, so use it as a key where a
  rare collision is acceptable, such as a [tally](data-model.md#tally) key.
- `factorial` accepts n up to 20. Subsets are bitmasks with n up to 64, ranked
  in colexicographic order, which compares subsets by their largest differing
  member; a five-card hand is one rank below `binomialCoefficient(52, 5)`.
  Arrangements hold n up to 16, packed four bits per position (position i in
  bits 4i through 4i+3), and rank by their lexicographic Lehmer code.
- A pair holds two signed components, each −1,518,500,249 to 1,518,500,249:
  each folds onto the naturals (0, −1, 1, −2, … become 0, 1, 2, 3, …) and the
  two folded values are paired by the alternating square-shell walk. Every
  pair operation reads and returns signed components; codes outside
  `0..9,223,372,030,926,249,000` fail. Morton components are at
  most 2^31 − 1, and a Hilbert `order` is 1 to 31.

An argument outside its domain, such as a negative index or a component beyond
its range, fails the expression with the `Domain` fault. Nothing wraps.

### Periodic bit masks

`replicationMask(width)` places one bit at the bottom of each block of `width`
bits. `repeatBits(pattern, width)` repeats a block across the 64-bit value.

| Expression | Result |
|---|---|
| `replicationMask(8)` | `0x0101010101010101` |
| `repeatBits(127, 8)` | `0x7F7F7F7F7F7F7F7F` |
| `repeatBits(3, 4)` | `0x3333333333333333` |
| `replicationMask(3)` | `0x9249249249249249` |
| `repeatBits(3, 3)` | `0xB6DB6DB6DB6DB6DB` |

Both take live arguments. The width may be any value from 1 through 64. A width
that does not divide 64 still starts a block at every multiple of the width, so
the last block is cut off at bit 63. The pattern must fit its block; anything
else fails the expression. A width of 64 repeats the whole word unchanged,
including negative bit patterns.

## Reductions

A **reduction** aggregates a row's cells into one value. `count(row)`,
`sum(row)`, `min(row)`, and `max(row)` are its `.puck` spellings; the document
channel is `$reduce:<op>:<row>`.

```puck
local onBoardTotal = sum(pieceCell, where: onBoard, atLeast: 0, atMost: 63)
```

This fragment assumes `onBoard`, a numeric row keyed like `pieceCell`. It sums
the cells of `pieceCell` whose key has a nonzero value in `onBoard` and whose
own value lies in 0..63. The document spells it
`$reduce:sum:pieceCell:where:onBoard:between:0:63`.

- `sum`, `min`, and `max` produce the row's kind; `count` always produces Int.
  An empty result is 0. `sum` saturates at the 64-bit limits.
- Every candidate is read live, so a row of advancing cells reduces over their
  current values.
- `where:` admits keys whose value in the filter row is nonzero. A key the
  filter row doesn't hold is excluded. The filter must be a keyed numeric row,
  and the reduced row must be keyed.
- `atLeast:` and `atMost:` (the document's `:between:<lower>:<upper>`) admit
  values in an inclusive range, written in the source row's units with the
  usual literal rounding. The bounds must be representable and ordered.
- Each filter may appear once, in either order, and both apply together.
- `count` of a pool (`count(units)`) counts live instances.
- `reduce(arrangementRank, hand)` ranks an ordered pile's order relative to its
  token domain, over k! for k tokens. It takes no filters, and reads -1 when the
  pile holds more than 20 tokens or a token its domain doesn't declare.
- `reduce(position, pile)[key]` reads one key's zero-based position among the
  row's cells in their order, or -1 when the row doesn't hold the key. It is the
  one reduction that takes a key, and the key is any row key (`[$each]`, a cell
  read as a key). A card's depth in a pile is its position, so a rule never
  matches a pattern from the card to the pile's end to count what stands before
  it. The document spells it `$reduce:position:<row>` with the key beside it.
  The arena derives a row's position view once per generation of the row, so
  every read after the first is one lookup; the work sheet prices a read at one
  work unit.

At run time, an unfiltered `count` reads the row's cell count directly, and
every other reduction visits the row's held cells once. The work sheet prices a
reduction at one work unit per cell of the row's capacity, or three when a range
filter is present (a read and two comparisons).

## Tables

A **table** is static lookup data outside simulation state. It's a separate
`puck.table.v1` document (`TableDocument`) of integer keys and values, and a
world references it with a `TableRow`: a name, a source path, and the SHA-256
hash that pins the document's canonical bytes.

```json
{
  "schema": "puck.table.v1",
  "kind": "int",
  "columns": ["power", "cost"],
  "entries": [
    { "key": 1, "values": [3, 2] },
    { "key": 2, "values": [5, 4] }
  ]
}
```

A table's `kind` is `int` or `fixed`. A single-value table gives each entry a
`value`; a column table declares `columns` and gives each entry `values`, one
per column. `TableCanonicalizer` validates the document (schema tag, kind,
distinct non-empty column names, at least one entry, unique keys, the right
value shape, and values representable in the kind), normalizes it by sorting
entries by key, and serializes the canonical bytes the hash is taken over.
`CompiledTable` is the loaded form: keys sorted ascending, one raw value column
per declared column, read by binary search.

A rule reads a single-value table as `table(name, key)` (`$table:<name>:<key>`)
and a column table as `table(name, column, key)`
(`$table:<name>:<column>:<key>`). The key is an integer literal, an indirection,
a binding token such as `$each`, or a local written in brackets:
`table(moves, power)[move]`. A literal key the table doesn't carry is
refused at compile time with `RuleRefusal.StateCellUndeclared`. A dynamic key
the table doesn't carry reads as absent, so `?? fallback` or `isAbsent` handles
it the way [Answer an absent read](#answer-an-absent-read) describes. A lookup
costs 2 plus the base-2 logarithm of the entry count.

Nothing writes a table, and it's never hashed into the tick or checkpointed.

## Literals

`NumericLiteral` converts an authored decimal to the Q48.16 fixed-point carrier.
Every constant, table value, and Fixed literal goes through this conversion, so
they all round the same way, and a literal outside the Q48.16 range is refused. An IR `Constant` holds the exact decimal; the compiler converts it to
the program's kind. `StateSpelling` renders a kind, a generator source, a cycle
output, or a value the way the author wrote it, so every refusal message quotes
the document's own spelling.

## Limitations

- An expression holds at most 64 subprograms, and a function takes at most 16
  arguments. The evaluator bounds actual call and expression nesting.
- Expressions compute in Int or Fixed. A `Bool` cell reads as Int 0 or 1, and a
  `Text` cell can't be read in an expression. Vectors reach expressions only
  through the vector functions.
- A row fold nests at most once. A compile-time list fold is expanded before
  building the program, and arithmetic folds run their expanded chains in order.
- Board mask functions and `board(mask, …)` handle topologies of at most 64
  cells, because an expression value is one 64-bit word.
- `primeAt` covers the first 256 primes; `factorial` stops at 20; subsets stop
  at 64 elements and arrangements at 16.
- Tables have integer keys and Int or Fixed values only.

## Key types

| Type | Project | Purpose |
|---|---|---|
| `StateChannelRef`, `ChannelCall`, `ChannelArgument` | Puck.State | A document's reference to a row, key, pool field, or reserved channel. |
| `RuleFacts` | Puck.State | The reserved channel prefixes (`$tick`, `$local:`, `$reduce:`, …). |
| `BoundKey`, `RuleBindingTokens` | Puck.State | The binding tokens `$each`, `$left`, `$right`, `$token`, `$previous`. |
| `StateReduceOp` | Puck.State | The reduction operations. |
| `NumericLiteral` | Puck.State | Converts authored decimals to Q48.16. |
| `StateSpelling` | Puck.State | Authored spellings for refusal messages. |
| `TableRow`, `TableDocument`, `TableEntryDocument`, `TableCanonicalizer` | Puck.State, Puck.State.Generators | A table reference and the table document with its validation. |
| `CompiledTable` | Puck.State.Generators | A loaded table read by binary search. |
| `RuleCapacity` | Puck.State | The token, subprogram, and local ceilings. |
| `ExpressionFault` | Puck.State | Why an expression failed. |

The pipeline types are listed in [The expression pipeline](#the-expression-pipeline).

## Next steps

- [Rules and firing](rules.md): how a gate, locals, and effects use these reads.
- [Patterns](patterns.md): match a row's values against a regular language.
- [Rule analysis, scheduling, and work budgets](analysis.md): how expressions are
  priced.

## See also

- [Topologies and boards](topologies.md)
- [Vectors and embedding spaces](vectors.md)
- [World schema: tables](../../../src/Puck.World.Schema/README.md)
