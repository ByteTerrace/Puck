# std

The standard modules written in the language: no OS, no host, so a stub, a tool or a node links them alike.

| Module | What |
|---|---|
| [Rates](rates.puck) | `step`, `step2`, `step3` and `turn`: fixed rates and turns without losing fractional steps. [Moon](../../worlds/moon/moon.puck) drops a body 81 m in 10 s. |
| [Angles](angles.puck) | `unit64` turns (`sincos_half` keeps the half step for rotations). |
| [Vectors](vectors.puck) | Plane ops (append `3` for space); `within` compares squared distances; `unit` gives `unit64` components. |
| [Rotations](rotations.puck) | `unit64x4` quaternions; `turn` rounds each `fixed64` coordinate once ([arithmetic.md](../../spec/arithmetic.md)). |
| [Boxes](boxes.puck) | Axis-aligned boxes (append `3` for space); touching counts. [Court](../../worlds/court/court.puck) bounces a ball among bricks. |
| [Headings](headings.puck) | Plane `unit64x2` rotations (also produced by `Vectors.unit`). |
| [Places](places.puck) | `Place`: a point and rotation as one transform. |
| [Noise](noise.puck) | Smooth value and slopes (`Chance`-keyed so tick and shader match: tick within 6·10⁻⁵ value / 1.2·10⁻⁴ slope, shader within 2·10⁻⁶). `at` counts from `cell` for far precision. |
| [Springs](springs.puck) | Exact damped spring step at any tick rate (0.3 µs on the Deck). [Stroll](../../worlds/stroll/stroll.puck) uses it. |
| [Bits](bits.puck) | Fermat/every-third-block masks, 2D/3D spreading and gathering, leading-bit comparison, spans, power-of-two capacities. |
| [Zorder](zorder.puck), [Sorts](sorts.puck) | keys that number cells so that near cells have near keys, the order of positions without a key, the next key inside a box; and a sort of keys with the numbers of their things. The [cells world](../../worlds/cells/cells.puck) shows both |
| [Chance](chance.puck) | Seeded lattice hashes (`hash2`/`hash3`) and draw helpers over a word or `next(sea)` (`spec/arithmetic.md` §4). |
| [Views](views.puck) | Copies, comparisons and order of bounded byte views. |
| [Bytes](bytes.puck) | Same on bare addresses, plus zero-terminated text, for OS/launcher code. |
| [Texts](texts.puck) | Text cursors and writers over views (`spec/lang.md` §11). |
| [Presents](presents.puck) | Present slots (`spec/layout.md` §10). |
| [Identities](identities.puck) | World identity, checkpoint and recording headers (`spec/input.md` §1, §2, §4). |
| [Boots](boots.puck) | Boot record shapes (`spec/abi.md` §1). |
| [Cpu](cpu.puck) | `lacks` (missing ISA 1 / OS AVX support) and `features` (SHA extensions). |
| [Sha256](sha256.puck) | SHA-256 (FIPS 180-4) streaming. |
| [Sha384](sha384.puck) | SHA-384 (FIPS 180-4 §6.5) streaming. |
| [Xxh3](xxh3.puck) | XXH3-128 (xxHash v0.8.3, seed 0): machine fingerprint (`spec/layout.md` §9), never a name or signature digest. |
| [P384](p384.puck) | ECDSA P-384 + SHA-384 verification (FIPS 186-5 §6.4.2). |

Function signatures and docstrings come from `puckc reference experimental/vNext/src/std`.
In a shader, the same names in `Angles`, `Vectors`, `Rotations`, `Headings` and `Noise` take and give `float32` (except `raw_dot4`), rounded by each device.

[Marks](../../worlds/marks/marks.puck) calls `Chance` and `Bits` from a tick:
`puckc compose experimental/vNext/worlds/marks experimental/vNext/src/std/bits.puck experimental/vNext/src/std/chance.puck --out out/marks`.

`P384` handles public data only (keys, signatures, signed texts), so none of it runs in constant time. Numbers are six
u64 words; products are `mul_wide` and Montgomery multiplication (CIOS) for both p and n; inverses are Fermat's;
points are Jacobian, and `u1·G + u2·Q` is one pass of Shamir's trick. The law `std/p384-references` holds it against NIST CAVP and Project
Wycheproof (`spec/vectors/ecdsa-p384-sha384/provenance.txt`). A table for G, windowed scalars and a reduction for p's special form are the
known headroom.

## Measurement: state hash (XXH3-128 vs SHA-256)

2060 (Intel i5-8400, no SHA extensions, Windows 11 10.0.26300, .NET 11, 4–7% CPU load, 2026-12-19; median of 41 trials, slice tick of 4,222, min–max of 3 runs).

| | SHA-256 | XXH3-128 | Speedup |
|---|---|---|---|
| 4 KiB block (`hash`) | 31.3–31.4 µs | 0.57–0.59 µs | 54× |
| 4 KiB arena state hash | 33.2–33.3 µs | 0.71–0.72 µs | 46× |
| 4 MiB arena state hash | 32.4–32.6 ms | 0.58 ms | 56× |
| whole slice tick | 35.2 µs | 2.96–2.97 µs | 12× |

Scalar code only (clang 23 `-O2` C loop on 4 KiB: 0.39–0.40 µs scalar, 0.19 µs 128-bit SIMD, 0.12 µs 256-bit SIMD).

## Measurement: copies, comparisons, digests

i5-8400, Windows 11 Pro, 2026-12-19, ns per call:

| Bytes | 7 | 12 | 32 | 100 | 4,096 |
|---|---|---|---|---|---|
| `copy` | 1 | 2 | 2 | 5 | 139 |
| `equal` | 5 | 4 | 4 | 10 | 271 |

`Sha256.hash`: 293 ns for 32 B, 4.18 ms for 1 MiB. `Sha384.hash`: 2.69 ms for 1 MiB.
