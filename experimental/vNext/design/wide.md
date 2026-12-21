# Exact integers to 256 bits: one mechanism, limb chains, filters and lanes

A note for judges. Nothing in it is built. The measurements come from the Deck's clock: `wide.py` and `sign.py` (deck-clock), and
[lanes.py](zen4/lanes.py) here. They were taken on the Steam Machine (Zen 4, processor 2) at tip ae17d7e006 with `steam-zen4-probe`,
and on the Deck (Zen 2, processor 3), 20 quiet rounds each. The tables are in [zen4](zen4/README.md).

The owner, 19:40: "256 bit is normal enough today that it might be worth prioritizing performance on it in a way that hasn't
historically been done ... multiple independent stream stuff in parallel would be huge for our gallery type work."

**What I propose, in the order I would build it.**
1. One exact mechanism. Integer exact width uses the fixed-point formulas' machinery, and both widen to 256 bits where a result is
   compared, signed, clamped into a place or stands before `else`.
2. Limb chains that suit each core.
3. A filtered sign test, emitted where `usual` cases say it settles.
4. Lanes of wide integers on the upper tier.
5. A 256-bit storage type, only when a world needs to store one.

Item 1 changes the language (two ceilings move). Items 2 to 4 change machine code, and so image hashes, but no result. Item 5 changes
formats.

## 1. One mechanism

Today there are two, and they share nothing.

- **Fixed formulas.** The front end builds a `Formula` (`Front/Formula.cs`): a tree whose nodes carry a step (`Unit`) and exact
  BigInteger bounds, which `Tight()` narrows. Lowering turns it into `Number` (`Lower/Formulas.cs`): 64, 128 or 192 bits, the 192-bit
  form being a u64 low word and an i128 high pair. `Sum` splits that pair into words for a three-word carry chain and puts it back
  with `or` and `shl`. `Product` is schoolbook modulo 2^192. R016 refuses past 192 bits.
- **Integer exact width.** The checker retypes each node to i64, u64, i128 or u128 (`Checker.Expressions.cs` `Wider`, the list
  `{I64, U64, I128, U128}`). Lowering sees ordinary i128 operations. R001 ("one 128-bit integer type") refuses past 128 bits.

**The proposal.**
- An integer expression at exact width becomes a `Formula` whose step is 1, the same tree a fixed formula builds. Integer operands
  already enter fixed formulas that way (`Numbered`), within ±2^47; that limit goes.
- `Number` becomes k words, k = 1 to 4, little-endian, the top word read as signed. `Sum`, `Product`, `Scale`, `CompareNumbers` and
  `Divide` loop over words instead of choosing among three shapes. The i128 pair goes away, and with it the `or`/`shl` reassembly.
- The checker still gives each place its declared type. What changes is only what an intermediate may be: up to 256 bits for both
  integers and fixed point.

**Spec.**
- lang.md, "Exact width": 128 becomes 256.
- arithmetic.md, "Fixed formulas": 192 becomes 256.
- R001 and R016 move to 256, and T002 for constant expressions with them.
- `abs` and unary `-` at the signed minimum, which today move to a wider type (`Checker.Calls.cs`), have room up to 256.

**Why one.**
- Each improvement below lands once. A filter or a lane form written for `Number` serves comparisons of integers and of fixed point alike.
- `front/formulas` (BigInteger judge) and `WidthLaws` (old rule against new) become one law over one tree.
- Lowering stops having two representations of the same 128-bit value.

**What it costs.**
- Integer code that today is a single i128 operation becomes a two-word `Number`. The selector already keeps an i128 as two registers
  (`X64/Machine.cs` `Define`), and `Sum` over two words emits `add`/`adc`, as `WideSelector` does now. That is the same code, from
  another place.
- The risk is the front end: `Formula`'s bounds come from a 64-piece grid and polynomial bounds, while the checker's integer ranges
  come from range rules ([lang.md](../spec/lang.md#ranges)). The two must give the same accept/refuse answers wherever today's
  integer rule accepts. `WidthLaws`' method (every program both accept, over native inputs) is the law for that, run in both directions.

**A 256-bit type** (`u256`, `i256`) is item 5. It needs a PIR kind, a layout and a stored form ([layout.md](../spec/layout.md)).
None of the gallery's uses so far store one: a wide value is compared or signed and then dropped. I would wait for a world that keeps
one.

## 2. Limb chains, by core

| 256-bit, cycles a chain at 1 / 2 / 4 / 8 chains | Zen 4 | Zen 2 (the Deck) |
|---|---|---|
| add, in registers | 3.97 / 2.30 / 1.51 / 1.50 | 4.00 / 2.33 / 1.76 / 1.81 |
| compare, in registers | 5.01 / 2.50 / 1.34 / 1.28 | 5.00 / 2.85 / 1.80 / 1.62 |
| mul256, low 256 bits, mulx and ADX | 13.49 / 13.98 / 13.99 / 14.00 | 13.71 / 11.12 / 11.46 / 11.92 |
| the same, four top-limb products as imul | 13.09 / 9.98 / 10.00 / — | not measured |

- **Add, sub, compare.** These are `add`/`adc` and `sub`/`sbb` over the words, which `Flags.Thread` already passes along in CF.
  - A compare keeps only the borrow.
  - At 256 bits a compare is 5 cycles alone and 1.3 a chain when four run side by side.
  - Nothing needs to change except the word count.
- **Multiply.** Schoolbook, truncated to the width the result's range needs. Two rules come from the measurements:
  - **A product that feeds only the top word is an `imul`.** On Zen 4 the high half of `mulx` or `mul` holds ALU0 or ALU3 for two
    cycles (`Core.High`, law `x86/products`). Of mul256's ten products, four need only their low half. As `imul` they take the multiply
    from 14.0 to 10.0 cycles a chain at two and four chains. The rule should cost nothing on the Deck, where an `imul` is one µop
    against `mulx`'s two. Not measured there.
  - **Carries in two chains (ADX).** Each row of partial products adds its low halves into one carry chain (`adcx`, CF) and its high
    halves into another (`adox`, OF). The Deck's mul256 runs that way at 11.1 cycles a chain. The emitter has no `adcx` or `adox` today,
    so the selector would place them, and `Flags.Thread` must know that OF is a second carry.
  - `imul` writes CF and OF, so it goes before a row's chain starts, as in the measured kernel.
- **Register budget.** A 256-bit value takes four registers, so two or three live chains fit in sixteen. Past that the allocator spills,
  and the reorder (`Order.cs`) treats carries as barriers. Section 5 returns to this.

## 3. Filtered exact tests

What the gallery asks of a wide value is mostly its sign: which side, which is nearer, whether two segments cross. `sign.py` times the
sign of a degree-4 polynomial with x < 2^48, |c| < 2^46 and |p| < 2^241:

| sign of p, cycles | Zen 4, chained / independent | Zen 2, chained / independent |
|---|---|---|
| exact, limbs 1 to 4 | 33.50 / 20.22 | 33.42 / 21.29 |
| filter, 128 bits with `shrd` | 36.61 / 25.02 | 46.02 / 34.69 |
| filter, whole limbs | 28.98 / 15.61 | 29.30 / 16.02 |

**The rule.**
- The filter evaluates p from whole top words only, dropping the low ones; no shifts. It also has an error bound that the compiler
  works out from the ranges. `Formula`'s interval bounds already do this kind of arithmetic.
- If the approximate value lies outside the bound, its sign is the answer; otherwise the exact evaluation runs.
- The answer is exact either way. The filter only chooses a path, so replays stay bit-identical.
- A filter that shifts loses on both cores, so whole words it is.

**When it pays.** Independent, it costs 15.6 and the exact path 20.2 on Zen 4, so it pays while fewer than about 23% of cases fall back.
On the Deck the figure is about 24% (16.0 against 21.3).
- The compiler cannot know that share from ranges alone. `usual` blocks can: the price model already runs their cases.
- So the filter is emitted when a function's `usual` cases settle in it often enough, and the exact path stands alone otherwise.
- The cases that fall back are near-degenerate: collinear points, touching shapes. A world whose cases are mostly those writes a
  `usual` block that says so.

**Prior art.**
- Shewchuk's adaptive predicates and CGAL's static filters (Devillers and Pion; Meyer and Pion's FPG) decide the same question with
  floating point, which simulation may not use ([arithmetic.md](../spec/arithmetic.md)).
- This is their structure in integer words: a cheap bound from ranges known when the code is built, then the exact answer.
- The Deck found that the bound must come from whole words to pay.

## 4. Lanes

Zen 4 has AVX-512 IFMA: `vpmadd52luq` and `vpmadd52huq` multiply eight pairs of 52-bit numbers and add the low or high 52 bits of each
product.
- One starts every cycle and takes four (`wide.py ifma`: four accumulators fill it).
- `lanes.py` holds eight 256-bit numbers as five 52-bit limbs, one zmm a limb, and multiplies them to the low 260 bits: 25 IFMA
  operations and four carries.
- It is checked against Python's integers over 4,000 products, and dropping one `huq` makes all 4,000 wrong.

| eight 256-bit products, low 260 bits | a pass | each product |
|---|---:|---:|
| Zen 4, IFMA, nothing waiting | 25.70 | 3.21 |
| Zen 4, IFMA, each pass waiting on the last | 26.05 | 3.26 |
| Zen 4, mulx and imul, best of 1 to 8 chains | | 9.98 |
| Zen 2, mulx and ADX, best of 1 to 8 chains | | 11.12 |

That is three times the upper core's best scalar code, at the cost of a different limb form. The 52-bit form must stay in registers
across a stream's work, because converting to and from 64-bit words for each operation would spend the gain.

This is the owner's "multiple independent streams in parallel": lanes are streams. Two forms are possible:
- (a) a loop over a view whose body works at more than 128 bits and does not depend across elements is laid out in lanes on the upper tier;
- (b) a lane type of wide numbers.

I would build (a) first: authors write a loop, and the Deck runs it as chains.

The Deck has AVX2 only. `vpmuludq` gives four 32 × 32 → 64 products. A 256-bit product of 32-bit limbs is 36 of them for the low
half, about 9 cycles a product before carries against mulx's 11. That is little gain, so the Deck keeps chains. Not measured.

Today none of this is emitted:
- `Packed.cs` packs `u32x4` and `u64x4` only, and no zmm, EVEX or IFMA appears in the emitter.
- The ISA is x86-64-v3 ([abi.md](../spec/abi.md)); its `cpu()` bit for AVX-512 stays clear.
- Tiers (`--upper`) are on another branch.

Lanes wait for the tier.

## 5. Independent chains

The core interleaves most of it already. `wide.py` writes its chains one after another, not interleaved, and the reorder buffer
overlaps them: 256-bit adds go from 4 cycles a chain to 1.5 on Zen 4 and 1.8 on the Deck.

What the compiler must do is keep chains independent and within reach:
- **No serializing carries.** Carries stay in flags. A carry that is materialized with `setb` and read back with `bt` (`Wide.cs`, when
  something between two carries writes flags) ties chains together. Placing `imul` and compares outside a row, as in section 2,
  avoids it.
- **Registers.** Two or three 256-bit chains live in registers; eight spill. The allocator's reorder (`Order.cs`, Sethi-Ullman after
  spills) treats carries as barriers today. It should keep a chain's words together and order whole chains instead.
- **Unroll and jam where the window ends.**
  - The reorder buffer holds about eight mul256 passes on Zen 4 (320 entries) and fewer on the Deck. A loop over streams whose body is
    one long chain overlaps only as far as that.
  - Past it, unrolling by two to four and interleaving the bodies is the compiler's job.
  - The price model (`Pipeline`) can be copied and run on both versions, but today it runs only on finished code (`Products/Cost.cs`).
    Using it to choose is new work.

## Laws

- **1:**
  - `front/formulas` judges exact integer expressions too, against BigInteger, to 256 bits, beside fixed ones.
  - `WidthLaws` runs today's rule against the new one: every program both accept must give the same answers, and the new one may
    accept more.
  - Plant: a `Number` that drops the carry out of its third word.
- **2:**
  - `x86/programs` gains random 3- and 4-word sums, products and compares, with flag-writing instructions between carries.
  - Plants: an `imul` placed inside a row (it destroys CF), and an `adox` where `adcx` belongs (wide's check fails it in 998 of 2,000).
- **3:**
  - A law on the filter's bound: over seeded polynomials at the edges of their ranges, the filtered answer equals the exact one.
  - Plant: a bound one word too small, which must give a wrong sign.
- **4:** lanes against the scalar path, lane by lane, on the upper tier.
- **Prices:** `prices/board` moves with item 2. The zen4 comparison of model against machine is run again.

## Where this stopped

- The Deck has not run the imul variant of mul256 or `lanes.py`, which needs IFMA.
- The AVX2 lane estimate for the Deck is arithmetic, not a measurement.
- How often the gallery's predicates fall back to the exact path is unknown until its worlds have `usual` blocks for them.
- The front-end risk in item 1 (Formula bounds against range rules) has not been measured. That is the first thing to build, behind
  its law.
