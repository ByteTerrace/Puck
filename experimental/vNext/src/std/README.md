# std

The standard modules written in the language: no OS, no host, so a stub, a tool or a node links them alike.

| Module | What |
|---|---|
| `Bytes` | copies, fills, comparisons, lengths, hex and decimal |
| `Cpu` | CPU feature check: `features` (SHA extensions via CPUID leaf 7, EBX bit 29) |
| `Sha256` | SHA-256 (FIPS 180-4), streaming: `begin`, `update`, `finish`, `hash` |
| `Sha384` | SHA-384 (FIPS 180-4 §6.5), the same shape |
| `Xxh3` | XXH3's 128-bit form (xxHash v0.8.3's `doc/xxhash_spec.md`), seed 0, the same shape: a fingerprint for comparing what our own machines computed (`spec/layout.md` §9), never a name or a signature's digest |
| `P384` | ECDSA P-384 with SHA-384 verification (FIPS 186-5 §6.4.2): `check_signature`, `check_point`, `on_curve`, `verify` |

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
law's 20-times bar guards against regressions. M9's code-quality bar is the language against C of the same algorithm,
which is to come. Three runs gave medians of 2.48 to 2.60 ms against 275 to 285 µs, a ratio of 8.7 to 9.3. Measured
2026-12-18 on the 2060: Intel i5-8400 (6 cores, x86-64-v3, no SHA extensions), 16 GB, Windows 11 Pro 10.0.26300,
.NET 11, CPU load about 10% before and after. The bar the law holds is a median within 20 times .NET's.

Where the time goes: two Fermat inversions (about 770 Montgomery squarings), and 384 doublings with about 288 general
additions, each multiplication a generic six-word CIOS that does not use p's special form. A precomputed table for G,
windowed scalars, and a reduction for p's special form are the known headroom. A C reference joins the table when clang
is available.

## Measurement: SHA-256 per 4 KiB block

A baseline for the node's hashing budget (a 20 µs tick), measured before puckc inlined calls or had the bit built-ins and kept as that baseline; today's figures are in `../../bootstrap/Compiler/README.md`. One 4 KiB block, 2,000 runs after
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
