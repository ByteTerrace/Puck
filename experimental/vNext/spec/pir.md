# PIR

PIR is the compiler's structured-SSA intermediate form, shared by the x86-64 and SPIR-V back ends. **The C# records and
text form in `bootstrap/Pir` are the definition** (`Model.cs`, `Text.cs`, `Parser.cs`, `Verifier.cs`); this file states
their semantics. Regions have explicit merges so the same control flow maps to SPIR-V structured control flow.

## 1. Modules, functions, regions

- A **module** holds a name, push blocks (§5), tables, cells, externals (§3.2) and functions.
- A **function** has a name, typed parameters, result types, an **effect** (§4) and, for a GPU stage entry, a stage,
  parameter and result bindings, an optional push block and (for compute) a workgroup size. Its body is a region whose
  parameters are the function's.
- A **region** is a parameterized block of instructions ending in one terminator (`return` for a function, `yield` for
  an `if` arm, `next` for a `loop` body).
- **Values** are SSA: each is defined once per function and is visible in the rest of its region and nested regions.
  Values leave a nested region only as `if` or `loop` results.

## 2. Types

| Type | Meaning |
|---|---|
| `bool` | true or false |
| `i8 i16 i32 i64 i128 u8 u16 u32 u64 u128` | two's-complement integers (`spec/arithmetic.md` §3) |
| `fixed64 fixed32 unit64` | Q48.16, Q16.16 and Q2.62 (`spec/arithmetic.md` §2) |
| `snorm16` | stick axis, Vulkan SNORM (`spec/arithmetic.md` §2) |
| `float16 float32` | IEEE floats are forbidden in `sim` and any `pure` function it reaches (`PIR08`). PIR accepts `float16`, but the interpreter lacks it, the x86-64 ABI rejects it (`PIR04`) and target 1 refuses it (`PIR11`). |
| `ptr` | CPU address. Only `sim`, `present` and `node` may access memory through it. State never stores addresses. |
| `Tx2 Tx3 Tx4` | 2-, 3- or 4-lane vectors of a scalar type other than `ptr` |

Memory layout follows `spec/layout.md` for `load` and `store`.

## 3. Instructions and the text form

A module begins with `module name` (no braces), then push blocks, module items (§3.2) and functions. Push members write
byte offset before `name: type` without separators. Functions always write parenthesized parameter and result lists,
then `effect`, optional `stage` (`compute` followed by `local(x, y, z)`), and optional `push`. Parameters have names, results are positional and bindings follow types.

```text
module paint

push draw size 16 {
  0 color: float32x4
}

fn @tick(%self: ptr, %env: ptr) -> () effect sim {
  return
}

fn @paint() -> (float32x4 @location(0)) effect gpu stage fragment push draw {
  %rgba = push draw.color : float32x4
  return %rgba
}
```

One instruction per line; values are `%name`, functions `@name`, comments `#` to end of line. The printer indents two
spaces per region depth with one blank line between top-level items; the parser accepts arbitrary whitespace. Integer
literals are decimal; fixed and float literals print as the shortest text that round-trips to the exact raw
value or bits; vectors write `(a, b)`.

| Text | Record | Meaning |
|---|---|---|
| `%x = const T lit` | `Const` | literal value (per lane); `const ptr null` is the only address |
| `%x = add %a, %b` (`sub mul div rem min max and or xor shl shr`) | `Binary` | `spec/arithmetic.md` for fixed and integers, IEEE for floats; scalar operand broadcasts to vector; integer `add sub mul` take `.wrap` or `.sat`, plain meaning proved in range. `unit64` takes `.wrap` on `add sub`, and `mul` with `fixed64` gives `fixed64` |
| `%x = mul.wide %a, %b` / `clmul %a, %b` | `MultiplyWide` | exact `u64×u64→u128` or `i64×i64→i128`; carryless `u64×u64→u128` (§3.5) |
| `%x = crc32 %h, %a` | `Checksum` | CRC-32C of a `u32` state and eight bytes more, a `u64` (§3.5) |
| `%s, %o = add.carry %a, %b, %c` / `sub.borrow` | `Carry` | `u64` word step with `bool` carry or borrow in and out (§3.5) |
| `%x = rotl %a, %n`, `rotr %a, %n` | `Binary` | scalar `u32` or `u64` rotated by count of the same type modulo width |
| `%x = neg %a`, `abs`, `not` | `Unary` | negation, absolute value, bitwise or logical complement |
| `%x = sqrt %a` | `Unary` | nearest fixed square root with every lane proved nonnegative (`PIR13`), or `float32` square root (GLSL.std.450 Sqrt on the GPU) |
| `%x = isqrt %a` | `Unary` | floor square root on scalar `u64` |
| `%x = bswap %a`, `popcount`, `lzcnt`, `tzcnt` | `Unary` | byte swap (`u16`, `u32`, `u64`, and CPU `u32x4` by lane) and bit counts (`u32`, `u64`) (`spec/arithmetic.md` §3) |
| `%c = eq %a, %b` (`ne lt le gt ge`) | `Compare` | scalar comparison returning `bool` (excluding `ptr`; SPIR-V target 1 refuses ordering on `bool`, `PIR11`) |
| `%x = select %c, %a, %b` | `Select` | `%a` if scalar `bool` `%c`, else `%b` |
| `%x = clamp %v, %lo, %hi` | `Clamp` | `min(max(v, lo), hi)` per lane |
| `%x = convert T, %a` | `Conversion` | integer widening, `fixed32 → fixed64`, `fixed64 ↔ unit64` (saturate on overflow), `snorm16 → fixed64`, saturating integer → fixed, numeric or `snorm16` → float, float → float |
| `%x = raw T, %a` | `Conversion` | `fixed64` or `unit64` to `i64` or the reverse, clipping MIN only on entry to `fixed64`, by lane |
| `%x = round T, %a`, `floor T, %a` | `Conversion` | fixed → integer `T` (`spec/arithmetic.md` §2) |
| `%x = narrow T, %a`, `wrap T, %a` | `Conversion` | `narrow` saturates `fixed64` to `fixed32` or integers to smaller or differently signed types. `wrap` reduces an integer modulo the target width. |
| `%x = shade op : T %a, …` | `Shade` | in `gpu` functions, of `float32` and its vectors: `sqrt sin cos atan2 pow exp fract smoothstep` by `GLSL.std.450`, in radians; `floor` and `nearest` to `i32` or `u32`, held to the last that fits, NaN to the least |
| `%v = vec TxN, %a, …` | `Construct` | vector from scalar lanes |
| `%x = extract %v, k` / `%w = insert %v, k, %x` | `Extract` / `Insert` | read or replace lane `k` |
| `%x = load T, %p + off` / `store %x, %p + off` / `%q = offset %p + off` | `Load` / `Store` / `Offset` | CPU memory at constant byte offset |
| `%x = push block.member : T` | `PushLoad` | load member of the entry's push block |
| `%x = shown %i` | `ShownLoad` | the `%i`-th `u32` of what the frame shows (`spec/frame.md` §3), in a stage entry |
| `%r = call @f(%a) -> (T)` | `Call` | function call (always inlined on GPU, `spec/frame.md` §2) |
| `%r = if %c -> (T) { … yield %a } else { … yield %b }` | `If` | The chosen arm yields the results. Only a resultless `if` can omit `else`. |
| `%r = loop %i bound N carry(%s: T = %init) -> (T) { … next %s2 while %more }` | `Loop` | bounded loop (§3.1) |
| `discard` | `Discard` | ends a fragment without a colour: alone before the `yield` of an `if` in a fragment entry that has no results and no `else` (`PIR05`) |
| `yield`, `next`, `return` | terminators | end a region |

### 3.1 Loops

A loop body runs **at least once and at most `bound` times** (`1 ≤ bound ≤ 2^32 − 1`, or `2^32` with `ends`, `PIR07`). Parameters are the
optional `u32` iteration index from 0 and the carried values starting at `carry`. `next %v…` supplies the next carries;
`next %v… while %c` continues only while `%c` holds. The loop exits when `while` is false or after `bound` iterations,
returning that final `next`'s values.

An optional `ends` after `bound N` asserts that `next` has a `while` and that its condition is false by the
Nth turn. The verifier requires the condition and the interpreter refuses a true result on turn N (`PIR07`).
The back end may then omit the bound test. The bound still determines cost.

`loop unbounded` has an `ends`' condition and nothing else that stops it. It is `node` code, and its cost is `u64.MAX`.

### 3.2 CPU-only forms

Module items appear after push blocks and before functions in this order:

| Text | Record | Meaning |
|---|---|---|
| `table @k u32 [1, 2]` | `Table` | read-only scalar array in the image's const section |
| `cell @c` | `Module.Cells` | stub-owned 64-byte zeroed writable cell, one per mapped binding (`spec/abi.md` §7) |
| `extern @f puck "Module" "export" (u32) -> (u32) effect pure` | `External` | cross-module import called via a binding slot (`spec/image.md` §3) |
| `extern @f win64 "kernel32.dll" "ExitProcess" (u32) -> () effect node` | `External` | OS library import (optional `version "GLIBC_2.34"` and trailing `...`); executables only (`spec/image.md` §1) |
| `fn @f(…) -> (…) effect node inbound win64 { … }` | `Function.Inbound` | Puck function entered from foreign code via a generated inbound thunk (`spec/abi.md` §2) |

| Text | Record | Effects | Meaning |
|---|---|---|---|
| `%x = lookup u32, @k, %i` | `Lookup` | all except `gpu` | element `%i` of `@k`, index proved in range |
| `%q = index %p, %i, s` | `Indexed` | memory effects | `%p + %i × s` modulo 2^64 (`s ≥ 1`) |
| `%p = address @k` | `AddressOf` | `node`; a table's, memory effects | address of a table, cell or CPU function (inbound thunk when `inbound`) |
| `%p = stack N` | `Stack` | memory effects | `N` zeroed bytes in the frame, 16-aligned, cleared on each execution |
| `fault %p` | `Fault` | memory effects | ends the program. `%p` is a text ended by a zero that says where; on x86-64 it is what the operand of a `ud1` addresses |
| `%n = convert u64, %p` / `%p = convert ptr, %n` | `Conversion` | `node` | pointer-to-`u64` bit identity and back |
| `%w = atomic.exchange u64, %p + off, %x`, `atomic.add`, `atomic.swap_if u64, %p + off, %e, %x` | `Atomic` | `node` | atomic read-modify-write (§3.4) |
| `%r = callptr win64 [variadic] %f(%a) -> (u32)` | `CallPointer` | `node` | indirect call by convention (`puck`, `c`, `sysv`, `win64`) |

### 3.3 Proved facts

The compiler proves each precondition and the back end trusts that proof. PIR checks that required facts are
present and correctly typed. The parser checks that bounds fit their type. On directly constructed records the
verifier checks only matching integer or fixed types and `lo ≤ hi` (`PIR04`).

| Text | Record | Meaning |
|---|---|---|
| `%d = prove %b, lo, hi[, nonzero]` | `Prove` | `%d` aliases `%b` and lies in `[lo, hi]` (per lane, raw values for fixed types), non-zero when marked |

A fixed bound is written as a fixed literal and compared in raw units. The fact holds only where `%d` is visible,
so a proof inside a guard cannot escape its arm. The interpreter checks it on execution (`PIR13`). The verifier
uses only constants and `prove` results to check these conditions (`PIR13`).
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
Open: preserve this ordering on ISA 2.

### 3.5 Integers of 128 bits, and longer ones

`mul.wide`, `clmul`, `crc32`, `add.carry` and `sub.borrow` are allowed in every effect except `gpu`. ISA 1 holds `i128` and
`u128` in two registers, low word first: `mul.wide` lowers to `mulx`/`imul`, `clmul` to `pclmulqdq`, `crc32` to SSE4.2's, `+`/`-` and
chains of `add.carry`/`sub.borrow` thread carry flags through `add`/`adc` and `sub`/`sbb` across flag-preserving moves,
loads, stores, `lea` and `mulx`, and 128-bit division calls an in-image helper over hardware 128-by-64 division.
When an intervening operation changes the flags, preserve the carry as an ordinary `bool`.

### 3.6 Steps not every processor has

`node` code only (`PIR08`), lanes written lowest first:

| Text | Record | Meaning |
|---|---|---|
| `%x = sha256.rnds2 %hgdc, %feba, %wk` | `Sha256Step` | Two rounds take `(h,g,d,c)`, `(f,e,b,a)` and schedule plus constant in lanes 0 and 1. Return the new `(f,e,b,a)`. The old tuple becomes `(h,g,d,c)`. |
| `%x = sha256.msg1 %a, %b` | `Sha256Step` | Add σ0 of the following word to each word of `%a`, using `%b[0]` after the last. |
| `%x = sha256.msg2 %a, %b` | `Sha256Step` | Add σ1 of `%b[2]`, `%b[3]`, then the first two results in turn to the four words of `%a`. |
| `%x = cpuid %leaf, %subleaf` | `CpuId` | `u32x4` `(eax, ebx, ecx, edx)`; the interpreter returns `(0, 0, 0, 0)` |
| `%x = xcr0` | `Xcr0` | `u64` from `XGETBV(0)` (caller checks `OSXSAVE` first); the interpreter returns `0` |

Callers guard `sha256.*` with CPUID leaf 7, `ebx` bit 29. All operands and results are `u32x4` (`bootstrap/Formats/Sha256Words.cs`).

## 4. Effects and the verifier

A function's effect is the set of what it and what it calls do, inferred by the front end, and **a function may call one whose effect its own
holds**. An export's effect is in its module's interface, so what stands behind an import is held to the same rule.

| Effect | Holds | Types | Memory |
|---|---|---|---|
| `pure` | nothing | no floats | none but `lookup` |
| `sim` | memory | no floats | `stack`, `lookup`, `load store offset index` on local buffers and `ptr` parameters, reads from tables |
| `floats` | floats | all | none but `lookup` |
| `present` | memory and floats | all | as `sim` |
| `node` | all that a CPU does | all | all |
| `gpu` | floats, and what only a GPU does | `bool i32 u32 float32 float16` and their vectors | none; push blocks and what the frame shows in stage entries |

A foreign external's effect is `node`. A `gpu` function's calls are inlined, so it calls nothing outside its module, and what it
reaches keeps to its row at every depth.

`Verifier.Verify` checks, and refuses with:

| Code | Check |
|---|---|
| `PIR01` | the parser reports invalid text with line and column |
| `PIR02` | each value is defined once in its function |
| `PIR03` | each use is dominated by an earlier definition in its region or an enclosing region |
| `PIR04` | operand, result and use types match each instruction and definition |
| `PIR05` | each region ends with one terminator of the right kind and no trailing instructions |
| `PIR06` | `yield`, `next`, `return` and calls supply the expected value count and types |
| `PIR07` | every loop carries a static bound as §3.1 says, or is `unbounded` in `node` code, and honors `ends` when present |
| `PIR08` | the function's effect allows every type and instruction |
| `PIR09` | calls target defined non-entry, non-inbound functions whose effect the caller's holds, without recursion |
| `PIR10` | stage entries have effect `gpu`, valid §5 bindings, and std430 push-block offsets and size |
| `PIR11` | GPU functions and all they reach stay within the GPU subset (no signed `rem`) |
| `PIR12` | push names are unique, functions and externals share one namespace, and tables, cells and CPU functions share another |
| `PIR13` | every fixed radicand, divisor, shift count and table index is constant or proved in range (§3.3) |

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

Target 1 lowers the GPU subset directly to SPIR-V 1.6 (`spec/frame.md` §2), supporting `bool`, `i32`, `u32`, `float32` and
their vectors (numeric types only across entry interfaces and push blocks). Target 1 refuses `float16`, saturating integer
arithmetic and `bool` ordering (`PIR11`). What was proved of a divisor or a shift count it says in
the code, by a `max`, a `min` or a mask, for the rules of a finished module see no proofs (`frame.md` §2). A signed divisor lies on one side of zero.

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

## 7. Fixtures

`bootstrap/Pir/fixtures/` holds `shape.pir` (the slice's `@tick`, `@draw_vertex`, `@draw_fragment`), `node.pir` (§3.2),
`control.pir`, `stripes.pir` and `refuse/*.pir` (`PIR01`–`PIR13`).
In `shape.pir` the stick at `TickEnv.read[0]` supplies `dir`. For each lane compute
`vel' = vel × 0.9 + dir × 0.004 − clamp(vel, −2^-16, 2^-16)`, then `pos' = clamp(pos + vel', −1, 1)`.
