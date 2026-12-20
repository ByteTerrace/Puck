# puckc

The bootstrap compiler: `.puck` sources to images, interfaces, shaders, frame programs and plans, each named by the hash
of its bytes, and programs for the OS to start. One session does it all (`Products/Session.cs`); the command line, `serve` and the
laws are its callers.

```
puckc check <path>... [--fix] [--json]    puckc build <path>... [--out dir]     puckc compose <path>... [--out dir]
puckc convert <path>...                   puckc format <path>... [--check]      puckc reference <path>... [--and <path>...]... [--out dir] [--all]
puckc ask <name> [<path>...]              puckc rename <name> <new> [<path>...]
puckc change <fn> <params> [<path>...]    puckc move <Mod.name>... <Mod> [<path>...]
puckc serve <path>... [--out dir]         puckc link <path>... --platform linux|windows [--subsystem gui|console] [--out file]
                                            [--product <name> --company <name> --version <a.b.c.d> [--version-text <t>] [--description <t>]]
```

`convert` writes what the language has changed in the sources as it is now, all of it at once: only what the checker knows, so it
never guesses, and what is left it reports. Give it the sources that go together. `format` writes the one form of a source
(`spec/lang.md`, "Form"); with `--check` it only names those that are not in it, and ends in 1.

`ask` says what the checker knows of a name: `puckc ask Bytes.copy`, `copy`, a type, a field, an enum's member, a module. It gives its line and
words, what it does and calls, and every use by file, function and line. Of a function or a tick (`puckc ask Pond.tick`) it also gives the time
that its longest path takes on the Steam Deck and its five dearest lines, with what they call (`spec/budget.md` §2). 

`rename` gives a name another wherever the checker resolved it, over the same programs: `puckc rename Views.copy put`, a module, a type, a field
(`Plans.Plan.arena`), an enum's member, a constant, a parameter (`Views.copy.from`, which every call names), an interface's function with all that implement
it, or a local by its place (`inputs.puck:83:9`). A file that has its module's name follows it. Names between backticks in comments go along. What a world saves keeps its old name after `from`
(`spec/layout.md` §5), and a system's function is still called by its own. The sources have to check afterwards, with the machine code they had, byte for byte, or
nothing is written; so the checker refuses a name that is taken. It lists the lines of pages and laws to look at. Run again, it finds nothing to do, so a
commit says the line (`Run: puckc rename ...`) and whoever merges it runs it first.

`change` gives a function the parameters that follow it, and every call with them: `puckc change Os.pump "(host: Host, os: ptr, ring: ptr, most: u32 = 1024)"`. A new
one has the value that the calls there are give, one that is not in the list goes, and a float form or what implements an interface keeps its own types. Where an
address becomes a reference or a view, `address(x)` becomes `x`, with the count beside it that goes, `x[0..n]`, and any other address `claim([T], p, n)`. It writes
also what does not check yet, such as a body that still uses what went, and lists that. `move` takes an item to the end of another module, with its words, its
examples and the private things only it uses, and mends every use and import: `puckc move Programs.seed Layouts`, or several names of one module at once. It writes nothing where the sources would not check.
Both change what is compiled, so they compare no machine code.

`reference` writes a page for each module of the programs given, each program after an `--and`: what it exports and what is said of it, its effect, what
each function calls, and what uses each name in all of them; `--all` adds the file and the line of every use. `puckc` takes directories or file paths (not shell globs). Without paths
`reference`, `ask`, `rename`, `change` and `move` read our own programs and each world, as `Products/Ask.cs` lists them.

`link` takes one entry module and its imports. The default output is the module name on Linux (ELF64)
or the module name with `.exe` on Windows (PE32+). The target follows `--platform` on either host.
A Windows program is a console one unless `--subsystem gui` says otherwise, as the stub does (`spec/release.md` §5).
`--product`, `--company` and `--version a.b.c.d` (and `--version-text` and `--description`) give a Windows program its manifest and version
(`spec/executables.md` §3); without them it has neither.
An OS import alias belongs to its source module. Calls to the same library and symbol share an import
slot. ELF also distinguishes symbol versions, and PE compares DLL names without regard to case.

`compose` and `serve` read the last accepted plans from `<dir>/w` and their layouts from `<dir>/o` before
the first rebuild. A refused edit leaves those plans in place, including across restarts.
The watcher reads a complete snapshot before warming the compiler. An unreadable or oversized draft
can be corrected while it watches. An empty input snapshot during truncation publishes nothing.
Each rebuild logs the stages and elapsed milliseconds from the write.

| Stage | Where | Method |
|---|---|---|
| lex, parse | `Front/Lexer.cs`, `Parser.cs`, `Syntax.cs` | hand-written; precedence climbing; recovery by one token in or out, then to the next item; a lossless tree in flat arrays |
| check | `Front/Checker*.cs`, `Types.cs`, `Worlds.cs`, `Nodes.cs`, `Interfaces.cs` | a module's types made as each is first named, then one walk for names, types, effects, ranges (Moore's intervals, narrowed by conditions and loops) and definite assignment; fixes are edits |
| lower | `Lower/Lowering.cs` | structured SSA made directly (Braun et al.); an early exit is a flag, since PIR has none; unused values removed |
| inline | `Lower/Inliner.cs` | callees first (Scheifler); the model below; constants then folded by the reference interpreter's arithmetic |
| make less of it | `Lower/Unroll.cs`, `Exits.cs`, `Values.cs` | on each function as the x86-64 back end takes it: short loops written out or two turns at once (Dongarra and Hinds); jumps threaded through what an arm decides (Mueller and Whalley); value numbering down the dominator tree (Briggs et al.), and addresses a loop moves (Cocke and Kennedy) |
| x86-64 | `X64/` | selection to operations on virtual registers; what one instruction does joined (`Joins.cs`, after Davidson and Fraser); linear scan (Poletto and Sarkar) over live ranges with holes (Wimmer and Franz), what a move joins made one register first; a typed encoder with branch relaxation (Szymanski); thunks and frames from the ABI's one table; a 128-bit integer is two registers (`Wide.cs`), and its division a routine (`Routines.cs`) |
| SPIR-V | `../SpirV` | P2's, one module per stage |
| image, compose | `Products/Build.cs`, `X64/Linker.cs`, `Products/Compose.cs` | PKM or the executable writers' seam; plans with derived migrations |

Every frame begins `push rbp; mov rbp, rsp` and carries Windows unwind data made by the code that makes the prologue
(`X64/Emitter.cs`, `Frame`).
Windows thunks save xmm registers above the outgoing arguments. From 1 MiB on the displacement is in bytes in
[`UWOP_SAVE_XMM128_FAR`](https://learn.microsoft.com/en-us/cpp/build/exception-handling-x64#struct-unwind_code).

**Startup.** CPUID packs its four words with SSE2, and direct lane reads use SSE2 too. `xcr0()` is a node-only
XGETBV with ECX zero. It stays behind the source's OSXSAVE guard. The thunks use no AVX, so a machine that lacks it
can still report the failure and exit.

**Bits.** A rotate by a constant is `rorx` with an immediate; any other is `rol` or `ror` by `cl`, whose register is saved around it.
`bswap` of a word just loaded or then stored is one `movbe`. `clmul` uses `pclmulqdq` and leaves flags alone, so a carry chain passes it; so does `crc32`, whose word may lie in memory.

**Division.** For a constant divisor the high word of a product gives the quotient after a shift
and, when needed, a correction. Remainder uses the same quotient. Unsigned powers of two keep their shift and mask.

**Four words in a register.** A CPU `u32x4` is one `xmm` register (SSE4.1, below x86-64-v3's floor) and two slots when it is spilled
(`X64/Packed.cs`); every other vector is still its lanes. Operators have their packed instruction; what has none, such as a
division, goes lane by lane. Four lanes just read from one or two vectors are one `pshufd`, `shufps` or `palignr`. A call passes the lanes
as four integers. The SHA extensions' steps read `xmm0`, so a function that packs keeps no value there.

A CPU `u64x4` is one `ymm` register (AVX2) and four slots. Four lanes of one are `vpshufd` or `vpermq`, and a product is `vpmuludq` where a mask,
a shift or a constant says that both sides are below 2^32; the checker proves that, and `Lower` writes the mask for it, which is then not made. The
language asks for nothing that has no instruction (`T034`); PIR may, and it goes lane by lane. A function that holds one writes every SSE
instruction in its VEX form, for the old form keeps what the upper half holds, at 80 ns for each on the Deck (Zen 2), and has `vzeroupper` before
each call and at its end. A call with one among its operands or results goes in whatever its size, up to the 2,048 operations below.

**Inlining.** A call is replaced by its callee's body in the CPU code of an image or a program, after checking, so every range
the checker proved stands. Sizes are in operations, one for each lane of a result or a store and each once, however often it runs:

| The body | Goes in |
|---|---|
| 8 operations or fewer | always: the call costs as much |
| up to 48, without loops or calls once its own are in | also where an innermost loop calls it, and where all its calls together add 192 or fewer |
| up to 256 | where all its calls together add 16 or fewer, a call of a function used nowhere else adding none |
| over 256, or with a `stack` buffer | never: a buffer stays in a frame that ends with its call |

A caller past 2,048 operations takes only the first kind, which bounds the allocator's work. So does one of 8 or fewer that is no entry: it goes into
its own callers, and what it chooses between stays apart, each with registers of its own. A call of an import stays in an image, since
the plan binds it and may bind it anew; in a program every binding is final, so there it inlines like any other. The functions an image
is entered by keep their names, signatures, frames and unwind rows. The plan's tick time and stack count the code that runs.
The limits are from a sweep on std's SHA-256 and P-384 and the stub: higher ones made the stub up to twice as large and nothing faster.

**Range proofs** (`spec/lang.md` §4). A counted loop whose length is not proved asks once, before it, whether its end lies past its first
value plus the bound. A `while` counts its rounds. Both are marked `ends`, so their condition alone suffices. The fault they may come to stands
after the function's last `ret`, as `ud1 eax, [rip + text]` (0F B9 05 and the distance): the text at the next instruction's address plus that distance is
`Module.function loop n`. It is no line number, for a comment moves lines and changes no product.
For a divisor made by `sat(u8(x))`, guard the result or prove `x` positive. A negative `x` becomes zero.

A cast to a whole type that the checker proved to hold the value is no instruction: a register holds each number extended to 64 bits.
For [fixed formulas](../../spec/arithmetic.md#fixed-formulas), `Front/Formula.cs` records the rational step
of each integer numerator, its bounds and the number of variable factors. Comparisons align steps.
Writes check the rounded interval. `Lower/Formulas.cs` selects 64, 128 or 192 bits including the rounding
bias before inlining. A third word is a low u64 below a signed i128. A final overflowing addition can
supply just the sign when either overflow already puts the rounded answer beyond the destination.

**Bounds.** The reader stops at the first chunk over 1,048,576 UTF-16 units. A compile reports at most 200 diagnostics
across all files and modules. A session caches syntax for current sources and products for 64 modules (or twice the
current module count if larger). The managed heap stops at 512 MiB.

**Types between modules** (`spec/lang.md` §10). A struct, enum or set is its home module, its name and its shape (`Front/Types.cs`,
`Ty.Record` and `Ty.Enum`), so the checker tells two modules' apart and PIR never hears of them: a reference is a `ptr`, an enum its
number, and the PIR text of a module is what the same offsets and numbers written by hand give. A `raw` module or a program that links a `raw` module lists it in `takes`. `Products/Interface.cs` writes what importers check against: every type the exports rest on, once, then the constants' values. A table taken from another module is
a copy in the importer's image, named `Module.table`, and a program that links both has one.

**A `match`** tries up to 16 names in the order of its arms, as ifs. Past that it finds the number by halving and then the arm by its place,
so its time and its nesting grow with the logarithm.

## What each pass assumes

Each pass relies on the properties below. Keep them true when changing a pass or its inputs.

| Pass | Assumes | What makes it true |
|---|---|---|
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

Run the [quick set](../../README.md#build-and-laws) after changing the compiler. `front/proofs-hold` checks the
ranges the compiler relies on against values in 100 generated programs. `front/flow` checks control flow
and `front/effects` checks inferred effects. `x86/programs` and `x86/forms` compare native execution with
the reference results. `spirv/values` and `spirv/forms` check the emitted SPIR-V off the device.

For diagnostics, run `front/refused`. Each row in [the table](../Laws/FrontLaws.cs) gives a program edit
and the expected diagnostic code. The law checks the refusal and applies the suggested fixes until the program checks.

For array state, `front/proofs-hold` compares generated indexed ticks with native code. `node/save-life` plays
[shoal](../../worlds/shoal/shoal.puck), replays, resumes and edits the school.
In a checked shader, `PassSymbol.Samples` lists the `Sampled` expressions. The composer copies each distinct `Field` once in state layout
(`PassSymbol.Shown`). `Lowering.ShownAs` adds `Offset` and each `Index * Stride` to its base, reads `Stored` from the words and makes `Type` of it.

`Products/Trials.cs` runs the examples and tries each `every` for `check` and `serve`, in the interpreter, since a mistake may loop or trap. The edges of each type stand there, in `Edges`,
and nowhere else. What was tried is known by the PIR of all that it reaches, so a save tries what it changed. On an i5-8400 a save in std and all that it brings to be tried take 25 to 50 ms with the
compile; `Rotations` takes 79, `Vectors` 91 and `Angles`, on which three others stand, 106.

`front/examples` links module calls from the supplied sources and runs each example in the interpreter and in a separate native process. Each has ten million PIR
instructions, including terminators. The native run charges each region when it enters it. The report gives the current
line even on a trap, and records both values of a failed equality without evaluating the expressions again.
