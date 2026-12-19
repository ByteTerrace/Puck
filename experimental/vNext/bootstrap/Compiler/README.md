# puckc

The bootstrap compiler: `.puck` sources to images, interfaces, shaders, frame programs and plans, each named by the hash
of its bytes, and programs for the OS to start. One session does it all (`Products/Session.cs`); the command line, `serve` and the
laws are its callers.

```
puckc check <path>... [--fix] [--json]    puckc build <path>... [--out dir]     puckc compose <path>... [--out dir]
puckc convert <path>...                   puckc format <path>... [--check]          puckc serve <path>... [--out dir]
puckc link <path>... --platform linux|windows [--subsystem gui|console] [--out file]
```

`convert` writes what the language has changed in the sources as it is now, all of it at once: only what the checker knows, so it
never guesses, and what is left it reports. Give it the sources that go together. `format` writes the one form of a source
(`spec/lang.md`, "Form"); with `--check` it only names those that are not in it, and ends in 1.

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
(`X64/Emitter.cs`, `Frame`); law `x86/walk` walks emitted frames by `RtlVirtualUnwind` and by the `rbp` chain.
Windows thunks save xmm registers above the outgoing arguments. From 1 MiB on the displacement is in bytes in
[`UWOP_SAVE_XMM128_FAR`](https://learn.microsoft.com/en-us/cpp/build/exception-handling-x64#struct-unwind_code) (`x86/last-word-over-the-edge`).

**Startup.** CPUID packs its four words with SSE2, and direct lane reads use SSE2 too. `xcr0()` is a node-only
XGETBV with ECX zero. It stays behind the source's OSXSAVE guard. The thunks use no AVX, so a machine that lacks it
can still report the failure and exit.

**Bits.** A rotate by a constant is `rorx` with an immediate, and any other `rol` or `ror` by `cl`, whose register is saved around it.
`bswap` of a word that was just loaded, or that is then stored, is one `movbe` with the memory.
`clmul` is a `movq` for each operand, `pclmulqdq`, and a `movq` and a `pextrq` back. It leaves the flags alone, so a chain of carries passes it.
So does `crc32`, one instruction whose word may lie in memory.

**Four words in a register.** A CPU `u32x4` is one `xmm` register (SSE4.1, below x86-64-v3's floor) and two slots when it is spilled
(`X64/Packed.cs`); every other vector is still its lanes. Operators have their packed instruction; what has none, such as a
division, goes lane by lane. Four lanes just read from one or two vectors are one `pshufd`, `shufps` or `palignr`. A call passes the lanes
as four integers. The SHA extensions' steps read `xmm0`, so a function that packs keeps no value there.

**Inlining.** A call is replaced by its callee's body in the CPU code of an image or a program, after checking, so every range
the checker proved stands. Sizes are in operations as the budget counts them (`spec/budget.md` §2), each once, however often it runs:

| The body | Goes in |
|---|---|
| 8 operations or fewer | always: the call costs as much |
| up to 256 | where all its calls together add 16 or fewer, a call of a function used nowhere else adding none |
| over 256, or with a `stack` buffer | never: a buffer stays in a frame that ends with its call |

A caller past 2,048 operations takes only the first kind, which bounds the allocator's work. A call of an import stays in an image, since
the plan binds it and may bind it anew; in a program every binding is final, so there it inlines like any other. The functions an image
is entered by keep their names, signatures, frames and unwind rows. The plan's tick operations and stack count the code that runs.
The limits are from a sweep on std's SHA-256 and P-384 and the stub: higher ones made the stub up to twice as large and nothing faster.

**Range proofs** (`spec/lang.md` §4). A counted loop stops at the earlier of its exclusive end and its first value
plus the bound. In `for i: i8 in -128..127 bound 200` the counter reaches 71, even though the last step from the start is 199.
For a divisor made by `sat(u8(x))`, guard the result or prove `x` positive. A negative `x` becomes zero.

**Bounds.** The reader stops at the first chunk over 1,048,576 UTF-16 units. A compile reports at most 200 diagnostics
across all files and modules. A session caches syntax for current sources and products for 64 modules (or twice the
current module count if larger). The managed heap stops at 512 MiB.

**Types between modules** (`spec/lang.md` §10). A struct, enum or set is its home module, its name and its shape (`Front/Types.cs`,
`Ty.Record` and `Ty.Enum`), so the checker tells two modules' apart and PIR never hears of them: a reference is a `ptr`, an enum its
number, and the PIR text of a module is what the same offsets and numbers written by hand give. `Products/Interface.cs` writes
what importers check against: every type the exports rest on, once, then the constants' values. A table taken from another module is
a copy in the importer's image, named `Module.table`, and a program that links both has one.

**A `match`** tries up to 16 names in the order of its arms, as ifs. Past that it finds the number by halving and then the arm by its place,
so its time and its nesting grow with the logarithm.

## What each pass assumes

A pass is right because of things it does not check. Whoever changes one, or what comes before it, keeps these or changes them here too. `bootstrap/Laws/planted/passes.txt`
has a bug for most of them, and `Laws/X64PassLaws.cs` a law.

| Pass | Assumes | What makes it true | Put to it by |
|---|---|---|---|
| `Unroll` | a loop without a `while` runs exactly to its bound | `spec/pir.md` §3.1, and the interpreter does | `x86/programs` |
| | half the turns of two are all of them, and an index two on does not wrap | only an even bound is halved, and a bound is at most 2^32 − 1 (`PIR07`), so the last sum is the bound | `x86/loops-at-the-types-ends`, `x86/loops-of-the-greatest-bound` |
| `Exits` | which arm is which | an arm is named by its place, then or else. PIR's records compare by what they hold, so `==` on a region asks whether it reads the same, never whether it is the same | `x86/arms-that-read-alike` |
| | what goes before both `if`s gives the same there | it only computes, and from nothing the first `if` gives; it ran on every way through already, so its proofs hold there. A read or a write between them stays between, and is copied only for a second that asks the same condition | `x86/programs` |
| `Values` | equal operations on equal operands are equal | no read of memory is ever numbered. A proved sum and a wrapping one are the same where both run | `x86/memory-in-order`, `x86/programs` |
| | a wider word is the same number and the same register | every register holds its value extended to 64 bits by its type | `x86/forms` |
| | an address is a base, a count times a scale and a constant, modulo 2^64 | a sum or product of fewer than 64 bits is followed only where it was proved not to wrap | `x86/loops-at-the-types-ends` |
| | what moves out of a loop may run where the loop's conditions do not hold | it is address arithmetic, which faults at nothing and rests on no proof. A read never moves up, in this pass or any other | `x86/reach-waits-for-its-condition` |
| | an address that a loop carries keeps step with its count | the count's next value is its own sum with a constant, made in the body itself and not in an arm, so each turn adds it once | `x86/loops-at-the-types-ends` |
| the selector | a condition held back for its one jump still reads what it read | values never change; a register that a loop carries does, and only at the end of the turn, after the turn's conditions | `x86/programs` |
| | reversing a jump preserves the comparison's answer for unordered operands | an ordered relation and its opposite are both false for NaN. Reverse the branch on the original result | `x86/unordered-loop-exits` |
| | code selected twice is selected from nothing of the first time | what follows an `if` that ends a turn is selected for each arm. Each name is then written again in `values`, `deferred` and `addresses`, and `Reach` first takes out the other arm's address. `Values` joins most chains of offsets, so this shows only where two steps together pass 2^30; a `Values` that joined fewer would make it common | `x86/addresses-of-each-arm` |
| | a value that comes to its last number has counted the turns | the sum is proved. Were it one that wraps, the answer would be the same: the first and the last number are of its type and each turn's lies between them, so no such sum wraps | `x86/loops-at-the-types-ends` |
| `Joins` | a read may be made later | it has one use and moves down to it, never past a label or what changes its address. A write, call, atomic or zeroed buffer stops it, as does another read in node code (`spec/pir.md` §3.4). Only `lookup` has a proof that the read stays inside an immutable table, so only it may pass those memory operations. A raw index from a table can reach writable memory | `x86/index-beyond-a-table`, `x86/memory-in-order`, `x86/programs` |
| | an operation may read memory for a register | it reads that operand once and exactly as wide as the word it was (`Operation.Takes`), and of two it reads the earlier first (`Slots`) | `x86/forms`, `atomic/` |
| `Flags` | the carry flag outlives what stands between two steps | loads, stores, moves, addresses, `mulx` and `clmul` leave the flags alone | `x86/long-sums`, `x86/long-multiply`, `x86/wide-integers` |
| the allocator | two ranges that never meet may share a register, also where one lies in the other's hole | liveness is exact for each block, and an operation n reads at 2n and writes at 2n + 1, so a result may take the register of an operand that ends there. The emitter therefore asks of every result whether it stands in an operand, or in an operand's address, that is still to be read (`In`) | `x86/programs`, every call watched |
| | `rdx` is free where it is given out | `Emitter.TakesRdx` names each operation that writes it, and the emitter throws where one does that is not named | `x86/programs` |
| | an address is a register and 32 bits | a buffer already has a displacement from `rbp`, a table or cell one from `rip`. `Memory` forms the excess in a register, counting each word of a pair or vector separately. After allocation `AddressOf` adds the frame offset too and counts from `rsp` if the sum falls below −2^31 | `x86/far-from-a-buffer`, `x86/last-word-over-the-edge` |
| | stack slots and buffer positions fit a displacement | `Frame` counts in 64 bits before narrowing. Saved registers, spills, buffers, padding, outgoing slots and the two frame words together must fit a positive signed 32-bit size (`R008`). The stack pointer stays fixed throughout the body | `x86/last-word-over-the-edge`, `x86/stack-probes` |
| the emitter | the flags of a condition stand until they are asked | between lie only moves and `lea`; a constant 0 is moved and not made by `xor` | `x86/programs` |
| | a path out of the way may run after its operation | it works on the scratch registers it was left and reads no operand again | `x86/fixed-random`, `x86/forms` |
| | a label passed over is asked by nobody | each jump to a jump was sent on to where that one goes (`Reached`) | `x86/programs` |

## Laws

`front/` (the language, one planted error per diagnostic, its fix applied until the program checks, damaged files, references
and arrays at their descriptor's offsets, proofs put to the interpreter), `types/` (what modules export: types over three modules, what
rebuilds what, images that disagree, a running node whose shared struct changes), `enums/` (numbers with and without names, `match`, sets, and
each way an edit changes the names of what runs), `pir/slice-lowers-to-shape`, `x86/` (the arithmetic
vectors, random operands and random programs against the reference evaluator and interpreter, every call watched for a lost
register, buffers of every size to 256 bytes, vectors of four words with every choice of lanes, the SHA extensions against the SDM's definitions, 128-bit integers against .NET's, rotates, byte order and bit counts against `BitOperations` and `BinaryPrimitives` (on the GPU too, `gpu/bits-readback`), a four-word product against the instructions one
would write by hand, calls, thunks, probes, walks, the golden trace from mapped images), `atomic/` (the operations
against `Interlocked`, under contention, and the store-buffer litmus), `products/` (the
plan vectors with the model's hashes and counts, world and node, migrations, imports, programs), `inline/` (the model, imports, arms
that constants make dead, the budget's count), `serve/`, `measure/`. Each random program also runs inlined.

**What the generators reach**, measured on 2026-12-19 and not guessed. `dotnet-coverage` (Microsoft's, a tool outside the build) counts the lines
a law runs: `dotnet-coverage collect -f cobertura -o out.xml "dotnet Puck.Laws.dll x86/programs"`.

| Law | Tries | Reaches |
|---|---|---|
| `x86/forms` | every form an instruction has in CPU code (operation, mode, kind, lanes, broadcast, conversion), found by asking the verifier, with and without a constant, at the ends of its types | all 3,768 forms, 10,099 with their constants |
| `x86/programs` | how instructions lie together: nested control, calls, more values than registers, four words in a register, floats, tables, atomics, deep frames, calls by address; and the shapes the passes look for: things computed again, arms that read alike, loops of 16 turns and more, counts that pass their type's end, words widened before use, arms that must never reach memory, and addresses that are a buffer on one way and in a register on the other, with steps past 2^30 and to 2^31 | all of `Unroll.cs` and `Allocator.cs`, 99% of `Values.cs` and `Joins.cs`, 98% of `Exits.cs` and `Machine.cs`, 96% of `Emitter.cs`, 95% of `Wide.cs`, 87% of `Packed.cs`. With the other laws of `x86/` and `front/`: all of `Wide.cs` and `Packed.cs` and all of `Emitter.cs` but one line. The coverage run predates the displacement laws. It missed, beside refusals, an address 2 GiB past its base, and a constant that breaks a proof in code that never runs |
| `front/ranges-*` | the checker's range arithmetic over every pair of small intervals and every value in them | every operation; most bounds are the least possible |
| `front/proofs-hold` | ticks over state, and node code over arrays in memory, written in the language: two modules, the one with the other's enum, set, struct, constants and functions | all 52 ways the checker narrows a range, each with a value at both of its ends; each `match` is asked again with `==` |
| `front/flow` | trees of `if`, `for`, `while`, `match`, `break`, `continue`, `return`, `and`, `or` and calls, against C# that walks the same tree by a reading of `spec/lang.md` of its own, since the interpreter and the code both start from what the lowering made | which statement runs, how often and in which order, for every kind of statement and each way out of it |
| `spirv/forms`, `spirv/values` | the GPU subset (`spec/pir.md` §6) | all 740 forms, every line of `SpirV/Lower.cs` but its refusals |

The two-arm addresses showed two miscompiles that the law had run past, so they are counted: 1,000 programs of `x86/programs` hold 842 such addresses, in 414 of them. In 95 of the 1,000 the
`if` ends a loop's turn with a register in the first arm, a buffer in the second, a near step and then a far one, which is what either miscompile takes. Each distance is stored where
the law compares memory; before it was, the shape was there and the wrong address seen by nobody.

`x86/last-word-over-the-edge` places the actual source and destination in small arrays and moves the arguments back by the full
distance. The selected addresses are checked before the first native copy. It also returns twelve scaled addresses across a call,
compares the spills and inspects the displacements and unwind rows of frames too large to run.

`spirv/values-shown` asks which definitions would give a different observable answer if changed. An input that never reaches
the definition cannot tell, since execution is identical up to its first visit. Only reaching inputs replay it. Each replay
reuses an integer calculation only if the same instruction sees identical inputs in every lane. Unreached definitions still
count in the total. The law judges one batch of seed 5, where 3,628 of 6,509 show. Four batches showed 14,241 of 26,207, the
same as replaying every case.

In `front/proofs-hold` a wrong range is caught at the value that leaves it and not only where it spoils a result: `Lowering.Believed` makes PIR with a `prove` on every value an
expression gives, by the range the checker believed, and the interpreter refuses the first that is false. The law prints how often a value came to
each end, since a bound that none comes to could move unseen.

`products/plan-*` first checks the compiler's derived tick operations, frame operations and stack bytes
(27, 12, 32 for the slice, constant and colour edits, 32, 12, 48 with spin). It then compares every byte
using the format model's image and shader names and its counts of 40, 60 and 256 (`spec/budget.md` §2).
The golden state hashes likewise use the vectors' simulation plan identifiers. `x86/component-tick` checks
a second spelling of the motion rule directly against the fixed evaluator. `x86/vectors-stream` exercises
PCG32 as integer code with the field digest from Formats. The language has no stream field type yet.

The full run includes the generated source and PIR programs and the measurements. `--fast` skips every law marked `Slow` unless
`--require` names it: the fixed seeds of those programs (`front/proofs-hold`, `x86/programs`), all of `measure/`, `std/`'s SHA-384, P-384 and bench laws, `release/`'s tool and signing laws, `runner/writes-in-one-place`, and each law that runs a whole stub, node or device.
The parser's nesting limit and typed branch fixups follow lessons from the old Puck
(`src/Puck.Transpiler/Parsing/PuckParser.Expressions.cs:15` and
`src/Puck.AdvancedGamingBrick.Forge/ThumbEmitter.cs:59`).

## Measured

On the lead's PC (Ryzen 7 7800X3D, Windows 11 26300, .NET 11.0.1), 2026-12-18, the machine otherwise idle (1 to 2% CPU).

**Emitted code against RyuJIT** (law `measure/x86-against-ryujit`): the same work in C# written straight from `spec/arithmetic.md`
(`bootstrap/Laws/CodeQuality.cs`), each side a loop of its own, RyuJIT timed once it has reached its last tier. Nanoseconds per
operation, the median of 41 trials and its 10th to 90th percentile, the middle one of three runs. A record, not a bar.

| Work | puckc | RyuJIT | Ratio (three runs) |
|---|---|---|---|
| `fixed64` add, the vectors | 0.87 (0.86 to 1.01) | 1.28 (1.27 to 1.32) | 0.52 to 0.70 |
| `fixed64` mul, the vectors | 1.50 (1.48 to 1.53) | 2.53 (2.53 to 3.09) | 0.53 to 0.60 |
| `fixed64` div, the vectors | 1.68 (1.67 to 1.68) | 4.80 (4.63 to 6.45) | 0.34 to 0.43 |
| the slice's tick | 7.59 (7.41 to 7.71) | 15.32 (15.28 to 15.73) | 0.49 to 0.51 |

Under WSL on the same PC the tick's ratio is 0.47.

**The scope of the RyuJIT numbers.** The four-machine review's 0.45 to 0.54 measures just the tick against
`CodeQuality.Straight.Tick`, including its general `Int128` arithmetic. That range says nothing about the other kernels,
tuned C#, or the 1.2× target against clang. The older std ratios mix code generation with differences in algorithms,
platform libraries, processor features and inlining. In particular, the 9.3× P-384 figure in
[`src/std/README.md`](../../src/std/README.md) predates inlining.

### M9 against clang

Run from `experimental/vNext`. Only the byte check needs a C compiler. The timing law compares results even on hosts
without a compiler. A slow ratio is reported and never fails the law.

```
dotnet run --project bootstrap/Laws -c Release --no-build -- measure/clang-bytes
puck lease quiet --holder vnext-m9 -- dotnet run --project bootstrap/Laws -c Release --no-build -- measure/x86-against-clang measure/x86-compile-cost
```

The [C source](../Laws/M9/kernels.c) follows [arithmetic §2](../../spec/arithmetic.md), the
[slice](../../worlds/slice/slice.puck), and [three engine loops](../Laws/M9/engine.puck). The
[SHA code](../Laws/M9/sha.h) follows [FIPS 180-4](https://csrc.nist.gov/pubs/fips/180-4/upd1/final) and Gulley et al.,
*Intel SHA Extensions* (2013). The [public verifier](../Laws/M9/p384.h) follows
[FIPS 186-5 §6.4.2](https://csrc.nist.gov/pubs/fips/186-5/final), [release §0](../../spec/release.md) and std's
algorithm. Both use six 64-bit limbs, CIOS Montgomery multiplication (Koç, Acar and Kaliski, 1996) for both moduli,
Fermat inversion and Shamir's trick with [Jacobian dbl-2001-b and add-2007-bl](https://www.hyperelliptic.org/EFD/g1p/auto-shortw-jacobian-3.html).
The standardized constants and Montgomery residues are transcribed from std's tables. Both verify the 1,108 signing
bytes of `manifest-1.txt` under the certificate's public key, including the hash, low-S rule and point check.
Both reject the changed message. This C implements only the test's public-data operations.

**Rebuild.** From `bootstrap/Laws/M9`, clang 19.1.6 (here in `C:\Program Files\LLVM\bin`), one command per object.

```
clang --target=x86_64-unknown-linux-gnu -std=c17 -O2 -march=x86-64-v3 -ffreestanding -fPIC -fvisibility=hidden -fno-strict-aliasing -mno-red-zone -fno-omit-frame-pointer -fno-ident -Wall -Wextra -Werror -c kernels.c -o clang.elf
clang --target=x86_64-unknown-linux-gnu -std=c17 -O2 -march=x86-64-v3 -ffreestanding -fPIC -fvisibility=hidden -fno-strict-aliasing -mno-red-zone -fno-omit-frame-pointer -fno-ident -Wall -Wextra -Werror -fno-vectorize -fno-slp-vectorize -c kernels.c -o scalar.elf
```

The two files are ELF64 relocatable objects. The only C calling convention needed inside either is the integer
subset of System V shared with [ABI §1](../../spec/abi.md). [Clang.cs](../Laws/M9/Clang.cs) binds local PC32
and PLT32 references, uses `Native`'s RX text and read-only tables, and gives both sides the same generated
Win64 or System V inbound thunks. No OS image loader, C runtime or linker is involved. The byte law compares
the entire objects when it finds 19.1.6 on PATH or in the standard LLVM directories. Else it reports
`not run`. The SHA target attribute is local to `by_instruction`, entered only on CPUID leaf 7 EBX bit 29.
Disabling automatic vectorization leaves those explicit instructions enabled.

**What is comparable.** There is no `restrict`, and type-based alias analysis is off. Buffers are disjoint except for
in-place state and the left operand of field multiplication. Clang can test disjointness at runtime for its vector loops.
Both sides assume valid fixed inputs and ordered clamp limits. The PIR loop supplies the same nonzero proof that the C
division requires. C uses exact signed 128-bit sums and products, unsigned wrapping words, and arithmetic signed right
shift as implemented by clang. The guarded `divq` is explicit since C's general 128-bit division would require a runtime
helper. All signed intermediates fit, including conversion of −32768. The checker knows the item index is in range,
yet separate field accesses each recompute the address. It proves shift counts valid in the verifier, yet division and
remainder by 64 survive. Those facts do not prove that arbitrary pointer buffers are disjoint.

**Work per unit.** The five PIR loops cycle all valid Q48.16 cases of their operation (including every snorm vector)
out to 2,048 elements and check against the file's answers. Each tick calls the real slice body with stick
(12345, −32767) and advances the same state, 2,048 calls per batch on both sides. The engine cases update 2,048
12-byte records with seeded flags, parse 768 length-prefixed records with 2–10 bytes per payload and sum their
little-endian tags, and multiply 256 pairs of 2×2 matrices with rounding and saturation at each operation.
Truncation, short tags and empty input are checked separately. SHA-256 compresses 64 blocks from a zero chaining
state, by word or SHA instructions. SHA-384 hashes 4 KiB including padding (std's streaming implementation versus
a one-buffer C hash). The field test chains 2,048 Montgomery products starting with the certificate coordinates as
residues, checking the first against `BigInteger`. Its per-call boundary cost is common to both sides.

**Timing.** [AgainstClang.cs](../Laws/M9/AgainstClang.cs) pins the measuring thread and restores its mask.
Each row gets one single-call check and 12 warm trials before 61 measured trials. Each trial rotates the order
of the three sides through the six permutations, restoring the starting bytes before each side and comparing all
outputs afterwards. Samples include identical managed call loops and inbound thunks. Ratios are the medians of
paired times. Brackets give p10 and p90. The bar is the first ratio column, puckc / default `-O2`.

2026-12-19, USUL-CUBE, Ryzen 7 7800X3D, Windows 11 build 26300, .NET 11.0.1, logical CPU 15, revision
`4f38ff8fa5e5d0cb8fc996384c74e5227ebfb5b6`. The quiet lease reported 0.89 background cores (5.6% of 16) over
30.2 seconds. Times in ns per unit. **Six of fourteen meet 1.2×**, including the tick. The largest misses
are verification, field multiplication and snorm conversion.

| Work | puckc | clang | Ratio | clang without auto-vectorization | Ratio |
|---|---|---|---|---|---|
| fixed add | 0.816 [0.788, 0.819] | 0.870 [0.868, 0.874] | 0.938 [0.904, 0.940] | 0.752 [0.749, 0.768] | 1.083 [1.051, 1.086] |
| fixed mul | 1.413 [1.408, 1.427] | 1.624 [1.617, 1.641] | 0.870 [0.860, 0.883] | 1.469 [1.465, 1.487] | 0.961 [0.958, 0.968] |
| fixed div | 1.701 [1.698, 1.727] | 1.446 [1.444, 1.466] | 1.176 [1.165, 1.188] | 1.446 [1.443, 1.464] | 1.176 [1.173, 1.185] |
| fixed clamp | 0.658 [0.639, 0.694] | 0.387 [0.385, 0.405] | 1.700 [1.652, 1.719] | 0.430 [0.428, 0.432] | 1.527 [1.481, 1.622] |
| snorm16 → fixed | 0.917 [0.912, 0.929] | 0.432 [0.430, 0.433] | 2.124 [2.119, 2.148] | 0.977 [0.973, 0.984] | 0.938 [0.927, 0.940] |
| Slice tick | 9.570 [9.517, 9.676] | 10.217 [10.156, 10.327] | 0.937 [0.924, 0.945] | 10.217 [10.156, 10.323] | 0.937 [0.927, 0.944] |
| Update / item | 0.823 [0.822, 0.862] | 0.420 [0.418, 0.420] | 1.965 [1.958, 2.054] | 0.453 [0.452, 0.455] | 1.820 [1.813, 1.901] |
| Parse / record | 1.894 [1.884, 1.904] | 1.090 [1.086, 1.099] | 1.735 [1.731, 1.740] | 1.090 [1.086, 1.101] | 1.735 [1.729, 1.741] |
| 2×2 product | 9.749 [9.554, 9.896] | 12.410 [12.345, 12.646] | 0.783 [0.761, 0.796] | 12.410 [12.337, 12.687] | 0.781 [0.764, 0.794] |
| SHA-256 words / 4 KiB | 16516.667 [16341.667, 16658.333] | 10825.000 [10708.333, 11041.667] | 1.525 [1.495, 1.541] | 10758.333 [10683.333, 10866.667] | 1.532 [1.518, 1.546] |
| SHA-256 instructions / 4 KiB | 1739.583 [1730.208, 1766.667] | 1735.417 [1726.042, 1771.875] | 1.002 [0.989, 1.018] | 1736.458 [1727.083, 1769.792] | 1.002 [0.983, 1.015] |
| SHA-384 / 4 KiB | 11087.500 [11018.750, 11206.250] | 7106.250 [7068.750, 7268.750] | 1.557 [1.525, 1.577] | 7068.750 [7031.250, 7100.000] | 1.569 [1.556, 1.581] |
| P-384 field mul | 112.695 [112.354, 113.721] | 51.367 [50.195, 52.441] | 2.195 [2.160, 2.243] | 51.172 [50.928, 51.758] | 2.205 [2.182, 2.218] |
| P-384 verify | 1169850.000 [1165350.000, 1182750.000] | 447600.000 [443400.000, 454200.000] | 2.614 [2.581, 2.660] | 445700.000 [441800.000, 450250.000] | 2.625 [2.600, 2.652] |

A second observation of run-to-run variation comes from the earlier quiet run on `4006a3e060`. Its 33 emitted
function bodies were identical. The tick ratio was 0.859 [0.852, 0.870], field multiplication 2.214 [2.123, 2.252]
and verification 2.619 [2.590, 2.648]. The same eight exceeded 1.2×. That run's sandbox could see only part
of the host's background load. The table uses the run with host-wide accounting.

### Where the eight misses spend time

[The hot paths](../Laws/M9/loops.s) are the actual instructions in execution order from `llvm-objdump -d --no-show-raw-insn`, with branch destinations and RIP symbols normalized for
[llvm-mca](https://llvm.org/docs/CommandGuide/llvm-mca.html). The comments give hex offsets from the puckc
function or clang's `.text`. For new puckc bodies set `PUCK_M9_DUMP=1` on the comparison law, decode the final
hex field of each `M9` line to `body.bin` and wrap that function, then disassemble both objects.

```
llvm-objcopy -I binary -O elf64-x86-64 --rename-section .data=.text,alloc,load,readonly,code body.bin body.o
llvm-objdump -d --no-show-raw-insn body.o clang.elf
llvm-mca -mtriple=x86_64 -mcpu=znver4 -iterations=100 loops.s
llvm-mca -mtriple=x86_64 -mcpu=znver2 -iterations=100 loops.s
```

Each pair below is **puckc / clang**. Columns give instructions and modeled block reciprocal throughput in
cycles per unit, dividing by the work per loop. For clamp and snorm clang takes the disjoint path, 16 and 8
elements respectively. Update takes alternating active and inactive records (2 and 4 items), parse a valid
record, schedules 1 and 2 words. The Montgomery region covers a full outer step including both inner loops.
Verify shows a scalar step with both bits set. The extra division row uses a non-saturating result rounded down.

| Region and unit | Instructions | Zen 4 | Zen 2 |
|---|---:|---:|---:|
| clamp / element | 19 / 5 | 3.3 / 1.0 | 5.0 / 1.69 |
| snorm / element | 23 / 7.38 | 4.3 / 1.75 | 5.8 / 1.91 |
| update / item | 23.5 / 3.75 | 3.9 / 0.83 | 6.5 / 1.33 |
| parse / record | 51 / 19 | 8.5 / 3.2 | 13.3 / 4.8 |
| SHA-256 schedule / word | 53 / 18.5 | 8.8 / 3.1 | 14.5 / 4.9 |
| SHA-256 / round | 53 / 44 | 8.8 / 7.3 | 14.0 / 11.5 |
| SHA-384 schedule / word | 53 / 18.5 | 8.8 / 3.1 | 14.5 / 4.9 |
| SHA-384 / round | 54 / 46 | 9.0 / 7.7 | 14.0 / 12.0 |
| field mul / Montgomery step | 327 / 87 | 56.5 / 19.5 | 89.0 / 25.0 |
| verify / bit, caller only | 67 / 23 | 52.0 / 3.8 | 100.0 / 5.8 |
| fixed div / element | 41 / 36 | 17.0 / 17.0 | 41.0 / 41.0 |

These are resource bounds. They omit branch prediction, caches and the cost of loop-carried dependencies.
In particular mca warns about calls and assumes a 100-cycle call latency. The verify row excludes the called
arithmetic and cannot predict total verification time. The Zen 2 column is a model only. A Deck run is still needed.

* **Clamp and snorm.** Clamp spends five instructions forming `p + i*24`, then three loads and two serial
  compare/move pairs. Clang advances a pointer and blends packed comparisons. Even with vectorization off,
  its unrolled loop wins by 0.228 ns/element. Snorm is different. Our magnitude, clamp, bias, shift and
  sign restoration beat scalar C, but clang uses parallel `vpmaxsw`, `vpmuludq`, shifts and blends.
* **Update and parse.** The active update computes `i*12` four times. Clang tests memory directly and
  adds to the field in place, advancing 48 bytes per four records. The parser's next address depends on
  the current length on both sides. Ours reloads the base three times, reads two bytes separately, multiplies
  by 256 and carries the early-return flag and result around the loop, including frame slots. Clang uses one
  `movzwl` for the tag, direct branches out and no frame traffic in the loop.
* **Portable SHA.** Each new schedule word costs five index multiplies and five reloads of the schedule
  base in both hashes. Clang uses scaled frame operands and carries a word into the next pair. In the rounds
  our ten allocatable GPRs leave eight fixed-offset frame references per round, including the base reload and
  the copies at the back edge. Clang has two for SHA-256 and one for SHA-384, plus indexed schedule data.
  It folds loads into adds and uses `andn` for choose. The previous round feeds the next rotations and sums,
  so latency still matters once the schedule gets cheaper. SHA instructions remove most of that difference.
* **Field and verify.** Both multiply with `mulx` and propagate carries. We keep the temporary limbs in memory,
  multiply indices by eight and iterate the 6- and 5-step loops. Clang unrolls those loops and promotes the
  temporary, even though register pressure still costs it 18 fixed frame references per outer step. Our verifier
  divides by 64 four times per bit to get two word indices and two remainders. Clang shifts and tests bits.
  The much larger cost is down the calls. For example our doubling body has 27 static call sites, clang's 9.

### Ranking for the next change

**Measured gaps.** One verification costs 722.25 µs more and one field product 61.33 ns more. SHA-256 by
word costs 5.69 µs more per 4 KiB and SHA-384 3.98 µs more. Over one input batch snorm loses 0.99 µs,
update 0.83 µs, parse 0.62 µs and clamp 0.56 µs. These are differences of time medians. The SHA instruction
path, tick, matrix and fixed add, mul and div all meet the bar. The workload mix in a game is unknown.

**Attribution estimate.** Count a verification once, without adding the field benchmark to it. For this
signature `popcount(u1 | u2) = 294` using the public verification scalars of FIPS 186-5 §6.4.2. The usual path
takes about 9,163 Montgomery products. Count 384 doubles × 8, 294 adds × 16 (the initial G + Q balances the
first addition to infinity), two powers with 768 squares and 288 + 318 multiplies, and 13 more for checks,
conversions and output. Scaling the isolated field gap gives about **562 µs**. The remaining **160 µs** includes
point temporaries, calls, reductions, bit extraction and differences between isolated and in-context products.
This estimate assumes similar product costs for the two moduli and no exceptional point additions.

To separate the largest causes, weight that 562 µs by excess instructions in the Montgomery step. Of the
240 extra instructions, about 124 form addresses (puckc hex 4a–5c, 70–8e, fa, 117–12d, 13d–14a and 15f–16d,
including base reloads), about 62 are extra counter and back-edge work, and the balance includes temporary
loads, stores, copies and carry handling. Instructions cost different amounts and overlap. Use these weights to rank experiments. Their savings would overlap. The middle ranks can swap. No pass below was implemented or timed.

| Rank and cause | Estimated cost exposed in this mix | Published method and incremental compile work |
|---|---|---|
| 1. Repeated address calculation and missed memory operands | ~290 µs in verify alone. Also the SHA schedules, update and clamp | [LLVM loop strength reduction](https://llvm.org/doxygen/LoopStrengthReduce_8cpp_source.html) and local value numbering of pure expressions. One map per block, fold base + scale + displacement before allocation. Budget up to one selection walk (~43 µs) on a tick-sized candidate. |
| 2. Small counted loops | ~145 µs in verify, plus loop overhead in both schedules | [LLVM loop unrolling and scalar replacement](https://llvm.org/docs/Passes.html). Expand only small constant trips whose temporaries become scalar. Selection and allocation grow with the copies. A second tick's worth of operations costs roughly 182 µs through emission. The slice tick has no such loop. |
| 3. Limb traffic, carry chains and register pressure | ~126 µs in the product estimate, also part of the 160 µs residual and the combined 9.67 µs SHA gap | Promote nonescaping constant-index buffers, then [Wimmer and Mössenböck's interval splitting](https://ssw.jku.at/Research/Papers/Wimmer05/) at loop boundaries. One more allocation's work (~73 µs) for a tick-sized function with spills. Watch for longer live ranges after unrolling. |
| 4. Point helpers, constant division and control flow | Within the 160 µs residual. Four divides × 384 bits × 13 modeled Zen 4 cycles/divide is only ~20,000 modeled cycles of resource demand. Parser control and loads together expose 0.62 µs. | [LLVM SROA, jump threading and CFG simplification](https://llvm.org/docs/Passes.html) before allocation. Fold unsigned powers of two during selection ([Granlund and Montgomery](https://gmplib.org/~tege/divcnst-pldi94.pdf)). One use/branch walk (~43 µs), constant work per divisor. Check every unchecked memory operation stays dominated by its guard. |
| 5. Missing automatic vectors | Snorm loses 0.99 µs per batch, clamp's two clang modes differ by only 0.088 µs. Disabling vectors hurts neither portable hash materially. | [LLVM loop vectorization](https://llvm.org/docs/Vectorizers.html) with dependence checks and disjointness guards. At least a dependence walk and a second body for versioning (~43 + 182 µs at tick size), zero body copies for the loop-free tick. |

**Compile-time scale.** `measure/x86-compile-cost` on the same quiet run used the actual slice tick's 33 machine
operations and 29 virtual registers, 32 warm batches then 61 batches of four. Selection took 42.5 µs [41.7, 48.2],
allocation 73.2 [71.1, 78.1], emission including allocation 139.9 [137.8, 163.8]. These are standalone warm
stage costs. The estimates above use them as units of work, without assuming an extra pass is free. Even one
extra full selection and allocation would take the historical 0.2 ms x86 median to about 0.32 ms. Screen out
non-candidates before building analysis data and repeat the ten real saves below before accepting a pass.
The existing 3.1–3.5 ms median and 5.2 ms maximum from waking are the comparison, alongside the 100 ms target.

**Instruction-width correction.** `x86/u32-instruction-width` caught `48 03 fe 8b ff` for wrapping u32 addition.
The 64-bit add required a separate truncation. Wrapping u32 add, subtract, multiply and u32 complement now
write 32-bit destinations, which zero the upper half directly. The portable SHA-256 body fell from 1,062 to
1,011 bytes. The table includes that correction.

### Earlier std measurements

**std, before and after inlining** (law `measure/std`: the median of 41 trials, 10th to 90th percentile in brackets, the middle one of
three runs; the same PC at 5 to 20% CPU from other work). No source changed between the columns.

| Work | Every call made | Inlined | .NET (the platform's own) |
|---|---|---|---|
| SHA-256 of 4 KiB, in the law runner | 70.5 us (70.0 to 71.7) | 23.2 us (23.2 to 23.3) | 1.9 us (1.9 to 1.9), by the SHA instructions |
| the same in a linked program | 44.5 us (44.4 to 44.6) | 23.4 us (23.2 to 23.7) | |
| P-384 verification, in the law runner | 2,183 us (2,167 to 2,196) | 1,160 us (1,153 to 1,175) | 204 us (202 to 205) |
| the same in a linked program | 1,584 us (1,517 to 1,628) | 1,117 us (1,107 to 1,138) | |

`Puck.Laws.exe` runs with a hardware shadow stack, since .NET marks its hosts for one (CET), and there each call and return costs more: run as
`dotnet Puck.Laws.dll`, the runner gives the linked program's 46 us. The slice's tick and the fixed-point vectors make no calls, so
inlining left their code, and their times above, as they were.

**No shadow stack yet.** A program `puckc link` makes is not marked CET-compatible, so Windows runs it without a hardware shadow stack. The
code would hold under one: a call's return address is only ever used by its own `ret`. The cost is on calls and returns, on this PC 1.5 times the
time of code that did little else (the 46 to 70 us above, uninlined) and nothing measurable once the calls are inlined
(23.3 against 23.5 us). Whether to mark programs is a later decision.

**std's SHA-256 since** (law `measure/std`, the same 4 KiB, medians as above): native rotates and `movbe` took the portable path from 23.4 to
16.7 us (16.6 to 17.0) for its 64 blocks, and the SHA extensions do them in 1.68 us (1.67 to 1.72). `Sha256.hash` takes 1.79 us (1.78 to 1.80)
with its padding and bookkeeping, beside .NET's 1.85 (1.84 to 1.86). `Cpu.features()` chooses the path once and keeps the answer in a cell.

**Product sizes.** Bytes with the same sources on Windows, before the passes and after the displacement and read-order fixes.
The stub uses `puckc link` with `StubLaws`' test root and release arguments. For the other rows,
`puckc compose src/std src/node src/os src/gpu worlds/slice` gives one plan per target.
Count each distinct x86-64 PKM named by that plan once, including its headers and data. Plan bytes are separate.

| Product | `b343a70858` | `3b5dabe010` | Plan at both |
|---|---:|---:|---:|
| Windows stub (PE) | 214,528 | 155,648 | — |
| Linux stub (ELF) | 229,344 | 167,904 | — |
| Windows node (17 images) | 221,100 | 170,576 | 3,093 |
| Linux node (17 images) | 218,916 | 168,988 | 3,071 |
| Slice (one image) | 1,228 | 1,208 | 481 |

**Edit to products** (`puckc serve`, ten saves of the slice's constant, three runs of ten): 3.1 to 3.5 ms in the median and 5.2 ms at
most from waking to the plan written, against the 100 ms target; 4.4 to 5.2 ms in the median and 12.5 ms at most counted from the
file's write time. By stage, median and worst: read 0.2, 0.3; parse 0.05, 0.13; check 0.3, 0.6; lower 0.4, 2.4; x86-64 0.2, 0.5;
SPIR-V 0.5, 1.0; image 0.1, 0.3; compose 0.2, 1.7; write 0.9, 1.1. `spirv-val` is not in these (open: publication does not run it yet; only the laws do).

On the shared USUL-CUBE (Ryzen 7 7800X3D, Windows, .NET 11, CPU sampled at 26% before and 52% after), three fresh
sessions per revision interleaved in `Confined` made the same ten edits as `serve/edits`. At `3b5dabe010` the medians
were 5.30–6.27 ms from waking (max 10.05), 5.71–6.90 from the write (max 11.91), 0.33–0.40 in x86-64 and 2.76–3.24
writing products. At `b343a70858` the medians from waking were 6.06–8.22 ms (max 248.50, of which 227.13 in SPIR-V)
and 0.27–0.38 in x86-64. This measures a save on a busy machine. The variation between runs exceeds the difference
in median x86-64 time.
