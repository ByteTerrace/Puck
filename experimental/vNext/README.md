# Puck vNext

[Make a world](spec/author.md) · [Language reference](spec/lang.md) · [Engine contracts](spec/README.md)

The [selector](src/selector/selector.puck) starts the [stub](src/stub/README.md).
The stub loads the [node](src/node/README.md), which runs worlds and sends frames
to the [GPU executor](src/gpu/README.md). The [compiler](bootstrap/Compiler/README.md)
builds all of them from Puck source and [standard modules](src/std/README.md).

## Build and laws

Run from `experimental/vNext` so the replay laws can open `src/std/pads.puck`.
The standalone build uses the pinned SDK, this tree and no NuGet packages.

```text
dotnet build vNext.slnx -c Release
dotnet run --project bootstrap/Laws -c Release --no-build
dotnet run --project bootstrap/Laws -c Release --no-build -- --all
```

The default runs the fast set, in one to two minutes. `--all` also opens a
window for `played/run`. Use `-- --list` for names, `-- front/examples stub/`
to select laws or groups, and `--require gpu/` to require a device.

| Change | What to run |
|---|---|
| Checker diagnostics and fixes | `front/refused` |
| Copying saves and recovering a damaged record | `stub/copies-record` and `stub/record-every-byte` |
| GPU executor and shader results | `gpu/edits` and `gpu/values` |
| Window, stick, refresh, quit and resume | `played/run` (opens a window) |
| Hashes, signatures and fixed-point literals | [Reference laws](spec/vectors/README.md) |
| [Fixed formulas](spec/arithmetic.md#fixed-formulas) | `front/formulas` |
| Repeat a random case | Use the seed printed by a `-new` law, e.g. `--again x86/programs 7` |

An SDK patch can change [compiler identity](spec/plan.md#1-products-and-their-keys).
Include `.gitattributes` in standalone exports to preserve LF in compiler
inputs and signed messages.
