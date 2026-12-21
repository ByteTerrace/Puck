# A `let` without a type: it stands for its expression

A note for judges. Nothing in it is built. It reworks the note on operand-typed lets (steam-lets 5dbccb814d), which two judges (Codex and
Gemini, at ae17d7e006) sent back. Two more judges read the first rework. One said accept with changes, the other rework, with
counterexamples tested on today's compiler. This draft takes in both; the last section says what moved. It answers the owner's question of
21:53 in its second section.

**In one sentence:** an untyped `let` of exact-width arithmetic stands for its expression. Each read gives what the expression would give
written there, or both are refused.

## The rule

**Which lets.** It covers an untyped `let` without `else`, whose initializer is a ring tree: `+`, `-`, `*`, unary `-` and parentheses over
names and literals, all of one whole-number type T. A literal takes T and must fit it. Its type is **W = T**, today's type, which no range
changes.

Today's meaning stays for:
- a tree with mixed operand types, which is T001 today, not `i64`;
- a tree of literals only;
- any other operator inside (`/ % >> & | min max abs if`, calls, conversions);
- `var`;
- shaders;
- fixed point, which rounds at names.

Its **value is exact**. A read of the name gives:

- **at a place of exact width** (spec/lang.md, "Exact width": a comparison, an index, a slice end, before `else`): the exact value, as
  the inline expression gives there;
- **where `wrap` is active at the read** (inside `wrap(...)`, and not switched off by a comparison, an index, a call, `min`, `max`, `clamp`
  or `abs` in between, the checker's own `wrapping`): the value wrapped to W. For a ring tree, wrapping each operation and wrapping the
  exact result agree, so this is what the inline expression gives there;
- **everywhere else:** the value, which must fit W, proved or refused. That is today's rule.
  - "Everywhere else" means arguments, returns, stores, conversions (`u64(d)`), `| ^`, `<<`, `lzcnt`, `tzcnt`, `popcount`, `bswap`,
    `rotl`, `rotr`, `~`, `sat`, `bits(T)` and a generic's `T`, `for` bounds, members and `+=`.
  - Inline, those take `n - 9` only where it fits `u32` too. `return n - 9 + 10` is refused today, and so is `return d + 10`.

A one-name `let q = d` stands for the same expression: q is d.

**An `else` must not flip meaning.** If an untyped `let` of a ring tree has an `else` and its value may leave W, it must say its type.
The fix offered is `let d: u32 = n - 9 else { ... }`. Without the type, adding or removing the `else` would turn an exact name into a
checked one. Today's std has none.

**Bits.** Past W, the value counts against `Formula.MostBits` (256), as an exact comparison does. It is held in words past 128 bits only
where the steam-one rule lets a value pass 128 bits: on a comparison's spine. That extends steam-one's "such a value stands only there" to
a name read only there. steam-one f7366261a8 is a prerequisite.

## Machine width: the owner's question

The owner asked whether a let's machine width may follow range facts while its type does not. Yes. The machine width is one function
f(W, range, demand), the same for the name and for the inline text:

- **Read only by W-reads** (under `wrap`, or where it must fit W): computed in W, as inline `wrap(a * b)` is, even over `u32x4` lanes at
  full range.
- **Read at a place of exact width, with a range that fits W:** W. That is every program accepted today, so no byte moves.
- **Read at a place of exact width, with a range past W:** the width that place picks inline. That is the `Wider` ladder (`i64`, `u64`,
  `i128`, `u128`; never narrower than W, Checker.Expressions.cs:1687), then words past 128 bits. Over lanes it is rebuilt lane by lane
  (`Exacted`).

**Re-emitted, not held.** Past W, a name whose operands cannot change before the read is re-emitted at each exact read as its formula, as
the inline text is. It is held only where an operand may change in between, and then the hold is the author's visible choice. Within W it
is held as today. So an extraction cannot add live ranges or registers against the inline form, which a held `u64x4` past W would: four
i128 pairs live across the code.

**Held within one read of a chain.** Where one read's expression names a standing `let` more than once, through the `let`s between, that one
is worked out once for the read, in the width it has there, past 128 bits in words. So the time to check a chain and its code grow with
its lines, not with the text they stand for. The law `front/lets-chains` holds chains 40 deep to that, to exact answers, and to no
higher price on either core than the same chain where each `let` says a type.

Ranges then decide code, and never a type, a refusal elsewhere, or an answer.

## The cases

For `n: u32 in 0..=9`, `let d = n - 9`:

| inline, accepted today | after the `let` |
|---|---|
| `if n - 9 < 0` | `if d < 0`: exact, the same |
| `wrap(n - 9) > 0` at n = 3: true | `wrap(d) > 0`: wrap active at the read, 2^32 − 6, true; `return wrap(d)` is `u32` |
| `wrap((n - 9) / 2)`: 2147483645 | `wrap(d / 2)`: wrap is active at d, so 2147483645 |
| `wrap(if n - 9 < 0 then 1u32 else 2u32)`: 1 | the comparison switches wrap off: d is exact, 1 |
| `wrap(table[n - 9 + 9] + 1)` | the index switches wrap off: d is exact, the same element |
| `lzcnt(n - 9)`, `return n - 9 + 10`, `g(x = n - 9 + 10)`: refused | `lzcnt(d)`, `return d + 10`, `g(x = d + 10)`: must fit W, refused alike |

Cases now outside the rule:
- `let e = (n - 9) / 2 + 1` is not a ring tree, so it keeps today's rule (refused while `n - 9` may leave `u32`). This was the
  counterexample to wrapping first.
- `u32 + i64` is T001 today, and stays so.
- `i128 + u128` has no single type, so today's refusal stays.
- `n + (-1)`: the literal must fit `u32`, so it is refused, as inline under `wrap`.

For `a, b: u32 in 1..10`, `let s = a + b`: `s` fits W, so every read (`lzcnt`, `bits(T)`, `sat`, `<<`, lanes) is today's, byte for byte.
In a generic, `let d = b - r` has W = T in each version.

## What authors and std pay

- **Nothing accepted today changes:** a let accepted today is proved to fit W, and every read of a value that fits W is today's.
- **std:** one judge's count, from the script in the judges' scratch folder: about 70 untyped `let`s of whole-number `+ - *` in std,
  `zorder.puck:54-56`, `boots.puck:44`, `bytes.puck:56`, `primes.puck:71` and `bits.puck:82` among them. None observes any difference.
  The width-observing reads among them (`sat(u64(boot.bytes) - at)` at boots.puck:45, `2 << k` at bits.puck:83, `bit` as a shift count at
  primes.puck:71) all read values that fit W.
- **Newly accepted:** `let d = n - 9` with d exact; and a name for a wide intermediate read by comparisons, `let det = a * d - b * c` over
  `i64` (segments.puck:229 builds one).
- **Diagnostics:**
  - hover: `d: u32 = n - 9, exact −9..=0 (past u32 where read exactly)`;
  - a refusal of `lzcnt(d)`: it names the `let` and its range, and offers `wrap(d)`, a guard, or `let d: i64 = n - 9`;
  - `puckc ask` shows the same.

## Laws

- **Corpus:** std and the worlds compiled by today's checker and the new one give identical bytes.
- **Extraction, both directions:** for each ring sub-expression moved into an untyped `let`:
  - where both forms are accepted, they give the same value on the cases;
  - where the inline form is accepted, the `let` form is too;
  - where only the `let` form is accepted, its value is the exact value the inline expression has at that place.
  - The case records which branch ran, so a fallback is told from a value.
- **Cost:** for each extraction both forms accept, per core (Zen 2 and Zen 4):
  - the instruction count of the compiled function and its spills are equal for a name that fits W;
  - they are no greater for one past W.
  - Not prices: the model prices from one alignment, and its noise is larger than the effect.
- **Width:** the same body under narrower parameter ranges gives the same types, and the same bytes where values fit.
- **Generator:**
  - every node, not the first eight; members and qualified calls;
  - no hoisting out of the arms of `and`, `or` or `if`;
  - lets read several times, far from their definition;
  - `u8`, `u16`, `u32`, `u64` and `i128` operands drawn over the full range, high bits set (`rng.Next()` never sets bit 31);
  - std examples as cases.
- **Directed twins:**
  - `wrap((n-9)/2)` and the quotient moved whole;
  - `wrap((n-9)/2 + 1)` and `wrap((n-9)%4 + 0)`, which are outside the rule;
  - `wrap(if n-9 < 0 ...)`, `wrap(table[n-9+9] + 1)` and `wrap(min(n-9, 5))`;
  - `lzcnt`, `tzcnt`, `bswap`, `rotl`, `~`, `<<` and `sat` on a name that fits W;
  - `bits(T)` and `~T(0)` in a generic;
  - `n + (-1)` under `wrap`, the mixed `u32 + u64 in 0..10`, and `let q = d`.
- **Plants, each of which must fail:**
  1. wrap applied under a comparison, an index, an argument or `min`;
  2. wrap first on a tree with `/`, `%` or `>>`;
  3. an argument, return or store taken as exact;
  4. W taken from `Meeting`, so a range flips it;
  5. `var` made exact;
  6. a negative exact value held unsigned, or shifted logically;
  7. a value past W held across a loop where it should be re-emitted (spills appear);
  8. an `else` that turns the binding exact;
  9. inputs without high bits, which hide a dropped carry on `big + big`.

## What this draft changed

**One judge (soundness, tested on today's compiler):**
- wrap only where the checker's `wrapping` is active at the read;
- the rule only for ring trees;
- the spec's list of exact-width places, not arguments, returns and stores;
- every other read must fit W;
- `var` excluded;
- W only from one type (`u32 + i64` is T001 today, and `Meeting` would let ranges flip W);
- literals must fit W;
- `i128 + u128` stays refused;
- demand-driven machine width;
- a corpus law for bytes;
- the law in both directions, and seven plants.

**The other judge (ergonomics and cost):**
- one sentence first;
- re-emitted rather than held past W;
- the width as one function for the name and the inline text;
- the dependency on steam-one stated;
- `else` requires a type where the value may leave W;
- diagnostics;
- instruction and spill counts in place of a 2% price;
- `bits.puck:82`, not `:53`;
- the 256-bit ceiling.

## Where this stopped

- Nothing is built. steam-one (proposal 1 of design/wide.md) must land first for values past 128 bits.
- **The checker:** an untyped `let` of a ring tree of one type without `else` keeps W and its formula. A read takes it exactly at
  exact-width places, wrapped under active `wrap`, and checked against W elsewhere.
- **Lowering:** re-emit past W where operands cannot change, and hold otherwise.
- **Knuth D:** deferred with the lead's agreement. Lowering's `Divide` divides a numerator past 128 bits by a multi-word divisor in a bit
  loop (`Lower/Formulas.cs`, the `division` loop). Nothing in the std or the worlds reaches it today: a variable divisor rounds first and
  stays within a word. A division of a wide exact value by a divisor past 64 bits would reach it.
