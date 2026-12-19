# Puck vNext

The next Puck, rewritten from the ground up. The rest of the repository is the old Puck: read it for knowledge, never
build or port it from here.

- `design/choice.md`: the core as chosen, each decision with its source. The experiments it rests on are finished and stand in
  history: `git show c9f1f55a3e:experimental/vNext/design/<path>`.
- [The spec](spec/README.md) defines the interfaces down to the byte. Worked examples live with their rules.
- `bootstrap/`: the C# bootstrap libraries and tools. `Formats` reads and writes every format of the spec and holds the
  fixed-point reference evaluator; `Pir` is PIR (records, text form, verifier, a reference interpreter) with the slice's
  tick and shaders as fixtures; [`Compiler`](bootstrap/Compiler/README.md) is `puckc`, the bootstrap compiler; `Laws` is the
  law runner.
- `Vulkan` writes the engine's [names for Vulkan](src/gpu/vulkan.puck) from Khronos's registry and a list of what the engine uses
  (`bootstrap/Vulkan/engine.txt`): `dotnet run --project experimental/vNext/bootstrap/Vulkan -c Release`.
- `SpirV` lowers verified PIR to SPIR-V. `Executables` writes the stub's ELF64 and PE32+ programs.
  `Crypto` and `Channel` provide signatures, publishing and the store.
- `src/` contains the code in the language. The OS starts the [selector](src/selector/selector.puck), which runs the
  [stub](src/stub/README.md), and the [node](src/node/README.md) runs the worlds. [Windows](src/os/win/README.md),
  [Linux](src/os/linux/linux.puck) and [headless](src/os/headless.puck) implement [Os](src/os/os.puck) for the
  [GPU executor](src/gpu/README.md) and the node. The modules share [`std`](src/std/README.md). `worlds/slice` is the
  first world.

## Build and laws

vNext has its own build: `Directory.Build.props` and `.targets` here import nothing from the repository root (with
`Directory.Build.rsp`, `.editorconfig`, `nuget.config` and `global.json` they stop every upward search), target
`net11.0`, treat warnings as errors, build deterministically on each OS, and take **no NuGet packages at all**: the targets refuse
any package reference, any project reference and any source file outside `experimental/vNext`.

Build once from the repository root, then run the laws against that build.

```text
dotnet build experimental/vNext/vNext.slnx -c Release
dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build
dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build -- --all
```

With no arguments or with `--fast`, the runner checks nine laws. Compiler checks cover `front/proofs-hold`,
`front/flow`, `front/effects`, `x86/programs`, `x86/forms`, `spirv/values` and `spirv/forms`.
`m2/replay` plays a recording through the launcher and `node/save-life` checks saves across a world's life.

Use `--list` to see the names. After `--` give one or more names or groups, such as `front/refused stub/`.
`--law` takes one exact name. `--all` includes the quick set and the following checks.

| Change | What to run |
|---|---|
| Checker diagnostics and fixes | `front/refused` |
| Copying saves and recovering a damaged record | `stub/copies-record` and `stub/record-every-byte` |
| GPU executor and shader results | `gpu/edits` and `gpu/values` |
| The game as a player runs it: window, stick, refreshes, save, quit, resume | `played/run` (opens a window, 18 s) |
| Hashes, signatures or fixed-point arithmetic | `xxh3/`, `std/` and `fixed/` against [reference answers](spec/vectors/README.md) |
| Random inputs | Each `-new` law prints a fresh seed and the command to repeat it, for example `--again x86/programs 7` |

The runner uses `out/laws/` for temporary files and limits its managed heap to 768 MiB. Device checks run
alone, off screen, after the other laws. `--require gpu/` makes a missing device a failure. With no selection
that option runs all the laws. The last line names the pieces still due to bring back a test. Remove a name
from `Away` in [Runner.cs](bootstrap/Laws/Runner.cs) when that piece brings its test back.

A change here selects the vNext Release build and laws in `puck gate`. The fast gate passes `--fast`,
the full gate with `--gpu` passes `--require gpu/`, and a gate that passes neither runs the quick set.

The root and standalone `global.json` pin the same SDK. A different SDK patch may change a compiler's code
and thus its identity ([plan §1](spec/plan.md)). `CompilerIdentity` excludes debug information so that
different Windows and Linux PDBs leave the compiler's identity alone. Include `.gitattributes` in a standalone
export to preserve LF in compiler inputs and signed messages.
