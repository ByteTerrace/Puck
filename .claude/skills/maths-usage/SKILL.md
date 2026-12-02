---
name: maths-usage
description: "Picks Puck.Maths primitives and determinism rules: FixedQ4816, FixedVector3, Pcg32XshRr, AliasTable, ProbeHash, IdentityKeyBuilder, floor division, Morton, hash choice, rounding. Laws: maths-laws."
---

# Puck.Maths: choose, obey, verify

Puck.Maths is the deterministic numerics library for values a simulation
advances, compares, hashes, snapshots or replays: the same inputs give the same
bits on every machine, backend and run. Presentation-only floats, shaders,
renderer or UI math and explicit presentation conversions are outside this
contract. Each wing has a README that owns its contracts; when one disagrees
with this file, the wing wins.

## Choose

Search the library and the relevant wing README before hand-rolling numeric
behavior ([`content-search`](../content-search/SKILL.md) finds candidates). A
second implementation of a lerp, clamp, GCD, floor division, bit mixer or rate
carrier can diverge in rounding, overflow or floor and ceiling convention.

| The value is | Use | Not |
|---|---|---|
| A signed quantity with an integer part: position, velocity, accumulated advance | `FixedQ4816` (Q48.16 on a `long`) | `float`/`double`; a bare `long` scaled by hand |
| The same, never negative | `UFixedQ4816` | `FixedQ4816` plus an assertion |
| A fraction in `[0, 1)` | `UnitFraction16` or `UnitFraction32` | A Q48.16 promised to stay under one |
| A weight or probability that must reach 1 | `UnitInterval32` (closed `[0, 1]`) | `UnitFraction32`, which has no `One` |
| A 2D or 3D displacement | `FixedVector2` / `FixedVector3` | Three scalars |
| A rotation | `FixedComplex` (2D), `FixedQuaternion` (3D), `FixedRigidTransform` (rotation plus translation) | Hand-built matrices |
| A world-axis box: bounds, a broadphase envelope, a read region, a cache key | `FixedAabb` (exact corners; `Intersects`, `Contains`, `Enclose` from `Empty`, saturating `Grow`; `Everywhere` for no bounds); a turned box's world extent is `FixedAabb.OrientedHalfExtent` | A centre/extent tuple, a hand min/max accumulator, a negated-maximum minimum, a centre rounded by `/ 2` |
| A hex colour (`#RGB`, `#RGBA`, `#RRGGBB`, `#RRGGBBAA`) | `HexColor` (`TryParse` for opaque, `TryParseRgba`, `TryCanonicalize` for the long uppercase form a compiled document holds) | `int.TryParse(..., NumberStyles.HexNumber)`, which admits whitespace; a second length check |
| A world position beyond a small scene | `FixedPosition` (cell indices plus a local offset) | A bare `FixedVector3`, which is a displacement |
| A rate integrated over ticks | `FixedRateAccumulator` / `FixedVector3RateAccumulator` | A per-second velocity pre-rounded into one per-tick delta |
| A rate that follows another clock's phase, read at any tick; an exact polynomial composed with another | `PeriodicPiecewisePolynomial.Integral` over `RationalPolynomial` (a state row's `StateAdvance.By`) | Stepping the rate tick by tick; a private polynomial helper |
| A target that eases or overshoots | `SecondOrderDynamics` | `SecondOrderFollower3` and `SecondOrderFollower4`, the presentation-only float twins |
| Lerp or clamp | `FixedQ4816.Lerp` / `.Clamp`, `FixedVector3.Lerp`, `FixedQuaternion.Slerp` | A hand-rolled `a + (b - a) * t` |
| Sequential random draws | `Pcg32XshRr` | `System.Random`, `Random.Shared` |
| A bounded index over a fallible or budgeted raw-word source | `BoundedRandomSampling.TrySampleRange` (or `TrySampleWide` past 32 bits) over an `IRawWordSource`, with a caller-set attempt budget; it counts every raw word and refuses on exhaustion. `TryMap` is the per-word step | A multiply-high map without rejection; a second Lemire implementation |
| A weighted pick | `WeightedSampler.Create` once at load, then `AliasTable<T>.Sample` | A per-call cumulative scan over floats |
| A shuffle | `Pcg32XshRr.Shuffle` | `OrderBy(_ => random)` |
| Spatial noise, per-cell randomness or a scattered point | `Pcg3dLatticeNoise` (`ValueNoise01`, `ScatterPoint`) | A per-call RNG; a second copy of the block formula |
| Fractal (fBm) value noise over a 2D cell index: a noise fill, a patchy placement region | `Pcg3dLatticeNoise.Fbm01(cellX, cellZ, frequency, octaves, seed)`: halved edge and amplitude per octave, a `HashStreamA` seed step, the world seed folded into `seed` with `PackedIntPair.FoldXor` | A per-caller octave loop over `ValueNoise01`, which can drift from the other callers' |
| A one-shot weighted pick | `WeightedSampler.SampleOnce` | A cumulative scan; a table built to be thrown away |
| A 64-bit mix with an inverse | `InvertibleBitMix.Mix64` (SplitMix64's finalizer) | A hand-rolled multiply-xorshift |
| A fixed 64-bit table or a few seed-expanded words from one seed (not a simulation's draws) | `SplitMix64` (`GoldenGamma` increment, `Mix64` output) | A hand-written `state += 0x9E37…; Mix64(state)` loop |
| A little-endian base-128 unsigned integer: an AV1 size, a WebAssembly integer, a canonical length, a baked delta stream | `Leb128.TryRead` (`maxBits`, `requireMinimal`) and `Leb128.Write` (minimal spelling) | A per-format reader or writer |
| A sequence as a dictionary or set key (an array, a read-only list, or a span through an alternate lookup) | `SequenceEqualityComparer<T>.Instance` | A private `IEqualityComparer<int[]>` per caller |
| The first element of a sorted run a monotone test rejects (a lower or upper bound over an index table, a tuple list or a key array) | `PartitionPoint.Of`; for an exact-match search `MemoryExtensions.BinarySearch` | A hand-written `while (low < high)` loop; a bisection written over a list's own indexer (hand the search a span: an array, `List<T>` through `CollectionsMarshal.AsSpan`) |
| Two 32-bit words packed into one `long` or `ulong` (a pair key, a LUID, a handle's generation over its index, a 64-bit value split into GPU words) | `PackedIntPair.Pack(high, low)`, `High`, `Low`: ints into a `long`, uints into a `ulong`, the low word zero-extended | `(((long)a) << 32) \| ((uint)b)` and `(int)(x >> 32)` written by hand: the signed high half and the zero-extended low half are each a place to differ |
| A 64-bit seed or hash narrowed to 32 bits (a `GetHashCode`, a digest, a seed folded with a world seed) | `PackedIntPair.FoldXor(ulong)`: low word xor high word, as a `uint` | `(uint)x ^ (uint)(x >> 32)` written by hand, or `(uint)x` alone, which drops the high word |
| A Windows adapter `LUID` packed into the 64-bit identity `IGpuDeviceContext.AdapterLuid` reports | `GpuAdapterLuid.Pack(highPart, lowPart)` in `Puck.Abstractions` (each CsWin32 binding generates its own `LUID`, so it takes the two parts) | `PackedIntPair.Pack` re-spelled with the `LowPart` cast at each DXGI or Direct3D reader |
| Hashing two 32-bit words packed into a `long` dictionary or set key | `PackedIntPairComparer.Instance` beside `InvertibleBitMix`: full-word equality and a Fibonacci multiply's upper word. A custom comparer costs an interface call per probe that the default comparer's path does not ([collections](../dotnet-performance/references/collections-and-linq.md#value-type-keys-the-default-comparer-takes-a-path-with-no-comparer-call)); measure before reshaping a hot map's key | Long's default hash folds the halves; a private comparer per caller |
| Dividing many `uint` values by one nonzero `uint` divisor | `ReciprocalDivisor32`: ceil(2^64/d), high multiply, exact across both uint ranges; default divides by one | A private reciprocal copy; applying the uncorrected formula to a 64-bit dividend |
| An angle in degrees entering the sim | `FixedQ4816.FromDegrees` (one rounding against `PiQ189`) | `FromDouble(degrees * (Math.PI / 180))`, a rounded radians-per-degree factor |
| π, π/2, 2π, or an angle reduced to one turn | `FixedQ4816.Pi`/`HalfPi`/`Tau`, `FixedQ4816.WrapAngle` | `FromDouble(Math.PI)`, `Pi + Pi` (one raw short of `Tau`), a floor-and-correct wrap |
| A vector shortened to a length, or rejected from an axis | `FixedVector3.ClampLength`/`WithLength` (toward zero, never above), `RejectFrom`/`TryRejectNormalized`; a one-sided limit (a contact removing approach velocity) is `LimitAlong` | `(v / v.Length) * limit`, which can land above the limit |
| A product over a divisor (`x·y/z`), a projection's segment parameter (`clamp(dot(p, s)/dot(s, s), 0, 1)`), or the nearer of two offsets | `FusedArithmetic.MultiplyDivide`; `FixedVector2.SegmentParameter` / `FixedVector3.SegmentParameter` (or `FusedArithmetic.ClampedUnitQuotient` over sums already formed); `FixedVector3.CompareLengthTo`. Each rounds once or not at all | `(x * y) / z`, `Dot(p, s) / Dot(s, s)`, `a.LengthSquared < b.LengthSquared`: each rounds a product of lengths to `2⁻¹⁶`, which at centimetre sizes keeps a few bits and puts a millimetre of noise in a field |
| A sphere or cone test | `FixedVector3.IsWithin` (exact `\|d\|² ≤ r²`), `IsWithinCone` (apex inside, normalized forward) | `LengthSquared > r * r` (rounded twice), a cone that rejects its apex |
| Spread points, or stratification that must be a theorem | `LowDiscrepancy` (R1, R2), `DigitalNetSampler` | Plain random scatter |
| A per-tick state hash for a replay probe, a determinism check or a 64-bit checksum | `ProbeHash` (`Create` then `Add` of integers and spans, `Compute` one-shot over a span, `Resume` continues a stored digest) | `string.GetHashCode` or `HashCode.Combine` (randomly seeded per process); a private FNV constant and fold, which `HASH002` refuses |
| A persisted identity, cache or content key (a file name, a store key, a world-artifact key, a cache entry's checksum) | `IdentityKeyBuilder` (XXH3, 128 bits): `Append` the parts streaming, `AppendFramed` where two part lists must never key alike, `Hex`; `IdentityKeyBuilder.HexOf` over a span or a stream, `HexOfText` over text | `SHA256` for a key no adversary chooses, which `HASH001` refuses; a private 64-bit digest that persists |
| A change key whose equality stands for "unchanged" (a lighting key, a wake version, a rig read revision) | Compare a revision or stamp the producer already keeps (a `GpuRegion.ContentRevision`) before hashing anything; else a 64-bit `ProbeHash` digest of every input bit (`AddBits` for a presentation float, vector, quaternion or matrix) | `HashCode`, a 32-bit per-process digest that collides silently; `HashCode` is for in-memory hash tables only; re-hashing bytes a revision already vouches for |
| An order-independent digest of a multiset that elements join and leave (a board fingerprint, a scene's static draws, an intern ledger) | `MultisetDigest` beside `InvertibleBitMix`: `Add`, `Remove`, `Union`; a composite element is folded to one word first | A hand sum of hashes, an XOR fold (pairs cancel), a sum of 32-bit `HashCode` values |
| An object's reference identity as a word a digest folds (in-memory change keys only) | `ReferenceSerial.Of` (`Puck.Abstractions`) | `RuntimeHelpers.GetHashCode`, 32 bits and shared by distinct objects |
| Hex cells, tile or chunk order, rings | `HexagonalCoordinate`, `HilbertCurve`, `LayerSequence` | Hand-rolled axial math |
| Floor or ceiling division, low masks, alignment, PDEP/PEXT, Morton codes | `BinaryIntegerFunctions` (`FloorDivide`, `CeilingDivide`, `LowMask`, `AlignUp`, `ParallelBitDeposit`, `BitwisePair`); a word count over bits is `bits.CeilingDivide(divisor: 64)`, a round-up to a non-power-of-two multiple is `value.CeilingDivide(g) * g`, and a wide product's directed quotient is `FixedDirectedRounding.FloorQuotient`, `CeilingQuotient` or `CeilingShift` | `/` on a negative dividend, `(1 << n) - 1`, a `Bmi2` call, `(n + 63) >> 6`, `(a + (b - 1)) / b` (the addend can overflow) or a hand-written `-((-x) >> n)` |
| The next power of two at or above a capacity | `UnsignedNumberFunctions.NextPowerOfTwo` (`((uint)n).NextPowerOfTwo()`; zero for zero and for a result past the carrier) | A doubling loop; `BitOperations.RoundUpToPowerOf2`, the same technique spelled a second way |
| The wait that follows a failure of a retry or a deferred rebuild (doubling to a ceiling) | `ExponentialBackoff.Next` (from the previous wait) or `After` (from a failure count) | A `Math.Min(ceiling, 2 * wait)` or a shift per caller |
| Which lanes hold a value in a range, asked often over values from a short window (a board's cells by piece code) | `BitmapIndex`: one plane per window value, a word per 64 lanes, `Set` moves one bit, `Range` ORs the covered planes or their complement into words; `RangeReads` prices it from the window and lane count alone | A scan of every lane per query |
| A cell set moved by a signed distance, a run of it renumbered from zero, or its complement within its width | `BitWords.Shift`, `BitWords.Extract`, `BitWords.Complement` (spans of `ulong` words) | A per-bit loop; a hand-written multi-word carry |
| The value at a rank of an unsorted run, or a median | `OrderStatistics.Select` (introselect, depth-bounded, in place) and `SelectMedian` | A hand-written quickselect, which has no depth bound |
| A certified bound over a box whose inputs move together (a rotated box, a blend's two operands, `x − x`) | `FixedAffineForm` over the box's three axes (`FixedAffineForm3.FromBox`), its operations in `FixedAffineForms` (named as `FixedGradients`'), comparisons answering a `FixedAffineTruth`; `Range` is the bound. The field formulas lower to it (`SdfBoundsReading.Affine`) | A `FixedInterval` chain that reads one coordinate twice and widens at every rotation and blend |
| Exact GF(2^k), mod p, a primality decision | `BinaryField<T>`, `PrimeField64`, `PrimeExtensions.IsPrime` | Floats; a rounded product |
| The Nth prime or a prime count within `uint` | `PrimeExtensions.NthPrime(uint)` / `PrimeCountingFunction(uint)` | A second sieve or counting implementation |
| A median, percentile or quantile of a measured sample (frame times, bench samples, mesh audit shares; outside the determinism contract) | `OrderStatistics.Quantile` (linear interpolation, the rule that describes a sample) or `OrderStatistics.NearestRank` (an observed sample by integer rank, such as an expected peak) | `samples[count / 2]`, `(int)((n - 1) * 0.99)` or a private percentile helper: each is a third rule |
| A measured cost's fixed part and its part a unit, or any line through a stream of measurements where recent ones count more (outside the determinism contract) | `DecayedLineFit` (weighted least squares over five running sums) | A ratio of sums or an average of per-unit rates, which charges a job's fixed part to its units, or a private regression |
| A small state machine stepped per symbol or per tick (a validator, a protocol or rule phase, many entities' modes at once) | `ShiftAutomaton.TryPack` from its transition table (up to 64 states; a step is one load and one shift; `Reject` transitions cost no state and `IsRejected` reads them), `Run` over a byte span, `StepLanes` for many automata sharing one table; pack at load or bake time, never per tick, and keep the plain table when `TryPack` finds no packing | A `switch` per state, a `Dictionary` of transitions, or a hand-packed constant table |
| The least, greatest, sum, mean or any associative summary of the last N values (the slowest recent frame, a rolling CPU mean, the least of the last delay samples), or of a bounded first-in first-out queue | `SlidingAggregate<TMonoid, TValue, TAggregate>` over an `IAggregateMonoid` (`MinMonoid<T>`, `MaxMonoid<T>`, `MinMaxMonoid<T>`, `SumMonoid<T>`, `SampleSummaryMonoid`; your own for a composition): `Push` evicts the oldest, or `TryPush` and `TryPop`; `Aggregate` is one `Combine` | A ring rescanned per sample; a `Queue<T>` with `Average()`; a running total that subtracts the evicted value; a monotonic deque rewritten per caller |
| A word of up to 64 bits whose every window of up to 6 bits must take an allowed value (overlapping packed fields, run constraints on a bit string) | `WindowedWord.Exists` / `TryFindLeast` (exact, linear in the width; an `IWindowConstraint` struct supplies each offset's set lazily) | A search over the word's bits; a SAT encoding |
| A finite combinatorial question with no structure a direct algorithm exploits (a layout, an assignment, a consistency check), asked at load or bake time | `BooleanSatisfiability` (clauses over numbered variables, `Solve` within a conflict budget, `Value` reads the assignment; deterministic); first look for an exact search on the problem's own structure, which usually wins | A hand-written backtracking search per caller |
| A graph, lattice, language or finite structure | The `Oracle/` presented algebra | A bespoke solver |

`FixedQ3232`, `FixedInterval`, `FixedMassProperties`,
`FixedSymmetricSolve`, `CurvatureSpline`, the transforms (NTT, Walsh-Hadamard,
fixed FFT and DCT) and the `Research/` wing are in the wing READMEs' "At a
glance" tables. [references/complete-reference.md](references/complete-reference.md)
maps each question to its wing and README section.

## Hash by purpose

One rule picks the hash; the analyzer `HashPurposeAnalyzer` (`HASH001`, `HASH002`) refuses the two drifts it retired.

| Purpose | Hash | Spelling |
|---|---|---|
| Trust and adversarial input: attestation, signatures, the private-draw HMAC, release integrity, a content pin another machine compares | SHA-256 or HMAC | `ContentDigest` and the trust projects; a site outside them is listed with its reason in `HashPurposeAllowlist` |
| A persisted identity, cache or content key | XXH3-128 | `IdentityKeyBuilder`, streamed with `Append`; `Hex` is 32 digits |
| A deterministic probe, replay hash or 64-bit checksum | XXH3-64 | `ProbeHash` (integers fold through `InvertibleBitMix`, spans through XXH3; the order of folds is part of the value, and a char span folds as little-endian bytes) |
| A change check | A revision or stamp the producer keeps, compared before anything is hashed | `GpuRegion.ContentRevision`; a view's occluder-record signature is recomputed only when the occluder region's revision or the view's mask moves |
| An order-free aggregate; an in-memory table | `MultisetDigest`; `HashCode` | `MultisetDigest.Add`/`Remove`; `HashCode` never persists and never keys a comparison |

A key that persists changes its format tag when its inputs or hash change, so a store derives again on a miss and no migration code exists. A recorded hash a probe pins (a replay digest, a machine's frame hash) is re-recorded when its fold changes; `ProbeHash` values differ from the retired FNV values everywhere.

## Contracts that bite

- **Rate accumulators carry authoritative state.** The sub-unit remainder and
  `TicksPerSecond` ride snapshots and state hashes, restored together with
  `FromRemainder` / `FromRemainders`. Call `Reset` when the integrated quantity
  is assigned, clamped or teleported outside the accumulator. Both are mutable
  structs: keep one in a field, an array slot or a `ref` local. A `readonly`
  field, a get-only property or a `List<T>` element hands `Integrate` a copy,
  and every advance is silently lost.
- **RNG state is simulation state.** One `Pcg32XshRr` stream per system,
  derived from the master seed with a small consecutive id
  (`Create(state: masterSeed, stream: id)`); persist `State`, `Increment` and
  `Multiplier` and restore through `FromRawBits`. Never share a generator
  across systems, never reseed to "resume", and keep draw order stable.
- **Alias tables are order-sensitive.** Build once at load from
  deterministically ordered entries; entry order is part of the table's
  identity. A sample is exact and reports the advances it consumed (two, plus
  an exact wide draw on the one word in 2^32 that equals a column's threshold).
- **Seeking counts advances, not calls.** `Advance`-based seeking is exact only
  against fixed-cost draws (`NextUInt32()`, the fraction draws, the Gaussian
  pair) or a draw's reported advance count (an alias sample's `advances`). A
  bounded `NextUInt32(min, max)` and `Shuffle` can reject and consume extra
  advances.
- **Wrap is the default.** Bare operators are unchecked, `checked` forms throw
  after rounding, and `AddSaturating` / `SubtractSaturating` (unsigned and unit
  types) or `FixedSaturate` (`FixedQ4816` and vectors) clamp. Some saturators
  have no `Try...` sibling. State the rounding and overflow policy at each
  narrowing boundary.
- **Ties go to even** everywhere except `Exp2`, `Log2` and `Atan2`, which
  narrow half up. Do not add a fourth exception or "correct" one of the three.
- **Do not reassociate a rounded product.** `(a * b) * c` and `a * (b * c)`
  differ over `FixedQ4816`; the fused kernels round a whole expression once.
  Finite-field products are exact and may be reassociated.
- **Projection bounds use the point kernel too.** `FixedInterval.SegmentParameter`
  encloses a fixed segment's parameter over a 2D or 3D box through its two
  extreme corners. Dividing carrier-rounded dot-product intervals can turn
  a tiny squared length into a divisor containing zero, or overflow a large
  one, and leave an otherwise valid SDF program with no query frame.
- **Float presentation helpers live in `VectorFunctions`.** The angle wraps,
  easings, shortest arc, the rotation of a right/up/forward basis (`FromBasis`),
  a turned box's world half-extent, −Z-forward attitude readbacks and unorm packers every
  presentation seam shares are in `Puck.Maths.VectorFunctions`, outside the
  determinism contract and in every project's closure; a second float copy in
  a client or shader-side file is a defect.
- **Floats stay out of state.** Authoring in (`FromDouble`, a document weight)
  and presentation out (`ToVector3`, `ToQuaternion`,
  `FixedPosition.ToRenderRelative`) are the two boundaries; presentation seams
  are one-way, and nothing they return flows back into state.
- **Outbound precision needs an exact oracle.** The `FixedQ4816` float cast rounds
  its raw directly to single precision before exact binary scaling; routing it
  through double can manufacture a tie. The decimal-backed `Half` conversion
  is correctly rounded at the current Q16/Q32 scales, pinned at every Half
  midpoint by `scalar.half-midpoints-vs-exact-oracle`; do not assume that proof covers
  a future finer carrier. Generic `FixedQ3232`/`UFixedQ4816` peers round to the
  target grid before applying checked, saturating or width-truncating policy.
- **Generic peers support both hooks.** Verify `TryConvertFrom*` and
  `TryConvertTo*` directly through the derived-interface adapter in the Maths
  suite. `Create*` falls back to the other operand's hook and can conceal a
  missing half of the conversion contract.
- **Gate `PDEP`/`PEXT` on `BitManipulation.HasFastParallelBits`**, never
  `Bmi2.IsSupported`: AMD before Zen 3 (the Steam Deck's Zen 2 included) and
  Hygon's licensed Zen 1 run them in microcode at up to hundreds of cycles.
- **Do not infer a contract from a name.** Read the member's XML documentation,
  its wing README section and the tests that pin it.
- **A deliberate correction moves values** (AGENTS.md rule 4): make it,
  re-record what it invalidates, and keep no path to the old wrong result.

## Prime kernels

Work on `PrimeExtensions.IsPrime`, `NthPrime(uint)`, `PrimeKernels` and
`ScaledResidueRing64` follows
[references/prime-kernels.md](references/prime-kernels.md). Preserve the fast
single-value decision and its SIMD fallbacks. Wide prime counting, selection and
interval exploration are out of scope (the owner's ruling,
[prime exploration](../../../docs/reference/prime-exploration.md));
`Research/`, `Algebra/` and `Oracle/` are unaffected.

## Verify

A law run is the cheap way to see an exact rule hold where a running world
cannot reliably reach the inputs. AGENTS.md lifts test requirements for the
campaign, so no change owes one. [`maths-laws`](../maths-laws/SKILL.md#run-a-tier)
holds the commands and who runs which tier: a lane runs one law its brief names
and otherwise files the run as a verification request. A rounding change or a
new value kernel can also ask for Deep. Exhaustive is long: ask for it only
when the member's waiver or law declaration names it as the gate of record,
narrowed to one law. No tier measures time; `puck bench` does, in the lead's
quiet window. Report the exact commands run or requested and where any failure
came from.

A new public Maths member lands with its classification, a law case or a
precise waiver, in the same change; [`maths-laws`](../maths-laws/SKILL.md) owns
authoring both, and completeness is checked from the current declarations. A
later change never owes the classification of a member that shipped without one.

## Route adjacent work

| Skill | Use when |
|---|---|
| [`maths-laws`](../maths-laws/SKILL.md) | Authoring or changing a Maths law, subject, oracle, leg, waiver or public-member classification. |
| [`dotnet-performance`](../dotnet-performance/SKILL.md) | SIMD, allocation and throughput questions on code that is not a simulation value path. |
| [`rendering`](../rendering/SKILL.md) | Shaders, renderer or UI math and presentation-only floats, which sit outside the determinism contract. |
| [`content-search`](../content-search/SKILL.md) | Finding textual occurrences, candidate hand-rollings, tokens or patterns across the tree. |
| [`symbol-analysis`](../symbol-analysis/SKILL.md) | Semantic C# questions about references, implementers, dead code, renames or deletion safety. |
| [`gaming-bricks`](../gaming-bricks/SKILL.md) | Verifying a Maths change that reaches emulator code and its dedicated batteries. |
| [`physics`](../physics/SKILL.md) | Contact, sweep, rigid, gravity and navigation kernels that consume these primitives. |
| [`state`](../state/SKILL.md) | The rule engine's expression arithmetic, draw sites and arena hashing. |

