# A `let` without a type: its operands' type, an exact value

A note for judges. Nothing in it is built. It reworks the note on operand-typed lets (steam-lets 5dbccb814d), which both judges sent back
(Codex and Gemini, at ae17d7e006). It also answers the owner's question of 21:53: may a let's machine width follow range facts while its
type does not? Yes, and below is how.

## The rule

An untyped `let` without an `else`, whose initializer is a whole-number `+`, `-` or `*`, has two things.

- **A type W: the type its operands meet in.** For `n: u32`, `n - 9` gives `u32`, and `u32 + i64` gives `i64`. This is exactly the type
  such a `let` has today, and no range ever changes it. Codex: "keep operand-based inference".
- **An exact value.** `let d = n - 9` at `n = 3` holds −6, as the inline `n - 9` does at a place of exact width (spec/lang.md, "Exact
  width").

Reads of the name follow from those two.

- **Where exact width holds:** comparisons, indices, slice ends, arguments, returns, stores and before `else`. The value is exact, and a
  place checks that it fits, as it does inline.
- **Inside `wrap(...)`: the value wrapped to W first.** Inline, `wrap` keeps the low bits of every `+ - *` inside it, so `n - 9` within
  `wrap(...)` is already 2^32 − 6. The read gives what the extracted text gave there.
- **For an operation that observes a width:** `lzcnt`, `tzcnt`, `popcount`, `bswap`, `rotl`, `rotr`, `~`, `<<`, `sat`, `bits(T)`, and a
  generic's `T` inferred from it. The operation sees W, and needs the value to fit W (proved, or refused), as the same operation does on
  the inline expression.

So a read gives what the inline expression gives in that place, or both are refused.

Two kinds of `let` keep today's meaning:
- **A `let` with an `else`.** `let d = n - 9 else { return 7 }` takes the branch where the value leaves W; an exact binding would never take
  it, which would change an answer.
- **A `let` of anything else:** a call, a conversion, `/ % >> & |`, or one name.

Fixed point is untouched: its `let`s round at names. So is shader code.

**Machine width.** A value that fits W is held in W. That covers every program the checker accepts today, whose `let`s are proved to fit
their type, so their bytes do not change. A value that may leave W is held in the narrowest form that holds its range: a wider type, or
words past 128 bits (proposal 1 of design/wide.md, `steam-one`). Exact width at a place chooses its width the same way inline. Ranges then
decide code, and never a type, a refusal elsewhere, or an answer.

## The owner's question, and the judges' two shapes

- **Type from operands:** yes. W is today's type, so no range moves it. A generic's `T` and every width-observing operation see W, and
  answer as they do inline.
- **Machine width from ranges:** yes, but only past W. Where the value fits W, the machine width is W. A value that may leave W was
  refused before. Now it is held as wide as its range needs, as the inline expression is at its place. So an extraction cannot halve lane
  packing or double register pressure against the inline form: both compute at the same width. The law below checks that, with prices on
  both cores.
- **Codex** asked for one operand width inline and after extraction, or refusal of the ambiguous use. W gives the width, and the wrap rule
  gives the same answer in every case the judges named.
- **Gemini's first shape** keeps operand width and refuses values past it. That is today's language: `let d = n - 9` stays refused, and the
  author writes `let d: i64 = n - 9`. The note keeps W but lets the value pass it, as inline exact width does.
- **Gemini's second shape** has no width and refuses every width-observing operation until a conversion. Reads such as `wrap(s)`,
  `lzcnt(s)` or `bits(T)` on a `let` accepted today would then be refused. lang.md promises that a later compiler accepts what an earlier
  one did, so that breaks.

## The judges' cases, under the rule

For `a, b: u32 in 1..10`, `n: u32 in 0..=9`, and `let s = a + b`, `let d = n - 9`:

| case | inline | after the `let` |
|---|---|---|
| `wrap(a + b) < 2000000000` | wraps mod 2^32 | `wrap(s)`: W = `u32`, mod 2^32, the same |
| `wrap(n - 9) > 0` at n = 3 | 2^32 − 6, true | `wrap(d)` = 2^32 − 6, true; its type is `u32`, so `return wrap(d)` as `u32` holds (no T001) |
| `wrap((n - 9) / 2)` at n = 3 | 2147483645 | `wrap(d / 2)`: d inside `wrap` is 2^32 − 6, so 2147483645 |
| `lzcnt(a + b)`, `tzcnt`, `bswap`, `rotl`, `~`, `<<` | at 32 bits | W = `u32`, s fits: at 32 bits, the same |
| `lzcnt(n - 9)` | refused: the operand must fit `u32` | `lzcnt(d)`: d must fit W: refused, the same |
| `sat(s * 1000000000)` | saturates at `u32` | the product of `u32` operands saturates at `u32`, the same |
| `bits(T)` on `s` | T = `u32` | T = W = `u32`, the same |
| `(a + b) + c` named in two steps | — | `let t = s + c`: W = `u32`. No creep to `u64` or `u128` |
| `u128 - u128` | today `u128` at a place | W = `u128`, value exact (it may be negative), held in words past 128 bits |
| `i128 + u128` | refused (no common type) | no W. Width-observing reads are refused, and the value is exact where exact width holds |
| `d * u` with `u: unit64` | integer operand of a formula, exact within ±2^47 | the same range check (Numbered) |
| `u32x4` lanes | rebuilt lane by lane at exact width | W = `u32x4`, held packed where the lanes fit, per lane past it |
| a generic `let d = b - r`, `T in whole` | — | W = T in each version: no flip to signed, no width-dependent T001 |

## What authors and std pay

- **Nothing that is accepted today changes:** not a type, an answer or a byte.
- **The seven std bindings** the judges found breaking under the earlier rule are accepted today with these types. Here they stay as they
  are: bits.puck:53 `k`, boots.puck:44 `at`, bytes.puck:56 `eight`, primes.puck:71 `bit`, zorder.puck:54 `x` `y` `z`. Each is read at
  places that check a fit (shift counts, arguments, stores, returns, comparisons). One also meets `sat`: `sat(u64(boot.bytes) - at)`. There
  W is `u64` and the value fits, so it saturates as today.
- **The twelve that would have widened to 128 bits** keep 64 here, since their values fit W.
- **What changes is what is refused today.** `let d = n - 9` is accepted, with d exact. A `let` may now name a wide intermediate, such as
  `let det = a * d - b * c` over `i64`, compared later past 128 bits. That is what the gallery's predicates want, and what design/wide.md
  item 5 said could not yet be held in a `let`.

## Laws

Extraction is the law. For each sub-expression moved into an untyped `let` before its statement:
- the values on the cases are equal, or both forms are refused, never another answer;
- the prices on Zen 2 and Zen 4 (the price model's `Core` of each, as `ask --upper` uses) agree within 2% at the usual and the longest;
- a program accepted before the move keeps its bytes.

The owner's point is the second clause: values alone cannot see a lane halved or a pair doubled.

What the earlier law missed, which the judges listed:
- **Directed cases:** both splits of the wrap example (the difference alone, the whole quotient); `lzcnt`, `tzcnt`, `bswap`, `rotl`,
  `rotr`, `~`, `<<` and `sat` on a widened name; `bits(T)` and `~T(0)` in a generic; `%` inside `wrap`.
- **Types and inputs:** `u8`, `u16`, `u64`, `u128` and `i128`; mixed signs; `u32x4` and `u64x4`; chained `let`s.
- **The generator:** traversal of every node, not the first eight; members and qualified calls; inputs drawn over the full range, with
  high bits set (`rng.Next()` never sets bit 31, and `NextInt64()` never the top half).
- **Std examples as cases.**
- **Telling a fallback from a value:** the case records which branch ran.
- **Width:** the same body under narrower parameter ranges gives the same types, and the same bytes where values fit.

Plants, each of which must fail it:
1. a read inside `wrap` not wrapped to W first (the wrap example);
2. a width-observing operation that sees the machine width instead of W (`lzcnt` gives 63);
3. a machine width taken from the range even where the value fits W (prices and bytes move);
4. a dropped carry on `big + big` at `big = 2^31` (needs the full-range inputs);
5. the `else` of `let d = n - 9 else { ... }` made exact (the branch stops being taken).

## Where this stopped

- Nothing is built.
- **The checker:** an untyped `let` of whole-number `+ - *` without `else` keeps W as its type and its exact formula (`Formula.Whole`) as
  its value. Reads inside `wrap` wrap to W. Width-observing operations check the fit to W. Places check their own fit. Machine width is W,
  or the formula's `Number` past it.
- **Lowering:** reads of such a name past W go through `Number`, as exact comparisons do; within W, nothing changes.
- **Knuth D:** deferred with the lead's agreement. Lowering's `Divide` divides a numerator past 128 bits by a multi-word divisor in a bit
  loop (`Lower/Formulas.cs`, the `division` loop). Nothing in the std or the worlds reaches it today: a variable divisor rounds first and
  stays within a word. A division of a wide exact value by a divisor past 64 bits would reach it.
