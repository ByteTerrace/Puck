# PIR

[PIR](../src/compiler/pir.puck) is the structured SSA form shared by x86-64, WebAssembly, SPIR-V and WGSL.
[Steps](../src/compiler/steps.puck) defines the spelling, operands and result
of each instruction in [Pir](../src/compiler/pir.puck). [PirText](../src/compiler/pir_text.puck)
and the [verifier](../src/compiler/verifier.puck) share that table.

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
| `u8x32`, `u16x16`, `u32x8`, `u64x4` | 32-byte CPU vectors. Only `u64x4` is also a source type. |
| `u8x64`, `u16x32`, `u32x16`, `u64x8` | 64-byte vectors of ISA 2, which only passes make (§3.10) |
| `boolx64`, `boolx32`, `boolx16`, `boolx8` | masks: a truth value for each lane of one of these |

## 3. Instructions and the text form

Write `module name` without braces, then push blocks, CPU items (§3.2)
and functions. A push block has the form `push name size N { <off> <name>: <type> ... }`.
A function starts with `fn @name(params) -> (results) effect <eff>`.
Optional clauses follow in order, `stage` (with `local` for compute),
`push`, `inbound`, `discrete`, `depth` with `calls`, and `takes`.

A `discrete` function stays a function of its own: no pass puts its steps in the place of a call of it, so each call of
it is a call on every back end. No pass rests it on what its calls hand over. A pass is free inside of it otherwise. A shader stage cannot be one (`PIR09`).

Pointer parameters may carry `N` or `of <shape>`, optionally followed by `by %n`. Name parameters; results are positional.
A whole number of up to 64 bits may say what it is [at most](#functions-that-rest-on-what-they-say-of-their-parameters) (`PIR10`).

- `%own: ptr 777` gives known backing bytes; `%of: ptr 8 by %n` gives `8 × %n` bytes (`%n: u64 < 2^32`). `%q = offset %p + 0 holds 8 by %n` and `load ptr 777, %c + 8` propagate sizes. In `split` bodies, `load ptr 777 buffer 2, %c + 8` marks disjoint numbered buffers.
- Comments start with `#`; apostrophes distinguish generated names; dots separate module and member.
- Print one instruction per line, 2 spaces per region depth, blank line between top-level items, decimal integers, `(a, b)` vectors, and shortest exact-bit fixed/float literals.

See [arithmetic](arithmetic.md) for numeric results.
Scalars can broadcast in arithmetic. Integer `add sub mul shl` and `unit64`
`add sub` accept `.wrap`. Integer `add sub mul` also accept `.sat`.
Only `const ptr null` denotes a literal address.

Reading the text refuses a malformed line (`PIR01`), a name that stands twice (`PIR02`) and a value that nothing
defines (`PIR03`). The verifier refuses the last too, for a value that is not defined on every way to its use. Arguments,
results and carried values must match what is declared in number and type (`PIR06`). Functions, externals, tables, cells
and push blocks need names of their own (`PIR12`).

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

- `eq ne lt le gt ge` take two scalars of the same type except `ptr`
  and return `bool`.
- `popcount lzcnt tzcnt` take and return scalar `u32` or `u64`.
  `bswap` also accepts `u16` and, on the CPU, `u32x4`.
- `sqrt` on `u128` rounds to nearest and caps at `i64.MAX`. `isqrt` on
  `u64` rounds down. `direction` takes a `unit64` vector.
- `hash` and `rank` require an open operand (`PIR04`).
- `lanes.eq` gives all ones for equal lanes and zero otherwise. It and `lanes.or` take a `u32x4` too. Two vectors
  are compared as a whole by `lanes.or` of their `xor`, or of their `lanes.eq`, and one comparison with 0.
  `lanes.blend` selects the first data lane for all ones and the second
  for zero. Mixed mask bits fail with `PIR07`. `lanes.sum` sums each
  eight-byte group into `u64x4` or `u64x8`, and `lanes.ones` counts the set bits of each. `lanes.bits` packs the top bit of each
  byte into `u32`. `lanes.marks` packs the top bit of each lane. `lanes.least` returns the smallest lane,
  and `lanes.and`, `lanes.or` and `lanes.xor` return what all lanes give together, with a sign or without.
- `lanes.upper` gives the upper half of the product of each two lanes of 16 or 32 bits, by the sign of their type.
- `lanes.zeros` counts the zero bits from the top of each `u32` or `u64`.
- `lanes.roots` gives the square root of each `u32` or `u64`, rounded down.
- `lanes.reversed` puts the lanes of 32 bytes in the order from the last to the first, and `lanes.bitsturned` the bits of
  each byte of 64.
- `lanes.widened T, %v` takes whole numbers that lie side by side from the lowest bits of `%v` on, a `u32x4`, a `u64` or a `u32`,
  and gives each in a lane of `T`, a vector of 32 bytes without a sign. `T` has as many lanes as `%v` has numbers, so the two types say
  how wide these are. `lanes.widened.signed` fills the lane with their sign. `lanes.narrowed T, %v` goes the other way
  and keeps the low bits of each lane.
- `lanes.spread` puts a zero behind each bit of the lower half of
  each `u64`, over its upper half.
- `lanes.lookup %t, %i` takes each byte from the 16 bytes of the `u8x32` or `u8x64` `%t` on its own side, by the lane of `%i`, which has to be
  proved within `0..=15` (`PIR13`). Processors give different bytes outside of that.
- `lanes.squeeze %v, %bits` puts the lanes of `%v` whose bits the `u32` has side by side from the lowest on, and zeros behind. Bits past the
  lanes say nothing. `bytes.pack %word, %bits` does so with the bytes of a `u64` by the low eight bits.
  On ISA 1, which has no instruction for the former, the choosing of instructions
  ([isellanes](../src/compiler/native/isellanes.puck)) writes it with a shuffle and no branch on the bits.
- `lanes.gt` reads unsigned lanes as two's complement and gives all ones where the first is greater.
  `lanes.pairs` takes vectors of 32 or 64 bytes of `i16`, `i32` or `u32`, multiplies by lane with
  the sign of the type and adds neighbouring products, modulo twice the width: `u32` lanes for 16 bits and `u64` for 32.
  Of `u8` it gives `u16` lanes. There the second vector has to be proved at most 127 and each sum at most 32767 (`PIR13`),
  since processors read the second with a sign and hold the sum to the ends of a signed lane.
- `disjoint` tests byte ranges given as two address and `u64` size pairs.
- For `shade` in `gpu` code, `sqrt sin cos exp fract` take one operand,
  `atan2 pow` take two and `smoothstep` takes three. Operands and result share one
  `float32` scalar or vector type. Angles use radians. `shade floor` and
  `shade nearest` saturate each lane to `i32` or `u32` and map NaN to the least value. The upper end is the greatest
  `float32` that fits, 2147483520 or 4294967040.
- `if` may omit `else` only without results. `guessed` marks a
  data-dependent branch and `mostly` a rare `else`. With `apart` the `else` stands behind
  the function, so that the first side needs no jump. A fragment `discard`
  stands alone before `yield` in a resultless `if` without `else` (`PIR05`).

### 3.1 Loops

`%r = loop %i bound N carry(%s: T = %init) -> (T) { … next %s2 while %more }`
runs at least once. The optional `u32` index starts at zero. Return the
carried values when `while` is false or after `N` iterations.

`bound N` allows `1..=2³² − 1`. With `ends`, `N` may reach 2³² and `while`
must exit by iteration `N` (interpreter check `PIR07`). `loop unbounded`
requires `node`.

### 3.2 CPU-only forms

Declare immutable `table` data, [cells](abi.md#7-the-data-import-cell) and
`extern` functions in that order. Puck imports use [binding slots](image.md#4-mapped-bindings).
Only [executables](executables.md) can import OS symbols directly. An
`inbound` convention selects a [thunk](abi.md#2-foreign-thunks).

`lookup` reads a proved table index. `index %p, %i, s` computes
`%p + %i × s` modulo 2⁶⁴ with `s ≥ 1`. `stack N[, %u]` reserves `N` bytes
at 16-byte alignment and clears all or the first `%u` bytes. `fault %p`
uses `ud1` with zero-terminated words that say where the program stops and why.

World code converts pointers to `u64` for overlap checks. Conversion back,
cell and function addresses, atomics and indirect `callptr` calls require
`node`. `split` is available to `sim` and `present` (§3.9).

### 3.3 Proved facts

`%d = prove %b, lo, hi[, nonzero]` names `%b` with inclusive bounds for
each lane. The verifier checks types and `lo ≤ hi` (`PIR04`). It rejects
claims that contradict known bounds (`PIR13`). Only constants and `prove`
results supply bounds for the following checks.

`%d = prove %b, lo, hi at most %c less 1` says too that `%b` and 1 more are at most `%c`; without `less`, that `%b` is.
Both are whole numbers of up to 64 bits (`PIR04`). It is a claim of the checker as the bounds are. The interpreter
holds it to both.

A pass that puts a constant or a narrower value in the place of an operand can
leave such a claim in an arm that is dead there, as `y` = 0 does in
`if y != 0 then x / y else x`. Later passes trust claims without looking at the
condition, so the claim is **settled**: a number that it allows takes the place of what it claims, the least one, or 1
for a claim of nonzero whose lower bound is zero. Four settle, and nobody else:

| Who | Where it finds the claim broken |
|---|---|
| `fold` | A walk of the passes comes to a constant that breaks it, of any width and in every lane, or to a range that shares no number with it ([Folds](../src/compiler/passes/folds.puck), [Pourings](../src/compiler/passes/pourings.puck)). |
| `lowering` | A copy of code that is written for one of its ways, such as what stands behind a `match` ([Lowering](../src/compiler/steps/lowering.puck)). |
| `swap` | The right side of a line with `=>` that was put where the left one stood ([Swaps](../src/compiler/passes/swaps.puck)). |
| `weighing` | A side of such a line in the copy that only its price is asked of ([Weighed](../src/compiler/prices/weighed.puck)). No code of that copy runs, so none of what is below holds or lists it. |

A claim that is wrong would be settled in the same way, and live code would go with it. So settling is one function
([Settlements](../src/compiler/settlements.puck)) that records the function, the claim, the number, the `mark` of the
step and who settled, in the module. Where code is made the record is told and held:

- `puckc ask --steps` lists those of the functions that it shows, and `puckc check --settled` those of all that the check
  made code of, a line `settled: <function> <file>:<line> <claim> over <number> by <who>` each. `check`, `link`, `build`,
  `compose` and `run` say how many there are.
- A [landing](../src/puckc/README.md#landing) keeps the list of the compiler, of each program and of each world, and a
  new one is wrong until somebody says why its side is dead.
- A run of the steps as they are written stops at a claim that does not hold. Tests run them in the interpreter before
  any pass. Where lowering settled a claim, those steps have the number already.
- **The checked way of making code** ([Arming](../src/compiler/arming.puck)) keeps a `fault` on a settled side, with the
  words `a claim of the checker did not hold at <file>:<line>`, instead of dropping it. `puckc check` makes what it runs
  this way and `puckc run --checked` a world. The code that ships keeps nothing of the side.

- Fixed-point `sqrt` needs a nonnegative operand.
- Integer and fixed-point divisors must be nonzero. For signed `div` and
  `rem`, exclude `−1` or prove the dividend exceeds `MIN`.
- Shift counts must be below the lane width and table indices below the
  entry count. Both must be nonnegative.

Unmarked integer `add`, `sub`, `mul` and `shl` assert that the result fits.
The back end trusts this assertion. The interpreter checks it.
Lowering can drop `.sat` or `.wrap` when the result fits. Allow for rounding
bias when sizing fixed products before scaling.

The front end and interpreter check `neg`, `abs`, `round`, `floor` and the
order of `clamp` bounds.

#### Functions that rest on what they say of their parameters

```
fn @same(%a: ptr 1 by %n, %n: u64 at most %m, %b: ptr 1 by %m, %m: u64 at most %n) -> (bool) effect sim { … }
fn @nth(%i: u32 at most %n less 1, %n: u32) -> (u32) effect pure { … }
fn @first(%a: ptr 1 by %n, %n: u64 in 200 to 4294967295) -> (u32) effect sim { … }
```

A parameter may be at most one or two others (`at most %m and %k less 1`), and two that are at most each other are
equal. The checker writes it for what a [`where`](lang.md#facts) says of two parameters, a length among them. `in 200 to
4294967295` says between which numbers one lies: what the `where` says of it beside a number, and its type. The passes
start with all that as they do with a `prove`: so a loop over `%n` numbers of both rows of `@same` reads 32 bytes of each
at once, and a loop over the first 200 of `@first` does.

A check that a `where` makes needless goes, and what was known behind it stays: code with `where length(a) >= 200` is no
worse than the same with `if length(a) < 200 { return … }` in front.

The function may rest on it because **the verifier asks each call for it** (`PIR14`). For what is asked, it takes

- numbers, and the bounds of types, of `prove` and of the caller's own parameters: they lie in the range that is asked,
  or the highest of one is no more than the lowest of the other,
- a `prove` of the lower argument that names the higher one,
- the same value twice, or
- what the caller's own parameters say.

Of two that are said it joins no others: `%a` at most `%b`, and `%b` at most `%c`, is not that `%a` is at most `%c`, but
`%a` at most `%b`, whose highest is 9, is at most 9. Whoever calls says what was found, with a `prove`. A pass that moves
a call or its arguments keeps that `prove`. A call of a function in another module is asked when the two come together.

It asks for the bytes behind a pointer too (`ptr 1 by %n`): the passes read ahead by them. For these it takes

- a buffer of the frame, a table, a parameter, a loaded pointer or an `offset` that says how many there are, less what
  `offset` and `index` go past the beginning, by the highest number that is known of an index,
- the same number for each that the caller has, if no more of them go along,
- both sides of an `if` or a `select` that show it, each for the number that this side gives, or
- a number of none.

For all else the checker puts `offset %p + 0 holds 1 by %n` in front of the call, from the type that the source gives the
argument ([Claiming](../src/compiler/steps/claiming.puck)). Where that has a type left open it reads
`holds of {open0, u32}`, and the call is asked for it only once the size is known.

Where no caller can be asked:

| Who calls | What stands in the place of a proof |
|---|---|
| a host or a page | nothing: no verifier looks there. A function that an image gives out trusts whoever calls it for what it says of its parameters, as it does for the bytes behind its pointers. The entry of a program takes one address, of which it says nothing |
| foreign code, a pointer to the function, a test | the checker takes no function with a `where`, and the verifier refuses the address of one (`PIR14`). The bytes behind its pointers the function claims itself, where it begins |
| another module, for the `State` of the owner | it does not know the size: the function claims that itself |
| the cores of a `split`, a filler, a stage of a shader, an `inbound` function | the verifier refuses one (`PIR14`) |

**A root trusts whoever calls it.** What a function that an image gives out says of its parameters becomes a `prove` where
its code begins, and nothing is compared at that door. The bytes behind its pointers could not be: a host gives what the
types say. So a host that calls it with a number outside of its type, or against its `where`, may have it read outside of
its memory. One that has numbers from outside asks them itself, or calls a function whose types allow all of them.

Callers that the compiler makes say what the function that they call says: the loops of `puckc measure` with a `prove`.
These give what a `workload` gave, whose call was proved.

What is not carried: a sum of parameters or a multiple, a lane, a third thing that one parameter is at most, a number of
more than 64 bits or with a fixed or floating point, a parameter of an open type, a distance outside of `i32`, that a
number is not one in the middle of its range, a struct's own `where`, the range of its members by their types, and what
a `where` says of `result`. The checker alone knows those, and says of a value what a step needs with a `prove` there. Two functions that differ in what they
rest on are not the same code: `Merged` and what is kept of a function take it as part of the parameter.

### 3.4 Words that threads share

`atomic.exchange`, `atomic.add` (mod `2^w`), `atomic.and`, `atomic.or`, `atomic.xor` and `atomic.swap_if` require naturally aligned `u32`/`u64`, and return the old value (`xchg`, `lock xadd`, `lock cmpxchg` on x86-64).
The three on bits are a `lock and`, `lock or` or `lock xor` where nothing reads the old value. No instruction of x86-64 gives it, so where something does they are a `lock cmpxchg` that begins anew if another thread wrote the word in between. In WebAssembly they are the `atomic.rmw.and`, `or` and `xor` of their width.
Aligned 1/2/4/8-byte plain `load`/`store` are never torn, and have no order for another thread, also where a processor would keep one: two stores can be seen in either order, and two loads can be done in either order. A pass may count on that.

An atomic step is a `load.acquire` and a `store.release` in one, and all atomic steps have one order that every thread sees. A `load.acquire` behind one, in the same thread, comes after it in that order too. A plain load behind one may be done before other threads see what the step wrote. A `swap_if` that finds another value writes nothing and is a `load.acquire` and no more.
So a thread that writes one word and then looks at another, against one that does the same the other way round, writes with an atomic step and looks with `load.acquire` or another atomic step, on both sides. x86-64 keeps more, since each `lock` is a full barrier there. WebAssembly does not, whose plain accesses have no order around an atomic one, nor ARM64, where a plain load can pass the store of an exclusive pair. No program and no back end may count on more than what stands here.

Two more steps read and write a naturally aligned `u8`, `u16`, `u32` or `u64` and say which order counts:

| Step | Promise |
|---|---|
| `%x = load.acquire u32, %p + n` | Every later load and store of the thread comes after it. If it reads what a `store.release` or an atomic step wrote, the thread sees all that the writer stored before that. |
| `store.release %p + n, %x` | Every earlier load and store of the thread comes before it. No load behind it is promised to come after it, a `load.acquire` neither: a store that has to come before a load behind it is an atomic step. |

They are `node` only and stand among loads and stores as an atomic step does: no pass moves a load or a store across
one, leaves out a store in front of one, or takes what was read in front of one for what is read behind it. On x86-64
both are a `mov`, whose loads and stores keep this order by themselves (Intel SDM 3A §11.2.2), in WebAssembly
`atomic.load` and `atomic.store`, and the interpreter, which runs one thread, takes them as a load and a store.

`load loose` and `store loose` read and write the members of a struct that is read or written whole, or the words of a `u256` or `i256`. No other thread
has to do with those bytes meanwhile, so loose steps beside each other have no order, and [`StructCopies`](../src/compiler/struct_copies.puck) joins them,
and [`Rewriting`](../src/compiler/passes/rewriting.puck) leaves out those that find or leave what is known to be there.
[FourWords](../src/compiler/native/fourwords.puck) reads the four words of a `u256` as one vector where a loop compares
two such numbers that both lie in rows.
Signal between threads by a word of its own, never by a member of a struct that is assigned whole or by a number of 256 bits.
`gap 3` behind the address says that no member has the next three bytes. A copy may take them along where the read and the
write both say so, and a write may put zeros there.
Exception: [Sidewise](../src/compiler/native/sidewise.puck) joins four loads of `u32` or `u64` that lie side by side and only fill the lanes of one `u32x4` or `u64x4` into one load, and four stores of the lanes of one such vector into one store. The lanes of that access have no order among them.

### 3.5 Integers of 128 bits, and longer ones

Values max at 128 bits; `u256`/`i256` lower to four `u64` words low-first ([LongNumbers](../src/compiler/steps/longnumbers.puck)).
`clmul`, `crc32`, `bits.deposit`, and `bits.extract` work in every non-`gpu` effect. `mul.wide`, `add.carry`, `sub.borrow`, and `mul.carry` work in every effect, `gpu` included.
The checker makes a sum, a difference or a product of one word with an `else` of the last three ([Asked](../src/compiler/steps/asked.puck)), and a sum or a difference of two words of two steps.
On ISA 2, `bits.deposit` and `bits.extract` are `pdep` and `pext`. ISA 1 (Zen 2, where these are microcode) and ARM64 get
other instructions ([Deposits](../src/compiler/native/deposits.puck)). A mask that is a constant becomes the shortest of
several [plans](../src/compiler/native/bitplans.puck) of shifts, masks and a product, by which bits the operand can have and
which bits of the result are read. Any other mask becomes a loop with one turn for each set bit and no branch in it.
`bytes.pack`, `lanes.squeeze` and `lanes.spread` keep to this too, and take the same time for all numbers. The encoder refuses
`pdep` and `pext` in code for ISA 1.
On ISA 2 [IselLanes](../src/compiler/native/isellanes.puck) gathers steps of bits on vectors into tables of three
(`vpternlog`). `%x = bits.table T, t, %a, %b, %c` is such a table in PIR, over `u32x4`/`u64x4`/32B vectors. Preserve carry `bool` across flag-clobbering ops.

### 3.6 Steps not every processor has

`node` only (`PIR08`), lanes lowest first:

| Text | Meaning |
|---|---|
| `%x = sha256.rnds2 %hgdc, %feba, %wk` | two rounds over `(h,g,d,c)`, `(f,e,b,a)`, and schedule+const in lanes 0..1 → new `(f,e,b,a)` |
| `%x = sha256.msg1 %a, %b` | add σ0 of next word (`%b[0]` after last) |
| `%x = sha256.msg2 %a, %b` | add σ1 of `%b[2]`, `%b[3]`, then first two results |
| `%x = sha1.choose %abcd, %w` | four rounds of the first 20 over `(d,c,b,a)`, with four schedule words, the first in lane 3 with `e` added → new `(d,c,b,a)`. `sha1.parity`, `sha1.majority` and `sha1.parity.late` do the same for each 20 behind them |
| `%x = sha1.nexte %abcd, %w` | `%w` with `rotl(a, 30)` added to lane 3 |
| `%x = sha1.msg1 %a, %b` | each word xor the one two words behind it (`%b` after last) |
| `%x = sha1.msg2 %a, %b` | each word xor the one three words before it (`%b`, then first result), `rotl` 1 |
| `%x = aes.round %state, %key` | a round of the FIPS 197 cipher, byte 0 lowest in lane 0; `aes.last` leaves out the columns, `aes.inverse` and `aes.inverse.last` are those of the equivalent inverse cipher |
| `%x = aes.key %w` | `SubWord` of lanes 1 and 3 in lanes 0 and 2, and the same `rotr` 8 in lanes 1 and 3 |
| `%x = aes.inverse.mix %key` | inverse of the mixing of columns |
| `%x = cpuid %leaf, %subleaf` | `u32x4` `(eax, ebx, ecx, edx)` (interpreter: zeros) |
| `keep.stores %p` | nothing: counts as a reader of all that can be reached from `%p`, so no store in front of it is left out, though nobody reads what it wrote. It takes no instruction |
| `erase %p, %n` | zeros over the `%n` bytes at `%p` (`u64`). No pass leaves it out or moves a read of those bytes behind it. The back end calls a routine for it |
| `%y = reveal %x` | `%x`, as a value that is no [secret](secrets.md). It stays a call of a routine in the machine code, and is never folded away |
| `pause` | nothing: a little time passes, for loops that wait for another thread (interpreter, WebAssembly: no time) |
| `%x = xcr0` | `u64` `XGETBV(0)` (check `OSXSAVE` first; interpreter: `0`) |
| `%t = stamp u64, %p + n, %k` | reads counter `%k`, a constant, writes it at `%p + n` and gives it (interpreter: `0`) |

Guard `sha256.*` and `sha1.*` with CPUID leaf 7, `ebx` bit 29.

The processor takes the same time for each step of AES and for `clmul`, whatever the numbers are. The interpreter looks
bytes up in tables for the steps of AES, and both it and WebAssembly turn as often for a `clmul` as its second number has
bits. So give no secret to these steps there: [Aes](../src/std/crypto/aes.puck) goes another way on a page.

Counter 0 of `stamp` is the time-stamp counter. Counters 1 and 2 are MPERF and APERF, which `rdpru` reads:
guard them with CPUID leaf 8000_0008h, `ebx` bit 4. Counter 3 + n is what `rdpmc` reads as counter n, in as many bits
as that has: the system has to let the thread read it. Each read stands between two `lfence`, so that nothing
before it is under way and nothing behind it has begun. A `stamp` has its place among loads and stores as an
atomic step has (§3.4). The built-ins `time_stamp()` and `core_cycles()` give the counters 0 and 2, with a word of the
frame as their place. The others have no built-in: [Probing](../src/compiler/whole/probing.puck) writes them for
[`puckc measure`](../src/puckc/README.md#measuring).

### 3.7 What a call hands over

```
fn @each(%count: u32) -> () effect pure takes call @each'takes'do(u32) -> () { … call @each'takes'do(%i) … }

%sum2 = call @each(%n) with call @total'block1 carried(%sum) shared(%step) -> (u32)
```

`takes` declares open `call` or `type` (§3.8) params filled in order by `with`. Supplied functions take open params, `carried`, then `shared`, returning open results then updated `carried`.
The steps that the compiler makes of a program have none of this. [Versions](../src/compiler/steps/versions.puck) makes a block that a call hands over into a function, and a version of the called function that calls it by its name, so back ends see only plain calls (`PIR04`, `PIR09`).

A parameter and a result say whether they are [secrets](secrets.md), and an address says how secrets lie behind it,
by a shape whose leaves are `secret` or not. A buffer of the frame says the same of its bytes:

```
fn @fold(%key: ptr 36 hides {u32, [secret u32, 8]}, %salt: secret u64) -> (secret u32) effect sim { … }

%own = stack 64 hides [secret u8, 64]
```

An `extern` of another module says the same of the function there, as the interface of that module has it. Its
parameters have no names, so `by` counts them from 0:

```
extern @Sums.mix puck "Sums" "mix" (ptr 32 hides [secret u8, 32], ptr 1 hides secret u8 read by 2, u64) -> () effect sim
```

Nothing else in the steps says what is a secret: [Secrecy](../src/compiler/secrecy.puck) follows it from these marks
through the steps as they are, behind each pass. So a function that takes or gives a secret stays a call
([Polishing](../src/compiler/passes/polishing.puck)) and keeps its parameters as they are ([Blocks](../src/compiler/blocks.puck)),
and its key in the store of kept code has the marks.

### 3.8 Types left open

```
fn @swap(%of: ptr, %n: u64) -> () effect sim takes type @swap'of'T {
  %a = load open0, %of + 0
  %b = load open0, %of + 0 past 1 of open0
  …
}
call @swap(%v, %n) with type {u32, u8} carried() shared()
```

`open0`/`open1` values support `const` (zero), `load`, `store`, `select`, `hash`, `rank`, all `Compare` ops (`eq ne lt le gt ge`), calls, results, and region carries (`PIR04`).
Shapes encode layout (`[S, n]`, `{S, S}`, `align n`); offsets use `past n of S`, `past part n of S`, and `index %p, %i, of S`.
No code of a program leaves one open: [Versions](../src/compiler/steps/versions.puck) makes a version of the function for the types of each call, and [Filling](../src/compiler/steps/filling.puck) puts these into its core before its steps are written.

A number that is left open is one of these too, and a shape of its own kind:

```
fn @add(%of: ptr, %number: u32) -> (bool) effect sim takes number @add'of'N from 1 to 4096 {
  %n = amount of open0
  …
}
call @add(%s, %k) with type $256
```

`$64` is a known number, and `<div open0 $64>` one that `add sub mul div rem min max` makes of two others. It stands for
the count of an array (`[u64, 512 as <div <add open0 $63> $64>]`, with the most behind the comma) and for the exact size
of a `stack`, whose own number is the most then. `amount of` is the number as a `u64`, and a constant in a version that is
made for the number.

### 3.9 Steps on several cores

`%s = split @f, %c, %n, g` runs `0..%n` across cores via `@f: (ptr, u32, u32, u32) -> (u32)` (`context, from, to, place 0..15`) in ranges of `g ≥ 1` steps, and shorter ones at the end.
See [ABI §8](abi.md#8-a-loop-on-several-cores) for execution, exit, and fault rules, [Shares](../src/compiler/passes/shares.puck)
for loop eligibility, and [FreeTurns](../src/compiler/passes/freeturns.puck) for how the turns of a loop are shown to be free of each other.

### 3.10 Byte loops

The walk over a function ([Rewriting](../src/compiler/passes/rewriting.puck)) has a loop hand on from turn to turn what
lies at an address that a turn reads or writes before anything can end it, and that no other write of the loop reaches.
One load stands in front of the loop, and no turn loads the place. Every store stays where it was, so a `fault` in the
loop leaves in memory what the turns before it stored, and what reads the place by another address finds it.
The question whether a turn is one too many (`while .. bound`) may stand in front of that read: it is no in the first
turn. A function in which a loop came to hand a place on is walked once more, since the place is then a number that
goes round. Of such a number the walk says that it is never 0 if it is not in front of the loop and the loop's own
question lets only what is not 0 go round: a loop that takes one while some is left asks no turn whether one is there.
[Lanewise](../src/compiler/native/lanewise.puck) takes a `while` with a `bound` too, whose turns each ask whether they
are one too many: it asks once in front of the loop whether the turns are within the bound, and has the loop as it was
run where they are not, which ends the program in the turn that did so before.
[Keeps](../src/compiler/passes/keeps.puck) takes the stores out too, behind all that splits loops over cores: the place
is read once in front of the loop and written once behind it, and each `fault` of the loop has the store in front of it,
so memory holds what it did. It does so where nothing else in the loop can meet the place, or else in a copy of the loop
behind a question of whether the bytes are apart, which is made only where the lanes take it.
[Guards](../src/compiler/passes/guards.puck) makes two loops of a small one that asks in each turn what no turn changes,
and asks an inner loop's question once in front of both loops where the outer turns do nothing else.
[Drains](../src/compiler/native/drains.puck) splits a loop that takes one of something in each turn where nothing is left:
a copy does the turns that find some and asks nothing. A loop that counts its turns for a limit by its index stays whole.
Lanewise takes a loop whose two counters close in on each other too, one up and one down by 1: it reckons in front
of the loop how many turns that is, and goes through the row from both ends.
And it takes a loop that looks for the first turn in which something holds and ends there, as `first(for ..)` is: a
block of turns compares all its lanes, and the loop as it was begins at the turn that the lowest mark of the first
block with one names. Such a loop stores nothing, and its questions ask whether what the turn loads is some number or
is not, never about the counter; the last of them may be one that steps only choose by. The blocks read elements of the row behind the place, up to where the loop counts to.
[Sidewise](../src/compiler/native/sidewise.puck) does `and`, `or` and `xor` of the four words of a number of 256 bits
in one step: one read of each row, the operator on vectors of four words, and one write.

[Lanewise](../src/compiler/native/lanewise.puck) runs as many turns of a loop at once as a vector register has lanes,
where [Linked.Goal.wider](../src/compiler/link/linked.puck) asks for it, which is off until tried. Its head says which
loops it takes.

All four 32-byte vectors of §2 support `const load store add.wrap sub.wrap min max and or xor`
and the `lanes.` operations above. The following limits apply to the
additional operations on them. Shifts take a constant
from zero up to but excluding the lane width in bits, or lanes of the same type with a count
for each. For the latter lanes have 32 or 64 bits, and those with a sign 32 on ISA 1. ISA 2 has 16 bits too, and
`rotl` of lanes of 32 and 64 bits.

| Vector | `add.sat sub.sat` | `mul.wrap` | `shl.wrap shr` |
|---|---|---|---|
| `u8x32` | yes | no | yes |
| `u16x16` | yes | yes | yes |
| `u32x8` | no | yes | yes |
| `u64x4` | no | no | yes |

Lanes with a sign are `i8x32`, `i16x16` and `i32x8`, which `wrap` makes of the unsigned
type of that width and back without an instruction. They support `min max add.sat sub.sat`, and those of 16 and
32 bits `shr`. Lanes of 8 bytes with a sign take `min max` too, which the selector
chooses by a comparison without AVX-512.

Ordinary `u64x4` code also admits saturating sums and differences.
The x86 selector implements them lane by lane.
A `mul.wrap` of lanes of 8 bytes is one instruction on ISA 1 too where a `prove` holds each operand within 32 bits
with a sign (`vpmuldq`), and else is done lane by lane there.

[Lanewise](../src/compiler/native/lanewise.puck) takes the operators of `fixed64` and `unit64` too, on the whole
numbers that they are stored as. A sum or difference stops at the ends of its type in each lane, as it does one at a
time; so does that of `fixed32`. A product of two `fixed64` is rounded in the lanes as one at a time rounds it, and is
taken only where claims show that the two are no further from 0 than 2^62 between them, and on ISA 1 that each lies
within 32 bits with a sign. A product with a `unit64` takes 128 bits, and stays one at a time. What a loop gathers over
all turns it adds up in another order, so a sum that stops at an end is taken only where no order reaches one, and a
sum that rounds in each turn (`t += x * y` in `fixed64`) is not: of two the even one is taken, which hangs on what was
gathered before. Vectors such as `fixed64x2` as elements stay one at a time: a block has one lane for each turn.
[`puckc loops`](../src/puckc/README.md#loops-in-lanes) says which loops of a program it takes, and why not the others.

On ISA 2 Lanewise takes 64 bytes, and does the turns that whole blocks leave in one more block under a mask. These vectors support the operations of the table without a gap: `mul.wrap`
for lanes of 2, 4 and 8 bytes, `add.sat sub.sat` for 1 and 2, shifts from 2 on, and `min max` for all.
Lanes with a sign, `i64x8` too, support the last three and comparisons, and `wrap` makes them here too. Bitwise operations and `not` also take masks.

| Step | Meaning |
|---|---|
| `%m = lt %a, %b` | Each comparison of two such vectors gives a mask. |
| `%x = select %m, %a, %b` | Each lane is chosen for itself. |
| `%m = lanes.first boolx16, %n` | The mask of the first `%n` lanes. `%n: u32` is at most all of them (`PIR07`). |
| `%w = lanes.which %m` | The mask as a `u64`, the first lane lowest |
| `%s = lanes.total %a` | The sum of a `u64x8` modulo 2⁶⁴ |
| `%x = lanes.pack %a, %m` | The lanes of the mask one behind the other in their order, and zeros behind them |
| `%x = load.lanes u32x16, %p + n, %m` | Only the lanes of the mask are read, the others are zero. The rest of the 64 bytes need not be there. |
| `store.lanes %x, %p + n, %m` | Only they are written. |

No simulation can tell the two targets apart: a loop leaves the same bits as its turns one after the other, also in
places that a source does not look at. [Lanewise](../src/compiler/native/lanewise.puck)'s trials hold it to that.

### 3.11 Functions that call themselves

`fn @f(…) -> (…) effect sim depth 200 counted calls 4097 { … }`:
- `depth N counted`: runtime-tracked max open depth `N` across counted cycle members.
- `depth N`: statically proved max open depth between counted calls.
- `calls M`: max total cycle calls per external entry, tail calls included (drives [longest time](budget.md#2-the-plans-budget-section)).

Every remaining cycle member must declare matching `depth` (`PIR09`); `gpu` forbids cycles (`PIR11`). Back end sizes stack from declared limits ([Depths](../src/compiler/depths.puck)); interpreter enforces them.

**PIR has no tail call.** The [tail calls](lang.md#tail-calls) of a cycle arrive as turns of a loop, so no back end has
any code for them. The core marks no call as one: a `call` step is a tail call where
[`Tailcalls.keeps`](../src/compiler/reader/tailcalls.puck) says `nothing` of it, in the body as it was read and in each
version of it.

The functions of a cycle that tail calls tie together are **merged** into one function with a loop. Two functions are
tied where one makes a tail call to the other, also through further ones, whichever way the calls go. So every tail call
is between two functions of one group. A function that no tail call leaves for the cycle and none reaches from it stays
a function of its own, and so does its frame. A call that keeps its caller, from one group into another, is a call like
any other. Each group is merged by itself.

A cycle has several groups only where every function that one of its tail calls leaves or enters counts its calls (a
`depth` that is a number). Else all of its functions are one group. Where it has several, a level of `depth` is one
frame of one group, and at most the small function that calls a loop, so the stack is no more than that of one loop of
all of them. A loop that does not count can only say how many calls are open in all, which the functions that count on
the same cycle would multiply by their own levels.

The merging is made from the core, where the steps are made beside
[Lowering](../src/compiler/steps/lowering.puck), and never on PIR:

- The function's body is one loop. It carries a state number, which says what function of the group runs, and the
  parameters, in slots that functions with parameters of the same type share. A tail call gives the state and the slots
  their new values and takes the next turn. A parameter that every tail call passes on as it is stays a parameter of
  the merged function and is not carried.
- The merged function has a result slot for each result type of its functions. A function writes its own and leaves the
  others zero.
- A call within the group that keeps its caller is a call of the merged function with the state number of the function
  that it means and that function's arguments in their slots; the other slots are zero. The caller reads the slot of
  that function's result.
- Each function of the group that is called from outside it stays as a function that calls the merged one so.
- A group of one function, which tail-calls itself, needs no state number.
- `depth` counts the calls that stay calls in which a function that states it has run
  ([limits](lang.md#limits)). A tail call takes one from `calls`, and from `depth` only where a function that states it
  takes the place of one that does not, in a call that did not count yet. Where the loop has such a tail call, it carries
  the levels that are left and whether its call counts.
- A merged function on a cycle of calls where all functions of its group count is `counted`. Where only some do, its
  `depth` is proved: `(depth + 1) × (most calls in a row that count nothing + 1)`. The function that only calls it
  declares nothing, and its call is none of the cycle's.
- A merged function whose group is the whole cycle and has tail calls alone declares no `depth` and is no cycle here,
  and its loop has as its bound `calls`, or the greatest value of a formula, or it is `unbounded` ([loops](#31-loops)).

### 3.12 One of many ways

```
%r = switch %k, [0, 1 x 3, 0, 2] -> (u32) {
  yield %a
} or {
  yield %b
} or {
  yield %c
}
```

`switch` runs one of its regions, of which there are two or more, and gives what that yields. `%k` is a `u32` or a
`u64`. The list says for each number from 0 on which region runs, by its place, and `1 x 3` stands for three times 1. Any
number past the list runs the last region. So it needs no proof, and there is nothing that it could go to but its own
regions: no place in the code is ever a value. A list has up to 65,519 numbers: with the last region that is as many as
V8 and SpiderMonkey take in a `br_table`. `gpu` code has no `switch` (`PIR08`).

Only [Forks](../src/compiler/passes/forks.puck) makes one, behind all other passes over a function. A `match` of
more than 129 arms is written as two searches by halves, for the number of its arm and then for the arm, which this
pass makes one. The checker writes
an `if` for each question of a `match`, a chain or a call through a table of functions, and so do the inliner and all
others. They thus know in each arm what the question said, and none of them has to follow a step with many regions.
The pass reads off the branches which numbers lead to which arm, and hands stretches of numbers down from branch to
branch. All branches of a search ask for one value, and the first that asks for another one ends it. A `select` by that
value which an arm hands on, as the passes in front make one of a last branch whose sides only give a value, asks
further: the arm is two. Where that value is the element of a constant table, or what a search in front gives that has a
constant at each end and that nobody else reads, the list is that of the number behind it, composed entry by entry. The
interpreter runs the branches, so each trial of machine code or of WebAssembly holds the switch against them.

**A jump through a table has a comparison in front of it.** So a number outside of what its type says runs one of the
arms, the last one of the list, and never leaves the function. What a type promises can come from outside of the
function:

| Where a tag or a ranged number comes from | What is checked there |
|---|---|
| saves, genesis, restore, migration, commands, samples | each lane against its layout ([restore](layout.md#8-restore)), but an enum may have the number of a *retired* variant, for which `match` has no arm |
| another world | the layout of the sample or question, in the same way |
| `data` | nothing: it is a view of bytes, and an enum is made of these by `E(n) else` |
| `load` from bytes | there is none of an enum (`T031`) |
| `stack`, `room` and state | they hold zeros, which has to be a variant (`A003`) |
| a parameter with a range or a relation | each call, by the verifier (`PIR14`) |
| callers in foreign code or in another image | nothing |

What the head of a function says of a parameter so trims the table and spares no comparison, though each call is asked
for it.

A call by the number of a function is the same step with a `call` in each region. So whom it may call, what that does and
how deep it goes is known as of any call, short functions go into the caller, and `callptr` stays what only `node` code
has.

On x86-64 a `switch` is the comparison and five instructions: the address of the table, the load of a distance, its
subtraction and the jump. The table lies behind the code of its function
([executables](executables.md#1-the-image)) and has two bytes for each number, or four where a way lies further back
than two say. The distances lead back from the table, so nobody who loads the code changes them. Eight-byte addresses
would save the subtraction, for four times the first cache and a list of places that a loader has to mend. Where the
list has few runs of equal ways, the processor asks for one way after the other by comparisons in place of the table,
in the order of the regions, and on ARM64, which has no table, it always does
([the choice](../src/compiler/native/isel.puck)). WebAssembly has `br_table` ([modules](web.md#4-modules)).

An `if` that the source wrote for one number stays a branch in front of a `switch` that a `match` over the same value
becomes.

In a loop each arm that goes back to such a jump has one for itself, with all that runs before it, in place of a `jmp`
([ThreadedJumps](../src/compiler/threadedjumps.puck)). All of them read one table. Nothing of it is seen here: it is done
with the instructions, behind all that joins equal ones.

## 4. Effects and the verifier

Effects propagate transitively across imports and are stored in interfaces.

| Effect | Capabilities | Types | Memory |
|---|---|---|---|
| `pure` | computation | no floats | `lookup` only |
| `sim` | memory | no floats | `stack`, `lookup`, `load/store/offset/index` on locals/`ptr` params, table reads |
| `floats` | floats | all | `lookup` only |
| `present` | memory + floats | all | as `sim` |
| `node` | all CPU ops | all | all |
| `gpu` | float + GPU ops | `bool i32 u32 float32 float16 i64 u64 fixed64 unit64` + vectors, scalar `i128/u128` intermediates | push blocks, `shown`/`computed` in entries and inlined callees that declare `push` |

Foreign externals require `node`, and so does an `inbound` function, whatever its steps do; it is no stage. Verifier checks types, counts, terminators, cycle depths, forbids calls to entries/`inbound`, and duplicate push names. Functions/externals share one namespace; tables/cells/CPU functions share another.

## 5. GPU entries, bindings and push blocks

| Stage | Parameters | Results |
|---|---|---|
| `vertex` | `i32 @vertex_index`, `i32 @instance_index`, `T @location(n)` | one `float32x4 @position`, `T @location(n)` |
| `fragment` | `float32x4 @frag_coord`, `T @location(n)` | `T @location(n)`, optional `float32 @frag_depth` (authoring/Vulkan rule: `≤ @frag_coord.z`, not checked by [Verifier](../src/compiler/verifier.puck)) |
| `compute local(x, y, z)` | `u32x3 @global_id`, `@local_id`, `@group_id` | none, or `T @element(n)` (`1 ≤ n ≤ 65535 × 64`, `local(64, 1, 1)`, `@global_id`, push `work: u32`) |

Bindings and nonnegative locations are unique per direction (`PIR10`; inputs/outputs may reuse numbers). Workgroup sizes ≥ 1. Push blocks use [std430](layout.md#2-sizes-and-alignment) ([frame push block](frame.md#3-what-a-shader-reads)).

## 6. Lowering to SPIR-V

[Target 1](frame.md#2-the-gpu-subset) requires numeric 32-bit interfaces/push blocks; rejects `float16`, `bool` ordering (`PIR11`), and non-float divisors not proved constant, `> 0`, or `< -1`.

- Signed `rem` is refused (`PIR11`) if operands may be negative (unreliable on NVIDIA).
- `clamp` emits `max` then `min` rather than `Clamp` to avoid poison.
- Float `ne` emits `OpFUnordNotEqual`.
- Function calls are always inlined.
- A step comes to the same numbers as in a tick, or there is no shader. [CardSteps](../src/compiler/shaders/cardsteps.puck)
  says of each step whether shaders have instructions for it, whether a function of
  [ShaderMath](../src/compiler/shader_math.puck) does it, as for fixed-point products, 128 bits and results that stop at the
  ends of 64, or whether nobody does. The checker refuses the last at its line (`E003`), for SPIR-V and WGSL alike.
  [Cards](../src/compiler/shaders/cards.puck) lays such a function where the step stands, and
  [shader trials](../tests/shadertrials/short/shortsteps.puck) hold what the card makes of steps against the tick.
- A choice of many ways stays a search. `OpSwitch` and `switch` of WGSL would say the same shorter, but no processor here
  has a jump for them: the driver of the Steam Deck and the Steam Machine makes comparisons of them again, one for each
  number in a row, and a search has fewer.
- Compute output at `@element(n)` starts at
  word `work + global_id.x × words(T)` in set 0 binding 1. Guard the kernel
  with `global_id.x < n`. A later `computed T, %i` reads at word `%i` of
  that buffer. Shader code uses the
  source pass's offset and the requested index.
- `shown` reads a `NonWritable` `u32[]` `StorageBuffer` at set 0 binding 0.

Device rounding applies to `+ - ×` and integer conversion to float.
Division is within 2.5 ulp for `|d| ∈ [2^-126, 2^126]`.
Negation, absolute value, minimum, maximum and comparisons are exact.
Subnormals may flush. Infinity and NaN results are unspecified.
In WGSL `shade floor` and `shade nearest` of a NaN are unspecified too, since a browser may assume that there is none.
Without `NoContraction`, devices may fuse or reassociate operations.
