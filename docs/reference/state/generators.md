# Generators and draw sites

Puck's randomness is authored and reproducible. A **generator** describes how to
choose a value; a **draw site** is the state row that receives the value and
remembers how far it has drawn. This article explains how to declare both, how a
site is seeded and resumed, what each source family draws, and how a rule or a
host fires a draw. After reading it, you can add dice, loot tables, shuffles, and
generated text to a world and know which values they will produce on every run.

## Share a distribution, keep separate histories

Two dice in the running card game share one six-sided distribution:

```puck
generators [
  {
    name: "d6"
    generator {
      source: UniformRange
      rangeMin: 1
      rangeMax: 6
    }
  }
]

state {
  world {
    slot rollRequested = 0
    row {
      name: "dieA"
      kind: "Int"
      draw { source: "d6" timing: "Event" }
    }
    row {
      name: "dieB"
      kind: "Int"
      draw { source: "d6" timing: "Event" }
    }
  }
}

rule roll {
  when rollRequested == 1
  mode: Edge
  generate(row: dieA)
}
```

`d6` is declared once in the document's `generators` section. Each die is a draw
site: a row with a `draw` facet naming the source. The sites share the source's
shape, and each keeps its own position. Rolling `dieA` doesn't advance `dieB`, and adding a
third site that names `d6` can't change the sequence either die produces.

The following diagram shows what each site combines to produce its values:

```mermaid
flowchart LR
    Source["Generator: outcomes and weights"] --> A["Draw site dieA"]
    Source --> B["Draw site dieB"]
    Seed["Seed inputs and the site's identity"] --> A
    Seed --> B
    A --> StateA["dieA's value, cursor, and drawn masks"]
    B --> StateB["dieB's value, cursor, and drawn masks"]
```

A site's value, its **cursor** (how many raw generator words it has consumed, including rejections), and its
**drawn masks** (which entries it has used up) live in the arena beside the row.
The source holds no position at all.

## Declare a source

A `Draw` facet names either `source` (a `GeneratorRow` in the
document's `generators` section) or `generator` (an inline source). Both forms
compile to the same `StateGenerator` record, so every source can be written
either way:

```puck
row {
  name: "startingGold"
  kind: "Int"
  draw {
    generator {
      source: "UniformRange"
      rangeMin: 10
      rangeMax: 20
    }
  }
}
```

A document declares at most 256 named sources. A reference that names a source
that doesn't exist, a source whose output the site's kind can't hold, or a source
the site's timing can't drive is refused when the document is validated.

The two forms differ in one practical way. The arena sizes a site's mask storage
from its declaration, and it doesn't read the `generators` section, so a site
that names a source reserves room for the maximum of 256 drawn masks (8 KiB),
while an inline source reserves only the masks it can use.

## Source families

`GeneratorSource` names one of six shapes. Each reads its own fields and
refuses fields that belong to another shape.

| Source | Fields | Writes | Advances per sample | Can exhaust |
|---|---|---|---|---|
| `Markov` | `start`, `bound`, `contexts`, `mode` | `Text` | 2 per token, rarely more | Yes, per context |
| `UniformRange` | `rangeMin`, `rangeMax`, `mode` | `Int` or `Fixed` | 1 to 64 (1 in spread modes); refuses if every word rejects | No |
| `UniformPlane` | `rangeMin`, `rangeMax`, `mode` | `Int` (packed `pair(x, y)`) | 2 to 128 (1 in spread modes) | No |
| `WeightedNumeric` | `weighted`, `mode` | `Int` or `Fixed` | 2, rarely more (1 in spread modes) | Yes (except spread modes) |
| `StreamDraw` | `mode` | `Int` or `Fixed` | 1 | No |
| `SymmetryOrbit` | `ring`, or `node` with optional `word`; `mode` | `Int` or `Fixed` | 2, rarely more (1 in spread modes) | Yes (except spread modes) |

A Markov source writes a `Text` site, `UniformPlane` writes an `Int` site (a
packed pair unpacked with `pairX`/`pairY`), and every other source writes an
`Int` or `Fixed` site. `GeneratorEngine.TryCheckTargetKind` makes that check,
and document validation, a rule's `generate` at compile time, the boot
resolver, and the live draw all call it, so they can't disagree.

- **`UniformRange`** draws one value from the closed range `rangeMin..rangeMax`.
  Both bounds are present or neither, both lie in the signed 32-bit range, and
  both are in the destination's raw encoding (raw Q48.16 bits for a `Fixed`
  site), because a source isn't bound to one site's kind.
- **`UniformPlane`** draws a 2D point `(x, y)` in `[rangeMin, rangeMax]^2`
  packed as `pair(x, y)` (within `±ExpressionArithmetic.MaxPairComponent`).
  Paired with `mode: Stratified` it draws from a digitally shifted Sobol
  `(0, 2)`-net (`DigitalNetSampler`), placing one point in every aligned dyadic
  sub-square (for example all 16 cells of a 4×4 grid over the first 16 draws);
  with `mode: LowDiscrepancy` it draws from the golden-ratio `LowDiscrepancy.R2`
  sequence.
- **`WeightedNumeric`** draws one of its `weighted` outcomes (alias table in
  `WithReplacement` / without-replacement modes, inverse-CDF over cumulative
  weights via `PartitionPoint.Of` in `LowDiscrepancy` / `Stratified` modes so
  bounded-gap and dyadic stratification hold directly on weighted drops). Each
  outcome has a raw `value`, a `weight` (at least one nonzero), and an optional
  `multiplicity`. It declares at most 256 outcomes.
- **`StreamDraw`** is one raw, unshaped 32-bit draw widened into the site's raw
  value, or a spread permutation generator when paired with `LowDiscrepancy` or
  `Stratified`. It's the entropy a [shuffle or random transfer](transforms.md#shuffle)
  samples.
- **`SymmetryOrbit`** draws one node of the symmetry lattice: one of the 30 nodes
  of `ring` (0 to 7), or the orbit of `node` (0 to 239) under `word`, a list of
  one to eight mirror nodes. With no word, the orbit is the node's ring. An `Int`
  site stores the node index; a `Fixed` site stores it as a whole number, the
  phase a cycle trait reads.

### Evenly spread modes (`LowDiscrepancy` and `Stratified`)

Beside `WithReplacement`, `WithoutReplacement`, and `RestartOnExhaustion`,
numeric sources (`UniformRange`, `UniformPlane`, `WeightedNumeric`,
`StreamDraw`, `SymmetryOrbit`) accept two evenly spread modes whose cursor is
persisted in the arena just like any other draw stream:

- **`LowDiscrepancy`** (`Puck.Maths.LowDiscrepancy.R1` / `R2`): minimizes long
  dry streaks on any prefix length (a 10%-rare drop hits almost once every 10
  draws with a very tight maximum gap), ideal for pity-free loot tables and
  streaming spawn spacing.
- **`Stratified`** (`Puck.Maths.DigitalNetSampler` + `StratifiedShuffle`):
  guarantees exact dyadic stratification on every aligned power-of-two block
  (every `2^k` draws hits every `1/2^k` sub-interval or 2D sub-square once),
  ideal for 2D spawn grids, balanced waves, and spread dealer shuffles.

Because consecutive draws in spread modes are intentionally negatively
correlated, single-draw marginal odds (`odds(..., 1)`) remain exact while
multi-draw independent sums (`odds(..., k > 1)`) are refused.

### Generate text with a Markov source

A Markov source walks weighted transitions between named contexts:

```puck
generators [
  {
    name: "greeting"
    generator {
      source: Markov
      start: open
      bound: 4
      contexts [
        {
          key: open
          alternatives [
            { token: "Well" weight: 1 next: who }
            { token: "Oh" weight: 2 next: who }
          ]
        }
        {
          key: who
          alternatives [
            { token: "traveller." weight: 1 next: end }
            { token: "friend." weight: 1 next: end }
          ]
        }
        { key: end }
      ]
    }
  }
]
```

One emission starts at `start`. In each context it picks an alternative by
weight, appends the alternative's token, and moves to its `next` context. A
context with no alternatives is terminal and ends the emission. The tokens are
joined with single spaces, so this source writes text such as `Oh friend.` into
a `Text` site. The current context is all the walk remembers, so a chain that
needs more history encodes it in its context keys.

Each token consumes two raw words (more only on the 2^-32 threshold word, which
adds an exact wide draw), so an emission of three tokens normally advances the
cursor by six. A walk that has emitted `bound` tokens (1 to 256) without reaching a
terminal context refuses the whole emission rather than truncating it. A source
holds at most 64 contexts, a context at most 256 alternatives, and a token at
most 64 characters; the joined text is bounded by the row's text ceiling.

### The range source's mapping

`UniformRange` uses the shared Maths Lemire sampler. For a range of `n`
values, a word's product with `n` supplies the candidate in its high 32 bits;
the low bits must be at least `2^32 mod n`, otherwise that word is rejected.
Every accepted outcome has the same number of raw preimages. Singleton and
power-of-two ranges accept the first word; the full signed 32-bit range uses
one raw word directly. Endpoints are inclusive.

Every rejected word consumes a raw advance. A bounded result attempts at most
`GeneratorCapacity.MaxBoundedAttempts` (64) words; exhausting this priced work
budget refuses the operation, with no biased fallback. Gameplay and cursor
writes rewind together in the caller's journal scope.

## Seeds, cursors, and seeking

Every site draws from its own `Pcg32XshRr` stream. `GeneratorEngine.ComputeSeedState`
folds four rungs, in order, into the stream's starting state:

1. an engine constant that no document can change, so these streams can't
   collide with another seeded system over the same document values;
1. the document seed, the author's lever for rerolling every site at once (in
   Puck.World, `generation.worldSeed`);
1. the running instance's identity, so several instances of one document draw
   differently while each stays reproducible;
1. the site descriptor, which separates one site from another.

Each text rung is folded with its length first, so no two different rung
sequences produce the same input. The stream id comes from the site descriptor
alone (`ComputeStreamId`), masked to 16 bits; two sites that share a stream id
still have different seeds.

The site descriptor is the site's **identity**, which stays the same when other
sites come and go. A position in a list would move whenever a site is added,
removed, or settled, silently re-pointing a live site's stream while its cursor
kept counting. `ArenaEffectHost.DrawSite` reads the site table the host was
constructed with (its `sites` parameter), or the row's catalog name when there's
no table. Every host that draws for one document, including a search host, takes
the same table, so a site draws the same stream wherever it fires. Puck.World
builds its table with `WorldDrawSites.Of`, which names a document row's site
`state.<row>` so it can't collide with a site of another kind.

A host folds its seeds once, when it's built: `ArenaDrawSeeds` folds the first
three rungs once and each site descriptor once, and keeps each site's
`DrawSeed` (its starting state and stream id) by catalog ordinal. A draw reads
that pair instead of hashing the instance identity and the descriptor again, so
its cost doesn't depend on how long either string is.
`GeneratorEngine.ComputeDrawSeed` returns the same pair for one site.

**Seeking.** The persisted cursor counts raw advances from zero for every source,
including rejected words. A resume jumps directly to `skip + cursor`; earlier
results are never replayed. `skip` is an authored non-negative raw-word offset
and never changes the persisted cursor. After a successful draw, add the
reported `FireResult.Advances`, rather than a result or token count. A weighted
or orbit result uses two words, and a Markov emission two per token, plus the
raw words of one exact wide draw whenever a draw's second word equals its
column's threshold (probability 2^-32); the reported count includes them.

## Decide what exhaustion means

`WeightedNumeric`, `SymmetryOrbit`, and each context of a `Markov` source draw
from a set of **units**. An entry contributes `multiplicity` units (one by
default), and a set holds at most 256 units. The `mode` says what drawing does to
that set, and it defaults to `WithReplacement`:

| Mode | After a unit is drawn | When every unit is drawn |
|---|---|---|
| `WithReplacement` | It stays available; a multiplicity only scales its weight. | The set never exhausts. |
| `WithoutReplacement` | It's marked drawn for this pass. | The emission refuses. |
| `RestartOnExhaustion` | It's marked drawn for this pass. | The mask clears and the draw continues from the full set in the same emission: a shuffle bag. |

The marks are the site's **drawn masks**, each a `ClosedBitset256` with one bit
per unit: one mask per context for an exhausting Markov source, and one for an
exhausting numeric or orbit source. A mask records every unit consumed in the
current pass, so two sites can show the same value and still have different
possible next draws. Persist the masks with the cursor and the value; the arena
does this for you. A site that reserves fewer masks than its source
needs refuses to draw.

An exhausting draw costs the same as any other, whether it draws from the
full set or from the undrawn remainder, and reports its advances the same way,
so the cursor stays exact.

## Choose when a site draws

A site's `timing` is a `DrawTiming`:

| Timing | First fill | Later redraws |
|---|---|---|
| `Boot` (the default) | Draws once. | Refused. The value is settled. |
| `TickPeriod` | Draws once. | Allowed through `generate`. |
| `Event` | Draws once. | Allowed through `generate`. |

**First fill** is the host's job. Puck.World draws every site once when a world
instance first fills its state (at load, or at a fresh `world.instance.start`)
and settles a `Boot` site into a literal, which is why a `Boot` site has no
cursor left to advance ([State in Puck.World](worlds.md) covers the world's
side). `TickPeriod` and `Event` behave the same; they record the author's
intent. Neither installs a scheduler: an ordinary rule decides when a period has
passed (`$tick >= nextRoll`) or an event has happened.

## Draw from a rule

The `generate` effect redraws one site. It names only the row, because a site's
source is its own facet:

```puck
rule roll {
  when rollRequested == 1
  mode: Edge
  generate(row: dieA)
}
```

The compiler refuses `generate` with `RuleRefusal.GeneratorUnknown` when the row
declares no draw, when the site's timing is `Boot`, or when its source doesn't
resolve, and with `StateCellUnaddressable` when the source can't write the row's
kind. At runtime, the effect reaches the host as a `Mutation` of kind
`MutationKind.Generate`. The host resolves the source, fires one emission, and
installs the value, the advanced cursor, and the updated masks together.
`ArenaEffectHost` writes the value into the site's slot cell. A draw always
counts as movement, even when it repeats the value the cell already held,
because the cursor moved.

Because the cursor and masks are ordinary arena state, a draw inside a firing
that rewinds is rewound with it: the next draw produces the same value again.
The same holds for a draw inside a transaction's failed savepoint.

A host decides how an emission lands on other kinds of site. Puck.World also
supports keyed sites, which draw one sample per cell in ordinal key-name order, and board rows painted by
a draw; see [State in Puck.World](worlds.md).

## Fire a draw from C#

`GeneratorEngine` is a pure function of what you give it. This fragment rolls a
six-sided die three times at one site:

```csharp
var d6 = new StateGenerator(Source: GeneratorSource.UniformRange, RangeMin: 1, RangeMax: 6);
var seed = GeneratorEngine.ComputeSeedState(documentSeed: 42UL, instanceIdentity: "table-1", site: "dieA");
var stream = GeneratorEngine.ComputeStreamId(site: "dieA");

var cursor = 0L;
for (var sample = 0; sample < 3; sample++)
{
    if (GeneratorEngine.TryFire(
            generator: d6, targetKind: CellKind.Int, seedState: seed, stream: stream,
            cursor: cursor, masks: null, result: out var roll, reason: out var reason))
    {
        Console.WriteLine($"roll {sample}: {roll.Numeric}");
        cursor += roll.Advances;
    }
}
```

`TryFire` returns a `FireResult`: the text or the number, the raw advances consumed
(the cursor delta), and the masks to persist. Running it again
with the same inputs prints the same three rolls. `ArenaDraws.TryFire` does the
same against an arena, from the site's `DrawSeed`: it reads the site's cursor and masks from the arena's
columns, draws, and writes the advanced cursor and masks back through the arena.
It doesn't write the drawn value; install `result.Numeric` or `result.Text` into
the site's cell yourself. Call it inside a journal scope when the draw should
rewind with a refusal.

`GeneratorEngine.TryResolveSource` resolves a `Draw` to its source; validation
and every firing path share that resolution. `MasksAfter` says which masks a site keeps after an
emission, so a site whose source stops exhausting sheds the masks its previous
source left.

## Draw a whole field at once

`GeneratorEngine.TryFireBatch` fills a span with consecutive samples of a
numeric source: cell *k* receives the sample the next successful single draw would
produce, threading its reported raw cursor delta, with an exhausting source's mask threaded from cell to cell. One pass
over a field is one run of the site's stream. `TryAdvanceBatch` consumes the same
samples without writing values, to compute the masks a pass leaves, and
`TryCheckBatchCapacity` checks that a pass can complete from the current masks.
Both batch methods return the raw advances consumed. Persist that delta with
the masks; the result count alone cannot locate the next draw. A Markov source
is refused in a batch.

When the number of samples isn't known in advance, open a stream instead.
`ArenaDraws.TryOpen` seeks the site once at the cursor the arena holds and
returns a `GeneratorEngine.DrawStream`; each `TryNext` draws the next sample and records its actual raw advances, and
`ArenaDraws.TryClose` stores the advanced cursor and masks. Nothing is written
between the open and the close. A random `transfer` and a `shuffle` draw
through a stream, so a 104-card shuffle seeks once and makes 103 bounded selections,
plus any rejected words. An extended source draws in place from its cached generator, so no other
draw of the same source may run while its stream is open.

## Keep draws private

Declare `privateStream: true` on an `Int` site over a `StreamDraw` source
drawn `WithReplacement`. The authority installs the site's stream before
its first fill. An ordinary row edit preserves it. Changing the draw
declaration installs a fresh stream for the new declaration. The authored schema
refuses `draw.secret`, including on operator row writes. Observers see the
declaration and can price its work.

A world receives a random 256-bit seed at authority installation. Each new private site takes the next installation ordinal, the nonsecret address its recorded words are filed under; the ordinal never enters the words, so composing another private draw moves no site. A stream installed into a running document (a changed declaration, or a site removed and declared again) takes a fresh ordinal and starts a new generation, so it never replays the words its site already spent. A matching row edit retains the live cursor and masks. A file reload restores the positions in the saved document under a fresh generation.

Each local boot and fenced hosted activation creates its seed in memory. A saved document owns the current cells, masks and cursors. Opening it on another machine installs a fresh stream at those positions. When saving into an existing private-draw `.puck` source, `world.save` writes authored edits into the source tree, keeps its authored initial state, and replaces one adjacent `.puck.save.world.json` snapshot containing the deck and hands together. Open that snapshot explicitly to resume. A new `.puck` target refers directly to its snapshot as a basis.

Each private word is an HMAC-SHA256 sample addressed by the site's public seed and stream (the seed ladder, keyed by the site's descriptor) and its cursor, under the generation's key. A rewind retires the previous generation. Hosted journal recovery, whole-session replay and scoped replay use the words captured at the original addresses. An exhausting generator's mask or a deck's remaining tokens exclude previously dealt entries. A with-replacement stream may emit the same numeric value again.

Search treats private samples as unknown. Only explicit authoring previews use the deterministic preview sampler. Private sites support neither skip nor an extended table.

## Extend a source's equidistribution

A source's `extended` facet replaces its self-seeded generator with a
`Pcg32Extended` table of `k` words, a power of two from 2 to 4,096. A site
drawing from it is equidistributed in *k* dimensions rather than one. You author
either the whole `table`, or a `script` of up to `k` values in the source's own
output space that becomes the site's first draws, in order, after which the site
continues like a normally seeded one. Only `StreamDraw` and `UniformRange` accept
a script, because only they map one wanted value back to one accepted raw draw. The
inverse range mapping chooses a word outside the rejection window, including
for the lowest scripted endpoint, so each scripted value costs exactly one
advance. The
engine caches the built generator beside the cursor it matches, so a site drawn
every tick draws in place without rebuilding the table.

## Enumerate what a source can produce

`TryEnumerateOutcomes` returns every distinct value a numeric source can
produce, and `TryEnumerateEmissions` every distinct text a Markov source can
produce, independent of seed, cursor, and masks. Weights aren't read, so a
zero-weight entry still counts as possible. Both refuse rather than truncate: an
enumeration past its ceiling, a Markov graph with a cycle, and a `StreamDraw`
source (whose band is the whole 32-bit range) each refuse with a reason. Analysis
tools use these to prove what a drawn field can hold.

## Draws and search

A search judge evaluates rules against candidate positions inside a scope it
always rewinds. A `generate` inside a judge fires against the candidate and is
rewound with it, so the live site's cursor is untouched when the search ends.
That draw doesn't predict the live one; in Puck.World the search host names its
sites differently from the live host.

To reason about what a draw might produce, a search job declares a **chance
row**: its own `UniformRange` or `WeightedNumeric` generator is baked into a
bounded outcome table, and the search evaluates each outcome with its weight
instead of sampling. [Search](search.md) describes chance nodes.

## Penrose patches

`PenrosePatch` cuts a connected patch out of a Penrose rhomb tiling. `TryDraw`
picks the start tile with a `UniformRange` draw on the site's own seed ladder and
grows the patch breadth-first to the requested tile count, so one seed yields one
board. A patch answers each tile's rhomb kind, the two ribbons running through
it, and the thin chain it belongs to, and it can emit each of those as a
generated board row. `TryDescribe` describes a tiling's whole patch without a
draw. It lives in this project because it needs both the tiling generator and
the seed ladder.

## Tables

`Puck.State.Generators` also holds `TableDocument` and `CompiledTable`, the
static lookup tables a document pins and a rule reads with `$table:`.
[Reads and expressions](expressions.md) describes them.

## Limitations

- **Bounded sources.** A document declares at most 256 sources; a Markov source
  at most 64 contexts of 256 alternatives each and 256 tokens per emission; a
  weighted source at most 256 outcomes; a range bound fits in 32 bits; and a
  drawn set holds at most 256 units.
- **Timing is intent.** `TickPeriod` and `Event` don't schedule anything; a rule
  must fire `generate`.
- **One value per emission.** A library host writes a site's slot cell. Keyed and
  board sites depend on the host.
- **Secrets are narrow.** Only an `Int` `StreamDraw` site drawn with replacement
  can be private.

For the reasoning behind raw-word cursors and the 256-unit masks, see [State
and the authoring language: decisions](../../decisions/state-and-language.md).

## Key types

| Type | Project | Purpose |
|---|---|---|
| `Draw`, `DrawTiming` | `Puck.State` | A draw site's facet and when it may draw. |
| `StateGenerator`, `GeneratorRow`, `GeneratorSource`, `GeneratorMode` | `Puck.State` | An authored source, its named row, its shape, and how it consumes entries. |
| `GeneratorContext`, `GeneratorAlternative`, `GeneratorWeightedNumeric`, `GeneratorExtended` | `Puck.State` | The parts of a source. |
| `GeneratorCapacity` | `Puck.State` | The source ceilings. |
| `ClosedBitset256` | `Puck.State` | A drawn mask or an in-memory site key. |
| `GeneratorEngine`, `GeneratorEngine.DrawStream` | `Puck.State.Generators` | Seeding, seeking, every source's emission, and a site's samples drawn in order after one seek. |
| `DrawSeed`, `ArenaDrawSeeds` | `Puck.State.Generators` | A site's starting state and stream id, and a host's table of them folded once. |
| `ArenaDraws` | `Puck.State.Generators` | A site's cursor and masks read from and written to the arena. |
| `PenrosePatch` | `Puck.State.Generators` | Seeded Penrose tiling patches. |
| `TableDocument`, `CompiledTable` | `Puck.State.Generators` | Pinned lookup tables. |

## Next steps

- [State transforms](transforms.md): shuffle a pile or transfer a random card
  with a stream draw site.
- [Rules and firing](rules.md): gate a redraw on a clock or an event.
- [Search](search.md): plan moves over the outcomes of a chance row.
