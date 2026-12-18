# vNext spec

The normative interfaces of Puck vNext: what crosses a boundary between the slice's pieces, byte-exact where bytes cross,
thin in features and final in shape. P1 (compiler, composer, scheduler), P2 (GPU back end, ELF writer, Linux and RADV)
and P3 (SHA-256, the composite signatures, manifest, publisher, channel, store, PE writer) each build to these files and check
themselves against `vectors/`. The code that reads and writes every format is `../bootstrap/Formats` and PIR is
`../bootstrap/Pir`; their laws run with `dotnet run --project experimental/vNext/bootstrap/Laws`. Where a file and that
code disagree, the code's laws decide, and the disagreement is a defect to fix in the same change. `lang.md` (the
language's one page) is the lead's, from `../design/syntax/form-a.md`.

| File | Defines |
|---|---|
| [abi.md](abi.md) | the Puck ABI per ISA, the calling-convention table and generated thunks, the HostTable v1, gates, safe points, data-import cells |
| [image.md](image.md) | PKM, mapped bindings, the two-phase map, refusals, unwind, retirement, ahead-of-time linking (a door) |
| [executables.md](executables.md) | the stub's `ExecutableImage`, what the ELF64 and PE32+ writers make of it (symbols and call frames included), their `EXE` refusals |
| [pir.md](pir.md) | PIR's meaning; the records and text form in `bootstrap/Pir` are the definition; its lowering to SPIR-V: Shokado was evaluated and our own emitter kept ([report](../design/shokado/report.md)) |
| [layout.md](layout.md) | sizes and alignment, the layout descriptor, field identity by name with `from` lineage, pools and handles, the state hash, present slots |
| [plan.md](plan.md) | `build_key`, the interface hash, the plan's bytes, a tick's steps, migration programs, what compose refuses |
| [input.md](input.md) | `TickInput`, the chain, lease, checkpoint, port states and deliveries, prepare, switch, the report |
| [arithmetic.md](arithmetic.md) | `fixed`, `fixed32`, integers and streams: every operation's exact result |
| [frame.md](frame.md) | the GPU subset, push layouts, the frame program in our own terms, the frame thread, present timing |
| [budget.md](budget.md) | world and node budgets, the CPU need formula, admission, the driver check, outside memory |
| [release.md](release.md) | the manifest, certificates, head acceptance, the install record and selector, the stub's update |
| [channel.md](channel.md) | HTTP/1.1 endpoints with standard conditional requests, objects, build associations, reports |
| [lang.md](lang.md) | the lead's form-A language page. See [the independent slice and switch](../design/probes-spec/README.md) for its connection to the fixtures |

## Conventions (every file)

- **Integers** are little-endian, two's complement; `u8`…`u64`, `i8`…`i64`. Bytes are packed: no padding unless a field
  says so, and every padding or reserved byte is zero.
- **`D`** is a 32-byte SHA-256 digest (FIPS 180-4). In text it is 64 lowercase hex digits. A product's **name** is the
  SHA-256 of its exact bytes; nothing embeds its own hash.
- **`tag("x")`** is the ASCII bytes of `x` followed by one zero byte: every hash over structured data starts with its
  domain tag, so no two kinds of input can collide (`puck.state.v1`, `puck.chain.v1`, ...).
- **`str`** is a `u16` byte length then UTF-8, no terminator.
- **Canonical form.** Every binary and text format has exactly one encoding per value; readers refuse anything else
  (decode, re-encode, compare), so a hash names a meaning.
- **Magic.** Binary products start with eight bytes, `PUCK` and three letters naming the format, then its version
  byte: `PUCKPKM 01`, `PUCKPLN 01`, `PUCKLAY 01`, `PUCKFRM 01`.
- **Refusals** have a code (three letters for the file, two digits) and a text that states the problem and its fix.
  Prefixes: `ABI` abi, `PKM` image, `PIR` pir, `LAY` layout, `PLN` plan, `INP` input, `FIX` arithmetic, `FRM` frame,
  `BUD` budget, `REL` release, `CHN` channel, `EXE` executables. The language's own diagnostics (one letter, three digits) are `lang.md`'s.
- **Standards reused**, cited where used: SHA-256 and SHA-512 (FIPS 180-4), ML-DSA (FIPS 204), SLH-DSA (FIPS 205), ECDSA P-384 (FIPS 186-5), composite signatures (draft-ietf-lamps-pq-composite-sigs-15), HTTP/1.1 (RFC 9110, 9112), `Prefer`
  (RFC 7240), `immutable` (RFC 8246), the System V AMD64 psABI, Microsoft's x64 calling convention and unwind data, PE/COFF,
  ELF, std430 (Vulkan's layout rules), Vulkan 1.3 with synchronization2, SPIR-V 1.6, IEEE 754 roundTiesToEven, PCG32
  (O'Neill), SSA (Cytron et al.).

## Each choice, and where it is realised

`../design/choice.md`'s twenty decisions:

| # | Decision | Realised in |
|---|---|---|
| 1 | World: identity, one authority by signed lease, plan, one arena, one input stream; roles; own ticks | input.md §1, §4; layout.md §6; plan.md §4 |
| 2 | Sampled exports and event ports, recorded; pending output and floors in hashed state | input.md §2, §5; plan.md §2 (ports, exports) |
| 3 | Crossing over event ports, only the source aborts; authority transfer by checkpoint and successor lease | input.md §4, §5 (routes, deduplication); `std.cross` itself is a module, not a format |
| 4 | `TickInput` names the plan by hash; the chain and its genesis; the state hash excludes authority metadata | input.md §2, §3; layout.md §9 |
| 5 | Module → image + interface; `build_key` with ordered imports; one image for every OS; node plan per platform; two-phase map; separate mapped bindings | plan.md §1–§3; image.md §1–§5 |
| 6 | Compiler-defined layout, pools with occupancy bits, pool-qualified handles, identity with lineage, the 4 KiB-block state hash | layout.md §2–§9 |
| 7 | Saturating `fixed` and `fixed32`, exact result then ties to even; proved integers; one reference evaluator | arithmetic.md; `Formats/Fixed.cs` |
| 8 | Tick rule: derived order, `prev`, cycles refused, outbox order, PCG32 streams | plan.md §4; input.md §5; arithmetic.md §4 |
| 9 | Triple-buffered present blocks tagged by generation, tick and schema, pinned and rechecked | layout.md §10; frame.md §4 (push sources) |
| 10 | Prepare, then commit by `switch`; a deterministic refusal at T; per-release reports; rollback forward | input.md §6; plan.md §6; budget.md §5; channel.md §6 |
| 11 | The core updates itself: stub-owned gates, safe points, park, the node arena migrated, a stub-owned handle table | abi.md §5–§6; plan.md §6 |
| 12 | PKM for modules; the Puck ABI; generated thunks; unwind; data-import cells; x86-64-v3; one image pool | abi.md; image.md |
| 13 | The stub written in the language, PE32+ and ELF64 by `puckc`; immutable stubs, one atomic record, a selector, a health acknowledgement | release.md §4–§5; executables.md (the PE32+ and ELF64 writers); image.md (what the stub refuses) |
| 14 | SHA-256 names; composite signatures at category 5 (an SLH-DSA-SHA2-256s + P-384 root, ML-DSA-87 + P-384 signers and nodes); the canonical text manifest naming its scheme; a root compiled in, per-machine certificates; the last head persisted | release.md §1–§3 |
| 15 | HTTP/1.1; head long-poll; objects with ranges; compare-and-swap; build associations; reports | channel.md |
| 16 | Budgets proved by the composer, node pools reserved at boot, commit at prepare, the driver's real requirements, outside memory measured | budget.md |
| 17 | GPU safety: inlined calls, no signed remainder, disjoint writes, derived barriers, `spirv-val`, register statistics at prepare | frame.md §2, §4; pir.md §4 |
| 18 | Vulkan 1.3, dynamic rendering, synchronization2, present timing by `present_id`/`present_wait`, a platform thread | frame.md §1, §5, §6 |
| 19 | A resident compiler, caches by interface hash, PIR as in the core design | pir.md; plan.md §1 |
| 20 | Effects inferred from blocks; floats only to presentation; references as parameters; no heap; fixes as data; form A | pir.md §4 (effects); layout.md §5 (names carry identity); `lang.md` |

## Decided here, where choice.md is silent

Each is decided by the charter (thin in features, final in shape; determinism; reuse before inventing):

- **Symmetric fixed range** (`MIN` excluded), so negation and absolute value are total (arithmetic.md §2).
- **`snorm16` is Vulkan's SNORM** (`v / 32767`), not Q0.15: a full stick is exactly 1, as form A says (arithmetic.md §2).
- **The plan has three hashes:** the plan hash (switches, chain, manifest), `sim_plan` (the state hash) and the present
  schema, so a colour or shader edit leaves state hashes unchanged (plan.md §2).
- **An image names its `code_key`,** the PIR it was made from, and not the `build_key`, which covers the pass beside it
  (plan.md §1, image.md §2).
- **One world plan everywhere:** code entries list an image per ISA and the present section a frame program per GPU code
  target (plan.md §2), following the owner's 14:50 ruling.
- **`TickEnv` and `MigrateEnv` layouts**, the read and write pointer tables (abi.md §1).
- **Each present slot holds both halves** (previous and current), so a frame never interpolates across publications or
  schemas (layout.md §10).
- **Loops run at least once and exit at their bound**, so every loop is total (pir.md §3.1).
- **Removal must be explicit:** a removed field's key is retired, and keys, `was` and retired keys never collide
  (layout.md §5).
- **The arena is a multiple of 4096 and blocks are 64-aligned**; the world block holds seats, port states and `prev`
  shadows (layout.md §6).
- **The first tick is 1**; genesis is tick 0 (input.md §1, §3).
- **HTTP's own conditional requests** for the head's long-poll and compare-and-swap, in place of `?after=` and a custom
  CAS (channel.md §2, §3).
- **Shader entries take bound parameters and return bound results**, as SPIR-V's interface and Shokado's stage functions
  do (pir.md §5).
- **The frame program is in our own terms** (formats, usages, accesses), with Vulkan its one executor (frame.md §4).
- **Form-A triangle** (frame.md §3). The corner order and size match the existing PIR fixture. A scalar source
  program keeps its own field keys and authored push members. Its layout hashes differ from the vector fixtures.
- **The HostTable v1's 27 entries**, its header with platform, ISA and capabilities (abi.md §5).
- **Text formats for the install record, certificates, build associations and reports**, in the manifest's style
  (release.md, channel.md, input.md).

## Open, each with the test that settles it

| Question | Test |
|---|---|
| The input relay's transport (`TickInput` streams, prepare acknowledgements, event deliveries) | channel.md §7: the four-machine M2 run |
| TLS before a channel leaves the LAN | decide before any internet channel exists |
| Windows stack walks through our frames (the exact `UNWIND_INFO` the emitter writes) | image.md §2: register `image/hello`'s rows with `RtlAddFunctionTable` and walk them in WPA |
| Replacing the selector in band | release.md §5 |
| `std.cross`'s exact messages over event ports | a two-world crossing test on one node, then two |
| A warm compile under 100 ms; M1 against 1,519 ms | P1's log; step 7 |

## Doors (built later, not closed now)

AArch64 (ISA 2, AAPCS64) in abi.md §1–§2; UEFI and console platforms in the HostTable (abi.md §5), the plan's platform
field (plan.md §2) and the manifest's platforms (release.md §1); a PE subsystem for EFI applications (executables.md §3);
ahead-of-time-linked plans where code cannot be mapped at run time (image.md §8, plan.md §6); other GPU executors and
code targets (frame.md, the seam).
