# PIR

PIR is the compiler's structured-SSA intermediate form, shared by the x86-64 and SPIR-V back ends. **The C# records and
text form in `bootstrap/Pir` are the definition** (`Model.cs`, `Text.cs`, `Parser.cs`, `Verifier.cs`); this file states
their semantics.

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
| `fixed fixed32` | Q48.16 and Q16.16 (`spec/arithmetic.md` §2) |
| `snorm16` | stick axis, Vulkan SNORM (`spec/arithmetic.md` §2) |
| `f16 f32` | IEEE floats: forbidden in `sim` and in `pure` functions `sim` reaches (`PIR08`); GPU precision is §6's. `f16` is parsed and verified in PIR, while the interpreter, x86-64 (`PIR04`) and SPIR-V target 1 (`PIR11`) refuse it today (Open: `f16` lowering) |
| `ptr` | CPU address: `sim`, `present` and `node` only, never stored in state |
| `vec2<T> vec3<T> vec4<T>` | 2-, 3- or 4-lane vectors of a scalar type |

Memory layout follows `spec/layout.md` for `load` and `store`.

## 3. Instructions and the text form

A module begins with `module name` (no braces), then push blocks, module items (§3.2) and functions. Push members write
byte offset before `name: type` without separators. Functions always write parenthesized parameter and result lists,
then `effect`, optional `stage` (`compute` followed by `local(x, y, z)`), and optional `push`.

```text
module paint

push draw size 16 {
  0 color: vec4<f32>
}

fn @tick(%self: ptr, %env: ptr) -> () effect sim {
  return
}

fn @paint() -> (vec4<f32> @location(0)) effect gpu stage fragment push draw {
  %rgba = push draw.color : vec4<f32>
  return %rgba
}
```

One instruction per line; values are `%name`, functions `@name`, comments `#` to end of line. The printer indents two
spaces per region depth with one blank line between top-level items; the parser accepts arbitrary whitespace. Integer
literals are decimal; `fixed`, `fixed32` and float literals print as the shortest text that round-trips to the exact raw
value or bits; vectors write `(a, b)`.

| Text | Record | Meaning |
|---|---|---|
| `%x = const T lit` | `Const` | literal value (per lane) |
| `%x = add %a, %b` (`sub mul div rem min max and or xor shl shr`) | `Binary` | `spec/arithmetic.md` for fixed and integers, IEEE for floats; scalar operand broadcasts to vector; integer `add sub mul` take `.wrap` or `.sat`, plain meaning proved in range |
| `%x = mul.wide %a, %b` / `clmul %a, %b` | `MultiplyWide` | exact `u64×u64→u128` or `i64×i64→i128`; carryless `u64×u64→u128` (§3.5) |
| `%s, %o = add.carry %a, %b, %c` / `sub.borrow` | `Carry` | `u64` word step with `bool` carry or borrow in and out (§3.5) |
| `%x = rotl %a, %n`, `rotr %a, %n` | `Binary` | scalar `u32` or `u64` rotated by count of the same type modulo width |
| `%x = neg %a`, `abs`, `not` | `Unary` | negation, absolute value, bitwise or logical complement |
| `%x = bswap %a`, `popcount`, `lzcnt`, `tzcnt` | `Unary` | byte swap (`u16`, `u32`, `u64`, and CPU `vec4<u32>` by lane) and bit counts (`u32`, `u64`) (`spec/arithmetic.md` §3) |
| `%c = eq %a, %b` (`ne lt le gt ge`) | `Compare` | scalar comparison returning `bool` (excluding `ptr`; SPIR-V target 1 refuses ordering on `bool`, `PIR11`) |
| `%x = select %c, %a, %b` | `Select` | `%a` if scalar `bool` `%c`, else `%b` |
| `%x = clamp %v, %lo, %hi` | `Clamp` | `min(max(v, lo), hi)` per lane |
| `%x = convert T, %a` | `Conversion` | integer widening, `fixed32 → fixed`, `snorm16 → fixed`, saturating integer → fixed, numeric or `snorm16` → float, float → float |
| `%x = round T, %a`, `floor T, %a` | `Conversion` | fixed → integer `T` (`spec/arithmetic.md` §2) |
| `%x = narrow T, %a`, `wrap T, %a` | `Conversion` | saturating (`fixed → fixed32` or integer) or low-bits integer narrowing |
| `%v = vec vecN<T>, %a, …` | `Construct` | vector from scalar lanes |
| `%x = extract %v, k` / `%w = insert %v, k, %x` | `Extract` / `Insert` | read or replace lane `k` |
| `%x = load T, %p + off` / `store %x, %p + off` / `%q = offset %p + off` | `Load` / `Store` / `Offset` | CPU memory at constant byte offset |
| `%x = push block.member : T` | `PushLoad` | load member of the entry's push block |
| `%r = call @f(%a) -> (T)` | `Call` | function call (always inlined on GPU, `spec/frame.md` §2) |
| `%r = if %c -> (T) { … yield %a } else { … yield %b }` | `If` | structured branch on scalar `bool` `%c` |
| `%r = loop %i bound N carry(%s: T = %init) -> (T) { … next %s2 while %more }` | `Loop` | bounded loop (§3.1) |
| `yield`, `next`, `return` | terminators | end a region |

### 3.1 Loops

A loop body runs **at least once and at most `bound` times** (`1 ≤ bound ≤ 2^32 − 1`, `PIR07`). Parameters are the
optional `u32` iteration index from 0 and the carried values starting at `carry`. `next %v…` supplies the next carries;
`next %v… while %c` continues only while `%c` holds. The loop exits when `while` is false or after `bound` iterations,
returning that final `next`'s values.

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
| `%p = address @k` | `AddressOf` | `node` | address of a table, cell or CPU function (inbound thunk when `inbound`) |
| `%p = stack N` | `Stack` | `node` | `N` zeroed bytes in the frame, 16-aligned, cleared on each execution |
| `%n = convert u64, %p` / `%p = convert ptr, %n` | `Conversion` | `node` | pointer-to-`u64` bit identity and back |
| `%w = atomic.exchange u64, %p + off, %x` (`add`, `swap_if`) | `Atomic` | `node` | atomic read-modify-write (§3.4) |
| `%r = callptr win64 [variadic] %f(%a) -> (u32)` | `CallPointer` | `node` | indirect call by convention (`puck`, `c`, `sysv`, `win64`) |

### 3.3 Proved facts

The compiler owns the proofs and a back end trusts them without adding runtime guards; the verifier checks that each
required fact is there and within its type (`PIR04`, `PIR13`), no more.

| Text | Record | Meaning |
|---|---|---|
| `%d = prove %b, lo, hi[, nonzero]` | `Prove` | `%d` aliases `%b` and lies in `[lo, hi]` (per lane, raw values for `fixed`), non-zero when marked |

Bounds are literals of the operand's type and hold only where `%d` is in scope. Back ends alias `%d` to `%b`. The
verifier tracks only constants and `prove` results, requiring (`PIR13`):
- `div` and `rem` (integer and fixed): divisor proved non-zero, and for signed integers divisor ≠ −1 or dividend > `MIN`;
- `shl` and `shr`: count proved in `[0, w - 1]`;
- `lookup`: index proved in `[0, count - 1]`.

### 3.4 Words that threads share

`atomic.exchange`, `atomic.add` (wrapping modulo 2^w) and `atomic.swap_if` operate on naturally aligned `u32` or `u64`
addresses, return the old word, and are **sequentially consistent** (`xchg`, `lock xadd`, `lock cmpxchg` on ISA 1).

In `node` code, plain `load` and `store` of 1, 2, 4 or 8 bytes at natural alignment are atomic and preserve x86-TSO
ordering: loads are not reordered with loads, stores with stores, or stores before earlier loads, so aligned plain
stores release and aligned plain loads acquire. The compiler preserves source order and drops unused loads only.
`sim` runs single-threaded per world and needs no cross-thread ordering. Open: ISA 2 memory-ordering emission.

### 3.5 Integers of 128 bits, and longer ones

`mul.wide`, `clmul`, `add.carry` and `sub.borrow` are allowed in every effect except `gpu`. ISA 1 holds `i128` and
`u128` in two registers, low word first: `mul.wide` lowers to `mulx`/`imul`, `clmul` to `pclmulqdq`, `+`/`-` and
chains of `add.carry`/`sub.borrow` thread carry flags through `add`/`adc` and `sub`/`sbb` across flag-preserving moves,
loads, stores, `lea` and `mulx`, and 128-bit division calls an in-image helper over hardware 128-by-64 division.

### 3.6 Steps not every processor has

`node` code only (`PIR08`), lanes written lowest first:

| Text | Record | Meaning |
|---|---|---|
| `%x = sha256.rnds2 %hgdc, %feba, %wk` | `Sha256Step` | two SHA-256 rounds (`SHA256RNDS2`; reference `bootstrap/Formats/Sha256Words.cs`) |
| `%x = sha256.msg1 %a, %b` / `sha256.msg2 %a, %b` | `Sha256Step` | SHA-256 schedule steps (`SHA256MSG1`, `SHA256MSG2`) |
| `%x = cpuid %leaf, %subleaf` | `CpuId` | `vec4<u32>` `(eax, ebx, ecx, edx)`; the interpreter returns `(0, 0, 0, 0)` |
| `%x = xcr0` | `Xcr0` | `u64` from `XGETBV(0)` (caller checks `OSXSAVE` first); the interpreter returns `0` |

Callers guard `sha256.*` with CPUID leaf 7, `ebx` bit 29.

## 4. Effects and the verifier

| Effect | Types | Memory | May call |
|---|---|---|---|
| `sim` | no floats | `load store offset index lookup` on its `ptr` parameters | `sim`, `pure` (refusing float-using `pure` helpers, `PIR08`) |
| `present` | all | `load store offset index lookup` | `present`, `pure` |
| `gpu` | `bool i32 u32 f32 f16` and their vectors | none; push blocks in stage entries | `gpu`, `pure` |
| `node` | all | all | anything except `gpu` |
| `pure` | all | `lookup` only | `pure` |

Foreign externals are callable from `node` only; Puck externals follow the table by their declared effect.
`Verifier.Verify` checks and refuses with:

| Code | Check |
|---|---|
| `PIR01` | the text parses (parser refusal with line and column) |
| `PIR02` | each value is defined once in its function |
| `PIR03` | each use is dominated by an earlier definition in its region or an enclosing region |
| `PIR04` | operand, result and use types match each instruction and definition |
| `PIR05` | each region ends with one terminator of the right kind and no trailing instructions |
| `PIR06` | `yield`, `next`, `return` and calls supply the expected value count and types |
| `PIR07` | every loop carries a static bound in `[1, 2^32 − 1]` |
| `PIR08` | the function's effect allows every type, instruction and transitive `pure` float helper |
| `PIR09` | calls target defined non-entry, non-inbound functions allowed by §4 without recursion |
| `PIR10` | stage entries have effect `gpu`, valid §5 bindings, and std430 push-block offsets and size |
| `PIR11` | GPU functions and transitive `pure` helpers stay within the GPU subset (no signed `rem`) |
| `PIR12` | function, external, table, cell and push-block names are unique in the module |
| `PIR13` | every divisor, shift count and table index is constant or proved in range (§3.3) |

## 5. GPU entries, bindings and push blocks

| Stage | Parameters | Results |
|---|---|---|
| `vertex` | `i32 @vertex_index`, `i32 @instance_index`, `T @location(n)` | one `vec4<f32> @position`, `T @location(n)` |
| `fragment` | `vec4<f32> @frag_coord`, `T @location(n)` | `T @location(n)` |
| `compute local(x, y, z)` | `vec3<u32> @global_id`, `@local_id`, `@group_id` | none |

Each builtin and location index appears at most once per direction (`PIR10`); inputs and outputs may share a location.
Push blocks follow the `gpu` (std430) rule (`spec/layout.md` §2) and match the frame program's descriptor
(`spec/frame.md` §3).

## 6. Lowering to SPIR-V

Target 1 lowers the GPU subset directly to SPIR-V 1.6 (`spec/frame.md` §2), supporting `bool`, `i32`, `u32`, `f32` and
their vectors (numeric types only across entry interfaces and push blocks). Target 1 refuses `f16`, saturating integer
arithmetic, `bool` ordering and `prove` (`PIR11`), and requires constant integer divisors (non-zero, signed ≠ −1) and
constant shift counts (`0…31`) in every lane.

| PIR | SPIR-V |
|---|---|
| region / `if` / `loop … bound N … next v while c` | `OpPhi`s; `OpSelectionMerge` + `OpBranchConditional`; `OpLoopMerge` testing `i + 1 < N && c` in continue |
| `add sub mul div min max` / `rem` (`u32` only) | `OpFAdd`/`OpIAdd`, `OpFDiv`/`OpSDiv`/`OpUDiv`, `GLSL.std.450` `*Min`/`*Max`; `OpUMod` (`PIR11` on signed `rem`) |
| `rotl`, `rotr`, `bswap`, `popcount`, `lzcnt`, `tzcnt` | masked shifts + `OpBitwiseOr`; two masked rotates; `OpBitCount`; `31 − FindUMsb`; `UMin(FindILsb, 32)` |
| `eq lt …` / `select` / `clamp` | `OpFOrd*`, `OpSLessThan`, `OpULessThan`, …; `OpSelect`; `GLSL.std.450` max then min (avoiding `Clamp` poison when `lo > hi`) |
| `convert`, `vec`, `extract`, `insert` / `call` | `OpConvert*`, `OpComposite*`; calls inlined (`OpFunctionCall` never emitted) |
| entry bindings / `push block.member` | `Input`/`Output` variables on `OpEntryPoint`; `OpAccessChain` into `Block`-decorated `PushConstant` |

**Floats.** GPU `f32` follows Vulkan's SPIR-V precision rules: `+ - ×` and integer-to-float conversions are correctly
rounded (device rounding mode), `/` is within 2.5 ulp for divisors in `[2^-126, 2^126]`, `neg`/`abs`/`min`/`max` and
comparisons are exact, subnormals may flush to zero, infinities and NaNs are unspecified, and target 1 omits
`NoContraction`, allowing devices to fuse or reassociate float expressions. Open: opt-in exact GPU float contraction
control.

## 7. Fixtures and vectors

`bootstrap/Pir/fixtures/` holds `shape.pir` (the slice's `@tick`, `@draw_vertex`, `@draw_fragment`), `node.pir` (§3.2),
`control.pir`, `stripes.pir` and `refuse/*.pir` (`PIR01`–`PIR13`). The [index](vectors/README.md#pir) lists every
fixture and law.
