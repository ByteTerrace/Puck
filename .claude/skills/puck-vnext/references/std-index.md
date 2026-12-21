# Standard library index (`experimental/vNext/src/std/`)

The modules under `experimental/vNext/src/std/`. Write `import Name` and `puckc` loads the module and its imports automatically (`experimental/vNext/src/std/README.md`). Run `puckc reference experimental/vNext/src/std` or `puckc ask Name.fn` for full signatures and examples.

## 1. By need

### Integers, division, and bits

| Module | Exports | Use for |
|---|---|---|
| `integers.puck` | `ceil_divide`, `floor_divide`, `nearest_divide`, `floor_modulo`, `align_down`, `align_up`, `gcd`, `lcm`, `inverse` | Rounding division, floored modulo, alignment, Stein GCD/LCM, odd modular inverse (`where T in integer`/`unsigned`/`signed`). |
| `bits.puck` | `fermat`, `triad`, `spread2`, `gather2`, `spread3`, `gather3`, `above`, `between`, `low_mask`, `bit_length`, `lowest_bit`, `ceil_power`, `reverse` | Bit masks, carryless Morton interleave/deinterleave, span fill, bit length, lowest set bit, power-of-two rounding. |
| `primes.puck` | `is_prime`, `next_prime`, `nth`, `factor` | Deterministic 64-bit primality test, prime lookup/generation, factorization. |

### Vectors, angles, rotations, and rigid frames

| Module | Exports | Use for |
|---|---|---|
| `vectors.puck` | `dot`, `cross`, `cross3`, `magnitude`, `distance`, `within`, `unit`, `mix` | 1–4 lane fixed-point and `float32` shader vector math; `within` avoids `sqrt`. |
| `angles.puck` | `pi`, `pi_bits`, `sin`, `cos`, `sincos`, `sincos_half`, `of` | Turns in `unit64` (exact quarter turns, < 2 steps error) with `float32` shader overloads. |
| `headings.puck` | `about`, `inverse`, `join`, `turn`, `between` | 2D unit directions as `(cos, sin)`. |
| `rotations.puck` | `about`, `inverse`, `join`, `turn`, `between` | 3D right-handed `unit64x4` quaternions (with `float32` shader overloads). Keep inputs unit length (`Vectors.unit`). |
| `transforms.puck` | `Place`, `point_out`, `point_in`, `way_out`, `way_in`, `join`, `inverse` | 3D rigid local coordinate frames (translation + quaternion). |

### Geometry, collision, and spatial keys

| Module | Exports | Use for |
|---|---|---|
| `boxes.puck` | `Box`, `Span`, `around`, `is_empty`, `overlap`, `cut`, `holds`, `holds_box`, `joined`, `grown`, `crossed`, `crossed3`, `nearest` | 2D/3D axis-aligned boxes (`Box(2)`, `Box(3)`), segment-box clip, nearest point. |
| `segments.puck` | `Near`, `nearest_box`, `nearest`, `nearest_cylinder`, `inside_box` | Exact closest points of a segment and a box, a cylinder or a segment, rounded once per lane; a segment's way out of a box by six axes. |
| `cylinders.puck` | `nearest`, `inside`, `onto` | Exact closest point and way out of an upright cylinder; `onto` carries a point onto a circle, rounded once. |
| `sweeps.puck` | `Solid`, `Swept`, `Stop`, `sweep` | A capsule or sphere swept against a box, cylinder or capsule by conservative advancement, `Boxes.clip_segment3` first. |
| `broadphase.puck` | `Ball`, `Grid`, `Pair`, `Found`, `build`, `pairs`, `query` | A sorted-sweep broad phase over bounding balls: pairs under a budget and a box's balls, built again from the last order. |
| `powers.puck` | `log2`, `exp2`, `power` | Base-2 logarithms of shares in steps of 2^-56, powers of two, and a share to a fractional power from 0 to 64. |
| `supports.puck` | `support`, `Core` | The farthest point of a point, box, rod, cylinder or superellipsoid core along a way. |
| `contacts.puck` | `gap`, `Solid`, `Gap` | GJK and EPA: the gap or depth of two placed, rounded convex solids, with exact steering predicates. |
| `morton.puck` | `key2`, `cell2`, `key3`, `cell3`, `before2`, `before3`, `level2`, `level3`, `next2`, `next3` | 2D/3D Morton keys, range stepping, and spatial cell order. |

### Motion, ticks, randomness, and noise

| Module | Exports | Use for |
|---|---|---|
| `rates.puck` | `Rate`, `Rate2`, `Rate3`, `Turn`, `step`, `step2`, `step3`, `turn` | Drift-free per-second motion across fixed ticks (keeps sub-step remainder). |
| `springs.puck` | `Spring`, `follow` | Closed-form damped springs over 1–3 lanes. |
| `chance.puck` | `below`, `between`, `chance`, `philox`, `hash2`, `hash3` | Scaling a uniform draw (`next_random(sea)` or `random_at(sea, j)` from a `random` source), the Philox4x32-10 block with Random123's known answers, and PCG3D 2D/3D lattice hashes. |
| `noise.puck` | `value`, `slope`, `value3`, `slope3` | Smooth 2D/3D value noise; ticks and shaders agree at corners. |

### Views, sorting, text, and raw bytes

| Module | Exports | Use for |
|---|---|---|
| `views.puck` | `most`, `copy`, `clear`, `equal`, `before`, `blank` | Bounds-checked byte view ops (`[u8]` / `&[u8]`), safe downward overlap on `copy`. |
| `sorts.puck` | `by_key`, `order`, `order_in` | Stable ascending sort of parallel `u64` keys and `u32` ids (insertion, rank, or LSD radix). `order` puts up to 4,096 things of any type in the order of a block, `before = (a, b) { ... }`; `order_in` takes more, with room from the caller. |
| `lists.puck` | `place`, `first`, `count`, `holds`, `best`, `reverse`, `shuffle` | Questions and small changes over a view of any type, by a block. |
| `queues.puck` | `Queue(T)`, `push`, `pop`, `peek`, `clear` | Up to 32 things of one type that wait, in state. |
| `texts.puck` | `Cursor`, `Writer`, `until`, `follows`, `take`, `word`, `number`, `put`, `put_low`, `put_number`, `put_hex`, `written` | Bounds-checked text parsing and formatting into byte views. |
| `bytes.puck` | `copy`, `fill`, `equal`, `blank`, `order`, `length`, `append`, `unhex`, `decimal`, `given` | **Raw-pointer unchecked ops** (raw node/stub code only; prefer `Views` and `Texts` where lengths are known). |

### Hashing and cryptography

| Module | Exports | Use for |
|---|---|---|
| `xxh3.puck` | `Sums`, `Hash`, `hash`, `begin`, `update`, `finish` | XXH3-128 for trusted inputs (state hashes). |
| `sha256.puck` | `Hash`, `compress`, `by_word`, `by_instruction`, `begin`, `update`, `finish`, `hash` | FIPS 180-4 SHA-256 with runtime SHA-instruction dispatch. |
| `sha384.puck` | `Hash`, `begin`, `update`, `finish`, `hash` | SHA-384 for public inputs only (not constant-time). |
| `p384.puck` | `Signature`, `on_curve`, `check_signature`, `verify` | ECDSA P-384 verification for public data only (variable time). |

### Worlds, seats, and node runtime

| Module | Exports | Use for |
|---|---|---|
| `gamepads.puck` | `Stick` | Standard gamepad seat record (`dir`, `buttons`). |
| `identities.puck` | `Identity`, `Checkpoint`, `Recorded`, `world`, `is_world`, `family`, `before`, `begin_checkpoint`, `begin_recording`, `is_checkpoint`, `is_recording`, `is_recording_of` | World IDs, checkpoint headers, and recording headers (`experimental/vNext/spec/input.md`). |
| `boots.puck` | `version`, `recording`, `following`, `Boot`, `Entry`, `Scheduled`, `entries`, `switches`, `switches_of`, `good`, `record`, `follow` | Boot record parsing and validation (`experimental/vNext/spec/abi.md` §1). |
| `presentslots.puck` | `Region`, `Slot`, `half`, `room`, `before`, `halves`, `after`, `open`, `publish`, `hold`, `pin`, `unpin` | Triple-slot tick-to-frame handoff (`experimental/vNext/spec/layout.md` §10). |
| `cpu.puck` | `Features`, `features`, `lacks` | `raw module`: cached `cpuid`/`xcr0` feature checks (`avx512` stays unset on this branch). |

## 2. Copy by language pattern

| Pattern you need | Example to read |
|---|---|
| Generic numeric functions (`where T in integer`, `unsigned`, `signed`) | `experimental/vNext/src/std/integers.puck` (`ceil_divide`, `floor_modulo`, `align_up`) |
| Lane-generic struct and functions (`where N in 2..=3`) | `experimental/vNext/src/std/boxes.puck` (`Box`, `around`, `overlap`, `nearest`) |
| Dual fixed-point + `float32` shader overloads | `experimental/vNext/src/std/vectors.puck` (`unit`), `experimental/vNext/src/std/rotations.puck` (`about`, `join`, `turn`) |
| Compile-time lookup table (`[for k in 0..N { ... }]`) | `experimental/vNext/src/std/angles.puck` (`arc`, `slope`), `experimental/vNext/src/std/bits.puck` (`halves`, `thirds`) |
| Exact `i128` solve with raw conversion (`raw`/`from_raw`) | `experimental/vNext/src/std/segments.puck` (`nearest_box`, `lane`) |
| Strong `property` with symmetry + convexity checks | `experimental/vNext/src/std/segments.puck` (`nearest_box`), `experimental/vNext/src/std/boxes.puck` (`crossed`, `cut`) |
| `property` checking the `none` branch via `else { return ... }` | `experimental/vNext/src/std/integers.puck` (`align_up`, `lcm`), `experimental/vNext/src/std/vectors.puck` (`unit`) |
| `workload` block with `Gallery model, not recorded` | `experimental/vNext/src/std/boxes.puck` (`is_empty`, `overlap`, `crossed3`), `experimental/vNext/src/std/integers.puck` (`floor_modulo`) |
| `workload` block matching recorded world lengths | `experimental/vNext/src/std/views.puck` (`copy`), `experimental/vNext/src/std/integers.puck` (`align_down`) |
| `u64x4` SIMD loop on byte/integer views | `experimental/vNext/src/std/views.puck` (`long_copy`, `clear`), `experimental/vNext/src/std/sorts.puck` (`deciding`) |
| `raw module` with `cell` cache and `cpuid`/`xcr0` | `experimental/vNext/src/std/cpu.puck` |
| Minimal world (`state`, `tick`, `pass`, `example`, owner input) | `experimental/vNext/spec/author.md` (ferry & meadow), `experimental/vNext/worlds/shoal/shoal.puck`, `experimental/vNext/worlds/marks/marks.puck` |
