# vNext spec

The normative interfaces of Puck vNext, byte-exact where bytes cross. Format readers and writers live in
`../bootstrap/Formats`, PIR in `../bootstrap/Pir`, and executable writers in `../bootstrap/Executables`; their laws run
with `dotnet run --project experimental/vNext/bootstrap/Laws` against [`vectors/`](vectors/README.md). Where a file and
tested code disagree, the laws decide and the disagreement is fixed in the same change. For the twenty architectural
decisions behind these contracts, see [`../design/choice.md`](../design/choice.md).

| File | Defines |
|---|---|
| [abi.md](abi.md) | Puck ABI, entry points, boot record, foreign thunks, HostTable v1, gates, retirement epochs, data cells |
| [image.md](image.md) | PKM container, mapped bindings, two-phase `host.map`, unwind, retirement |
| [executables.md](executables.md) | `ExecutableImage`, ELF64 and PE32+ writers, PE identity and stamping |
| [pir.md](pir.md) | PIR structured SSA (`bootstrap/Pir`), effects, compiler-owned range facts, verifier, SPIR-V lowering |
| [layout.md](layout.md) | `state` and `gpu` layout rules, `PUCKLAY`, lineage, pools and handles, restore checks, XXH3-128 state hash, present slots |
| [plan.md](plan.md) | `build_key`, interface hash, `PUCKPLN`, tick sequence, derived and authored migrations |
| [input.md](input.md) | `WorldId`, `TickInput`, recordings, chain, lease, checkpoint, port states, prepare, switch, reports, device ring |
| [arithmetic.md](arithmetic.md) | `fixed`, `fixed32`, integers and PCG32 streams: exact simulation results |
| [frame.md](frame.md) | Vulkan 1.3 executor, GPU subset, push layouts, `PUCKFRM`, frame thread, present timing and pacing |
| [budget.md](budget.md) | world and node budgets, operation and CPU/GPU need formulas, node pools and admission, outside memory |
| [release.md](release.md) | P-384 signatures, manifest, certificates, head acceptance, install record, selector, Windows signing |
| [channel.md](channel.md) | HTTP/1.1 head conditional GET/PUT, immutable objects, build associations, reports |
| [lang.md](lang.md) | the language definition (see [`../design/probes-spec/README.md`](../design/probes-spec/README.md) for fixtures) |

## Conventions

- **Integers** are little-endian, two's complement (`u8`…`u128`, `i8`…`i128`). Bytes are packed without implicit
  padding; every explicit padding or reserved byte is zero.
- **`D`** is a 32-byte SHA-256 digest (FIPS 180-4), written in text as 64 lowercase hex digits. A product's **name** is
  the SHA-256 of its exact bytes; nothing embeds its own hash.
- **`tag("x")`** is the ASCII bytes of `x` followed by one zero byte. Every hash over structured data starts with a
  domain tag (`puck.state.v2`, `puck.chain.v1`, …).
- **`str`** is a `u16` byte length followed by UTF-8 bytes, with no terminator.
- **Canonical form.** Every binary and text format has one valid encoding per value; readers refuse non-canonical encodings
  (decode, re-encode, compare), so a hash names a unique value.
- **Magic.** Binary products start with `PUCK`, three format letters and a version byte (`PUCKPKM 01`, `PUCKPLN 01`,
  `PUCKLAY 01`, `PUCKFRM 01`).
- **Refusals** pair a code (three file letters and two digits: `ABI`, `PKM`, `PIR`, `LAY`, `PLN`, `INP`, `FIX`, `FRM`,
  `BUD`, `REL`, `CHN`, `EXE`, and `NOD` in `../src/node/README.md`) with a single-sentence problem and fix. Language
  diagnostics (one letter, three digits) live in `lang.md`.
