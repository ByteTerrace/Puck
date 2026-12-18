# PIR

PIR is the compiler's one intermediate form (choice 19; design/claude/core.md §10): **structured SSA**. Both back ends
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
| `i8 i16 i32 i64 u8 u16 u32 u64` | integers, spec/arithmetic.md §3 |
| `fixed fixed32` | Q48.16 and Q16.16, spec/arithmetic.md §2 |
| `snorm16` | a stick axis, Vulkan's SNORM rule |
| `f16 f32` | IEEE floats: present and gpu code only |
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
| `%x = const T lit` | `Const` | a literal (its bits per lane) |
| `%x = add %a, %b` (also `sub mul div rem min max and or xor shl shr`) | `Binary` | by type: fixed and integer rules of spec/arithmetic.md, IEEE for floats; a vector and its scalar broadcast; integer `add sub mul` take `.wrap` or `.sat`, plain meaning proved in range |
| `%x = neg %a`, `abs`, `not` | `Unary` | negation, absolute value, bitwise or logical not |
| `%c = eq %a, %b` (also `ne lt le gt ge`) | `Compare` | a `bool`, of two scalars of one type |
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
| `%p = address @k` | `AddressOf` | `node` | the address of a table, a cell or an inbound function |
| `%p = stack 64` | `Stack` | `node` | that many zeroed bytes in the function's frame, 16-aligned; zeroed each time it runs |
| `%n = convert u64, %p` / `%p = convert ptr, %n` | `Conversion` | `node` | an address as the number it is, and back |
| `%r = callptr win64 %f(%a) -> (u32)` | `CallPointer` | `node` | a call through an address, by a convention (`puck` for a HostTable entry); `callptr sysv variadic %f(…)` for a variadic one |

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

## 4. Effects and the verifier

The effect is written on each function (the front end infers it from the block it came from, choice 20). What each
allows:

| Effect | Types | Memory | May call |
|---|---|---|---|
| `sim` | no floats | `load store offset` on its `ptr` parameters | `sim`, `pure` (a pure function that uses floats is refused, `PIR08`) |
| `present` | all | `load store offset` | `present`, `pure` |
| `gpu` | `bool i32 u32 f32 f16` and their vectors | none; push blocks in stage entries | `gpu`, `pure` |
| `node` | all | all | anything but `gpu` |
| `pure` | all | none but `lookup` | `pure` |

A foreign external is callable from `node` only; a Puck external carries its export's effect and follows the table.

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
| `PIR08` | the effect allows each type and memory access, and a `sim` function calls no `pure` function that uses floats |
| `PIR09` | calls name a defined, non-entry function of an effect the caller's allows (§4's table), and nothing recurses |
| `PIR10` | stage entries: effect `gpu`, every parameter and result bound as §5 allows, the push block declared and read by its members' names and types, its offsets those of the gpu layout rule |
| `PIR11` | the GPU subset, including every transitively called `pure` helper: no signed `rem`, no type outside it |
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

## 6. Lowering to SPIR-V or to Shokado IR

The wire target is SPIR-V 1.6, checked by `spirv-val` (frame.md §2). The [Shokado evaluation](../design/shokado/report.md)
recommends direct emission for P2. The comparison below uses [Shokado at 6eceee0](https://github.com/shokado/shokado/tree/6eceee0bb121da408050d79a5162bf80756bf925),
its source tables (`src/lib/shokado/tab/ir_opcode.inl`, `ir_builtin.inl`, `ir_stage.inl`, `layout.inl`, `skd_ir.h`)
and the builder probe. It introduces no build or runtime dependency.

| PIR | SPIR-V | Shokado IR |
|---|---|---|
| region with parameters | a block with `OpPhi`s | a block; parameters become `phi`s at its head |
| `if %c -> (T) { yield a } else { yield b }` | `OpSelectionMerge`, `OpBranchConditional`, `OpPhi` in the merge block | `if` (condition, then, else blocks), arms end in `yield`, results as `phi` |
| `loop … bound N … next v while c` | `OpLoopMerge` with a header block: `OpPhi` for the index and carries, `i + 1 < N && c` branches to the continue target or the merge | `loop` with a body block, `phi`s for the index and carries, the `i + 1 < N && c` test choosing `continue` or `break` (Shokado's loops carry no trip count, so the bound is that explicit test) |
| `add sub mul div rem min max` on `f32` / `i32` / `u32` | `OpFAdd`/`OpIAdd`, `OpSDiv`/`OpUDiv`, `OpUMod`, `GLSL.std.450` `FMin`/`SMin`/`UMin`, … | `fadd`/`iadd`, `idiv`/`udiv`, `urem`, `fmin`/`imin`/`umin`, … (opcodes are typed by kind; a scalar operand of a vector op splats, typing `SAME_SPLAT`) |
| `eq lt …` | `OpFOrdEqual`, `OpSLessThan`, `OpULessThan`, … | `feq`, `ilt`, `ult`, `flt`, … |
| `select`, `clamp` | `OpSelect`, `GLSL.std.450` `FClamp`/`SClamp`/`UClamp` | `select`, `fclamp`/`iclamp`/`uclamp` |
| `convert`, `vec`, `extract`, `insert` | `OpConvert*`, `OpCompositeConstruct`, `OpCompositeExtract`, `OpCompositeInsert` | `convert`, `construct`, `extract`, `insert` |
| `call` | inlined (no `OpFunctionCall` in the output) | inline in PIR before lowering. Shokado's inliner can decline a call |
| entry parameters and results with bindings | `Input`/`Output` variables with `BuiltIn` or `Location`, all listed in `OpEntryPoint` | a stage entry (`Vertex`, `Fragment`, `Compute`) with bound inputs and outputs; builtins `position` and friends (`ir_builtin.inl`) |
| push block member | an `OpAccessChain` into a `Block`-decorated `PushConstant` struct, `Offset` per member | an immediate (`SKDIRImmediate {offset, type}`; Bento's `[[immediate]]`), layout `Std430` |

The [builder probe](../design/shokado/bridge.c) binds vertex index through `SKD_IR_CONTEXT_VERTEXID` and
global invocation ID through `SKD_IR_CONTEXT_DISPATCHTHREADID`. Its three optimized fixtures have version word
`0x00010600` at byte 4. The evaluation describes explicit PHI placement. It does not establish that every lowering
emits legal code. P2 checks the emitted words for calls and signed remainder, validates the two stages, then runs
them on RADV and the 2060. A future second shader target would reopen the comparison, including `instance_index`
and `frag_coord` tests.

## 7. Fixtures

The fixture tick takes `(%self: ptr, %env: ptr) -> () effect sim`. Load the pad pointer at `%env + 24`
(`TickEnv.read[0]`, abi.md §1), then its two `snorm16` lanes at offset 0. Convert both to `fixed`.
Load and store `pos` and `vel` as `vec2<fixed>` at offsets 0 and 16 of `%self`. Use drag 0.9 and accel 0.004.
The draw block has size 32 with `0 at: vec2<f32>`, `8 size: f32`, `16 color: vec4<f32>`.
The fragment entry returns the colour at location 0. See also `design/probes-spec/hand.pir` (law `probe/pir-hand`).

`bootstrap/Pir/fixtures/shape.pir` is the slice: `@tick` (shape's tick, `vel = vel × drag + dir × accel`, `pos =
clamp(pos + vel, −1, 1)`), `@draw_vertex` and `@draw_fragment` with the
push block of `spec/vectors/layout/push-draw`. `node.pir` has every form of §3.2. `control.pir` exercises an `if` with
merged results inside a counted loop, proved facts,
an early-exit loop, a `pure` function called from `sim` and `gpu` code, and a compute entry. `fixtures/refuse/*.pir`
hold one refusal each, the expected code on their first line.

Laws: `pir/shape`, `pir/control`, `pir/node` (parse, verify, print, and the printed text equals the fixture with its comment lines
removed; printing is stable), `pir/literals`, `pir/push-matches-layout`, `pir/refuse-*`, and `pir/tick-runs` (the
reference interpreter of `bootstrap/Pir/Interpreter.cs` runs `@tick` and agrees with the reference evaluator's slice
tick over a stick trace).

## Refusals

`PIR01`–`PIR13`, §4's table; each text is `Verifier.cs`'s or `Parser.cs`'s, and states the fix.

## Vectors

The fixtures of §7: `fixtures/shape.pir`, `fixtures/control.pir`, `fixtures/node.pir` and `fixtures/refuse/*.pir`, one law each.
