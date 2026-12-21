# Versions by processor tier

**This page ends** when versions are built, and [its text](text.md) moves to the language reference, or when the first world of real size
shows no function whose upper version would save 2% of a tick. The profile of `worlds/nightshift` decides.

A module can be compiled twice: once for every processor Puck runs on (the low end, ISA 1) and once for processors with AVX-512
and the instructions around it (the upper end, ISA 2). The plan lists both images. The stub reads the processor once, before it maps
anything, and maps the upper image only where the processor has it and the tuning table does not skip it. The node logs what it
chose. A simulation gives the same bits at both ends: in simulation code an upper image differs from the low one only where a proof
says the results are equal.

The text for authors is [proposed here](text.md), for the language reference once it is built. Nothing here is built beyond
what [deposit and extract](../deposit/README.md) landed: `Tier.Low` and `Tier.Upper` in the emitter, and `puckc ask --code --upper`.

## What the author writes

Two words, apart from each other:

- **`tiered module`** names a module that is compiled at both ends. Its image is the unit bound at load. A module whose code travels
  into its callers (std) is never tiered itself: the module that copies it in is.
- **`upper fn f`**, right after `fn f`, is the body `f` has at the upper end. Same name, parameters, declared ranges, result and
  effect. Without one, `f` has one body and only the compiler's own choices differ between the ends.

```puck
/// Returns the squares a rook on `square` attacks over `occupied`: the rank's and the file's inner squares index tables of
/// 8 × 64.
export fn rook(square: u32 in 0..64, occupied: u64) -> u64 {
  return kindergarten(square = square, occupied = occupied)
}

// One `pext` indexes a table of every occupancy (800 KB), which a processor with 1 MB of L2 holds.
upper fn rook(square: u32 in 0..64, occupied: u64) -> u64 {
  return extracted[base[square] + u32(extract(occupied, masks[square]))]
}

every(square: u32 in 0..64, occupied: u64) {
  rook(square = square, occupied = occupied) == walked(square = square, occupied = occupied)
}
```

```puck
tiered module Drift   // worlds/cells: Zorder.key2 runs 256 times a tick; at the upper end it is two `pdep`
```

`every` and `example` run once for each body. `check` also draws the function's edges and 400 cases and refuses a version that
returns anything else (`X011`, with the case). Callers are checked against the one declaration, and a constant that calls `f` runs
the low body.

The compiler's own choices need no words: `deposit` and `extract` become `pdep` and `pext` at the upper end and plain operations at
the low (Lower/Deposits.cs); a three-input bitwise function becomes one `vpternlogq` at the upper end (next).

## Three questions, three owners

They are kept apart because they fail apart: a wrong availability bit crashes, a wrong tuning row costs time, a wrong proof desyncs.

| Question | Answered by | From | When |
|---|---|---|---|
| Can this processor run the upper image? | the stub's `Cpu` | CPUID and XCR0 | once, before the node's own plan is mapped |
| Should it? | the tuning table in `Cpu`, rows in priority order | vendor, family, model | the same moment, once |
| Does the upper image give the same bits? | the build, from proofs | marks of the bits judge | at build; never at load |

**Availability.** The upper end is ISA 1 and x86-64-v4 (AVX-512 F, BW, CD, DQ, VL: LLVM's `X86_64V4Features`), with VBMI, VBMI2,
GFNI and VPCLMULQDQ (CPUID leaf 7: `ebx` bits 16, 17, 28, 30, 31; `ecx` bits 1, 6, 8, 10), and the OS saving opmask and ZMM state
(XCR0 bits 1, 2, 5, 6 and 7). Intel since Ice Lake with AVX-512 and AMD since Zen 4 have all of them; this desktop (family 25,
model 97) reports each. A processor that lacks one runs the low image. The emitter at the upper end may use exactly these.

**Tuning.** A row names an ISA, the bits it needs, and processors it skips by vendor, family and model. The first row that the
processor can run and does not skip wins; ISA 1 is last and always matches. Today there is one row above it, skipping nothing: every
processor with the upper bits runs `pdep` and `pext` in one µop. The Deck shows what a skip is for: its `pdep` is microcode, and
`Zorder.key2` takes 77.89 ns there against 3.62 at the low end. LLVM keeps the same apart: `TuningSlowPDEP` ("PDEP instruction is
slow") is a tuning of `znver1` and `znver2`, removed for `znver3`, and not a feature. Inside a tier the compiler makes code for its
slowest member: the low end's is Zen 2, so its `deposit` under a variable mask is a loop, not `pdep`.

The table lives in the stub because the stub maps the node's plan before the node runs: one resolver, at one moment, keeps every
plan of a session on one ISA. A new row needs a stub release; a wrong row costs speed, never bits. (The 18:35 decision gave the
table to the node; a `tiers` section in the node plan, which the stub reads before mapping it, is the way to honour that, at the
price of one more plan section.)

**Equivalence.** An upper image differs from the low one in two kinds of place, and each is proved apart:

- a **rule**: one PIR operation lowered differently at the two ends (`bits.deposit` as a loop or `pdep`, at 32 and 64 bits;
  `bits.extract`; later three-input bitwise functions as `vpternlogq`), each lowering proved against the operation's meaning for
  every input. The low lowering needs its proof too: if it were wrong, low and upper peers would disagree;
- a **version**: `upper fn f` proved equal to `fn f` for every input the declared ranges allow, as PIR against PIR.

The rest of the image is the same compiler on the same PIR at both ends, trusted as all compiled code is. This is narrower than
proving each upper image's bytes equal to the low image's, which the judge cannot do for code with memory, loops and calls, and which
would keep simulation at the low end for as long; what it leaves out is in "What breaks first". In code a world's `tick`,
`begin` or `migrate` reaches, the build uses an upper rule or version only if its mark is in [`marks.txt`](../judges/bits/marks.txt);
elsewhere it lowers as at the low end and says so once (`E016`, info). Presentation and node code use them once the law below
holds. If the two images come out byte for byte the same, the plan lists only ISA 1. The marks the build used are one more pair in
its key (`proved`, their digest), so a dropped mark moves exactly the images that used it.

## The binding

- **Images.** A tiered module builds two images from one check: `isa` 1 and `isa` 2 in the PKM header, one interface, the same
  imports in the same order (the union of both), the same exports at the same ordinals. Prices, records and best times name the
  ISA they speak for.
- **Plans.** Each code entry already lists `{isa, image}` rows sorted by ISA with shared slots ([plan](../../spec/plan.md#the-sim-section-in-order));
  a tiered module's entry has two. The plan is the same on every peer.
- **The stub.** `Cpu` computes the available bits and the chosen ISA once. `Plan.next_code` takes the row of the chosen ISA, or
  ISA 1 when the entry has no such row; `Pkm.read` accepts `isa` 2. `fill_slots` is unchanged: slots bind to whichever image of the
  target entry was taken. The launcher's `--tier low` caps the choice for timing and laws; nothing raises it above the processor.
- **The mask.** `host.cpu()` (entry 23, signature and HostTable hash unchanged) returns the available bits in 0–31 and the chosen ISA
  in 32–39. The node logs one line at start, `cpu 0x… isa 2 (avx512 vbmi vbmi2 gfni vpclmulqdq sha)`, so two peers' logs name
  their ends when a desync is read.

Stub edits, all forced by the compiler: `std/cpu.puck` (bits, rows, choice), `stub/plan.puck` (row choice), `stub/pkm.puck` (ISA 2),
`stub/host.puck` (the result of `cpu`), `stub/terminal.puck` (`--tier`).

## Laws

- **versions/equal**: each version against its function, and each tiered module's functions, compiled at the low end and at the
  upper, run natively on the edges and 400 drawn cases, and against the interpreter. The upper runs need the upper bits; elsewhere
  the law names them not run. Plants: a version wrong in one bit of one case; `pext` emitted for `pdep` at the upper end.
- **versions/replay**: each tiered world's recording replays to the same chain and state hashes with each image.
- **stub/tiers**: a plan with two rows maps the row the choice names, under a forced choice and under `--tier low`; a planted row
  order is caught. The node's log line carries the mask.

## What the bits judge needs

The judge ([bits](../judges/bits/README.md)) proves bytes against PIR over decision diagrams; it takes BMI2 on trust and has no
vectors or 128 bits.

| For | Its model needs |
|---|---|
| `pdep`, `pext` (the first rules) | Built: PDEP and PEXT, r32 and r64. Deposit and extract at both ends, and a 256-turn search that inlines one, are proved for every input ([deposit and extract at both ends](../judges/bits/README.md#deposit-and-extract-at-both-ends)) |
| versions (`rook`) | PIR against PIR (`Meaning.cs` on both sides); constant tables read at an index that depends on the input, as a choice over the index bits (10 std functions are unknown today for want of it) |
| `vpternlogq` and bit-sliced Life | EVEX (62), zmm0–31 at 512 bits, `vpternlogq`/`d` with its byte, `vmovdqu64`, `vpandq` `vporq` `vpxorq` `vpandnq`, `vpsllq`/`vpsrlq` by a constant, `valignq`, `vpermq`/`vpermt2q`, `vpbroadcastq`; no opmask while the forms stay unmasked |
| GFNI and carry-less curiosities | `gf2p8affineqb`, `vpshufb`, `vpermb`; `pclmulqdq`/`vpclmulqdq` and 128-bit results |

Per bit, `vpternlogq` is its byte read as a truth table, but eight cases do not show its operand order or which lanes it
writes: the linked bytes must be run on the model, as deposit's are.

## What breaks first

- **A miscompile in one image.** With one image, a compiler mistake gives every peer the same wrong bits. With two, a mistake that
  only the upper image meets (a register chosen differently around a `pdep`) desyncs the ends, and no rule or version proof covers
  it. versions/replay and the judge's `leaves` (bytes against PIR, function by function) are what find it.
- **A processor that claims what it cannot do.** A hypervisor that sets AVX-512 bits but not XCR0's ZMM state is caught by the XCR0
  test. One that hides bits gives the low end: safe. A virtual machine moved mid-session to a host without them faults on the first
  upper instruction, as every load-time choice does (ifunc too); nothing in a process can mend that.
- **A false proof.** Two peers at different ends desync; the per-tick state hash catches it at the first differing tick, and the logs
  name both ISAs. One false mark suspends all marks (decision 12-20 13:46): the next build lists ISA 1 alone for simulation.
- **A version that differs only where tests do not look.** Simulation never binds on tests: `X011` and the law catch what they draw,
  and the upper image waits for the mark.
- **A tuning row that is wrong.** Speed only, on the processors it names.
- **Cost.** A tiered module lowers and emits twice; checking is once. Store and laws double for it alone. Untiered modules and plans
  are unchanged.

## Prior art

- **GCC `ifunc` and `target_clones`** ([attributes](https://gcc.gnu.org/onlinedocs/gcc/Common-Attributes.html)): the version is
  "determined dynamically at load time", by features alone, and "it is up to you to make sure" the processor has them. Taken: the
  load-time choice. Not taken: no tuning apart from features.
- **Clang `target_version`, `target_clones`, `cpu_dispatch`** ([reference](https://clang.llvm.org/docs/AttributeReference.html)):
  resolved at load by priority and feature availability; with `cpu_dispatch`, when several match "the variant is selected in an
  unspecified manner". Not taken: our rows are a total order.
- **Rust `#[target_feature]` and `is_x86_feature_detected!`** ([std::arch](https://doc.rust-lang.org/std/arch/index.html)): the author
  places the check, and calling a featured function on a processor without the feature is unsafe. Taken: availability is a safety
  question and belongs to one place. Not taken: a check written at each call, as `Sha256.compress` has today.
- **glibc-hwcaps** ([ld.so(8)](https://man7.org/linux/man-pages/man8/ld.so.8.html)): whole libraries for x86-64-v2, v3 and v4,
  searched "in priority order", with `--glibc-hwcaps-mask`. Taken: a whole binary per level, a priority order, a cap for tests. Not
  taken: glibc's `glibc.cpu.hwcaps` tunable can also enable a feature
  ([tunables](https://sourceware.org/glibc/manual/latest/html_node/Hardware-Capability-Tunables.html)); our cap only lowers.
- **LLVM** ([X86.td](https://github.com/llvm/llvm-project/blob/main/llvm/lib/Target/X86/X86.td)): `TuningSlowPDEP` and
  `TuningSlowPEXT` on `znver1` and `znver2`, removed by `ZN3RemoveTuning`. Taken: tuning is not a feature.
- **Highway** ([quick reference](https://github.com/google/highway/blob/master/g3doc/quick_reference.md)): `foreach_target.h`
  "re-includes the translation unit … once per enabled target"; the target is detected on the first call;
  `SetSupportedTargetsForTest` runs every target on one machine. Taken: the author's unit compiled per target, and laws that run
  each end on one machine. Not taken: some operations return "implementation-defined values", acceptable outside simulation only.
- **simdjson** ([implementation selection](https://github.com/simdjson/simdjson/blob/master/doc/implementation-selection.md)):
  chooses the fastest implementation at first use, a whole parser at a time, and can be forced by assigning
  `get_active_implementation()`. Taken: the coarse unit and the forced choice for laws.
- **.NET** ([SIMD](https://learn.microsoft.com/en-us/dotnet/standard/simd)): such properties are "turned into constants by the JIT,
  so the branches you don't take are eliminated". Taken: inside one image the end is a constant; `upper fn` is chosen when compiling,
  never at run time.
- **Stockfish** ([Makefile](https://github.com/official-stockfish/Stockfish/blob/master/src/Makefile)): `ARCH=x86-64-bmi2` sets
  `-DUSE_PEXT` at build time, with no choice at run time. Not taken: the player should not pick the build.

## Why modules, and not functions

The judged design bound a named function through a slot, cloned with its callees. Binding whole images instead:

- costs no call: a function bound through a slot cannot be inlined into its callers, so its gain must pay an indirect call and a
  frame. Bound alone, `Zorder.key2` would pay both 256 times a tick to save 1.85 ns each (2.61 against 0.76 on the Steam
  Machine); bound with its caller's tick, once;
- needs no new import kind and no export thunks: plans already list images by ISA, and the stub already picks one;
- proves no more than functions would: equivalence is per rule and per version, whatever the unit bound.

What it costs: the whole module is lowered and emitted twice, so a module with one hot function pays for all of it. A module is
named by hand as the decision asks; a later `upper fn` on a function that should stay low is the lever if one needs it.

## Users, in order

1. `deposit` and `extract`: `tiered module Drift` (worlds/cells), timed on the Deck against this desktop and the Steam Machine.
   The bar (decision 12-19): 2% of a tick, or 1.5× for a named operation the compiler cannot match; `key2` alone is 3.4× on Zen 4.
2. The 2060's bitboards (branch desktop-2060-boards): `Boards.rook` and `bishop` with `upper fn` over the extracted tables. The
   rook's table missed Coffee Lake's 256 KB of L2 and lost to kindergarten there; Zen 4 has 1 MB.
3. Ternlog: three-input bitwise functions as one `vpternlogq`, with bit-sliced Life as its user.

Out: `Sha256.compress` keeps its check per call, since SHA spans the ends (the Deck has it, the i5-8400 does not). A third ISA
(x86-64-v3 with one-µop `pdep`: Zen 3, Intel without AVX-512) is one row and one image more; it waits for a measured caller. ARM64.

## Build order, once judged

The form and its checks (`T042`, `E015`, `X011`, `E016`), the second image and its plan row, the stub's choice and `--tier`, the
logged mask, then the three laws. The bits judge has PDEP and PEXT; it proves each caller's linked bytes apart, and until a
caller's are proved, simulation keeps ISA 1 there.
