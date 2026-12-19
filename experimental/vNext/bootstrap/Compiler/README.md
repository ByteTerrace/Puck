# puckc

The bootstrap compiler: `.puck` sources to images, interfaces, shaders, frame programs and plans, each named by the hash
of its bytes, and programs for the OS to start. One session does it all (`Products/Session.cs`); the command line, `serve` and the
laws are its callers.

```
puckc check <path>... [--fix] [--json]    puckc build <path>... [--out dir]     puckc compose <path>... [--out dir]
puckc serve <path>... [--out dir]         puckc link <path>... --platform linux|windows [--subsystem gui|console] [--out file]
```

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
| check | `Front/Checker*.cs`, `Types.cs`, `Worlds.cs`, `Nodes.cs`, `Interfaces.cs` | one walk for names, types, effects, ranges (Moore's intervals, narrowed by conditions and loops) and definite assignment; fixes are edits |
| lower | `Lower/Lowering.cs` | structured SSA made directly (Braun et al.); an early exit is a flag, since PIR has none; unused values removed |
| inline | `Lower/Inliner.cs` | callees first (Scheifler); the model below; constants then folded by the reference interpreter's arithmetic |
| x86-64 | `X64/` | selection to operations on virtual registers; linear scan (Poletto and Sarkar) over dataflow liveness; a typed encoder with branch relaxation (Szymanski); thunks and frames from the ABI's one table; a 128-bit integer is two registers (`Wide.cs`), and its division a routine (`Routines.cs`) |
| SPIR-V | `../SpirV` | P2's, one module per stage |
| image, compose | `Products/Build.cs`, `X64/Linker.cs`, `Products/Compose.cs` | PKM or the executable writers' seam; plans with derived migrations |

Every frame begins `push rbp; mov rbp, rsp` and carries Windows unwind data made by the code that makes the prologue
(`X64/Emitter.cs`, `Frame`); law `x86/walk` walks emitted frames by `RtlVirtualUnwind` and by the `rbp` chain.

**Bits.** A rotate by a constant is `rorx` with an immediate, and any other `rol` or `ror` by `cl`, whose register is saved around it.
`bswap` of a word that was just loaded, or that is then stored, is one `movbe` with the memory.

**Four words in a register.** A CPU `vec4<u32>` is one `xmm` register (SSE4.1, below x86-64-v3's floor) and two slots when it is spilled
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

## Laws

`front/` (the language, one planted error per diagnostic, its fix applied until the program checks, damaged files, references
and arrays at their descriptor's offsets, proofs put to the interpreter), `pir/slice-lowers-to-shape`, `x86/` (the arithmetic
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
| `x86/programs` | how instructions lie together: nested control, calls, more values than registers, four words in a register, floats, tables, atomics, deep frames, calls by address | 98.5% of `Emitter.cs`'s lines, all of `Allocator.cs`, 98% of `Machine.cs` and `Wide.cs`, 88% of `Packed.cs`; the rest are foreign calls, `cpuid` and the SHA steps, which have laws of their own |
| `front/ranges-*` | the checker's range arithmetic over every pair of small intervals and every value in them | every operation; most bounds are the least possible |
| `front/proofs-hold` | ticks over state, and node code over arrays in memory, written in the language | all 50 ways the checker narrows a range, each with a value at both of its ends |
| `spirv/forms`, `spirv/values` | the GPU subset (`spec/pir.md` §6) | all 740 forms, every line of `SpirV/Lower.cs` but its refusals |

In `front/proofs-hold` a wrong range is caught at the value that leaves it and not only where it spoils a result: `Lowering.Believed` makes PIR with a `prove` on every value an
expression gives, by the range the checker believed, and the interpreter refuses the first that is false. The law prints how often a value came to
each end, since a bound that none comes to could move unseen.

`products/plan-*` first checks the compiler's derived tick operations, frame operations and stack bytes
(27, 12, 48 for the slice, constant and colour edits, 32, 12, 64 with spin). It then compares every byte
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
| `fixed` add, the vectors | 0.87 (0.86 to 1.01) | 1.28 (1.27 to 1.32) | 0.52 to 0.70 |
| `fixed` mul, the vectors | 1.50 (1.48 to 1.53) | 2.53 (2.53 to 3.09) | 0.53 to 0.60 |
| `fixed` div, the vectors | 1.68 (1.67 to 1.68) | 4.80 (4.63 to 6.45) | 0.34 to 0.43 |
| the slice's tick | 7.59 (7.41 to 7.71) | 15.32 (15.28 to 15.73) | 0.49 to 0.51 |

Under WSL on the same PC the tick's ratio is 0.47. The C# is the plain reading of the rules through `Int128`; a hand-tuned one would
be closer.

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

**Edit to products** (`puckc serve`, ten saves of the slice's constant, three runs of ten): 3.1 to 3.5 ms in the median and 5.2 ms at
most from waking to the plan written, against the 100 ms target; 4.4 to 5.2 ms in the median and 12.5 ms at most counted from the
file's write time. By stage, median and worst: read 0.2, 0.3; parse 0.05, 0.13; check 0.3, 0.6; lower 0.4, 2.4; x86-64 0.2, 0.5;
SPIR-V 0.5, 1.0; image 0.1, 0.3; compose 0.2, 1.7; write 0.9, 1.1. `spirv-val` is not in these (open: publication does not run it yet; only the laws do).
