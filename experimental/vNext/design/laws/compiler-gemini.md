# Compiler-area laws audit (Gemini)

Audited at `f5698697ef` across all **457** compiler-area laws (13 prefixes); merged `63759ccc7b` afterward to unblock `x86/last-word-over-the-edge` on the gate. Confined `--plant --jobs 1` ran in an isolated scratch copy (34 bugs: 15 **UNSEEN** across targeted laws and all 960 quick laws in `Everywhere`, 15 passed by targeted law(s) and caught only elsewhere, 4 caught by target law and retracted). Planted lists: [compiler-gemini-unseen.txt](compiler-gemini-unseen.txt) and [compiler-gemini-per-law.txt](compiler-gemini-per-law.txt).

## Counts by verdict

|Prefix|Total|sound|vacuous|circular|weak|misleading|fragile|double|
|---|---:|---:|---:|---:|---:|---:|---:|---:|
|`atomic/`|4|0|0|0|3|0|1|0|
|`compiler/`|3|0|0|0|3|0|0|0|
|`enums/`|24|1|0|0|16|7|0|0|
|`fixed/`|10|4|0|1|5|0|0|0|
|`foreign-c/`|4|0|0|1|3|0|0|0|
|`front/`|231|16|0|0|215|0|0|0|
|`inline/`|5|0|0|0|5|0|0|0|
|`interfaces/`|15|0|0|0|15|0|0|0|
|`measure/`|7|0|1|0|2|3|1|0|
|`pir/`|47|8|0|2|34|3|0|0|
|`spirv/`|46|5|0|3|31|7|0|0|
|`types/`|14|1|0|0|13|0|0|0|
|`x86/`|47|21|0|0|21|2|3|0|
|**Total**|**457**|**56**|**1**|**7**|**366**|**22**|**5**|**0**|

## What we say (`not run`, quiet partial skips, unasserted figures)

- **HEAD `f5698697ef` baseline (fixed by merged `63759ccc7b`):** `--fast` on the 457 laws gave `443 hold, 1 failed, 0 not run, 13 skipped` (`x86/last-word-over-the-edge`, `X64PassLaws.cs:208`, `2048 one MiB buffers gave a frame of 8 bytes`). Merging `63759ccc7b` fixes the frame-size `R008` overflow.
- **Quiet partial skips (pass while leaving part unrun, saying so nowhere):**
  - `x86/walk` (`X64CallLaws.cs:265,339`): `if (OperatingSystem.IsWindows())` skips all `RtlVirtualUnwind`/`UNWIND_INFO` assertions on Linux and still passes.
  - `enums/shown` (`EnumLaws.cs:230-231`): `if (SpirV.SpirvVal.Tool is not null)` skips `SpirvVal.Check` without `spirv-val` and still passes.
  - `x86/cpuid` (`Sha256Laws.cs:105`): `if (X86Base.IsSupported)` skips all `cpuid` output assertions and still passes.
  - `measure/std` (`CodeQuality.cs:246`): `if (Sha256Laws.Supported)` silently skips `by_instruction` with zero output. *(Outside our area, `std/sha256` at `Sha256Laws.cs:179` has the same silent skip.)*
  - `measure/x86-against-clang` (`M9/Standard.cs:20-23`): prints `by_instruction not run: no SHA extensions` without throwing `LawFailure`, so the runner reports `pass`.
  - `compiler/one-sdk` (`CompilerLaws.cs:24`): `if (File.Exists(repository))` silently skips the repo-root `global.json` check.
  - `foreign-c/calls`, `foreign-c/executable-platform`, `x86/foreign-in`, `x86/foreign-out`: run only the host OS ABI (`Win64` or `SysV`), silently leaving the other unexecuted.
  - `spirv/values`, `spirv/forms`, `spirv/values-new`: `SpirVMeaning.cs:104-106`/`GpuValueLaws.cs:173` drop `paths > 16` uncounted; `Seeds.cs:21` passes `batches: 3` so `batch % 4 == 3` (`inVertex`) never runs; `GpuForms.cs:128` catches `PIR11` and quietly shrinks `Standing`.
  - `front/language-page` (`FrontLaws.cs:44`): silent no-op if `.Replace(...)` misses.
- **Unasserted figures:** all 7 `measure/` laws assert no timing or ratio bound (`measure/x86-against-clang` passed with `clamp_all` 1.216 and `snorm_all` 1.830 vs the charter's 1.2x bar; `measure/x86-against-ryujit` printed `add` 0.06 and `mul` 0.10 because RyuJIT hit 15.67/23.66 ns under load). `front/ranges-hold` (`RangeLaws.cs:69`), `front/conditions-narrow` (`:161`), and `front/proofs-hold` (`SourcePrograms.cs:461`, `Beliefs.Unseen`/`Short`) print coverage without asserting it.
- **Ran on neither Windows nor Linux today (`not run:`):** `m2/agree` (`M2Evidence.cs:216`, `experimental/vNext/evidence/` absent), `pe/defender`, and `stub/defender` (Defender exclusion check). Also environment-gated: `measure/clang-bytes` (`M9/Clang.cs:40`, exact `clang 19.1.6`), `atomic/store-buffer` (`AtomicLaws.cs:207`, no reordering observed), OS-specific ELF/Win/gamescope, and `spirv-val` laws.

## Non-sound laws (worst first)

### Vacuous (1)
- **`measure/x86-compile-cost`** (`M9/AgainstClang.cs:110`): discards return values of `Select()`, `Allocator.Allocate()`, and `Emitter.Emit()` with zero assertions on output or time (read). Replace: execute emitted bytes and assert stage ceilings, or move timings out of laws.

### Circular (7)
- **`fixed/shortest-round-trips`** (`FixedLaws.cs:153`): `Shortest` calls `Literal` so shared bugs cancel; never tests `Fixed32`. Proof: `audit fixed Shortest rejects Fixed32` passed target (caught by `pir/literals`). Replace: test `Fixed32`, near-`long.MaxValue`, and minimality with an independent rational parser.
- **`foreign-c/one-image`** (`ForeignCLaws.cs:120`): compares `Thunks.MakeOutbound` against itself. Proof: `audit foreign-c outbound thunk skips i32 sign extension` was **UNSEEN**. Replace: verify `Encode`/`Decode` byte identity and test both ABIs against independently decoded encodings.
- **`pir/push-matches-layout`** (`PirLaws.cs:71`): rebuilds `LayoutDescriptor` identically to `Slice.Push`, ignoring `Offset`, `Size`, `Name`, and `Verifier` (read). Replace: assert `p.Size == 32` and exact `(Offset, Name, Type)` per member.
- **`pir/tick-runs`** (`PirLaws.cs:87`): shares `Formats.Fixed` with `Slice.Tick`; ignores bytes outside `128..160` (read). Replace: check surrounding memory stays untouched and test `snorm16 == -32768`.
- **`spirv/values`**, **`spirv/forms`**, **`spirv/values-new`** (`GpuValueLaws.cs:268,305`; `Seeds.cs:21`): share `May.cs` (drops NaN/±Inf/`-0.0`); `GpuForms.cs:128` catches `PIR11` and quietly moves forms into `Refused`; `values-new` runs 3 batches so misses vertex shaders. Proof: `audit spirv Lower disables IMul via PIR11` passed `spirv/forms` (caught by `front/bounds`). Replace: pin `Standing`, fail on `paths > 16`, use 4 batches in `values-new`, check `position.z`/`w`, and validate `May.cs` independently.

### Misleading (22)
- **`measure/x86-against-clang`** (`M9/AgainstClang.cs:94`): passes with `clamp_all` 1.216 and `snorm_all` 1.830 (no ratio assertions); `ticks`/`update`/`matrix` lack independent oracles; SHA-384 tail lengths skip `puckc` (`Standard.cs:76-83`); `Standard.cs:21` prints `not run:` without throwing (run+read). Replace: assert 1.2x (or separate benchmarks), add independent oracles, test `puckc` tail lengths, and throw `not run:` without SHA-NI.
- **`measure/x86-against-ryujit`** (`CodeQuality.cs:121`): printed `add` 0.06 and `mul` 0.10 under load (RyuJIT 15.67/23.66 ns vs README 1.28/2.53 ns) with no ratio assertions (run+read). Replace: compare against `Formats`, add `snorm`/`clamp`, and enforce bounds or move out of laws.
- **`measure/std`** (`CodeQuality.cs:230`): `by_word`/`by_instruction` outputs never read; `if (Sha256Laws.Supported)` silently skips `by_instruction` with zero output (read). Replace: assert SHA digests and throw `not run:` without SHA-NI.
- **`enums/shown`** (`EnumLaws.cs:202,230-231`): checks push string only; `if (SpirV.SpirvVal.Tool is not null)` silently skips `SpirvVal.Check` without `spirv-val` (read). Replace: use `SpirVLaws.Validate` and check vertex/narrow/branch outputs.
- **`x86/walk`** (`X64CallLaws.cs:265,339`): `if (OperatingSystem.IsWindows())` silently skips all `RtlVirtualUnwind`/`UNWIND_INFO` checks on Linux; checks `rip` only (read). Replace: throw `not run:` or verify Linux unwind, and check restored callee-saved registers.
- **`x86/cpuid`** (`Sha256Laws.cs:84,105`): `if (X86Base.IsSupported)` silently skips all `cpuid` output assertions; unwatched (read). Replace: throw `not run:` if unsupported, wrap in `Native.Watched`, and pass dirty upper bits.
- **`enums/hot-update/a-name-changed-without-it`**, **`a-name-gone`**, **`a-name-retired-with-another-number`**, **`a-name-with-another-number`**, **`a-narrower-type`**, **`a-set-of-the-same-names`** (`EnumLaws.cs:249-255,268`): return at line 268 after checking the fix compiles; never call `Carried` (read). Replace: call `Carried` after the fix and assert `c.Worlds.Count == 0` on refusal.
- **`pir/refuse-twice`**, **`pir/refuse-undefined`**, **`pir/refuse-escaped-fact`** (`PirLaws.cs:41`): `Parser` throws `PIR02`/`PIR03` before `Verifier.Verify` runs. Proof: `audit pir verifier skips duplicate name check` was **UNSEEN**. Replace: build invalid `Pir.Module` trees directly and call `Verifier.Verify`.
- **`spirv/refuse-divisor`**, **`refuse-divisor-minus-one`**, **`refuse-remainder-divisor`**, **`refuse-signed-remainder`**, **`refuse-shift`**, **`refuse-shift-32`**, **`refuse-inlined-signed-rem`** (`SpirVLaws.cs:160-165,186`): all rejected by `Verifier.Verify` before `SpirV/Lower.cs` runs. Proof: `audit spirv Lower skips ProvedDivisor` was **UNSEEN**. Replace: pass `prove`d non-constant divisors/shifts past `Verifier` (or call `Lower.cs` directly).

### Weak (366)

**`atomic/` (3):** `atomic/interlocked` (`AtomicLaws.cs:106`) and `atomic/operands` (`:143`) are single-threaded and miss indexed operands/`u32` pressure; `atomic/contended` (`:161`) contends only `add(u64)`, `swap_if(u64)`, `exchange(u32)`. Proof: `audit atomic 32-bit xadd drops LOCK prefix` and `audit atomic 32-bit cmpxchg drops LOCK prefix` were both **UNSEEN**. Replace: contend all 3 ops at 32-bit and 64-bit, check returned old-value sums, and add indexed operands.

**`compiler/` (3):** `compiler/one-sdk` (`CompilerLaws.cs:14`) ignores nested `global.json`, `allowPrerelease`, and active SDK; `compiler/whole` (`:30`) hardcodes 5 DLLs (omits `Puck.Crypto` ref); `compiler/identity-is-code` (`:56`) perturbs only `puckc`/`Puck.Formats`, never `#US` strings. Proof: `audit compiler identity drops Pir SpirV Executables code` was **UNSEEN**. Replace: scan for stray `global.json`, derive closure from `puckc.deps.json`, and mutate code + `#US` in every closure assembly.

**`enums/` (16):** `values` (`EnumLaws.cs:51`) skips `busy`/`gone`; `unnamed` (`:75`) skips `>16`-arm unnamed values; `words-as-names` (`:120`) never calls `two()`; `match-reads-once` (`:142`) checks PIR text on 3 arms only; `cost-nothing` (`:163`) checks PIR only; `sets` (`:179`) never calls `stage`; `one-kind-at-a-time` (`:355`) skips recompile; `migrate` (`:336`) bypasses `Arena.Migrate` (proof: `audit enums migrate skips CopyTo arena` passed target, caught by `products/form-a-edits`). Hot-update laws `a-name-added`, `names-in-another-order`, `a-wider-type`, `a-name-changed-with-its-lineage`, `a-name-gone-and-retired-with-its-number`, `numbers-given-names`, `renumbered-alias`, `retired-alias` (`EnumLaws.cs:245-317`) seed 1-byte values via `Carried` (proof: `audit migration sign-extends unsigned enum widenings` passed `a-wider-type` and `numbers-given-names`, caught by `node/migrations`). Replace: execute `Arena.Migrate` with high-bit values (`0x8001`, `0x80`), call `stage`/`two()`, inspect x86 loads/`>16` arms, and recompile fixes.

**`fixed/` (5):** `add` (`FixedLaws.cs:14`) checks only negative `abs` and `a < b` for `min`/`max` (proof: `audit fixed abs always negates` and `audit fixed min always returns first operand` passed target, caught by `x86/fixed-random`); `convert` omits negative `from-int fixed32`/`floor fixed32`; `refuse` omits `raw > Max(Fixed32)` and non-`MIN/-1` acceptance; `int` omits plain `sub`/`u16`; `rational-agrees` (`:108`) correlates `t = i & 1` with `a`'s bucket. Replace: cover both signs/orderings, `Fixed32` bounds, decoupled RNG, and all fixed ops.

**`foreign-c/` (3):** `calls` (`ForeignCLaws.cs:104`) lacks mixed int+float args, stack floats, RSP alignment, callee-saved checks, and masks `spread` with `(int)` (proof: `i32` sign-extension drop **UNSEEN**); `executable-platform` (`:141`) checks one symbol name only, not targets or `ABI03`; `refuse-callback` (`:154`) checks one non-os value-returning callback. Replace: assert full 64-bit returns on narrow/mixed args, check `ABI03`/targets, and test void/os callbacks.

**`front/` (215):**
- `front/planted-*` (182 laws, `FrontLaws.cs:175-260`): check only code presence, non-empty fix, and `standIns: true` convergence in ≤12 rounds; wrong spans, garbage messages, cascading errors, and destructive stand-ins pass (read). Replace: assert exact codes, span, `StandIn`, and 1-round fix where non-cascading.
- Compile-only `Accepted` (13 laws, `FrontLaws.cs:25-50`): `slice`, `slice-constant`, `slice-color`, `slice-spin`, `slice-intpos`, `form-a-T1..T6`, `form-a-trials`, `language-page` call `Session.Check` only. Replace: compile and check lowered PIR/plans (and assert `language-page` replacements matched).
- Ranges/proofs (6): `ranges-hold` (`RangeLaws.cs:41`: skips `Rotl`/`Rotr`, `tally` unasserted); `ranges-join` (`:72`: tautological `Within`; proof: `Range.Any` passed target, caught by `front/bounds`); `ranges-fixed` (`:90`: 17 points, `NotZero` always false; proof: `audit front ranges-fixed always returns full range` was **UNSEEN**); `conditions-narrow` (`:123`: `i32` only, skips `0`, `beliefs.Count` unasserted); `proofs-hold` & `proofs-hold-new` (`SourcePrograms.cs:460`, `Seeds.cs:19`: `Unseen`/`Short` never asserted, `Early()` disabled). Replace: assert tightness/hit floors, widen domains, assert `Unseen` empty, and verify zipped `Prove` bounds match.
- Other `front/` (14): `flow`, `flow-new` (6-variant enum only, misses `>16` `Halved()`); `while-asks-no-more` (Interpreter only); `every-code` (12 unverified exemptions); `bounds` (no valid 1 MiB file); `saturation-can-make-zero` (compile-only); `missing-name-after-main` (accepts deleting `module`); `broken-import` (`Check` only); `read-bound` (8 MiB alloc allowed); `fix-json` (single diagnostic only); `damaged` (omits `Start <= End`); `bits` (one input, unchecked recompile); `processor-is-node-code` (omits `sha256_msg2`; proof: **UNSEEN**); `references-cross` (compile-only). Replace: add `>16`-arm enums, native checks, tighter alloc/span/code checks, `sha256_msg2`, and execute `references-cross`.

**`inline/` (5):** `small-functions-go`, `dead-arms-stay-legal`, `model`, `imports-stay-calls`, `budget-counts-what-runs` (`InlineLaws.cs:30-112`; `6` and `8` both class `3`). Proof: `Always`, `Whole`, and dead-arm pruning drops were all **UNSEEN**. Replace: pin fixed sizes for `Always = 8`/`Whole = 2048`/`kept.Contains`, assert pruned `If` counts, straddle a power-of-two boundary, and test stack-buffered imports.

**`interfaces/` (15):** `one-hash`, `binds`, `refuse-missing`, `refuse-extra`, `refuse-order`, `refuse-signature`, `refuse-effect`, `refuse-cost`, `refuse-no-cost`, `refuse-unknown`, `os-only-convention`, `os-only-sym`, `compose-binds-instance`, `refuse-compose-none`, `refuse-compose-two` (`InterfaceLaws.cs:62-195`). Proofs: stack-cost ceiling drop, `win64` skip, and `Names` type-drop were all **UNSEEN**; zero implementers crashes `Compose.cs:94-100` with `InvalidOperationException` instead of `W012`. Replace: test `stack` refusal, `win64`, extra types, `pure`-for-`node`, hash sensitivity, and zero-implementer composition.

**`measure/` (2):** `state-hash` (`CodeQuality.cs:193`), `node-tick` (`NodeLaws.cs:530`: tick count only, subtracts independently sorted arrays). Replace: check final state/chain, pair consecutive wakes, and cover edge sizes.

**`pir/` (34):** `control-runs` (`PirLaws.cs:115`: `%t = 1` cancels `%sum`; proof: `Convert` zeroed passed target, caught by `front/conditions-narrow`); `literals` (`:55`: ignores 3.5 of 7 consts; proof: `fixed32` zeroed passed target, caught by `x86/forms`); accepted `control`, `node`, `shape`, `stripes` (`:28`: `Same` compares printed text, no runtime for `node`/`stripes`); 28 remaining `pir/refuse-*` (`:41`: single-case fixtures miss sibling branches and bounds). Replace: use `%t != 1`, assert all 7 const bit patterns, compare structural records, and add sibling/boundary refusal fixtures.

**`spirv/` (31):** smoke/structural `shape-draw_vertex`, `shape-draw_fragment`, `control-fill`, `stripes-stripes`, `inlined`, `empty-arms`, `cover` (proof: `Select` swap passed, caught by `gpu/bits-readback`), `bits` (proof: `rotl`/`rotr` swap passed, caught by `gpu/bits-readback`), `clamp-crossed-lanes` (proof: `Lo`/`Hi` swap passed, caught by `gpu/forms`); `values-shown` (54.3%, never compiles SPIR-V); `refuse-saturating`, `refuse-f16`, `refuse-not-entry`, `refuse-push-size` (144 vs 128/132), `refuse-spirv-val` (accepts `" "`); `nested-local-array`, `local-array-past-end`, `short-division`, `shift-by-the-width`, `built-ins`, `rules-planted`, and all 10 `spirv/rule-*` (single-clause plants; proof: `OpSMod` drop **UNSEEN**; `OpSelect`/`OpPhi` bypasses `no-dynamic-local-array`). Replace: run `SpirVMeaning` on smoke/bits/clamp, track `OpPhi`/`OpSelect` pointers, plant every rule sub-clause, and check exact refusal text.

**`types/` (13):** `through-a-module` (`TypeLaws.cs:187`) and `linked-table` (`:320`) are compile-only; `implementation-exports-functions` (`:315`) checks `export const` only (proof: `Names` type-drop **UNSEEN**); `across`, `shared-block`, `cost-nothing`, `foreign`, `rebuilds`, `interface`, `old-interface`, `cycle`, `broken-import`, `hot-update` have partial field/case coverage (`Inputs` empty, `PKM23` param unchecked, `hot-update` never writes `last` or runs `Arena.Migrate` on delete+rename). Replace: execute both compile-only laws, refuse exported types, add `input`/param/cost-class cases, and run `Arena.Migrate`+`CheckRestore`.

**`x86/` (21):** `floats` (`X64CallLaws.cs:13`: non-negative `i64`/`u64`, 2-use `%c`; proofs: `u64 >= 2^63` and `f32 Eq NaN` drops passed target, caught by `x86/forms`); `addresses-of-each-arm` (`X64PassLaws.cs:114`: `then` arm dead); `memory-in-order` (`:367`: IR-only, `Update` clears `folded > 2000`); `forms`, `forms-new`, `wide-integers` (zeroed result slots); `programs`, `programs-new` (narrow `args`, `CallPointer` unwatched); `fixed-random`, `integers-random`, `foreign-out` (no SysV stack args), `calls`, `foreign-in` (untested non-default `MXCSR`/stack args), `memory`, `loops-of-the-greatest-bound`, `long-sums` (`& 1` mask), `packed`, `component-tick`, `sha256-steps`, `stack-keeps-saved-registers`, `wide-floats`. Replace: sentinel-fill result buffers, cover `u64 >= 2^63`/single-use float compares/`most = 4`, watch `CallPointer`, and check non-default `MXCSR`.

### Fragile (5)
- **`atomic/store-buffer`** (`AtomicLaws.cs:181`): `not run` on <2 cores or zero reordering; tests `exchange(u32)` only (32-bit `xadd`/`cmpxchg` `LOCK` drops **UNSEEN**). Replace: cover all 3 ops at 32/64-bit plus deterministic `0xF0`/`xchg` encoding checks.
- **`measure/clang-bytes`** (`M9/Clang.cs:43`): requires exact `clang 19.1.6` (read). Replace: continue past failing binaries and scope as fixture-reproducibility only.
- **`x86/sigma-is-rorx`** (`BitLaws.cs:117`): never executes; masks `VEX.W`/`R`/`X`/`B` and ignores ModRM. Proof: `audit x86 rorx forces 32-bit width` passed target (caught by `x86/bits`). Replace: decode full VEX/ModRM and execute outputs.
- **`x86/big-endian-is-movbe`** (`BitLaws.cs:171`): unaligned byte scan matches immediates/displacements (read). Replace: decode instructions and check each site/width.
- **`x86/u32-instruction-width`** (`M9/WordWidth.cs:6`): skips arbitrary `REX.W` `0x8B`, ignores `0xF7` ModRM `/reg`, desyncs on `lea` displacements, clean inputs only (read). Replace: decode per function and pass dirty upper 32 bits.

### Retracted after confined `--plant` (4)
- `enums/many-names`: `Tried = 2000` crashed with `StackOverflowException` (5 s) → **sound**.
- `types/wrong-struct`: `Outward` leak failed with `T001` (4 s) → **sound**.
- `x86/stack-probes`: skipping page 2 crashed with access violation (4 s) → **sound**.
- `x86/foreign-in`: dropping `SaveControl` while keeping `LoadControl` crashed with access violation (4 s) → proof retracted; kept `weak` for untested non-default `MXCSR`/stack args.

## Missing compiler-area coverage

1. Total frame-size overflow (`R008`): HEAD `f5698697ef` failed `x86/last-word-over-the-edge` (`2048 × 1 MiB` → 8-byte frame); fixed by merged `63759ccc7b`.
2. Zero implementations of a declared interface: `Compose.cs:94-100` throws `InvalidOperationException` instead of `W012`.
3. 32-bit atomic `LOCK` prefixes (`xadd`, `cmpxchg`), 64-bit `exchange`, indexed atomic operands.
4. Compiler identity for `Puck.Pir`, `Puck.SpirV`, `Puck.Executables`, and `#US` string heaps.
5. Inliner `Always = 8`, `Whole = 2048`, `kept.Contains`, dead-arm removal, stack-buffered imports.
6. Interface `stack` cost ceilings, non-os `foreign win64`, `pure`-for-`node`, extra exported types.
7. Direct `Pir.Verifier` and `SpirV.Lower` refusals unshadowed by `Parser`/`Verifier`.
8. GPU `OpSMod`, `OpPhi`/`OpSelect` local-array pointer bypass, M9 1.2x bar enforcement.
9. Unwinding `>= 512 KiB` frames (`UWOP_ALLOC_LARGE` info=1), variadic SysV, `u8`/`u16`/`u32`/`bool` foreign return extension, Linux unwind checks.
