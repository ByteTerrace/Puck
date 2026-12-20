# Reference tables

Run these groups with the [law runner](../../README.md#build-and-laws).

| Files | What the laws compare |
|---|---|
| [fixed/](fixed/) | `fixed/` reads conversions, literals and refusals; `front/formulas` compares arithmetic with big integers. Each row gives an operation and its expected value or refusal code after `=`. |
| [XXH3-128](xxh3-128/values.txt) | `xxh3/reference` and `std/xxh3` check the bootstrap and language implementations against 377 [xxHash answers](xxh3-128/provenance.txt). |
| [ECDSA P-384 with SHA-384](ecdsa-p384-sha384/provenance.txt) | `std/p384-references` reads 15 NIST CAVP and 280 Wycheproof cases. It accounts separately for [the low-s rule](../release.md). |

`std/sha256-paths` and `std/sha384` take their answers directly from .NET for the same input bytes. SHA-384 also checks three NIST examples.
