# PIR

[PIR](../bootstrap/Pir) is the structured SSA form shared by x86-64 and SPIR-V.

## 1. Modules, functions, regions

A function body is a region with the function’s parameters. Each value
has one definition per function and is visible in the rest of its region
and nested regions. Only `if` and `loop` results escape a region.
Each region ends in one terminator, `return` for functions, `yield` for
`if` arms and `next` for loops.

## 2. Types

| Type | Meaning |
|---|---|
| `bool` | true or false |
| `i8 i16 i32 i64 i128 u8 u16 u32 u64 u128` | two's-complement integers (`spec/arithmetic.md` §3) |
| `fixed64 fixed32 unit64` | Q48.16, Q16.16 and Q2.62 (`spec/arithmetic.md` §2) |
| `snorm16` | [normalized signed integer](arithmetic.md#conversions) |
| `float16 float32` | IEEE floats subject to §4. `float16` is unavailable in the interpreter, x86-64 ABI (`PIR04`) and target 1 (`PIR11`). |
| `ptr` | CPU address. Memory access follows §4 and [layout](layout.md#2-sizes-and-alignment). |
| `Tx2 Tx3 Tx4` | 2-, 3- or 4-lane vectors of scalars other than `ptr` |

## 3. Instructions and the text form

Begin with `module name` without braces, then push blocks, module items
(§3.2) and functions. In `push name size N { … }`, write each
member as a byte offset followed by `name: type`, without separators.

Write `fn @name`, parenthesized parameters, `->`, parenthesized results,
then `effect`, optional `stage` (including `local(x, y, z)` for compute)
and optional `push`. Name parameters. Results are positional.
Bindings follow types. Enclose the body in braces.

Write values as `%name`, functions as `@name` and comments from `#` to newline.
Apostrophes distinguish generated names. A dot separates a module and its member.

The parser accepts arbitrary whitespace. Print one instruction per line,
two spaces per region depth and a blank line between top-level items.
Print decimal integers, the shortest fixed and float literals that recover
the exact raw values or bits, and vectors as `(a, b)`.

| Text | Meaning |
|---|---|
| `%x = const T lit` | literal value (per lane); `const ptr null` is the only address |
| `%x = add %a, %b` (`sub mul div rem min max and or xor shl shr`) | [arithmetic](arithmetic.md) for fixed and integers, IEEE for floats. Scalars broadcast. Integer `add sub mul` and `unit64` `add sub` take `.wrap`. Only integers take `.sat`. |
| `%x = mul.wide %a, %b` / `clmul %a, %b` | exact `u64×u64→u128` or `i64×i64→i128`; carryless `u64×u64→u128` (§3.5) |
| `%x = crc32 %h, %a` | CRC-32C of a `u32` state and eight bytes more, a `u64` (§3.5) |
| `%s, %o = add.carry %a, %b, %c` / `sub.borrow` | `u64` word step with `bool` carry or borrow in and out (§3.5) |
| `%x = rotl %a, %n`, `rotr %a, %n` | scalar `u32` or `u64` rotated by count of the same type modulo width |
| `%x = neg %a`, `abs`, `not` | negation, absolute value, bitwise or logical complement |
| `%x = sqrt %a` | nearest fixed root (prove nonnegative lanes, `PIR13`), scalar `u128` → nearest integer root capped at `i64.MAX`, or `float32` root (`GLSL.std.450 Sqrt` on GPU) |
| `%x = isqrt %a` | floor square root on scalar `u64` |
| `%x = direction %a` | [unit direction](arithmetic.md#vectors) of a `unit64` vector. Metre vectors use the same raw lanes. |
| `%x = bswap %a`, `popcount`, `lzcnt`, `tzcnt` | byte swap (`u16`, `u32`, `u64`, and CPU `u32x4` by lane) and bit counts (`u32`, `u64`) (`spec/arithmetic.md` §3) |
| `%c = eq %a, %b` (`ne lt le gt ge`) | scalar comparison returning `bool` (excluding `ptr`; SPIR-V target 1 refuses ordering on `bool`, `PIR11`) |
| `%x = select %c, %a, %b` | `%a` if scalar `bool` `%c`, else `%b` |
| `%x = clamp %v, %lo, %hi` | `min(max(v, lo), hi)` per lane |
| `%x = convert T, %a` | integer widening, `fixed32 → fixed64`, `fixed64 ↔ unit64` (saturate on overflow), `snorm16 → fixed64`, saturating integer → fixed, numeric or `snorm16` → float, float → float |
| `%x = raw T, %a` | `fixed64` or `unit64` to `i64` or the reverse, clipping MIN only on entry to `fixed64`, by lane |
| `%x = round T, %a`, `floor T, %a` | fixed → integer `T` (`spec/arithmetic.md` §2) |
| `%x = narrow T, %a`, `wrap T, %a` | `narrow` saturates `fixed64` to `fixed32` or integers to smaller or differently signed types. `wrap` reduces an integer modulo the target width. |
| `%x = shade op : T %a, …` | in `gpu` functions, of `float32` and its vectors: `sqrt sin cos atan2 pow exp fract smoothstep` by `GLSL.std.450`, in radians; `floor` and `nearest` to `i32` or `u32`, held to the last that fits, NaN to the least |
| `%v = vec TxN, %a, …` | vector from scalar lanes |
| `%x = extract %v, k` / `%w = insert %v, k, %x` | read or replace lane `k` |
| `%x = load T, %p + off` / `store %x, %p + off` / `%q = offset %p + off` | CPU memory at constant byte offset |
| `%x = push block.member : T` | load member of the entry's push block |
| `%x = shown %i` | the `%i`-th `u32` of what the frame shows (`spec/frame.md` §3), in a stage entry |
| `%r = call @f(%a) -> (T)` | function call (always inlined on GPU, `spec/frame.md` §2) |
| `%r = if %c -> (T) { … yield %a } else { … yield %b }` | The chosen arm yields the results. Only a resultless `if` can omit `else`. `if guessed %c` says that the data may choose either arm, and `if mostly %c` that the first nearly always runs; both count only for the [time](budget.md#2-the-plans-budget-section). |
| `%r = loop %i bound N carry(%s: T = %init) -> (T) { … next %s2 while %more }` | bounded loop (§3.1) |
| `discard` | ends a fragment without a colour: alone before the `yield` of an `if` in a fragment entry that has no results and no `else` (`PIR05`) |

### 3.1 Loops

Run a bounded loop at least once. Pass the optional `u32` index from zero
and the values initialized by `carry`. Each `next` supplies new carries.
Return those values when its optional `while` is false or after N iterations.

`bound N` requires 1 ≤ N ≤ 2³² − 1. Adding `ends` allows N = 2³² and
promises a `while` condition false by iteration N. The verifier requires
the condition and the interpreter checks the promise (`PIR07`).
Keep N for cost even if the back end omits the test.

`loop unbounded` stops solely on its `while` condition, requires `node`
and costs `u64.MAX`.

### 3.2 CPU-only forms

Module items appear after push blocks and before functions in this order:

| Text | Meaning |
|---|---|
| `table @k u32 [1, 2]` | read-only scalar array in the image's const section |
| `cell @c` | stub-owned 64-byte zeroed writable cell, one per mapped binding (`spec/abi.md` §7) |
| `extern @f puck "Module" "export" (u32) -> (u32) effect pure` | cross-module import called via a binding slot (`spec/image.md` §3) |
| `extern @f win64 "kernel32.dll" "ExitProcess" (u32) -> () effect node` | OS library import (optional `version "GLIBC_2.34"` and trailing `...`); executables only (`spec/image.md` §1) |
| `fn @f(…) -> (…) effect node inbound win64 { … }` | Puck function entered from foreign code via a generated inbound thunk (`spec/abi.md` §2) |

| Text | Effects | Meaning |
|---|---|---|
| `%x = lookup u32, @k, %i` | all except `gpu` | element `%i` of `@k`, index proved in range |
| `%q = index %p, %i, s` | memory effects | `%p + %i × s` modulo 2^64 (`s ≥ 1`) |
| `%p = address @k` | `node`; a table's, memory effects | address of a table, cell or CPU function (inbound thunk when `inbound`) |
| `%p = stack N` | memory effects | `N` zeroed bytes in the frame, 16-aligned, cleared on each execution |
| `fault %p` | memory effects | ends the program. `%p` is a text ended by a zero that says where; on x86-64 it is what the operand of a `ud1` addresses |
| `%n = convert u64, %p` / `%p = convert ptr, %n` | `node` | pointer-to-`u64` bit identity and back |
| `%w = atomic.exchange u64, %p + off, %x`, `atomic.add`, `atomic.swap_if u64, %p + off, %e, %x` | `node` | atomic read-modify-write (§3.4) |
| `%r = callptr win64 [variadic] %f(%a) -> (u32)` | `node` | indirect call by convention (`puck`, `c`, `sysv`, `win64`) |

### 3.3 Proved facts

The back end trusts the compiler’s proofs. `%d = prove %b, lo, hi[, nonzero]`
aliases `%b` with inclusive per-lane bounds and optional nonzero fact
scoped to `%d`. Write fixed bounds as fixed literals and compare raw units.

The parser checks that bounds fit. The verifier checks matching integer
or fixed types and `lo ≤ hi` (`PIR04`). The interpreter checks the fact
at execution. For these preconditions the verifier uses only constants
and `prove` results (`PIR13`).

- Integer division and remainder and fixed division need a nonzero divisor. For signed integers the divisor's range
  must exclude −1 or the dividend's lower bound must exceed `MIN`.
- A shift count must lie in `[0, w − 1]` and a table index in `[0, count − 1]`.

The compiler can emit plain `add`, `sub` and `mul` even for `.sat` and `.wrap` when it proves the result fits.
For fixed arithmetic, operand ranges may rule out saturation of the sum, difference or rounded product.
A product computed in one word must also fit before scaling, including its rounding bias.
The compiler also proves the range of `neg`, `abs`, `round` and `floor` and the order of integer and fixed clamp bounds.

### 3.4 Words that threads share

`atomic.exchange` writes `%x`, `atomic.add` adds it modulo 2^w and `atomic.swap_if` writes it only if the old word
equals `%e`. All three return the old word, require a naturally aligned `u32` or `u64` and are sequentially
consistent (`xchg`, `lock xadd`, `lock cmpxchg` on ISA 1).

In `node` code, plain `load` and `store` of 1, 2, 4 or 8 bytes at natural alignment are atomic and preserve x86-TSO
ordering: loads are not reordered with loads, stores with stores, or stores before earlier loads, so aligned plain
stores release and aligned plain loads acquire. Only a load may pass an earlier store to a different address,
never across an atomic. The compiler keeps source order and may drop unused loads. One thread runs a world's tick.

### 3.5 Integers of 128 bits, and longer ones

`mul.wide`, `clmul`, `crc32`, `add.carry` and `sub.borrow` are allowed in every effect except `gpu`. See
[integer results](arithmetic.md#3-integers). Preserve the carry as a
`bool` across operations that overwrite flags.

### 3.6 Steps not every processor has

`node` code only (`PIR08`), lanes written lowest first:

| Text | Meaning |
|---|---|
| `%x = sha256.rnds2 %hgdc, %feba, %wk` | Two rounds take `(h,g,d,c)`, `(f,e,b,a)` and schedule plus constant in lanes 0 and 1. Return the new `(f,e,b,a)`. The old tuple becomes `(h,g,d,c)`. |
| `%x = sha256.msg1 %a, %b` | Add σ0 of the following word to each word of `%a`, using `%b[0]` after the last. |
| `%x = sha256.msg2 %a, %b` | Add σ1 of `%b[2]`, `%b[3]`, then the first two results in turn to the four words of `%a`. |
| `%x = cpuid %leaf, %subleaf` | `u32x4` `(eax, ebx, ecx, edx)`; the interpreter returns `(0, 0, 0, 0)` |
| `%x = xcr0` | `u64` from `XGETBV(0)` (caller checks `OSXSAVE` first); the interpreter returns `0` |

Callers guard `sha256.*` with CPUID leaf 7, `ebx` bit 29. All operands and results are `u32x4` (`bootstrap/Formats/Sha256Words.cs`).

## 4. Effects and the verifier

A caller's effect must include each callee's effect, including through
imports. The front end infers effects and records exports' effects in the interface.

| Effect | Holds | Types | Memory |
|---|---|---|---|
| `pure` | nothing | no floats | none but `lookup` |
| `sim` | memory | no floats | `stack`, `lookup`, `load store offset index` on local buffers and `ptr` parameters, reads from tables |
| `floats` | floats | all | none but `lookup` |
| `present` | memory and floats | all | as `sim` |
| `node` | all that a CPU does | all | all |
| `gpu` | floats, and what only a GPU does | `bool i32 u32 float32 float16` and their vectors | none; push blocks and what the frame shows in stage entries |

Foreign externals require `node`. All code reachable from `gpu` must satisfy the GPU restrictions after inlining.

Check operand and result types and counts, including terminators.
Forbid recursion and calls to entries or inbound functions.
Keep push names unique. Functions and externals share one namespace.
Tables, cells and CPU functions share another. See [negative fixtures](../bootstrap/Pir/fixtures/refuse).

## 5. GPU entries, bindings and push blocks

| Stage | Parameters | Results |
|---|---|---|
| `vertex` | `i32 @vertex_index`, `i32 @instance_index`, `T @location(n)` | one `float32x4 @position`, `T @location(n)` |
| `fragment` | `float32x4 @frag_coord`, `T @location(n)` | `T @location(n)`, at most one `float32 @frag_depth`, which must be at most `@frag_coord`'s z |
| `compute local(x, y, z)` | `u32x3 @global_id`, `@local_id`, `@group_id` | none |

Every parameter and result has a binding. Builtins and nonnegative location numbers are unique per direction (`PIR10`).
Inputs and outputs may reuse a location. Compute workgroup dimensions must each be at least one.
Push blocks follow the `gpu` (std430) rule (`spec/layout.md` §2). What `puckc` makes has the one of `spec/frame.md` §3.

## 6. Lowering to SPIR-V

Target 1 lowers [the GPU subset](frame.md#2-the-gpu-subset) to SPIR-V 1.6.
Use numeric types across entry interfaces and in push blocks. Reject
`float16`, saturating integer arithmetic and `bool` ordering (`PIR11`).
Keep a signed divisor on one side of zero.

| PIR | SPIR-V |
|---|---|
| `if` | `OpSelectionMerge` and `OpBranchConditional` select an arm. `OpPhi` joins results at the merge. |
| `loop` | The header carries index and values through `OpPhi` with `OpLoopMerge`. Continue tests `i + 1 < N && c` before returning to the header. |
| `add sub mul div min max` / `rem` | `OpFAdd`/`OpIAdd`, `OpFDiv`/`OpSDiv`/`OpUDiv`, `GLSL.std.450` `*Min`/`*Max`; `OpUMod` (`PIR11` on a `rem` that may lie below zero) |
| `rotl`, `rotr`, `bswap` | Mask counts by 31 and OR two shifts. For byte swap, mask and combine left rotations by 8 and 24. |
| `popcount`, `lzcnt`, `tzcnt` | Use `OpBitCount`, `31 − FindUMsb`, `UMin(FindILsb, 32)` respectively. Both finds return −1 for zero. |
| `eq lt …` / `select` / `clamp` | `OpFOrd*`, `OpSLessThan`, `OpULessThan`, …; `OpSelect`; `GLSL.std.450` max then min (avoiding `Clamp` poison when `lo > hi`) |
| `convert`, `vec`, `extract`, `insert` / `call` | `OpConvert*`, `OpComposite*`; calls inlined (`OpFunctionCall` never emitted) |
| `wrap`, `narrow` between `i32` and `u32` | Bitcast for `wrap`. Before bitcasting for `narrow`, clamp signed inputs below zero or unsigned inputs above `i32.MAX`. |
| entry bindings / `push block.member` | `Input`/`Output` variables on `OpEntryPoint`; `OpAccessChain` into `Block`-decorated `PushConstant` |
| `shown` | `OpAccessChain` into a `NonWritable` runtime array of `u32` in a `StorageBuffer` at set 0, binding 0 |

**Floats.** GPU `float32` follows Vulkan's SPIR-V precision rules: `+ - ×` and integer-to-float conversions are correctly
rounded (device rounding mode), `/` is within 2.5 ulp for divisor magnitudes in `[2^-126, 2^126]`, `neg`/`abs`/`min`/`max` and
comparisons are exact, subnormals may flush to zero, infinities and NaNs are unspecified, and target 1 omits
`NoContraction` and float controls, allowing devices to fuse or reassociate expressions. Law `gpu/values` adds
`NoContraction` to test rounding one operation at a time.
