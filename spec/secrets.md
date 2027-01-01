# Secrets

A key, a token or a tag is a secret. Code that holds one takes the same time
and touches the same memory whatever the secret is. `puckc` checks that on
every build, of the source, of its own steps and of the machine code that it
made, and refuses a program that fails. This page says what is guaranteed,
what is assumed, and which tests validate it. It is checked on every build and
validated by these tests. It is not a theorem.

## 1. In a source

`secret` stands before the type of a whole number of up to 128 bits, of a
vector of such numbers or of a truth value. Arrays, views and structs are
secret by what they hold.

```puck
fn same(a: [secret u8; 16], b: [secret u8; 16]) -> bool {
  var differ: secret u8 = 0
  for i in 0..16 { differ = differ | (a[i] ^ b[i]) }
  return reveal(differ == 0)
}
```

- A parameter, a result, a variable and a place in memory say `secret` in their type.
  A number that is worked out of a secret is a secret, whatever a type says.
- A public value goes where a secret is due. A view that only reads may show
  public numbers as secret ones. A view that is written through says exactly what its buffer says.
- `reveal(x)` gives a secret as a public value: a whole number of up to 64 bits,
  a truth value, or a view of whole numbers. It is the one way, and it is a call
  that is never put into its caller, so each one stands in the machine code.
  The view that it gives shows what lies there from then on: as long as the view
  is still read, no secret is written into that memory (`SEC04`).
- `if c then a else b` as a value runs both sides for a secret `c` and has no jump.
  `c and d` and `c or d` ask both. Each side can run where the other is meant:
  it reads no memory, writes nothing, calls nothing and cannot fail.
- `a == b` of two arrays or views of secrets gives a secret. Of one length it looks at all bytes;
  of two lengths it looks at none, since lengths and the counts of loops are public.
- `erase(&v)` writes zeros over what a view shows, and no pass leaves them out.
  A buffer of the frame whose type holds a secret is erased before every return.
- `fn f(bytes: [B]) where B in u8, secret u8` is written once and made twice,
  for public bytes and for secret ones. `secret_as(B, u32)` is a `u32` that is a
  secret if `B` is, also in a struct that leaves `B` open.

The checker refuses, each with a message and a program in `puckc explain`:

| Code | Refused |
|---|---|
| SEC01 | A statement `if`, `while`, `for` or `match` that asks a secret, and a `break` or `return` that hangs on one. |
| SEC02 | An index, the end of a slice or an address that comes from a secret. |
| SEC03 | `/` and `%` by a number that is not written out, a shift by a secret count, `sqrt`, `isqrt`, `sat(...)`, fixed-point and floating-point numbers, `popcount`, `lzcnt`, `tzcnt`, `deposit`, `extract`, `bit_matrix`, `pack`, `positions`, `crc32`, `hash`, `rank` and a product of vectors, of a secret. |
| SEC04 | A secret that goes into a parameter, a result or memory whose type is public. |
| SEC05 | `secret` before another type, and in the declaration of a foreign function. A secret in a state, a constant, an input, a value that may be missing or the payload of an enum. A view or a reference of secrets that is kept in memory: in a struct, in an array, or behind another view or reference, also where a function or a struct leaves the type open. |
| SEC06 | A side of a choice by a secret that cannot run where the other is meant. |
| SEC07 | A secret for the open type of a function that decides by `==`, `rank` or `hash` of it. |
| SEC08 | `erase` or `reveal` of something that it does not take. |
| SEC09 | A call through an address in a function that holds a secret, which asking a source for room is too. |

A member that is read through a variable index into a row of structs with
secret and public members counts as a secret.

A view of secrets goes from function to function as a parameter or a result, and
lies in no memory. The two later checks count on that: an address that they see
read from memory leads to nothing secret for them. A program that keeps many
buffers of secrets keeps their bytes in one buffer, and says where each begins.

## 2. What is guaranteed

For every function that takes, gives or holds a secret, in every image that
`puckc` makes for x86-64, of ISA 1 and of ISA 2, on Windows and on Linux:

1. No jump, and no call or return, goes by a secret.
2. No address of memory that is read or written is made from a secret.
3. Every instruction that reads a secret is one whose time the table of
   `Instructions` calls the same for all operands ([§5](#5-the-instructions)).
4. No function is called through an address. One of another image is called
   through the slot that the node binds once by the interface of its module and
   seals ([`image.md`](image.md#5-the-two-phase-map-hostmap)).
5. A buffer of the frame that held a secret holds zeros when the function returns.

The check that carries this reads the bytes of the function as they go into
the image, after every pass and after the code is made (`Leaks`). It follows
registers, flags, vector and mask registers, the words of the frame and what
each memory operand leads to, and refuses the image with `SEC20`, the function,
the instruction and its place. It runs again for code that was kept from an
earlier build. Two checks stand before it, so that an author hears of a fault
in terms of the source and a fault of a pass is found at that pass:

- The checker holds the source to [§1](#1-in-a-source) (`Hides`, `Secrecy`).
- The back end follows the secrets through the steps of the function anew behind
  each pass, and names the pass that left a step which would tell of one (`SEC10`).
  What a function of another image takes and gives, it reads in the interface of
  the module of that function: a number given as a secret is one here, and a
  secret goes only where that takes one. The check of the other image holds the
  function to the same interface, and the node binds no image with another one.
  It follows what a callee writes into a buffer of the frame, and leaves memory
  that the function was handed to the check of the bytes.
  A function with secrets gets no pass that makes a jump of a choice, leaves a
  loop early, joins neighbours in memory into one wider number or takes a buffer
  out of the frame, and it is never put into a caller: a call says which of its
  operands are secrets.

A function without a secret in what it takes, gives and holds is compiled as
if the language had none. A page of the web and the interpreter get the first
two checks only: nobody can say of an engine of WebAssembly what its machine
code does.

## 3. What is assumed

1. **The processor.** An instruction that the table calls the same for all
   operands is so on the processor that runs it. Intel publishes such a list,
   and a mode that a system can set. AMD publishes none, for Zen 2 and for
   Zen 4 as for the others. For the processors that Puck is made for, the
   guarantee therefore holds under this assumption, and
   [`tools/sametime`](../tools/sametime/sametime.puck) measures it
   ([§6](#6-tests)).
   Nothing is guaranteed for ARM64 yet. The manual promises the same time for
   the values that instructions work on, and for those that loads and stores
   move, only while the bit DIT of the processor state is set. A processor has
   that bit from ARMv8.4 on, and the compiler does not set it. Older ones, as
   the Cortex-A72, have no such mode and no promise. The check of the machine
   code reads ARM64 all the same: no jump, address or call goes by a secret
   there, and a secret meets only instructions of a list that follows the one
   of the manual for DIT, without `sdiv`, `udiv`, `crc32` and all
   floating-point arithmetic. Arm's page of DIT does not name the check's
   `fmov`, `mov[znki]` or `adr[p]`, and names `crc32c`, which it refuses. What
   is left on such a processor is the time of multiplications and of table
   look-ups in registers (`mul`, `madd`, `umulh`, `tbl`): no list says that it
   is the same for all operands, and `tools/sametime` has not measured it.
2. **Memory.** An access lands inside the object that its address was made
   from, and an access by an index lands in the array that it indexes. The
   checker proves this of a source. Three shapes are known in which a module
   that is not `raw` can still make up a view today, and until they are closed
   the proof has these holes: an arena laid over bytes that the module still
   holds, of which a room then hands out memory of another type, while the
   bytes are written through the first name; a member with a declared range
   that is given a number outside it the same way; and a copy of an arena, put
   back later, that hands the same bytes out twice. Bytes that are secret
   cannot be reached so, since a buffer of secrets is not a buffer of bytes
   for an arena (`SEC04`). Public memory that is made up so may be read as
   something that it is not.
3. **A `raw` module** says what lies behind an address. What it calls a secret
   is one, and what it calls public is public. A function that takes a view
   which it cannot write, or a struct by its place, only reads there: public
   bytes that it was handed as secret ones are public still when it returns,
   and both later checks refuse a function that writes there all the same.
4. **The system and other programs.** What the system does with the memory of
   a process, a page that is written to disk, a core dump and a debugger are
   outside.
5. **What a processor does ahead of the program.** The guarantee is about what
   a program does: its jumps, its addresses and the instructions that it runs
   do not hang on a secret. Code that runs ahead of a jump that was guessed
   wrong, or a load that goes ahead of a store before it, may touch memory by a
   secret, and nothing here hinders that.

   One case was measured, on one model of Zen 4 (family 25, model 124).
   `Hmac.mac` takes mostly up to a cycle in 1,200 more or less, and in some
   builds up to eight, by three bits of the first digest that it makes, which
   is as if the processor had used that digest as an address. Which load does so
   has not been found. With the speculative store bypass of the processor
   switched off for the process, that is gone; about 0.2 of a cycle was left for
   a key of 32 bytes in code for ISA 1, whose cause is not known.

   A program that holds keys of great worth can ask its system to switch that
   off for itself: with `prctl` and `PR_SPEC_STORE_BYPASS` on Linux, for the
   thread and those that it starts. Windows has a policy of a process for it,
   which was not tried. It changes no result and slows reads that come behind a
   store, by how much was not measured. Puck does not do it.

   So nothing here says that `Hmac` takes the same time for every key on every
   processor. [`tools/sametime`](../tools/sametime/sametime.puck) is evidence
   for one model at a time, and none was taken on Zen 2 yet.
6. **Other channels.** Power, radiation, sound and faults are outside.

## 4. What is not held

- A secret that a register or a word of the frame held, where the compiler put
  it aside, stays there until something else comes. Only buffers are erased.
- Whether a value is a secret at all is public: the lengths of views, the
  counts of loops, which function runs.
- A function of the system or of a host takes no secret, and a declaration of
  one says none (`SEC05`). A call that hands one out is refused, as is one that
  hands it to a function of another image whose interface calls that place public.
- A whole number of 256 bits, a fixed-point or a floating-point number is no
  secret. `P384.verify` works on public values and takes a time that depends on them.
- The bytes of a `Secrets.Secret` are public bytes where `Secrets.disclosed` hands
  them out. What is held to this page begins where a function takes them as
  `[secret u8]`: `Hmac`, `Aes.begin`, the hashes
  for secret bytes and `Base64.encode_secret`.
- A function that takes secrets is never put into its callers, and gets fewer
  passes. It can be slower for that than the same code for public bytes.
- A number that a source calls `secret` though it was worked out of public
  ones is a secret for the checker. The two later checks know only what a
  function takes, gives and holds, and treat it as public.

## 5. The instructions

[`Instructions`](../src/compiler/instructions.puck) has for each instruction
which operands it reads and writes, and behind `@` what is known of its time:

| Letter | Meaning | Source of the claim |
|---|---|---|
| `I` | The same time for all operands. | Intel, *Data Operand Independent Timing Instructions*, the list as of February 2026. |
| `K` | The VEX form of an instruction that the list has without it: `movss`, `movups`, `movupd`, `movaps`, `xorps`. | No list. Taken as the same, since they move or combine bits as their listed forms do. An assumption of its own. |
| `M` | The same time only with another setting of MXCSR than the ABI has. | Intel, the list of instructions whose time depends on MXCSR. Counted as depending on its operands. |
| `D` | Depends on its operands: `div`, `idiv`, the x87 and scalar floating-point instructions, `sqrt`. | Intel and AMD say so. |
| `n` | Reads no operand whose value matters here: jumps, `call`, `ret`, `nop`. | By what the instruction does. |
| none | Not listed. Counted as depending on its operands. | |

A shift or a rotation by `cl` counts as depending on the count, since a count
of zero takes another time. `rcl` and `rcr` are not listed. A masked load or
store touches memory by its mask, so the mask is no secret.

## 6. Tests

`puckc check` and the check before a merge run all of these.

- **Sources that are refused.** `explain/SEC01.puck` to `SEC09.puck`, each with
  its correction, and `cases/refused/SEC*.puck`.
- **Steps and bytes that are refused** (`LeakTrials`).
  A jump by a secret bit, a table read at a secret byte, a comparison of tags
  that leaves at the first difference, a division of a secret and a loop that
  turns as often as a secret says are written as steps, where the checker has
  no say. The back end refuses each. With the back end switched off, the check
  of the bytes refuses each by itself, for ISA 1 and ISA 2. A loop that the
  pass `Loops.leave` would have leave early, a search for a number that another
  image gave as a secret and a buffer that is not erased are refused by the bytes
  too. [`cases/secrets-of-other-images.puck`](../cases/secrets-of-other-images.puck)
  is built as images that hand each other secrets.
- **Hand-written bytes** in `Leaks`: code that
  differs from good code in one instruction.
- **Two runs.** `check` runs each `property` or `identity` that takes secrets
  twice more as machine code for x86-64, one instruction at a time: with the
  same public numbers and lengths, and with other secrets the second time (drawn
  anew, all equal, all least, all greatest, for the first four inputs that can
  have other secrets). The code is that of the check: of ISA 1, and also of
  ISA 2 where the processor has it, as the passes leave it, and with `--passes` also as
  it is written. It writes down each instruction and the general registers in front of it, and
  fails the block (`X004`) if the two runs differ in the instructions that ran,
  in the address of a memory operand, or in what an instruction reads whose time
  depends on its operands ([`Twinning`](../src/compiler/tests/twinning.puck),
  whose examples are recordings made by hand). It follows the first 20,000
  instructions of a run. It compares nothing behind a `reveal` of what differs
  between the two runs, or of a number from 65536 on, which can be an address.
  So a property calls what it tries in front of its first such `reveal`. What
  `check` itself writes of a test reveals no secret number and no public one.
  It does not see operands in memory or in vector registers.
  ARM64 code, WebAssembly and the interpreter are not run twice, and neither is
  a block on a system or a processor that cannot run one instruction at a time.
  `check` says for how many of the blocks that take secrets the two runs did not
  happen, and counts them as run twice only where instructions of the code were
  compared. [`cases/secrets-run-twice.puck`](../cases/secrets-run-twice.puck) and
  [`cases/secrets-library.puck`](../cases/secrets-library.puck), which takes
  `Secrets.same`, `Sha256`, `Sha384`, `Sha1`, `Hmac`, `Aes` with `seal` and
  `open`, and `Base64` through it, fail where the two runs do not happen.
  `cases/refused/X004-secret-*.puck` fail where a difference of the two runs goes
  unreported: an operand of a division, a way taken and an address. The checks of
  source refuse a secret in each of these places, so `time_stamp()` stands in for
  one there.
- **Clocks.** `time_stamp()` and `core_cycles()` give other numbers in each of
  the two runs, though they are no secrets. A block that takes secrets and lets
  such a number reach a jump, an address or an instruction whose time depends on
  its operands fails with `X004`, and no `reveal` of a secret was at fault. An
  author who needs a clock reads it in a `workload`, or in a `property` that
  takes no secret, which is not run twice.
- **The library.** The published vectors of each of these stand as examples
  beside their code, for public and for secret bytes, and the check of the
  bytes accepts every function of them that holds a secret, for ISA 1 and ISA 2.
- **Measurement.** `tools/sametime` times each instruction that the compiler
  emits, and the functions of the library that hold secrets, for a fixed
  operand against drawn ones (Welch's t-test, as dudect does), by the cycle
  counter of the core. It runs a function of the library also with two fixed
  secrets against each other, and with both classes drawn, which must show no
  difference. It says `same` or `differs` for one processor in one
  run. It is evidence and no guarantee.
