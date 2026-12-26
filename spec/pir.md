# PIR

[PIR](../src/compiler/pir.puck) is the intermediate representation the compiler uses
to describe a program before translating it to x86-64, [WebAssembly](../src/compiler/wasm.puck),
SPIR-V or [WGSL](../src/compiler/wgsl.puck). The targets share the representation.
Each supports a different subset of its operations and types.

## 1. Modules, functions, regions

A module groups functions with the data and external declarations they use.
A function body is a **region**. Each arm of an `if` and the body of a
`loop` are nested regions.

PIR uses **static single assignment** (SSA). Each value has one definition,
which must be visible on every path to the use. Function parameters are
available throughout the body. A nested region can use values from an enclosing
region. To make a value defined inside a branch or loop available outside it,
include it in the results of the `if` or `loop`.

Every region ends with exactly one terminator (`PIR05`).

| Region | Terminator | Where the values go |
|---|---|---|
| Function body | `return` | Back to the caller |
| Arm of an `if` | `yield` | Into the results of the `if` |
| Body of a `loop` | `next` | Into the next iteration or the results of the loop (§3.1) |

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
| `u8x32`, `u16x16`, `u32x8`, `u64x4` | 32-byte CPU vectors. Only `u64x4` is also a source type. |
| `u8x64`, `u16x32`, `u32x16`, `u64x8` | 64-byte vectors for ISA 2. Compiler passes introduce them (§3.10). |
| `boolx64`, `boolx32`, `boolx16`, `boolx8` | Masks with one Boolean per lane of the corresponding 64-byte vector |

A **lane** is one element of a vector. For example, `u32x8` holds eight
independent 32-bit unsigned integers. A **mask** identifies which lanes
participate in an operation. See §3.10 for the signed vector types and
the operations available on each [ISA](abi.md#1-the-puck-abi).

## 3. Instructions and the text form

[Steps](../src/compiler/steps.puck) lists each instruction's spelling, operands
and results. [PirText](../src/compiler/pir_text.puck) and the
[verifier](../src/compiler/verifier.puck) use the same table.

Start with `module name` without braces. Write push blocks, CPU declarations
(§3.2) and functions in that order.

- Declare a push block as `push name size N { <off> <name>: <type> ... }`.
- Start a function with `fn @name(params) -> (results) effect <eff>`.
  Name each parameter. Results are positional. Optional clauses follow in
  order, starting with `stage` (including `local` for compute), then `push`,
  `inbound`, `depth` with `calls`, and `takes`.
- Use `#` for comments. Apostrophes distinguish generated names. A dot
  separates a module from a member.
- Print one instruction per line with two spaces of indentation per region
  level and a blank line between top-level items. Print integers in decimal
  and vectors as `(a, b)`. For fixed-point and floating-point literals, use
  the shortest representation that preserves the exact bits.

Pointer parameters can specify a byte count `N` or a layout `of <shape>`.
An optional `by %n` multiplies the size by an element count.

| Example | Information available to the compiler |
|---|---|
| `%own: ptr 777` | The buffer contains 777 bytes. |
| `%of: ptr 8 by %n` | The buffer contains `8 × %n` bytes, with `%n: u64` less than 2³². |
| `%q = offset %p + 0 holds 8 by %n` | The resulting pointer has the same size information as `%of` above. |
| `load ptr 777, %c + 8` | The pointer loaded at byte offset 8 refers to 777 bytes. |
| `load ptr 777 buffer 2, %c + 8` | In a `split` body, distinct buffer numbers identify disjoint buffers. |

The reader reports malformed lines (`PIR01`), duplicate definitions
(`PIR02`) and undefined values (`PIR03`). The verifier also reports
`PIR03` if a definition fails to reach a use on every path. Arguments,
results and carried values must match the declared counts and types
(`PIR06`). Functions, externals, tables, cells and push blocks need names of their own (`PIR12`).

### Instruction reference

#### Arithmetic and conversions

Arithmetic can **broadcast** a scalar, using the same value in every lane.
Integer `add sub mul shl` and `unit64` `add sub` accept the suffix `.wrap`.
Integer `add sub mul` also accept `.sat`. See [Arithmetic](arithmetic.md) for
the numerical rules. The only literal address is `const ptr null`.

Conversions preserve lane count. The verifier accepts these pairs, subject
to the effect limits in §4.

| Instruction | From → to |
|---|---|
| `convert` | Integer → wider integer of the same signedness, or unsigned → wider signed |
| `convert` | Integer → any fixed point, `fixed32` → `fixed64`, `fixed64` ↔ `unit64`, `snorm16` → `fixed32` or `fixed64` |
| `convert` | Numeric type (including `snorm16`) → `float16` or `float32`, excluding identity conversions |
| `convert` | `ptr` ↔ `u64` (§3.2) |
| `narrow` | Integer → a smaller width or different signedness, or `fixed64` → `fixed32`. Both saturate. |
| `wrap` | Any two distinct integer types, modulo the result width |
| `round`, `floor` | Fixed point → integer |
| `raw` | `i64` ↔ `fixed64` or `unit64`, `fixed32` → `i32`, and scalar `float32` ↔ `u32`, its bits |

#### Scalar operations and vector reductions

- `eq ne lt le gt ge` compare two scalars of the same type, except `ptr`,
  and return `bool`. For vector comparisons on ISA 2, see §3.10.
- `popcount lzcnt tzcnt` take and return scalar `u32` or `u64`.
  `bswap` also accepts `u16` and, on the CPU, `u32x4`.
- `sqrt` on `u128` rounds to nearest and caps the result at `i64.MAX`.
  `isqrt` on `u64` rounds down. `direction` takes a `unit64` vector.
- `hash` and `rank` require an open operand (§3.8, `PIR04`).
- `disjoint` tests whether two byte ranges overlap. Each range consists
  of an address and a `u64` byte count. The result is true for disjoint ranges.

A **reduction** combines several lanes into one result.

| Operation | Result |
|---|---|
| `lanes.sum`, `lanes.ones` | One `u64` per eight-byte group, giving the sum of its lanes or the number of set bits. The vector is a `u64x4` or `u64x8`. |
| `lanes.bits`, `lanes.marks` | A `u32` containing the top bit of each byte or each lane, respectively. The first contributes bit 0. |
| `lanes.least` | Smallest lane |
| `lanes.and`, `lanes.or`, `lanes.xor` | Bitwise AND, OR or XOR across all lanes |

#### Lane operations

- `lanes.eq` produces all ones in equal lanes and zero elsewhere.
  `lanes.gt` interprets unsigned lanes as two's-complement integers and
  produces all ones where the first is greater. With these masks,
  `lanes.blend` selects the first data lane for all ones and the second
  for zero. Mixed bits in a mask lane fail with `PIR07`.
- `lanes.upper` multiplies corresponding 16- or 32-bit lanes and returns
  the high half of each product. The type determines signedness.
- For each `u32` or `u64` lane, `lanes.zeros` counts leading zeros and
  `lanes.roots` rounds the square root down.
- `lanes.reversed` reverses lane order in a 32-byte vector.
  `lanes.bitsturned` reverses bit order within each byte of a 64-byte vector.
- `lanes.spread` moves bit `i` of the low half of each `u64` to bit
  `2 × i` and clears the odd bits. For example, 3 becomes 5.
- `lanes.pairs` multiplies corresponding lanes and adds adjacent products.
  The vectors occupy 32 or 64 bytes. For `i16`, `i32` or `u32`, use the
  signedness of the input type and compute modulo the width of the
  double-width result. The result lanes are `u32` for 16-bit inputs and
  `u64` for 32-bit inputs. For `u8` inputs the result lanes are `u16`.
  Prove that the second operand's lanes are at most 127 and each sum is at
  most 32767 (`PIR13`). Hardware can interpret the second byte as signed
  and saturate the sum to a signed 16-bit value.

#### Reshaping and selecting data

`lanes.widened T, %v` splits the bits of `%v` (`u32x4`, `u64` or `u32`)
into equal fields, starting at the low end. The result `T` is a 32-byte
unsigned vector. Its lane count gives the number of fields. For example,
widening a `u64` to `u32x8` puts each of eight bytes in a separate lane.
The default is zero extension. `lanes.widened.signed` copies the sign bit
into the high bits instead. `lanes.narrowed T, %v` packs the low bits of
each lane back together.

`lanes.lookup %t, %i` divides the `u8x32` or `u8x64` table `%t` into
16-byte blocks. The index in each lane of `%i` selects a byte from the
corresponding block. Prove that every index is in `0..=15` (`PIR13`).
Processors differ outside that range.

`lanes.squeeze %v, %bits` packs selected lanes in their original order,
starting at lane zero. Bit `i` of the `u32` mask selects lane `i`.
Ignore excess mask bits and zero the unused result lanes.
`bytes.pack %word, %bits` does the same for a `u64`'s bytes with the low
eight mask bits. On ISA 1, [Packs](../src/compiler/packs.puck) uses four
byte packs to implement the vector operation.

#### Shaders and branches

For `shade` in `gpu` code, `sqrt sin cos exp fract` take one operand,
`atan2 pow` take two and `smoothstep` takes three. Operands and result
share one `float32` scalar or vector type. Angles use radians. `shade floor` and
`shade nearest` saturate each lane to `i32` or `u32` and map NaN to the least value.

An `if` can omit `else` only if it has no results. The hint `guessed`
marks a data-dependent branch. `mostly` marks a rare `else`.
With `apart`, the compiler places the `else` after the main function body
so the first arm can fall through. A fragment `discard` must be the only
instruction before `yield` in a resultless `if` without `else` (`PIR05`).

### 3.1 Loops

The body of a PIR loop runs at least once. In
`%r = loop %i bound N carry(%s: T = %init) -> (T) { … next %s2 while %more }`,
the optional `u32` index `%i` starts at zero. The first iteration uses
`%init` for `%s`. Each `next` supplies `%s2` as the next value of `%s`,
or as the result `%r` when the loop exits.

- With `bound N`, use `1 ≤ N ≤ 2³² − 1`. The loop exits when the optional
  `while` condition is false or after `N` iterations.
- With `bound N ends`, the limit can reach 2³². The `while` condition is
  required and must become false by iteration `N`. The interpreter checks
  this promise (`PIR07`).
- `loop unbounded` requires `node` and a `while` condition. Internally it
  uses `ends` with a zero limit.

### 3.2 CPU-only forms

Declare immutable `table` data, [cells](abi.md#7-the-data-import-cell) and
`extern` functions in that order. Tables are nonempty arrays of non-pointer
scalars. Puck imports use [binding slots](image.md#4-mapped-bindings).
Only [executables](executables.md) can import OS symbols directly.
An `inbound` convention selects a [thunk](abi.md#2-foreign-thunks).

| Instruction | Behavior |
|---|---|
| `lookup` | Read a table entry. Prove the index is in bounds (§3.3). |
| `index %p, %i, s` | Compute `%p + %i × s` modulo 2⁶⁴, with `s ≥ 1`. |
| `stack N[, %u]` | Reserve `N` bytes at 16-byte alignment. Clear the first `%u` bytes if specified, otherwise all `N` bytes. |
| `fault %p` | On x86-64, use `ud1` with a pointer to a zero-terminated location string. |

World code can convert a pointer to `u64` to check for overlap. Conversion
back to a pointer, cell and function addresses, atomics and indirect
`callptr` calls require `node`. The address of a table is also available
to `sim` and `present`, as is `split` (§3.9).

### 3.3 Proved facts

`%d = prove %b, lo, hi[, nonzero]` names `%b` with inclusive bounds for
each lane. The verifier checks types and `lo ≤ hi` (`PIR04`). It rejects
claims that contradict known bounds (`PIR13`). Only constants and `prove`
results supply bounds for the following checks.

A proof is an assertion that later passes can trust without rechecking
the surrounding branch condition. For example, in
`if y != 0 then x / y else x`, the first arm can assert that `y` is nonzero.
Replacing `y` with the constant zero makes the first arm unreachable and
contradicts the proof. [Edited.settle_claims](../src/compiler/edited.puck)
replaces such a `prove` in dead code with a constant inside the asserted
range. This keeps later passes from seeing conflicting information.

The following instructions require proofs unless their constants already
establish the necessary facts.

- Fixed-point `sqrt` needs a nonnegative operand.
- Integer and fixed-point divisors must be nonzero. For signed `div` and
  `rem`, exclude `−1` or prove the dividend exceeds `MIN`.
- Shift counts must be below the lane width and table indices below the
  entry count. Both must be nonnegative.

Unmarked integer `add`, `sub`, `mul` and `shl` assert that the result fits.
The back end trusts this assertion. The interpreter checks it (`FIX06`).
Lowering can drop `.sat` or `.wrap` when the result fits. Allow for rounding
bias when sizing fixed products before scaling.

The front end and interpreter check `neg`, `abs`, `round`, `floor` and the
order of `clamp` bounds (`FIX04` or `FIX06`).

### 3.4 Words that threads share

Use a separate word to signal another thread. A member of a struct assigned
as a whole, or a word of a 256-bit integer, can be part of an unordered
access.

**Atomics.** `atomic.exchange`, `atomic.add` and `atomic.swap_if` require a
naturally aligned `u32` or `u64`. Each returns the previous value and is
sequentially consistent. All threads must agree on one order for these
operations that respects each thread's program order.

| Operation | Change to the word | ISA 1 instruction |
|---|---|---|
| `atomic.exchange` | Replace it. | `xchg` |
| `atomic.add` | Add modulo 2ʷ for a word of `w` bits. | `lock xadd` |
| `atomic.swap_if` | Replace it only if the old value equals the expected value. | `lock cmpxchg` |

**Ordinary accesses.** In `node` code, naturally aligned plain `load` and
`store` operations of 1, 2, 4 or 8 bytes preserve x86 total store ordering
(TSO). Loads stay in order with other loads. Stores stay in order with
earlier loads and stores. Only a load can pass an earlier store to a
different address. Neither can cross an atomic operation.

**Loose accesses.** `load loose` and `store loose` access individual members
of a struct read or written as a whole, or individual words of a `u256` or
`i256`. No other thread may access those bytes during the operation.
Adjacent loose accesses can therefore execute in any order.

- [StructCopies](../src/compiler/struct_copies.puck) combines accesses.
  `gap 3` after an address means the next three bytes after the member are
  padding. A copy can include those bytes when both the read and the write
  declare the gap. A write can zero them.
- [Contents](../src/compiler/contents.puck) can reuse a known value or omit
  a write that would leave the value unchanged.
- [FourWords](../src/compiler/four_words.puck) can read the four words of
  a `u256` as one vector in a comparison loop.

**Vector exception.** [Packed.widen](../src/compiler/packed.puck) can
combine four adjacent `u32` or `u64` accesses used solely as `u32x4` or
`u64x4` lanes into one unordered vector access, even for ordinary accesses.

### 3.5 Integers of 128 bits, and longer ones

A PIR integer holds at most 128 bits. [WideIntegers](../src/compiler/checker/wides.puck)
represents `u256` and `i256` as four `u64` words, least significant first.

- `clmul`, `crc32`, `bits.deposit` and `bits.extract` work in every
  non-`gpu` effect.
- `mul.wide`, `add.carry`, `sub.borrow` and `mul.carry` work in every
  effect, including `gpu`. [Carries](../src/compiler/checker/carries.puck)
  uses the last three for single-word arithmetic with an `else` clause.
  A two-word sum or difference takes two steps. Preserve the carry `bool`
  across instructions that overwrite processor flags.

On ISA 2, `bits.deposit` and `bits.extract` use `pdep` and `pext`.
Zen 2 implements them in microcode. For ISA 1, [Deposits.lower](../src/compiler/deposits.puck)
uses ordinary operations for constant masks or a branchless loop for
dynamic masks.

On ISA 2, [Packed.tabulate](../src/compiler/packed.puck) also combines
bitwise expressions into the internal step `%x = bits.table T, t, %a, %b, %c`
(`vpternlog`). It works on `u32x4`, `u64x4` and 32-byte vectors.

### 3.6 Steps not every processor has

These steps require `node` (`PIR08`). The table lists lanes from lowest
to highest. Check CPU features before using optional instructions.

| Text | Meaning |
|---|---|
| `%x = sha256.rnds2 %hgdc, %feba, %wk` | two rounds over `(h,g,d,c)`, `(f,e,b,a)`, and schedule+const in lanes 0..1 → new `(f,e,b,a)` |
| `%x = sha256.msg1 %a, %b` | add σ0 of next word (`%b[0]` after last) |
| `%x = sha256.msg2 %a, %b` | add σ1 of `%b[2]`, `%b[3]`, then first two results |
| `%x = sha1.choose %abcd, %w` | Four rounds from the first group of 20, with state `(d,c,b,a)` and four schedule words. Lane 3 holds the first word plus `e`. Returns the new `(d,c,b,a)`. Use `sha1.parity`, `sha1.majority` and `sha1.parity.late` for the next three groups. |
| `%x = sha1.nexte %abcd, %w` | `%w` with `rotl(a, 30)` added to lane 3 |
| `%x = sha1.msg1 %a, %b` | Each word XORed with the word two positions later, continuing into `%b` |
| `%x = sha1.msg2 %a, %b` | Each word XORed with the word three positions earlier (from `%b`, then the first result), rotated left by 1 |
| `%x = aes.round %state, %key` | One FIPS 197 cipher round, with byte 0 at the low end of lane 0. `aes.last` omits MixColumns. `aes.inverse` and `aes.inverse.last` implement the corresponding rounds of the equivalent inverse cipher. |
| `%x = aes.key %w` | `SubWord` of lanes 1 and 3 in lanes 0 and 2. Lanes 1 and 3 hold the same results rotated right by 8 bits. |
| `%x = aes.inverse.mix %key` | Inverse MixColumns |
| `%x = cpuid %leaf, %subleaf` | `u32x4` in the order `(eax, ebx, ecx, edx)`. The interpreter returns zeros. |
| `keep.stores %p` | Tell the optimizer to treat all memory reachable from `%p` as read here. This preserves preceding stores even if the program never reads the data. Emits no instruction. |
| `pause` | Processor hint for a loop waiting on another thread. Has no effect in the interpreter or WebAssembly. |
| `%x = xcr0` | `u64` result of `XGETBV(0)`. Check `OSXSAVE` first. The interpreter returns zero. |
| `%t = stamp u64, %p + n, %k` | reads counter `%k`, a constant, writes it at `%p + n` and gives it (interpreter: `0`) |

Guard `sha256.*` and `sha1.*` with CPUID leaf 7, `ebx` bit 29.

On the processor, AES steps and `clmul` take the same time regardless of
the operands. The interpreter uses table lookups for AES. The interpreter
and WebAssembly use as many `clmul` iterations as there are significant bits
in the second operand. Keep secrets out of these operations on those
targets. [Aes](../src/std/crypto/aes.puck) uses a different implementation
in the browser.

| `stamp` selector | Counter | Required support |
|---|---|---|
| 0 | Time-stamp counter | `rdtsc` |
| 1, 2 | MPERF, APERF respectively | `rdpru`. Check CPUID leaf `8000_0008h`, `ebx` bit 4. |
| 3 + n | Performance counter `n`, at its own width | The system must permit the thread to read it with `rdpmc`. |

An `lfence` instruction precedes and follows each counter read. Earlier
instructions must finish before the read and later ones must wait until
it completes. A `stamp` has the same ordering relative to loads and
stores as an atomic step (§3.4).
The source language has no corresponding built-in.
[Probes](../src/compiler/probes.puck) generates these instructions for
[`puckc measure`](../src/puckc/README.md#measuring).

### 3.7 Callback arguments and captured values

```
fn @each(%count: u32) -> () effect pure takes call @each'takes'do(u32) -> () { … call @each'takes'do(%i) … }

%sum2 = call @each(%n) with call @total'block1 carried(%sum) shared(%step) -> (u32)
```

`takes` declares open parameters. A caller supplies a function (`call`)
or a type (§3.8) for each one, in order, using `with`. In the example,
`@each` knows the signature of the operation to perform for each index.
Its caller supplies `@total'block1`, a running sum and a shared step size.

1. Pass the arguments declared by the open signature, then the `carried`
   values, then the `shared` values.
2. Return the declared results followed by the updated `carried` values.
   The next invocation receives these updated values. The `shared`
   values need no return slots.

After linking, [Supplied](../src/compiler/supplied.puck) specializes each
call site and leaves an empty stub for the original export. Back ends
receive ordinary calls (`PIR04`, `PIR09`).

### 3.8 Type parameters

```
fn @swap(%of: ptr, %n: u64) -> () effect sim takes type @swap'of'T {
  %a = load open0, %of + 0
  %b = load open0, %of + 0 past 1 of open0
  …
}
call @swap(%v, %n) with type {u32, u8} carried() shared()
```

An open type such as `open0` or `open1` stands for a type the caller will
supply. The permitted operations are `const` (zero), `load`, `store`,
`select`, `hash`, `rank`, comparisons (`eq ne lt le gt ge`), calls, results
and region carries (`PIR04`).

A **shape** describes a layout using forms such as `[S, n]`, `{S, S}`
and `align n`. Use `past n of S`, `past part n of S` and
`index %p, %i, of S` for offsets that depend on that layout. For example,
the second load above starts one element after the first. The size of
that element becomes known when the caller supplies `{u32, u8}`.

Before [Supplied](../src/compiler/supplied.puck) specializes functions,
[Closed](../src/compiler/closed.puck) creates a version for each required
shape, such as `@swap'u32.u8`.

### 3.9 Steps on several cores

`%s = split @f, %c, %n, g` partitions `0..%n` into ranges of `g ≥ 1`
iterations, with a shorter final range if needed. Each invocation of
`@f: (ptr, u32, u32, u32) -> (u32)` receives the context `%c`, the
inclusive start, the exclusive end and a worker place from 0 through 15.
The body must be defined in this module. A `split` cannot participate in
a recursive call cycle (`PIR09`).

See [ABI §8](abi.md#8-parallel-loops) for execution, exit and
fault rules, and [Shares](../src/compiler/shares.puck) for loop eligibility.

### 3.10 Byte loops

**Vectorization** runs several independent loop iterations in the lanes of a
single vector. Before the compiler can do this, it needs to know how many
iterations can run together and which memory accesses might overlap.

| Preparation pass | Transformation |
|---|---|
| [Keeps](../src/compiler/keeps.puck) | Carry a repeatedly updated value through the loop and write it once on exit. A `fault` that ends the program skips this store. In `node` code, restrict this to buffers in the current stack frame, except in a `quiet` loop inlined from a function with a different effect. |
| [Limits](../src/compiler/limits.puck) | Check a `while` bound before the loop when the iteration count is known there. |
| [Drains](../src/compiler/drains.puck) | Split a loop that consumes one item per iteration at the point where the supply runs out. For example, if three items are available for five iterations, the first three can omit the empty check. |
| [Closings](../src/compiler/closings.puck) | Compute the iteration count for two indices moving toward each other. |
| [Reeled](../src/compiler/reeled.puck) | Turn a repeated operation on adjacent elements into a loop that handles one element per iteration. |

[Abreast](../src/compiler/abreast.puck) can then vectorize independent CPU
iterations. For example, one 32-byte vector holds eight `u32` elements.
The four unsigned 32-byte vector types support
`const load store add.wrap sub.wrap min max and or xor` and the applicable
`lanes.` operations from §3. The table gives the additional operations
that Abreast emits directly.

A shift count can be a constant in the range from zero to one less than
the lane width in bits. For a separate count per lane, use a vector of
the same type. ISA 1 supports per-lane counts for 32- and 64-bit unsigned
lanes and 32-bit signed lanes. ISA 2 also supports 16-bit lanes, as well
as `rotl` for 32- and 64-bit lanes.

| Vector | `add.sat sub.sat` | `mul.wrap` | `shl.wrap shr` |
|---|---|---|---|
| `u8x32` | yes | no | yes |
| `u16x16` | yes | yes | yes |
| `u32x8` | no | yes | yes |
| `u64x4` | no | no | yes |

The signed types `i8x32`, `i16x16` and `i32x8` support
`min max add.sat sub.sat`. The 16- and 32-bit lanes also support `shr`.
The `wrap` conversion between corresponding signed and unsigned types
emits no instruction. For signed 64-bit comparisons Abreast uses
`lanes.gt` because `i64x4` has no packed representation.

Ordinary `u64x4` code also permits saturating addition and subtraction.
The [x86 selector](../src/compiler/selection.puck) implements those
operations lane by lane.

#### ISA 2 vectors and masks

On ISA 2, Abreast uses 64-byte vectors and masks. These vectors support
`mul.wrap` for 2-, 4- and 8-byte lanes, `add.sat sub.sat` for 1- and
2-byte lanes, shifts for lanes of at least 2 bytes and `min max` for
every lane size. Signed lanes, including `i64x8`, support shifts,
`min max` and comparisons. As with 32-byte vectors, `wrap` changes the
signedness. Bitwise operations and `not` also accept masks.

| Step | Meaning |
|---|---|
| `%m = lt %a, %b` | Compare corresponding lanes and return a mask. |
| `%x = select %m, %a, %b` | Choose a lane from `%a` for true and from `%b` for false. |
| `%m = lanes.first boolx16, %n` | Select the first `%n` lanes. The `u32` count must be at most the lane count (`PIR07`). |
| `%w = lanes.which %m` | Return the mask as a `u64`, with lane zero in the lowest bit. |
| `%s = lanes.total %a` | Sum a `u64x8` modulo 2⁶⁴. |
| `%x = lanes.pack %a, %m` | Pack the selected lanes in order and zero the remaining lanes. |
| `%x = load.lanes u32x16, %p + n, %m` | Read only selected lanes. Other lanes return zero and need no backing memory. |
| `store.lanes %x, %p + n, %m` | Write only selected lanes. |

For example, a final block with three elements left can use a mask
selecting lanes 0 through 2. The load can end at the last accessible
byte of the buffer without reading the next 13 elements.

Simulation must produce the same bits as sequential execution on both
targets, including bytes that source code never inspects.
[LaneTrials](../src/compiler/lane_trials.puck) compares the original and
transformed loops in the interpreter.

### 3.11 Recursive functions

A call cycle can involve one recursive function or several functions that
call one another. Its **depth** counts calls that have started and have
yet to return. Its total call count includes calls that have returned.

For example, `fn @f(…) -> (…) effect sim depth 200 counted calls 4097 { … }`
can have up to 200 counted calls open at once and make up to 4097 calls
per external entry into the cycle.

| Clause | Limit |
|---|---|
| `depth N counted` | Runtime limit on open calls across counted members of the cycle |
| `depth N` | Statically proved limit on open calls between counted calls |
| `calls M` | Total cycle calls per external entry. Used to estimate [longest execution time](budget.md#2-the-plans-budget-section). |

Cycle members must declare matching depth limits (`PIR09`). The verifier
checks both `depth` and `calls` among the counted members, then checks
cycles remaining after removing calls into counted functions.
The `gpu` effect forbids cycles (`PIR11`).
The [linker](../src/compiler/linker.puck) uses the limits to size the
stack. The interpreter enforces them.

## 4. Effects and the verifier

An **effect** specifies which operations a function can use. Calling
another function also requires permission for that function's effects.
This rule applies transitively across imports, so interfaces record
effects. Target restrictions still apply to the types listed here.

| Effect | Capabilities | Types | Memory |
|---|---|---|---|
| `pure` | computation | no floats | `lookup` only |
| `sim` | memory | no floats | `stack`, `lookup`, `load/store/offset/index` on locals/`ptr` params, table reads |
| `floats` | floats | all | `lookup` only |
| `present` | memory + floats | all | as `sim` |
| `node` | all CPU ops | all | all |
| `gpu` | float + GPU ops | `bool i32 u32 float32 float16 i64 u64 fixed64 unit64` + vectors, scalar `i128/u128` intermediates | push blocks, `shown`/`computed` in entries and inlined callees that declare `push` |

Foreign externals require `node`. The verifier checks types, value counts,
region terminators and call cycles. It forbids calls to stage entries or
`inbound` functions. Push block names must be unique. Functions and
externals share one namespace. Tables, cells and CPU functions share
another.

## 5. GPU entries, bindings and push blocks

A stage entry uses effect `gpu`. A binding connects each parameter and
result to a built-in GPU value, a numbered stage location or a compute
output. The table lists the available bindings. Every parameter and
result needs a binding.

| Stage | Parameters | Results |
|---|---|---|
| `vertex` | `i32 @vertex_index`, `i32 @instance_index`, `T @location(n)` | one `float32x4 @position`, `T @location(n)` |
| `fragment` | `float32x4 @frag_coord`, `T @location(n)` | `T @location(n)`, optional `float32 @frag_depth` (authoring/Vulkan rule: `≤ @frag_coord.z`, not checked by [Verifier](../src/compiler/verifier.puck)) |
| `compute local(x, y, z)` | `u32x3 @global_id`, `@local_id`, `@group_id` | none, or `T @element(n)` (`1 ≤ n ≤ 65535 × 64`, `local(64, 1, 1)`, `@global_id`, push `work: u32`) |

Bindings must be unique within each direction (`PIR10`). Locations are
nonnegative. An input and an output can both use location 0. Only compute
entries specify a local workgroup size, and all three dimensions must be
positive. Push blocks follow [std430](layout.md#2-sizes-and-alignment).
See the [frame push block](frame.md#3-what-a-shader-reads) for field meanings.

## 6. Lowering to SPIR-V

[Target 1](frame.md#2-the-gpu-subset) permits only numeric 32-bit types
at stage interfaces and in push blocks. It rejects `float16` and ordered
comparisons on `bool` (`PIR11`). A non-floating-point divisor must be
a proved constant, proved positive or proved less than −1.

- Signed `rem` is refused (`PIR11`) if operands may be negative (unreliable on NVIDIA).
- To avoid an undefined intermediate result, `clamp` emits `max` followed
  by `min`.
- Floating-point `ne` emits `OpFUnordNotEqual`.
- The compiler inlines every function call.

### Storage buffers

- [Compute output](../src/compiler/shaders.puck) at `@element(n)` starts at
  word `work + global_id.x × words(T)` in set 0 binding 1. Guard the kernel
  with `global_id.x < n`. A later `computed T, %i` reads at word `%i` of
  that buffer. [Shader code](../src/compiler/shader_code.puck) uses the
  source pass's offset and the requested index.
- `shown` reads a `NonWritable` `u32[]` `StorageBuffer` at set 0 binding 0.

### Floating-point accuracy

Device rounding applies to addition, subtraction, multiplication and
integer-to-float conversion. For a divisor `d` with
`2^-126 ≤ |d| ≤ 2^126`, division is accurate to within 2.5 units in
the last place (ulp). An ulp measures the spacing of representable
values at the result's magnitude.

Negation, absolute value, minimum, maximum and comparisons are exact.
The device may flush subnormal values to zero. Infinity and NaN results
are unspecified. Without `NoContraction`, devices may fuse or reassociate
operations.
