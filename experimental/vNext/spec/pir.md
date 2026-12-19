# PIR

PIR is the compiler's one intermediate form (choice 19): **structured SSA**. Both back ends
start from it, the x86-64 back end (P1) and the GPU back end (P2), and P2 builds from hand-written PIR text before the
front end exists. **The definition is the C# records and the text form in `bootstrap/Pir`**: `Model.cs` (the records),
`Text.cs` (the printer and literals), `Parser.cs`, `Verifier.cs`. This file says what they mean; where it and the code
disagree, the code is the definition and this file is the defect.

PIR rests on published methods: SSA form (Cytron et al., *Efficiently Computing Static Single Assignment Form*, 1991),
written with block parameters instead of φ-functions (as MLIR and Cranelift do), and **structured** control flow (`if`
and `loop` with merges) because SPIR-V requires it (SPIR-V §2.11, `OpSelectionMerge`/`OpLoopMerge`) and Shokado's IR
is built the same way ("blocks belong to `if` and loop instructions rather than to a control flow graph",
https://shokado.org/). It costs the x86-64 back end nothing.

## 1. Modules, functions, regions

- A **module** has a name, push blocks (§5) and functions.
- A **function** has a name, typed parameters, result types, an **effect** (§4) and, for a GPU entry, a stage, the
  parameters' and results' bindings, a push block and (compute) a workgroup size. Its body is a region whose parameters
  are the function's.
- A **region** is a block with parameters: a list of instructions ending in exactly one terminator (`return` for a
  function body, `yield` for an `if` arm, `next` for a loop body).
- **Values** are SSA: each is defined once per function, by a parameter or an instruction, and is visible in the rest
  of its region and in every region nested inside it. Nothing defined inside a region is visible outside it except
  through the `if`'s or `loop`'s results.

## 2. Types

| Type | Meaning |
|---|---|
| `bool` | true or false |
| `i8 i16 i32 i64 i128 u8 u16 u32 u64 u128` | integers, spec/arithmetic.md §3 |
| `fixed fixed32` | Q48.16 and Q16.16, spec/arithmetic.md §2 |
| `snorm16` | a stick axis, Vulkan's SNORM rule |
| `f16 f32` | IEEE floats: present and gpu code only; what a GPU promises of them is §6's |
| `ptr` | a CPU address: sim, present and node code only, never stored in state |
| `vec2<T> vec3<T> vec4<T>` | vectors of a scalar type |

A value's layout in memory is `spec/layout.md`'s; `load` and `store` read and write those bytes.

## 3. Instructions and the text form

Start with `module name` (no braces). Write push blocks and functions at top level. Offsets precede member names,
in bytes, with no separators between members. Every function has parenthesized parameter and result lists, even
when empty, followed by `effect`, then an optional `stage`, then an optional `push`. Parameters are named, results
are positional. Bindings follow their types. A compute stage takes `local(x, y, z)` immediately after `compute`.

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

One instruction per line; values are `%name`, functions `@name`; `#` starts a comment to the end of the line. The
printer writes two spaces per region depth, one blank line between items, and no comments; the parser accepts any
whitespace. Literals: integers in decimal; `fixed` and `fixed32` as decimals rounded to nearest, ties to even
(spec/arithmetic.md §2), printed as the shortest decimal that reads back to the same raw value (`0.004`, `0.9`); floats
in the shortest form that reads back to the same bits (`0.1`, `1e-07`, `inf`); vectors as `(a, b)`.

| Text | Record | Meaning |
|---|---|---|
| `%x = const T lit` | `Const` | a literal (its bits per lane). The one address it writes is `const ptr null` |
| `%x = add %a, %b` (also `sub mul div rem min max and or xor shl shr`) | `Binary` | by type: fixed and integer rules of spec/arithmetic.md, IEEE for floats; a vector and its scalar broadcast; integer `add sub mul` take `.wrap` or `.sat`, plain meaning proved in range |
| `%x = mul.wide %a, %b` | `MultiplyWide` | the whole product of two `u64`, a `u128`, or of two `i64`, an `i128` (§3.5) |
| `%x = clmul %a, %b` | `MultiplyWide` | the product of two `u64` without carries, a `u128` (§3.5) |
| `%x = crc32 %h, %a` | `Checksum` | CRC-32C of a state, a `u32`, and eight bytes more, a `u64` (§3.5) |
| `%s, %o = add.carry %a, %b, %c` / `%d, %o = sub.borrow %a, %b, %c` | `Carry` | one word of a longer sum or difference: `u64` operands, a `bool` in and a `bool` out (§3.5) |
| `%x = rotl %a, %n`, `rotr %a, %n` | `Binary` | a `u32` or `u64` turned by a count of its type, modulo the width: no proof is asked |
| `%x = neg %a`, `abs`, `not` | `Unary` | negation, absolute value, bitwise or logical not |
| `%x = bswap %a`, `popcount %a`, `lzcnt %a`, `tzcnt %a` | `Unary` | a word's bytes in the other order (`u16` too, and a CPU `vec4<u32>` by lane), and its counts, in the word's type (spec/arithmetic.md §3) |
| `%c = eq %a, %b` (also `ne lt le gt ge`) | `Compare` | a `bool`, of two scalars of one type (excluding `ptr`) |
| `%x = select %c, %a, %b` | `Select` | `%a` if `%c`, else `%b` |
| `%x = clamp %v, %lo, %hi` | `Clamp` | `min(max(v, lo), hi)`, per lane |
| `%x = convert T, %a` | `Conversion` | the defined conversion: integer widening, `fixed32 → fixed`, `snorm16 → fixed`, integer → fixed (saturating), anything numeric → float |
| `%x = round T, %a`, `floor T, %a` | `Conversion` | fixed → integer |
| `%x = narrow T, %a`, `wrap T, %a` | `Conversion` | saturating (`fixed → fixed32`, integer narrowing) or low-bits narrowing |
| `%v = vec vecN<T>, %a, %b, …` | `Construct` | a vector from its lanes |
| `%x = extract %v, 1` / `%w = insert %v, 1, %x` | `Extract` / `Insert` | one lane |
| `%x = load T, %p + 16` / `store %x, %p + 16` / `%q = offset %p + 24` | `Load` / `Store` / `Offset` | CPU memory at a constant byte offset |
| `%x = push block.member : T` | `PushLoad` | a member of the entry's push block |
| `%r = call @f(%a) -> (T)` | `Call` | a call; the GPU back end inlines every call (spec/frame.md §2) |
| `%r = if %c -> (T) { … yield %a } else { … yield %b }` | `If` | `%c` must be a scalar `bool`. The results are the taken arm's yields |
| `%r = loop %i bound N carry(%s: T = %init) -> (T) { … next %s2 while %more }` | `Loop` | §3.1 |
| `yield`, `next`, `return` | terminators | end a region |

### 3.1 Loops

A loop's body runs **at least once and at most `bound` times** (`1 ≤ bound ≤ 2^32 − 1`, required: `PIR07`). Its
parameters are the iteration index (`%i: u32`, from 0, when written) and the carried values, which start at the `carry`
initial values. `next %v…` gives the next carried values; `next %v… while %c` continues only while `%c` holds. The loop
ends after the iteration whose `next` has a false `while`, or after `bound` iterations, whichever comes first; its
results are the values of that last `next`. So every loop is total and its cost has a static bound (choice 8, the
attack on C 6's "bounded-loop exhaustion"): a `for i in 0..N` is `loop %i bound N`, and a `while … bound N` is a loop with
`next … while`.

### 3.2 CPU-only forms

What the stub and the node need and GPU code never sees (P2's back end may refuse them by effect). Module items come
after the push blocks, before the functions, in this order:

| Text | Record | Meaning |
|---|---|---|
| `table @k u32 [1, 2]` | `Table` | a read-only array of scalars in the image's const section |
| `cell @c` | `Module.Cells` | a 64-byte zeroed writable cell the stub owns, one per mapped binding (abi.md §7) |
| `extern @f puck "Module" "export" (u32) -> (u32) effect pure` | `External` | another module's export, called through an import slot (image.md §3) |
| `extern @f win64 "kernel32.dll" "ExitProcess" (u32) -> () effect node` | `External` | a system library's function, by its convention; `version "GLIBC_2.34"` names a symbol version, a last `...` a variadic one. Only an executable imports it (image.md §1) |
| `fn @f(…) -> (…) effect node inbound win64 { … }` | `Function.Inbound` | a function foreign code enters, through a generated inbound thunk (abi.md §2) |

| Text | Record | Effects | Meaning |
|---|---|---|---|
| `%x = lookup u32, @k, %i` | `Lookup` | all but `gpu` | element `%i` of a table; the front end proves the index |
| `%q = index %p, %i, 8` | `Indexed` | those with memory | `%p + %i × 8`, modulo 2^64 |
| `%p = address @k` | `AddressOf` | `node` | the address of a table, a cell or a CPU function in its declared convention (the body for Puck, the inbound thunk for a foreign callback). A table's may stand in `sim` code too, whose bytes are the same on every machine |
| `%p = stack 64` | `Stack` | `node` | that many zeroed bytes in the function's frame, 16-aligned; zeroed each time it runs |
| `%n = convert u64, %p` / `%p = convert ptr, %n` | `Conversion` | `node` | an address as the number it is, and back |
| `%w = atomic.exchange u64, %p + 0, %x` (also `add`), `atomic.swap_if u64, %p + 0, %e, %x` | `Atomic` | `node` | a word read and written as one step (§3.4) |
| `%r = callptr win64 %f(%a) -> (u32)` | `CallPointer` | `node` | a call through an address, by a convention (`puck` for a HostTable entry, or `c`); `callptr sysv variadic %f(…)` for a variadic one |

### 3.3 Proved facts

The front end proves every divisor non-zero, every `MIN / -1` out, every shift count below the width and every table
index in range (arithmetic.md §3), and PIR carries the proofs, so a back end never takes one on trust and never adds a
guard:

| Text | Record | Meaning |
|---|---|---|
| `%d = prove %b, 1, 8` | `Prove` | `%d` is `%b` unchanged, and lies from 1 to 8 (each lane of a vector) |
| `%d = prove %b, -8, 8, nonzero` | `Prove` | the same, and no lane is zero |

The bounds are literals of the value's type: an integer, or a `fixed` (whose raw value the range is of). A fact is
about the new value, so it holds exactly where that value is visible: a divisor that a condition guards is proved inside
the guarded arm and cannot leave it (the π-nodes of Bodík, Gupta and Sarkar's *ABCD*, PLDI 2000). A back end gives the
result the operand's register or id. The verifier knows a constant's value and a `prove`'s range, and nothing else,
and requires (`PIR13`):

- `div` and `rem` (integer and fixed): the divisor is non-zero; for signed integers also that it is never -1, or the
  dividend never the type's least value;
- `shl` and `shr`: the count is from 0 to the width less one;
- `lookup`: the index is from 0 to the table's last element.

A `.sat` or `.wrap` operation whose exact result the front end proved in range is written plain, so one that remains can
leave the range; its operands carry `prove` where their ranges are narrower than their type.

### 3.4 Words that threads share

`atomic.exchange` writes `%x`, `atomic.add` adds it modulo 2^w, and `atomic.swap_if` writes it where the word equals `%e`. The type is
`u32` or `u64` and the address a multiple of its size. Each gives the word that was there. Each is **sequentially
consistent**: all of them, with the plain loads of the words they write, have one order that every thread sees, as
C++'s `memory_order_seq_cst` gives (ISO C++ [atomics.order]).

Node code's plain `load` and `store` of 1, 2, 4 or 8 bytes at a multiple of their size are whole, and keep x86-64's
order (Intel SDM vol. 3, "Memory Ordering" (§9.2); Sewell et al., *x86-TSO*, CACM 2010): loads stay in order, stores stay in order, and no
store is seen before an earlier load. So a `store` releases and a `load` acquires. Only a load may be seen before an
earlier store to another place, and never across an atomic. The front end and back end keep the order of the source,
and drop a load only when nothing uses it. An image for ISA 2 gives node code the same with `ldar` and `stlr`, or
their RCpc forms. Simulation code never pays for that: one thread runs a world's tick, so its loads and stores have no
order to keep for another, and stay plain on every ISA.

ISA 1 emits `xchg`, `lock xadd` and `lock cmpxchg`, each a full barrier, and a plain `mov` for the rest, which is the
published mapping of these orders to x86. The laws `atomic/` run each against C#'s `Interlocked`, under contention,
and in the store-buffer litmus: plain stores are shown being passed on the machine at hand, exchanges never.

### 3.5 Integers of 128 bits, and longer ones

`mul.wide`, `clmul`, `add.carry` and `sub.borrow` are pure, so every effect but `gpu`, which has no 64-bit integers, may hold them. A long
multiplication is products of words summed in columns, and each sum is a chain: the `bool` one step gives is the next
step's operand.

ISA 1 holds an `i128` or `u128` in two registers, its low word first. `mul.wide` is one `mulx` or `imul`, and so is a
product of two values extended from words. `+` and `-` are `add` and `adc`, or `sub` and `sbb`; a compare is `cmp` and
`sbb`; a shift by 64 is no instruction. A chain of `add.carry` passes the carry in the flag: the first is `add` (when the carry in
is the constant `false`) and each after it `adc`, as long as only loads, stores, moves, addresses and unsigned products stand
between, for they leave the flags alone (`mulx` was made for this: Ozturk et al., *New Instructions Supporting Large Integer
Arithmetic*, Intel, 2012). Elsewhere the carry is an ordinary `bool`. A division is a call of a routine in the image that uses
the processor's 128-by-64 division once or twice.

`clmul` is the product of polynomials whose coefficients are bits. ISA 1 has it as `pclmulqdq`, which is in no level of x86-64 by the letter and in every processor of
its third that we know of, so `abi.md` §1 names it beside the level.
`crc32`, pure too, is the SSE4.2 instruction of that name, which takes its word from memory as well.

The laws `x86/wide-integers` and `x86/wide-floats` run every operation against .NET's `Int128`, `UInt128` and
`Math.BigMul`. `x86/long-multiply` holds a product of four words by four to the instructions one would write by hand.

### 3.6 Steps not every processor has

Node code only (`PIR08` elsewhere): simulation may not rest on which processor runs it. Lanes are written lowest first.

| Text | Record | Meaning |
|---|---|---|
| `%x = sha256.rnds2 %hgdc, %feba, %wk` | `Sha256Step` | two rounds of SHA-256 from `(h, g, d, c)`, `(f, e, b, a)` and the next two words of schedule plus constant, in lanes 0 and 1: the new `(f, e, b, a)`. The new `(h, g, d, c)` is the old `(f, e, b, a)` |
| `%x = sha256.msg1 %a, %b` | `Sha256Step` | each word of `%a` plus σ0 of the one after it, the last one's being `%b`'s first |
| `%x = sha256.msg2 %a, %b` | `Sha256Step` | `%a`'s words plus σ1 of the two last of `%b`, and then of the two first just made |
| `%x = cpuid %leaf, %subleaf` | `CpuId` | a `vec4<u32>`: what the processor says of itself, `(eax, ebx, ecx, edx)` |
| `%x = xcr0` | `Xcr0` | a `u64` from XGETBV with ECX zero. Node code must check OSXSAVE first. The interpreter returns zero |

The first three are the Intel SDM's `SHA256RNDS2`, `SHA256MSG1` and `SHA256MSG2` (volume 2), and the reference is
`bootstrap/Formats/Sha256Words.cs`. A processor without the SHA extensions (CPUID leaf 7, `ebx` bit 29) faults on them, so the code around
them asks first. The interpreter's processor answers zeros to every leaf: it claims nothing, and code that asks takes its portable path.
Law `x86/sha256-steps` makes FIPS 180-4's digest from the reference and runs the processor against it.

## 4. Effects and the verifier

The effect is written on each function: the front end infers it from the block it came from, the function's own code and
whatever that calls (choice 20). It is the set of what the function does, and **a function may call one whose effect its own
holds**. An export's effect is in its module's interface, so what stands behind an import is held to the same rule.

| Effect | Holds | Types | Memory |
|---|---|---|---|
| `pure` | nothing | no floats | none but `lookup` |
| `sim` | memory | no floats | `load store offset index lookup` on its `ptr` parameters |
| `floats` | floats | all | none but `lookup` |
| `present` | memory and floats | all | as `sim` |
| `node` | all that a CPU does | all | all |
| `gpu` | floats, and what only a GPU does | `bool i32 u32 f32 f16` and their vectors | none; push blocks in stage entries |

A foreign external's effect is `node`. A `gpu` function's calls are inlined, so it calls nothing outside its module, and what it
reaches keeps to its row at every depth. Law `pir/effects` asks every effect about every instruction and every other effect.

`Verifier.Verify` checks, and refuses with:

| Code | Check |
|---|---|
| `PIR01` | the text parses (the parser's refusal, with line and column) |
| `PIR02` | each value is defined once in its function |
| `PIR03` | each use is reached by its definition: earlier in its region or an enclosing one |
| `PIR04` | operand and result types fit each instruction. Each use has the type of its definition, including in directly constructed records |
| `PIR05` | each region ends in its one terminator of the right kind, and nothing follows it |
| `PIR06` | `yield`, `next`, `return` and calls give the right number and types of values |
| `PIR07` | every loop has a static bound, between 1 and 2^32 − 1 |
| `PIR08` | the effect allows each type and memory access |
| `PIR09` | calls name a defined, non-entry function of an effect that the caller's holds, and nothing recurses |
| `PIR10` | stage entries: effect `gpu`, every parameter and result bound as §5 allows, the push block declared and read by its members' names and types, its offsets those of the gpu layout rule |
| `PIR11` | the GPU subset, including every function it reaches: no signed `rem`, no type outside it |
| `PIR12` | names of functions and push blocks are unique in the module |
| `PIR13` | each divisor, shift count and table index is a constant or proved in range (§3.3) |

The texts are `Verifier.cs`'s; each states the fix. Making the range proofs belongs to the front end, which writes a
plain `add` only where it proved the result in range (spec/arithmetic.md §3); §3.3's facts carry the ones a back end
rests on.

## 5. GPU entries, bindings and push blocks

A GPU entry is a function of effect `gpu` with a stage. Its parameters are its inputs and its results its outputs, each
**bound**, as in SPIR-V's `Input`/`Output` variables and Shokado's stage functions (its Bento front end writes
`[[stage(.Fragment)]] fn main(px: Pixel) -> Color` with `[[location(0)]]` and `[[color(0)]]` members):

| Stage | Parameters | Results |
|---|---|---|
| `vertex` | `i32 @vertex_index`, `i32 @instance_index`, `T @location(n)` | exactly one `vec4<f32> @position`, `T @location(n)` |
| `fragment` | `vec4<f32> @frag_coord`, `T @location(n)` | `T @location(n)` (colour attachment n) |
| `compute local(x, y, z)` | `vec3<u32> @global_id`, `@local_id`, `@group_id` | none |

Each builtin and each location number occurs at most once per direction (`PIR10`). Inputs and outputs may reuse
the same location number.

A **push block** is declared at module level with each member's offset, which must be the gpu layout rule's (std430,
spec/layout.md §2), and its size; an entry names the one it reads (`push draw`) and reads members by name. Its
descriptor is the one the frame program names (spec/frame.md §3), so the CPU writes the same offsets the shader reads.

## 6. Lowering to SPIR-V

P2 lowers the GPU subset directly to SPIR-V 1.6, checked by `spirv-val` and the GPU rules (frame.md §2).

Target 1 emits `bool`, `i32`, `u32`, `f32` and their vectors. Only the numeric types cross an entry interface
or occupy a push block. Lowering refuses `f16` and saturating integer arithmetic (`PIR11`). For integer division,
remainder and shifts it takes a constant in every divisor or count lane, including after a scalar broadcast:
divisors nonzero, signed divisors also not −1, counts in 0…31. §3.3's `prove` carries the front end's proof for the rest;
target 1 does not read it yet.

| PIR | SPIR-V |
|---|---|
| region with parameters | a block with `OpPhi`s |
| `if %c -> (T) { yield a } else { yield b }` | `OpSelectionMerge`, `OpBranchConditional`, `OpPhi` in the merge block |
| `loop … bound N … next v while c` | `OpLoopMerge` and `OpPhi` for the index and carries in the header. The continue block tests `i + 1 < N && c` and branches to the header or the merge. |
| `add sub mul div min max` on `f32` / `i32` / `u32` | `OpFAdd`/`OpIAdd`, `OpFDiv`/`OpSDiv`/`OpUDiv`, `GLSL.std.450` `FMin`/`SMin`/`UMin`, … |
| `rem` on `u32` and its vectors | `OpUMod`. Signed remainder is refused even inside an inlined pure helper (`PIR11`). |
| `rotl`, `rotr` | two shifts and `OpBitwiseOr`, a count that is no constant masked by 31 first: SPIR-V has no rotate |
| `bswap`, `popcount`, `lzcnt`, `tzcnt` | two rotates masked and joined; `OpBitCount`; 31 − `FindUMsb`; `UMin(FindILsb, 32)`: both finds give −1 for zero |
| `eq lt …` | `OpFOrdEqual`, `OpSLessThan`, `OpULessThan`, … |
| `select`, `clamp` | `OpSelect`, typed `GLSL.std.450` max then min, as in §3 |
| `convert`, `vec`, `extract`, `insert` | `OpConvert*`, `OpCompositeConstruct`, `OpCompositeExtract`, `OpCompositeInsert` |
| `call` | inlined (no `OpFunctionCall` in the output) |
| entry parameters and results with bindings | `Input`/`Output` variables with `BuiltIn` or `Location`, all listed in `OpEntryPoint` |
| push block member | an `OpAccessChain` into a `Block`-decorated `PushConstant` struct, `Offset` per member |

**Floats.** Vulkan promises each operation's precision (appendix [SPIR-V environment](https://docs.vulkan.org/spec/latest/appendices/spirvenv.html),
"Precision and Operation of SPIR-V Instructions"): `+ - ×` and a whole number's conversion are correctly rounded, in a direction that is the device's own; `/` is within 2.5
units in the last place for a divisor of magnitude 2⁻¹²⁶ to 2¹²⁶; negation, `abs`, `min`, `max` and comparisons are exact; a subnormal may become zero;
and nothing is promised of an infinity or a NaN. Target 1 writes neither `NoContraction` nor the float controls, so a device may also
fuse and rearrange several operations as if they were exact ("implementations are allowed to implement a + b - a … as b"), and devices
do: the RTX 4070 (driver 621.47) gives some expressions of three sums a value that no rounding of them in order gives (`gpu/values` without
its decorations, seed 798886). So an `f32` in GPU
code is IEEE 754's only up to that, where CPU code gives its nearest result. Open: whether the language should offer a way to ask for exactness.

**Judged by values.** Law `spirv/forms` runs every form an instruction of the subset has (740: each operation, kind, number of lanes and broadcast that
the verifier and the back end both take), and `spirv/values` random programs of them with nested ifs, loops and calls. Each puts the meaning of the emitted words, read by the SPIR-V
specification alone (`bootstrap/Laws/SpirVMeaning.cs`), beside PIR's (`GpuMeaning.cs`): whole numbers exactly, floats as the range the promises
allow (`May.cs`). `gpu/forms` and `gpu/values` put the same programs to the device, many in one draw, in the vertex and the fragment stage. A device that
differs where the words agree has a defect of its own, and the law says so. `gpu/values` decorates float arithmetic `NoContraction` in the
words it runs, since nothing bounds a rearranged expression; `gpu/forms`, one operation each, runs the words as they are. Not judged: a compute entry's
results, which have nowhere to go yet.

GPU `clamp` computes `min(max(x, lo), hi)` even when one lane has `lo > hi`. The combined clamp instructions
43–45 of [GLSL.std.450](https://registry.khronos.org/SPIR-V/specs/unified1/GLSL.std.450.html) give poison in that case.

## 7. Fixtures

The fixture tick takes `(%self: ptr, %env: ptr) -> () effect sim`. Load the pad pointer at `%env + 24`
(`TickEnv.read[0]`, abi.md §1), then its two `snorm16` lanes at offset 0. Convert both to `fixed`.
Load and store `pos` and `vel` as `vec2<fixed>` at offsets 0 and 16 of `%self`. Use drag 0.9, accel 0.004 and a step of one
unit (2⁻¹⁶) toward rest.
The draw block has size 32 with `0 at: vec2<f32>`, `8 size: f32`, `16 color: vec4<f32>`.
The fragment entry returns the colour at location 0. See also `design/probes-spec/hand.pir` (law `probe/pir-hand`).

`bootstrap/Pir/fixtures/shape.pir` is the slice: `@tick` (shape's tick, `vel = vel × drag + dir × accel − clamp(vel, −unit,
unit)`, `pos = clamp(pos + vel, −1, 1)`), `@draw_vertex` and `@draw_fragment` with the
push block of `spec/vectors/layout/push-draw`. `node.pir` has every form of §3.2. `control.pir` exercises an `if` with
merged results inside a counted loop, proved facts, an early-exit loop, a `pure` function called from `sim` and `gpu`
code, and a compute entry. In `stripes.pir`, adjacent fragments take different exits from a two-carry loop in a
twice-inlined helper. Each arm yields both the amount to add and the next step. `gpu/stripes-readback` checks both
results in the colour attachment after validation with `spirv-val`. `fixtures/refuse/*.pir`
hold one refusal each, the expected code on their first line.

Laws: see the [index](vectors/README.md#pir) (including `pir/tick-runs`, which runs `@tick` in `bootstrap/Pir/Interpreter.cs` against the reference evaluator over a stick trace).

## Refusals

`PIR01`–`PIR13`, §4's table; each text is `Verifier.cs`'s or `Parser.cs`'s, and states the fix.

## Vectors

The fixtures of §7, one law each: the [index](vectors/README.md#pir) lists them and what each refusal shows.
