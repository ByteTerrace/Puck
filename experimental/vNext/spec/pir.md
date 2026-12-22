# PIR

[PIR](../bootstrap/Pir) is the structured SSA form shared by x86-64 and SPIR-V.
[Pir](../src/compiler/pir.puck) has its tables, and [Steps](../src/compiler/steps.puck) one row for each step: its word, how its operands stand in the text, and the types they have.
[PirText](../src/compiler/pir_text.puck) reads and writes the text by them, and [Verifier](../src/compiler/verifier.puck) checks a module.

## 1. Modules, functions, regions

A function body is a region with the function's parameters. Values are single-definition and visible in their region and nested regions. Only `if` and `loop` results escape.
Each region ends with one terminator: `return` (functions), `yield` (`if`), or `next` (loops).

## 2. Types

| Type | Meaning |
|---|---|
| `bool` | true or false |
| `i8 i16 i32 i64 i128 u8 u16 u32 u64 u128` | [two's-complement integers](arithmetic.md#3-integers) |
| `fixed64 fixed32 unit64` | [Q48.16, Q16.16, Q2.62](arithmetic.md#2-fixed-point) |
| `snorm16` | [normalized signed integer](arithmetic.md#conversions) |
| `float16 float32` | IEEE floats (§4). `float16` is unavailable in interpreter, x86-64 ABI (`PIR04`), and target 1 (`PIR11`). |
| `ptr` | CPU address (§4, [layout](layout.md#2-sizes-and-alignment)) |
| `Tx2 Tx3 Tx4` | 2-, 3-, or 4-lane vectors of non-`ptr` scalars |
| `u8x32`, `u16x16`, `u32x8`, `u64x4` | Compiler-internal 32-byte CPU vectors: `const`, `load`, `store`, `add.wrap`, `sub.wrap`, `add.sat`, `sub.sat`, `min`, `max`, `and`, `or`, `xor`, `lanes.eq`, `lanes.blend`, `lanes.sum`, `lanes.bits`, `lanes.least`. `u16x16`/`u32x8`/`u64x4` add `mul.wrap` and constant `shl.wrap`/`shr`; `u32x8`/`u64x4` omit `add.sat`/`sub.sat`. |

## 3. Instructions and the text form

Header order: `module name` (no braces), `push name size N { <off> <name>: <type> ... }`, module items (§3.2), then functions.
Function header: `fn @name(params) -> (results) effect [inbound <conv>] [of <shape> [by %n]] [stage [local(x, y, z)]] [push ...] [depth ...] [takes ...] { ... }`.
Name parameters; results are positional.

- `%own: ptr 777` gives known backing bytes; `%of: ptr 8 by %n` gives `8 × %n` bytes (`%n: u64 < 2^32`). `%q = offset %p + 0 holds 8 by %n` and `load ptr 777, %c + 8` propagate sizes. In `split` bodies, `load ptr 777 buffer 2, %c + 8` marks disjoint numbered buffers.
- Comments start with `#`; apostrophes distinguish generated names; dots separate module and member.
- Print one instruction per line, 2 spaces per region depth, blank line between top-level items, decimal integers, `(a, b)` vectors, and shortest exact-bit fixed/float literals.

| Text | Meaning |
|---|---|
| `%x = const T lit` | literal (per lane); `const ptr null` is the only address |
| `%x = add %a, %b` (`sub mul div rem min max and or xor shl shr`) | [arithmetic](arithmetic.md); scalars broadcast. Integer `add sub mul shl` and `unit64` `add sub` take `.wrap`; integer `add sub mul` take `.sat`. Unmarked requires proof (§3.3). |
| `%x = mul.wide %a, %b` / `clmul %a, %b` | exact `u64×u64→u128` / `i64×i64→i128`; carryless `u64×u64→u128` (§3.5) |
| `%x = crc32 %h, %a` | CRC-32C of `u32` state + 8 bytes `u64` (§3.5) |
| `%x = bits.deposit %a, %m` / `bits.extract %a, %m` | scatter/gather bits under mask (`u32` or `u64`, §3.5) |
| `%s, %o = add.carry %a, %b, %c` / `sub.borrow` | `u64` step with `bool` carry/borrow in and out (§3.5) |
| `%x = rotl %a, %n`, `rotr %a, %n` | scalar `u32`/`u64` rotate mod width (same type) |
| `%x = neg %a`, `abs`, `not` | negation, absolute value, bitwise/logical complement |
| `%x = sqrt %a` | nearest fixed-point root (prove ≥ 0, `PIR13`), `u128` nearest root capped at `i64.MAX`, or GPU `float32` sqrt |
| `%x = isqrt %a` | floor square root on scalar `u64` |
| `%x = direction %a` | [unit direction](arithmetic.md#vectors) of `unit64` vector |
| `%x = bswap %a`, `popcount`, `lzcnt`, `tzcnt` | byte swap (`u16`, `u32`, `u64`, CPU `u32x4` by lane); bit counts (`u32`, `u64`) |
| `%c = eq %a, %b` (`ne lt le gt ge`) | scalar comparison → `bool` (no `ptr`; target 1 forbids `bool` ordering, `PIR11`) |
| `%h = hash %a, … from %s` | [`hash`](arithmetic.md#3-integers) → `u64` (seed 0 if `from` omitted) |
| `%x = select %c, %a, %b` | `%a` if scalar `bool` `%c`, else `%b` |
| `%m = lanes.eq %a, %b` | CPU 32B: all-1s per equal lane, else 0 |
| `%x = lanes.blend %m, %a, %b` | CPU 32B: select byte of `%a` if top bit of `%m` byte is 1, else `%b` |
| `%x = lanes.sum %a` | CPU 32B: lane sums per 8-byte chunk → `u64x4` |
| `%x = lanes.bits %a` | CPU 32B: top bit of each byte → `u32` |
| `%x = lanes.least %a` | CPU 32B: least lane (`u8`, `u16`, `u32`, or `u64`) |
| `%c = disjoint %a, %n, %b, %m` | CPU: whether byte ranges `(%a, %n)` and `(%b, %m)` do not overlap (`u64` sizes) |
| `%x = clamp %v, %lo, %hi` | `min(max(v, lo), hi)` per lane |
| `%x = convert T, %a` | int widen, `fixed32 → fixed64`, `fixed64 ↔ unit64` (saturate), `snorm16 → fixed64`/`fixed32`, saturating int → fixed, numeric/`snorm16` → float |
| `%x = raw T, %a` | `fixed64`/`unit64` ↔ `i64` (clamping `MIN` on entry to `fixed64`), or `float32` bits → `u32` on CPU |
| `%x = round T, %a`, `floor T, %a` | [fixed → int `T`](arithmetic.md#conversions) |
| `%x = narrow T, %a`, `wrap T, %a` | `narrow` saturates `fixed64 → fixed32` or int narrowing/sign change; `wrap` truncates mod target width |
| `%x = shade op : T %a, …` | `gpu` `float32` ops: `sqrt sin cos atan2 pow exp fract smoothstep` (`GLSL.std.450`, radians); saturating `floor`/`nearest` → `i32`/`u32` (NaN → least) |
| `%v = vec TxN, %a, …` / `extract %v, k` / `insert %v, k, %x` | vector construct, read lane, replace lane |
| `%x = load T, %p + off` / `store %x, %p + off` / `%q = offset %p + off` | CPU memory at constant byte offset |
| `%x = push block.member : T` | read push-block member |
| `%x = computed T, %i` | read `T` starting at word `%i` (`u32`) of binding 1 |
| `%x = shown %i` | read word `%i` (`u32`) of [snapshot](frame.md#3-what-a-shader-reads) |
| `%r = call @f(%a) -> (T)` | call ([GPU restrictions](frame.md#2-the-gpu-subset)) |
| `%r = if %c -> (T) { … yield %a } else { … yield %b }` | branch; `else` optional only without results. Timing hints: `if guessed %c` (data-dependent), `if mostly %c` (rare `else`). |
| `%r = loop %i bound N carry(%s: T = %init) -> (T) { … next %s2 while %more }` | bounded loop (§3.1) |
| `discard` | fragment exit (alone before `yield` in resultless `if` without `else`, `PIR05`) |

### 3.1 Loops

Runs at least once with optional `u32` index from 0 and `carry` values; returns carries when `while` is false or after `N` iterations.
`bound N` allows `1..=2³² − 1`; `ends` allows `N = 2³²` with a promise that `while` exits by iteration `N` (checked by interpreter, `PIR07`).
`loop unbounded` requires `node` and costs `u64.MAX`.

### 3.2 CPU-only forms

Module items appear after push blocks and before functions in this order:

| Text | Meaning |
|---|---|
| `table @k u32 [1, 2]` | read-only scalar array in image const section |
| `cell @c` | stub-owned 64B zeroed writable cell per binding (`spec/abi.md` §7) |
| `extern @f puck "Module" "export" (u32) -> (u32) effect pure` | cross-module import via binding slot (`spec/image.md` §3) |
| `extern @f win64 "kernel32.dll" "ExitProcess" (u32) -> () effect node` | OS import (`version`, trailing `...`; executables only, `spec/image.md` §1) |
| `fn @f(…) -> (…) effect node inbound win64 { … }` | Puck fn entered via inbound thunk (`spec/abi.md` §2) |

| Text | Effects | Meaning |
|---|---|---|
| `%x = lookup u32, @k, %i` | non-`gpu` | element `%i` of `@k`, proved in bounds |
| `%q = index %p, %i, s` | memory | `%p + %i × s` mod `2^64` (`s ≥ 1`) |
| `%p = address @k` | `node`; table: memory | address of table, cell, or CPU fn (inbound thunk if `inbound`) |
| `%p = stack N[, %u]` | memory | `N` zeroed 16-aligned frame bytes (only first `%u` cleared if given) |
| `fault %p` | memory | terminates via `ud1` with zero-terminated location string |
| `%n = convert u64, %p` / `%p = convert ptr, %n` | memory / `node` | pointer ↔ integer (world code uses `u64` only for overlap tests, §3.9) |
| `%w = atomic.exchange`/`atomic.add`/`atomic.swap_if` | `node` | aligned `u32`/`u64` RMW (§3.4) |
| `%s = split @f, %c, %n, g` | `sim`, `present` | run `0..%n` across cores (§3.9) |
| `%r = callptr win64 [variadic] %f(%a) -> (u32)` | `node` | indirect call (`puck`, `c`, `sysv`, `win64`) |

### 3.3 Proved facts

`%d = prove %b, lo, hi[, nonzero]` gives alias `%d` inclusive per-lane bounds (and optional nonzero flag). Verifier checks type match and `lo ≤ hi` (`PIR04`), accepting only constants and `prove` results for preconditions (`PIR13`):

- Integer/fixed division and integer remainder need nonzero divisors; signed division also excludes `−1` or proves dividend `> MIN`. Shifts need `[0, w − 1]`; table lookups need `[0, count − 1]`.
- Unmarked integer `add`/`sub`/`mul`/`shl` assert exact fit (back end trusts, interpreter checks `FIX06`). Lowering may strip `.sat`/`.wrap` when proved in range. Fixed products also check pre-scale single-word fit including rounding bias. Prove ranges for `neg`, `abs`, `round`, `floor`, and `clamp` order.

### 3.4 Words that threads share

`atomic.exchange`, `atomic.add` (mod `2^w`), and `atomic.swap_if` require naturally aligned `u32`/`u64`, return the old value, and are sequentially consistent (`xchg`, `lock xadd`, `lock cmpxchg` on ISA 1).
In `node` code, aligned 1/2/4/8-byte plain `load`/`store` preserve x86-TSO ordering (loads never pass loads, stores never pass stores/loads; only loads may pass earlier stores to different addresses, never across atomics).
Exception: [`Packed.widen`](../src/compiler/packed.puck) coalesces four adjacent `u32`/`u64` loads/stores used solely as `u32x4`/`u64x4` lanes into one unordered vector access.

### 3.5 Integers of 128 bits, and longer ones

Values max at 128 bits; `u256`/`i256` lower to four `u64` words low-first ([WideIntegers](../bootstrap/Compiler/Lower/WideIntegers.cs)).
`mul.wide`, `clmul`, `crc32`, `bits.deposit`, `bits.extract`, `add.carry`, and `sub.borrow` work in every non-`gpu` effect.
On ISA 2, `bits.deposit`/`bits.extract` emit `pdep`/`pext`; on ISA 1 (Zen 2 microcode), [`Deposits.lower`](../src/compiler/deposits.puck) emits plain ops for constant masks or a branchless loop for dynamic masks.
On ISA 2, [`Packed.tabulate`](../src/compiler/packed.puck) emits internal `%x = bits.table T, t, %a, %b, %c` (`vpternlog`) over `u32x4`/`u64x4`/32B vectors (verified by `x86/tables`). Preserve carry `bool` across flag-clobbering ops.

### 3.6 Steps not every processor has

`node` only (`PIR08`), lanes lowest first (`bootstrap/Formats/Sha256Words.cs`):

| Text | Meaning |
|---|---|
| `%x = sha256.rnds2 %hgdc, %feba, %wk` | two rounds over `(h,g,d,c)`, `(f,e,b,a)`, and schedule+const in lanes 0..1 → new `(f,e,b,a)` |
| `%x = sha256.msg1 %a, %b` | add σ0 of next word (`%b[0]` after last) |
| `%x = sha256.msg2 %a, %b` | add σ1 of `%b[2]`, `%b[3]`, then first two results |
| `%x = cpuid %leaf, %subleaf` | `u32x4` `(eax, ebx, ecx, edx)` (interpreter: zeros) |
| `%x = xcr0` | `u64` `XGETBV(0)` (check `OSXSAVE` first; interpreter: `0`) |

Guard `sha256.*` with CPUID leaf 7, `ebx` bit 29.

### 3.7 What a call hands over

```
fn @each(%count: u32) -> () effect pure takes call @each'takes'do(u32) -> () { … call @each'takes'do(%i) … }

%sum2 = call @each(%n) with call @total'block1 carried(%sum) shared(%step) -> (u32)
```

`takes` declares open `call` or `type` (§3.8) params filled in order by `with`. Supplied functions take open params, `carried`, then `shared`, returning open results then updated `carried`.
After linking, [Versions](../bootstrap/Pir/Versions.cs) specializes each call site (leaving an empty export stub), so back ends see only plain calls (`PIR04`, `PIR09`).

### 3.8 Types left open

```
fn @swap(%of: ptr, %n: u64) -> () effect sim takes type @swap'of'T {
  %a = load open0, %of + 0
  %b = load open0, %of + 0 past 1 of open0
  …
}
call @swap(%v, %n) with type {u32, u8} carried() shared()
```

`open0`/`open1` values support `const` (zero), `load`, `store`, `select`, `hash`, all `Compare` ops (`eq ne lt le gt ge`), calls, results, and region carries (`PIR04`).
Shapes encode layout (`[S, n]`, `{S, S}`, `align n`); offsets use `past n of S`, `past part n of S`, and `index %p, %i, of S`.
Before [Versions](../bootstrap/Pir/Versions.cs), [Closed](../bootstrap/Pir/Closed.cs) specializes per shape (e.g. `@swap'u32.u8`).

### 3.9 Steps on several cores

`%s = split @f, %c, %n, g` runs `0..%n` across cores via `@f: (ptr, u32, u32, u32) -> (u32)` (`context, from, to, place 0..15`), returning earliest exit step (or `to`).
`g ≥ 1` is minimum grain. Returns earliest exit (or `%n`) after every started range ends; earliest fault ends execution ([ABI §8](abi.md#8-a-loop-on-several-cores)).
Created only by [Split](../bootstrap/Compiler/Lower/Split.cs) from [Apart](../bootstrap/Compiler/Lower/Apart.cs)-verified loops (runtime overlap check falls back to serial). Verified by `cores/ranges`.

### 3.10 Byte loops

[Abreast](../bootstrap/Compiler/Lower/Abreast.cs) vectorizes independent loops on either CPU target in 32-byte chunks: 32×`u8`, 16×`u16`, 8×`u32`, or 4×`u64`.
For searches, the first set bit in the exit mask selects the scalar resume index; an empty mask skips the chunk.

### 3.11 Functions that call themselves

`fn @f(…) -> (…) effect sim depth 200 counted calls 4097 { … }`:
- `depth N counted`: runtime-tracked max open depth `N` across counted cycle members.
- `depth N`: statically proved max open depth between counted calls.
- `calls M`: max total cycle calls per external entry (drives [longest time](budget.md#2-the-plans-budget-section)).

Every remaining cycle member must declare matching `depth` (`PIR09`); `gpu` forbids cycles (`PIR11`). Back end sizes stack from declared limits ([Linker](../bootstrap/Compiler/X64/Linker.cs)); interpreter enforces them.
[Lowering](../bootstrap/Compiler/Lower/Lowering.cs) splits counted functions into entry `@f` and worker `@f'recursive` taking remaining depth and call-counter address.

## 4. Effects and the verifier

Effects propagate transitively across imports and are stored in interfaces.

| Effect | Capabilities | Types | Memory |
|---|---|---|---|
| `pure` | computation | no floats | `lookup` only |
| `sim` | memory | no floats | `stack`, `lookup`, `load/store/offset/index` on locals/`ptr` params, table reads |
| `floats` | floats | all | `lookup` only |
| `present` | memory + floats | all | as `sim` |
| `node` | all CPU ops | all | all |
| `gpu` | float + GPU ops | `bool i32 u32 float32 float16 i64 u64 fixed64 unit64` + vectors, scalar `i128/u128` intermediates | push blocks, `shown`/`computed` in entries and inlined callees |

Externals require `node`. Verifier checks types, counts, terminators, cycle depths, forbids calls to entries/`inbound`, and duplicate push names ([refuse fixtures](../bootstrap/Pir/fixtures/refuse)). Functions/externals share one namespace; tables/cells/CPU functions share another.

## 5. GPU entries, bindings and push blocks

| Stage | Parameters | Results |
|---|---|---|
| `vertex` | `i32 @vertex_index`, `i32 @instance_index`, `T @location(n)` | one `float32x4 @position`, `T @location(n)` |
| `fragment` | `float32x4 @frag_coord`, `T @location(n)` | `T @location(n)`, optional `float32 @frag_depth` (authoring/Vulkan rule: `≤ @frag_coord.z`, not checked by [Verifier](../src/compiler/verifier.puck)) |
| `compute local(x, y, z)` | `u32x3 @global_id`, `@local_id`, `@group_id` | none, or `T @element(n)` (`1 ≤ n ≤ 65535 × 64`, `local(64, 1, 1)`, `@global_id`, push `work: u32`) |

Bindings and nonnegative locations are unique per direction (`PIR10`; inputs/outputs may reuse numbers). Workgroup sizes ≥ 1. Push blocks use [std430](layout.md#2-sizes-and-alignment) ([frame push block](frame.md#3-what-a-shader-reads)).

## 6. Lowering to SPIR-V

[Target 1](frame.md#2-the-gpu-subset) requires numeric 32-bit interfaces/push blocks; rejects `float16`, `bool` ordering (`PIR11`), and signed divisors crossing zero.

| PIR | SPIR-V |
|---|---|
| `if` | `OpSelectionMerge` + `OpBranchConditional` + `OpPhi` |
| `loop` | `OpLoopMerge` + `OpPhi` carries; continue tests `i + 1 < N && c` |
| `add sub mul div min max` / `rem` | `OpF*`/`OpI*`/`OpSDiv`/`OpUDiv`, `GLSL.std.450` `*Min`/`*Max`, `OpUMod` (`PIR11` if signed `rem` may be `< 0`) |
| `fixed64`/`unit64` product | `OpSMulExtended`, add `2^(s−1) − 1 + bit s` (s = 16 or 62), carry, shift, saturate (RNE) |
| `rotl`, `rotr`, `bswap` | masked shifts OR'd; bswap ORs rotl 8/24 |
| `popcount`, `lzcnt`, `tzcnt` | `OpBitCount`, `31 − FindUMsb`, `UMin(FindILsb, 32)` |
| `eq lt …` / `select` / `clamp` | `OpFOrd*`/`OpSLessThan`/`OpULessThan`; `OpSelect`; `max` then `min` (no `Clamp` poison) |
| `convert`, `vec`, `extract`, `insert`, `call` | `OpConvert*`, `OpComposite*`; calls always inlined |
| `wrap`, `narrow` (`i32`↔`u32`) | bitcast for `wrap`; clamp before bitcast for `narrow` |
| entry bindings / `push` | `OpEntryPoint` I/O; `PushConstant` `Block` `OpAccessChain` |
| `@element(n)` / `computed` | guard `global_id.x < n`, store/read `work + global_id.x × words(T)` in set 0 binding 1 `StorageBuffer` |
| `shown` | `NonWritable` `u32[]` `StorageBuffer` at set 0 binding 0 |

**Floating-point precision:** `+ - ×` and int→float use device rounding; `/` within 2.5 ulp for `|d| ∈ [2^-126, 2^126]`; `neg`/`abs`/`min`/`max`/compares exact; subnormals may flush; inf/NaN unspecified; no `NoContraction` (devices may fuse/reassociate).
