# Puck vNext

[Make a world](spec/author.md) · [Language reference](spec/lang.md) · [Engine contracts](spec/README.md)

The [selector](src/selector/selector.puck) starts the [stub](src/stub/README.md).
The stub loads the [node](src/node/README.md), which runs worlds and sends frames
to the [GPU executor](src/gpu/README.md). The [compiler](bootstrap/Compiler/README.md)
builds all of them from Puck source and [standard modules](src/std/README.md).

## Build and laws

Keep this build standalone. Use the pinned SDK, sources under this directory
and no NuGet packages. Run from the repository root.

```text
dotnet build experimental/vNext/vNext.slnx -c Release
dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build
dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build -- --all
```

The default is the fast set. Append `-- --list` to list laws or give names and
groups after `--`, for example `-- front/examples front/refused stub/`.
Use `--require gpu/` to fail on a missing device.

| Change | What to run |
|---|---|
| Checker diagnostics and fixes | `front/refused` |
| Copying saves and recovering a damaged record | `stub/copies-record` and `stub/record-every-byte` |
| GPU executor and shader results | `gpu/edits` and `gpu/values` |
| The game as a player runs it: window, stick, refreshes, save, quit, resume | `played/run` (opens a window, 18 s) |
| Hashes, signatures or fixed-point literals | `xxh3/`, `std/` and `fixed/` against [reference answers](spec/vectors/README.md) |
| Fixed formulas, from the checker to the machine code | `front/formulas`, against big integers written from [the page](spec/arithmetic.md#fixed-formulas); functions for several types against the same written for each |
| Random inputs | Each `-new` law prints a fresh seed and the command to repeat it, for example `--again x86/programs 7` |

The root and standalone `global.json` pin the same SDK. A different SDK patch may change a compiler's code
and thus its identity ([plan §1](spec/plan.md)). `CompilerIdentity` excludes debug information so that
different Windows and Linux PDBs leave the compiler's identity alone. Include `.gitattributes` in a standalone
export to preserve LF in compiler inputs and signed messages.
