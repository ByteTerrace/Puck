# Puck vNext

The next Puck, rewritten from the ground up. The rest of the repository is the old Puck: read it for knowledge, never
build or port it from here.

- `design/choice.md`: the core as chosen, each decision with its source. `design/claude/`, `design/codex/`,
  `design/agy/`: the three designs it drew on, each with its attack and probes. `design/syntax/`: the syntax test
  (form A chosen). `design/shokado/report.md`: Shokado evaluated as the GPU back end (our own emitter kept, its ideas
  taken).
- `spec/`: the normative interfaces the slice's pieces build to, byte-exact where bytes cross a boundary, with golden
  vectors in `spec/vectors/`. Start at `spec/README.md`, which traces every decision of `choice.md` to its section.
- `bootstrap/`: the C# bootstrap libraries and tools. `Formats` reads and writes every format of the spec and holds the
  fixed-point reference evaluator; `Pir` is PIR (records, text form, verifier, a reference interpreter) with the slice's
  tick and shaders as fixtures; [`Compiler`](bootstrap/Compiler/README.md) is `puckc`, the bootstrap compiler; `Laws` is the
  law runner.
- [Independent probes](design/probes-spec/README.md) exercise the wire formats, PIR, form A and an added-field switch.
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

The same sources give products of the same names on every OS, and the compiler the same identity (`spec/plan.md` §1, laws
`products/names` and `compiler/identity-is-code`). The libraries' own bytes do differ between Windows and Linux, by their PDBs
alone: a DLL holds its PDB's checksum, the .NET SDK's reference assemblies for the two OSes have other module ids, and MSBuild
and the regex generator write the OS's line ending. `CompilerIdentity` leaves out what follows the PDB.

```
dotnet build experimental/vNext/vNext.slnx -c Release
dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build -- --fast
dotnet run --project experimental/vNext/bootstrap/Laws -c Release              # every law; name filters may follow
dotnet run --project experimental/vNext/bootstrap/Laws -c Release -- --list
dotnet run --project experimental/vNext/bootstrap/Laws -c Release -- gpu/ spirv/ --require gpu/
dotnet run --project experimental/vNext/bootstrap/Laws -c Release -- --write-vectors   # rewrite the generated vectors
dotnet run --project experimental/vNext/bootstrap/Laws -c Release -- --again x86/programs 7   # a random law's programs of one seed
dotnet run --project experimental/vNext/bootstrap/Laws -c Release -- --soak 60                # new ones for an hour; law names may follow
dotnet run --project experimental/vNext/bootstrap/Laws -c Release -- --plant spirv            # which small bugs the laws notice; words select
```

Filters are case-sensitive substrings. A match on any one selects a law, once. With no filters all laws run.
`--law <name>` selects the law of exactly that name, and `--without <prefix>` leaves out those whose names begin so. A law that runs others in a child process asks so (`ChildRun`).
The runner prints one line per law. Everything a run writes (programs, stores, files) lives in `out/laws/<run>` of the
checkout running it, ignored by git and removed when the run ends. It is the run's temporary directory too, including
for programs it starts, so an exclusion of Puck's source from Windows Defender covers it and nothing goes to the
machine's temporary directory (law `runner/writes-in-one-place`). Ask `Scratch.Fresh("name")` for a directory. On Linux
run the laws from a disk of its own: WSL's view of a Windows disk refuses some of what the stub's store asks of a file
system.

For a missing prerequisite, throw `new LawFailure("not run: reason")`.
The summary counts these separately from passes and failures. A repeated `--require prefix` can name several
groups. It leaves selection unchanged and makes a missing group or a selected law that cannot run under that
prefix a failure. The example selects GPU and SPIR-V laws and requires GPU laws. Any failure or empty selection
exits 1. Use `--write-vectors` alone.

The two laws that show Windows Defender our executables (`pe/defender`, `stub/defender`) fail on any detection, and pass only where Defender is known to
look: name such a folder in `PUCK_DEFENDER_DIR`, and they put the files there for as long as they run. Without it they say not run, unless an
administrator runs them, since Defender tells no one else whether it passes over a folder.

Mark a costly check with `[Law("group/check", Slow = true)]` or return
`new Law("group/check", Check, Slow: true)` from a law source. The runner executes these by default.
`--fast` names each slow law it skips and counts skips separately from missing prerequisites.
A required prefix overrides the skip. A selection left empty by skipping slow laws exits 1.

**Seeds.** A law that tries random programs has one seed for everybody, and a second law, `<name>-new`, that takes a new seed in every run,
prints it and, when it fails, gives the `--again` command that repeats it. `--soak` goes on with new seeds for the minutes it is given and
ends with 1 when any round failed: something for a machine with nothing else to do.

**Planting.** `--plant` takes the small bugs listed in `bootstrap/Laws/planted/`, one at a time, builds a copy of the tree with it, and says which law
noticed. A bug that none noticed needs a law, or a line in the list that says why it changes nothing that matters (`harmless:`). It needs a clean
tree whose laws are built, writes only under `out/plant`, and ends where the copy's libraries are not the checkout's byte for byte once
a bug is out. A law that fails is asked again, and has noticed only when it fails again (`bootstrap/Laws/Planting.cs`; laws `runner/plant*`).
`--without a,b` asks again about each bug that a law whose name begins so noticed, without those laws: what they add. A bug takes from 10 s
to 4 minutes, longest where no law notices, so the lists are run now and then and not on every landing. Law `runner/planted-stand` keeps them true to the sources.

Machine code a planted compiler made can do anything, so each run of the laws under a bug is a process of its own, with all it starts, and has bounds on its
time, its processes and what it may commit (3 GiB) and write (4 GiB); one that reaches a bound is ended, and the bug counts as noticed
(`bootstrap/Laws/Confined.cs`). No bug goes in while the machine has less than 12 GB left to commit: the tool waits and says so once. Each bug is
written to `out/plant/journal-<commit>.txt`, on the disk, before it goes in, and its verdict after, so the file says what was in when a machine
stopped, and how much memory each took. The next run at that commit goes on from there, and tries a bug that was never judged again only with `--retry`.
`--jobs 2` tries two at once; with a display and other work on the machine, leave it at one. A bug marked `withheld:` is never planted: three were in
when a PC hung, and each names the law that is about it.

Each law's private memory is bounded and fails by its own name: 80 MiB above what was held when it began, and 24 left behind that no
collection frees. A law that needs more says so beside its name (`Most`, `Keeps`) with the reason. All laws may keep 128 MiB between
them, and the last lines say what the run held, what it keeps and which law took most. The process's own bound follows from these.
`--memory` also prints each law's and each fixture's own figures beside its bounds, to set them by.
What a law no longer uses is collected while it runs, which stops its threads. One that measures time in the runner's own process (frames, the cost
of a call) says `Timed = true`: nothing is forced while it runs, and it may take 128 MiB more, for the garbage that lies then.

Law `m2/replay` plays 10,000 ticks of a recorded stick through the real stub and node, with three hot updates, one of which migrates
the state, and holds every tick's chain and state to the model. With `PUCK_M2_DIR` set, it and the other replays (`stub/play-trace`,
`step4/replay`) write what they saw there, named by `PUCK_M2_MACHINE`; a machine's files go in `evidence/m2`, where `m2/agree`
compares them with the other machines'.

Each law's time is bounded too, to 60 seconds; one that takes over a third of that on an idle machine names more beside its name
(`Within`) with the reason. A law is named while it runs, every 20 seconds, so a hang is seen while it happens. One that passes its
bound fails, the programs it started are ended, and the run ends there and says how many laws it did not reach.

A law that opens a window or a graphics device has the desktop and the card to itself on the whole machine: it waits for its turn
(`Desktop.Turn`, which `Gpu.Open` takes), says which run has it, and the wait is not counted as its time. A law that starts a
program which opens one takes the turn itself. A slow law's line, and every failure's, ends with what else the machine did meanwhile:
the processors others kept busy, and the other runs of laws there were.

Hold what several laws share, such as a compiled module or a loaded graphics driver, in a `Shared<T>` and not a `Lazy<T>`. Its memory is
charged to it, against bounds of its own, and never to the law that asks first, so a law's bound is the same alone and in any group.

From a repository checkout, any change under `experimental/vNext/` selects this solution in both
`puck gate --merge-base <base>` and its `--fast` form. Each builds vNext separately in Release with
`-warnaserror`, then runs `dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build`.
The fast gate adds `-- --fast`. The full gate with `--gpu` adds `-- --require gpu/`.
The gate shows failures, skips, laws that could not run and the totals. A build warning, failed law or
empty selection fails the gate. Missing prerequisites are allowed unless required.

`global.json` here applies when the current
directory is inside `experimental/vNext`; from the repository root the root's `global.json` picks the same SDK.
Neither rolls forward: another SDK patch may compile the same source to other code, and so to another compiler
(`spec/plan.md` §1, law `compiler/one-sdk`).

When exporting the standalone tree, include its `.gitattributes`. This keeps C# and language sources and all text
vectors LF even on Windows. A changed line ending changes a signed message or a compiler input.
