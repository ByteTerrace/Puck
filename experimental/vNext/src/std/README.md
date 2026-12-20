# std

The standard modules written in the language: no OS, no host, so a stub, a tool or a node links them alike.

| Module | What |
|---|---|
| [Rates](rates.puck) | `step`, `step2`, `step3` and `turn` advance fixed rates and turns without losing fractional steps. The [Moon](../../worlds/moon/moon.puck) drops a body 81 metres in ten seconds. |
| [Angles](angles.puck) | `sin`, `cos`, `sincos` and `of` (a vector's angle) in `unit64` turns. `sincos_half` keeps the extra half step for rotations. |
| [Vectors](vectors.puck) | `dot`, `cross`, `magnitude`, `distance`, `within`, `unit` and `mix` in the plane. Append `3` for space. `within` compares squared distances. `unit` returns `unit64` components. |
| [Rotations](rotations.puck) | `about`, `join`, `inverse`, `between` and `turn` use `unit64x4` quaternions. `turn` rounds each `fixed64` coordinate once. [Arithmetic](../../spec/arithmetic.md) gives the rounding rules and the built-in roots `isqrt` and `sqrt`. |
| [Boxes](boxes.puck) | Boxes along the axes: do two `overlap`, does one hold a point (`holds`) or a box (`holds_box`), `joined`, `grown`, `cut`, and the part of a way that is in one (`crossed`). Touching counts. Append `3` for space. The [court](../../worlds/court/court.puck) has a ball among bricks. |
| [Headings](headings.puck) | `about`, `inverse`, `join`, `turn` and `between` in the plane. A heading is a `unit64x2`: a unit vector and the rotation that leads to it from positive x, so `Vectors.unit` gives one. |
| `Bits` | Fermat and every-third-block masks, two- and three-way spreading and gathering, leading-bit comparison, spans between marks and power-of-two capacities |
| `Chance` | `hash2` and `hash3` key signed lattice coordinates by a seed. Give `below`, `between` or `chance` a word from either hash or a tick's `next(sea)` (spec/arithmetic.md §4). |
| [Places](places.puck) | `Place`, a point and a rotation as one thing, for what is held by something larger. `point_out` and `point_in`, `way_out` and `way_in` for directions, `join`, `inverse` and `home`. |
| [Noise](noise.puck) | `value` from −1 to 1 and `slope`, which has the value and how steeply it rises along each axis, in the plane; append `3` for space. The words are `Chance`'s, so a tick and a shader get the same hills: the tick's value is within 6·10⁻⁵ of the exact one and its slopes within 1.2·10⁻⁴, a shader's within 2·10⁻⁶. `at` counts from `cell`: far out a shader gives the eye's cell whole and the rest as a float. Add several for finer ground, each with its own seed. |
| [Springs](springs.puck) | `follow` brings a number one tick nearer to a target as if on a spring; append `2` or `3` for the plane and space. Say how fast, how far it swings over and how eagerly it starts. It is the exact motion of a damped spring at any rate of ticks, so nothing grows, and it ends on the target itself. One takes 0.3 µs on the Deck. In the [stroll](../../worlds/stroll/stroll.puck) the walker's speed and the eye that follows are on one each. |
| `Views` | copies, comparisons and order of bytes whose view says how many they are |
| `Bytes` | the same at bare addresses, and text with a zero behind it, for the modules that take what a system or the launcher gives |
| `Texts` | text as views (`spec/lang.md` §11): a cursor that cuts, follows and reads numbers, and a writer that takes text, numbers and hex and says whether all of it fitted |
| `Presents` | present slots (spec/layout.md §10), written by the tick thread and read by the frame thread |
| `Identities` | what a world's name is made of, and the checkpoint and recording that begin with it (`spec/input.md` §1, §2 and §4) |
| `Boots` | the boot record's shapes (`spec/abi.md` §1): the stub writes it and the node reads it, whole and in order or not at all |
| `Cpu` | `lacks` names the first missing ISA 1 feature, including OS support for AVX, or returns null. `features` says whether the processor has the SHA extensions |
| `Sha256` | SHA-256 (FIPS 180-4), streaming: `begin`, `update`, `finish`, `hash` |
| `Sha384` | SHA-384 (FIPS 180-4 §6.5), the same shape |
| `Xxh3` | XXH3's 128-bit form (xxHash v0.8.3's `doc/xxhash_spec.md`), seed 0, the same shape: a fingerprint for comparing what our own machines computed (`spec/layout.md` §9), never a name or a signature's digest |
| `P384` | ECDSA P-384 with SHA-384 verification (FIPS 186-5 §6.4.2): `on_curve` for a key, `check_signature` for a signature before any arithmetic, then `verify` |

In a shader the same names of Angles, Vectors, Rotations, Headings and Noise take and give `float32`, but for `raw_dot4`. Each device rounds them its own way.

The [marks world](../../worlds/marks/marks.puck) calls both `Chance` and `Bits` from a tick. From the vNext root run
`puckc compose worlds/marks src/std/bits.puck src/std/draws.puck --out out/marks`. The plan binds imported functions
without a state block for either library. A tick passes state arrays as read-only views.

`P384` handles public data only (keys, signatures, signed texts), so none of it runs in constant time. Numbers are six
u64 words; products are `mul_wide` and Montgomery multiplication (CIOS) for both p and n; inverses are Fermat's;
points are Jacobian, and `u1·G + u2·Q` is one pass of Shamir's trick. The law `std/p384-references` holds it against NIST CAVP and Project
Wycheproof (`spec/vectors/ecdsa-p384-sha384/provenance.txt`). A table for G, windowed scalars and a reduction for p's special form are the
known headroom.

## Measurement: the state hash, XXH3 in place of SHA-256

What a tick pays for `spec/layout.md` §9, before and after it moved from SHA-256 to XXH3-128. The 2060's PC, which has no SHA extensions: Intel
i5-8400, Windows 11 Pro 10.0.26300, .NET 11, 4 to 7% CPU load, 2026-12-19. Laws `measure/std`, `measure/state-hash` and `measure/node-tick`; each figure
is the median of 41 trials (the tick's, of 4,222), lowest and highest of three runs.

| | SHA-256 | XXH3-128 | Times faster |
|---|---|---|---|
| one 4 KiB block (`hash`) | 31.3 to 31.4 µs | 0.57 to 0.59 µs | 54 |
| the state hash of a 4 KiB arena | 33.2 to 33.3 µs | 0.71 to 0.72 µs | 46 |
| the state hash of a 4 MiB arena | 32.4 to 32.6 ms | 0.58 ms | 56 |
| a tick of the slice in the node, whole | 35.2 µs | 2.96 to 2.97 µs | 12 |

So on this PC SHA-256 spent almost two ticks at 60 Hz on 4 MiB of state. What is left of the slice's tick is mostly the chain, still SHA-256.

It is plain scalar code. The same loop in C (clang 23, `-O2`, no vectors) takes 0.39 to 0.40 µs for the 4 KiB, with 128-bit vectors 0.19 and with
256-bit ones 0.12: the language has no 64-bit lanes to write that with.

## Measurement: copies, comparisons and the hashes of names

An Intel i5-8400, which has no SHA extensions, Windows 11 Pro, 2026-12-19, a program linked with each, ns a call:

| Bytes | 7 | 12 | 32 | 100 | 4,096 |
|---|---|---|---|---|---|
| `copy` | 1 | 2 | 2 | 5 | 139 |
| `equal` | 5 | 4 | 4 | 10 | 271 |

`Sha256.hash` takes 293 ns for 32 bytes and 4.18 ms for 1 MiB, `Sha384.hash` 2.69 ms for 1 MiB. What the SHA instructions and other machines make of
them is in `../../bootstrap/Compiler/README.md`.
