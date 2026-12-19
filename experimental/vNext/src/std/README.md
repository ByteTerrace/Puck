# std

The standard modules written in the language: no OS, no host, so a stub, a tool or a node links them alike.

| Module | What |
|---|---|
| `Bytes` | copies, fills, comparisons, lengths, hex and decimal |
| `Sha256` | SHA-256 (FIPS 180-4), streaming: `begin`, `update`, `finish`, `hash` |
| `Sha384` | SHA-384 (FIPS 180-4 §6.5), the same shape |
| `P384` | ECDSA P-384 with SHA-384 verification (FIPS 186-5 §6.4.2): `check_signature`, `check_point`, `on_curve`, `verify` |

`P384` handles public data only (keys, signatures, signed texts), so none of it runs in constant time. Numbers are six
u64 words; products are `mul_wide` and Montgomery multiplication (CIOS) for both p and n; inverses are Fermat's;
points are Jacobian, and `u1·G + u2·Q` is one pass of Shamir's trick. Its laws are `std/p384-encodings`,
`std/p384-verify` (against .NET's signer) and `std/p384-references` (NIST CAVP and Project Wycheproof,
`spec/vectors/ecdsa-p384-sha384/provenance.txt`).

## Measurement (M9)

One verification of a signed 1,329-byte manifest, 400 runs after 20 warm-up, law `std/p384-bench`:

| Verifier | Median | p10 | p90 | Min | Max |
|---|---|---|---|---|---|
| the language (`P384.verify`) | 2.55 ms | 2.54 ms | 2.98 ms | 2.53 ms | 3.72 ms |
| .NET `ECDsa.VerifyData` (Windows CNG) | 275 µs | 275 µs | 278 µs | 274 µs | 550 µs |

Ratio 9.3: an algorithm gap, not one of code quality, and verification is rare, so the algorithm stays for now; the
law's 20-times bar guards against regressions. M9's code-quality bar is the language against C of the same algorithm,
which is to come. Three runs gave medians of 2.48 to 2.60 ms against 275 to 285 µs, a ratio of 8.7 to 9.3. Measured
2026-12-19 on the 2060: Intel i5-8400 (6 cores, x86-64-v3, no SHA extensions), 16 GB, Windows 11 Pro 10.0.26300,
.NET 11, CPU load about 10% before and after. The bar the law holds is a median within 20 times .NET's.

Where the time goes: two Fermat inversions (about 770 Montgomery squarings), and 384 doublings with about 288 general
additions, each multiplication a generic six-word CIOS that does not use p's special form. A precomputed table for G,
windowed scalars, and a reduction for p's special form are the known headroom. A C reference joins the table when clang
is available.
