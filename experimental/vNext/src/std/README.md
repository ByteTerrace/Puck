# std

The standard modules written in the language: no OS, no host, so a stub, a tool or a node links them alike.

| Module | What |
|---|---|
| [Rates](rates.puck) | `step`, `step2`, `step3` and `turn` advance fixed rates and turns without losing fractional steps. The [Moon](../../worlds/moon/moon.puck) drops a body 81 metres in ten seconds. |
| [Angles](angles.puck) | `sin`, `cos`, `sincos` and `of` (a vector's angle) in `unit64` turns. `sincos_half` keeps the extra half step for rotations. |
| [Vectors](vectors.puck) | `dot`, `cross`, `magnitude`, `distance`, `within`, `unit` and `mix` in the plane. Append `3` for space. `within` compares squared distances. `unit` returns `unit64` components. |
| [Rotations](rotations.puck) | `about`, `join`, `inverse`, `between` and `turn` use `unit64x4` quaternions. `turn` rounds each `fixed64` coordinate once. [Arithmetic](../../spec/arithmetic.md) gives the rounding rules and the built-in roots `isqrt` and `sqrt`. |
| [Headings](headings.puck) | `about`, `inverse`, `join`, `turn` and `between` in the plane. A heading is a `unit64x2`: a unit vector and the rotation that leads to it from positive x, so `Vectors.unit` gives one. |
| `Bits` | Fermat and every-third-block masks, two- and three-way spreading and gathering, leading-bit comparison, spans between marks and power-of-two capacities |
| `Chance` | `hash2` and `hash3` key signed lattice coordinates by a seed. Give `below`, `between` or `chance` a word from either hash or a tick's `next(sea)` (spec/arithmetic.md §4). |
| [Noise](noise.puck) | `value` from −1 to 1 and `slope`, which has the value and how steeply it rises along each axis, in the plane; append `3` for space. The words are `Chance`'s, so a tick and a shader get the same hills: the tick's value is within 5·10⁻⁵ of the exact one and its slopes within 1.2·10⁻⁴, a shader's within 2·10⁻⁶. `at` counts from `cell`: far out a shader gives the eye's cell whole and the rest as a float. Add several for finer ground, each with its own seed. |
| `Bytes` | copies, fills, comparisons, lengths, hex and decimal |
| `Texts` | text as views (`spec/lang.md` §11): a cursor that cuts, follows and reads numbers, and a writer that takes text, numbers and hex and says whether all of it fitted |
| `Presents` | present slots (spec/layout.md §10), written by the tick thread and read by the frame thread |
| `Identities` | what a world's name is made of, and the checkpoint and recording that begin with it (`spec/input.md` §1, §2 and §4) |
| `Boots` | the boot record's shapes (`spec/abi.md` §1): the stub writes it and the node reads it, whole and in order or not at all |
| `Cpu` | `lacks` names the first missing ISA 1 feature, including OS support for AVX, or returns null. `missing` checks the CPUID words alone. `features` reports the optional SHA extensions via CPUID leaf 7, EBX bit 29 |
| `Sha256` | SHA-256 (FIPS 180-4), streaming: `begin`, `update`, `finish`, `hash` |
| `Sha384` | SHA-384 (FIPS 180-4 §6.5), the same shape |
| `Xxh3` | XXH3's 128-bit form (xxHash v0.8.3's `doc/xxhash_spec.md`), seed 0, the same shape: a fingerprint for comparing what our own machines computed (`spec/layout.md` §9), never a name or a signature's digest |
| `P384` | ECDSA P-384 with SHA-384 verification (FIPS 186-5 §6.4.2): `check_signature`, `check_point`, `on_curve`, `verify` |

In a shader the same names of Angles, Vectors, Rotations, Headings and Noise take and give `float32`, but for `raw_dot4`. Each device rounds them its own way.

The [marks world](../../worlds/marks/marks.puck) calls both `Chance` and `Bits` from a tick. From the vNext root run
`puckc compose worlds/marks src/std/bits.puck src/std/draws.puck --out out/marks`. The plan binds imported functions
without a state block for either library. A tick passes state arrays as read-only views.

`P384` handles public data only (keys, signatures, signed texts), so none of it runs in constant time. Numbers are six
u64 words; products are `mul_wide` and Montgomery multiplication (CIOS) for both p and n; inverses are Fermat's;
points are Jacobian, and `u1·G + u2·Q` is one pass of Shamir's trick. Its laws are `std/p384-encodings`,
`std/p384-verify` (against .NET's signer) and `std/p384-references` (NIST CAVP and Project Wycheproof,
`spec/vectors/ecdsa-p384-sha384/provenance.txt`).

## Measurement (M9)

One verification of a signed 1,329-byte manifest, 400 runs after 20 warm-up, law `std/p384-bench`, before puckc inlined calls (after it, 1.1 to 1.2 ms on the 4070, the Steam Machine and the Surface's P cores; `../../bootstrap/Compiler/README.md`):

| Verifier | Median | p10 | p90 | Min | Max |
|---|---|---|---|---|---|
| the language (`P384.verify`) | 2.55 ms | 2.54 ms | 2.98 ms | 2.53 ms | 3.72 ms |
| .NET `ECDsa.VerifyData` (Windows CNG) | 275 µs | 275 µs | 278 µs | 274 µs | 550 µs |

Ratio 9.3: an algorithm gap, not one of code quality, and verification is rare, so the algorithm stays for now; the
law's 20-times bar guards against regressions. M9's code-quality bar against clang `-O2` on the same C algorithm is in
`../../bootstrap/Compiler/README.md` (`bootstrap/Laws/M9`). Three runs gave medians of 2.48 to 2.60 ms against 275 to
285 µs, a ratio of 8.7 to 9.3. Measured 2026-12-18 on the 2060: Intel i5-8400 (6 cores, x86-64-v3, no SHA extensions),
16 GB, Windows 11 Pro 10.0.26300, .NET 11, CPU load about 10% before and after. The bar the law holds is a median
within 20 times .NET's.

Where the time goes: two Fermat inversions (about 770 Montgomery squarings), and 384 doublings with about 288 general
additions, each multiplication a generic six-word CIOS that does not use p's special form. A precomputed table for G,
windowed scalars, and a reduction for p's special form are the known headroom.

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

## Measurement: SHA-256 per 4 KiB block

A baseline from when the state hash was SHA-256, measured before puckc inlined calls or had the bit built-ins and kept as that baseline; today's figures are in `../../bootstrap/Compiler/README.md`. One 4 KiB block, 2,000 runs after
200 warm-up, law `std/sha256-bench`, the digest checked against .NET's:

| Hasher | Median | p10 | p90 | Min | Max |
|---|---|---|---|---|---|
| the language (`Sha256.hash`) | 82.4 µs | 82.3 µs | 83.2 µs | 82.2 µs | 340 µs |
| .NET `SHA256.HashData` (Windows CNG) | 10.4 µs | 10.3 µs | 10.5 µs | 10.2 µs | 32.6 µs |

Ratio 7.9; three runs gave medians of 82.3 to 82.6 µs against 10.3 to 10.4 µs (ratio 7.9 to 8.0), at 5 to 12% CPU load,
on the same machine as above, which has no SHA extensions. That is 1.29 µs per 64-byte block, about 78 cycles per round:
each round calls `rotr` six times and the schedule lives in memory, which inlining and keeping the working variables in
registers are the known headroom for.

## Measurement: SHA-384 per 4 KiB block

Law `std/sha384-bench`, one 4 KiB block, 2,000 runs after 200 warm-up, the digest checked against .NET's, on the same
machine, three runs each at 1 to 11% CPU load:

| SHA-384 | Median | p10 | p90 | Ratio to .NET |
|---|---|---|---|---|
| shifts and ors, byte-by-byte big-endian words | 27.7 to 28.3 µs | 27.6 µs | 28.4 µs | 3.0 |
| the `rotr` built-in and `bswap` of a load or a store (`rorx`, `movbe`) | 18.5 µs | 18.5 µs | 18.6 µs | 2.0 |
| .NET `SHA384.HashData` (Windows CNG) | 9.1 to 9.4 µs | 9.0 µs | 9.6 µs | |

The built-ins make it 1.5 times faster. SHA-256 moved onto the same built-ins and the SHA instructions (`d5db276451`): 1.79 µs per 4 KiB on the 4070
and 1.85 µs on the Steam Machine (`../../bootstrap/Compiler/README.md`, measurements).
