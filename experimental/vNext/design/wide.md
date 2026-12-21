# Exact integers to 256 bits: limb chains, filters and lanes

The measurements come from the Deck's clock: `wide.py` and `sign.py` (deck-clock), and [lanes.py](zen4/lanes.py),
[mul256i.py](zen4/mul256i.py) and [carries.py](zen4/carries.py) here. They were taken on the Steam Machine (Zen 4, processor 2) at
tip ae17d7e006 with `steam-zen4-probe`, and on the Deck (Zen 2, processor 3), 20 quiet rounds each. The tables are in
[zen4](zen4/README.md).

For exact width and its limits see [the language reference](../spec/lang.md#operators-and-loops).

## Limb chains, by core

| 256-bit, cycles a chain at 1 / 2 / 4 / 8 chains | Zen 4 | Zen 2 (the Deck) |
|---|---|---|
| add, in registers | 3.97 / 2.30 / 1.51 / 1.50 | 4.00 / 2.33 / 1.76 / 1.81 |
| add, limbs in memory | 3.99 / 2.85 / 2.83 / 2.81 | 4.05 / 3.50 / 3.50 / 3.50 |
| compare, in registers | 5.01 / 2.50 / 1.34 / 1.28 | 5.00 / 2.85 / 1.80 / 1.62 |
| mul128 (128 × 128 → 256) | 9.79 / 6.46 / 6.95 / 6.96 | 8.77 / 5.06 / 4.66 / 4.16 |
| mul256, low 256 bits, mulx and ADX (mul256i.txt's run) | 13.77 / 13.97 / 14.00 / — | 13.71 / 11.12 / 11.46 / 11.92 |
| the same, four top-limb products as imul | 13.06 / 9.98 / 10.00 / — | not measured |

- **Add, sub and compare** are `add`/`adc` and `sub`/`sbb` over the words. `Flags.Thread` already passes CF along them, and a compare
  keeps only the borrow. Once three or more 256-bit values are live, their words are in memory, and the realistic row is the second one,
  not the first.
- **Multiply.** Schoolbook, truncated to the width the result's range needs.
  - **A product that feeds only the top word is an `imul`.**
    - On Zen 4 the high half of `mulx` or `mul` holds ALU0 or ALU3 for two cycles (`Core.High`, law `x86/products`). Of mul256's ten
      products, four need only their low half.
    - As `imul`, two or four chains go from 14.0 to 10.0 cycles a chain. A single chain gains only 5%, because it waits on latency.
    - `imul` writes CF and OF, so it goes before a row's carries start, as in the measured kernel. It costs one more register.
    - On the Deck a single multiplier sets a floor of about 10 cycles for ten products, so it can gain at most about a cycle there.
      The Deck's run of `mul256i.py`, unchanged, in cycles a chain, mulx against imul for the top limb: 13.60 against 14.64 at one
      chain, 11.00 against 9.99 at two, 11.32 against 11.34 at four, 11.62 against 11.06 at eight (inside the noise). Its multiplier
      is the limit, and `imul`'s latency costs a cycle at one chain.
    - **Where it stands.** Since the k-word form (pair-desktop-4070 826e8bf580), a top-limb product is a low-half multiply, which the
      selector makes as `imul` at both tiers: Zen 4's choice is built. The Deck's choice would make it a full multiply at the low tier.
      That waits for a user: with every top-limb product made a full multiply, all 55 module images of std and the worlds and all
      228 of the Deck's probes are byte-identical (at 713b607b80), so no code today has a product past 128 bits with a top limb.
      When one comes, the low tier's choice is by chain count, which the Deck's run says is worth a cycle either way.
  - **ADX waits.**
    - The Deck's mul256 uses `adcx` and `adox` for two carry chains, but no plain `add`/`adc` mul256 exists on either core to say what
      ADX buys.
    - Today's price rows take any `0F 38 F6` for `mulx` without looking at its prefix (Zen2.cs:118, Zen4.cs:145). `adcx` and `adox`
      would be priced as multiplies.
    - The `Pipeline` has one carry register and no OF. `Flags.Keeps` (Wide.cs:231-236) knows CF only.
    - First the baseline on both cores, then an OF register and ADX rows in the price model, then the emitter.
- **Not explained: mul128 on Zen 4.** It is slower than the Deck's even in wall time: 1.45 ns at 4.8 GHz against 1.19 ns at
  3.5 GHz. All four of its products need their high halves, so the imul rule does not help.
  - `carries.py` shows that `adcx` and `adox` do not crowd the high half's pipes: a pair beside one `mulx` still starts every 0.97
    cycles. Beside two pairs it is 2.39, past the 2 their own chains set.
  - The cause is open.

## Filtered exact tests

What the gallery asks of a wide value is mostly its sign: which side, which is nearer, whether two segments cross. `sign.py` times the
sign of a degree-4 polynomial with x < 2^48, |c| < 2^46 and |p| < 2^241:

| sign of p, cycles | Zen 4, chained / independent | Zen 2, chained / independent |
|---|---|---|
| exact, limbs 1 to 4 | 33.50 / 20.22 | 33.42 / 21.29 |
| filter, 128 bits with `shrd` | 36.61 / 25.02 | 46.02 / 34.69 |
| filter, whole limbs | 28.98 / 15.61 | 29.30 / 16.02 |
| filter, never settling | not measured | 37.72 (independent) |

**The rule.**
- The filter evaluates p from whole top words only, dropping the low ones; no shifts.
- Its error bound E covers what was dropped at each step. Truncating two's-complement words always drops a nonnegative part, so the
  error is one-sided.
- **Working E out is new work.** It propagates each step's truncation through the Horner chain (`x_h·y_l + x_l·y_h + x_l·y_l` at each
  product). That is not the interval arithmetic `Formula` does today.
- The truncated evaluation must itself be proved not to wrap.
- The test is strict: if |p̃| > E the sign is p̃'s, and anything else, zero included, takes the exact path.
- The answer is exact either way. The filter only chooses a path, so replays stay bit-identical.
- A filter that shifts loses on both cores, so whole words it is.

**When it pays.** These counts come from `sign.py`'s fixed cases, whose branch is always guessed right. A fallback the core does not
foresee also costs a wrong guess (`Miss`: 19 cycles on Zen 4, 23 on the Deck).

| the filter pays while fewer than this share falls back | Zen 4 | Zen 2 |
|---|---:|---:|
| guessed right, independent | 23% | 24% |
| a wrong guess on each fallback, independent | 12% | 12% |
| a wrong guess on each fallback, chained | 9% | 7% |

- The compiler cannot know the share from ranges alone. A function's `usual` cases can: the price model already runs them.
- So the filter is emitted when the cases settle in it, priced with wrong guesses. Today `Cost.cs` charges a `usual` share only the
  other path's cycles, without the wrong guess (Cost.cs:79-84). That term must be fixed first, or the model will overvalue the filter.
- The cases that fall back are near-degenerate: collinear points, touching shapes. A world whose cases are mostly those writes a
  `usual` block that says so.

**Prior art.**
- Shewchuk's adaptive predicates and CGAL's static filters (Devillers and Pion; Meyer and Pion's FPG) decide the same question with
  floating point, which simulation may not use ([arithmetic.md](../spec/arithmetic.md)).
- This is their structure in integer words: a bound known when the code is built, then the exact answer.

## Lanes

Zen 4 has AVX-512 IFMA: `vpmadd52luq` and `vpmadd52huq` multiply eight pairs of 52-bit numbers and add the low or high 52 bits of each
product.
- One starts every cycle and takes four (`wide.py ifma`).
- `lanes.py` holds eight 256-bit numbers as five 52-bit limbs, one zmm a limb, and multiplies them to the low 260 bits: 25 IFMA
  operations and four carries.
- It is checked against Python's integers over 4,000 products, all-ones edge cases among them, and dropping one `huq` makes all 4,000
  wrong.

| 256-bit products, Zen 4 | cycles | a product |
|---|---:|---:|
| IFMA, eight a pass, nothing waiting | 25.82 | 3.23 |
| IFMA, eight a pass, each waiting on the last's top limb | 48.23 | 6.03 |
| mulx and imul, two or four chains | | 9.98 |
| mulx and imul, one chain | 13.06 | 13.06 |

**What that means.**
- Lanes give three times the upper core's best scalar throughput, but a group of eight takes 48 cycles before its answer is known.
- They pay for about four streams or more. They reach their rate at about sixteen, two groups in flight.
- With one to three streams, scalar code wins.

The comparison is of mul256, not of the gallery's shape. Its predicates are a polynomial in a 48-bit x: a many-word number times a
one-word one.
- For one-word inputs the 52-bit form costs almost nothing to build.
- For 256-bit values stored as four 64-bit words per element, each operand needs a transpose and shifts on the way in. That could eat
  the gain.
- Neither is measured. The next experiment is `sign.py`'s polynomial in lanes: 8 and 16 streams, chained through the result, loaded from
  a view with its conversion and a masked tail.

This is the owner's "multiple independent streams in parallel": lanes are streams. Two forms are possible:
- (a) a loop over a view whose body works past 128 bits and does not depend across elements, laid out in lanes on the upper tier when
  the price model sees enough elements;
- (b) a lane type of wide numbers.

I would build (a) first: authors write a loop, and the Deck runs it as chains. Before (a):
- **Limb discipline.** IFMA reads only the low 52 bits of each limb, so a limb not normalized below 2^52 is silently cut. A law must
  plant one.
- **Choosing lanes.** A stream-count threshold, and masked tails.
- **The tier.** Dispatch must check the OS's ZMM state (XCR0), which abi.md's `cpu()` bit for AVX-512 waits on.

**The Deck keeps chains.**
- AVX2's `vpmuludq` gives four 32 × 32 → 64 products. A 256-bit product of 32-bit limbs needs 36 of them for the low half, about 9
  cycles on its one pipe (Zen2.cs:111).
- Their 64-bit products cannot be summed in 64-bit lanes without splitting each one, which adds about 72 shifts, ands and adds.
- Smaller limbs (28 bits) need 55 products, about 14 cycles before carries.
- Either way it likely loses to mulx's 11.1. Not measured.

Today none of this is emitted:
- `Packed.cs` packs `u32x4` and `u64x4` only.
- No zmm, EVEX or IFMA appears in the emitter, and the price model has no rows for them yet.
- The ISA is x86-64-v3 ([abi.md](../spec/abi.md)), and tiers (`--upper`) are on another branch.

Lanes wait for the tier.

## Independent chains

The core interleaves most of it already. `wide.py` writes its chains one after another, not interleaved, and the reorder buffer
overlaps them: 256-bit adds go from 4 cycles a chain to 1.5 on Zen 4 and 1.8 on the Deck in registers, and to 2.8 and 3.5 from memory.

What the compiler must do is keep chains independent and within reach:
- **Carries stay in flags.**
  - `Flags.Thread` passes a carry only to the next carry operation past flag-preserving ones (Wide.cs:211-221). Anything else between
    them makes it fall back to `setb`/`movzx` and `bt` (Wide.cs:247, 256-258). That is correct, but it ties chains together.
  - There is one CF, and OF at most, so two chains' carries can never interleave instruction by instruction. Unroll-and-jam moves whole
    runs of carries, or pairs one CF chain with one OF chain.
  - A law: planted programs with several chains must compile with no `setb` or `bt`.
- **Registers.**
  - Two or three 256-bit chains live in registers; past that they spill.
  - The reorder (`Order.cs`, Sethi-Ullman) runs only after spills, is kept only if spill accesses halve (Allocator.cs:123-128), and
    ends a stretch at every carry (Order.cs:36-37). Ordering for overlap needs its own objective.
- **Unroll and jam where the window ends.**
  - The ALU schedulers (4 × 24 entries on Zen 4) likely bind before the 320-entry reorder buffer does.
  - A loop over streams whose body is one long chain overlaps only as far as they reach. Past that, unrolling by two to four is the
    compiler's job.
  - The price model (`Pipeline`) can be copied and run on both versions, but today it runs only on finished code (`Products/Cost.cs`).
    Using it to choose is new work.

## Where this stopped

- The Deck has not run `mul256i.py`, and no plain `add`/`adc` mul256 exists on either core.
- `sign.py` has not run over fresh inputs at planted fallback shares (0, 5, 10, 25%) on either core, nor never-settling on Zen 4.
- The gallery's polynomial in lanes, with conversion and a masked tail, is the experiment that tests the lane strategy.
- How many of the old gallery's worlds have intermediates past 128 bits, and how many a tick, is not counted. Without it the
  whole-program gain is unknown.
- Zen 4's mul128 is unexplained.
