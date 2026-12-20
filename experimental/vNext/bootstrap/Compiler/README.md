# puckc

Run `puckc` without arguments for syntax. Use `puckc ask Bytes.copy` for
a declaration and its uses, or `puckc reference src/std` for a directory.
Separate complete programs with `--and`. See [diagnostics](../../spec/lang.md#diagnostics)
for checking and applying fixes.

Without paths, `ask`, `rename`, `change`, `move` and `reference` read
[the built-in programs](Products/Ask.cs) and each world. Ask for a function
or tick to see its [estimated time](../../spec/budget.md) and five costliest lines.

## Playing one world

Give `puckc run <path>` one world and its modules. Every command finds the
[standard modules](../../src/std/README.md) that they import by itself. The default store is
`out/run/<world>`. Use `--out <dir>` to keep independent saves for worlds
with the same name. See [the ferry](../../spec/author.md#change-speed-during-a-crossing)
for live edits, starting over and playing a fixed number of ticks.
The node and the launcher are made once and kept in `out/engine` under their build key.
An edit to the engine or another compiler makes what it changes anew.
Resume composes against the plan in the checkpoint, even if the last
edit was published too late for the node to take it.

## Changing several files

- Give `convert` all related sources together. Review the remaining diagnostics.
- `rename` follows resolved names, including named arguments, interface implementations,
  backticks in comments and matching file names. It preserves saved names through
  [lineage](../../spec/layout.md) and refuses changes to machine code.
  Include the command in the commit so a merger can rerun it first.
- `change` rewrites calls and **writes even if a body still needs repairs**.
  Supply defaults for new parameters. Review conversions from addresses to views.
- `move` takes private dependencies used only by the moved items. It writes only
  a checking program. Neither operation compares machine code.

## Building

An OS import alias belongs to its source module. Calls to the same library and symbol share an import
slot. ELF also distinguishes symbol versions, and PE compares DLL names without regard to case.

`compose` and `serve` read the last accepted plans from `<dir>/w` and their layouts from `<dir>/o` before
the first rebuild. A refused edit leaves those plans in place, including across restarts.
The watcher reads a complete snapshot before warming the compiler. An unreadable or oversized draft
can be corrected while it watches. An empty input snapshot during truncation publishes nothing.
Each rebuild logs the stages and elapsed milliseconds from the write.

## Native code

Keep startup and thunks safe before the CPU check. Guard XGETBV with OSXSAVE.
Windows thunk saves at displacements of 1 MiB or more need `UWOP_SAVE_XMM128_FAR`.
Reserve xmm0 for SHA steps. In functions using ymm registers use VEX encodings
and clear upper halves at call boundaries.

Inline across modules only what [travels](../../spec/plan.md#1-products-and-their-keys). An image's other imports
can be rebound by a plan. Keep entry frames and unwind data. Charge the code that actually runs.
Keep stack buffers in the frame whose return ends their lifetime.

For [fixed formulas](../../spec/arithmetic.md#fixed-formulas), `Front/Formula.cs` records the rational step
of each integer numerator and its bounds. Products multiply steps. Comparisons align them, and equality
against a stored number checks that the other side stays on whole steps. Writes check the rounded interval.
`Lower/Formulas.cs` selects 64, 128 or 192 bits including the rounding bias before inlining. A third word
is a low u64 below a signed i128. Nonnegative sums of squares can use all 128 bits before a root.
Four signed terms can form two pairs when only the last addition can overflow and its sign determines
the held answer. In a Horner step the low bit of the offset decides how a tie rounds, so the full
offset can be added after the shift when the bounds allow.

For a wrapped sum the retained word and all lower bits suffice. In three words,
multiply a signed pair by a word with two products, correcting the unsigned low
product for the multiplier's sign. Carry and borrow run through all three words.
When rounding discards more than a word, any set bit in the bottom word breaks
a midpoint tie upwards. On x64 a signed product followed immediately by its
only use in a wrapping sum or difference can stay in rdx:rax until consumed.

An unproved loop bound can fault after the last `ret`. Decode `0F B9 05`
plus a RIP-relative displacement to find `Module.function loop n`.
Line numbers would make comments change products.

**Bounds.** The reader stops at the first chunk over 1,048,576 UTF-16 units. A compile reports at most 200 diagnostics
across all files and modules. A session caches syntax for current sources and the products used last, of 64 modules (or twice the
current module count if larger). The managed heap stops at 512 MiB.

## What each pass assumes

| Pass | Assumes | What makes it true |
|---|---|---|
| `WorkedOut` | a call that is given only constants gives the same at each tick | it is simulation, which has no clock and no chance, and the interpreter that runs it is what PIR means. Node code is never run: it may ask the processor |
| `Unroll` | a loop without a `while` runs exactly to its bound | `spec/pir.md` §3.1, and the interpreter does |
| | half the turns of two are all of them, and an index two on does not wrap | only an even bound is halved, and a bound is at most 2^32 − 1 (`PIR07`), so the last sum is the bound |
| `Exits` | which arm is which | an arm is named by its place, then or else. PIR's records compare by what they hold, so `==` on a region asks whether it reads the same, never whether it is the same |
| | what goes before both `if`s gives the same there | it only computes, and from nothing the first `if` gives; it ran on every way through already, so its proofs hold there. A read or a write between them stays between, and is copied only for a second that asks the same condition |
| `Values` | equal operations on equal operands are equal | no read of memory is ever numbered. A proved sum and a wrapping one are the same where both run |
| | a wider word is the same number and the same register | every register holds its value extended to 64 bits by its type |
| | an address is a base, a count times a scale and a constant, modulo 2^64 | a sum or product of fewer than 64 bits is followed only where it was proved not to wrap |
| | what moves out of a loop may run where the loop's conditions do not hold | it is address arithmetic, which faults at nothing and rests on no proof. A read never moves up, in this pass or any other |
| | an address that a loop carries keeps step with its count | the count's next value is its own sum with a constant, made in the body itself and not in an arm, so each turn adds it once |
| the selector | a condition held back for its one jump still reads what it read | values never change; a register that a loop carries does, and only at the end of the turn, after the turn's conditions |
| | reversing a jump preserves the comparison's answer for unordered operands | an ordered relation and its opposite are both false for NaN. Reverse the branch on the original result |
| | code selected twice is selected from nothing of the first time | what follows an `if` that ends a turn is selected for each arm. Each name is then written again in `values`, `deferred` and `addresses`, and `Reach` first takes out the other arm's address. `Values` joins most chains of offsets, so this shows only where two steps together pass 2^30; a `Values` that joined fewer would make it common |
| | a value that comes to its last number has counted the turns | the sum is proved. Were it one that wraps, the answer would be the same: the first and the last number are of its type and each turn's lies between them, so no such sum wraps |
| `Joins` | a read may be made later | it has one use and moves down to it, never past a label or what changes its address. A write, call, atomic or zeroed buffer stops it, as does another read in node code (`spec/pir.md` §3.4). Only `lookup` has a proof that the read stays inside an immutable table, so only it may pass those memory operations. A raw index from a table can reach writable memory |
| | an operation may read memory for a register | it reads that operand once and exactly as wide as the word it was (`Operation.Takes`), and of two it reads the earlier first (`Slots`) |
| `Flags` | the carry flag outlives what stands between two steps | loads, stores, moves, addresses, `mulx` and `clmul` leave the flags alone |
| the allocator | two ranges that never meet may share a register, also where one lies in the other's hole | liveness is exact for each block, and an operation n reads at 2n and writes at 2n + 1, so a result may take the register of an operand that ends there. The emitter therefore asks of every result whether it stands in an operand, or in an operand's address, that is still to be read (`In`) |
| | `rdx` is free where it is given out | `Emitter.TakesRdx` names each operation that writes it, and the emitter throws where one does that is not named |
| | an address is a register and 32 bits | a buffer already has a displacement from `rbp`, a table or cell one from `rip`. `Memory` forms the excess in a register, counting each word of a pair or vector separately. After allocation `AddressOf` adds the frame offset too and counts from `rsp` if the sum falls below −2^31 |
| | stack slots and buffer positions fit a displacement | `Frame` counts in 64 bits before narrowing. Saved registers, spills, buffers, padding, outgoing slots and the two frame words together must fit a positive signed 32-bit size (`R008`). The stack pointer stays fixed throughout the body |
| the emitter | the flags of a condition stand until they are asked | between lie only moves and `lea`; a parallel move may zero a register by `xor` only at calls, returns or between blocks outside a carry chain |
| | a path out of the way may run after its operation | it works on the scratch registers it was left and reads no operand again |
| | a label passed over is asked by nobody | each jump to a jump was sent on to where that one goes (`Reached`) |

## Laws

Run the [fast set](../../README.md#build-and-laws) for compiler edits.

For diagnostics, run `front/refused`. Each row in [the table](../Laws/FrontLaws.cs) gives a program edit
and the expected diagnostic code. The law checks the refusal and applies the suggested fixes until the program checks.

[Trials](Products/Trials.cs) caches each result by [the hash of its body](Products/Bodies.cs), so by all that the example or `every` reaches.
A changed dependency invalidates its callers.

`front/examples` links pure module calls from the supplied sources and runs each example in the interpreter and in a separate native process. Each has ten million PIR
instructions, including terminators. The native run charges each region when it enters it. The report gives the current
line even on a trap, and records both values of a failed equality without evaluating the expressions again.
