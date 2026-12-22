# PIR

[PIR](../bootstrap/Pir) is the structured SSA form shared by x86-64 and SPIR-V.

## 1. Modules, functions, regions

A function body is a region with the function’s parameters. Each value
has one definition per function and is visible in the rest of its region
and nested regions. Only `if` and `loop` results escape a region.
Each region ends in one terminator, `return` for functions, `yield` for
`if` branches and `next` for loops.

## 2. Types

| Type | Meaning |
|---|---|
| `bool` | true or false |
| `i8 i16 i32 i64 i128 u8 u16 u32 u64 u128` | [two’s-complement integers](arithmetic.md#3-integers) |
| `fixed64 fixed32 unit64` | [Q48.16, Q16.16 and Q2.62](arithmetic.md#2-fixed-point) |
| `snorm16` | [normalized signed integer](arithmetic.md#conversions) |
| `float16 float32` | IEEE floating-point numbers subject to §4. `float16` is unavailable in the interpreter, x86-64 ABI (`PIR04`) and target 1 (`PIR11`). |
| `ptr` | CPU address. Memory access follows §4 and [layout](layout.md#2-sizes-and-alignment). |
| `Tx2 Tx3 Tx4` | 2-, 3- or 4-lane vectors of scalars other than `ptr` |
| `u8x32`, `u16x16`, `u32x8` | 32 bytes of CPU code that run through one operation: `const`, `load`, `store`, `add.wrap`, `sub.wrap`, `add.sat`, `sub.sat`, `min`, `max`, `and`, `or`, `xor`, `lanes.eq`, `lanes.blend`, `lanes.sum`, `lanes.bits` and `lanes.least`. The two wider ones also have `mul.wrap`, and `shl.wrap` and `shr` of all lanes by one constant. `u32x8` has no `add.sat` and `sub.sat`. Only the compiler makes them |

## 3. Instructions and the text form

Begin with `module name` without braces, then push blocks, module items
(§3.2) and functions. In `push name size N { … }`, write each
member as a byte offset followed by `name: type`, without separators.

Write `fn @name`, parenthesized parameters, `->`, parenthesized results,
then `effect`, optional `stage` (including `local(x, y, z)` for compute),
optional `push`, optional `depth` (§3.11) and optional `takes` (§3.7). Name parameters. Results are positional.
A number after a parameter's `ptr` says how many bytes lie behind it: `%own: ptr 777`. `%of: ptr 8 by %n` says 8 bytes for each of `%n`, a `u64` parameter below 2^32: so a view names
its length. `%q = offset %p + 0 holds 8 by %n` says the same of `%q` wherever it runs, and a number after the `ptr` that a `load` gives says it of that: `load ptr 777, %c + 8`.
In the function of a `split`, `load ptr 777 buffer 2, %c + 8` also says that what the function writes through it, and through pointers into other numbered buffers, does not overlap.
Bindings follow types. Enclose the body in braces.

Write values as `%name`, functions as `@name` and comments from `#` to newline.
Apostrophes distinguish generated names. A dot separates a module and its member.

The parser accepts arbitrary whitespace. Print one instruction per line,
two spaces per region depth and a blank line between top-level items.
Print integers in decimal and vectors as `(a, b)`. Use the shortest
fixed-point and floating-point literals recovering the exact bits.

| Text | Meaning |
|---|---|
| `%x = const T lit` | literal value (per lane); `const ptr null` is the only address |
| `%x = add %a, %b` (`sub mul div rem min max and or xor shl shr`) | [integer and fixed-point arithmetic](arithmetic.md), IEEE floating-point arithmetic. Scalars broadcast. Integer `add sub mul shl` and `unit64` `add sub` take `.wrap`. Only integer `add sub mul` take `.sat`. Without either, the result is proved to fit (§3.3). |
| `%x = mul.wide %a, %b` / `clmul %a, %b` | exact `u64×u64→u128` or `i64×i64→i128`; carryless `u64×u64→u128` (§3.5) |
| `%x = crc32 %h, %a` | CRC-32C of a `u32` state and eight bytes more, a `u64` (§3.5) |
| `%x = bits.deposit %a, %m` / `bits.extract %a, %m` | the low bits of `%a` placed at the set bits of `%m`, or the bits of `%a` under `%m` gathered low, lowest first; one `u32` or `u64` type (§3.5) |
| `%s, %o = add.carry %a, %b, %c` / `sub.borrow` | `u64` word step with `bool` carry or borrow in and out (§3.5) |
| `%x = rotl %a, %n`, `rotr %a, %n` | scalar `u32` or `u64` rotated by count of the same type modulo width |
| `%x = neg %a`, `abs`, `not` | negation, absolute value, bitwise or logical complement |
| `%x = sqrt %a` | nearest fixed-point root (prove nonnegative lanes, `PIR13`), scalar `u128` → nearest integer root capped at `i64.MAX`, or `float32` root (`GLSL.std.450 Sqrt` on GPU) |
| `%x = isqrt %a` | floor square root on scalar `u64` |
| `%x = direction %a` | [unit direction](arithmetic.md#vectors) of a `unit64` vector. Metre vectors use the same raw lanes. |
| `%x = bswap %a`, `popcount`, `lzcnt`, `tzcnt` | byte swap (`u16`, `u32`, `u64`, and CPU `u32x4` by lane) and bit counts (`u32`, `u64`) (`spec/arithmetic.md` §3) |
| `%c = eq %a, %b` (`ne lt le gt ge`) | scalar comparison returning `bool` (excluding `ptr`; SPIR-V target 1 refuses ordering on `bool`, `PIR11`) |
| `%h = hash %a, … from %s` | the [hash](arithmetic.md#3-integers) of values, one of them of an open type (§3.8), a `u64`. The `u64` seed is 0 without `from`. A version has it written out |
| `%x = select %c, %a, %b` | `%a` if scalar `bool` `%c`, else `%b` |
| `%m = lanes.eq %a, %b` | CPU, 32 bytes: every bit of a lane set where the two lanes are equal, else none |
| `%x = lanes.blend %m, %a, %b` | CPU, 32 bytes: each byte of `%a` where the top bit of that byte of `%m` is set, else that of `%b` |
| `%x = lanes.sum %a` | CPU, 32 bytes: the sums of the lanes in each eight bytes in turn, a `u64x4` |
| `%x = lanes.bits %a` | CPU, 32 bytes: the top bit of each byte, the first byte's lowest, a `u32` |
| `%x = lanes.least %a` | CPU, 32 bytes: the least lane, a `u8`, `u16` or `u32` |
| `%c = disjoint %a, %n, %b, %m` | CPU: whether the `%n` bytes at `%a` and the `%m` bytes at `%b` share none. The sizes are `u64`. Only the compiler asks this, to choose between two bodies that leave the same results |
| `%x = clamp %v, %lo, %hi` | `min(max(v, lo), hi)` per lane |
| `%x = convert T, %a` | integer widening, `fixed32 → fixed64`, `fixed64 ↔ unit64` (saturate on overflow), `snorm16 → fixed64`, saturating integer → fixed-point, numeric or `snorm16` → floating-point (including between floating-point types) |
| `%x = raw T, %a` | `fixed64` or `unit64` to `i64` or the reverse, clipping MIN only on entry to `fixed64`, by lane; or the bits of one `float32` as a `u32`, on the CPU |
| `%x = round T, %a`, `floor T, %a` | [fixed-point → integer `T`](arithmetic.md#conversions) |
| `%x = narrow T, %a`, `wrap T, %a` | `narrow` saturates `fixed64` to `fixed32` or integers to smaller or differently signed types. `wrap` reduces an integer modulo the target width. |
| `%x = shade op : T %a, …` | in `gpu` functions, of `float32` and its vectors: `sqrt sin cos atan2 pow exp fract smoothstep` by `GLSL.std.450`, in radians; `floor` and `nearest` to `i32` or `u32`, held to the last that fits, NaN to the least |
| `%v = vec TxN, %a, …` | vector from scalar lanes |
| `%x = extract %v, k` / `%w = insert %v, k, %x` | read or replace lane `k` |
| `%x = load T, %p + off` / `store %x, %p + off` / `%q = offset %p + off` | CPU memory at constant byte offset |
| `%x = push block.member : T` | load member of the entry's push block |
| `%x = computed T, %i` | read one element of type `T` starting at word `%i` (`u32`) of binding 1 |
| `%x = shown %i` | word `%i` (`u32`) of the [snapshot](frame.md#3-what-a-shader-reads) in a stage entry |
| `%r = call @f(%a) -> (T)` | function call ([GPU restrictions](frame.md#2-the-gpu-subset)) |
| `%r = if %c -> (T) { … yield %a } else { … yield %b }` | The chosen branch yields the results. Only a resultless `if` can omit `else`. For [timing](budget.md#2-the-plans-budget-section) alone, `if guessed %c` marks a data-dependent choice and `if mostly %c` a rare second branch. |
| `%r = loop %i bound N carry(%s: T = %init) -> (T) { … next %s2 while %more }` | bounded loop (§3.1) |
| `discard` | ends a fragment without a colour: alone before the `yield` of an `if` in a fragment entry that has no results and no `else` (`PIR05`) |

### 3.1 Loops

Run a bounded loop at least once. Pass the optional `u32` index from zero
and the values initialized by `carry`. Each `next` supplies new carries.
Return those values when its optional `while` is false or after N iterations.

The iteration limit `bound N` requires 1 ≤ N ≤ 2³² − 1. Adding `ends` allows N = 2³² and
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
| `%p = stack N, %u` | memory effects | the same with only the first `%u` bytes cleared (`u64`, proved at most `N`), the rest never read |
| `fault %p` | memory effects | terminates execution. `%p` points to the zero-terminated fault location, addressed by `ud1` on x86-64 |
| `%n = convert u64, %p` | memory effects | the address as a number. World code has it only from the compiler, to ask whether two buffers overlap (§3.9) |
| `%p = convert ptr, %n` | `node` | the address back |
| `%w = atomic.exchange u64, %p + off, %x`, `atomic.add`, `atomic.swap_if u64, %p + off, %e, %x` | `node` | atomic read-modify-write (§3.4) |
| `%s = split @f, %c, %n, g` | `sim`, `present` | runs the steps `0..%n` of a loop in ranges on several cores (§3.9) |
| `%r = callptr win64 [variadic] %f(%a) -> (u32)` | `node` | indirect call by convention (`puck`, `c`, `sysv`, `win64`) |

### 3.3 Proved facts

The back end trusts `%d = prove %b, lo, hi[, nonzero]`. Only the alias
`%d` gains the inclusive per-lane range and optional nonzero fact.
Write fixed-point limits as fixed-point literals and compare raw units.

The parser checks that limits fit. The verifier checks matching integer
or fixed-point types and `lo ≤ hi` (`PIR04`). The interpreter checks the
fact at execution. The verifier accepts only constants and `prove`
results for these checks (`PIR13`).

- Integer division and remainder and fixed-point division require a
  nonzero divisor. For signed integers, exclude −1 from the divisor’s
  range or prove the dividend’s lower bound exceeds `MIN`.
- Require shift counts in `[0, w − 1]` and table indices in `[0, count − 1]`.

An integer `add`, `sub`, `mul` or `shl` without `.wrap` or `.sat` claims that
the exact result fits its type. For `shl` that is `a × 2^n`, so the shift
loses neither a bit nor the sign. The back end trusts the claim, the verifier
does not check it, and the interpreter refuses a result that does not fit
(`FIX06`). An operation made from another keeps its `.wrap` unless the new one
is proved by itself.

The compiler may drop `.sat` or `.wrap` on `add`, `sub` and `mul` and
`.wrap` on `shl` when the result fits. For fixed-point products check the rounded result.
A single-word product must also fit before scaling, including the
rounding bias. Prove ranges for `neg`, `abs`, `round` and `floor` and
the order of integer and fixed-point clamp limits.

### 3.4 Words that threads share

`atomic.exchange` writes `%x`, `atomic.add` adds it modulo 2^w and `atomic.swap_if` writes it only if the old word
equals `%e`. All three return the old word, require a naturally aligned `u32` or `u64` and are sequentially
consistent (`xchg`, `lock xadd`, `lock cmpxchg` on ISA 1).

In `node` code, plain `load` and `store` of 1, 2, 4 or 8 bytes at natural alignment are atomic and preserve x86-TSO
ordering: loads are not reordered with loads, stores with stores, or stores before earlier loads, so aligned plain
stores release and aligned plain loads acquire. Only a load may pass an earlier store to a different address,
never across an atomic. The compiler keeps source order and may drop unused loads. One thread runs a world's tick,
except the ranges of a `split` (§3.9), which share no memory that one of them writes.
Lanes are the exception: four `u32` or `u64` loads of adjacent words whose values only build `u32x4` or `u64x4`
vectors, or four stores of lanes of such vectors to adjacent words, with no access between them but other such lanes,
may become one access of the four words, in no order among themselves ([Lanes](../bootstrap/Compiler/Lower/Lanes.cs)).
Code that needs such words in order uses them as something besides vector lanes.

### 3.5 Integers of 128 bits, and longer ones

Integer scalars stop at 128 bits. [Lower](../bootstrap/Compiler/Lower/WideIntegers.cs)
256-bit integers to four `u64` words, lowest first, including in memory.

Only CPU code admits `mul.wide`, `clmul`, `crc32`, `bits.deposit`,
`bits.extract`, `add.carry` and `sub.borrow`. Preserve carry as `bool`
across flag writes. Both targets support `pdep` and `pext`. Baseline
[expands them](../bootstrap/Compiler/Lower/Deposits.cs) because Zen 1 and 2
run them in microcode.

ISA 2 adds an internal `bits.table t, %a, %b, %c` on `u32x4`, `u64x4`
or 32 bytes of lanes. Each output bit selects bit `4a + 2b + c` of byte
`t` from corresponding input bits. Keep this out of module text.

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

### 3.7 What a call hands over

`takes` declares open behaviours and types. `with` supplies them in order.

```
fn @each(%count: u32) -> () effect pure takes call @each'takes'do(u32) -> () { … call @each'takes'do(%i) … }

%sum2 = call @each(%n) with call @total'block1 carried(%sum) shared(%step) -> (u32)
```

A behaviour binds a local function or forwards a caller parameter.
Append `carried` then `shared` values to its parameters. All behaviours
in one call receive the same extra values. Append the updated carried
values to both the behaviour’s results and the enclosing call’s results.

After linking, [specialization](../bootstrap/Pir/Versions.cs) threads
carried values through enclosing branches and loops. Preserve export
ordinals with empty bodies. Both forms must pass verification.

### 3.8 Types left open

`open0` names the first `takes type`, `open1` the second. Allow zero
constants, `load`, `store`, `select`, `eq`, `ne`, `hash`, calls, results and
region transfers (`PIR04`).

- A *shape* says how a type lies in memory, without its names: a scalar or vector, `[S, n]` for n elements, `{S, S}`
  for parts each at its own alignment, with `align n` where the whole needs more.
- A distance that depends on an open type is `past n of S`, over n elements, or `past part n of S`, to a part. It adds to
  the byte offset of `load`, `store` and `offset`, which take any number of them. `index %p, %i, of S` steps over elements.

After linking, [close types](../bootstrap/Pir/Closed.cs) before substituting
behaviour. Replace open values with their parts and distances with byte
counts. Types with the same shape share code.

### 3.9 Steps on several cores

`%s = split @f, %c, %n, g` partitions `0..%n` into nonempty ranges.
`g >= 1` is the grain size. The [range function](abi.md#8-a-loop-on-several-cores)
takes context, start, exclusive end and a place below 16. Concurrent ranges
have distinct places. Each runs in order and returns its first exit or end.

`%s` is the earliest exit or `%n`. All earlier steps ran. Later steps may
have run. No work remains at return. Without an earlier exit, propagate
the earliest fault to the enclosing [protected call](abi.md#9-a-fault-in-the-code-of-a-world).
See [independence and overlap](plan.md#loops-on-several-cores).

### 3.10 Byte loops

[Abreast](../bootstrap/Compiler/Lower/Abreast.cs) uses the same independence test
to run 32 iterations at a time in `u8x32` lanes on either CPU target. For a
search, the first set bit in the exit mask selects the iteration at which
the scalar loop resumes. An empty mask skips the entire block.

### 3.11 Functions that call themselves

`depth N counted` limits active counted calls in a cycle. `depth N` alone
records a proved maximum between counted calls. `calls M` bounds total
calls per outside invocation and determines the [cost](budget.md#2-the-plans-budget-section).

Remove counted calls from the graph. Each remaining cycle requires equal
declared depths (`PIR09`). GPU functions and a `split` calling its parent
cannot form cycles. Stack sizing trusts the limits. The interpreter checks
them. A counted entry initializes the counters. Recursive calls pass the
remaining depth and a pointer to the shared call count.

## 4. Effects and the verifier

Each inferred effect includes all callees’ effects, even across imports.
The interface records exported functions’ effects.

| Effect | Capabilities | Types | Memory |
|---|---|---|---|
| `pure` | computation | no floating-point types | `lookup` only |
| `sim` | memory | no floating-point types | `stack`, `lookup`, `load store offset index` on local buffers and `ptr` parameters, reads from tables |
| `floats` | floating-point operations | all | `lookup` only |
| `present` | memory and floating-point operations | all | as `sim` |
| `node` | all CPU operations | all | all |
| `gpu` | floating-point and GPU operations | `bool i32 u32 float32 float16 i64 u64 fixed64 unit64` and their vectors, scalar `i128 u128` intermediates | push blocks, `shown` and `computed` in stage entries and the blocks written in them |

Foreign externals require `node`. All code reachable from `gpu` must satisfy the GPU restrictions after inlining.

The verifier checks operand and result types and counts, including
terminators. It [rejects](../bootstrap/Pir/fixtures/refuse) cycles of calls [without a depth](#311-functions-that-call-themselves),
calls to entries or inbound functions and duplicate push names.
Functions and externals share one namespace. Tables, cells and CPU
functions share another.

## 5. GPU entries, bindings and push blocks

| Stage | Parameters | Results |
|---|---|---|
| `vertex` | `i32 @vertex_index`, `i32 @instance_index`, `T @location(n)` | one `float32x4 @position`, `T @location(n)` |
| `fragment` | `float32x4 @frag_coord`, `T @location(n)` | `T @location(n)`, at most one `float32 @frag_depth`, which must be at most `@frag_coord`'s z |
| `compute local(x, y, z)` | `u32x3 @global_id`, `@local_id`, `@group_id` | none, or `T @element(n)` for `local(64, 1, 1)` with `@global_id` and push member `work: u32` |

Every parameter and result has a binding. Builtins and nonnegative location numbers are unique per direction (`PIR10`).
Inputs and outputs may reuse a location. Compute workgroup dimensions must each be at least one.
Push blocks use [std430](layout.md#2-sizes-and-alignment). `puckc` emits the [frame push block](frame.md#3-what-a-shader-reads).

## 6. Lowering to SPIR-V

[Target 1](frame.md#2-the-gpu-subset) requires numeric entry interfaces
and push blocks with 32-bit lanes. It rejects `float16` and `bool` ordering (`PIR11`). Signed divisors must stay on one side of zero.

- Inline calls before emission. Structured selections and loops merge
  values with `OpPhi`. Implement `clamp` with max then min to avoid undefined
  behaviour for reversed limits.
- Signed remainder requires a nonnegative dividend and positive divisor.
  Use `OpUMod` on their unsigned representations. For fixed products,
  carry the [rounding bias](arithmetic.md#2-fixed-point) into the high word
  before shifting and saturating.
- Set 0 binding 0 holds read-only `shown` words. Binding 1 holds compute
  outputs. Guard `global_id.x < n` before storing an element at
  `work + global_id.x × words(T)`. `computed` uses the same layout.
- Target 1 omits `NoContraction` and float controls. Device rounding,
  contraction and subnormal handling can change presentation results.
