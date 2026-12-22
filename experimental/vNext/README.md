# Puck vNext

Puck vNext is a greenfield, pre-release language and engine. Language rules and file formats can change. Update sources and rebuild products together.

[Make a world](spec/author.md) · [Language reference](spec/lang.md) · [Engine contracts](spec/README.md)

The [selector](src/selector/selector.puck) starts the [stub](src/stub/README.md).
The stub loads the [node](src/node/README.md), which runs worlds and sends frames
to the [GPU executor](src/gpu/README.md). The [compiler](bootstrap/Compiler/README.md)
builds all of them from Puck source and [standard modules](src/std/README.md).

Run `puckc reference` here and open `out/index.md` to browse modules, exported names and functions by input or result type.

Landing messages give the reasons for changes under RIGHT (correctness), SIMPLE (ease of use), FAST (runtime speed) and NIMBLE (time to try an edit).

## Build and laws

The commands run from `experimental/vNext`. The laws find the tree from their own binary, so any directory works.
The standalone build uses the pinned SDK, this tree and no NuGet packages.

```text
dotnet build vNext.slnx -c Release
dotnet run --project bootstrap/Laws -c Release --no-build
dotnet run --project bootstrap/Laws -c Release --no-build -- --all
```

The build of `vNext.slnx` ends with [`puckc ahead`](bootstrap/Compiler/README.md#what-the-next-process-finds), which
compiles what the first `puckc run` needs before its world. A build of one project does not run it.

The default is the fast set, the gate of a landing. `--all` adds the rest, which holds no landing and runs beside the work: the prices,
the call records, the disk faults of the launcher, a GPU, a window for `played/run`, and each random law once more as `<name>-new`, with
more cases and a fresh seed.
Use `-- --list` for names, `-- front/cases stub/` to select laws or groups, and `--require gpu/` to require a device.

| Machine | Fast set | `--all` |
|---|---|---|
| desktop-4070 (Ryzen 7 7800X3D, 8 cores, 32 GB) | 110 s | 10 min 25 s |

Laws run side by side, one for each processor, and a law starts beside others only while the heap leaves room.
A law that runs out of memory beside others runs again alone. One that is late beside others goes on, and gets its
limit once more after they have ended: it is "not run" if it is still running then. Alone, its limit holds.
A law that passes prints its line and its own lines, those that begin with its name. One that fails prints all
that it wrote. Everything each law wrote is in `out/laws/said.txt` after the run.

| Change | What to run |
|---|---|
| Code of `src` that carries `example` or `property` | `puckc check <path>` and `front/examples` |
| What a `property` or `example` would miss | `puckc plant <path>`, which is no law |
| A program and what the check must say of it | a file in [cases](cases/README.md), `puckc check --each cases` and `front/cases` |
| Checker diagnostics and fixes | `front/refused` and `front/explained` |
| A rule that gives or narrows a range | `front/ranges-hold` |
| A whole state started over (`own = State()`) | `front/restart` |
| Functions and structs that leave a type open (`where T in any`) | `front/any-type` |
| Copying saves and recovering a damaged record | `stub/copies-record` and `stub/record-every-byte` |
| Build keys, and what a session keeps of each [function](spec/plan.md#pieces-of-a-function) between builds | `build/one-function` and `front/one-declaration` |
| What a running `serve` or `run` does with a save | `serve/saves` |
| What a command says when the process that an earlier one left answers it | `serve/standby` |
| What a first `puckc run` finds made by `puckc ahead` | `run/ahead` |
| How long each compiler stage takes | `puckc times`, which compares with [spec/times.txt](spec/times.txt) and flags a stage slower beyond noise; `--keep` replaces it |
| Loops on several cores: which are free, their ranges, and the team that runs them | `front/apart`, `cores/ranges` and `cores/machine` |
| A fault in the code of one world, while the other worlds of its node go on | `node/own-fault` |
| GPU executor and shader results | `gpu/edits` and `gpu/values` |
| A new member of `Arith`, `UnaryOp`, `Cmp`, `ConvertOp`, `Mode`, `Kind`, the machine `Code` or `PackedOp` | the build, then `x86/forms` and `x86/declared` |
| Window, stick, refresh, quit and resume | `played/run` (opens a window) |
| Calling conventions, hashes, signatures and fixed-point arithmetic | [Reference laws](spec/vectors/README.md) |
| Repeat a random case | Use the seed printed by a `-new` law, e.g. `--again x86/programs 7` |

An SDK patch can change [compiler identity](spec/plan.md#1-products-and-their-keys).
Include `.gitattributes` in standalone exports to preserve LF in compiler
inputs and signed messages.
