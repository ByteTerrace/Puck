# Puck DSL and document transpilation

For naming, declaration order and a runnable example, see [Writing `.puck` files](../../worlds/README.md).

The `.puck` authoring language's core, with no knowledge of any particular document schema. It turns source text
into a syntax tree, formats it, resolves its imports, and reports diagnostics against source spans. What the tree
means is defined by its document vocabulary: `Puck.World.Transpiler` is the one that lowers it to
`puck.world.definition.v1`.

The split exists so a vocabulary can be authored beside the document it describes. `Puck.World.Transpiler`
references `Puck.World.Schema`; `Puck.GamingBricks.Transpiler` references `Puck.GamingBricks.Forge`. Neither could
live in the other's package. A vocabulary is a peer of this project with its own compilation entry point: it owns its
own emitter and supplies `IDocumentVocabulary` for the two questions generic value lowering cannot answer.

## Structure

| Folder | Owns |
|---|---|
| `Ast/` | The syntax tree: documents, blocks, properties, expressions, rules, predicates, effect statements. |
| `Parsing/` | `PuckParser` (partial, over Parlot): the document reader, its operand scanner, its expression gates and rule-body readers. |
| `Diagnostics/` | `Diagnostic`/`DiagnosticBag`/`SourceSpan`/`SourceMap` and the `PUCK…` code constants. |
| `Formatting/` | `PuckPrinter`: the one formatter, printing a parsed tree back as source. |
| `Lowering/` | `DocumentLowering` (values, arithmetic, indexing, `for`/template expansion), `DocumentScope`, `DocumentValueComparer`, `DocumentDimensions` (the compile-time dimension check), and `DocumentScalars`/`DocumentBuiltins`—the scalar and collection function vocabulary. |
| `Modules/` | `ModuleResolver`: `import` resolution and alias composition; `CompileInputs`: the files and probes a compile read. |
| `Editing/` | `LspJson`: the Language Server Protocol items, positions and ranges the editor services answer with. |
| `Rewriting/` | `PuckSyntaxRewriter` and `PuckMigration`: a named rewrite over the tree, and what it declares it reshapes. |
| `Units/` | `UnitDimension`, `PhysicalDimension` and `UnitConversion`: what each unit suffix and compound measures and is worth. |
| (root) | `CompilationResult<T>`. |

## Names

Every Puck source language reads a name by one rule, `Puck.State.IdentifierSpelling`: the document grammar, the
expression spelling a rule runs, and the pattern, cell-set and state spellings.

- An **identifier** opens with an ASCII letter or `_` and continues with ASCII letters, digits and `_`:
  `pieceCell`, `_scratch`, `row2`.
- A **name** is an identifier, optionally opened by `$`, the sigil for an engine-reserved name: `$value`, `$each`,
  `$tick`, `$replace`. The `$` stands only at the front. `a$b` is not one name, and `$"…"` is an interpolated
  string, not a name.

A name outside the rule is still writable: the document grammar quotes it as a string (`"seat-1": 1`,
`rule "raw named" { }`), and the expression spelling puts it in backquotes (`` `seat-1` ``). A non-ASCII name,
such as `"größe"`, is written the same way. Every formatter and decompiler prints a name bare exactly when that
bare spelling reads back as the same name and the position doesn't reserve it. Otherwise it quotes the name. In
the document grammar that decision is `PuckPrinter.PrintName`, and for a property `PuckPrinter.PrintPropertyName`.
In the expression spelling it is `ExpressionSpelling.PrintName`, which also backquotes a name that would read as a
number, a unit-bearing literal or a dotted read of another row.
Rule locals use that same spelling in declarations and expressions. For example,
`` local `move-total` = moves + 1 `` declares the local read as `` `move-total` ``.
The formatter keeps a block's leading word quoted when the source quoted it, because in a rule body `"for" { }` is
a member named `for`, while `for` bare opens a loop.

What a position reserves is layered on top of the rule and never changes its characters. Keywords are
contextual: in the document, a plain block and an object, `name:`, `name {` and `name [` are members whatever the
name spells, so `template: "{state.title}"` and `when ["Grounded"]` take no quotes. A construct body (a rule,
scope, decision, option, test, workflow or effect body) reserves the keywords its reader takes there (`when`,
`local`, `score`, `for`). Other positions reserve a call name in an expression (`count`, `dot`), a pattern's
reserved words (`any`, `empty`, `except`, `none`), and the dotted path and `$name:segment` continuations the
expression spelling reads. Such a name prints quoted in that position, and bare elsewhere.

### Generated names

Some names are written by Puck rather than by an author: a `stabilize` group's member rules, the rows and rules
a `test` block adds, a pool's backing rows, a door's return arch, and every name a module instance used under an
alias declares. Each one is spelled with a character no
author-written name may carry, so it reads as machinery wherever it is printed and can never equal a name an
author wrote. `Puck.State.GeneratedName` holds the rule, and every minting site uses it.

| Where the name lives | Parts joined by | Examples |
|---|---|---|
| Inside a document: a row, a cell key, a rule, a rule group, a placement, a prototype | `$` | `turn$east`, `expect$1`, `expect$1$fixed`, `$pool$pieces$live`, `ground$floor`, `return$hub$arch`, `left$score` |
| A file or directory: a generated test world, an instance the engine starts | `~` | `rulepush~push-block`, `rulepush~visit~hedges`, `dungeon~0` |

The `$` is the sigil the identifier rule keeps to the front of a name, so a generated document name is never an
identifier and never reads bare. At the front, `$` still opens a reserved word or channel (`$value`, `$tick`,
`$cell:`). A file-backed name uses `~` instead because a shell expands `$` inside a path, while `~` is inert
in every shell, in a URL, and in a file name.

An author never writes either form, bare or quoted, but for the instance token below. A declared name carrying `$` anywhere past its first
character, or `~` anywhere, is refused with PUCK113, and so is a declared world name or a source file name
carrying `~`. A world document is what the compiler writes, so its JSON admits `$`-joined names in the positions
the compiler fills. The compiler never writes `~` into a document name, so the loader refuses a document whose
row, key, rule, placement, destination or other declared name carries one, naming it.

A module instance's names are the one generated form a source reads back by name. `use counter as left()`
declares the module's row `score` as `left$score`, and the source that uses it writes `left.score` wherever a
name stands: an operand, an assignment target, a module argument, a re-export (`export left.score`), a border
endpoint (`west.left.floor.east`). A nested instance reads through each alias, so `box.child.score` is
`box$child$score`. The alias resolves from the `use` lines of the scope and its modules' bodies, so a reference
reads the same written before its `use` as after it. A JSON document and the console write the document spelling
(`world.state left$score`). A cell key is local to its row and keeps its spelling, except a key that spells the id of
an inhabited placement the instance declares: a placement roster's key names that placement (`placement:$each`,
`physics(quiescent, <row>)`), so it is qualified with it (`left$piece0`) in the rows' declared cells and at every key
read alike, and the instance's roster still names its own bodies (`WorldModuleNamespace`;
`worlds/debug/labs/board-games-stress.puck` stands twelve chess tables this way). A document that imports another under an alias (`imports: [{"as": "dive", ...}]`)
restates or reads that import's names in the same spelling (`dive$diveCourt`); the compiler admits a declaration
headed by one of the document's own import aliases, and the decompiler prints those names as written.

The instance token `$instance` is the one generated spelling an author writes, and only in a `placements`
section's names and in a prototype's paints: it stands where an instance's ordinal reads in one definition a
world stands many times ([the decision](../decisions/engine-design.md#a-repeated-place-is-instanced-not-stamped)).
A placement carrying `instances` (one frame each: `position`, `yawDegrees`, `parent`) is an instanced row, and a
row whose id spells `$instance` and whose `parent` or `attach` placement names one, or another such row, is its
member; the load writes one row an instance, every `$instance` any string or map key of the row spells (a literal
text included) read as the ordinal, and the row's `instance` records it. A name spelling the token must read as an
author's name once it does (`a$b$instance` is refused as `a$b0` would be), and the load refuses an instanced row with
no frame and placements standing more than `WorldPlacementInstances.MaxStoodRows` rows. A prototype's palette paint
colour, ink cell or text template may spell it too (a whole key, `state.gameStationTitle.$instance`, or a family
member's index ending a row name, `state.goStoneCodeOf$instance.17`), and reads the instance of the still placement
wearing it; a look or an attachment, which stands for no instance, may not. In a key position the token is written
bare (`key: $instance`), or computed (`key: $"{index}"` with `index` the text `"$instance"`).

```puck
placements {
  placement "table$instance" {
    prototype: "table"
    position [0, 0, 0]
    instances [{ position [0, 0, 0] }, { position [3, 0, 0], yawDegrees: 90 }]
  }
  placement "board$instance" {
    prototype: "blank"
    parent: "table$instance"
    position [0, 1, 0]
    respond [{ when: state(state: shown, key: $instance, comparison: Equal, value: 1), prototypeId: "board" }]
  }
}
```

When a document name reaches a directory, its `$` is spelled `~`: the instance a generated link destination
`link$west` starts is named for `link~west`. Because no document name carries `~`, that spelling keeps every two
names apart.

Decompiling reads a joined rule or group name back as the `rules` scopes that generated it, so decompiling such a
document and compiling the source gives the same document. Every other generated name is refused by name rather
than printed as an authored one: a `ground` block, a `test`, a composition's `border` and `door`, and an aliased
module instance are written in source alone, and a save leaves them as written and refuses an edit to the rows they
generate. `GeneratedNameReversalLawTests` holds every minting site to this, one row per site, and fails when a
minting call appears that no row covers.

The classes are ASCII by design. A rule built on the runtime's Unicode letter tables would change which names
print bare whenever the runtime's Unicode version changed. It would also let two names that look identical be
different text, for example composed and decomposed accents or a Cyrillic `а` for a Latin `a`.

### A binding that holds text, in a rule

A rule reads a compile-time binding (a `let`, a template parameter, a loop variable, or a member of a record or
list one holds) by the value it holds. A number is that number. Text is either the name of a row or plain text, and
where it stands decides which:

- Compared by `==` or `!=` with a text literal, it is its text, and the comparison is decided at compile time. Inside
  `template choose(mode)`, `if mode == "counted" { … } else { … }` called with `mode: "sealed"` keeps only the `else`
  branch, and `when stock != "public" and …` keeps only the rest of the gate. A row that happens to be named `sealed`
  changes nothing.
- Written to a `Text` row, it is its text (`label[$each] = mode` writes `sealed`). Written to a numeric row, it names
  the row read.
- Everywhere else it names the row its text spells: a bare read (`site == 1` reads the row whose name `site`
  holds), the row an index, a fold or an effect addresses (`pile[$each]`, `count(pile)`, `remove pile[k]`), and a
  comparison with a number or with another binding.

An interpolated string in a comparison is a computed name, never text, so `$"{mood}" == "calm"` compares the `Text`
row whose name `mood` holds with `calm`. The rows a world declares never decide the reading: a template's rows have
computed names and are known only once the whole world has lowered, so a rule that asked which rows exist would read
differently if its calls were reordered.

## Row declarations: `table`/`slot`/`pile`/`grid`

```puck
table name [family] [: Type] [modifier(...)]* { key = value [modifier(...)]* ... }
table name [family] [: Type] [modifier(...)]* = array-or-object
slot name [family] [: Type] [= value] [modifier(...)]*
pile name [family] of tokenRow [modifier(...)]* { token ... }
grid name [family] [: Type] [modifier(...)]* [{ key = value ... }]
```

`name` is a bare identifier or an interpolation (`$"pile{z}Of"`), and `[family]` is a family bracket (`[count]`,
`[0, 2..12]`) with an optional `as index` binding each member's family index for its modifiers, cells and value.
A cell body holds `key = value` entries, a computed key (`$"{s}-held" = 1`, `[expression] = value`), and the
compile-time `let`, `for` and `if` that produce more entries:

```puck
template solitaireState(stations) {
  let count = length(stations)

  for z in range(2, 9) {
    pile $"klondikeDown{z}Of"[count] of cardDeck capacity(z - 1)
  }
  table solitaireMarkerOf[count] as s capacity(2) {
    $"{stations[s].id}-cursor" = 0
    $"{stations[s].id}-held" = 1
  }
  table solitaireDealt capacity(52 * count) {
    for station in stations {
      for k in range(0, 52) {
        $"{station.id}-card{k}" = -1
      }
    }
  }
}
```

Inside a template, a declaration whose bare name is one of the template's text bindings takes that value, as a
block's name does, so `template seatCells(name) { table name capacity(4) }` called twice declares two rows. A table's
`= value` is an array, keyed `0`, `1`, ... in order, or an object, keyed by its members (`table prices = { apple: 2 }`);
anything else is PUCK053.

`Ast/StateDeclarationNodes.cs` and `Parsing/PuckParser.StateDeclarations.cs` parse this shape for every vocabulary:
a declared name (written out or computed), an optional `: Type` naming the cell kind or enum, an optional row
reference (`pile`'s `of tokenRow`, which can be interpolated), zero or more `name(args)` modifier calls,
and an optional `{ }` body — `key = value` cell entries with their own modifiers (`table`/`grid`), or bare `token`
entries (`pile`). The core assigns no meaning to a reference, a modifier's name, or where a declaration is
legal; it is a syntax shape only, so a second document vocabulary with its own row-shaped concept could reuse it
without touching this project. `Puck.World.Transpiler` is `puck.world.definition.v1`'s vocabulary for it today —
see its [README](../../src/Puck.World.Transpiler/README.md#state-declarations) for `state.world`'s exact lowering,
defaults, and refusals.

A member has one spelling wherever it stands: a call's argument, an object literal's property, a block's
property line. Lowering carries a position — the vocabulary's own token for the shape a value fills
(`IDocumentVocabulary.CallContext`, `MemberContext`) — and asks the vocabulary what the member there holds
(`ClassifyMember`): a name, a cell key, a value expression or a word of a closed vocabulary is written bare, and
free text is a string literal. A plain string literal where a member is bare is PUCK110 and a bare word where
one is text is PUCK111. An interpolated string computes one name, one key, one number or text, and never an
expression: it is a name's, a key's or a text member's whole value, and inside a bare expression or key it is an
atom the operand grammar reads as the one token it computes. The key of an assignment's target takes the same
atom, so a template writes `stones[$"{colour}"] += 1` and the target is the key the atom computes, exactly as the
same key read on the right. An atom that computes the name of one of the rule's locals reads that local, as the
same name written bare does, so a loop's `local $"fit{t}"` is read back as `$"fit{t}"`; any other computed name
reads the row of that name. An expression written as an interpolated string is PUCK112.

Operands carry parsed `OperandExpressionNode.Syntax` trees. The source parser uses the state expression
parser's lexer, precedence and nesting bounds, with unresolved names and interpolation atoms represented as
nodes. Sugar assignments, comparisons, locals, scores, derives and pattern values take this path. A block
member parsed by the compile-time grammar is converted structurally when the vocabulary classifies it;
lowering does not print and reparse that AST or rewrite identifiers in source text.

Binding distinguishes expression names, row names, literal keys and quoted names. An interpolation atom is
resolved once, so its value cannot inject an operator or become another compile-time binding. Parentheses in
key position remain significant: `row.key` names a literal key, while `row[key]` evaluates the lexical value
`key`. An unknown bare word is an error. `row["key"]` spells a string key. Read a local by its name, in a
value, inside brackets and in a call's key argument alike (`transfer(…, key: card)` keys by a local `card`); only
a position that names a row reads a bare name as the row. `local(name)`, the `row[(key)]` wrapper and
`row[slot[$value]]` are retired. Functions are recognized only
in call position, so a local named `sign` reads as `sign`, while `sign(value)` calls the function.
Family folds retain their runtime subprograms. Embedded vector literals resolve in the instruction program,
including its subprograms. A vocabulary that classifies nothing leaves values to the compile-time grammar.
The world vocabulary's [README](../../src/Puck.World.Transpiler/README.md) describes its member positions.

For world state, `: Kind` (`Int`, `Fixed`, `Bool`, `Text`, `Vector`) or `: Enum` is always allowed in a declaration
header (`table speeds: Fixed { walk = 2 }`, `slot status: Text = ""`, `table name: kind` when `kind` is a template
parameter); `table speeds: Fixed { walk = 2 }` and `table speeds { walk = toFixed(2) }` declare the same row.
Format and decompile use the header annotation for this spelling. Whole numbers widen exactly to `Fixed`.
An `Int` annotation with a `Fixed` value requires an explicit `toInt(...)` on the value.
Without an annotation or conversion, the row kind comes from its values and bindings, `space(...)`, and fractional
bounds or advances. A Fixed cell written inside a loop keeps the kind when the loop produces no cells.
Every authored `StateRow` and `StateCell` member has a declaration modifier in `WorldConstructs` — flags (`evicts`,
`ruleOwned`, `gatesDrive`, `cellVisibility`, written bare or with a boolean expression), references (`space`,
`embeds`, `phaseOf`, `valuesFrom`, `witness`), ranges (`bounds`), rates (`advance(perSecond: …)` or exact
`advance(perSecondNumerator: …, perSecondDenominator: …)`; every spelling of a rate, an `advance { … }` block
included, compiles to the fraction in lowest terms), and structured traits (`domain`, `dynamics`, `cycle`,
`draw`, `field`, `visibility`, `knowledge`, `phase`, `inverse`, `verdict`, `follows`; and `dynamics`, `cycle`,
`visibility`, `observation`, `behavior` on cells) — so authored sources write declarations rather than `row { }`,
and `WorldDecompiler` prints every representable row back as sugar.
The word after `:` can also name an enum. `slot left: Element = Air` is an `Int` row whose cells are `Element`'s members,
and every enum a world document declares reaches its `state.enums`. A document reads the enums carried by its
composed document imports, and the enums its library imports hand it, before it lowers its own declarations and
rules. Put shared enums at the top level of a library, beside the templates that name them, and import the library
wherever its types and members are used: a library hands its enums to its importers as it hands them its templates,
through any chain of library imports and under any alias. For example, an importer of a library that declares `Element`
can write `slot left: Element = Element.Air`, and the importing world carries the runtime definition in `state.enums`.
An enum declared in a document's `state` block travels to the documents that compose it in the same way. A row or a record field naming an enum the composed world's `state.enums` does not hold is PUCK119, drawn
once by the validation of the composed world at the line that names it, and `table cards: Card` naming a record is
PUCK107, since a table of records is a `pool`. Every refusal the validation of a composed world draws lands on the
source's own line: the validator's path indexes the composed document, where an import's rows come first, and it is traced back into the source's own document before it is read against the source map.

A few invariants hold across every declaration form the world vocabulary lowers:

- **One declaration produces one row, or one per family member.** A family's members are its only extra rows,
  named `<name><index>` or as its member list names them; the transpiler invents no other state name and never
  changes a grant or a binding.
- **Declarations are accepted only under `state.world`.** `state.body` and `state.identity` hold a different
  record, `ActionStateSlot`, and take no declaration syntax.
- **A declaration does not imply storage scope.** A `table player { }` declares one world row, not
  per-player storage.
- **One trait has one spelling.** Accumulation is `advance`, with the sign carrying direction; there is no
  separate `regen` and `decay`.
- **Dot access names a literal key.** `row.key` reads the same cell as `row["key"]`. Row and
  cell names themselves forbid dots, so the HUD binding `state.<row>.<key>` stays unambiguous.
- **Equivalence is classified per form.** A concise declaration must compile byte-identically to its explicit
  JSON equivalent. Dot access keeps the authored operand text, so it is judged by semantic equivalence instead:
  identical tokens and identical compiled rule facts against the bracket spelling.

Records and pools use `record Name { field: Kind ... }` and
`pool name of Name capacity(n)`. Field bounds spell a range as
`bounds([lo]..[hi], overflow: Refuse|Saturate)`; an omitted end is open
(`bounds(0..)`, `bounds(..10)`) and `overflow` is optional; Vector fields
name their embedding space with `space(name)`. A rule can visit a stable
snapshot of live handles with `rule name for each x in pool { ... }`, read its
size with `count(pool)`, claim with `claim pool as x { ... }`, and release with
`release x`. A binding's `x.field` access is lexical and generation checked.
Binding names must not collide with state row names, because `x[key]` would
otherwise have two meanings.

A record field is `name: Kind` with an optional `= default` and the modifiers
`bounds(...)` (with its `overflow`), `space(name)` and `advance(perSecond: n)`.
A field typed with an enum's name (`element: Element = Air`) is an `Int` field
carrying that enum. `WorldDocumentEmitter.LowerRecordDeclaration` lowers each of these into the
field, and any other modifier on a field is refused by name.

### Vector spaces, `embeds(...)`, and vector literals

The state section supports declared embedding spaces and vector rows. Run `puck embed lock <path>` on a source like this
one before compiling it: every text of a `space(...)` row or slot, of an `embeds(...)` table and inside `embed(...)`
needs a locked vector, and a compile without them refuses each text with PUCK079.

```puck
state {
    spaces {
        space lore { model: "puck-fixture" revision: "1" dimensions: 256 }
    }
    world {
        table events space(lore) {
            ambush = "Bandits ambushed the caravan on the north road"
        }
        table lines embeds(lineVectors) {
            warn = "Stay close to the wagons tonight."
        }
        slot situation space(lore) = "Travellers approach the gate at dusk"
    }
}
```

- **`spaces` block**: declares one or more named vector embedding spaces with `model`, `revision`, and `dimensions`.
- **`Vector` kind** can be written as `: Vector` or inferred from a `space(...)` modifier. It holds unit-normalized signed 8-bit vectors. See [world vocabulary](world-vocabulary.md).
- **`embeds(vectorRow)` modifier**: links a `Text` table (inferred from its own string cell values) to an auto-generated or explicitly paired `Vector` table, automatically embedding each text entry into vector state.
- **Embedding literals**: `embed("text")` produces a vector operand inside rule gates and effects, resolved during transpilation against the companion `.embeddings.json` lock file produced by `puck embed`.

## `for`, over a sequence known at compile time

```puck
for i in range(0, 12) {
    shape Superellipsoid $"braid-0-{i}" {
        parent: braid0Parent[i]
        position: braid0Position[i]
        rotation: braid0Rotation[i]
    }
}
```

`for (name, i) in [...]` also binds the element's ordinal:

```puck
for (leg, i) in ["front-left", "front-right", "rear-left", "rear-right"] {
    shape Cylinder $"leg-{leg}" {
        id: 40 + i
    }
}
```

A `for` is a document-only construct—`DocumentLowering.ExpandFor` runs it while lowering and emits its body once
per element, in place; the document carries the statements it produced and never the loop. `Item` and `Index` are
bound as locals for the length of one iteration and are gone once it ends, so they never leak into what follows the
loop and never collide with a `let` constant of the same name declared outside it. A `for` walks an array or a string
known at compile time (PUCK044). String items are one Unicode scalar value each, with zero-based ordinals.
A cartridge rule's `repeat` runs at play time with a compile-time count in 1..255.

A `for` body may bind `let`s, which hold for the rest of one iteration:

```puck
for k in range(0, bulbCount) {
  let t = firTier(k, tiers)
  shape Superellipsoid $"bulb-{k}" {
    position: polarPoint(firRim(t, tiers) * spread, 360 * firSpreadU(k), firBase(t, tiers) * height)
  }
}
```

A field assigned in a loop would be written once an iteration and keep only the last, so a `for` body refuses a
plain property (PUCK046). A member whose name is computed, `$"…": value` or `[expression]: value` as a table body's
cell key is, names a different member each iteration, so a loop builds a keyed map, each name taken once a block
(PUCK125):

```puck
variants {
  row: "cards"
  map {
    for k in range(0, 52) {
      $"{k}": cardFaces[k]
    }
  }
}
```

## `if`, a conditional row

`if cond { … }`, with an optional `else { … }` or `else if …`, stands wherever a `for` does in document or section
position. The rows of the branch the condition selects are emitted in place, and the other branch is never lowered,
so a row written or left out is one `if`, never `for k in range(0, cond ? 1 : 0)`. Zero and absence are false. A
branch may bind `let`s, and since it is written once, unlike a `for` body it may hold field assignments, so one
member of a row can be conditional:

```puck
shape Prism $"{half}-{row[0]}" {
  profile: row[7]
  if row[8] != 0 {
    rounding: courtRowRound(row)
  }
}
```

`DocumentLowering.ExpandBody` is the one expansion pipeline every section and construct body (`views`, `state`,
`state.world`, `spaces`, `placements`, `prototypes`, `rules`, `stabilize`, `decision`, `option`, `rule`) runs for
`let`, `if`, `for`, and direct or indirect template invocations; any statement a construct's dispatcher does not handle
is refused (`PUCK036` or `PUCK136`), never silently dropped. Construct headers (`enum`, `record`, `pool`, `pairPool`,
`rules`, `stabilize`, `workflow`, `step`, `option`) also admit interpolated names (`$"..."`).

Inside a rule body, `if` is decided by what its condition reads, with no extra keyword. Its branches accept every
rule-body statement: `local`, `when`, effects, `for`, nested `if`, and spliced rule templates. When the condition
depends only on compile-time names and values (`let` bindings, template parameters, loop variables, `null` or string
comparisons, compile-time calls such as `length`), `DocumentLowering.ExpandBody` folds the condition and splices only
the chosen branch in place: `local` declarations enter the rule's locals in source order, `when` clauses conjoin into
the rule's gate, and effects enter the rule's effects. When the condition reads state (a row, a rule `local`, a pool
binding, or a runtime fact call), the `if` stays a runtime conditional holding effect statements only; a `local`,
`when`, `decision`, or rule property inside a runtime `if` is refused (`PUCK147`), naming what the condition reads.

```puck
rule "size-field" {
  if liveScale == null {
    local px = bodyPosition(each, x)
  } else {
    local ratio = $"{liveScale.row}"[liveScale.key] / frame.scale
    local px = frame.position[0] + (bodyPosition(each, x) - frame.position[0]) / ratio
  }
  when px > 0
  if cue != null {
    emitCue(name: cue)
  }
}
```

A `for` also stands inside a rule body, a workflow step's body, and any effect list (an `if` branch, a
`transaction` or its `onFailure`, a pool `claim` or `for each`), in both document vocabularies. There it repeats
locals and effects, and a local names each iteration's value with an interpolated name:

```puck
rule "count-full-rows" {
  when phase == 3
  for row in range(0, 4) {
    local $"full{row}" = match(fullRow, well, E)[(row * 12)]
  }
  cleared = full0 + full1 + full2 + full3
  phase = 4
}
```

The rule carries the unrolled statements, so each one is compiled and priced like a statement written out by
hand. A rule has one gate and at most one decision, so a `when`, a `decision` or a nested `rule` inside the loop is
refused (PUCK114), and a rule property such as `mode:` is a field assignment (PUCK046).

## Strings: plain, interpolated, raw

```puck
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

A `$` prefix turns either string form into an interpolation. Literal text uses `{{` and `}}` for braces;
ordinary quoted text also uses the usual backslash escapes. Each hole parses an ordinary expression, including
objects, comments, quoted strings and further interpolations. Quotes inside a hole belong to that expression
and need no escaping for the outer string:

```puck
let cond = true
let x = 7
documentId: $"{(cond) ? $"a-{x}" : "b"}"
```

This produces `a-7`. Raw interpolations admit the same nested expressions; their literal text has no backslash
escape processing. Formatting preserves each hole's expression and escapes only the surrounding literal text.

A raw string runs to its closing `"""`, skipping expressions inside interpolation holes. When the opening fence ends its own line and the
closing fence begins its own line, the CLOSING fence's own indentation is stripped from every content line and the
bracketing newlines are dropped, so the text reads at the indentation it is authored at rather than the
surrounding block's.

## Numeric promotion in rules

An `Int` expression widens to `Fixed` wherever a destination expects it: a rule write, a record field,
a function argument or an arm of a numeric expression. This includes body-state writes such as
`setBodyState(...)` and copies from an `Int` cell into a `Fixed` cell. The shared rule compiler inserts
`toFixed` on Int reads before the numeric operations that consume them. Conversion shifts the integer left by 16 bits exactly, without floating point;
a value outside Q48.16's representable range faults instead of wrapping.

`Fixed` never narrows to `Int` implicitly. Write `toInt(value)` explicitly to truncate toward zero; the
compiler's kind error names this conversion. `toFixed(value)` is also available explicitly. Conversions
preserve values already in the requested kind. A Fixed destination, comparison operand or arithmetic
operand gives its numeric subexpressions Fixed context too. Thus `clock >= (h / 24)` keeps the fraction
when `clock` is Fixed and `h` is Int: the compiler widens the division's operands before dividing.
Division truncates only in Int context; an explicit `toInt(...)` keeps its truncation boundary.

## Indexing

```puck
rows[1]
named["beta"]
```

An array takes a whole-number index; an object takes a string key. In a document value either must resolve at compile
time: a non-array/object target, a fractional or unknown ordinal, or an ordinal outside the array is PUCK043.

Every read of a member or an element (`look.fill`, `look["fill"]`, `rows[1].at`) is one read with one set of rules,
whether it is written dotted, indexed, in a cell or in a rule operand. A member the object does not hold is refused
(PUCK043), naming the nearest members it does hold, and so is a member read of a number or a string, and a dotted name
whose first part names nothing in scope (`look.fill` with no `look`); none of them is ever read as `null` or as its own
text. A read that may find nothing says so with `??`: `look.title ?? "untitled"` is the member when the object holds it
and the right side when it does not, and an absent member anywhere along the read (`zone.arc.radius ?? 0`) reads the
right side. The rule language's absence test answers the same question of such a read: `isAbsent(look.parent)` is 1
when the read finds nothing and 0 when it finds a value, so `not isAbsent(look.parent)` is the presence test, in a
document value, a cell and a rule operand alike.

In a rule, a list the compiler knows indexed by a value the rule reads as it runs (`windows[stage]`) is the choice
chain it stands for, `stage == 0 ? windows[0] : stage == 1 ? windows[1] : …`, written out and priced as the same
`first` fold would be. Under `??` an index outside the list reads the right side; without it the last element ends
the chain. A list too long for one program's chain is refused (PUCK002).

Write an index's `[` immediately after the value it indexes. Whitespace and comments break that adjacency, so
`[[1] [2]]` contains two arrays.

At the outer level of a newline-separated list, a line starting with `-`, `(`, or `[` starts the next item. Thus
`[1` followed by `-2]` contains two numbers. The expression continues if the previous line ends in an operator,
as in `[1 -` followed by `2]`. It also continues if the next line starts with an operator that can only follow a
value, as in `[1` followed by `+2]`. Line breaks inside a nested expression are interpreted by that expression's
own delimiters. Calls and parameter lists require commas between items.

```puck
let grid = [
    [0, 1]      // element 0 of grid
    [2, 3]      // element 1 of grid
]

grid[1][0]      // indexing: adjacent brackets on one line -> 2
```

## Scalar functions come from `Puck.State`, not from here

`squareRoot`, `sine`, `hexIndex`, `mortonIndex`, `greatestCommonDivisor`, and every other named scalar
function are not declared in this project. They come from `Puck.State.ExpressionVocabulary`, a projection of
`ExpressionOperators`—the SAME table the rule language (the one a compiled rule runs, over `FixedQ4816`/`Int`
state cells) is built from. One table, two evaluators, so a spelling can never mean one thing in a rule and
something else, or nothing, in a document.

The two evaluators fold a name differently, on purpose:

- A function defined over integers (the bit, lattice, grid, and combinatorial family—
  `greatestCommonDivisor`, `leastCommonMultiple`, `floorDivide`, `floorModulo`, `modularPower`, `modularInverse`, `binomialCoefficient`, `primeAt`, `setBitCount`,
  `hexIndex`, `mortonIndex`, `hilbertIndex`, `pairMinimum`, `pairMaximum`, and the rest) is evaluated by the engine's
  own `ExpressionArithmetic` rather than reimplemented here. Integers are exact in both evaluators, so delegating
  makes a numeric disagreement between a rule and a document impossible rather than merely unlikely.
- Everything else the document language can fold—`absolute`, `ceiling`, `clamp`, `floor`, `maximum`, `minimum`,
  `round`, `sign`, `sine`, `cosine`, `arcSine`, `arcCosine`, `arcTangent`, `arcTangent2`, `hypotenuse`, `squareRoot`,
  `power`, `logarithm`—uses `double` for fractional operations, while whole-number inputs to integer-preserving
  functions retain their signed 64-bit precision (a whole `power` with a non-negative exponent is evaluated exactly by
  `ExpressionArithmetic`). Routing an authored `0.7071068` through the
  rule language's `Q48.16` fixed point to agree with it bit-for-bit would quantize the authored value to 1/65536
  for no gain: the folded number is document DATA, baked into JSON at compile time, and never simulation state. The
  double fold already agrees with the fixed-point one exactly on whole numbers.
- **The reason: an author and the engine work without friction or surprise** (the owner's criterion: "I don't care
  what format we use, as long as the engine and authors are able to work without friction/surprise"). Two spellings
  of one number must fold to one value, so no author pastes a literal where an expression reads better, and no
  literal and the quotient it was copied from key a document differently. The rule that follows is chosen for that,
  not for the arithmetic's own sake.
- A fractional literal of at most 15 significant digits (`DecimalValues.ExactLiteralDigits`) lowers as the decimal its
  text spells; one of 16 or more significant digits lowers as the `double` it spells. Fifteen is `DBL_DIG`, the
  count every decimal of which survives a round trip through a 53-bit `double`, so a literal of 15 digits or fewer is
  a decimal an author chose and stays exact. Sixteen is the first count a `double` needs to be told apart from its
  neighbours, and a double's round-trip spelling is 16 or 17 digits, so such a literal is a pasted double, not an
  author's decimal: `0.2617993877991494` is the value `3.141592653589793 / 12` computes, and `x * 0.2617993877991494`
  and `x * (3.141592653589793 / 12)` fold to one number. (A 16-digit literal an author did mean as an exact decimal
  becomes the nearest `double`, which agrees with it to 15 digits.) A literal stays exact through arithmetic that is
  closed over finite decimals, including a sign, `+`, `-`, `*`, `%`, a `/` whose exact
  quotient is a finite decimal (`1 / 4`, `1 / 65536`, `0.3 / 2`), and a unit whose scale is a power of ten (`ms`,
  `cm`, `mm`, `%`) or a whole multiple (`min`, `h`). So `x * (1 / 65536)` and `x * 0.0000152587890625` fold to one
  value, as `0.1 + 0.2` and `0.3` do. A result a `decimal` would overflow on or round, a product or a conversion too
  small for its scale included, is computed in `double` instead, which keeps its magnitude. A quotient with no finite
  decimal (`1 / 3`, `pi / 12`) is computed in `double`. Conversion between degrees and radians multiplies
  by the conversion factor in `double`. A decimal field reads a `double` at its 15 significant digits.
  Remainder uses the quotient truncated toward zero, so `1.1 % 1` is exactly `0.1` and `-1.1 % 1` is
  exactly `-0.1`. One value has one
  spelling: `1.50` lowers as `1.5`, `2.0` and `1.5e3` lower as the integers they are, and a computed double is
  written as the plain decimal of its shortest round-trip digits, never with an exponent, so `1 / 3 / 100000` writes
  the digits a literal of the same value writes, in a document and in an interpolated string alike.
- A comparison, and the ordering and equality `sort` and `distinct` use, is decided on the
  exact value of each number, whether it is held as an integer, a decimal or a double. `1.0000000000000001 > 1`
  is true, and the double nearest `0.1` is not equal to the decimal `0.1`.
- A compile-time expression means what the same expression means written where it lands, and the language has one
  arithmetic: the rule evaluator's, `ExpressionArithmetic`, in the kind of the place. A rule operand, and a cell's
  value or `min`/`max` in a row of kind `Int` or `Fixed`, are places of a kind, and the expression folds there
  through the rule compiler's constant folder (`RuleCompiler.TryFoldConstant`). A `let` carries its expression rather
  than a number, so its kind is the kind of each place that reads it: with `let half = 7 / 2`, a rule writing an
  `Int` cell writes 3, one writing a `Fixed` cell writes 3.5, and `slot n: Int = half` holds 3, exactly as `7 / 2`
  written in each place does. An element of a compile-time array or record carries its expression the same way when
  it is read into such a place (`xs[0]`, `look.speed`, a table's `= [7 / 2]` or `= map(range(0, n), i => i / 2)`
  cell), and so does a let a cartridge operand reads, unless every kind agrees on one whole number. A let whose real
  arithmetic has no value (a zero divisor, a whole result past signed 64 bits) is no error until something reads it:
  a rule faults on it as on the expression written there, a cell of a kind refuses it in that kind, and a place the
  document reads refuses it where it is read.
- A cartridge evaluates unsigned operands. In cartridge rules and computed
  indices, `floorModulo(value, modulus)` lowers to the cartridge's `%` operation.
- A row that writes no kind takes it from its value, and holds the value it took it from. A whole value makes it `Int`
  only where `Int` arithmetic gives that value too: `slot n = floor(-7 / 2)` is a `Fixed` -4, since `Int` division
  truncates to -3 first, and `slot n = 6 / 2` is an `Int` 3.
- Every place the document itself reads (a shape's size, a colour, a `range` bound, an index, a family's size) holds
  a real and keeps the document's own arithmetic, an infix operator meaning what its row in `ExpressionOperators`
  means over the reals, at the document's own precision rather than quantized to `Q48.16`. Two whole numbers whose
  result is whole are handed to `ExpressionArithmetic`'s Int arm, so a whole-number sum, difference, product,
  remainder or exact quotient is the rule's own answer, and a result past signed 64 bits is refused as a rule
  refuses it; `7 / 2` is `3.5` there. A place that needs a whole number refuses a fraction rather than truncating
  it, so a count computed from real geometry is written `floor(length / pitch) + 1`. A binary node whose operator
  the table does not spell has no value and is refused.
- A conditional, `condition ? whenTrue : whenFalse`, reads its condition first and lowers only the arm it
  takes—the other arm is never evaluated, which is what lets an untaken arm reference something the taken one does
  not need. Either arm may hold any value: a number, a string, an array or an object. Where a member or a fold accepts
  a list, a compile-time condition supplies the chosen list just as if it were written there directly.

A vocabulary name the document language cannot fold this way is refused BY NAME (`the rule language evaluates
'<name>'; the document language does not fold it`), never reported as unknown—today every declared function is
either integer-delegated or explicitly foldable in double, so the refusal is the guard for the next fixed-point-only
or otherwise non-foldable addition to the shared table, not a currently reachable name.

## Collection builtins and lambdas

`range`, `length`, `concat`, `map`, `flatMap`, `filter`, `reduce`, `distinct`, `sort`, `groupBy` and the list library
below (`any`, `all`, `count`, `sum`, `scan`, `dot`, `contains`, `indexOf`, `find`, `zip`, `reverse`, `slice`, `join`) are the
document language's OWN vocabulary—a rule has no arrays at run time, so these exist in one language only, and are evaluated
WHILE LOWERING: a document carries the array they produced and never the call. A lambda is `item => expression` or
`(item, index) => expression` (`reduce`'s is `(running, item) => expression`), and is an argument to one of these
builtins, a [list fold](#folds-over-a-list), or a [function or template that calls it](#passing-a-function). A function
that takes values only (`sine`) is refused with PUCK042 when it is handed a lambda, as is a lambda read as a value.

A cartridge's `arrays` section (`worlds/gallery/cartridges/shared/tetromino.puck` is the working form; a world
document has no `arrays` member) shows the builtins at work:

```puck
arrays [
    { name: "field", initial: map(range(0, 180), i => 0) }
    { name: "speeds", initial: map(range(0, 21), level => 48 - (level * 2)) }
]
```

`flatMap` flattens in a world-valid place too. This is a row's `cells` listing two cells for each of three names:

```puck
cells: flatMap(["a", "b", "c"], (name, index) => [
    { key: $"{index}-title", value: name }
    { key: $"{index}-note", value: "" }
])
```

| Builtin | Reads | Lambda |
|---|---|---|
| `range(start, end)` | two whole numbers, end never below start; the integers from start up to, not including, end |—|
| `length(value)` | an array, object, or string. Counts elements, properties, or Unicode scalar values, respectively |—|
| `scalars(text)` | a string. Returns the Unicode scalar values as integers |—|
| `concat(a, b, ...)` | any number of arrays or values. Each array is spliced and each other value contributes one item |—|
| `map(sequence, lambda)` | an array or string | the item, or the item and its index |
| `flatMap(sequence, lambda)` | an array or string | the item, or the item and its index. Splices an array result and appends any other result as one item |
| `filter(sequence, lambda)` | an array or string | the item, or the item and its index. Keeps the item when the result is truthy |
| `reduce(sequence, seed, lambda)` | an array or string, and a seed | the running value and the item |
| `distinct(sequence)` | an array or string |—|
| `sort(sequence)` / `sort(sequence, lambda)` | an array or string | the item, projecting the key sorted by |
| `groupBy(sequence, lambda)` | an array or string | the item, or the item and its index, projecting the key grouped by |

`distinct` keeps the first occurrence of each value and drops the rest, comparing by VALUE rather than by
reference—two separately written `[0, 1]` literals are one element. `sort` is stable and total over a mixed
array: numbers order before strings before booleans before everything else (arrays, objects, absence), so a
comparison between two values with nothing in common between them is a no-op rather than a refusal that only
fires on the second element it sees. `groupBy` returns an array of records in first-seen key order. Each record
contains the string or number `key` and an `items` array. The number `1` and the string `"1"` form separate groups.

A sequence can be an array or a string. String items are one Unicode scalar value each, so `length("a😀b")`
is 3, `"a😀b"[1]` is `"😀"`, and `map("a😀b", c => c)` yields `["a", "😀", "b"]`. The transforms above return arrays for either
input, except `reduce`, which returns the accumulated value.

`map` and `filter` pass the item and, optionally, its index; `reduce` takes the running value and the item.
A lambda parameter shadows a constant of the same name for the length of one application.

### The list library

Folds, searches and reshapes over compile-time collections. A name a rule also spells (`any`, `all`, `count`, `sum`) is
the document builtin in a value position and the rule's fold in a rule body; a call that names an argument
(`all(predicates: [...])`) is a vocabulary arm's, never the builtin. Arithmetic folds through the operators' own
evaluation, so numbers add exactly and numeric arrays add element by element. The first rows are the lambda-free
folds; a fold written with a lambda (`sum`, `count`, `any`, `all`, `minimum`, `maximum` or `first`) is a
[list fold](#folds-over-a-list), the one mechanism both languages share, so the library evaluates none of them a
second way.

| Builtin | Yields |
|---|---|
| `any(array)` | 1 when some item is truthy, else 0, stopping at the first |
| `all(array)` | 1 when every item is truthy (1 for an empty array), stopping at the first miss |
| `count(array)` | how many items are truthy |
| `sum(array)` | the items added (0 for an empty array) |
| `scan(array)` / `scan(array, lambda)` | the running totals in one pass: one more value than the array, starting at 0 and ending at the total, so `scan([3, 4, 5])` is `[0, 3, 7, 12]` and element `i` is the sum of the first `i` items. `scan(lengths)[i]` is where item `i` of a list of lengths starts |
| `dot(a, b)` | the dot product of two numeric arrays of one length |
| `contains(sequence, value)` | 1 when an item equals the value, else 0. A string item is one scalar, so `contains("a😀b", "😀")` is 1 |
| `indexOf(sequence, value)` / `indexOf(sequence, lambda)` | the zero-based position of the first item equal to the value or whose lambda is truthy. Returns -1 when none match |
| `find(sequence, lambda)` | the first item whose lambda is truthy, or `null` |
| `zip(a, b, ...)` | the items of two or more sequences paired by position. All sequences share one length || `reverse(sequence)` | the items in the opposite order, returned as an array or string to match the input |
| `slice(sequence, start, end)` | an array or string matching the input kind with items from `start` up to but excluding `end`. The default end is the sequence length. Negative bounds count from the end and bounds clamp to the sequence |
| `join(sequence, separator)` | the items joined with an optional string separator. Numbers use their interpolation spelling, booleans use `true` or `false`, and `null` contributes empty text |
| `minimum(array)`, `maximum(array)` | the smallest or largest number of a non-empty array (with two arguments, the scalar functions) |

### Passing a function

A `function`'s or a template's parameter may be given a function, and its body calls it as it calls any function:

```puck
function apply(f, x) = f(x)
function scaleBy(k) = x => x * k

let eleven = apply(x => x + 1, 10)     // a lambda
let fifteen = apply(scaleBy(3), 5)     // a call of a function whose body is a lambda, over its arguments
let positive = apply(abs, -5)          // a builtin passed by name
```

Pass a lambda, a declared function or builtin by name, a binding that holds a
function, or a call that returns a lambda over its arguments. Document values,
shades and cartridge operands specialize the body at the call site. A rule
operand can [share a large function body across calls](state/expressions.md#subprograms-and-calls).
A function can also fill a collection callback, as in
`map([-2, 3], abs)`. A call that reaches its own declaration during
expansion draws PUCK048. Storing, comparing or printing a lambda draws PUCK042; a
declared function or template is held by its name ([below](#holding-a-function-or-a-template)).

A rule operand holds numbers, names and text, never a record or a list. Where an inlined body reads a member or a
literal index of a record or list the compiler knows, the read is the element it selects. Through a choice made at
run time it is the choice between the elements: with `function byLevel(level, read) = (level <= 1) ? read(levels[1])
: read(levels[2])`, `byLevel(pilot, l => l.think)` lowers to `(pilot <= 1) ? 60 : 15` when those levels think at 60
and 15.

During document evaluation, a function or template argument is evaluated where the call wrote it, when the body
first reads it. Later reads reuse that value and an unused argument is never evaluated. A default is written in the
declaration and reads the parameters before it. In `function f(a, b = a * 2) = a + b`, `f(1)` evaluates to 3
regardless of any document `let a`. A function argument that reads live state follows the rule operand's
[`let … in` binding](#let--in-a-name-for-one-expression). A function argument held in its canonical unit
(an angle in radians) reads in the unit of the field the body fills, so `yawDegrees: yawOf(30deg)` is 30.

In a rule operand, a member read of a record the compiler knows reads the member's value. With
`let levels = [{ hold: 20 }, { hold: 40 }]` and `function byLevel(level, read) = (level <= 1) ? read(levels[0]) :
read(levels[1])`, the operand `byLevel(pilot[f], l => l.hold)` lowers to `(pilot[f] <= 1) ? 20 : 40`: choosing a record at
run time costs the members read, never the record.

### Holding a function or a template

Outside a schema position, the name of a declared `function` or `template` is a value that refers to it. A record, a
list or a `let` can hold it, and a call of the binding or member that holds it calls it:

```puck
function hatPaints(colourway) = suitNoPaints with { ivory [...] }
template hatShapes(size) { ... }

let hat = { slot: "head", shapes: hatShapes, paints: hatPaints }

template wear(item, colourway) {
  let shapes = item.shapes
  shapes(size: 2)                                  // expands hatShapes
  let paints = item.paints(colourway)              // calls hatPaints
}
```

A rule template is held the same way, and a rule body that calls the binding splices the template it holds: a
library's shared rule takes the caller's effects as a hook (`worlds/standard/games/cards/table.puck`'s
`cardTableShuffle(onShuffle: heartsDealReset)` splices `heartsDealReset(t: $each, seats: seats)` into its shuffle).

The reference names the declaration, so an import's rename rewrites it with every other read of the name: a selective
or aliased import keeps it working, and `puck lint` and `puck symbol --uses` count it as a use of the declaration. It
resolves where it is called, as the name written there would. A lambda is not held this way; pass it as an argument. A reference is never a
field's value: in a schema position a function's name draws PUCK048 and a template's name is the bare word it always
was. A call needs a name, so bind an indexed element before calling its member:
`let item = set[slot.name] in item.paints(colourway)`. `worlds/standard/equipment/power-suit/sets.puck` holds the
power suit's items this way.

### Folds over a list

`sum`, `count`, `any`, `all`, `minimum`, `maximum` and `first` fold a list the compiler knows, written
`name(list, item => term)` (`first(list, item => condition, otherwise)` or
`first(list, item => condition, item => value, otherwise)`). `ListFolds` (`Lowering/ListFolds.cs`) is the one
description of the expression each fold stands for: `sum` is `t0 + t1 + …`, `any` is `t0 or t1 or …`, `first` the
choice chain ending in `otherwise`, and so on. A document value evaluates that expression over the elements' values
one step at a time, and evaluates only what the chain reaches: `any` stops at the first true term, `all` at the
first false one, and `first` evaluates a value only for the condition it takes and its `otherwise` only when no
condition holds, so a fold over a list of any length gives what the expression written out gives;
in a rule, where the body may read state, the operand binder writes it out with each element in place of the binder,
so the lowered rule is the one an author would paste by hand and is priced the same
([the rule language's side](state/expressions.md#fold-over-a-compile-time-list)):

```puck
let total = sum(range(1, 5), k => k * k)                                        // 30, at compile time
freecellEmptyCells[$each] = sum(range(0, 4), k => count($"freecellPile{k}Of"[$each]) == 0)  // four reads, in a rule
```

Each step of a rule's chain folds what constants decide as it is written out, so a run of constants costs one literal.
`minimum`, `maximum`, `sum` and `count` reduce in list order with a single running value. Checked
addition in `sum` reports an overflowing intermediate result even if the final mathematical sum would fit.

The lambda is what makes a call a list fold: `any(array)` and `sum(array)` are [the list library's](#the-list-library)
own, `minimum(a, b)` stays the scalar, a gate's `all [...]` stays its
construct, and a rule's `count(hand)` or `any(row, x -> x > 0)` over a row stays the row fold.

## `let … in`, a name for one expression

`let name = value in body` names a value for the expression after `in`, in a document value, a function body or a
rule operand; lets chain, and a chain too long for its line prints one binding a line:

```puck
function loopGradient(keys, f) = let at = f * length(keys) in
let from = floor(at) in
let t = at - from in
loopItem(keys, from) * (1 - t) + loopItem(keys, from + 1) * t
```

A document value evaluates the value once, when the body first reads it, and never if the body does not; a `let`
in a block (a `for` body, an `if` branch, a template or a placement) is bound the same way, so an unused one costs
nothing and one holding a lambda is a function the block calls. A rule operand evaluates a binding when its body
first reads it in each numeric kind, and later reads in that kind share the value, absence, or fault. A binding
the body reads once outside any fold is written in place. One whose value reads one cell (a row or a local, or a chain
of members and keys from one, as `box.size`, `hand[$each]` or `hand[seat.name]`) is placed by the rule compiler: a
bound read (below) as it places a rule `local` holding that read, and any other read in place unless a fold reads it,
so `let c = count in c * c` compiles to what `count * count` does. A
read whose key is looked up as the rule runs is read once and its answer reused at each later use in the same part of
the expression (each side of `and`, `or` and `??`, and each branch of a choice, is a part of its own). A binding inside
a row fold starts fresh for every member. Function parameters in rule operands follow the same rule.
An authored rule `local` evaluates at most once an evaluation, from the cells as the binding found them, and its gate
and effects share that value, even after an effect writes the cell it read. A Level rule's gate computes a local when
it first reads it, so a gate that closes before reading it never pays for it. The rule compiler places a *bound read*, one cell of a
fixed row under a literal key or the binding's own `$each` or `$member` key that no effect of the rule writes (nor a
board derived from its row, nor a mint into a row that evicts), the same way whether a `local` or a `let` holds it: the
read is written where it is read, and given one slot read by every use where that costs less (a `$each` read in every
member of a fold). A local or a `let` holding another local is that local. `local c = box.size` and `when c > 1` then
cost what `when box.size > 1` does, and a `local` and a `let` holding one bound read compile to one program at one
price. A key binding that reads a local keeps its slot. A local over a family member, a computed key or a zone, or
one whose cell an effect writes, keeps its slot too, so an absent member or a faulting key stops the rule before any
effect, wherever the local is read.

### Rotations, points and element-wise arithmetic

A rotation is a quaternion array `[x, y, z, w]`. A point or axis is `[x, y, z]`. Angles are read in
degrees. Write a value held in radians as `angle * 1rad`. Each rotation passed to `compose` or `rotatePoint`
must have a Euclidean norm within `0.001` of 1, inclusive. A refusal gives the argument and its norm.
Both span functions require `low <= high`.

| Call | Yields |
|---|---|
| `rotate(axis, degrees)` | the rotation turning `degrees` about `axis`, right-handed; the axis need not be unit length |
| `compose(outer, inner, ...)` | the product of rotations: the last argument turns a point first, the first argument last |
| `rotatePoint(rotation, point)` | the point turned about the origin |
| `polarPoint(radius, degrees, y)` | `[radius * cos, y, radius * sin]`, measured from +X toward +Z; `y` defaults to 0 |
| `fraction(x)` | `x - floor(x)`, exact for a decimal; a shade program reads `fraction`, `clamp` and `pi` as well, lowering them to the ops that make them (`x - floor(x)`, `min(max(x, lo), hi)`) |
| `overlaps(a, b)` | 1 when the spans `[low, high]` share a point (spans that only touch at an end do not), else 0 |
| `within(x, span)` | 1 when `low <= x <= high`, else 0 |

`pi` is a named constant every value reads at compile time, in a document value and in a rule expression alike
(`2 * pi * radius`); a `let`, parameter or loop variable named `pi` hides it. The inverse trigonometric functions
answer radians, so a rotation reads one as `arcTangent2(rise, run) * 1rad`.

`+`, `-`, `*`, `/`, and `%` pair the elements of two numeric arrays of equal length. For example,
`[1, 2] % [2, 2]` yields `[1, 0]`. With one array, multiplication admits a number on either side and
division and remainder admit a number on the right. Each operation uses the scalar operator's meaning,
so `[1.1, 2] % 1` yields `[0.1, 0]`. A sign applies to every element, so `-p` is the point opposite `p`.
Nested arrays recurse. Refusals name the operator (PUCK048).

The builtin names apply in compile-time value positions. A call constructing a declared document arm uses that
arm instead: `sort([3, 1, 2])` computes an array, while `transform sort(row: scores, by: [{ row: scores }])`
constructs a state transform. Nested document calls use the same expected-type rule. A statement-position call belongs to its
own vocabulary (a cartridge's `map(row:, column:, tile:)` rule step is untouched).

## Comparisons are 1 or 0

Value expressions carry the rule language's infix operators, member access, indexing, calls, arrays, objects,
ranges and colours. The infix operators and their grouping come from one table, `ExpressionOperators`, which both
parsers read, so `1 << 2 + 3` groups the same way in a `let` as in a rule. From loosest to tightest:

1. `condition ? whenTrue : whenFalse`, associating to the right
2. `??`
3. `or`
4. `and`
5. prefix `not`
6. `==` `!=`
7. `<` `<=` `>` `>=`
8. `|`
9. `^`
10. `&`
11. `..`, a range, which only a document value spells
12. `<<` `>>` `>>>`
13. `+` `-`
14. `*` `/` `%`
15. prefix `-` and `~`

Binary operators associate to the left. Comparisons of the same precedence
require parentheses when one operand is itself a comparison at that precedence.
Write `a > b and b > c` to compare successive values, or `(a > b) > c` to compare
the first comparison's numeric result. Bitwise operators bind tighter than comparisons:
`x & 1 == 0` means `(x & 1) == 0`. They read signed 64-bit integers; a shift counts 0 to 63.
`a ?? b` yields `a` when it is present, otherwise `b`.

A run of operators of one level written without parentheses (`1 + 1 + … + 1`, `a and b and c`) and a run of one
prefix operator (`not not ready`) are one level of nesting however long they are, so no length of run is refused as
nesting; parentheses and the operands' own expressions nest as written.

A document value, a cell and a rule operand evaluate an expression by one set of rules. A condition the compiler
knows evaluates only the arm it takes (`(k == 0) ? 0 : xs[k - 1]` never reads `xs[-1]`), and in a rule the untaken
arm is not in the program at all. `and` and `or` with a known left side decide without the right, and `??` reads its
right side only when its left finds nothing. `true` and a true comparison are one value: `flag == true`,
`[true] == [1]` and `contains([true], 1)` all hold, and a JSON boolean or an Int is chosen only by the field the value
fills. A mistake is reported once: a refused read or call carries a refused value, which every expression around it
passes on without a second diagnostic, and `null` means only absent.

An object literal holds each key once. A key written twice (`{ a: 1, a: 2 }`) is refused (PUCK125), naming both
places, as a `let` declared twice is; to change a member, compose with `with`.

A world gate (`when`, `if`, `expect`) is an ordinary expression. Zero and absence are false;
nonzero Int and Fixed values are true. `and`, `or`, and `not` yield Int 0 or 1. `and` skips
its right operand when the left is false; `or` skips it when the left is true. A skipped
operand neither reads state nor faults, but must still be well-typed. Logical operands may read different
numeric kinds; arithmetic over mixed kinds widens its Int operands to Fixed. Other arithmetic
propagates absence. Write `or`, not `||` or `maximum` over Boolean values; write `and`, not `&&`.

Kinds come from state declarations and earlier locals. Numeric literals take their expression's
kind; an unconstrained integer expression is Int, while an unconstrained decimal expression selects
Fixed (`1.0` suffices). Int carriers round literals to even; comparisons against Int cells keep exact thresholds. Mixed numeric reads use Fixed context. A gate needs no
`: Int` or `as Int` suffix, and a Boolean expression needs no `== 1` wrapper. The emitter chooses
`compareState` or `compareValue` from the expression; source gates refuse these call spellings
and name an ordinary comparison such as `left == right` as their replacement.
A comparison yields `1` or `0`, never a JSON boolean—the rule language has no boolean either, so
`cleared + (row > 0)` means the same thing on both sides of the compiler. A field the document types as a
boolean reads that number as a gate does, so `holdable: (k == 0)` is the boolean, with no `? true : false`
around it; a field that takes a number keeps the `1` or `0`. `filter`'s lambda, a conditional's
condition, and a `for`'s own reads are all read back through the same truth test: a number is true when non-zero, a string
when non-empty, a present container is true, and an absent value is false.

## Names are spelled out

`absolute`, `squareRoot`, `ceiling`, `minimum`, `maximum`, `floorModulo`, `floorDivideModulo`, `greatestCommonDivisor`,
`extendedGreatestCommonDivisor`, `leastCommonMultiple`, `modularInverse`, `setBitCount`, `binomialCoefficient`, `primeAt`, `sine`, `cosine`, `hexIndex`, `mortonIndex`,
`hilbertIndex`, `pairMinimum`, `pairMaximum`—every name in the shared vocabulary is spelled out in full. Puck prefers
function syntax and a verbose, explanatory name over an operator glyph wherever the two would otherwise compete.

The common mathematical abbreviations are accepted spellings of their canonical names, in both languages:
`sqrt` (`squareRoot`), `abs` (`absolute`), `sin` (`sine`), `cos` (`cosine`), `asin` (`arcSine`), `acos` (`arcCosine`),
`atan` (`arcTangent`), `atan2` (`arcTangent2`), `hypot` (`hypotenuse`), `ceil` (`ceiling`) and `pow` (`power`),
from `ExpressionVocabulary.Aliases`, and in a document value `fract` and `frac` (`fraction`). Each lowers to the
canonical name before anything reads the call, so the two spellings compile alike, in a document value, a rule operand
and a shade program ([one function for a value and a shade program](#one-function-a-value-and-a-shade-program)). `min`
and `max` are not aliases: the rule language spells its reductions with them, a document value spells them `minimum`
and `maximum`, and a shade program reads either spelling.

This is why there is no `//` integer-division operator: `//` opens a line comment (`PuckWhiteSpaceParser` skips it
everywhere, not only at statement starts), so `a // b` can only ever read as `a` followed by a comment. `floorDivide(a, b)` is the spelling of
the floored quotient in both languages, and `floorModulo(a, b)` its partner. In an Int cell or rule `a / b`
truncates toward zero, so `-7 / 2` is -3 there, while `floor(-7 / 2)` in a document value is -4.

## State engine dependency

`ExpressionSpelling` parses an operand into a syntax tree and emits its bound tree as an
`ExpressionProgram`. World documents hold programs and structured state channels. Decompiling a
document prints the program in the source grammar, with the enclosing rule's locals in scope.
`ExpressionComparisons` reads operators from the same table for gates and expressions.

## Values keyed on clocks

A presentation value (a light's illuminance, an exposure bound, a sky layer's opacity) may be keys on a clock,
blended between them. A scalar's key may hold keys of its own on another clock, so a value that follows two inputs is
a table written where it is used, one clock per level, and a `let` names each level:

```text
let dayFloor = { clock: day, keys [{ at: 0, value: 2 }, { at: 23400, value: 7 }, { at: 67500, value: 2 }] }

exposure {
  minimum {
    clock: altitude                       // a view clock over the viewer's height
    keys [
      { at: 0, value: dayFloor }          // on the ground the floor follows the day
      { at: 300, value: dayFloor }
      { at: 2250, value: 11, ease: Step } // at the seam it is the moon's
    ]
  }
}
```

Each input is a `timeline.clocks` row (a tick clock, a state row, or the viewer's distance from a point or along an
axis), so a new axis is an authored row. A rate and an ordered value (a gradient's stop elevations) take one clock,
and a member that keys a field itself keeps its keys over a section's keys on that field
([decision](../decisions/state-and-language.md#a-value-follows-its-clocks-by-nesting-keys)).

## Render lanes are named

A world's render lanes are named rows, and a creation names the lane it reads:

```text
render {
  lanes [{ name: "fallsFlow", value: "state.fallsFlow" }]
}
palette [{ color: "#E8F0F4", emissive: 40, emissiveLane: "fallsFlow" }]
```

A shade program reads a world lane by its name, `lane("rainfallWet")`, which finds whichever render lane the composed
world gave that name: the frame's sampled table names each world lane by a key hashed from its name
(`SdfFrameSampled.TableLaneKeysWord`, `SdfShadeOps.NameKey`), and validation refuses a name no `render.lanes` row
declares. A standard shade template takes the name as a structural parameter. `lanes.world0` to `lanes.world3` still
read a world lane by its number.

## A particle's light is a program

A particle emitter's `shade` names a program whose `particle` phase writes `light`, the light each texel of a
particle's streak adds at full coverage, once a piece (a particle's own streak, then each piece its landing throws):

```text
shade template streaked(hold) {
  particle {
    light: (particle.emission + (particle.scatter * particle.incident)) * mix(particle.share, 1, hold)
  }
}
render {
  particles [{ name: "rain", ..., shade [streaked(0.5)] }]
}
```

The phase reads its particle's members: `particle.incident` (the light arriving at it toward the eye per unit of
scatter), `particle.share` (the share of the exposure each texel of its streak holds it for, its width over its
streak's length on the image, one for a point), `particle.speed`, `particle.velocity`, `particle.position`,
`particle.distance`, `particle.landed` (seconds since it landed, negative while it falls), `particle.piece` (zero for
its own streak), `particle.random` (a hash of it in [0, 1)), `particle.scatter` and `particle.emission`; and the
phase-free `clock` and world lanes. A surface input is refused there. With no program the engine returns the emission
and the scatter of the arriving light, each times the share, as a drop does; the cell's fade, the shelter and the air's
transmittance apply after either. A shade list drops its nulls, so `shade [drop]` with a null `drop` names none. An
emitter's program specializes the particle kernel in its own unit, as a material's program specializes the views
kernels.

A particle emitter that `lands { texels }` stops each particle on whatever its view shows where it falls behind it, and
throws its `burst` off that surface. An emitter whose cell follows the views also draws the world's shelter: a depth
layer of the world's shadows along the emitter's velocity, `texels` a side (512 when absent) over its cell about each
view, holding everything the frame draws, moving bodies included. No particle falls in its shadow, a shade program
reads `surface.sheltered` (0 in the open to 1 covered, the layer filtered at its point), and a speaker's feed follows
the listener's (`listener.sheltered`) through its `open` and `sheltered` shares of its gain, each 1 when absent. A
world with no landing emitter draws no shelter, and `surface.sheltered` and `listener.sheltered` read open.

Imports compose at load, so no single file knows the whole lane list. Each document declares the lanes it uses, the
rows merge across imports by name, and the load (`WorldRenderLaneNames`) numbers the composed list from render lane 4
in its order and replaces every name a creation's lane member writes with that index before the document is read. A
lane member is a creation member marked `DocumentRenderLane` (`emissiveLane`, a flow's `lane` and `coverageLane`, a
weathering's `lane`, a volume's `intensityLane`, an erode's or morph's `lane`). It still takes a number, and lanes 0
to 3, a body's own, are only numbers. `puck compile` reports a name a document declares twice, or a fifth lane, as
PUCK139, and a name no lane declares as PUCK138 when the document composes nothing; a composed document is refused
for the same reasons when it loads. A shade program reads a lane by its name (`lane("name")`, above), so its read
holds whatever place the lane takes in the composed order.

A render-lane member written with a quote offers the composed document's lane names in the language server
(`WorldRenderLaneLanguageServices`), and hovering a name shows its lane and index.

## Text runs: alignment and anchors

A creation's text run (`textRuns`) is laid out on its own plane and placed by one point, its `position`. Two
members say which point of the text block that is, as a layout tool's text box does.

`align` places the block across: `left` (the default) puts the start of each line at the point, `right` puts the
end of each line there, and `center` centres each line on it. It matches CSS `text-align` and the horizontal
alignment buttons of Figma or Illustrator.

`anchor` places the block up and down, by one of the lines type is designed on. Every height is the font's own,
read from the font file, and scales with `emHeight`:

| `anchor` | The point is |
|---|---|
| `baseline` (the default) | the first line's baseline, the line the letters stand on and descenders hang below |
| `capTop` | the top of the first line's capitals (the font's cap height above its baseline) |
| `capMiddle` | halfway between the top of the first line's capitals and the last line's baseline: where a label of capitals or figures reads as centred on the point |
| `top` | the first line's ascent, the top of the text's box |
| `middle` | halfway between the top and the bottom of the text's box |
| `bottom` | the last line's descent, the bottom of the text's box, below every descender |

`top`, `middle` and `bottom` are the box a layout tool draws round text, as Figma's vertical alignment and CSS
`vertical-align: text-top` and `text-bottom` use it; their middle sits a little high on a line of capitals, because
the box keeps room for descenders. `capTop` and `capMiddle` measure the capitals themselves, as a sign painter centres
lettering, so a marquee's title written at the panel's centre with `anchor: "capMiddle"` sits optically centred on
it. `baseline` lines text up with other text on one line.

## Slopes of a height: `gradient` and `relief`

Inside a shade program, `gradient(point, q => height)` is the exact gradient of a height function at a point: a
vector of the point's width, the height's slope along each of the point's axes. The compiler differentiates the
height's expression itself, forward mode with one derivative row a component (`SdfShadeProgram`'s differentiation in
`Shading/SdfShadeProgram.Gradient.cs`), so no slope is written by hand and none is sampled by finite differences. The
function's parameter reads as the point; everything else it reads (a `let`, a parameter, a stamp member) holds its
value at the point, so a pattern's phase or weight can be fixed while its shape is differentiated.

```text
let slope = gradient(surface.position, q => 0.01 * shadeFbm(q * 4, uint(7), pixel: surface.footprint * 4))
normal: tilt(surface.normal, slope * -1, 1.2)
```

The standard package's `relief` template (`worlds/standard/shading.puck`) is that normal written once:
`relief(q => height, amount)` lights a surface as if the height, in metres, raised it along its normal. Placed after a
row's own program, `row with { shade [row.shade, relief(q => ..., 1)] }`, it tilts that program's normal. A height may
use arithmetic, `min`, `max`, `select` and the conditional, `abs`, `saturate`, `smoothstep`, `mix`, `pow`, `exp2`,
`log2`, `sqrt`, the trigonometric functions, `dot`, `cross`, `length`, `normalize`, `reflect`, components, vector
literals, a fixed rotation and the frame conversions, `lattice` and `cells`; `cells` takes its slope from the same
cellular search that gives its value. A height that reads `shape`, `lines`, `refract`, `tilt` or a gradient op of its
point has no derivative and is refused (PUCK126). The lambda captures the values in scope where it is written, a
document function's parameters included, so `function row(depth) = { shade: relief(q => h(q, depth), 1) }` gives each
call its own depth; a lambda parameter that shares a captured value's name is refused (PUCK126). A captured value
enters the program as a runtime parameter, as a template's runtime argument does, so rows that differ only in such
values (each bark row's frame, seed and plate size) are one program with one specialized kernel; only a phase `for`'s
item and index, and a value read where the program's shape needs it (a loop's range, `uint(...)`, a lane selector, an
element of compile-time data), enter as constants.

Only slope makes relief. `floor`, `step`, `quantize`, a comparison and a cell's id are flat on both sides of their
jump, so a pattern built from hard steps gets no relief and reads as painted on. Carve an edge by ramping across it:
the standard edge helpers (`shadeCellBorder`, `shadeBrick`) ramp over a `bevel` the author sets, never narrower than
two display pixels' footprint, so the groove has a slope wider than a pixel and does not alias. `domed(size, depth,
seed)` is level ground set with rounded stones (`shadeDomes`), a normal-only program placed like `relief`.

The standard noise (`shadeFbm`, `shadeRidged`, `shadeTurbulence`) band-limits itself the same way: each octave fades
out as its features approach a pixel, by `shadeFade` of `pixel * filterScale * lacunarity^i` cells a pixel, so distant
noise converges on its mean instead of shimmering. `pixel` is the footprint in the pattern's own units, so a point scaled
by 4 passes `pixel: surface.footprint * 4`, as the edge helpers do. `filterScale` is 1 by default, blurs sooner above it,
and keeps every octave at any distance at 0. The fade multiplies, so a faded octave still runs its lattice, and the fade
costs a smoothstep and a multiply an octave.

A conditional skips work. In a shade phase, `condition ? whenTrue : whenFalse` with a runtime condition computes, in a
specialized program, the values only one side reads under a branch on the condition, once those values cost more than
a few arithmetic operations (`SdfShadeHlsl.LazySides`); the interpreter computes both sides, and the results agree. A
term that shows on part of a surface goes behind the condition that shows it, as the standard's `pooled` puts a pool's
rings behind `0 < falling` and `domed` its stones behind `0 < near`, so a pixel elsewhere pays for neither. The
condition goes outside a `gradient`, around the whole slope.

A shade program reads a field lattice's row with `field("row", point)`, or `field("region", "row", point)` where two
regions hold rows of one name: the row's value at the point in its own units, bilinear between cell centres in the
layer the point's height stands in, and zero outside the lattice, as a placement program's read gives it. The renderer
carries every row the world's shade programs read in the frame's sampled table (`SdfFrameSampled.TableFieldBaseWord`),
at most `SdfShadeOps.MaxFields` of them. Delivered cell changes update those rows in place, and a read finds its
row by a key hashed from the name it writes (`SdfShadeOps.NameKey`). Validation refuses a name no field region holds.
Inside a `gradient`, a field read gives the slope of that same bilinear interpolation in world metres.
The slope along a held edge axis is zero, and the Y slope is zero within each layer.
The standard's `pooled` reads the depth and direction of `rainfallRunoff`'s water.

A lattice row's `field(paint: ...)` accepts a `stroke` with XZ `points`, a `width`, and an optional `falloff`.
Give it a constant `value` or a `values` list with one value per point. The lattice projects each cell centre
onto the nearest segment and interpolates its endpoint values in Q48.16. At a tie it uses the first segment.
Read `world.counters physics.fields` to see the process total for paint work. For example, a stroke charges
one unit per segment tested and noise charges one per octave sampled in each column visited.

A `cover` paint such as `{ $type: "cover", top: 6 }` casts upward from each column centre on the lattice's
origin plane. It writes the fixed-point height above that plane of the first contact solid, up to the
world Y coordinate `top`. Open columns receive zero. A hit at the origin plane receives the least positive
fixed-point value. Every layer of a column receives the same result. The authority paints cover at boot and
on a reseed, in the same order as the row's other fills.

A `flow` reaction can name two output rows with `flux: [x, z]`. Every step replaces each cell's values with the
sum of its neighbor transfers along those axes. Movement toward +X or +Z is positive at both cells of a pair.
The rows use the transported field's units per step and obey their own bounds. Boundary spill goes to `spillRow`.

## One function, a value and a shade program

A `function` serves a document value and a shade program alike when its body uses only words both read. Neither
language has a variant spelling of its own: `sin` and `sine`, `sqrt` and `squareRoot`, `abs` and `absolute`, `pow` and
`power`, `ceil` and `ceiling`, `asin`, `acos`, `atan` and `atan2` with their long names, `minimum` and `maximum` (which
a shade program also spells `min` and `max`) are the same call in both. The words a body can share:

- Arithmetic and comparison operators, the conditional, `let name = value in body`, and a call of another `function`.
- `floor`, `round`, `fraction` (`fract`, `frac`), `clamp`, `sign`, `hypotenuse` and a two-argument `logarithm`, and the
  constant `pi`. A shade program lowers `fraction`, `clamp`, `sign`, `hypotenuse` and `logarithm` to the operations that
  make them, so no shade word is added for them, and `round` is one operation that rounds halves to even, as the
  document's `round` does.
- A component of a vector or an array, read as `.x`, `.y`, `.z` and `.w` or by a whole-number index (`v[0]` to `v[3]`).
  A document reads both on a compile-time array, and a shade program on a vector.

The words that differ are the ones only one side has:

- A shade program alone reads the stamp (`surface.*`, `material.*`, `light.*`, `compose.*`, `lanes.*`, `clock`) and
  names the operations of its table (`mix`, `smoothstep`, `saturate`, `select`, `lattice`, `cells`, `normalize`,
  `cross`, `tilt`, ...). A function using one of them is a shade function; called from a value it is refused by name.
- A document alone has the collection builtins (`map`, `filter`, `range`, `concat`, ...), text, records, `with` and the
  integer family (`greatestCommonDivisor`, `hexIndex`, ...). A shade program reads them only on a structural value,
  where they compute while the document compiles (`reduce` over a structural array unrolls); otherwise it refuses by
  name.
- `min` and `max` are the shade spelling and the rule language's reductions, and a document value spells them
  `minimum` and `maximum`; a shade program reads both spellings.
- `length` counts a document array's elements and is the Euclidean norm of a shade vector.

A name bound to a value (a template parameter, a `let`, a loop variable) hides a `function` of the same name in its
scope, as the innermost binding of a name wins everywhere else in the language; calling it is refused with the two
names (PUCK041 in a value, PUCK126 in a shade program).
To call a function, name it at the call site. A second argument list on a call
result, as in `f(a)(b)`, is a syntax error.

## Composing document imports

A world can import several document fragments. Their objects combine member by
member, and lists with row identities combine by row. If two imports at the
same precedence disagree, PUCK035 names the path and both imports. Set the
disputed member in the importing document to choose its value there.

Use `defaults` on an import to supply values that ordinary imports can refine.

```puck
import "studio" defaults
import "daylight"
```

If both fragments supply fog density, the density comes from `daylight`.
Settings that only `studio` supplies remain available. Moving either line
leaves this precedence intact. Within a tier, list order still determines the
order of rows each import adds. A `defaults` suffix applies to a document
import, including an aliased one. Library imports bring in declarations.

A document import composes the fragment's values, not its names. Its `let`
bindings, templates and functions stay private to it, so an importer cannot
read them: the fragment composes at load from its compiled document, and a
`let`, a template or a function is evaluated away when the fragment compiles,
so none reaches the document that imports it. A value two documents share
belongs in a library, a file that emits no document, which each of them
imports by name (`import "day-system" { sunTurn }`).

An un-faceted `export` declares a library surface. For example, a library
containing `import "day-system"` and `export sunTurn` re-exports `sunTurn`.
Each import alias must be unique in its source. Member access can continue
through an aliased or re-exported object, as in `kit.settings.speed`.
An `import` can name a world declared inside a source that emits several
worlds.

A failed import reports its own cause while healthy imports still bind.
The compiler defers missing-name reports that could have come from the
failed import until that import is fixed.

A document composes its `defaults` imports first (`import "stage" defaults`,
the documents it refines), then its ordinary imports, then its own body. Each
layer refines the one below it: a member it writes replaces or refines the
inherited one, a keyed row refines the row of the same key, and `null` removes
what it inherits. The imports within one tier are siblings, so two of them
writing different values at one place is a refusal unless the importing
document settles it by writing the disputed value. When one of the two means
to refine the other, it imports the other and refines it there, and the
document imports only the refining one: a game fragment that shows its own
camera at every seat count imports the cast whose player module lays out the
chase panes and refines those layouts by name, so the world's root restates
nothing. An import is a module: the
importing document and its other imports bind only what it `exports`. Every
name a fragment declares (a state row, a prototype, a placement, a kit, a look)
stands behind that surface; a camera and a spawn point are anchors of the
whole composition, which every layer names as declared. A fragment offers a
name with `export read`, `export action` or `export binding`, by the way its
importer uses it (``export read `lantern-gem` `` lets its importer place the
prototype), and the refusal of a name a module keeps spells that statement. The one
exception is a `defaults` import of a world (a document that writes a
`documentId`) by a document that is that world, which it shows by writing the
same `documentId` or none of its own, as a world's tests and saved deltas do.
Such an import lends the importing document, and the imports beside it, every
name it declares. A fragment that writes no `documentId` is always a module.

Module parameters typed `Row`, `Pool` or `Gate` can name declarations
brought in by document imports. A `Module exporting score`
parameter checks the module's expanded exports, including an
`exports { reads [ score ] }` block and declarations expanded by `if`,
`for` or a nested `use`. A module that requires arguments is checked when
the parameter is used to instantiate it.
The `use` consumes the module's exports as part of checking its contract, and
refuses, at the `export` line, an export that names nothing the module declares
(under an alias the module's rows read `alias.name`, so a re-export through two
nested uses is `export outer.inner.score`). To
expose a binding of a used module from the surrounding document or module,
declare an export there. Give instances distinct aliases when they declare
rows with the same name.

In template and module calls, write positional arguments before named
arguments, as in `place("chair", yaw: 30)`.

## A section written twice composes

A section or block written twice in one source (`render { }` and later `render { }`) composes
member by member under one rule (`DocumentLowering.AssignMember`): two arrays append, two objects merge
under the same rule, and a member both set is **PUCK140** at the later writing, since the earlier one would
otherwise vanish without a trace. Every spelling of a member (a property, a block, a section block, a rule's
property) goes through that one door, so none replaces silently.

## Units and dimensions

A unit written against a number gives it a physical dimension: `3m`, `250ms`, `30deg`, `50%`, `800lm`, and
compounds joined by `/` and raised by `^` with no space between, `8m/s`, `9.8m/s^2`, `60deg/s`, `1000lm/m^2`. The
suffixes are `m cm mm`, `s ms min h`, `hz`, `deg rad`, `% pct`, `lx lm cd nit K`. A `let` may annotate its unit:

```text
let speed: m/s = 4         // a bare number is read in the annotated unit
let lift: cm = 50          // half a metre
let reach: m = 2m + 50cm   // a value that carries a dimension must carry the annotation's
```

Every expression a field receives has its dimension checked at compile time, with no cost to the compiled
document (`DocumentDimensions`):

| What is written | Its dimension |
|---|---|
| A bare number | Free: it takes the dimension of what it is added to, and is read in its field's own unit |
| `a * b`, `a / b` | The product or quotient of the two (`speed * 2s` is a length) |
| `a + b`, `a - b`, `a % b`, a comparison, `c ? a : b`, `minimum`, `maximum`, `clamp`, `hypotenuse` | The two must agree, or PUCK137 |
| `absolute`, `floor`, `ceiling`, `round` | Their argument's |
| `sine(x)`, `cosine(x)` | A pure number; `x` is an angle or a pure number, read in radians, or PUCK137 |
| `squareRoot(x)` | Half of `x`'s powers, when they are even |
| A name | What its `let` or argument infers as |
| Anything else (a member read, a record, an author's `function`, a collection builtin) | Unknown, never refused |

A value whose dimension is proven to differ from its field's is PUCK025 (`radius: 2m * 3m`, `angle: 4m/s`), and one
that carries a dimension into a model member that admits none is PUCK024. Each destination field's unit contract
(including compound dimensions such as `m/s` and `rad/s`) comes from its schema metadata (`[DocumentUnit]` on
`WorldModelShape`, carried through lowering by `WorldDocumentVocabulary.ClassifyDestination`), and special value
lowering (`hash`, `shade`, units) applies only where a value fills a model member with that contract—never inside a
plain compile-time `let` object. What a unit measures and is worth is `UnitConversion`'s, the one table, which a second
vocabulary reuses. A unit converts to its canonical unit where it is written: metres, seconds, lumens, candela, kelvin,
and an angle in degrees where its field holds degrees (`yawDegrees: 0.5rad`) and in radians everywhere else. An
argument to an author's `function` fills no field: it admits any dimension, converts there (an angle to radians), and
carries its dimension into the body, which is judged where the body fills a field (`walkableOver(..., districtReach, ...)`
in the city).

`schedule <row> in 250ms` reads its delay as the value `scheduleState(delaySeconds: 250ms)` takes, so it converts
against the same field and accepts the same expressions (a number, a template parameter, arithmetic); the two
spellings lower to one effect.

## Rewriting a source: `PuckSyntaxRewriter` and `puck migrate`

A change to the surface syntax is applied to the sources that use it by a
*migration*: one named rewrite over the syntax tree, run over a directory by
[`puck migrate`](cli.md#the-puck-dsl-verbs). Derive from
`Puck.Transpiler.Rewriting.PuckSyntaxRewriter`, override the hook for the node
kind being reshaped, and call the base method to descend:

```csharp
private sealed class CountsBecomeCalls : PuckSyntaxRewriter {
    protected override ExpressionNode RewriteExpression(ExpressionNode expression) =>
        (base.RewriteExpression(expression: expression) switch {
            IdentifierExpressionNode identifier when (identifier.Name == "zoneCount")
                => new CallExpressionNode(
                    Arguments: [new ArgumentNode(Name: null, Value: identifier)],
                    Name: "count"
                ),
            var other => other,
        });
}
```

The base hooks do nothing but descend, so a rewriter that overrides nothing is
the identity and answers the tree it was handed. A node whose children all come
back unchanged is kept as it stands, and a changed node is rebuilt with the
record `with` operator, so either way it keeps its own `SyntaxTrivia`—its
author's comments, blank-line runs, and line breaks. Because
the walk is over source rather than a lowered document, `let`, `template`,
`for`, `import` and units survive as themselves instead of as their
expansion; the printer writes the surviving `for` loop, not the rows it would
produce.

Two things raise `PuckRewriteException` rather than a diagnostic, because both
are defects in the rewrite instead of refusals about a source: a hook that
answers a typed position—a `template`'s body, a `transform`'s call—with a node
that position cannot hold; and a rewrite that replaces a value while keeping the
author's own text beside it. The descent cannot fall behind the tree: it is each
node's own `SyntaxNode.MapChildren`, generated from the node's declaration, and
a node without one does not build.

A `PuckMigration` wraps such a rewriter with the name `migrate` selects it by,
a one-line summary, and `ReshapedMembers`: the `/`-separated document member
paths the rewrite may change, where a `*` segment matches any one object key or
array index and a path covers everything beneath it. An empty list is the claim
a rewrite of the compile-time layer alone makes, since that layer is evaluated
away before the document exists. `migrate` compiles each source it would change
before and after, and holds the migration to the claim, so a rewrite that moves
an undeclared member is refused with the member named and nothing written.

A comment is not in the document, so no member declaration can speak for one. A
second verdict covers them: the comments of the migrated source, in reading
order, must equal the comments it started with, and a rewrite that drops, adds,
moves, or rewords one is refused by name unless it declares `ReshapesComments`.
The verdict is read off the tree the migrated text parses back to, so it covers
the printer as well as the rewrite. A rewrite that mints a fresh node in place
of one the author commented is the case to watch — carry the old node's
`Trivia` onto the new one:

```csharp
=> (property with { Value = new LiteralExpressionNode(Value: 480) { Trivia = property.Value.Trivia } }),
```

### What the descent reaches, and what it hands over whole

Every syntax-node child reaches a rewrite hook. Operand-bearing sugar nodes descend through
`OperandExpressionNode`; `RewriteOperandSyntax` reaches parsed names, accesses, calls and operators, and the
ordinary expression hook still reaches interpolation holes. The operand hook receives the position's form:
bracket contents are expressions and dot members are literal keys. A changed tree is printed with its rewritten atoms;
an unchanged tree keeps the author's spelling. A rewrite must keep `Syntax` and `Text` consistent.

The following members still carry their own text grammar and are handed over whole:

| Member | Carries |
|---|---|
| `CellSetDeclarationNode.Expression` | a `set`'s cell-set algebra |
| `PatternDeclarationNode.Attribute` | a pattern's source row |
| `LiteralExpressionNode.RawText` | the author's numeric spelling, which must change with its value |

`PatternDeclarationNode.Match` is the one child that is not a syntax node at all
(it is a `Puck.State.PatternNode`), so the descent has no hook for the match
algebra; a rewrite reshapes it by replacing the whole `Match` on the declaration
the statement hook hands it. Should any of these become a syntax node, the
descent reaches it from then on.

A rewrite that reads names takes scope from `SyntaxScopes.Binds`, which says what
each node binds for each of its children: override `PuckSyntaxRewriter.Within` to
rewrite a child differently from what encloses it, as the import rewriter does to
leave a parameter or a loop variable alone where it hides a library constant.

## Verification

The [runtime and delivery plan](../plans/runtime-and-delivery.md) and [its decisions](../decisions/runtime-and-delivery.md#release-evidence) hold the semantic-consistency decisions, regression combinations, and combined World release evidence required before further language growth.

Lowering keeps compile-time values immutable and borrows cached arrays for reads. Indexing one element does not
copy its containing array; a copy is made when a value enters output. `distinct` uses structural hashing and
retains the first occurrence. Objects compare independently of property order, and integer comparison, sorting,
group keys and integer functions preserve values above 2^53.

Constants and templates have lexical definition scopes. Function and template arguments capture the caller's loop or
lambda bindings; defaults can refer to earlier parameters. Each constant's unit conversion is checked separately for
each destination field. Duplicate declarations, missing or duplicate arguments, unknown templates, cyclic
bindings, integer overflow and non-finite numeric results produce diagnostics. Convenience compilation methods
throw when lowering reports errors, so callers cannot accidentally publish partial output.

`DocumentEvaluationBudget` bounds source size, collections, work and depth.
Copied strings charge their length. `PUCK047` identifies the limit hit before
the compiler continues the expansion or allocation. Both vocabulary emitters
accept a cancellation token. Raw and
interpolated string contents survive formatting unchanged, including indentation and blank lines. A source has one
layout, printed by `PuckPrinter`: `PuckPrinter.IndentWidth` (two) spaces per level, every block body on its own lines,
every array or object keeping the line breaks its author wrote, and a line that would pass `PuckPrinter.LineWidth` (120)
broken where the reader takes a line break as white space: inside a call's, array's or object's brackets, after an
operator, including a gate's `and` or `or`. Call arguments and declaration parameters stay together on one line
when they fit, including inline objects and arrays. If any item needs a line break or the list exceeds the width,
each item starts on its own line. An expression continues across a newline after an operator or inside
parentheses and brackets. The printer wraps a local's or an effect's long chain in parentheses. `puck format` and
the language server's formatting request use this layout. `puck decompile` writes world source directly so large
expanded documents can be written without a second parse.

There is no test project of this project's own: `tests/Puck.World.Transpiler.Tests` (parser, formatter, linter,
emitter, decompiler and LSP against `puck.world.definition.v1`) and `tests/Puck.GamingBricks.Transpiler.Tests` (compile and
decompile against `puck.cartridge.v1`) are the regression net for a change here—a core change is proven by
whichever of the two vocabularies it reaches.

## Documentation

- [Engine manual](../README.md)
- [Development](../development/README.md)
- [API reference](../api/index.md)
