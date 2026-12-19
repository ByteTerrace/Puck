# The puck command line

Normal builds generate the registered world JSON and shader bytecode from their
tracked parents. See [generated assets](../../build/README.md) for build,
source-control, and packaging rules.

`Puck.Cli.Tools` and `Puck.Cli` provide `puck`, the repository's developer
command line. `ToolsRoot` composes their shared System.CommandLine tree
through `CliRoot`. `PuckRootCommand` supplies executable engine commands and
generates the contract the tools use to describe them.
`PuckRootCommand.Create` takes the CLI's one `TimeProvider`, and every deadline a
verb puts on a process, a connection, a lease, or a request runs on it, so a law
drives the verb's deadline with a virtual clock.

## Conventions

Agents and people drive this CLI all day, so every verb behaves the same way.
`CliConventionLawTests` walks the real command tree and checks the mechanical
half of these rules on every command, with no exemptions.

1. **The tool is `puck`.** Usage and help print `puck` whatever file the process
   started from, including `dotnet Puck.Cli.dll`.
2. **Verbs are whole words.** A verb is lowercase kebab-case with no
   abbreviation, and one job has one verb. Related operations form one verb with
   subcommands, such as `pull-request format` and `pull-request submit-format`.
   A command with subcommands takes no positional argument of its own.
3. **Options use the GNU long form.** Every option has a `--kebab-case` spelling.
   Help accepts `-h` and `-?`. The compiler accepts `-o` and `--out` for `--output`.
   One spelling means one thing on every verb
   that has it: `--check` is the only dry mode (write nothing, exit 1 on drift),
   `--json` switches results to one JSON object per line, `--output` names the one
   path a verb writes (never a positional argument), and `--configuration`, `--jobs`, `--timeout-seconds`
   and `--file-list <json>` mean the same thing everywhere. A number option is built by `CliOptions.Count`
   or `CliOptions.Amount`, which parse and bound it at parse time, so a value that is not a number or lies
   outside its bounds is a usage error naming the option. A name a verb records (a holder, a lane, a
   symbol) refuses a blank value, contradictory options refuse each other (`CliOptions.Exclusive`), and a
   program a verb runs (`puck lease`) follows a literal `--`. A verb that mirrors a named external tool keeps
   selected short flags and mode names. For example, `search` keeps ripgrep's
   `--files` list mode. Its own `-s` and `-M` are described under search.
4. **Canonical output has no style options.** A formatter or generator writes one
   output. `puck format` and the language server print `.puck` source in the same
   single layout.
5. **Exit codes are one contract.** 0 means success. 1 means a check or proof
   observed a failure or drift, or a query verb (`search`, `declarations`,
   `references`) found nothing, as with grep. 2 means a usage error, a refusal, or
   an infrastructure failure. 130 means the run was cancelled. An exception that
   escapes a verb is reported on one line, `puck <verb>: <message>`, and exits 2;
   `CliExit` in `src/Puck.Cli.Core` owns the mapping. Every refusal goes through
   `CliExit.Refuse`, and a selection that leaves a verb nothing to do goes through
   `CliExit.Empty`: a refusal when the caller named it, a notice on standard error
   when it is the verb's own default, never a silent pass.
6. **Help is layered.** The root listing is alphabetical and gives each verb one
   imperative sentence. A verb's own `--help` carries its leading working
   examples (`CliHelp.Examples`, printed before `Usage:`) and its detail: modes,
   exit codes, and examples.
7. **Paths resolve against the working directory.** A relative argument resolves
   against the working directory, printed paths use forward slashes, and a verb
   writes into the working directory only when told to. The repository a verb acts
   on is the one containing the working directory; the CLI binary's own checkout is
   only the fallback, so a CLI built in one worktree acts on the worktree it is run
   from.
8. **Errors are named.** A refusal says what was refused and why, on one line on
   standard error. Standard output carries only results.
9. **No dead reach.** A verb that drives quarantined `experimental/` code, or
   duplicates another verb, is deleted along with every caller. The live
   `experimental/vNext/` tree has its own build and laws.
10. **Startup is cheap.** `puck --help` and `puck <verb> --help` load no Roslyn
    (`Microsoft.CodeAnalysis*`), no MSBuild, no BenchmarkDotNet, and no GPU
    assembly; the law counts the assemblies help loads.
11. **A run directory outlives only a failure.** A verb that needs scratch space
    for one run (test and its canary legs, counters, soak,
    docs citations, `export agb-bios`, `assemble worlds --check`, the
    formatter's closure evaluation, the NuGet smoke install) creates a uniquely
    named `puck-<verb>-…-<process id>-<token>` directory under the temporary
    directory through one policy, `RunDirectory` (`build/RunDirectory.cs`). A
    run that passes deletes it. A run that fails, or stops before it reaches a
    verdict, keeps it and prints `run directory kept: <absolute path>` on
    standard error, so the evidence survives, and then keeps only the newest
    four directories of its kind whose processes have finished. The first
    directory a process creates sweeps every kind the same way and removes any
    finished process's directory older than six hours, which is how a killed
    run's leftovers and old kept evidence go away. A missing or reused process
    id only nominates a directory for cleanup. Its creator holds the root
    against removal until it deletes the tree or exits, even when a sandbox
    hides it from the sweeping process. A directory that holds
    no evidence or holds credentials (release staging, the bench state root) is
    deleted however the run ends. A directory the caller names (`--keep`,
    `--output`, `--out-dir`) is the caller's and is never deleted.

## Verbs

`puck --help` lists every verb with one sentence of what it does, and
`puck <verb> --help` holds its modes, options, exit codes and examples: the
command tree is the one source of that text, so this page does not copy it.
The index below links each verb to the section that explains what help cannot
(how it judges, what it writes, how it fits the work), or to its owning page.

| Verb |
|---|
| [`puck affected`](#puck-affectedthe-checks-a-change-needs) |
| [`puck agents`](#puck-agentscoding-agent-clis-and-runs) |
| [`puck analysis`](#puck-analysiswhat-keeps-code-questions-quick) |
| [`puck anatomy`](#puck-anatomytype-anatomy) |
| [`puck architecture`](../project-map.md) |
| [`puck artifacts`](#puck-artifactsthe-build-once-archive) |
| [`puck assemble`](#puck-assemblerunnable-folders) |
| [`puck azure`](extensions.md#extensions-in-the-cli) |
| [`puck bench`](#puck-benchwhat-time-or-work-costs) |
| [`puck channel`](#puck-channelrelease-channel-trees) |
| [`puck compile`](#the-puck-dsl-verbs) |
| [`puck creation`](#puck-creationcreation-reads) |
| [`puck declarations`](#puck-declarationsdeclaration-inventory) |
| [`puck decompile`](#the-puck-dsl-verbs) |
| [`puck deployment`](#puck-deploymenthosted-world-deployment-groups) |
| [`puck deps`](#puck-depsupdate-external-dependencies) |
| [`puck docs`](#puck-docsthe-documentation-family) |
| [`puck embed`](#the-puck-dsl-verbs) |
| [`puck eval`](#the-puck-dsl-verbs) |
| [`puck export`](#puck-exportderived-binaries) |
| [`puck federate`](#puck-federatelocal-federated-authorities) |
| [`puck format`](#puck-formatthe-one-formatter) |
| [`puck gate`](#puck-gatethe-change-scoped-gate) |
| [`puck generate`](#puck-generatechecked-in-generated-files) |
| [`puck lease`](#puck-leaseshared-machine-work) |
| [`puck library`](#puck-librarythe-standard-library) |
| [`puck lint`](#the-puck-dsl-verbs) |
| [`puck locks`](#puck-locksrestore-lock-files) |
| [`puck look`](#puck-looka-place-from-every-side) |
| [`puck lsp`](#the-puck-dsl-verbs) |
| [`puck map`](#puck-mapa-world-from-above) |
| [`puck mcp`](../../src/Puck.Mcp/README.md) |
| [`puck measure`](#puck-measurequeued-measurement-windows) |
| [`puck mesh`](#puck-mesh-auditbaked-mesh-audit) |
| [`puck migrate`](#the-puck-dsl-verbs) |
| [`puck motion`](#puck-motiontick-pinned-motion-stills-and-contact-sheets) |
| [`puck mutate`](#puck-mutatesampled-mutation-testing) |
| [`puck nuget`](../contributing.md) |
| [`puck official`](#puck-officialthe-local-official-tree-producer) |
| [`puck profile`](#puck-profile-heapthe-large-object-heap-of-another-process) |
| [`puck pull-request`](#puck-pull-requestautomatic-pr-formatting) |
| [`puck reach`](#puck-reachspawn-and-walk-reach) |
| [`puck references`](#puck-referencessemantic-symbol-queries) |
| [`puck scan`](#puck-scansource-sweep) |
| [`puck search`](#puck-searchcontent-search) |
| [`puck setup`](#puck-setuppreparing-a-checkout) |
| [`puck shaders`](#puck-shadersshader-compilation) |
| [`puck silo`](#puck-silothe-hosting-machines-programs) |
| [`puck soak`](#puck-soakpackage-soak) |
| [`puck sweep`](#puck-sweepa-worlds-sweep) |
| [`puck symbol`](#the-puck-dsl-verbs) |
| [`puck test`](#puck-testproofs-on-the-real-world) |
| [`puck worktrees`](#puck-worktreesthe-repositorys-worktrees) |

The index follows the root listing: every verb once, in the same order.
`CliConventionLawTests` fails when a verb is missing, extra, or out of place.
`puck azure` is provided by the `Puck.Cli.Azure` extension, which builds,
deploys, publishes and verifies Puck's Azure production. The root lists it
whether or not the extension is installed, composes the extension only when the
verb is invoked, and refuses it with the command that installs it when the
extension is missing or was built from other sources than the CLI; see
[extensions in the CLI](extensions.md#extensions-in-the-cli).

This project is a **first-class member of `Puck.slnx`** and joins the full root build regime (warnings-as-errors,
analyzers, code-metric ceilings, doc generation, committed `packages.lock.json`).

**One parser, one grammar.** `-h`/`--help` answers on the root and on every verb
and sub-verb; option spellings are exact. A retired verb or sub-verb
(`PuckRetiredVerbs`) is refused with its current command, or a removal notice
when there is no replacement. For example, `puck docs links` points to
`puck docs check`. A renamed group keeps a subcommand that still exists, so
`puck world release status` points to `puck deployment status`. An unknown
command gets one diagnosis at the first bad name, before parsing its operands.
A usage error—no verb, an unknown verb or option, a missing required option, an
option-looking token where a value belongs—prints the parse errors (including
nearest-match or foreign-option guidance from `CliGuidance` when applicable; a
near match is within one edit per three typed letters, and a short option's other
case is never offered, because `-S` and `-s` are different options) and
`Run 'puck <verb> --help' for usage.` on stderr and exits 2. Output is UTF-8 on
both streams regardless of the host console's code page, so a non-ASCII source
line survives being captured to a file.

**Path resolution is uniform.** Every verb resolves a relative path against the
**working directory**; an absolute path is used as given. (`scan` anchors its
`artifacts/scan` default and its shader-referent tree at the repository root—
found by walking up for `Puck.slnx` from the working directory, and only looked
up when one of those two defaults is actually live—because those name repo
conventions, not the argument. `wasm-stdlib` anchors the same way: it takes no
path argument at all, because every registered artifact's path (e.g.
`wasm/puck-stdlib/src`) is a repo convention, not something a caller supplies.)
Reporting anchors are the one asymmetry: `scan` records name files relative to
the scan root, while the other verbs print paths relative to the working
directory when at or beneath it, and absolute paths otherwise, always with
forward slashes.

## Publishing

The NuGet package `ByteTerrace.Puck.Cli` uses the version from
`build/Packaging.targets`. CI installs it into an isolated tool directory.
That command always runs the packaged revision, even inside a checkout, so
verification exercises the candidate. For development use the PATH launcher
below. See [contributing](../contributing.md).

### Installing the checkout's CLI on PATH

Run `puck` from anywhere in a Puck worktree. Editors and MCP clients use the
same command. An agent needs no preparation beyond `puck setup` in a new
worktree.

Once per machine, install the native launcher from a trusted checkout with
the pinned .NET SDK and Native AOT compiler prerequisites. On Linux, Native
AOT links with clang or gcc on PATH; without either, setup refuses before it
publishes and names what to install, including a container route for a
read-only system image such as SteamOS's. Choose a dedicated
directory on PATH, ahead of any older .NET global tool. For example, in
PowerShell:

```powershell
dotnet run --project src/Puck.Cli.Tools -c Release -- setup --launcher "$HOME/.puck/bin"
$env:PATH = "$HOME/.puck/bin" + [IO.Path]::PathSeparator + $env:PATH
puck --version
```

Persist that PATH order for editors and terminals. Run the installation
command once on each machine upgrading to **launcher protocol 3**. Setup
publishes the checkout tools and installs a helper beside the native launcher.
Outside a checkout the launcher runs that helper. A running command can finish
from its existing image and helper during an upgrade.
On Windows setup lets local users read and run the launcher directory.
Rerun setup if a sandbox reports access denied on an older installation.

The launcher follows the project graph of `Puck.Cli.Tools`. It serves source
queries, docs checks, agents, leases, worktrees, setup, lock repair and Operator
sessions. `Puck.Cli` supplies engine commands in a separate process. Their
help and command paths come from the same factories through
`puck generate cli`. Regenerate this contract when changing their surface.
`puck generate --check` and the CLI composition suite check it for drift.
A World launch resolves the selected checkout's World build directly.
`puck docs citations` needs such launches unless given `--enumeration`.

The first line of `build/cli.inputs` names the minimum launcher protocol.
The remaining lines add input roots to each executable's live project graph.
Protocol 2 follows the full CLI graph and protocol 1 lists its roots explicitly.
Each key combines the Git index, unstaged changes, deletions, untracked inputs,
runtime identifier and CI setting. Markdown, ignored outputs and the shader
declarations a build regenerates from its model have no effect. Worktrees with the same inputs share a Release build in `puck-cli` under
the common Git directory, including across commits. `puck --version` reports
the running publication's source key, checkout, current HEAD and whether
a fallback is serving. A directly installed package retains its package version
and build revision for candidate verification.

On a miss the helper takes the shared build lease, checks the inputs again,
forces a locked restore so changes to lock files alone take effect,
publishes into a fresh directory and checks the inputs before making the
entry visible. The first three lines of `.claude/leases/protocol` name the
lease protocol, writer and checkout. A published writer adds its directory,
launcher protocol, resolver capability and entry assembly. The launcher uses
that helper only while the store publishes it and both reader and resolver
meet the requirements. An older record without the capability cannot supply
a resolver. A newer tools build offers itself on startup, even for a command
that takes no lease. It updates only a matching lease protocol, without
waiting for a busy admission lock. A lease request also checks the record
under that lock and can raise the lease protocol. The installed helper covers a missing or ineligible
publication. An MCP front activates the tools build for session calls. Only
compilation, library queries and tests activate the engine worker. A wait or a
stop for something the session started reaches its own worker without activating
either build.

While a worktree's sources do not build, `puck` stays usable. The helper
quotes the first errors and runs the worktree's last build, which
`puck-tools.last` (engine commands use `puck-cli.last`) in the worktree's Git
directory names. A notice says that the build lacks the changes since. When a build's errors are located in the
checkout's own files, the store records them as `<key>.failed`. Later
commands for the same sources quote the first error without the lease or a
build. A locked file or another environmental failure is retried. An MCP
front keeps serving its worker, and a new session starts on the last build.
In a worktree with no last tools build, both the command line and a new
Operator session can use the launcher's helper. The helper reports the fallback
and leaves the worktree's last-build record empty. An engine command there reports the errors and stops. The next
edit is built again.

`puck lease` wraps the builds that make edits current. On a miss it runs
the worktree's last build without building the CLI first, with a notice.
That way an edit's build waits for the build lease once.

The store retains the last sixteen publications and any older ones still
held by running processes. A hit only reads files and holds a shared handle. If a read-only session reports a miss, run
`puck --version` for tools or `puck generate --check` for the engine in that worktree from a writable session and retry. A verb
that writes files still needs its own permissions.

Two explicit repairs can run before a full CLI builds. On a miss,
`puck generate schema --bootstrap` builds the checkout's schema-only CLI
under the build lease. If a locked restore blocks publication with NU1004,
`puck locks` reports that it is using the launcher's restore helper and runs
the requested restore under the lease. Its `--check` and `--update` options
retain their usual meanings. Neither repair publishes a partial build.
Other commands report the build failure.

---

## `puck export`—derived binaries

```sh
puck export hgb-boot --output <directory>
puck export agb-bios --output <file> [--source <directory>] [--clang <clang-executable>] [--linker <ld.lld-executable>]
puck export deck --output <directory> [--source <directory>]
puck export wasm
```

The engine derives these binaries from maintained source where it needs them, through its counted cache (a World's
loaders, and the prewarm every `puck assemble` folder gets); `export` is the door that writes one out to a file and
reports its SHA-256. No mode compares generated bytes with an existing image, and no gate compares them: worlds commit
authored sources and selections, and native images are derived on demand and cached by the generator code and input.
A clean checkout uses the same `puck export` command.

`hgb-boot` runs `BootRomBuilder.Build` with the compatible cartridge policy for every `ConsoleModel`, deriving and
calibrating each image in process. Each image uses its lowercase revision name, such as `dmg0.bin` or `cgbd.bin`.

`agb-bios` builds the maintained freestanding C and ARM sources (`--source`, the sources embedded in this build when
omitted) with Clang's `armv4t-none-eabi` target and links them with the source directory's `firmware.ld`. Supply native
compiler and ELF-linker executable paths; no shell, downloaded toolchain, or system C library is involved. Object files
and the linked candidate live in a fresh run directory that a successful build deletes and a failed one keeps and names
(see [Conventions](#conventions)). The candidate must be exactly 16 KiB.

`deck` writes one `.nes` image per Humble Gaming Deck cartridge: each test cartridge assembled by `DeckProgram` in
`Puck.HumbleGamingDeck.Forge` (see the [Deck's hosting page](../emulation/hgd/hosting.md#test-cartridges)), and each
authored `*.hgd.puck` cartridge in `--source` (the checkout's `worlds/gallery/cartridges/deck` when omitted), compiled
by the [Deck's cartridge compiler](../emulation/hgd/README.md#compiled-cartridges).

`wasm` writes the Rust guest variants `wasm/builds.json` declares, through the addon loader's counted cache, to their
output paths under the checkout; its `dist` outputs are ignored exports. A variant whose cache misses needs Rust with
the `wasm32-unknown-unknown` target.

Invalid command syntax exits 2, and so does a build that fails (a revision that does not calibrate, a refused source or
toolchain, a cartridge that does not compile, an image that cannot be written): every export's failure is the same
refusal, and nothing is written for it. Emulator and firmware execution checks own compatibility claims.

## `puck artifacts`—the build-once archive

```sh
puck artifacts capture | restore
puck artifacts test [--shard <index> --shards <count>] [--set all|world]
```

`artifacts capture` archives one build's compiled Release outputs with their
source identity so consumer jobs restore rather than recompile, and stages beside
the archive what later jobs upload: `artifacts/runtime/source.json`, the emulator
batteries under `artifacts/batteries/`, and the world test assemblies under
`artifacts/world-tests` (its `--help` lists them). `restore` extracts that archive
into place, and `test` runs the archived assemblies through the producer's
manifest. `test` (`--set all`, the default) runs each with the CPU selection
`puck affected` uses (`--filter-not-trait Category=Gpu`) and leaves out the laws
that read a build tree (`--filter-not-trait Category=BuildTree`), which a
restored archive is not. `--shard <index> --shards <count>` runs one zero-based
shard of the manifest, one per CI runner: the shards deal it round-robin in
ordinal order, so together they run every assembly exactly once. Without them
the one shard is the whole manifest. Each run writes its TRX report to
`artifacts/test-results`. `test --set world` runs the compiled world
authentication and recovery classes `capture` copied, on Linux, each writing its
report under `artifacts/world-test-results`; a class whose every test skipped
fails. Exit 0 every selected assembly or class passed, 1 one failed or executed
nothing, 2 an archive of another commit or platform, or `--shard` with
`--set world`.

## `puck assemble`—runnable folders

```sh
puck assemble worlds [<entry>...] --output <folder> [--tree <directory>] [--hosted] [--check] [--wait <seconds>]
puck assemble player <package|entry> --output <directory> [--rid <runtime> --from <player folder>] [--extension <project>...] [--sign-in <file>] [--backend directx vulkan] [--target [profile@]WIDTHxHEIGHT...] [--worlds-only] [--no-bake] [--direct3d-agility] [--wait <seconds>]
puck assemble host <package> --output <directory> [--extension <project>...] [--tls-front] [--wait <seconds>]
puck assemble browser [--wait <seconds>]
```

Every `assemble` subcommand does its build work (composing and compiling worlds, compiling shading kernels,
publishing projects) under one leasing policy, `AssembleLease`: the machine's heavy lease, admitted as every heavy run
is ([leases](#puck-leaseshared-machine-work)), below normal priority, waiting at most `--wait` seconds and refusing
(exit 2) when the lease or the machine's room does not come; each MSBuild child also takes the checkout's build lock.
Every argument is resolved, and every entry composed, before the lease is waited for, so a refusal or a world that does
not compose is reported at once. A World a subcommand boots afterwards (`assemble player`'s baking boots) is admitted
on its own.

`assemble worlds` is the one way a runnable World folder's worlds are built:
`assemble player` and `assemble host` build theirs the same way (`WorldAssembly`),
and CI assembles the official world into its published World
(`puck assemble worlds worlds/official --output artifacts/world`). Each entry (a
package folder whose manifest names its world, or a `.puck` source or
`.world.json` document inside one) is composed with the engine's own composer,
and every file the composition reads is recorded through the compile door
(`CompileInputs`: each import, neighbour, library and asset); the package owning
a file is the nearest `manifest.json` at or above it
(`WorldPackageManifest.TryFindRoot`). The packages stand side by side in one
directory, the tree (`--tree`, or the directory the first entry's package stands
in), and the packages the entries read ship whole into `<output>/worlds/` in
their authored layout (`WorldShipment`, unioned over the entries), so a package
and the packages it imports by relative path keep their layout and a package no
entry reads is never composed, compiled or copied: a world that no longer
composes is harmless to a folder that does not ship it. With no entry, `--tree`
names the tree and every world source and document under it ships, with every
other file.

The layout (`WorldAssembly.LayTree`) compiles each shipped world source, validated
as every compile is, to the same relative place under `worlds/`, with each
document's [compiled world](../overview.md) (`<name>.puckb`) beside it, and
copies every other file of the shipped packages (a package manifest, fonts,
tunes, cartridges and their sources, pipeline sources) to the same place.
Selecting sources reads each file's `schema:`: a world `.puck` source (one whose
`schema:` is the world vocabulary's, or absent) and every `.world.json` compile,
and a cartridge source is copied as it stands, never selected by its folder or
suffix. Every document name under the tree resolves before anything is written,
by the rule the composer resolves a name by: to the `.puck` source that emits it,
whatever that source's stem, and to its `.world.json` document otherwise, each
source's names read from its parse alone (`WorldSourceIndex`). A `.world.json`
source ships as it stands, with its compiled world, unless the `.puck` source of
its exact name emits that name, which wins and leaves it unshipped. A source
carries exactly the names it emits, so one beside a module library of its name
ships, and so does one beside a composition of its name that declares other
worlds. Any other two files carrying one name, ignoring case, are refused by name
before anything is written (`DocumentName.Collision`), as the composer refuses
the same pair, and no run writes one document file twice. Once every source
compiled, every `*.world.json` and `*.puckb` under `worlds/` the run did not
write is removed, so the folder ships exactly the documents and compiled worlds
the run wrote. An output inside the tree is refused.

The layout also packages every pipeline its compiled worlds name by source: each
`views.graphs` row's `source` (a row naming an engine `package` has none),
resolved from the document's place in the tree, is compiled with `dxc` from the
search path into one [shader package](shaders.md#the-builds-package-store) under
its key in `worlds/packages/`, which the World's packager loads in place of
compiling it, and prints one `Packaged pipeline` line for each package it writes
or keeps. A row naming a package directory ships that directory as it stands. A
source that does not exist, does not fit a package or does not compile fails the
run (exit 1, or 2 when a shader tool is missing), and the sweep removes every
package in `packages/` that no row of the run names.

It then prewarms into `<output>/derived/` what the composed worlds reference: the
AGB BIOS when a machine of the `advanced-gaming-brick` engine takes the bundled
firmware, each Rust addon guest variant an addon row's module path names, the
specialized shading kernels of every declared program set (a target this
machine's toolchain cannot compile is skipped and named; the runtime compiles it
on a miss), and the map's ground of each world that shows its map (a screen or
HUD frame naming the `worldMap` producer). That ground is derived from the field
a World presents the world with (`WorldPresentationField.Of`), over the lattice
the map producer draws, so the player's minimap reads it at its first boot. It
takes the highland about five seconds on twelve threads. A world whose field
reads values no key names (a sampled field) is skipped and named, and its player
derives the ground. A world that references neither the BIOS nor a guest needs no
`clang`, `ld.lld` or Rust toolchain; one that does needs them when the cache
misses. A whole-tree run prewarms nothing, since it composes no entry.

`--check` lays the worlds out into a scratch directory and compares it with
`<output>/worlds/` instead of writing. It exits 1 naming each file a fresh run
writes that the folder lacks or holds with other bytes, and each document,
compiled world or stored package the folder holds that the run does not write.
Run over a shipped folder, it proves the layout is deterministic across
processes.

`--hosted` writes the one entry's hosted documents instead: the entry and the
neighbours it references, composed with the engine's composer and validated as
publishable under canonical hosted file names, one per world, into `<output>`
itself, with their derived products in `<output>/derived/`. No reference may leave
the authored worlds directory (the directory the primary's package stands in), so
a neighbour in a sibling package, such as the moon the debug world links, is
composed beside the primary like one in its own package. Provider-declared asset
paths are rebased from each document's directory to the primary's; the image
retains the neighbouring asset directories. This is what a silo stores: `azure build`
prepares the official world this way (`silo-worlds/`), which production hosts as
`debug`, and `assemble host` writes the same documents into its primary
package's directory.

Exit 0 assembled (or `--check` found the folder exactly what a fresh run
writes); 1 an entry did not compose, a source did not compile or validate, or
`--check` found a difference; 2 a refusal (an entry that names no world or lies
in no package, an output inside the tree, the lease not granted).

`assemble player` assembles the folder a consumer machine runs, one that never builds
from source, compiles a cartridge or cold-bakes. It publishes each `--extension` project into
`extensions/<name>/`, where the host discovers it (a hosted authority's sign-in
provider is one). `--sign-in` names the sign-in configuration the deployment the
build is for publishes (its `world-authentication.json`): the verb ships it in the
folder under that name, records its provider and the extension that contributes it
under `signIn` in `player.json`, and refuses the folder (exit 1) unless the folder's
extensions, or the engine's own, provide that sign-in, selected as a booting World
selects it. A player of the build then joins with
`--connect <host:port> --authentication-config-file world-authentication.json`. The verb then builds `Puck.World` in Release
with SPIR-V and publishes it self-contained for this
machine's runtime, without the Direct3D 12 Agility SDK unless `--direct3d-agility`
opts the build into it and its licence duties;
publishes the stub and the installer (`Puck.Launcher.Setup`)
self-contained, one file each, into `launcher/`; and assembles the entry's worlds
as `assemble worlds` does, shipping only the packages the entry reads. The
argument is a package folder (its manifest names the entry) or a `.puck` source or
`.world.json` document inside one. Each shipped package ships whole, since a
document names files (cartridge folders, fonts, tunes) that no compile reads, and
`player.json` lists the shipped ones under `packages`. A file the composition
reads that lies in no package ships as itself.
`--worlds-only` stops after `worlds/`, with no engine publish, cache or boot, and
leaves the folder marked incomplete. The verb prewarms `derived/` as `assemble
worlds` does (so a world that references the AGB BIOS or a Rust guest needs the
toolchains described there), and prepares every file a machine of the package can
mount from its content folders into `cache/derived/`. It then boots
the published engine itself, windowed, with `--cache-dir cache`. Every boot
waits for its bakes to settle where it spawns and then at each spawn point the
world's documents author, posing the first body there (`body.pose spawn:<id>`),
so the residencies a place opens (a portal's far side, a screen's session) are
drawn too. Each place waits for the engine to report settled without a time limit. Cancelling the command stops the boot and leaves the build incomplete.

- **The fill**, once per `--backend`, runs with `--mesh-cache ladder`: it bakes
  each mesh those places draw from coarsest to finest. A tier over the host's
  entire capacity stops that ladder once the group draws its own geometry.
  Temporary shortages keep the fill pending. It fills `cache/` with the baked meshes, compiled
  worlds and compiles a consumer's boot of the same folder reads. The bakes'
  intermediates (stage checkpoints and sample sets) land in
  `cache/meshes-intermediates/` under their own bound, where a rerun reuses
  them and a release leaves them out.
- **The check**, once per `--backend` and `--target`, runs as a player's build
  does, with `--mesh-cache stored` on the target's device profile (a name of
  the world's `render.devices`, or `auto`) at the target's window size, and
  reads the engine's `sdf.mesh-cache` counters when its last wait ends.

Before the fill, the verb removes every mesh set but this build's own (one a
backend, by its mesh bake identity) from `cache/meshes`, since the store keeps
the writer's set whole and evicts others past its bound.

`player.json` keeps each boot's reading under `checked` (`places`, `settled`,
`unsettled`, `dispatches`, `liveDispatches`, `groupsBaked`, `liveBaked`,
`tiersMissed`, `tiersMissedLive`, `loadsDeclined`, `tiersFilled`, `loaded`, and
`missed`: each tier a check asked that the fill did not produce, with the place
it stood at, the residency, the geometry and the tiers asked and drawn). It says
`complete` when every boot settled at every place and each backend's set still
stands after the fills; otherwise `incomplete` lists why, the verb exits 1, and
`channel caches produce` refuses the folder. A shipped cache is a warm start, so
a check that missed a tier or baked a group besides live geometry, which the
world makes as it runs (a mesh that reads an operand's pose or a sampled field
that moved, and the tiers asked of a field state the world then moved past)
and no cache can hold, still settles, baking what its cache lacks as a
player's machine does: each boot's `cacheWhole` says whether it did, and
`cacheMisses` lists what the cache lacked, which the verb prints. Settling and baking are read apart: a boot can
settle having baked, and can bake nothing while its detail still moves between
stored tiers under a memory budget. With `--no-bake` (a machine without a GPU)
one headless boot fills the device-free caches instead, and the mesh store
stays empty until `channel caches fetch` fills it. The mesh store keys by the
bake's code and kernel bytecode, never the adapter. The driver's pipeline cache
is per adapter and is not shipped. A player boot keeps it, the shader
compiler's outputs and the overlay's glyph packs in the install's data folder
(`PlayerBuildLayout.DeviceCacheDirectories`), never in the installed version's,
so an update keeps them: each is keyed by what it was made from (backend,
adapter, driver and kernel set; source closure; font, code and repertoire).
The player reads packaged products such as cartridges and firmware and
the code walks shipped in `cache/derived/code` without
stamping them. It keeps additional products and walks under `derived` in the install's
data cache. Both stores check the module identities before reusing a walk. On
the Steam Machine's RADV that pipeline cache alone (6.9 MB) turns a 64.8 s cold
first view into 16.0 s, as Mesa's own disk cache alone does; a release does not
ship one for a device, which would make every release candidate run on that
device before it is signed. The folder's `Puck.World` started with no
arguments opens the world `player.json` names. The verb writes `player.json` at
its first write (incomplete) and again at its end, and rebuilds only a folder
that holds one: everything but `cache/` is replaced, and the caches stay, since
each entry is keyed by its inputs and the code that derives it, so a rerun bakes
only what changed or was never baked. `player.json` names the commit and, under
`sources`, the commit with the fingerprint of any uncommitted build input; a
folder whose sources changed while it was assembled is not complete. It prints
each part's size and keeps each boot's logs in `player-logs/`. Its `README.md`
is written for the person who plays.

`--rid` makes the folder for the other platform (`win-x64` or `linux-x64`) with
`--from` naming the folder assembled for this machine's runtime from the same
sources. The engine, the launcher and the extensions are published again from the
assemblies that folder was published from, which are portable; the worlds, the
shipping cache and the device-free caches are copied; and the meshes are those of
the backend the platform's players draw with, whose bake identity must be the
same in both builds. Windows makes both platforms. Linux cannot make the Windows
one, since only Windows compiles Direct3D 12 shaders.

A completed player's `cache/meshes` is read-only. An installed release (or an
unpacked player folder) writes what it bakes beyond that into its install's own
`caches/<channel>/meshes`, in the Puck folder or under the installer's `--data`,
shared by the install's versions and removed by uninstalling; `mesh audit` and
`bench scene`, which run a folder no install names, use the user's
`Puck/meshes-players/meshes`, shared across versions by bake identity and geometry. Pins, cleanup, access
stamps, intermediate work and repairs stay in the writable store. A producer
still fills the incomplete player folder directly. A separate `--cache-dir`
continues to give an isolated run a private store.

`assemble host <package> --output <directory>` assembles a host release for this
machine's runtime: the CLI (which carries the silo) published self-contained at the
root, the stub and installer in `launcher/`, each `--extension` in
`extensions/<name>/`, every package the package's world reads laid out under
`worlds/<package>/` as `assemble worlds` lays it, its composed hosted documents (as
`--hosted` writes them) in the primary package's directory (`worlds/official`, the
silo's `documentDirectory`), the prewarmed `derived/` caches beside the executable
(no map's ground, since a silo presents nothing), and, with `--tls-front`, Caddy's
pinned Linux release at `tls/caddy`. `puck channel publish --app puck.world.host
--channel server` turns it into a release, a hosting machine installs it with
`channel install`, and runs it with [`silo`](#puck-silothe-hosting-machines-programs).
Exit 0 the folder holds the release, 1 a publish, a composition or a compile
failed or the TLS front did not fetch or match its pin, 2 a refusal.

`assemble browser` publishes the browser engine's AppBundle ahead of time to
`src/Puck.World.Browser/bin/Release/net11.0/publish/wwwroot`. It runs the two
commands CI's `browser.yml` runs (`dotnet restore src/Puck.World.Browser
--locked-mode`, then `dotnet publish src/Puck.World.Browser -c Release
--no-restore`), so a local payload and CI's come from one project definition.
The publish is the heaviest build on a machine: Mono's ahead-of-time compiler
and Emscripten link every assembly into one module, and `wasm-opt` then holds
that whole module at once (15.4 GB of commit in one sampled publish). It is
admitted under the heavy lease as an `EnginePublish` start, priced at what this
machine's recent publishes reached, or before any at 17 GB, which unlike other
kinds' first figures is not scaled down on a smaller machine, since the module
`wasm-opt` holds is the same size everywhere ([leases](#puck-leaseshared-machine-work)). Its whole process tree runs in
a job of its own on Windows, and the job's peak commit is recorded for the next
admission and printed. It has no `--output`: the AppBundle is the project's own
publish output, which `official build --engine` reads. `--wait` bounds the wait
for the lease and headroom; a refusal exits 2 and a failed restore or publish
exits 1. Another command admitted the same way takes `puck lease heavy --kind
EnginePublish`.

## `puck federate`—local federated authorities

```sh
puck federate <world>@<ip:port> <world>@<ip:port>... --output <directory>
```

`federate` stages two or more named worlds as authorities that trust each
other, on one machine or several, so a crossing between them runs between
processes. Each argument is a world (a package folder, `.puck` source or
`.world.json` document) and the endpoint it listens at. Per world it writes, under
`--output/<document name>/`, a fresh federation key (`federation.key`), the delta
that stands over the world's entry (`delta.json`: `host.listen`, `host.authority`,
`host.authorityNamespace`, and the world's own admission rows plus one
`SignsDirectly` row for every other world, pinning that world's key under the
subject it signs as) and the staged documents (`tree/`, laid out as the sources
are, so each document's references land inside that world's directory). A
document that references another listed world reaches the staged copy of it, which
carries that world's endpoint and namespace, so a destination onto that world
crosses to its process. The subject a world signs as is its
`host.authorityNamespace`, else the boot instance's name, the same fallback
`Puck.World` applies to `--federation-key-file`; the verb refuses two worlds that
share a subject, an endpoint or a document name. It prints one `Puck.World` command
line per world, headless with `--devices none`, `--listen` and
`--federation-key-file`; boot each, on the machine whose address its endpoint names
(copy that world's directory there). The keys are private: write `--output` to a
scratch directory outside the repository and delete it afterward. The same key,
pinned-row and delta staging serves `bench route --remote` (`FederationStaging`).

## `puck channel`—release-channel trees

```sh
puck channel release <package|entry> --output <directory> (--test | --channel <name> --release-version <semver>) [--sequence <n>] [--signing-key <file>] [--no-bake [--caches <url|directory>]] [--extension <project>...] [--sign-in <file>] [--target [profile@]WIDTHxHEIGHT...] [--state-generation <n>] [--minimum-supported <semver>] [--notes <text>]
puck channel rehearse <tree> --output <directory> [--on <command>] [--reach <address>] [--port <n>]
puck channel publish --app <id> --channel <name> --release-version <semver> (--rid <rid> --input <assembled folder>)... --output <tree> [--minimum-supported <semver>] [--notes <text>] [--rollout-percent <percent>] [--state-generation <n>] [--exclude <path>...]
puck channel push --tree <tree> --channel <name> --sequence <n> [--host <installed-host> | --to <directory> --signing-key <file>] [--validity-days <days>]
puck channel key [--host <installed-host> | --signing-key <file>]
puck channel install <signed tree> --to <install root> [--source <url|directory>]
puck channel serve --tree <dir> [--lan] [--port 61102] [--limit-mbit <n>]
puck channel caches produce <player folder> [--output <directory>] [--host <installed-host> | --to <directory>]
puck channel caches status <world> --store <url|directory> [--backend directx vulkan] [--build <directory>]
puck channel caches fetch <player folder> --store <url|directory> [--notes <file>] [--wait <seconds>]
```

`channel` is the one home of release-channel trees: the content-addressed
`puck.release.manifest.v1` tree a channel host serves, each channel a
`<channel>/manifest.json` over `objects/sha256/…`.

`channel release` makes a whole player release from this checkout, on a person's
machine and in the [player pipeline](../contributing.md) alike. It assembles every
platform a player release is made for (`PlayerBuildLayout.Platforms`) into
`<output>/builds/<runtime>/`, writes them as one tree in `<output>/channel/`,
checks that they are one release, and signs it when it has a key. Without one the
tree stays unsigned for `channel push`, which the pipeline runs once it may reach
the official key.

```sh
puck channel release worlds/official --test --output .tmp/release
puck channel serve --tree .tmp/release/channel --lan
```

`--test` is for your own machines: channel `test`, your own key (created on first
use in your Puck folder's `channel-keys/`), and a version and a sequence that
count minutes, so the next one is always newer. `--state-generation` is one more
than the last release's when an older release could not read the saves this one
writes; see [what happens to the saves](install-record.md#the-persons-saves).

A player release is refused, where it is written and again where it is signed,
when a platform is missing, when its platforms were built from different sources
or ship different worlds, or when a platform's build is not complete
(`PlayerRelease`). Each platform ships the baked meshes of the backend its players
draw with and of no other: Direct3D 12 on Windows, Vulkan on Linux. A file that
shrinks by a tenth or more is held compressed and the signed manifest names both
forms.

`channel serve` serves a tree over HTTP until Ctrl+C: to this machine alone, or
with `--lan` to the machines on its network. For each signed release it offers a
page, `<address>/<channel>/`, with one file for each platform. Opened, the file
installs that channel with nothing to type. A tester, or a machine without a
desktop, types the line the verb prints instead. An interrupted download goes on
where it stopped. `--limit-mbit` holds the line to a speed. Windows asks once
whether `dotnet` may accept connections; until someone allows it, other machines
cannot reach the server. It also serves cache sets and the official tree `official
build` writes, takes an object's `Content-Type` from an official manifest that
names it, marks objects immutable and everything else `max-age=60`, and allows any
origin, so the portal's development server can fetch across origins.

`channel rehearse` takes a release through what happens to one on a person's
machine: install, start, start without a network, update, an update cut off
halfway, a machine that sleeps during a download and during play, a damaged
download, an update of a later state generation that does not start, a killed
game, a report and an uninstall. It signs the release again under a key and a
channel of its own and runs the release's own installer and launcher, with the
engine headless. After every scenario a version must start, and the saves must be
as they were, the player's and those of a developer on the same machine. `--on`
names a command that runs a shell on a clean Linux machine
(`--on "wsl -d clean --"`); without it the verb uses this Windows machine, gives
the programs none of its environment, and writes only under `--output`. `--reach`
names the address that machine reaches this one at when something in between
carries it.

`channel key` reads the fingerprint of a channel's root key from where the key is
kept and compares it with the official one
([`official-release.json`](../../src/Puck.Launcher/Release/official-release.json)).
It creates nothing and prints no private key. The official channel (`player`) is
published only under that key, and only once someone has compared the two and said
so under `confirmed` in that file. A test channel needs neither.

`channel publish` walks assembled folders (a host release, or every platform's
player folder) into such a tree: pass `--rid` and `--input` once for each runtime,
in the same order. It writes `<tree>/<channel>/manifest.json`, canonical and
unsigned, and every payload object under `<tree>/objects/sha256/<hex[0..2]>/<hex64>`.
`Puck.Launcher.Release.DirectoryReleaseSource` rooted at `<tree>` reads it as
written. A player folder's logs, bake intermediates and driver caches never ship;
`--exclude` leaves out more. Exit 1 the player folders are not one release, 2 an
unreadable input, an unwritable output or a manifest that does not validate.

`channel push` signs the release a tree holds and writes the tree through a
channel host: a deployment provider's installed host (`--host`, which also keeps
the root key), or a local mirror directory (`--to`, signed by the `--signing-key`
file, created on first use). It signs `<tree>/<channel>/manifest.json` with a fresh
issuing and application key vouched for by the root, valid for `--validity-days`
(at most the consumers' replay horizon), signing the tree in place: it replaces the
manifest with the signed one, writes it as an object of its own, and writes the
root's anchor as `<tree>/<channel>/trust.json` (to keep an unsigned tree, push a
copy). For the official channel it also writes the download page and the files it
offers beside the manifest. It then writes every object the host lacks, the channel
directory's other files, and the manifest last. `--sequence` must exceed every
sequence the root signed for the application before. Exit 0 pushed, 1 the host
failed, 2 an unreadable tree, a release that is not whole, or a usage error.

`channel install <signed tree> --to <install root>` installs the tree's payload
for this runtime exactly as a hosting machine does: the installer the payload
carries, fetched by its pin from `--source` (or the tree), installs the signed
manifest by its pin; it prints the installed version's directory. Exit 0
installed, 1 the release did not verify (unsigned, no trust anchor, no payload
for this runtime, an installer that does not match its pin) or the installer
failed, 2 the tree or the source could not be read.

`channel caches` carries a baked mesh store from a machine with a GPU to a release
built without one.
The sets live in a release channel's tree, the store `channel push` writes: each
mesh is an object named by its content pin (`objects/sha256/…`, the objects every
release on the channel shares), and each set is one manifest,
`caches/<backend>-<identity>/manifest.json`, listing every mesh's file name,
content pin and size with the hashes of the groups the folder's world planned
(`plan`). `produce` reads a complete player folder's backends from
`player.json`, computes each backend's mesh bake identity from the folder's own
build (as `mesh identity --build` does), and stages that identity's meshes and
manifest as such a tree in `--output` (absent, the folder's `player-caches/`).
With `--host <installed-host>` it then writes the tree through that channel host,
or with `--to <directory>` into a local tree: every object the store lacks
first, the manifests last, so a reader that finds a manifest finds its meshes.
The Azure host writes into the deployment's official content, signed in as the
Azure CLI's account, which needs write access there
([CI](../contributing.md)); run it from the repository
root. `status` answers, with no device and without downloading a mesh, whether a
release of a build would find whole sets in `--store` (an `https` URL of a
channel tree, or a directory): it computes each backend's identity from
`--build` (absent, the tool's own build), plans the world argument offline,
reads only each matching manifest and compares its plan. It names each backend
that lacks a whole set and what to run in the job summary and as a warning
annotation, and exits 1; the player pipeline runs it every time, holding nothing. `fetch`
computes the same identities for a folder built with `--no-bake`, reads each
matching manifest from `--store`, refuses one that names another backend or
identity or lists an entry that is not one mesh file of the set, plans the
folder's own world offline and compares it with the set's recorded plan before
taking any mesh. It then keeps each mesh `cache/meshes/<identity>/` already holds
with its pin's bytes and fetches the rest, many at a time, each verified against
its pin; only when all have verified do they move in, and the files the set does
not list leave. A backend with no matching set, a set whose manifest holds no
plan, or a set produced for other groups is reported in the job summary and
`--notes` with what to run, and exits 1; `channel release` then ships without it,
and a player's machine bakes what it needs. `--wait <seconds>` first looks again
each minute until that long has passed, so a set the GPU machine is still producing
is taken when it lands. It records each backend's outcome under `caches` in
`player.json`; when every backend is whole, `--notes` writes a release-notes
line naming each set. Exit 0 every backend whole, 1 a set was held, a manifest
was damaged or a mesh could not be fetched, 2 an invalid folder.

## `puck deployment`—hosted-world deployment groups

```sh
puck deployment prepare <package-directory> --silo <silo.json> [--output <manifest>] --label <label> --source-revision <sha> --engine <sha256/payload-identity> --persistence-contract <name> --peer-protocol-contract <name>
puck deployment status [group-file] [--json] [--host <installed-host>]
puck deployment finalize [--host <installed-host>]
puck deployment resume [--host <installed-host>]
puck deployment deploy <package-directory> [--operation <id>] [--host <installed-host>]
puck deployment rollback [--operation <id>] [--host <installed-host>]
puck deployment checkpoint [--request <guid>] [--host <installed-host>]
puck deployment restore <recovery-point> [--operation <guid>] [--discard-progress] [--host <installed-host>]
puck azure prepare-world-release [--output <package-directory>]
puck deployment qualify <source-manifest> <target-manifest> <fixture-directory> --source-engine <install root> --target-engine <install root> --output <evidence-directory> [--steps <count>] [--document-directory <asset-layout>]
puck deployment rehearse [<package-directory>] (--silo <path> | --install <install root>) [--extensions-dir <directory>] [--document-directory <directory>] [--mode scratch|durable] [--output <directory>] [--timeout-seconds <seconds>]
```

Only the subcommands that drive an installed release host take `--host`.

`deployment prepare` loads the validated silo inventory, requires one canonical
composed `*.world.json` output for every owner/world row, validates each beside
the silo's `documentDirectory` (the asset layout the documents run in, which the
package does not carry; a silo naming none refuses a relative asset path), and writes a
content-addressed manifest (`release.json` in the package directory unless
`--output` names another file) after hashing those definitions and the remaining
package artifacts. Stable owner/world identities and package paths are recorded
separately; authored `.puck` inputs are artifacts and are never treated as ready
definitions. New manifests require `puck.world.release.restore.v1` coordinator
support, including receipt-aware qualification and closed-group rewind enforcement.
Official preparation and bootstrap read composed published definitions, allowing
unfilled boot draws. Bootstrap retries compare exact published bytes, without
running those draws or comparing them with a newly initialized world.
Release operations select an installed `WorldReleaseHost` with `--host`, or require
exactly one installed host when no key is supplied. `Puck.Cli.Azure` contributes
the `azure` host and, separately, the `puck azure` verb; see
[extensions in the CLI](extensions.md#extensions-in-the-cli).
`deployment status` reads the managed group selected by that host. It reports the active and previous
releases, admission, rollback eligibility, pending phase, recovery scope, and next
operator action. Supply a saved group file for offline inspection; add `--json`
for the complete validated record plus the next action. A deployment without a
managed group is refused by name and returns exit code 2.
A release command that fails prints one `puck deployment <subcommand>:` line and
returns exit code 2; cancellation returns 130. A deploy, rollback, resume, or
discarding restore that does not complete, or ends with the source recovered
instead of the target committed, returns exit code 1, as does a `qualify` whose
pair ran and failed a leg's claim. A failed or canceled mutation directs the operator to inspect `status`
and use `resume` for unfinished work. Neither an exit
code nor a lost response establishes whether the durable operation committed.
`deployment checkpoint [--request <guid>]` captures a coherent recovery point
without stopping gameplay and prints its request ID, capture time, and world ticks.
It requires a managed closed group; older qualification captures without durable
boundary proof cannot be used for intentional rewind. `deployment restore
<recovery-point>` previews the saved release and ticks against current durable
ticks. Add `--discard-progress` to explicitly rewind the entire group, and optionally
`--operation <guid>` to identify that operation. Current request receipts survive;
the same `status` and `resume` commands handle interruption. The implementation is
under local acceptance and has not been accepted on Azure.
`deployment finalize` closes the current admitted rollback window with a
guarded group write; a deploy of the next release closes it the same way. It preserves gameplay, recovery history, and retained
artifacts. Repeating it after finalization succeeds without another mutation;
an uncommitted or closed deployment refuses. It uses the same configured Azure
group as `status`, and acquires the deployment controller lease before its write.
`deployment resume` reads the configured group's pending operation and resumes
that exact source and target. It loads verified retained packages, the retained
deployment inputs (compute parameters and template, bootstrap script) from the
release content store, and a pinned Key Vault secret version holding only the
signing keys and the inputs' pin. It never substitutes the latest secret value or
the current checkout's template. Missing or conflicting retained inputs refuse before a worker effect.
A recovered source is reported as a failed deployment, not a successful upgrade.

`deployment deploy` verifies the package, retains its files and versioned
deployment inputs, protects and pulls the exact source and target registry
digests, and runs qualification before entering the coordinator. A host whose
deployment declares its hosted data scratch replaces the hosted world instead: it qualifies the
candidate alone, then stops the group's compute, discards its hosted data and
bootstraps the release; everything below in this paragraph describes a durable
declaration. Repeating a
pending target resumes it. Another target follows whatever its predecessor left
(`WorldReleaseCoordinator.Succession` and `SupersedeAsync`): it accepts an
admitted release, closing its rollback window as it claims the group; it admits a
committed release first, and refuses with that release's cause when it cannot;
it abandons an operation still in Prepare or a first deployment that captured no
recovery root; and it recovers the source of any other unfinished operation,
finishing a drain's protected capture first, before qualifying against it.
Bootstrap refuses existing unmanaged
workers and persisted gameplay; a worker an earlier recovered bootstrap of the
group left is replaced with fresh compute, and a bootstrap's recovery deletes
its compute. Azure production runs this same command after
`azure prepare-world-release`.
Deployment automatically exports all source worlds at one simulation boundary.
The worker retains complete immutable checkpoints, and the CLI builds an isolated
fixture with the captured machine identity and fresh test signing keys. Source
admission stays open during export and qualification. A lost export response can
reuse its stable request ID; partial uploads have no published inventory. Bootstrap
builds its fixture from the retained package: each world's exact definition bytes
under an unowned authority root with no gameplay state. Managed deploy does not accept
a replacement fixture that could omit uncapturable live state. Each export also
pins the receipt index and chain selected in the checkpoint's publication queue.
Materialization retains those exact bytes and their sequence meaning under a new
unowned root. Every inventory row carries its receipt snapshot pin, including an
explicit empty history; a row without one is a malformed inventory.

`deployment rollback` selects the retained predecessor, exports current source
state, and qualifies the reverse pair before entering the same drain and cutover
transaction. It preserves progress earned since deployment. A pending operation
requires `resume`; an absent or finalized rollback window refuses. `--operation`
sets a stable operation ID for diagnostics. Explicit restore selects a retained
closed-group recovery point and requires `--discard-progress`. The Azure activation adapter has an atomic metadata
definition publisher, guarded by the operation and exact drained root, with
receipt-based retries. Metadata-only definition changes can proceed after
packaged qualification exercises the same forward and reverse transformation.
Changes to other definition sections, packaged dependencies, or metadata conflicts
found in the exported state refuse before the serving release drains. Activation
rechecks the actual drained checkpoint; a later conflict follows pre-commit recovery.
Every prepared package carries the one coordinator contract,
`puck.world.release.restore.v1`. A manifest without it, or with any other
contract, is refused by name. Update the CLI rather than editing or regenerating
a retained manifest.

`azure prepare-world-release` applies the official endpoint and delegated
admission bindings to the staged composed worlds, then hashes the complete
inventory. It reads the deployment outputs, `artifacts/release-source.json`, image digest,
and `artifacts/azure/silo-worlds`, and validates the worlds beside the checkout's
`worlds/debug`, the layout the image ships them into. Every world is pinned with its own retained
signing key at deployment. Temporary preparation keys are never packaged.

Deploy, rollback, resume, and finalization use a renewable Azure Blob lease to exclude competing
controllers (`WorldReleaseControllerLease`). A renewal attempt that fails or goes unanswered is retried on a
fresh request while the last confirmed renewal still covers the controller; ownership is lost only when storage
answers that the lease is gone or no renewal is confirmed within the safe lifetime. Losing ownership cancels
the CLI's child processes and closes its next-effect checks, and the verb's refusal names why the lease was
lost and the last external effect it started; the durable operation remains available for a later resume.
This controller lease complements the world's authority fences and publication
barrier. Guest mutations also serialize with bootstrap under a VM lock and check
the durable operation after waiting, refusing stale phases or release identities.
The bootstrap waits for private health; only the coordinator opens admission.
These checks do not retract an Azure operation already accepted by the service;
full cloud interruption acceptance testing remains required.

`deployment qualify` runs four isolated legs over a marked, coherent
offline fixture: both packages import the source state, then both import the
candidate's saved continuation. Complete checkpoint hashes must agree for each
pair of imports, and every leg must advance simulation and save successfully.
For metadata changes, both manifests must sit at their package roots with their
declared files present. The command retains and verifies those exact package
bytes, applies the deployment publisher to a disposable forward copy, and makes
both engines import it. It then reverses the authored delta over B's saved
continuation before both reverse imports. The transition decodes the fixture's
saved definitions beside `--document-directory`, the local copy of the asset
layout the hosting silo resolves its documents' relative paths against; omit it
for documents that author none. Evidence retains the original seed,
both transformed copies and their hashes; the source fixture stays intact.
The runner resolves each `--source-engine` and `--target-engine` install root
against its manifest's `engine` (the installed version's payload identity) and runs
each leg as a process of that install's own CLI, from its version directory, over a
fresh fixture copy whose silo document names only paths inside the copy and a
directory store. It retains the copied state and evidence under a unique output
directory.
Equal contract labels or an operator-authored receipt cannot replace these runs.
A pair that ran and failed a leg's claim exits 1 and names the claim: a packaged
engine that exited nonzero (with the end of its standard error and output) or
overran its five-minute limit, a missing or
incomplete report, lost receipts, or two imports that disagree. A run that cannot
exercise the pair exits 2: unreadable manifests, an unsupported pair, an unmarked
or mismatched fixture, an install that does not hold the release's engine, or an
engine that cannot start. Neither writes a receipt.

Each engine emits `puck.world.qualification-exercise.v1`: it inventories every
captured receipt before activation, looks up each original decision after import
and continuation, and checks duplicate and conflicting retries after draining.
Retries must leave the authority root unchanged. The runner independently computes
the expected inventory hash before starting each leg and refuses missing or
mismatched proof. Newly written receipts remain available to the reverse legs.

The fixture contains `qualification.fixture` with `puck.world.qualification.v1`,
a local `<fixture-directory>/silo.json` with the exact pinned release inventory, per-world signing
keys inside the fixture, `store/` with coherent authority state and required
neighbour definitions, and `state/` with the owned-world catalog. It must have
no production release binding or authentication provider. The inner
`deployment exercise <fixture-directory> [--steps <count>]` command, hidden from
help, belongs to this isolated runner, which runs it as the installed engine's own
CLI (a source engine built before `deployment` answers to `world release exercise`,
and the runner asks the engine's help which spelling it knows until no retained
release predates `deployment`): it opens the fixture's own admission gate and advances
the normal silo simulation. Do not point it at a live store. These tests cover
the supplied states; qualifying new gameplay values still requires representative
fixtures that reach those values. Machine and addon state that the checkpoint
contract cannot capture rejects qualification.
Rollback and restore remain hosted maintenance operations
until their coordinator can perform the corresponding guarded storage and
admission transitions.

`deployment rehearse [<package-directory>] (--silo <path> | --install <install root>) [--extensions-dir <directory>] [--document-directory <directory>] [--mode scratch|durable] [--output <directory>] [--timeout-seconds <seconds>]`
rehearses a deployment on this machine, against a local directory store, in the
path a deployment group's hosted-data policy selects. `scratch` (the default)
rehearses the replace deployment: the coordinator's bootstrap transaction from
its Drain phase (the definitions published through unowned roots, their
recovery roots, the group record in Activate), then the release's own silo
started on a managed silo document as a worker starts it, reached through its
loopback release-control routes. It passes once the silo opens admission, keeps
answering public health across a progress window and drains with a success code.
`durable` runs that bootstrap, then a reset deployment to a second release built
from the same documents under another label (the source drained and its roots
captured through its own `/release/drain` route, the drained roots reset, the
candidate started over them and admitted), then a third release whose candidate
is started naming the source release, which the silo refuses at activation; it
passes once pre-commit recovery restored the protected roots, restarted the
source and readmitted it, and the group serves the source with no pending
operation. Every silo of one rehearsal signs with the same keys. A failure prints
the private health reason and the last silo's own lines. The argument is a
release package, or a `puck assemble worlds --hosted` output, which is packaged first under
one generated owner.
`--silo` names a built `Puck.World.Silo.dll`, its executable, or a host release's
`puck` (run as `puck silo serve`); the release's machine providers must be
installed where the silo looks (`--extensions-dir`). `--install` runs the same verb
through an installed host release's own CLI, silo, extensions and asset layout;
without an argument it rehearses the release's own composed worlds. Qualification
is not part of a rehearsal.

Azure credentials, deployment ordering, and access restoration belong to
[`puck azure`](../contributing.md), which reaches these
verbs in process.

## `puck silo`—the hosting machine's programs

```sh
puck silo install
puck silo serve --silo <file> [--mcp <file>] [--extensions-dir <directory>]
puck silo tls --machine <file>
puck silo guard <request>
puck silo status
puck silo request <method> <path> [--timeout-seconds <seconds>]
puck silo probe <host> <port> <public-key-file>
```

`silo` holds the programs a hosting machine runs from the host release it
installed (built by `assemble host`, installed through the chain `channel install`
runs): `install` (its bootstrap, as root, with the protected bootstrap on standard
input; exit 0 the candidate is ready, 1 refused or not ready), `serve` and `tls`
(its services, which the systemd units `install` writes run), and `guard`,
`status` and `request` (the guest commands a deploying controller sends; `status`
prints the machine's engine, whether its silo runs, its release status and its
private health as one JSON object). A controller reaches them through one shell
function, `puck_silo` (`WorldHostLayout.SiloFunction`): a retained release built
before the CLI named them `silo` answers to `world host`, with `status` spelled
`probe`, so the function asks the installed CLI's help which spelling it knows
until no retained release predates `silo`.

`probe` checks a deployed world's QUIC reachability and that the endpoint proves
possession of the expected public key; it requires QUIC support and contacts the
supplied host. Exit 0 the endpoint proved the key, 1 it did not answer, refused
the connection, or presented another key within the probe's 20 seconds, 2 an
unreadable key file, a port outside 1 to 65535, or no QUIC on this machine.
`azure test-production` and `test-world-host` run the same probe in process
(`SiloProbe`).

## `puck official`—the local official tree producer

```sh
puck official build --tree <dir> --channel <name> [--engine <AppBundle dir>] --worlds <package> [--allow-dirty] [--wait <seconds>]
puck official verify --tree <dir> --channel <name> [--expect-commit <hex>]
```

Writes and verifies a `puck.official.manifest.v1` tree, which `puck channel serve`
serves locally: the shipped browser-wasm
engine (the AppBundle `--engine` names, or without it the one `build` publishes
from its own checkout first, as `assemble browser` does), the world schema bundle (the same `WorldSchema.Export`/`Bundle` path
`puck generate schema` writes its TypeScript from), the authoring workspace (every package the
`--worlds` package's worlds read, named relative to the worlds tree that holds
the packages), the world documents it authors, every world the `--worlds`
package itself authors fully composed (each resolved through its whole imports
graph, parsed, migrated, validated, and re-serialized, the package manifest's
entry first and named as the manifest's `entry`, every other world one a visitor
opens on its own, such as the website's tables), every text font those worlds declare (published as a `font` asset
pinned by the sha256 of its bytes, so a page letters a table in the world's own font), and every off-disk asset a music/table/tune/patch row
references—all content-addressed under
`<tree>/objects/sha256/<hex[0..2]>/<hex64>` (the same layout `puck channel publish`
writes and `Puck.Launcher.Release.DirectoryReleaseSource` reads) and
hash-checked, so `verify` and a client both catch a mismatch
by name. `build --channel` requires one portable directory name, refusing roots,
separators, traversal and device names before writing the tree.
`build` refuses unless `puck generate schema --check`
passes, unless the engine was built with the schema the bundle describes,
and unless the worlds tree is clean (or `--allow-dirty` is given); a refusal
exits 2.

The engine and the schema bundle each carry the world schema's content
identity ([`puck generate schema`](#puck-generate-schemaworlddef-json-schema)): the engine's build
reads the checked-in
`src/Puck.World.Schema/Schemas/puck.world.definition.v1.identity` into its
runtime configuration (`Puck.WorldSchemaIdentity`), and the generator computes
the same identity into the bundle's `x-puck.identity`. The engine reports it as `Version`'s
`schemaIdentity`, and World Studio boots an engine only when that value equals
the bundle's. `build` reads the engine's from the boot configuration in its
`_framework/dotnet.js` and refuses, naming both, when they differ or the engine
names none. Two commits whose schemas agree interoperate, a documentation commit
between them included; two whose schemas differ never do.

The manifest's `build.commit` and `build.dirty` name the worlds tree the build
read, not the build of the CLI that ran it:

- `build.commit` is the HEAD commit of the git checkout that holds the worlds
  tree (the directory holding the packages). A checkout is found by a `.git`
  entry in that directory or any directory above it. It is `none` when no
  checkout holds the directory, or when the checkout's HEAD names no commit
  yet. Inside a checkout, a git that cannot answer refuses the build rather
  than guessing.
- `build.dirty` is true when `git status` under the worlds tree reports a file
  the build reads: a tracked file modified, staged or deleted, or an untracked
  or ignored file. Ignored files count because the build publishes every file
  it reads, whatever git ignores. A change to a file the build never reads, or
  elsewhere in the checkout, does not make the tree dirty. A `none` build is always dirty, since no commit holds what it
  read.

A dirty tree is refused unless `--allow-dirty` is given. The immutable copy is
written to `<tree>/builds/<commit>/manifest.json`, so `builds/none/` holds the
latest build of a tree outside git. The world schema bundle also carries
`x-puck.commit`, the commit the generator was built at, and the engine reports
the commit it was built at; both are provenance, named in a refusal and never
compared. World Studio shows `build.commit` in its build line (`worlds tree
outside git` for `none`).

The manifest's `sources` list is the authoring workspace, published byte for
byte so a client can mount it and compile it exactly as on disk. It holds every
`.puck` source anywhere under the worlds directory, the
`<stem>.embeddings.json` and `<stem>.assets.json` locks a compile reads beside
a source, and every `.world.json` document with no `.puck` source. Document
names are unique ignoring letter case, because World Studio mounts these files
into a case-sensitive file system while a Windows checkout resolves them
case-insensitively: two files whose document names differ only in case
(`Foo.puck` and `foo.world.json`) are refused by name. Each entry's
`name` is its path relative to the worlds directory with forward slashes
(`standard/games/cards/klondike.puck`), beside the object's `path`, `hash`, `size`, and
`contentType` (`text/x-puck; charset=utf-8` for a `.puck` source,
`application/json` otherwise).

The `documents` list holds every document that workspace authors, anywhere
under the worlds directory. A document is named by its document name, the
spelling an `imports[].document` uses: `games/auction`, `puck`,
`standard`, `shards/quilt-ne`. `sources` is the only list whose names are
files. Each document carries its JSON (a source's compiled output, or a
sourceless document's own bytes), and its `source` names the `sources` file
that authors it: `games/auction.puck`, or `shards/quilt-ne.world.json` for a
document with no `.puck` source. A composition source that declares several
worlds authors one document for each, named beside the source by its declared
world name (`beacons/beacons.puck` authors `beacons/north` and
`beacons/south`). A source that emits no document authors none and carries no
document name: a module library such as `worlds/rulepush/hub.puck`, which
declares `module hub(...)` and no world, lowers to an empty document, so the
`hub` that `rulepush.puck` declares beside it collides with nothing. The library
is still one of the `sources`. A declared world is a document name like any other, held to
the same rule and refused with the same message: `beacons/beacons.puck`
declaring `north` beside `beacons/North.world.json` or `beacons/North.puck` is
refused, and so is the exact name beside `beacons/north.world.json` or
`beacons/north.puck`, because a reference to `beacons/north` resolves to that
file and never to the declared world. Each role is derived from the document: `shard` under
`shards/`, `standard` for `standard`, `world` for a document with a `documentId`,
and `fragment` otherwise. The root is the world production hosts, `debug`
(`worlds/debug/debug.puck`, the same world `assemble worlds --hosted`
packages for the silo). It resolves by name like every other document, so it can
be authored as `.puck` or as `.world.json`, and the build refuses when it is
missing. `composed[].name` is each composed world's document name, and `entry`
names the root among them, `debug`.

`verify` holds a manifest it did not build to the same rules. It refuses two
`documents` whose names differ only in letter case or repeat exactly, with the
message the build uses, and two `sources` whose paths do. `composed[].name` and
each document's `source` still resolve by their exact spelling. It also refuses
a duplicate name in any other list, a document name spelled as a file, a
`source` that names no `sources` file or cannot author the document, a
`composed` name that names no document, an `entry` that names no composed world,
and a source object that does not
hash to its entry. A document authored by its own `.world.json` file must be
that file's object byte for byte, and a `.puck` source authors documents only
in its own directory. `--expect-commit` refuses a `build.commit` other than the
one given, compared without regard to case. `build.commit` names the worlds
tree, so `verify` does not compare it with the schema bundle's `x-puck.commit`,
which is provenance.

No subcommand here uploads, signs, or drives a GitHub workflow: `azure
publish-static` uploads the tree with the deployment. The channel manifest is
replaced atomically, so a reader never sees it half written.

---

## `puck shaders`—shader compilation

```sh
puck shaders cache prune --unused-minutes <n> [--cache <directory>]
puck shaders collect <directory>
puck shaders compare <expected> [<actual>] [--build [--cache <directory>]]
puck shaders compile <source> --output <directory> [--name <name>] [--toolchain <directory>] [--stage compute|vertex|fragment] [--entry <name>]
puck generate shaders [--check]
puck shaders interface <source> [--write] [--echo]
puck shaders loop-weight <file>... [--toolchain <directory>]
puck shaders pipeline <source> [--inspect | --output <directory> [--root <directory>]] [--json] [--toolchain <directory>] [--cache <directory>]
puck shaders specialize <world> [--tree <directory>] [--target dxil|spirv] [--cache <directory>] [--includes] [--compile] [--serial] [--profile <directory>] [--edit-probe] [--output <directory>] [--emit <directory>] [--set] [--unit <name-or-identity-prefix>] [--binned <flags>]
puck shaders statistics [--directory <passes>] [--kernel <stem>...]
```

`compile` writes SPIR-V and DXIL for one HLSL source stage; `--entry` names its
entry point and defaults to `main`. `pipeline`
loads a `puck.render.graph.v1` graph document or reads a one-off shader as a one-pass graph,
validates its resource graph, and compiles every planned pass. With `--output`
it writes the source's `puck.shader.package.v1` source-closure package instead
([shader packages](shaders.md)), and given a package directory it verifies and
loads the package; `--json` writes the outcome as one object. `--inspect`
prints the execution order, dependencies and named outputs without compiling
shaders or creating a GPU device. A source or document that does not compile or
plan returns exit code 1, and compilation errors identify the source location.
A missing source, an unknown `--stage`, an unreadable file, a
missing shader tool, or a source edited while it was read is a refusal: exit 2,
reported as `puck shaders <verb>: <path>: <why>`.

`loop-weight` prints, for each function a DXIL kernel defines, its instruction
count, its deepest loop nesting, how many instructions sit at each loop depth,
and the sum over its instructions of 2 raised to each one's depth. WARP's shader
JIT does work that grows with that sum
([WARP's quadratic JIT](../upstream/warp-jit-quadratic.md)). A `.dxil` file
is disassembled with `dxc -dumpbin`; any other file is read as the disassembly
`dxc -Fc` writes. A Windows build writes each kernel's DXIL beside its source.

`statistics` creates each SDF compute kernel's pipeline on a headless Vulkan
device, as a World creates it, and prints the driver's registers, waves, spills
and private and shared memory per kernel on standard output, with every
statistic the driver reports on standard error. `--directory` reads another
kernel tree's passes; `--kernel` keeps only the named stems and refuses one
that names no kernel (exit 2). Exit **1** means a pipeline failed to create,
**2** a refused `--kernel`, an unreadable tree or no Vulkan device.

`specialize` composes one world's declared shade programs and plans the same
per-program kernels as runtime specialization, without booting a World or opening a GPU
device. It reports generated HLSL bytes, counter update sites, each kernel's
include count and closure bytes, cache identities, and how many DXC invocations
a compile would need. `--includes` lists the files and their UTF-8 sizes.
`--compile` runs the plans and repeats them against the warm cache, reporting
actual DXC invocations and the sum of their closure bytes per round. Use an
empty `--cache` for a cold count. Neighbour worlds are not visited. The default
target is DXIL; `--target spirv` audits Vulkan separately. `--serial` runs one
unit at a time for offline diagnosis; each completion reports elapsed time and
bytecode bytes. `--profile` saves DXC pass timing reports on cache misses.
`--edit-probe` adds a final round that changes one program's admitted output,
reports changed and reused keys, and compiles its misses. That round refuses
if the edit changes any keys outside the edited program or misses one of its kernels.

Use `--unit cel` to inspect a named program or pass an identity prefix to
isolate one definition. `--binned Full` selects just the binned views kernel.
Use comma-separated `SdfShadeVariant` flags such as `--binned Final,NoPaint`
to compile a particular variant offline. These flags supply assumptions for
the audit. The running World derives them from the bindings and view.
`--binned Final --unit plain` selects the kernel for unprogrammed pixels.

With `--compile`, `--output` writes one directory a program: the deployed
kernels with that program's specialized kernels in their place, which
`puck shaders statistics --directory` reads, and the program's generated
`sdf-shade.hlsli`, the HLSL those kernels were compiled from. `--emit <directory>`
writes each program's generated `sdf-shade.hlsli` into a directory of its own and
compiles nothing: a copy of the kernel tree with it in place of
`isa/sdf-shade.hlsli` compiles that program's unit with any DXC arguments, so a
kernel edit's effect on one unit reads in `shaders statistics` without the whole
set's compiles. `--set` plans one
unit a kernel holding every program as an arm, as a cold boot does; it is
refused with `--edit-probe` and `--output`.

`compare` holds every compiled SPIR-V module (`.spv`) in one tree to the same
file in another, byte for byte. Both trees are walked for SPIR-V, omitting
generated, vendored and published output directories; `puck shaders compare --help`
lists the shared pruning set. Files are matched by relative path; a module only
one tree holds, or one whose bytes differ (named
with its first differing byte), fails with exit 1, and a tree holding no SPIR-V
is refused with exit 2. DXIL is no part of the comparison, and a `.dxil` file in
either tree is ignored: Direct3D 12 is its one reader, so the shader build
compiles DXIL on Windows alone ([freshness](shaders.md#freshness)).
`<actual>` is the repository root when absent.
`--build` first builds `Puck.Shaders.Generator`, the shader build's host, then
restores and runs the build's own `CompileShaders` target
(`build/Shaders.targets`) in every tracked project outside `experimental/` that
declares a vertex, fragment or compute shader item, with the `dxc` on the path
and a shader cache that starts empty (`PuckShaderCacheDirectory`), so a second
host really compiles every output, with exactly the first host's arguments.
`--cache <directory>` names that cache instead of a temporary one and keeps it
afterwards; it must be absent or empty, or the verb refuses with exit 2, since
a filled cache would answer with bytes this host's DXC never produced. CI saves
the kept cache once the comparison passes. `collect`
copies the checkout's SPIR-V into one directory at its repository paths, the
tree `compare` reads on the other host. CI collects the Windows build's SPIR-V
and compares a Linux DXC build of the same commit against it
([CI tooling](../contributing.md)), the binding contract's cross-host gate
leg.

`cache prune` removes every file of a shader compiler cache that no compile has
used for `--unused-minutes` (at least 1): each entry (`*.spv`, `*.dxil`) and
each duration record under `durations`, judged by its last write time, which
every compile that reads or writes the file stamps ([freshness](shaders.md#freshness)),
and each staged publication (`*.tmp`) whose writer no longer runs
(`AtomicFile.IsAbandoned`). Any other file in
the directory stays. `--cache` names the directory; without it the verb prunes
the per-user cache the build and the other verbs share. It prints one line
naming how many files it removed and kept and their sizes. CI prunes its
restored cache before saving it. Exit 0 pruned (a missing directory holds
nothing), 2 a bound under one minute.

`generate` writes the files the C# model owns (`ShaderDeclarations`):
`src/Puck.SdfVm/Assets/Shaders/Sdf/isa/sdf-isa.hlsli`, the SDF instruction set's
enums and packed-layout constants, generated from `Puck.SignedDistance` by
`Puck.SdfVm.SdfIsaHlsl`; `sdf-render.hlsli` beside it, the constants the
renderer alone reads (`Puck.SdfVm.SdfRenderHlsl`); the instruction set's
fingerprint and the field's, recorded in
`src/Puck.SdfVm/SdfIsaFingerprint.cs`; every generated shader interface
(`<name>.interface.hlsli`). An engine package that declares pass-group members,
such as `overlay`, `place` and `sdf.film-grain`, owns the one include named by
its interface, found by that file name; the SDF kernels' interfaces sit at fixed
paths. A checked-in interface include that no package owns, and a package whose
include is missing or named twice, fail by name. `--check` writes nothing,
regenerates each file in memory and exits 1 naming each file that differs from
the model and its first differing line; CI runs it beside `puck generate schema --check`.

The model is in `Puck.Shaders.Model` and `Puck.SdfVm.Model`, which compile no
shader, so the kernel builds generate first: every project whose kernels
include a generated declaration references `Puck.Shaders.Generator`, whose build
writes each declaration the model has changed before those kernels compile. A
change that adds a declaration and a kernel reading it builds with an ordinary
`dotnet build`; the verb is needed to write the recipe and to check the tree,
and never to seed a header by hand
([generated declarations](shaders.md#generated-declarations)). Because a build
writes every declaration the model changed, `--check` in a git work tree also
fails on a file that matches the model only in the working tree while its
staged copy differs or is missing: the index must carry each generated file.
CI's formatting job installs its candidate CLI by building and packing the
checkout and runs the check before the solution build; the artifacts job runs
it after the solution build, with the CLI that build compiled, where the staged
comparison catches what the build wrote.

`interface` prints the [frame-block](shaders.md#frame-values-extent-and-ports) declarations
each pass of a graph document or one-off shader reads, or, with
`--package <id>` (such as `sdf.film-grain`), those an engine package declares,
its source argument then naming the directory its shaders live in; `--write`
writes each as `<interface>.interface.hlsli` beside its source instead, which an
engine package, compiled at build, checks in, and `--echo` also generates each
interface's echo pass as `<interface>.echo.hlsl`.

`package` compiles a graph document or one-off shader and writes its
`puck.shader.package.v1` package to `--output`: the source closure, each pass's
interface and generated declarations, and its SPIR-V and DXIL binaries, with a
manifest recording the compiler they were built with. Loading a package runs no
tool. `--root` is the directory every file of the closure must lie within,
the source's directory by default. The output is replaced only once the new
package is complete, and only when it is absent, empty, or already a package.
`--json` writes the outcome as one JSON object with `status`, `package`,
`code`, `name`, `files`, `passes`, and `message`. `pipeline` given a package
directory verifies the package and reads its binaries; with `--inspect` it plans the
package's document. A package is named by its directory, so its
`puck.shader.package.json` given in its place is refused. For a package, either
verb exits 0 when every pass compiled, 1 when a pass failed to compile, and 2
for a refusal (the message names its `SHADERSRC_` or `SHADERPKG_` code), a
missing source, a missing tool, or a source edited while it was read.

These commands use the same compiler and loader as live World pipelines.
The [shader reference](shaders.md#shader-pipelines-and-live-development)
owns the source-language, resource and toolchain contracts.
## `puck affected`—the checks a change needs

`puck affected` reads the working tree's changes against a base (`--since`,
`HEAD` by default, so only uncommitted work) and names what those changes can
break, and nothing wider. It only plans: [`puck gate`](#puck-gatethe-change-scoped-gate)
runs the plan. `--merge-base <revision>` takes the base as the merge
base of `HEAD` and that revision instead, so the commits a target branch gained
after the branch left it are never read as the branch's change; diffing against
the target's tip would count them. `--since` and `--merge-base` each name the
base, so passing both is refused. `--json` writes the plan as one JSON object
per line: what was compared (`changed`, `against`, `everything`), then each
chosen item's `kind` (suite, test, canary, canary-check, docs-check,
vnext, baseline), `name` and the `command` the gate runs for it.

- **vNext** owns every path under `experimental/vNext/`, including prose,
  trivia-only edits and deletions. A change there selects `vnext build` and
  `vnext laws` once, each followed by the full gate's `dotnet` command. The
  rest of `experimental/` selects nothing. Paths outside it use the root rules below.
- **Suites** follow the project graph. A changed project chooses its own suite
  and the suite of every project that references it, transitively, counting a
  build-order-only reference such as a test that launches `Puck.World`. A file
  no project owns, such as a test data directory under `tests/`, chooses the
  projects whose sources name that directory, spelled by its first two
  segments such as `tests/Puck.Counters` or `worlds/debug`. A file a
  project links into its own build from outside its directory, such as a shared
  fixture under `tests/Shared` or content copied from another project, chooses
  the projects whose project files include it as their own changes would, each
  include resolved from its project's directory and a glob matched below its
  last literal directory; one the root `Directory.Build.targets` links into
  every test project chooses every suite. A file under `.github/`, a workflow
  or composite action, chooses only through such an include: a suite whose laws
  read that tree declares it with a `PuckAffectedInput` item
  (`<PuckAffectedInput Include="../../.github/**" />`), and a source that names
  a workflow in a comment or as a datum it compares chooses nothing.
- **Baselines** follow the same reached projects: a baseline is chosen when its
  owning test project is reached, or a changed or deleted path matches the
  repository-relative data globs declared beside its artifact. The plan lists
  them in ordinal name order; `puck gate` runs their checks. A docs-only change
  selects none.
- **Tests**: a changed `.puck` source that declares `test` blocks, a changed
  disclosure fixture (`<stem>.disclosure.json`), and the fixture beside a changed
  `.puck` world are each a [`puck test`](#puck-testproofs-on-the-real-world) path.
- **Documentation**: a changed page of the documentation corpus, a C# change
  under `src/` or `tests/` that is not trivia alone, or a deletion outside `experimental/`
  prints a `docs-check` line and `puck docs check`, which the gate runs over the
  whole corpus ([`docs check`](#docs-checkthe-documentation-rot-check)).
- **Canaries** follow what they exercise. A canary is chosen when a changed
  file lies in its directory, or is a world, script or fixture its manifest
  names. Every canary is chosen when a changed file belongs to a project the
  `Puck.World` executable is built from (each canary boots that build), unless a
  manifest names the file or the documents below reach it, which choose only
  those canaries.
  A canary is also chosen for any file its manifest's documents reach, read
  with the documents' own readers: a world reaches the layers it composes,
  the neighbour worlds its adjacencies name, the `.graph.json` documents its
  `views.graphs` rows name, and the files of each post-process package its
  `views.post` rows name; a graph document reaches the pass
  shaders it declares and every file they include, each resolved as the host
  resolves it. A world is read composed and parsed but not validated, so a world whose
  adjacencies or post-process packages need the host's resolvers still reaches
  them. A world authored as a `.puck` source is read as the document it lowers
  to, so a canary whose manifest names the source reaches what the document
  does.
- A changed `.puck` or `.world.json` under `worlds/`
  chooses no canary when the document named by its stem compiles to the same
  value at the base and in the working tree. Both sides use the world's document
  reader, with the base's `worlds/` exported from git. Object
  member order and number spelling do not matter (`1.0` equals `1`, `0.50` equals `0.5`);
  array order and every member's value do. A JSON-to-source replacement judges
  both paths. The owner's suites and changed test blocks still
  run.
  Libraries and compositions keep ordinary selection, as do missing documents
  and failed compilations: none establishes that the compiled value is unchanged.
- A C# edit whose syntax is equivalent after stripping trivia chooses no suite,
  canary or baseline. Roslyn parses the base text from git and the
  working text with the same options, without a base build. Comments, XML
  documentation, whitespace and regions do not count; other directive tokens
  must match. Files with conditional directives are not judged because the
  comparison does not infer project preprocessor symbols. Added or deleted
  files and parse errors keep ordinary selection.
- A canary manifest edit confined to root `title` and `binding` chooses only
  that canary's strict load. Every other JSON field remains in the
  comparison, including nested assertion names and text. The plan prints
  `canary-check <directory>` and the shared `puck test --plan <directory...>`
  command, which the gate runs without building or booting a World. Invalid
  prose still fails strict loading. An execution or verdict field change chooses the run.
  These rules leave the gate's repository checks intact: format
  for changed C# sources, and docs citations in the GPU gate. JSON manifests are not formatter inputs.
- A restore lock (`packages.lock.json`) reaches its own project's
  suite alone, never the projects that reference it, and every canary only when
  its project is one the World is built from. Build infrastructure reaches every
  suite, and every canary only when the file is an input of the World build: one
  of the paths the World build key hashes (`ProjectClosure`), which
  include every file at the repository root. A shader source or include of a
  project the World is built from chooses the canaries whose documents reach it
  (a post-process package's stage sources with their includes, and the frame
  interface generated for it, are reached through the canaries whose worlds
  name the package in `views.post`, read as the rest of a canary's documents
  are), and every canary when none does.
- A file deleted since `--since` is reached through the documents of the
  base's tree: each canary's worlds and graph documents are read as the base
  recorded them, through the same readers, so a deleted pass source that a base graph
  document declared, or an asset a base world named, chooses the canaries whose
  documents reached it there. A base `.puck` source composes through an export
  of the base revision's document trees (`src/Puck.World/Assets`,
  `experimental/tests/Puck.World.Canaries`, `experimental/tests/Puck.World.Verdicts` and `worlds`, written
  by `git archive` to a temporary directory when the first document is read and
  deleted when the selection ends), because the composer reads files. A git run
  the export needs that fails, or does not finish within two minutes, refuses
  the selection by name. The canaries are today's, since only a canary
  that exists now can run. A deleted source of a project the World is built from
  chooses every canary, and its project's suites still run. Nothing reads a
  deleted file from disk.
- Build infrastructure (`build/`, `Directory.Build.*`, `global.json`,
  `Puck.slnx`) chooses every suite. Prose, `.claude/` and `editors/` choose no suites.

The plan names each choice:

```text
suite Puck.World.Tests
test worlds/debug/chess-tests.puck
test worlds/debug/hearts-disclosure.disclosure.json
canary tests/Puck.World.Canaries/self-update
```

A `test` line and a `canary` line each name a `puck test` path. Every manifest
under `tests/Puck.World.Canaries` is loaded strictly, so one that does not load
refuses the plan by name.

Each `baseline <artifact>` line is followed by its exact
`puck generate <artifact> --check` command, which the gate runs.

Exit codes: 0 planned; 2 refused (no repository, a base that does not resolve,
git or a manifest that cannot be read).

## `puck gate`—the change-scoped gate

Use `--fast` for the affected CPU suites outside the heavy set, changed-source formatting,
affected docs checks and the vNext build and fast laws when selected. Each build holds
the build lease and releases it before tests. The fast gate used by `puck agents` takes
the same steps. Choose either `--fast` or `--gpu` for a run, or omit both for the full gate.

`puck gate` is the batch qualification for a branch. It reads the change
against the merge base of `HEAD` and `--merge-base`, which is required:
the branch the change lands on is the caller's to name, since no default
could know it. It reads and plans the change once, as
[`puck affected`](#puck-affectedthe-checks-a-change-needs) plans it, before the
first step; every plan-driven step takes the plan's own items as its arguments
and is skipped when the plan chose none, so nothing plans the change again. The
steps run serially in this order:

1. `locks`: `puck locks --check`, run by the gate's own CLI before anything
   builds: `dotnet restore Puck.slnx --locked-mode --force`, reporting by name
   each project whose `packages.lock.json` no longer matches it or that has none
   ([`puck locks`](#puck-locksrestore-lock-files)). It writes no lock file. A
   failure stops the gate, since the build after it restores nothing.
2. `build`: `dotnet build Puck.slnx -c Release -nodeReuse:false --no-restore -v q -nologo`.
   A failed build stops the gate before it can use stale binaries. The build
   restores nothing, so no unlocked restore can rewrite a lock file the first
   step passed; CI pairs the same locked restore with a `--no-restore` build.
3. `trim analysis`: `dotnet build build/AotAnalysis.proj -nodeReuse:false -v q -nologo`,
   which compiles every AOT-compatible project under `src/` with the AOT, trim
   and single-file analyzers CI builds with. A local build leaves them off
   (`PuckAotAnalysis` in `Directory.Build.props`), so a call a trimmed publish
   refuses would otherwise first fail in CI. It compiles against the solution
   build's binaries into `obj/aot` and changes no other output.
4. `bootstrap`: `dotnet build src/Puck.Azure.Resources/bootstrap.cs -c Release --disable-build-servers -v q -nologo`,
   the compile CI runs over the Azure bootstrap [C# file app](../contributing.md).
   A file-based build reads `-nodeReuse:false` as its project, so it takes the
   SDK's switch instead, which leaves no build server behind.
5. `vNext build` runs `dotnet build experimental/vNext/vNext.slnx -c Release -warnaserror -nodeReuse:false`
   when the change touches `experimental/vNext/`. This solution uses its own build
   properties, targets and restore. A warning or error stops the gate before laws run.
6. `vNext laws` runs `dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build`
   on that build. The full gate runs every law. With `--gpu` it appends `-- --require gpu/`,
   so the group must exist and run. The fast gate appends `-- --fast` to skip laws
   marked `Slow = true`. Both show each skip and missing prerequisite with separate
   totals. A failed law or empty selection fails the gate. A law reporting `not run`
   fails only under a required prefix.
7. `suites`: the CPU tests (`--filter-not-trait Category=Gpu`) of every suite
   the plan chose, run by the gate itself side by side on the solution build's
   binaries (`dotnet test --project <suite> -c Release --no-build`, no second
   build), at most `--suite-jobs` at once (default: a quarter of the logical
   processors). A heavy suite (an assembly in `HostProcesses.HeavyTestAssemblies`)
   starts first and holds the shared `heavy` lease through admission and its
   whole run. Each suite echoes one verdict line with its wall time as it ends;
   a failed one's whole report, each failed test with its message and stack,
   lands in `gate.log`.
8. `tests`: `puck test <test-paths>`, every test path the plan chose in one run
   ([`puck test`](#puck-testproofs-on-the-real-world)).
9. `canary manifests`: `puck test --plan <canaries>`, the strict load of each
   manifest whose prose alone changed.
10. `docs check`: `puck docs check` when the change reaches the documentation
   corpus.
11. `format`: `puck format --check --file-list <file list>` over the changed
   sources `pull-request format` would format (`FormatSources.SelectChanged`:
   C# other than generated sources, and `.puck`, in either case, outside
   `experimental/` and `.noformat` subtrees, without an `<auto-generated` header);
   skipped when no such source changed.
12. `generate`: `puck generate --check`, every generated product that builds nothing, the list CI's
   `ledgers` job runs too.
13. `architecture`: `puck architecture --check`.
14. `verbs`: `puck generate verbs --check --headless-only`, which boots the headless World and fails on a console verb
    the catalog lacks, drops or records with another bindability or audience.
15. `generate browser-parity`: `puck generate browser-parity --check` when reached.
16. `canaries`: `puck test --gpu-jobs <n> <canaries>` for the canaries the plan chose, side by side, only with `--gpu`.
17. `Puck.World.Tests`: device suite, only with `--gpu`.
18. `Puck.DirectX.Tests`: device suite, only with `--gpu`.
19. `Puck.Vulkan.Tests`: device suite, only with `--gpu`.
20. `Puck.Platform.Windows.Tests`: device suite, only with `--gpu`.
21. `docs citations`: `puck docs citations`, only with `--gpu`.
22. `verbs windowed`: `puck generate verbs --check`, the full catalog check over a headless and a windowed World, only with `--gpu`.

The device suites run `dotnet test --project <suite> -c Release --no-build` over the
solution build's binaries, as the suites step does, since Microsoft.Testing.Platform hands
MSBuild switches to the test application, which refuses them. Each selects its device laws
with `--filter-trait Category=Gpu`, the trait GPU001 holds every class that opens a device to.
Each test application already runs its device laws one at a time: every class carrying
the trait joins one collection that disables parallelization
([Contributing](../contributing.md)). The suites step's CPU runs
take the complement, `--filter-not-trait Category=Gpu`. One list
holds that selection (`GatePlan.DeviceSuites`). A law walks the complete
root command tree: every `--check` command has a step or an explicit reasoned
exclusion beside the plan, every `generate` product that builds nothing is
covered by the `generate` step, and CI's `ledgers` job runs that same step. Another law holds this ordered list and help to that
plan.

Each baseline declares its owning test project and the data globs its tests read
outside that project's reach. The affected map selects the checks against the
same merge base as the suites. The gate runs each reached baseline once, after
the repository checks and before the selected GPU commands. The completeness
law requires every baseline check to have a baseline step.

Before each solution build, the vNext laws, the suites and tests steps, each baseline check, the canaries,
each device suite, each counters
workload and citations, admission uses
the thresholds [`puck lease load`](#puck-lease-loadthe-load-admission-judges)
reads, in-process. Disk decides: every heavy step waits while free disk is
under its pressure threshold (10 GB), since running out of disk is what fails a
build or a heavy suite. Memory gates no step: a World's own memory account paces
the memory it uses. CPU load only slows a step, so it is advisory: a step admitted while the
CPU is over the capacity threshold (50%) runs, and the gate prints the load it
ran under; the gate never waits or refuses for CPU alone. A step that opens a
device (including vNext laws even when the GPU is optional) also waits while the GPU's video memory is full beside another working device holder; the
build, the suites and tests steps and the baseline checks run no `Gpu`-trait test and never wait
on a GPU holder. A heavy suite (an assembly in `HostProcesses.HeavyTestAssemblies`, whatever its filter) also
waits for admission before taking the same `heavy` lease as `puck lease heavy`
for execution. It is granted on a fresh, nonwaiting reading under that lease;
lost headroom parks the same ticket without serving the lane. A validated ancestor lease admits one child lease at a time;
nested runs do not wait on their parent and siblings remain exclusive. Unleased
heavy processes still hold capacity back. A step with what it needs admits immediately. Otherwise the
gate reports waiting on stderr, naming the holder again when it changes, samples
every ten seconds, prints a still-waiting line after ten silent minutes, and
reports when capacity returns. A step waits at most thirty minutes and a heavy
suite at most two hours, since a full `Puck.World.Tests` under load takes up to
half an hour and a gate can queue behind two; expiry refuses the remaining run. Completed child processes do not hold admission; builds and
reusable MSBuild nodes are not GPU holders.

A failed build stops the gate. Other failed steps allow later checks
to run. Checks write nothing.
`gate.log` keeps every step's full output. Beside it, `gate.steps` flushes a line
at each start and exit, naming the step, its exit code (`-` until it exits),
elapsed whole seconds and an ISO-8601 UTC time from the CLI host's clock. The
console summary names both files. The format list is removed. Each
step's console verdict carries its wall time (`gate: schema passed (3s)`), the
canary step echoes each canary's `PASS`/`FAIL` verdict as it lands, and a wait for
host capacity names what holds it back: the process holding the GPU, named again
when it changes, or the CPU or disk reading.

The gate and its child verbs share the running CLI's immutable build. GPU work runs serially on a machine with no
competing GPU work.

Exit codes: 0 every step passed, 1 a step failed, 2 refused (invalid record,
missing merge base, admission timeout, or a CLI running from project output).
## `puck profile heap`—the large object heap of another process

`puck profile heap --pid <pid> [--min-mib <n>] [--depth <n>]` names the large object heap's
tenants of another .NET process from the runtime's own heap dump, the technique
`dotnet-gcdump` uses. The CLI opens an EventPipe session on the target's
diagnostics port with the runtime provider's heap-collect and heap-dump
keywords; the runtime runs one blocking full collection with every managed
thread suspended and writes each live object and root to the stream, which the
CLI reads. The target pays the collection's pause and nothing else, so no World
carries the trace-parsing package. The report starts with the large objects'
totals (objects of at least 85,000 bytes). `loh-after-bytes` gives the runtime's
generation 3 size after that same collection, including gaps. It reads
`unavailable` if the runtime omits the measurement. This generation size
does not measure the operating system's page commitment. On Windows,
`loh-committed-bytes` sums committed pages in the post-collection LOH
ranges reported by the runtime. This is a sample as the diagnostic reads
the events. A missing range report or page query gives `unavailable`.
The CLI remembers live type names under the user's Puck directory in `heap-types`,
keyed by process ID and start time. A later dump may omit type names already sent.
`reused-types` counts names recovered from an earlier walk of the same process.
Current names take precedence. `unresolved-types` counts the remaining live type
IDs, which appear as `type-0x…`. Each walk removes records for exited processes.

One `tenant` line follows per type and first holder, largest first, for every tenant of at least `--min-mib` MiB
(default 4). The threshold applies to the group's combined bytes. The report
also gives its largest object's size. The holder is the type of
the first referrer found, the key keeping a conditional weak table value alive,
or the kind of root that keeps it. Interior roots count against the object
containing the address. A dump with lost events or missing edges fails the
walk because its holder assignments would be unreliable. `--depth` (default
1) names that referrer's own first referrers too, as a chain `A <- B <- C`, so
an array a list or a record holds is traced to the type that keeps it. Reading the stream takes seconds on a heap of a few
gigabytes, and the pause shows as one long frame in the target's `host.frames`,
so the verb never runs during a frame-time reading. A World's process id comes
from `puck_world_start`.

Exit codes: 0 done, 2 refused (the process exposes no diagnostics port or the
runtime wrote no dump).

## `puck profile allocations`—what another process allocates, by stack

`puck profile allocations (--pid <pid> [--seconds <n>] [--output <file>] | --trace <file>) [--thread <id>] [--from <s>] [--to <s>] [--focus <text>] [--top <n>]`
attributes another .NET process's managed allocation by the runtime's own
allocation samples. With `--pid` the CLI records an EventPipe session on the
target's diagnostics port for `--seconds` (default 20) with the runtime
provider's GC and allocation-sampling keywords at verbose level, plus loader,
JIT and rundown events that name the code, and keeps the `.nettrace` at
`--output`; `--trace` reads a trace already taken, such as a
`dotnet-trace collect --profile gc-verbose` one. The runtime samples about one
allocation per 100 KB a thread allocates: by `GCAllocationTick`, or by
`AllocationSampled` in its place while any session in the process enables the
sampling keyword, as the World's own collector watch does from its start, so a
trace of a World with the GC keyword alone holds no samples. Each sample names
the type, whether it went to the large object heap and the allocating stack, so
the sums are bytes, which a speedscope conversion of the same trace (weighted
by time) cannot give. The first line's `sampler=` names the event read, and a
trace holding neither prints `unreadable` rather than a zero reading. The report lists every thread's bytes, named by
its outermost engine frame (the host loop, a job pool worker), every gen2
collection and every pause of 50 ms or more with its reason, then the bytes by
type, by call site (the innermost engine frame, so a collection's growth is
charged to the code that added to it) and beneath each engine frame.
`--thread` reads one thread (an id the thread lines name), `--from` and `--to`
read a window in seconds from the trace's start (the collection lines' `at-ms`
over 1000) to look at one stall, and `--focus` keeps the ticks beneath an
engine frame naming the text and lists the `path`s of callers from it outward.
The target pays only the sampling, so a recording can run beside a
`puck bench route` run; its figures are counts, never timings.

Exit codes: 0 done, 2 refused (no diagnostics port, or the trace could not be
read).

## `puck profile samples`—where another process's threads spend their time, beneath a frame

`puck profile samples (--pid <pid> [--seconds <n>] [--output <file>] | --trace <file>) [--thread <id>] [--focus <text>] [--depth <n>] [--leaves <n>] [--from <s>] [--to <s>] [--top <n>]`
attributes another .NET process's thread time by the runtime's sample
profiler. With `--pid` the CLI records an EventPipe session on the target's
diagnostics port for `--seconds` (default 6) with the sample profiler, plus
loader, JIT and rundown events that name the code, and keeps the `.nettrace`
at `--output`; `--trace` reads a trace already taken, such as a
`dotnet-trace collect --profile cpu-sampling` or `thread-time` one. The
profiler records each managed thread's stack about every millisecond, running
or waiting, so a thread's samples beneath a frame are its share of wall time
there. The report lists every thread's samples, named by its outermost engine
frame, then, of the samples whose stack holds a frame naming `--focus` (its
outermost such frame, so recursion counts once), the `callee` paths of
`--depth` frames beneath it (default 1), with `self` for samples in the frame
itself, each with its share of the focused samples. `--leaves <n>` names each
focused sample by its `n` innermost frames instead, innermost first (`leaf`
lines), so a copy, a clear or a wait is summed across every path that reached
it and reads with the callers that asked for it. The runtime samples a thread
where it can stop it, so a leaf that makes a native call (a block copy, a
timestamp read, a wait) also collects samples of the managed code that ran
before it: read a leaf's share beside a count of the work it names, and trust
the callee paths of whole phases over single leaves. `--thread` reads one
thread, and `--from` and `--to` read a window in seconds from the trace's
start. A frame thread's parts read this way are attribution on a machine
others share, never timings: for example `--focus
WorldViewGraphHost.CompleteFootprints --depth 2` on the World's frame thread.

Exit codes: 0 done, 2 refused (no diagnostics port, or the trace could not be
read).

## `puck test`—proofs on the real World

`puck test` is the one verb that proves behaviour by booting the real
`Puck.World` executable. Its paths name proofs of three kinds, and every path's
proofs run as one set: one World build (or `--world-artifact`), one compile
session, and one scheduler that starts every World process the run needs.

- **Test worlds**: a `.puck` source's `test` blocks, an authored world carrying a
  `schedule` and verdict rows, or a test-world document ([test worlds](#test-worlds)).
- **Canary proofs**: a directory holding a `canary.json`, or the file
  ([canary proofs](#canary-proofs)).
- **Disclosure fixtures**: a `<stem>.disclosure.json` fixture, or the `.puck`
  world it sits beside ([disclosure fixtures](#disclosure-fixtures)).

A directory holding a `canary.json` is that canary. Any other directory is swept
for all three kinds through the [file walk](#puck-searchcontent-search) (git's
view of the tree, so ignored scratch never answers as a proof), skipping worlds
that carry neither tests nor a schedule. `--filter` selects test worlds by
generated or authored test name, canaries by id and fixtures by name. A world
option applies only where it means something: `--reproduce`, `--workers`,
`--record` and `--compare` judge test worlds, and `--seed`, `--lines` and
`--actions` redraw a fixture's fuzz; each refuses a selection without its kind.

The scheduler (`TestScheduler`) holds at most `--jobs` World processes at once
(default: at most two, since a test worker boots its worlds unpaced and each
holds a whole World's memory), of which at most `--gpu-jobs` (default 4) are
canary legs on the GPU: a windowed leg or one requiring `gpu`. A test-world
batch worker, a fixture's worker and each canary leg each hold one process; a
canary declaring `"exclusive": true` runs each leg alone; and each `--workers`
count is a phase that starts only once the count before it has ended, so a
count's wall time is its own. Canary proofs report whole, in authored order, as
their legs land; test worlds and fixtures report once every process has ended.
The first Ctrl+C stops the run and every World process it started (exit 2).

`--plan` prints what the selection would run, counted from its documents and
manifests alone: each test world, each canary's legs, World boots, process
spawns, ceiling and placement, each fixture's variants and window, then the
builds the run may make. It builds and boots nothing, but still strictly loads
every canary manifest, which is the check
[`puck affected`](#puck-affectedthe-checks-a-change-needs) prints for a
prose-only manifest edit. With `--json`, a run writes one record per proof
(`kind` world, canary or disclosure; its name, path, verdict and artifacts, and
each kind's own counts) and one of totals; a plan writes one record per planned
proof and one of totals.

Exit codes: 0 every proof passed; 1 a proof failed (a failing verdict, a
reproduction, worker count or recording that disagreed, a canary that did not
hold, a disclosure leak); 2 refused (usage, a selection of nothing, a source
that does not compile, a manifest or fixture that does not load, a build or
boot refusal, a leg that did not finish, a disclosure run that set up something
other than its fixture or whose control disagreed, an environment that could
not run a canary, or a missing recording).

### Test worlds

Use `--filter '<name-or-glob>'` to select generated world names (`<source>~<test-slug>`) or authored test names. `*` and `?` are glob wildcards; repeat the option for alternatives. Selection happens before staging/composing the selected worlds and before deciding whether the run needs the heavy lease. The verb prints selected and skipped world counts; zero matches refuses with exit 2. The same selection applies to `--reproduce`, `--record`, `--compare` and every `--workers` leg. For example:

```sh
puck test worlds/debug/chess-tests.puck --filter '*illegal-knight*' --reproduce --jobs 1
```

The debug world's scoped replay proof runs with
`puck test worlds/debug/chess-tests.puck --reproduce --jobs 1`: it derives the
historical game's tape through the table's real move door, checks subsequent
scope hashes, loops, cancels on approach/engagement, and detects a deliberately
changed scope while another table's rigid body moves independently. A scope
verdict includes its row and body writers' edge latches and group progress; invalid
starting inventories and incomplete persisted hash tapes are refused by name.
Go's rules (`go-tests.puck`) and its game station (`go-station-tests.puck`),
Sternhalma's (`sternhalma-tests.puck`, `sternhalma-station-tests.puck`) and
backgammon's (`backgammon-tests.puck`, `backgammon-station-tests.puck`),
Mancala's (`mancala-tests.puck`, `mancala-station-tests.puck`) and
Reversi's (`reversi-tests.puck`, `reversi-station-tests.puck`),
Spider's (`spider-tests.puck`, `spider-station-tests.puck`, `spider-tables-tests.puck`),
poker's (`poker-tests.puck`, `poker-computer-tests.puck`, `poker-station-tests.puck`),
hidden ranks' (`hidden-ranks-tests.puck`, `hidden-ranks-station-tests.puck`),
dominoes' (`dominoes-tests.puck`, `dominoes-station-tests.puck`),
and Snake's (`snake-tests.puck`, `snake-station-tests.puck`),
beside it run with the same flags. Live scope
control is [`replay.scope`](state/worlds.md#hashes-checkpoints-and-replay).

A test world carries its own test. Its `schedule` section says what command to
submit and at exactly which simulation tick, acting as which seat; its
`verdict`-marked `state` rows say what the rules must conclude, and the rule
that decides each one writes the status plus the values its gate saw into that
row's own cells. A verdict row holds ints, so a value the gate saw of a `Fixed`
or a `Bool` row is written to a `witness` row of that kind, which names its
verdict and is printed with it (`saw=[hp=3 speed=2.25 open=false]`). `puck test` boots each world through the real `Puck.World`
executable, headless and unpaced, and reads the verdicts back out of the canonical state
export the world writes at the tick its schedule derives (the last scheduled
tick plus the declared `settleTicks` margin). Unpaced means the ordinary fixed
step loop advances exactly one simulation tick per iteration without sleeping
for wall time; command ingress, authority, physics and rules stay on their usual
paths.

A run is bounded by its progress, not by how long its ticks take on a loaded
machine. The verb waits past the export tick one simulated second at a time,
and the World answers each `world.wait` as it starts it, so every answer is a
tick the run reached. The first answer must arrive within three minutes of
launch, which covers start-up, loading and composing the world; each later one
must arrive within a minute of the one before it. A run that stops answering is
stopped and reported with its last answer, as a usage refusal (exit 2). The
World is given the longest run that bound allows as its own
`--exit-after-seconds`, so a host whose runner has gone stops too.

A path may name a `.puck` source instead of a document, which is how behaviour
is normally written: the source is compiled and the worlds its
`test` blocks generate are what run, one per
block, named `<source stem>~<test slug>` (a
[generated name](dsl.md#generated-names); a source whose file name carries `~` is
refused). A directory contributes the file carrying each document name: the
`*.puck` source that emits it where one does and its `*.world.json` document
otherwise, so a document beside the source of its name emitting that name is not
run. A source carries exactly the names it emits: a module library none, so a
`*.world.json` named like it runs and the library itself is still swept for its
tests, and a composition the worlds it declares, so its file runs once. A
single-document source with no test block also runs when its document authors
both a `schedule` section and verdict rows. It keeps its authored document name
and is composed and staged through the same path as generated tests. A sweep
skips other sources and refuses two files whose document names differ only in
letter case. A source that does not compile is exit 2; so is a single named
source carrying neither a test block nor a scheduled verdict document.

Four kinds of block reach this verb, and the generated world differs by kind:

- `test "name" { … }` at a world's root generates that world plus what the test
  asked for.
- `test "name" { … }` at the root of a source that emits several worlds
  generates one document per world, named `<source stem>~<test slug>` for the
  composition's `entry world` and `<source stem>~<test slug>~<world>` for each of
  the others. Only the entry is a world this verb boots, as a boot of the source
  starts there; the rest are armed beside it by its own `schedule.instances`. A
  composition with such a test and no entry is refused (PUCK104).
- `test "name" with module(arguments) { … }` generates the named module expanded
  with those arguments and nothing else. The generation line names the module
  and the arguments, so a failing run says which instantiation failed.
- A `test` written inside a `module` body runs once per distinct instantiation
  of that module in the source — each `use` and each `world name =
  module(arguments)` — under that instantiation's own arguments, and is named
  for the instance (`north a beacon boots dark`, generating
  `<source stem>~north~a-beacon-boots-dark`; a world declaration's name already
  heads its world, `north~a-beacon-boots-dark`). Instantiations that read
  identically run it once.

A world document whose `schedule` section declares `instances` arms those sibling
worlds beside the one the run boots with, steps them in the same host step, and
writes one state export per world at the tick the booted world's schedule
declares. Each world's verdicts are read from its own export and reported under
its name (`south/southStepped`); `--reproduce` compares every world's bytes, not
just the booted one's. A row's own `world` member addresses an armed sibling, and
is admitted only for the verbs whose grammar carries a world token — `body.fly`,
`body.pose`, `body.stop`, `player.join`, `player.leave`. Every other admitted
verb reaches the booted world whatever a row asks, so addressing a sibling with
one is refused when the document is validated.

Each generated world is staged in a directory of its own, under the file name its
`documentId` gives it, with every document its `references` reach composed beside
it from the directory each was authored in. A door onto a sibling document
crosses into it, and the sibling's way back naming the test world's id returns
to the instance the run booted. The
run also exports every instance a crossing starts whose document carries a verdict
row, and a block named for a sibling document in a test's `expect`
(`garden { … }`) lowers into that document's copy, so the verdict is reported
under the document's name (`garden/expect$1`) and fails when no crossing started
it.

This verb is the only door that runs a module's tests. `puck compile` lowers and
does not boot, so a module whose tests fail still compiles. A source that emits
several worlds is compiled to all of them, each world's module tests run, and a
subjectless `test` at its root becomes the composed run above.

What a scheduled row may say is closed on both axes, because a world document
travels and any boot can be asked to load one:

- The section runs only when the boot **arms** it with `--schedule-dir`, which
  `puck test` supplies. Any other boot of a document carrying a schedule
  submits no row, writes no export, and prints one line saying the section is
  present and unarmed.
- A row's `command` opens with a verb from a closed step vocabulary — state
  mutations, guarded transforms, body intents and poses, and joining or leaving
  a seat. Anything that touches the process, the clock or the filesystem
  (`quit`, `world.rate`, `world.save`, `world.load`, the capture and screenshot
  verbs) and anything that changes who may act (`world.grant`, `world.revoke`)
  is refused at validation, by name, with the row's index.
- A row's `principal` is `seat1`..`seat4`, parsed by the same grammar the wire
  codec enforces, so a seat the document admits is a seat a submission reaches.
  `console` is refused: it is trusted at every gate, so a step acting as it
  would prove nothing about authority. The power a step needs is authored in the
  document's own `grants`, and its starting state in its own `state` cells.
- A row declares the outcome it expects: `expect: "Submitted"` by default, or
  `expect: "Refused"` (optionally with `refusal: "<text>"` the recorded detail
  must carry) for a step whose point is that the world says no. Any other
  recorded outcome fails the world by name with the row's index, its command and
  what the run recorded. An outcome the **host** rather than the world answered —
  a handler that threw (`faulted`), a principal with no ingress (`unroutable`), a
  row still awaiting its answer (`pending`), or a refusal that never reached a
  handler (`[wire.reject: …]`) — is exit 2 instead: nothing about the world was
  measured.

```text
puck test <path>                       a .puck source, a *.world.json document, a canary
                                       directory or canary.json, a <stem>.disclosure.json
                                       fixture, or a directory swept for all of them
puck test <path> <path> ...            every path's proofs as one set: one build, one
                                       compile session and one scheduler
puck test <path> --plan                print what would run, building and booting nothing
puck test <path> --world-artifact <p>  boot this already-built Puck.World.dll instead of
                                       the stored build of the checkout's sources
puck test <path> --keep <dir>          run in <dir> and keep it: every generated test world
                                       in its own directory under <dir>/generated, beside
                                       the documents it reaches, every canary leg under
                                       <dir>/canaries, every fixture under <dir>/disclosure,
                                       plus transcripts, exports and manifests
puck test <path> --jobs <n>            run at most n World processes at once (default: at most 2)
puck test <path> --gpu-jobs <n>        run at most n canary legs on the GPU at once (default 4)
puck test <path> --reproduce           test worlds: restore each authority's checkpoint and
                                       replay its recorded input
puck test <path> --workers 1,2,0       test worlds: run every scenario at each Puck.World --workers
                                       count and require their hashes, snapshots, exports and
                                       crossing logs to match
puck test <path> --record <dir>        test worlds: keep each world's hashes, snapshots, exports
                                       and crossing log under <dir>/<world> (lane scratch, never
                                       committed)
puck test <path> --compare <dir>       test worlds: require each world to match its recording
puck test <path> --seed|--lines|--actions <n>
                                       disclosure fixtures: redraw the fuzzer's inputs
puck test <path> --cache-dir <dir>     share this device-cache root across workers and runs
puck test <path> --compile-work        report compile work and allocation for preparation and
                                       kept publication at exit
puck test <path> --json                one JSON object per proof, then one of totals, on standard
                                       output; every text line goes to standard error
puck test -h / --help                  this text
```

A world whose reproduction, worker counts or recording diverge fails the run
(exit 1), as a failing verdict does; a leg that did not finish, a missing
recording or a world that cannot be judged refuses it (exit 2).

Without `--keep`, the run uses a run directory under the temporary directory
that a passing run deletes and a failing run keeps and names (see
[Conventions](#conventions)).

Each collected world owns a numbered directory under `<dir>/worlds`, starting
at `000000/run1` (`000000/workers-<count>`, one per count, under `--workers`).
Its `out` exports, manifest and transcripts describe that scenario. Each report names the source and artifact directory. The worker uses
an isolated state root that each scenario starts empty.
`--reproduce` writes `reproduction.json` beside the transcript, one verdict per
authority; it creates no second run directory. `process-id` identifies the worker.
Ordinary scheduled boots attach no reproduction probe and write no reproduction
claim. Workers share the ordinary per-user device caches unless `--cache-dir`
overrides their root. Cache entries publish atomically; concurrent misses may
derive the same entry, and eviction simply makes the next reader derive it again.

A source compiles through the compile cache the game shares (`compilations` in
the [per-user Puck directory](../contributing.md)), as does every import its test
worlds are staged with, so a run over an unchanged source compiles nothing a
previous run or boot already compiled. A held compile stands only while every
file it read, and every path it probed, is unchanged.

Reaching the authored export tick is part of the verdict. A run that stops
early still writes an export — of whatever tick it reached — and the verdicts
read off it answer a different question, so each leg is reconciled against the
document before any verdict is reported: the tick reached must be the tick
declared (`exported at tick 2, authored 56`), and every declared `schedule.rows`
entry must have a recorded outcome at its own position in the manifest. A row
the run never got to records `unreached`, and a leg carrying one is refused.
Both are exit 2, not a failing verdict: nothing was measured.

A scheduled run is not resumable, and says so rather than half-supporting it:
inside an armed run `world.save`, `world.load`, `world.reload` and `world.undo`
are refused by name. A schedule carries no cursor — which rows have been
submitted is the process's own state, never the document's — so a restored,
re-read or rewound world submits every row again from tick 1 and measures a
different trajectory from the one the export was asked for.

Test preparation shares persisted source compiles, retaining generated test bytes
only while staging one source, and shares composed
imports with their authored-value origins. Each reader receives a fresh JSON
tree; editing an input invalidates the held composition. A staged root is consumed
once and written to disk, without retaining its composed image or scalar-origin
snapshot. Worker transcripts stream to disk, and verdict reporting reads one
world's pair of exports at a time. Both ordinary and reproduce runs use this path.
The work summary reports source compiles, compositions and shared images, worker
processes, container host boots, world runs, and exported authority ticks (excluding
the extra shutdown ticks). Executable build reuse is reported separately.

A worker process stays alive across its scenarios (the first boot in a process
pays the one-time start-up; later boots are cheaper) and boots each scenario
through the normal World composition root into a fresh native host with its own
state directory. The CLI and the local Operator's `puck_test` run one batch per
worker (`--test-batch`), and the worker exits with its batch. A directory's sweep stays
inside the checkout it starts in. It descends into no nested checkout (a worktree
under `.claude/worktrees`) and follows no link (`WorldCompileSession.TryCarriers`). No authority, clock, session allocator, guest memory, client
input producer or schedule carries from one scenario to the next. Reproduction
requires a capturable starting checkpoint. Native dependency validation,
singleton identity in child scopes and caller ownership of supplied singleton
instances are preserved, because every scenario builds the native container.
`--jobs` bounds the World processes the run holds at once, so the test worlds split
into at most that many batches, one worker each. For 96 scenarios,
`--reproduce --jobs 2` uses two workers, 96 native container boots and 96
authored scenario runs. The default of at most two leaves memory headroom on a
development machine; use `--jobs 1` alongside other heavy work.

A run of more than one world (a directory, or a source with several `test`
blocks) takes the machine's `heavy` lease, the one `puck lease heavy` and
`puck gate` use, in a slot of its own beside other admitted heavy holders. `WorldLaunch` admits before acquiring it for a worker;
parallel workers of the run share the execution hold, which ends with the last
live worker. Between worker-count legs, the next start waits for admission without
retaining the previous hold. The lane is the checkout's directory and the holder
is `test worker`. A lease wait prints `lease: … waiting for heavy lease held by …`. A
run under `puck lease heavy` nests as that holder's child lease rather than
waiting on it. A single world stays unleased, so a quick check never queues.
`--workers` re-runs the same worlds one worker count after another, never beside
each other, so a sweep's counts add no concurrency and a one-world `--workers`
run stays unleased.

Ordinary authoring runs every isolated test world once. `--reproduce` adds the
determinism qualification pass: the worker captures each authority's starting
checkpoint and the tape's input stream, restores that checkpoint in place, then
replays the input through the ordinary replay doors. Every completed tick's authority
hash, final machine cores and final canonical state export must match. A mismatch
names the authority and recorded tick. The authority hash folds arena rows from
digests cached by version, so every replayed tick is also compared with a full
recompute of the same state, and a difference fails the leg naming the stale
component (`differs from its full recompute in Arena`). Every probed leg also
fails when the always-on sample of that cache (one row and one segment per
hash) found a stale digest. The authored
schedule runs once: its outcomes and edit echoes remain in
`test-run.json`; replay consumes the resulting inputs instead of executing console
commands again. External input is captured once, so this checks deterministic
continuation rather than agreement between two samples of an external source.

`--workers 1,2,0` is the parallel tick's proof
([job system](jobs.md#the-parallel-ticks-contract)).
`Puck.World --workers N` sets how many threads run the engine's parallel
partitions, the frame thread included: `1` runs every partition on the frame
thread, and `0`, the default, takes the machine's logical processor count
(`JobWorkers`, the one worker-count setting the host's composition registers
for the job system); `--jobs` still bounds the worker processes that boot those
Worlds. State never depends on the thread count. For each count in the list the
verb runs every scenario as a full authored host run, the batch host with its
instance host and portal scan, under `<dir>/worlds/<n>/workers-<count>`, one
count after another, and prints each count's wall time. Each leg records
`reproduction.json` (each authority's per-tick state hash, from the same replay
probe `--reproduce` uses; its `divergence` is set only under `--reproduce`),
`snapshots.json` (each authority's delivered snapshots, one hash per delivery
of its tick and every entity entry in delivered order, so a count that delivers
the same rows in other positions differs) and `crossings.json` (every crossing
line the instance host narrates, stamped with the booted authority's completed
tick) beside its `out` exports and manifest. Every count must match the first:
a mismatch prints `DIVERGED` with the first recorded tick whose state or
snapshot hash differs per authority, the first JSON path where an export
differs, and the first differing crossing entry, and exits 2. Verdicts are read
from the first count. The first count also compares every recorded tick's
incremental authority hash with a full recompute, as `--reproduce` does for its
replay; the other counts take the incremental hash alone.

`--record <dir>` keeps the first count's `reproduction.json`, `snapshots.json`,
`crossings.json` and `out` under `<dir>/<world>`, and a later run with
`--compare <dir>` must match it the same way: the before-and-after oracle a
step that should not change semantics runs against. A recording is a lane-local
tool, never committed and never a gate; keep it under the lane's
`.claude/scratch`. Either flag records legs without `--workers`, at the host's
own count.

Only a rule's own effect writes a verdict row. The rule-effect door stamps the
firing's simulation tick into the row's reserved `$firedTick` cell. Generated
expectation rows seed that cell at zero, so recording all verdicts on their
export tick needs no arena reservation growth. The stamp is an ordinary
cell from there on, so the arena's export, the state hash and a checkpoint all
carry it — and a status with no stamp beside it is reported as "never evaluated"
whatever the cell reads, so a status a cell trait accrued into, or a scheduled
command wrote, cannot pass. Every other door refuses the write by name — the cell-mutation
door, a submitted state operation, and therefore a scheduled command, all with
one text — and validation refuses a verdict row that declares a value-over-time
trait (`advance`, `dynamics`, `cycle`, a cell `clock`, `draw`, `valuesFrom`), an
authored ceiling (no ceiling bounds a tick), or a cell capacity with no room for
the stamp.

A failing verdict is sticky: once a firing writes `fail`, later firings are
absorbed, for the verdict row and its witnesses alike, so the report names the
first failing tick and the values the gate saw then. An expectation is therefore written at the tick it becomes decidable — a
rule whose `else` branch fails pre-emptively settles the verdict on its first
tick and can never pass.

One line per verdict, naming the row, the status, the gate it claims, the values
it saw, and the firing tick. Refusals the run recorded (a scheduled command the
world refused, which a test world often schedules on purpose) print beside the
verdicts, read from the run's own `test-run.json` manifest.

A test world passes when every verdict passed and every row answered what it
declared; it fails (exit 1) when a verdict failed or a row's recorded outcome was
not the one it declared; and it refuses the run (exit 2) when it declares no
`schedule` section or no verdict row, when its leg did not reach its authored
export tick or account for every declared row, or when a row's outcome was the
host's rather than the world's.

The worlds are under [`experimental/tests/Puck.World.Verdicts`](../../experimental/tests/Puck.World.Verdicts/README.md);
the pairs reproducing each repaired hole are in
[`proofs/`](../../experimental/tests/Puck.World.Verdicts/proofs/README.md) beside them, run by
law rather than by a directory sweep.

### Canary proofs

A canary is a deterministic, stdin-driven behavioral proof that fits a strict
transcript vocabulary; `tests/Puck.World.Canaries/self-update` is the live one,
and the rest are quarantined under `experimental/`. Every manifest owns a
positive leg and an executable discriminating leg; both start from fresh state,
and the positive observation must turn red under the discriminator while the
declared opposite observation holds. Each leg boots the World headless or
windowed, or, for a `stub` proof, installs a private `Puck.Launcher.Stub` (built
once per run) and observes its launches. The runner keeps stdout and stderr
separate, closes stdin after the script, adds `wire.errors` and `quit` after it,
and kills the process tree at the manifest's `timeoutSeconds`. A leg that cannot
exercise its environment (no usable device, a missing shader tool) is
**unsupported**, not failed, and refuses the run. A script whose timing matters
states it with `world.wait`.

The manifest format (boot shapes, relaunch, schedules, fixtures, assertions and
their vocabulary) is owned by the loader in `src/Puck.Cli.Harness/Canary`, which
`puck test --plan` runs strictly over any manifest without building or booting.
Read the loader and its laws, not a copy of them here. A manifest is refused by
name when it names a member the loader does not read, a file outside the
repository, a file in its directory no leg names, or an id other than its
directory's name.

Each leg works in `canaries/<id>/<leg>` under the run directory, which its
`canary <id> <leg>: transcripts <path>` line names; `{run}` in a script names
that directory and `{fixtures}` the manifest's own. Which canaries a change
reaches is [`puck affected`](#puck-affectedthe-checks-a-change-needs)'s
question, and [`puck gate --gpu`](#puck-gatethe-change-scoped-gate) runs them.

### Disclosure fixtures

A world hides cells from some readers; the guarantee is that a reader the policy
excludes cannot tell the world from the same world without them. A disclosure
fixture checks it the only way that
covers every door at once: it boots worlds identical but for hidden state,
drives the same non-operator principals with the same inputs in each, and
compares what each principal received, byte for byte.

The fixture is `<stem>.disclosure.json` beside the world
(`puck.disclosure.fixture.v1`, its contract [below](#the-disclosure-fixture)). The
run compiles and stages the world as it does a test world, then runs one worker
process holding the heavy lease, booting one headless world per variant plus the
first variant again as the control, each through the real `Puck.World`
executable. In each world the variant's operator steps author the hidden state;
the observed seat runs the world's own schedule rows, the fixture's script and
the drawn console lines; and each session the fixture names is admitted
in-process and performs its drawn actions. Drawn console lines and session
actions follow each verb's argument forms (the usage its `help` text spells,
`CommandRegistry.Usage`), with every placeholder filled from the fixture's
`slots`. Each world writes a `disclosure.json` transcript
(`WorldDisclosureTranscript`) beside its exports.

A transcript is one ordered stream of raw events per recipient, each recorded
where it leaves the authority for that recipient and stamped with the tick it
arrived at: a console verb's answer as its handler returned it, the seat's
edit `echo`, `deliver.definition`, `deliver.state` and `deliver.snapshot` (the
snapshot as the federation wire encodes it), `deliver.answer`, a `query.*`, an
`outcome.*` (the typed completion as the peer wire's Completion lane encodes
it) and `lifetime` (a stream's attach, and its end with the cause, when it
happens). `WorldDisclosureComparison` compares each recipient's whole stream:
an event at another tick, in another order across doors, with another byte,
or missing, differs. Each leak names the principal, where its streams first
part (both events, the byte offset and the JSON path inside a delivered
document), and, as a reporting aid, every door whose own answers differ. A
server's activation id is the one run-local nonce, named by the order it first
appeared. The edit echo's connection and correlation ids are left out, not
normalized: the in-process transport mints them before the world sees the
submission, from one counter the observed seat shares with the variant's
operator steps, so they count the run's inputs and carry nothing of its state.
Operation ids are seeded per principal (`WorldOperationIds`, through the
console's `LoopbackTransport` and the sessions' envelopes alike), so the paired
worlds receive identical envelopes on every ingress.

A fixture passes when no principal can tell any variant from the first; it fails
(exit 1) for a leak; and it refuses the run (exit 2) for a fixture or world that
does not load, a world that did not finish, a run that is INVALID (a variant step refused, answered after the
fuzz window began when it was armed before it, or never answered; an operator
act refused; a step or script line at or after the export tick; a fixture
session the world did not admit; a variant whose steps left the authority's
live document failing validation, since a recipient's document edits would then
refuse for a reason hidden state decided), or a control that differs from the first
variant: such a recipient is told something with no hidden difference at all,
so the run judges nothing. `--seed`, `--lines` and `--actions` override the
fixture's draws; `--keep` keeps the staged world, every world's transcripts and
exports under `disclosure/<name>`. A changed fixture, or a changed world with one
beside it, is a `puck test` path [`puck affected`](#puck-affectedthe-checks-a-change-needs)
chooses, so the gate runs it.

The worlds themselves are quick: most of a run is the first boot's one-time
start-up, and each later world takes well under a second. The waits are the build lease and the heavy
lease, each up to two hours, and the World build of the checkout's sources has
its own thirty minutes once it starts ([waiting and
building](#where-the-world-artifact-is-built)), so a long build queue is no
reason to build privately; `--world-artifact` is for booting a build made
some other way.

### The disclosure fixture

A fixture is a world plus a `<stem>.disclosure.json` beside it
(`puck.disclosure.fixture.v1`, read by `WorldDisclosureFixture`);
`worlds/debug/disclosure-probe.disclosure.json` is the worked example. A game
fixture authors:

- **A `schedule` in the world.** Its export tick ends every run of the pair; its
  rows are the authored script for any seat (in the schedule's admitted verbs).
  The observed seat's rows are compared; another seat's rows are inputs only,
  identical in every world.
- **`admission` rows for the sessions it observes.** One row per tier, its
  `domain` the authority's name, `mode: FederatedAuthority` and an `Observe
  all` grant; the probe names them `replica` and `presentation`. A session meant
  to reach the write path also holds Mutate over the state section and Edit
  over the rows under test (the probe's `writer`: `Observe all`, `Mutate
  section:State` with an explicit `kindMask`, which an untrusted principal's
  Mutate row requires, `Edit state:hand` and `Edit state:pile`), or its
  writes stop at a capability denial before the policy under review. A session
  the world does not admit leaves the run INVALID: a fixture that names it
  claims its doors.
- **`observer`**: the seat (`seat1`..`seat4`) whose console session is compared.
- **`variants`**, at least two: each a `name` and operator `steps`
  (`{ "at": <tick>, "run": "<console line>" }`, run as the operator after the
  completed tick, as `world.at` runs a line) that author that world's hidden
  state: another value, a hidden cell present or absent, zero, one or two hidden
  members, or a hidden-only change later in the run. The first variant is the
  base the others are compared with, and the verb boots it twice: the second
  boot is the control, which must compare equal, or the run is refused as noise.
  Variants run the same number of installs when the fixture means to isolate
  content; a variant with one extra hidden-only install (the probe's `late`)
  puts the install's own timing (versions, delivery count) under test. A
  variant's setup must succeed and settle, or the run is INVALID rather than
  judged: every step and script line is pinned before the schedule's export
  tick; every step answers without a refusal or fault, and no operator act is
  refused on the edit echo; and a step armed before the fuzz window's `from`
  settles before `from`, so the probes that depend on it see the world the
  fixture describes. A step inside the window (the probe's `late`) need only
  settle before the export.
- **`script`**: the observer's own lines (`{at, run}`, any verb, operator-only
  verbs included so their refusal is compared too).
- **`sessions`**: the authorities in-process sessions are admitted from.
- **`fuzz`**: `seed`; `lines`, console lines the observer submits, drawn over
  every verb the registry lets anyone run less the fixture's `exclude` and the
  wall-time and resource verbs outside the guarantee
  (`WorldDisclosureFixture.OutsideTheGuarantee`), each in one of the argument
  forms its `help` text spells (`CommandRegistry.Usage`); `actions`, per
  session, drawn over `query.state [<row>]`, `query.where <index>`,
  `query.properties`, `set|add <row> <key> <value>`, `remove <row> <key>`,
  `generate <row> [<key>]`, `transform <transform-json>`,
  `act <phase-row> <sequence> <transform-json>`, `guarded <row> <key> <value>
  <row> <key> <value>` (a write guarded by a cell expectation) and
  `spatial <row> <key> <value> <x> <z> <x> <z>` (a write guarded by a spatial
  read); the window `from`..`until`; `slots`, each placeholder's vocabulary by
  the name the usage gives it (`row`, `key`, `value`, `transform-json`,
  `phase-row`, `sequence`, `index`, `x`, `z`, `text`, `principal`, `placement`,
  …), aimed at hidden, absent, public and other players' targets, with
  structured payloads (transform JSON) written whole; and `words`, the loose
  words and the vocabulary of any placeholder `slots` does not name. One draw in
  eight of a verb with forms takes loose words instead, which reaches its parse
  refusals. The vocabulary is the fixture's own, never read from either world.
  `slots` is optional: a fixture without it draws every placeholder from
  `words`.

A game's pair script is its schedule plus `script`: a sealed bid placed, a card
dealt and discarded, a whisper sent, a unit moved under fog. What a game cannot
spell as a console line or a session action is a door the harness does not yet
drive: a socket peer, a mounted addon, a federated traveller and an Observe
revoked and regranted mid-run.
Each is added as a principal of the same transcript, so a fixture written now
gains those doors without changing.

### Where the World artifact is built

`puck bench route`, `puck bench counters`, `puck test`,
`puck docs citations` and the MCP adapter's `puck_world_start` boot the Release build of `src/Puck.World`. They share one store of these builds, one
per source state, and build only when the store has no complete build for the
checkout's current sources. `puck test --world-artifact <dll>` bypasses the store
and launches the named entry assembly as given, which is how a run proves a
published package's World, or boots a build made some other way.

A build the store lacks takes the machine's `build` lease first
(`puck lease build`), so runs over different source states build one at a
time rather than all at once; a run that finds its build in the store takes no
lease, and a run that finds another building the same source state waits for
that build instead. The `build` lease is separate from `heavy`, which a gate holds for a whole
suite.

Waiting and building have separate limits. A run waits for other runs'
builds of its source state and for the `build` lease for at most two hours
(`CliLease.DefaultWait`, the one wait every machine-wide lease takes unless its
caller names another: the heavy lease, the build lease and the GPU lease a World
launch takes). While it waits, the lease prints
`lease: <holder> waiting for build lease held by <holder>; N queued ahead, ...` to standard
error when its place changes, and again every five minutes. The build itself
then gets its own thirty minutes (`WorldArtifactBuild.BuildTimeout`), counted from
the moment it starts. No verb's own run budget (`puck sweep --timeout-seconds`, a
suite's leg time) counts either wait or the build: a deep queue never shortens
the build, and never fails a run whose build was fine. `puck lease <name>
--wait <seconds>` is the one place a caller sets the wait, and its default is
zero. A start with `puck_world_start`'s `backend: vulkan` builds with
`-p:PuckShaderSpirvEnabled=true`, a different source state in the store from the
Direct3D 12 build, because a Windows build of one project otherwise ships no
SPIR-V and a Vulkan boot refuses.

The store is the `world-builds` subdirectory of the
[per-user Puck directory](../contributing.md):
`%LOCALAPPDATA%/Puck/world-builds` on Windows and
`~/.local/share/Puck/world-builds` on Linux. It is never inside the checkout.

A build is keyed by the sources it is made from. The key covers the World
project, every project it references (including `Puck.Cli.Worlds`, the world
compiler, and `Puck.Analyzers`, which carry no assembly into it), and every file those
project files import or link from elsewhere in the checkout, read as MSBuild
reads them, with a backslash as a directory separator on every platform. It also
covers every file directly in the repository root. For these paths, the key hashes
git's object ids in `HEAD` together with the content of every uncommitted,
staged, or untracked change that `git status` reports.
Changed outputs owned by `ShaderDeclarations` are excluded: the build regenerates
them from model inputs already in the closure. The source key is checked after
build admission and again after compilation, so real source edits still discard
the build while generator reconciliation does not. The machine's runtime
identifier and the build command line are part of the key too. Edits to
documentation, tests, or projects the World does not reference leave the key
unchanged. Worktrees whose World sources are identical share a build. Outside a git
checkout, no key can be computed, so the run builds under a name that no later
run can reuse.

On a miss, the run publishes the World into a new directory in the store.
The store checks for `Puck.World.dll` and, when SPIR-V is requested, the Vulkan
mesh stage `Assets/Shaders/Sdf/passes/sdf-mesh.frag.spv` before publishing or
reusing a build. A missing file in the cache triggers a rebuild. A publish
that omits either required file fails without changing the entry. A successful publish
atomically updates the entry for that key. Any earlier directory stays in place
until its leases are released. The closure builds into
the checkout's own `bin` and `obj` directories, exactly as `dotnet build
src/Puck.World -c Release` does, so sources an earlier run or a developer
already compiled compile nothing; only the published files go into the store,
and the Worlds run from there. The publish is ReadyToRun-precompiled for the
machine's runtime, one image per assembly (each made again only when its
assembly changed), so a boot runs precompiled code rather than compiling every
method it calls. Every MSBuild run the CLI starts in a checkout (`dotnet build`,
`publish`, `pack`, `restore` or `msbuild`, whichever verb starts it) first takes
that checkout's `obj/puck-build.lock` (`CliCheckoutBuildLock`) and holds it
until the run exits. A run that waits says so on standard error. Follow the
[checkout build rules](../contributing.md#repository-build-invariants)
for a hand build. A World started from the checkout's
`bin` (`dotnet run`) holds those assemblies open, so a store build of the same
checkout fails while it runs. A run that finds another run building the same key waits for that build
and uses it. The progress line
(`<verb>: building and publishing Puck.World once (Release, ReadyToRun) for source state <key>.` or
`<verb>: reusing the Puck.World build of source state <key>.`) goes to standard
error, so standard output carries only results. Each build is several hundred
megabytes. The store keeps the four most recently used builds, plus any build a
run still holds, and prunes the rest, under the per-user caches' one
[retention policy](../contributing.md). A build directory left by a killed run is
deleted after six hours.

Every new World publication forces a locked restore, including when only
a lock file changed. Reusing a stored build skips restore. A run that builds keeps the
build's standard output and error in `Puck.World.build.log` in its own scratch
run directory. A failed build's refusal quotes the output's first error lines,
or its last lines when none is an error, and names that log. `puck test` keeps
its run directory when the build fails and the directory holds that log;
otherwise it removes the directory unless `--keep` is supplied. Reusing a
stored build or naming `--world-artifact` writes no build log.

When a selected canary needs `Puck.Launcher.Stub`, the same helper builds it
with restore and `--output` into the run directory's `stub`. Its log,
`Puck.Launcher.Stub.build.log`, stays beside the output directory, so copying
the stub output into a leg's install carries only the build artifacts. This
run directory is also created only when the build writes output or its log.
Build log names come from the project name, so projects can share a log
directory without overwriting each other's output.

None of these verbs builds in place. `Puck.World` has a build-time reference to
`Puck.Cli.Worlds`, the world-authoring verbs' own executable, whose build compiles
the shipped `.puck` worlds; no other verb assembly is in the World's closure, so a
change to another verb, `puck test`'s runner (`Puck.Cli.Runs`) included, neither
rebuilds the World nor changes its key. For example, to exercise the update chain from this branch:

```text
puck test tests/Puck.World.Canaries/self-update
```

---

## `puck look`—a place from every side

`puck look <world> --attach <running World>` captures a running World through each of the world's fixed cameras and
writes the stills, one contact sheet of them and the same sheet in five grey values. A look is judged from every side
on settled scenes, and this takes all of them in one command.

```sh
puck look worlds/debug/labs/highland.puck --attach <process id> --cameras highland-overview,highland-cliff --output look
```

- **What it does at each camera.** It frames the camera (`view.override layout <name>`), waits for the bakes to stand
  at their demanded detail (`world.wait residency`) and then for the World's own work to settle (`world.benchmark
  settled work`: bakes landed, shaders specialized, lighting converged), both within `--settle` seconds (1 to 600, 90 by
  default), and takes a settled capture. The World keeps the last camera's view.
- **The cameras.** Every fixed camera the document authors, in order, or those `--cameras` names. A world that
  imports the standard also holds its character cameras, so a place usually names its own.
- **What it writes** into `--output` (`look` by default): `<camera>.png` for each still; `sheet.png`, the stills
  box-filtered to tiles `--tile` pixels wide (64 to 1920, 640 by default), row-major in the order taken, two columns for up to
  four stills and three beyond; and `values.png`, the same sheet with each pixel at the grey of its value band, which
  shows a scene's value masses with its colour and detail taken away.
- **What it prints** for each still: its tile on the sheets; its mean luma (Rec. 709 weights over the display-encoded
  channels); the share of its pixels in each of five equal value bands, dark to light; its three strongest hues among
  twelve named ones, each with its share of the pixels and its mean saturation (pixels under 0.15 saturation count
  toward no hue); whether its bakes settled; the World's settled stamp (`settled`, or `partial(...)` naming what still
  moved when the wait ended, such as a relight behind its age bound, which no wait clears); and the capture's own
  answer. A scene with one band holding most of its
  pixels has no value structure, and a palette is read from the hue line as numbers.
- **`--here`** looks through the view the World already shows, in place of the fixed cameras, and writes `here.png`.
- **`--reference`** measures each view against its reference, the same view rendered with no tolerance, and says
  whether it stands within the tolerance the World runs. It reads the
  tolerance from `world.tolerance`, holds the simulation (`world.rate pause`), takes the still, reads four
  frames as the display shows them, turns the reference on (`world.tolerance reference on`), takes it twice, turns it
  off again and takes the still a second time. Each change waits as a camera does, since turning the reference on or
  off moves what the tolerance decides (the rows a bake keeps, the light cell, the taps), so the World bakes and
  relights after it, and the first capture after each change is
  thrown away. A `taken under` line names the settled stamp of the still, the reference, the second still and the
  presented frames, so a reading taken while the lighting still converged says so. A reading whose two
  stills disagree on more than 3 % of the picture is taken again, up to four times, and one that still disagrees
  after the fourth says `NO VERDICT`. The view keeps its own exposure: a pinned exposure adapts nothing locally and so
  shows another picture, and a meter that travels during a reading shows as the two stills disagreeing. It prints a `settled` line for
  the still and a `presented` line for the worst of the four frames, which is what a player sees, and writes
  `<camera>.reference.png`, `<camera>.presented.png` and an error map for each (`<camera>.error.png`,
  `<camera>.presented.error.png`), whose red is an edge pixel outside the tolerance, green a smooth one, each brighter
  the farther outside, and blue a pixel left out.
  - `within` or `OUTSIDE`, and `outside`: the share of the pixels judged that lie outside the tolerance, against the
    1 % a view may have. A pixel is inside when each channel is within the tolerance's levels of what the reference
    shows over the square its content may have come from: `form` and `edges` together at an edge, and the larger of
    that and `light` elsewhere. The shares of the edge and of the smooth pixels outside follow, and `excess`, the
    levels by which ninety-nine in a hundred of the pixels outside pass it.
  - `edges`: the share of pixels read as edges, where the reference's luma ranges sixteen levels or more over the
    three by three pixels about the pixel. `place` is how far those edges sit from the reference's, in display pixels,
    at the fiftieth, ninety-fifth and ninety-ninth percentiles.
  - `smooth value`: how far every other pixel reads from the reference, in levels of 255, at the same percentiles.
  - `unstable`: the share either pair of stills disagrees on by more than a level, which shows something that moves by
    itself or has not converged; those pixels are judged by nothing. A view with a large share (a portal onto a view
    that renders at its own rate) has no verdict.
  - A light that moves by itself reads as error: hold a world's day clock first (`world.timeline hold <clock>`), and
    read only once the World reports settled (`world.benchmark settled`).
- **`--against <script>` and `--restore <script>`** measure against any configuration in place of the reference: the
  first script turns it on and the second turns it off. `--against "world.tolerance lag 1" --restore
  "world.tolerance lag 4"` reads what holding tiles costs the picture by itself.

Exit codes: 0 written, 1 the World or the document could not be read or no still was taken, 2 a usage error.

---

## `puck map`—a world from above

`puck map <world>` draws a world from above as a PNG and prints one legend line for each mark, headless and
deterministically from the world's own documents, so a person, a test or an agent can read what is where without a
screenshot. A running World draws the same map with its live bodies (`world.map`), and the `worldMap` image producer
shows it on a screen or in a HUD panel, round a body or a fixed centre (the standard's `mapSource` and `minimapPanel`,
in `maps.puck`).

```sh
puck map worlds/debug/labs/highland.puck --output .claude/scratch/highland.png --field moisture
```

- **The ground** is the world's presentation query field (the solid scene a camera, a probe and a pick ask), as its
  ground query answers it, coloured by height, shaded by a light from the north-west, lined with contours and leant
  to a steep colour where it is steeper than the world's own walkable slope (`collision.maxSlopeDegrees`; a world that
  authors none marks no ground steep). The colours are a paint (`WorldMapPaint`): the tools draw a world
  in the paint of the first map it shows itself (a `worldMap` source's `paint` setting), and a world that shows none
  in the engine's neutral grey relief.
- **The producer's settings** carry the rest of a map's look, each with a neutral default: `paint` (the ramp by
  height in shares or metres, the steep and void colours, contours, relief), `dots` (the bodies' colours and radius,
  and a state row keyed by body index that picks each body's colour or leaves it off the map), `level` (a state
  reference whose height floods the ground below it in a colour) and `center` (a fixed centre in place of a body).
  The image is painted again only when what it shows changed.
- **Over it** lie a field lattice row as a wash (`--field <row>`), every scatter copy the world's generator places at
  the fields' authored values as a dot coloured by prototype (dense cover as a faint wash; `--no-scatter` leaves them
  out), each other placement's origin, the routes' paths, the fixed cameras' view wedges and the spawn points.
- **The rectangle** defaults to the spawn points and fixed cameras, padded 40 m; `--bounds minX,minZ,maxX,maxZ` names
  one. `--pixels` sets the longer side (16 to 4096, default 512). North (-Z) is up.

The ground's heights are one derived product (`WorldGroundHeights`) that `puck map`, `world.map` and the `worldMap`
producer share.

- **Tiles:** the ground is the world's own lattice, anchored at its origin, so maps of one cell share their tiles. Each
  tile of 32 columns is derived from the part of the solid field that can hold a surface over it
  (`SdfFieldEvaluator.TryRestrictOver`): the instances whose solid reaches its column, evaluated alone.
- **Proofs:** each tile proves the air over its columns empty with that part's box bounds, so each column's probe starts
  just above its own ground. The probes take over-relaxed sphere steps and stop within a sixty-fourth of a column.
- **Cache:** a tile is cached across runs under the key of that part, its place, the column edge and the heights
  searched. An edit re-derives only the tiles of the instances it changed: moving the highland's ruins a metre
  re-derives 16 of its 182 tiles in about two seconds. A change to only a look (a colour, a paint) keeps every key. A
  player package carries the minimap's tiles prewarmed (`assemble worlds`, above).
- **One field:** the map builds the same field a World presents (`WorldPresentationField.Of`, its screen faces
  included), so the tools and a World share their tiles.

The output's second line says how many tiles were read back and how many derived. It also gives the box bounds,
probes and field samples the derived tiles took, and how many regions the field's index recorded. The highland
basin's 386-by-372 map derives from nothing in about six seconds on the Steam Machine's twelve threads. Scatter copies
cost more than the ground, since each is a ground projection of its own; `--no-scatter` leaves them out.

## `puck mutate`—sampled mutation testing

Build the suites in Release first. Run from the checkout with the source project name.

```text
puck lease build --holder audit -- dotnet build tests/Puck.Cli.Agents.Tests/Puck.Cli.Agents.Tests.csproj -c Release
puck lease heavy --holder audit -- puck mutate Puck.Cli.Agents --file src/Puck.Cli.Agents/AgentRunStore.cs --sample 60 --json
puck lease heavy --holder audit -- puck mutate Puck.Cli.Core --suite Puck.Cli.Core.Tests --suite Puck.Cli.Tests --sample 100
```

The verb lists every edit of the selected sources (negate an `if`, `while` or `?:` condition, swap a comparison,
equality or short-circuit operator, change an `int` or `bool` constant, omit a call statement, return early from a
method) and compiles them all into one assembly, a mutant schema, in which each edit stays inert until the
`PUCK_MUTANT` environment variable names it. An edit the compiler rejects alone is not a mutant and is counted as
invalid; an edit that compiles alone but not beside the others is counted as unrepresented, a real gap in the
measurement. `MutationSchemaLawTests` holds the schema to the single edits it stands for.

Each invocation makes a disposable local copy of the checkout, including its index and uncommitted inputs.
Allow temporary space for the Git object store, the files and the selected Release outputs. The copy shares
no Git directory, hard links or remote with the checkout. The schema goes into private copies of the suites
there so even a test that locates its repository from the assembly path finds the disposable copy.
Each host has its own temporary files and Git configuration. Git discovery stops above both the launch
directory and the directory xUnit switches to. A Git call that loses its `-C` cannot find the caller's repository.
This protects against accidental changes in trusted tests. It does not restrict arbitrary filesystem access.

The first control run of each suite records which test method reaches which edit. An edit no test reaches is reported as unreached and never run. The
sample (`--sample`, default 40) is drawn from the reached edits in an order fixed by `--seed` (default zero) and
each edit's coordinates. Each sampled edit runs only the tests that reached it, or the whole suite when it was
reached outside any test (a fixture or a child process) or during type initialization. `--all-tests` runs every
test against every sampled edit, to check that selection loses nothing. `--jobs` runs several test hosts at once,
which can fail a test that shares a machine-wide resource and credit the failure to the edit, so confirm a verdict you
act on with `--jobs 1`.

Use `--suite` once per suite that carries the source assembly (default `<project>.Tests`), `--file` once per
source file or directory, and `--line` with a single `--file` to revisit one line. Reach and score describe only the
suites named. Other suites exercise much of a shared project, so name every suite that carries the assembly before
calling its code untested. Each control must pass. A failure of a case the control passed detects the edit whatever
else ran. Without one, a run survives only if it executed the same cases as the control did for its tests, and any
other run is a host error. A reach recorded by a test the control
never ran (a helper another test starts in a child process) also runs the whole suite. The controls measure what the
healthy suite holds, unbounded, and each edit's test host and its child processes may then hold twice the most a control
did, plus 256 MiB, through `DOTNET_GCHeapHardLimit` and, on Windows, a job-wide commit limit. `--memory-limit-mb` gives
another bound, refused when it is less than the healthy suite needs. A run that exceeds its deadline (default four times the slowest control plus a
minute, or `--timeout-seconds`), exceeds its memory limit, or whose host the operating system ends (a stack overflow)
counts as detected: the change stopped the suite. A hung run is laid at the tests xUnit names as still running. An
edit that makes a test start a build can reach the memory limit before any test fails, so repeat an `oom` that names
no test with a higher limit before acting on it. Only
the selected assembly is recompiled, so a constant copied into another assembly or a separate executable started from
its usual build location never sees the edit.

The summary reports how many edits a test reaches, and of the sample the share detected with its 95% Wilson
interval, and the estimated score (reached share times detected share). `--json` writes one record per schema,
control, edit (`killed`, `timeout`, `crashed`, `oom`, `survived`, `error`, `unreached`, `invalid` or `unrepresented`, with
the failing test methods), test method (edits it reaches, sampled edits it ran against, edits it failed on, and those
it alone failed on) and summary. A surviving edit can be equivalent or a gap; inspect it before changing a law.
Exit 0 reports a completed measurement even with survivors. A failed control, a host error or no scorable edit
exits 2.

## `puck motion`—tick-pinned motion stills and contact sheets

`puck motion` is the one command for judging how a body moves, and how a
camera moves ([camera shots](#camera-shots)). It knows no avatar: what a
scenario needs the body to be wearing or holding, its own setup lines say. It boots the
real `Puck.World` on the world `--world` names (required: the world whose layout
the scenarios or the route are written for; windowed, always with `--devices none`, with a
state directory of its own that the run removes), turns `world.lockstep` on
before waiting for the bakes, selects the scenario file's layout (a world's
`motion` layout, such as the humanoid lab's (`worlds/debug/labs/motion-studio.puck`, run with
`--world worlds/debug/labs/humanoid.puck --scenarios worlds/debug/labs/humanoid-motion.scenarios.json`):
four cameras riding body 0, `profile`, `front`, `feet` and a world-axes `turn` camera), and runs each scenario from a
reset body on exact ticks with `world.at` and settled `world.screenshot … slots`
stills. The humanoid lab's scenarios run in its motion studio, a neutral grey
room with judging aids ([the studio](#the-studio)). It is GPU work: take the GPU lease and
run nothing else on the GPU beside it. One World runs every selected scenario;
allow for a cold mesh bake as well as captures and contact-sheet generation.

```text
puck motion --world <world> --scenarios <file>                     # every scenario of the file
puck motion --world <world> --scenarios <file> --scenario walk-stop  # one (repeat or list several)
puck motion --world <world> --scenarios <file> --list              # names, setup line counts, still counts and notes; boots nothing
puck motion --world <world> --scenarios <file> --reproduce         # everything twice in fresh Worlds, compared per still
puck motion --world <world> --scenarios <file> --output <dir>      # keep the output somewhere named
puck motion --world <world> --scenarios <file> --reproduce --cache-dir <dir>  # share a writable device cache across the fresh Worlds
```

Without `--output` the run writes to a kept run directory under the temporary
root, which a run six hours later removes, and prints it; pass `--output` for a directory that stays. The ticks come from the scenario file
and one start tick, the first multiple of 300 past the tick the World was ready
at, never from how long the World took to boot, so two Worlds pin every step
and still to the same ticks.

`--cache-dir` forwards the World's device-cache root, shared by both runs;
their state directories remain separate. In a sandbox, name a writable lane
directory so a refused write to the per-user cache does not make every boot
cold. `--timeout-seconds` is the budget for the **whole** run, both Worlds under
`--reproduce`, excluding a build; its default is 1500. Choose it within the GPU
lease's budget and leave time for the comparison.

Per scenario the output directory holds `<name>/raw/t<offset>-<camera>.png`, one
PNG per camera per still, named by the still's tick offset; `<name>/sheet.png`,
every camera with the frames left to right in bands of `--columns` (default 6)
at `--cell-width` (default 480) pixels, each cell labelled with its camera, its
offset from the scenario's tick 0 and its absolute tick, with a second line
reading `L plant R step | spd 2.50 | grounded`: each foot's plant state, the
body's eased speed and its facts at that tick; and `<name>/sheet-<camera>.png`,
one camera's frames. `manifest.json` (`puck.motion.manifest.v1`) lists per
scenario its setup lines, its steps, its cameras
and sheets and, per still, the tick, the capture hash, the pose hash, the
`body.where 0` read at that tick (position, velocity, facts), the `body.rig 0`
read (`speed`, and per foot effector its `planted` state, `weight`, `target` and
ground `normal`), the `world.contacts 1` read (grounded flag, planar speed,
obstruction normal) and the camera files. The composed four-up frame the World
writes beside the slot files is `raw/t<offset>.png` and is kept. The World's
transcripts are `stdout.log` and `stderr.log`.

Sweep windowed warmup and signal reads use ordinary display-paced presentation.
The capture tour enables lockstep before its prelude and pinned stills. Keep
lighting convergence out of frame-budget windows: converging all irradiance work
per frame can turn a short warmup into minutes and exhaust an attachment call.
A plan that changes clock policy must report it with its frame measurements.

### Controlled route measurements

`puck motion --world <world> --route <route.json> --backend directx --output <dir>`
runs the route a world authors (the debug world's forest route, `worlds/debug/forest.route.json`, for one) without screenshot holds. It records
the existing authority replay stream once, then drives it in two fresh Worlds.
`--against-world-artifact <Puck.World.dll>` selects the second build; without it the
first check is A/A. Both builds must support the same measurement protocol. Keep
the GPU lease for the entire run and exclude competing heavy work.

The Worlds start paused at tick zero with a pinned presentation clock and ordinary
budgeted lighting (`--paused --lockstep --budgeted-lighting`). Bakes and the renderer
become ready before ticks advance. After warmup, authority pauses while
`world.wait residency` waits for current baked geometry to land and its required
GPU upload to complete. It does not converge lighting or wait for changing pose
uploads to become idle. Opening metric reads run at the first measured tick's
command drain, before its authored commands. Closing reads use the drain at
lastTick+1. Only the
measured tick range is observed. The hold is outside both the timer and counter
endpoints. The report names the drain-phase counter interval separately from the
presentation-sample timer; direct paused reads can include extra presentation work
before resume.

Authored setup, input and presentation commands choose the body, camera, warmup
and measured interval; the runner embeds no avatar or forest behavior. Setup is
for presentation controls; authority changes belong in recorded input steps.
Recording starts before setup, and replay restores the boot image before
reapplying setup. Local presentation controls repeat while the tape supplies
resolved world-frame intent. Input masking covers commands and intents, not every
composition or mutation submission: the route plus tape identify the workload.
Simulation replay alone does not restore a camera or animation follower. Typed
setup and settlement receipts, authored endpoint checks and every scheduled
command's execution multiplicity must hold before a comparison qualifies.

The report hashes runtime assemblies, shader binaries/sources and runtime manifests
by relative path. Prepare Vulkan artifacts with `-p:PuckShaderSpirvEnabled=true`;
a Windows single-project build normally omits SPIR-V. Preserve complete immutable
packages between legs so a backend check names the code and shaders it ran.

`route-report.json` compares exact measured tick coverage and diagnostic signatures
of selected final composed program, camera and pose inputs, naming the first
mismatch. Missing or different traces are an unmatched workload even when authority
hashes agree. The replay verdict covers every consumed authority tick through the
after endpoint; the tape's last tick is an unconsumed guard. Work counters, storage
and transfers are results and may improve. The forest route selects the authored
High preset and checks effective settings and its position bounds. Inspect its
intermediate position receipts and separate untimed stills for canopy coverage;
coordinate bounds alone do not prove visible continuous forest.

Raw endpoint answers and both transcripts remain beside the report. The observer
and per-tick authority replay verification run in both measured legs and are
included in timing. GPU summary endpoint answers are completed-submission snapshots.
The separate `gpu-transfers` parser subtracts cumulative prefixes from the same
complete ledger domains and refuses changed, missing or decreasing domains.
Submitted and known-completed work are distinct; host writes and buffer-copy
payloads are not physical bus traffic. This is controlled tick-throughput evidence;
ordinary paced frame time and highest-quality/device qualification remain separate.
Memory readings include diagnostic machinery; normal-play physical budget
qualification is separate. Before claiming an optimization, establish A/A
repeatability, then interleave several A/B pairs under the same quality, cache and
readiness conditions.

### The studio

The humanoid lab's scenarios run in its motion studio
(`worlds/debug/labs/motion-studio.puck`, `motionStudio(at:)`, which the lab
stands at `humanoidMotionAt`), a 48 by 56 m room with 12 m walls, an open sky, a
floor top 0.01 m above the ground and a 3 m radius, 0.3 m tall disc at its
centre, so nothing else of the lab is in frame. The far end provides run-out
and camera clearance at the kits' 5 m/s walk and 10 m/s run. Its aids, as
offsets from the studio's centre in world axes:

| Aid | Where (offset from the centre) | What it shows in a still |
|---|---|---|
| Metric floor grid | the lane at x -18.5 to -13.5, z -3 to 21 (poses start at -16, 18, walking toward -Z) | 1 m lines (dark), 0.25 m lines (light) and a wide orange line every 5 m, so stride length, stopping distance and a foot's slide read against the floor |
| Height poles | x -13, z 0, 5, 10, 15, 20 | a red tick every 0.5 m and a yellow one every metre up to 3 m, behind the body in the `profile` camera: a jump's apex, the flight climb and the hip's bob |
| Contact course | x 10.5 to 13.5, z 15 to -21 | a 0.15 m and a 0.30 m step, a 15 degree and a 30 degree ramp (up and down), and a stair of six 0.17 m risers with 0.3 m treads, a landing and the stair down: planted-foot judgement on edges, slopes and risers |
| Disc | the centre | the 0.3 m step-up and step-down onto a round edge |

The course scenarios set `"layout": "motion-course"`, which swaps the `front`
camera (5.2 m ahead of the body, so inside the ramps it walks toward) for `rear`,
behind and above; switching layouts costs 150 ticks of exposure adaptation. A
scenario's pose is in world coordinates: the studio's centre plus the offset.

### Camera clearance

A camera that stands in a wall, or looks at the body through one, is a failed still, so
the run checks every slot camera at every still, from the stills' own
`body.where 0` reads. Each camera's rig is compiled as the World compiles it
(`WorldCameraRigCompiler`) and resolved against body 0's pose, giving the eye and
the aim point; the geometry is the one the seat camera's clearance keeps its eye
out of (`WorldCameraClearance`): the world's placements as `WorldPlacementStamper.EmitStatic`
emits them, read through the CPU field evaluator, which holds no body. An eye is
blocked when a 0.3 m sphere about it overlaps geometry, and a sight line is
blocked when a 0.05 m sphere swept from the eye toward the aim point (stopping
0.2 m short, so the floor the body stands on is not an obstruction) hits geometry. A
blocked camera is a problem of its scenario that names the scenario, the tick,
the camera, where the eye and the point are and the placement nearest the
obstruction (`scenario 'against-the-wall' tick 612 (t+0): camera 'motion-turn' is
blocked: the line from the eye (…) to the aim point (…) meets geometry …, nearest
placement 'motion-studio-room' …`), exits 1 and writes no contact sheet for that
scenario; its stills stay in `raw/` as evidence. A camera whose program anchors
on something other than its reference (a placement it rides, an entity, a
point) stands where that subject is, which body 0's pose does not say: it is
judged only at the eye the still's `world.view.camera` read names for it, and
fails only an eye inside geometry. The check is built before the
World boots, so a world it cannot read refuses the run. The shipped scenarios keep
the eye offsets of the `motion` layout (profile 5.2 m to the body's left, front 5.2 m
ahead, feet 2.2 m to the left, turn 3.8 m west and south of it in world axes) in
open air: the lane starts 6 m from the near wall, and the course scenarios use the
`motion-course` layout. `world.collision.probe` and the `cameraInside` capture
refusal need a field-selecting collision provider and a world-point camera anchor,
which the debug world's analytic provider and body-anchored cameras are not, so
they cannot make this check.

The engine exposes foot state as text, not as a drawing: `body.rig` reads each
foot effector's `planted` state and ground normal, and `world.contacts` the
grounded flag and obstruction normal. The run reads both at every still, prints
the plant states on the sheet and keeps all of it in the manifest; no per-foot
marker is drawn into the frame, since nothing in the renderer draws one.

### The scenario file

The scenario file passed to `--scenarios` is strict JSON
(`puck.motion.scenarios.v1`); a member the format does not name is refused. The
old debug world's prior-art manifest sits in `experimental/debug-world/motion.scenarios.json`.

```json
{
  "schema": "puck.motion.scenarios.v1",
  "layout": "motion",
  "settle": 45,
  "pose": [0, 0, 0, 0],
  "setup": ["body.register suit 1"],
  "scenarios": [
    {
      "name": "run-stop",
      "note": "What the scenario shows.",
      "steps": [
        { "at": 0, "run": "body.press run 1 2" },
        { "at": 0, "run": "body.fly 1 0 0 0 0 0 2" }
      ],
      "capture": [{ "from": 51, "to": 90, "step": 3 }]
    },
    {
      "name": "unsuited-run-stop",
      "note": "The same run out of the suit.",
      "setup": ["body.register suit 0"],
      "steps": [
        { "at": 0, "run": "body.press run 1 2" },
        { "at": 0, "run": "body.fly 1 0 0 0 0 0 2" }
      ],
      "capture": [{ "from": 51, "to": 90, "step": 3 }]
    }
  ]
}
```

| Member | Meaning |
|---|---|
| `layout` | The `views` layout every still is captured through. Default `motion`; a scenario may name its own, and the run switches to it (and waits 150 ticks) when it differs from the scenario before. |
| `settle`, `tail`, `pose`, `setup` | File-level defaults of the scenario members below. |
| `name` | Lowercase words joined by hyphens; the scenario's folder. |
| `note` | What the scenario shows and what to look for; printed by `--list` and kept in the manifest. |
| `setup` | Console lines run once body 0 is reset and posed, before it settles: whatever state the world needs the body in before tick 0, such as a register written (`body.register suit 0`) or a form worn. They run 3 ticks after the reset (`MotionPlan.SetupTick`), all on that tick, and are refused as `steps` are. A scenario's `setup` replaces the file's, and an empty list runs none. The verb gives the lines no meaning and checks nothing of what the body wears. |
| `pose` / `spawn` | `[x, y, z, yawDegrees]` or a `spawnPoints` id (`spawn` replaces `pose`). World coordinates; the humanoid lab's file defaults to the grid lane's start, `[-116, 0, 18, 0]`. |
| `settle` | Ticks body 0 stands still after the reset and before tick 0, at least 8 (`MotionScenarioFile.MinimumSettle`), which the pose, the reseed and the setup lines need. Default 45. |
| `steps` | `{ "at": <tick>, "run": "<console line>" }`, pinned `at` ticks after tick 0: `body.fly`, `body.press`, `player.signal`, `body.pose`, any verb `world.at` admits. `world.at`, `world.wait`, `quit` and `world.screenshot` are refused; the verb owns them. A step at a tick runs before the still of that tick, and a `body.*` step applies in the tick after it, so a still at the step's own tick shows the state before it. |
| `capture` | The ticks to capture, counted from tick 0: whole numbers and `{ "from", "to", "step" }` ranges. Any tick, here or in `steps`, is at most 9000 (five minutes at 30 ticks a second). |
| `tail` | Ticks the scenario runs past its last step or capture before the next scenario resets. Default 0. |
| `track` | `true` makes the scenario a camera shot ([below](#camera-shots)): the first seat's camera is recorded on every tick from 0 to the last and judged. Default `false`. |
| `subjects` | For a shot, the points it frames, as `{ "<name>": [x, y, z] }` in world metres: each one's place in the frame is plotted and measured, and it is marked on the plan. |

Each scenario starts with `body.stop 0` and a `body.pose` at its reset tick,
`view.reseed 0` a tick later and its setup lines after that, so it does not
depend on the one before it, with three exceptions the scenario must handle
itself: flight mode (a scenario that switches it on, `body.press flight 1 0.2`,
switches it off again before it ends), state its steps change that the next
scenario's setup does not write again (a suit press, for one: give every
scenario of a file that changes form a setup that names its form), and a
`body.fly` or `body.press` whose seconds outlast the scenario, which the next
reset cancels. Every pinned line the World refuses, a setup line included, is a
problem.

### Camera shots

A scenario with `"track": true` judges a camera instead of the feet: a fly-through,
a hand-over between cameras, a framing a seat eases onto. Write it for a layout
that shows the seat's own view (the standard player's `play`, whose one slot
the stills name `seat0`), start the shot with a step, and capture it through.
The gallery's introduction is the worked example
(`worlds/gallery/introduction.scenarios.json`):

```text
puck motion --world worlds/gallery/gallery.puck --scenarios worlds/gallery/introduction.scenarios.json
```

The run pins `world.view.trace begin` before tick 0 and writes the track to
`<name>/track.json` a few ticks after the last, and every still also reads
`world.view.camera`. Under lockstep each tick presents its own completed tick,
so the track is the authored motion itself, free of the machine's frame pacing.
A run with a shot starts its World with `--budgeted-lighting`: a camera that
crosses a whole world relights it on nearly every tick, and converging that
before each frame costs seconds a tick, so lockstep pins the ticks and stills
while the lighting is the budgeted lighting a player sees. Its stills are
therefore not bound to repeat pixel for pixel, and `--reproduce` refuses a shot.
Beside the sheets the run writes `<name>/track.png` and `<name>/track.txt`:

- curves of the eye's speed, acceleration and jerk, the look's turn rate, the
  look lead (the angle between where the eye looks and where it travels), the
  eye's height, the field of view, the eye's clearance from the world's
  geometry, and each subject's place across and up the frame;
- a plan seen from above: the path coloured by speed, the look drawn every
  second, `t+` tick offsets every ten seconds (the offsets the sheet's cells
  carry), the subjects, and the world's geometry cut at the height the eye
  passed each place;
- a section unrolled along the path: the geometry straight above and below the
  eye at every moment, so a skimmed ceiling or a crossed net shows where it
  happened;
- figures: quartiles and the worst frame of each rate, cuts, pops, the least
  clearance and every near miss (the eye within 0.3 m of geometry) named by the
  nearest placement, and each subject's time in the frame, its longest unbroken
  stretch there and where in the frame it sat.

A cut is a jump to the next shot rather than motion: a step that pops as the
camera's source changes (a framing handing the view back to the seat's own
camera), or one beyond 100 m/s or 1800 degrees a second. Each is listed with
how far the eye and the look jumped, and no rate is taken across one, so a cut
back neither sets the maximum speed nor counts as a pop.

The geometry is the one the clearance check reads (`MotionClearance`: the
world's static placements through the CPU field evaluator, holding no body). A
body the camera's carrier strikes (a companion meeting a standing body, say)
shows only in the motion: a pop, a stall or a look lead near 180 degrees.
A shot's cells are labelled with what the camera did (what placed it, its
heading and pitch, the eye's height) instead of the feet. A slot with no camera
program, a seat's view, is checked at the eye its still's `world.view.camera`
read names and fails only an eye inside geometry, since a seat view frames
whatever its world points it at.

`puck motion --trace <track.json> [--world <world>] [--subject <name>=<x>,<y>,<z> ...]`
judges a track taken any other way, a live `world.view.trace` of real play for
one, booting nothing: `--world` adds the clearance, the plan's floor and the
section, read on the CPU, and each `--subject` its place in the frame. It
writes `trace.png` and `trace.txt` to `--output`, or beside the track. Its
seconds are the presentation clock's (each frame's tick and interpolation
fraction), so a live track's rates are free of when the CPU composed each frame,
and its frame pacing is reported beside them.

`puck motion --trace <body.jsonl>` judges a body's motion the same way from a
`body.trace` file (`puck.body.trace.v1`, one line a tick), booting nothing. It
plots the body's speed across up, along its path and along the path it is
drawn on, its height beside where it is drawn, when it was grounded and when a
stair's line graded its walk, and its path from above. It then lists the moments
worth a look, found from the trace alone with no claim to author:

- a pop, a grounded tick whose drawn path speed or speed across up stands apart
  from both neighbours while they agree, as a stumble, a hitch at an edge or a
  drawn body catching up shows;
- a blip, an airborne run of one or two ticks in a grounded walk, and every
  longer leave with where it landed;
- a refused step-up or slope, a stall, and a deeper penetration.

A trial claims what a world must do (`motion-watch.puck`); this finds what the
claims did not think to ask, from a run of real play: take `body.trace <body>
<file> <reads>`, play, and judge the file.

### Reproducing

`--reproduce` runs the whole plan twice, in two fresh Worlds pinned to the same
ticks (`run-a` and `run-b`, each with its own sheets and manifest), prints one
line per still and writes `reproduce.json`:

```text
scenario   t+  tick  pose  hash  px differ  max   mean  verdict
walk-start  0   495  same  same          0    0  0.000  PASS
```

`pose` compares the tick-free pose hash, which proves the motion itself
repeated; `hash` compares the capture-scope hash, which folds the tick and
clocks and so agrees across fresh Worlds pinned to the same absolute ticks.
`px differ`, `max` and `mean` are the pixels that differ between the two runs'
camera files, summed over the cameras, the largest channel difference and the
mean channel difference. Both hashes must match. The pixel bound is **at most
20 changed pixels summed over all camera files of one still, with at most one
level of difference in any RGBA channel**. This admits only the parked
per-render residue; there is no percentage tolerance or mean-error allowance.
A missing image, a size mismatch, a hash mismatch or pixels beyond either bound
fails the run (exit 1). The table prints `PASS` or `FAIL` per still;
`reproduce.json` records both bounds and each still's `pixelsWithinBound` and
`reproduced` verdicts alongside the measurements. A passing pose hash alone
does not establish that the contact sheets repeat.

The full Direct3D 12 comparison passes: both hashes agree throughout, most
stills are pixel-identical, and the rest differ on a handful of pixels by one
level. Lockstep completes program and mesh
changes, irradiance and hosted machine steps before their frames are read;
machine source publication numbers alone cannot establish equal video pixels.
Investigate any failed still by scenario, tick and camera before judging its animation; the
[tick-exact procedure](../../.claude/skills/world-operator/references/captures-and-scripts.md#tick-exact-debug-capture)
describes the measurement sequence. Do not increase the bound to admit those
differences.

Exit codes: 0 every scenario ran clean, 1 a refused line, a missing still, a
blocked camera or a failed reproduction, 2 a refusal
(a scenario file that does not parse, a build, or a World that did not complete).

---

## `puck sweep`—a world's sweep

`puck sweep` reads every signal a world produces and writes one report
that a later sweep compares with.
It drives each World through its Operator attachment, so every line it sends is
an existing console verb or an authored `commands` row, and every answer is
that line's own. The plan (`--plan`, `worlds/gallery/sweep.json` by default,
against `--world`, the gallery by default) names what runs; add a signal or a
stop by editing it.

```text
puck sweep [--tour | --attach <world>] [--baseline <report.json>] [--output <dir>] [--cache-dir <dir>]
           [--no-headless] [--stop <name>...] [--scenarios <file>... | --no-scenarios] [--plan <file>]
           [--backend <backend>] [--capture-tool pix|renderdoc]
```

- **The headless leg** boots the world headless and unpaced, with no device and
  a state directory of its own, so it uses no GPU and runs beside a GPU job. It
  runs each tool for its bounded span (the fuzzer's 300 seeded steps, the
  traversal bot's studio and gallery passes, the chess table's scoped replay),
  then reads the signals: the watchdog, the tools' records, `replay.scope`,
  `world.rule.failures`, the colliders report
  (`world.debug-view report colliders --json`, read as JSON) and the contacts
  report (`world.debug-view report contacts --json`, also read as JSON), `world.budget`,
  narrowed `world.counters`, `world.addons`, `host.frames` and
  `host.memory collect`. The World boots with `--paused` before its first
  simulation tick, stays paused between calls and is stepped only
  inside the calls that wait for ticks, so a plan takes the same ticks however
  long the coordinator takes; the signals then read one frozen tick. The
  wall-clock metrics (`host.frames`, `host.memory`) are not compared exactly;
  only cache-independent `world.boot` counts are compared exactly.
- **The windowed leg** (`--tour`) boots a windowed World under the GPU lease,
  or drives the running World `--attach` names (a process id, attachment id or
  attachment file; a World `puck_world_start` started, say). It boots paused
  before its first tick (or pauses the attachment), waits for the renderer and
  bakes, advances its warmup with ordinary display pacing and reads the signals (bake and mesh-GI
  counters, `world.indirect`, GPU counters, `host.frames` standing and walking,
  memory), then enables lockstep for the tour: each stop runs the tour's reset lines and its
  own, waits for the bakes, arms its pinned steps a fixed lead after the tick
  they settled at (`world.at`), with `world.lockstep on` and camera framing plus
  `view.recenter 1` and `view.reseed 0` pinned to the start tick, and takes a settled capture pinned to a named
  tick (the start tick plus the stop's settle ticks). The
  stops cover every area indoors and out, a jump, flight and noclip, and the
  owner's walkthrough findings at their poses. `--stop` runs only the named
  stops, which suits tuning a pose on a World left running.
- **Route stops** play a route segment: a stop's `route` names a `test` block
  (`<source>#<test name>`, the debug world's in `worlds/debug/walkthrough-tests.puck`),
  whose `when` lines (seat 1's `player.signal` stick samples and button presses,
  its poses and its view) become the stop's pinned steps from its start tick, and
  whose export tick is the stop's capture. The same block, run by `puck test
  --reproduce` in the scenarios, shows the segment arrives and reproduces
  headless; the tour judges the windowed run's arrival by the block's own body
  position and grounded expectations, and reports a miss as `off course`. A stop's
  `captures` (`{ "at", "exhibit" | "name", "tolerance", "presented" }`) are stills
  pinned inside its timeline, written under `tour/<stop>/` and reported as stills
  of their own: one framed on an exhibit carries the text its creation authors
  (a plinth's label and plaque, read from the live World with `world.row`), the
  body's pose at its tick, `off course` when the body stood further than
  `tolerance` (0.5 m) from the spawn point named after the exhibit, and the
  mesh audit of its prototype (`puck mesh audit --cpu`, one run per stop, its
  transcript beside the stills), its metrics (`score`, `folds`, `flipped`,
  `slivers`, `open`, `nonmanifold`, `uncovered`) coloured by the tour's `audit`
  rules, written as signal rules are; a tour without them audits nothing.
  `presented` frames take a presented
  burst instead of a settled still. A route stop also reports `host.frames` over
  its timeline, which lockstep and the held captures make no frame-time reading.
- **Scenarios** run the plan's `scenarios` paths or file patterns (the default
  is `worlds/debug/*-tests.puck`), one source at a time through this CLI's
  `puck test … --jobs 1` with compatible boots reused within each source.
  `--scenarios` overrides the set; `--no-scenarios` skips it for focused runs.
  Each source's generated worlds, transcripts and exports stay under the sweep's
  `scenarios/<ordinal>/run` directory.

The plan refuses unknown JSON members at every level and refuses an empty
workload. Selecting no leg or scenario is refused; a report with no measurements fails.

`--backend` and `--capture-tool` forward to a newly booted windowed World only;
they require `--tour` and refuse `--attach`. Loading PIX/RenderDoc before device
creation lets a plan invoke the existing `gpu.capture` command with named objects.
`pipeline.inspect` accepts rendered node names from `world.counters gpu`,
including native World views, as well as authored pipeline names.

`--cache-dir` overrides the device-cache root for owned Worlds, as in `puck
motion`; fresh Worlds can share one writable scratch cache. Omitted, it keeps
the per-user cache. Cache-dependent boot counters are recorded but excluded
from exact comparison.
Scenario workers receive the same `--cache-dir` and explicit `--world-artifact`,
so an isolated cache or a chosen engine build applies to the entire sweep.

Each signal is red when a red rule of the plan holds or its line was refused,
amber when an amber rule holds, and clean otherwise. Silence is never success:
a signal is unmeasured when the World's attachment closed before it, the
sweep's time passed, the answer held no metric of its parser, or a rule reads a
metric the answer lacks. One evidence check covers every script line, signal
and recheck, including empty text and truncated output. A tour checks each
`world.at` result by tick and command after capture; an arm receipt proves
only arming. A reseed that restarts zero registrations fails. Authority stays
paused during bake waits and coordinator calls; explicit tick waits resume and
pause within one call, and each pinned timeline pauses at its capture tick.
Missing or refused prelude, reset, frame, motion and after lines
fail the stop. A stop's optional `expectedMotion` regular expression must match
its held body pose and rig; the outdoor stops require the destination instance,
so a capture before a portal crossing completes fails. A tool is unmeasured when it did not finish within its
ticks; a stop is unmeasured when the sweep could not reach it. Unmeasured fails
the run like red. A line that passes its own call deadline is unmeasured with that
reason and costs the lines after it nothing: the World stays up and the sweep opens
a new session on its attachment for the next line. A signal whose work outlasts one
call names a `pending` rule (`coverage.pending > 0`) and `maxAsks`: the sweep asks
the line again, each ask under the signal's own deadline, while the rule holds, and
a read still pending after the last ask is unmeasured. A signal the plan marks `recheck` (the watchdog, the rule
failures, the addons) is read again after the tour as `<name>.after-tour`.
`--timeout-seconds` bounds the whole sweep (default 2400), an attached World and the scenarios
included, and an interrupt ends it the same way; the Worlds, the GPU lease and
the processes the sweep started are released on every exit path. A rule reads `<metric> <op> <value>`, with
`==`, `!=`, `>`, `>=`, `<`, `<=` and `~` (contains), and a value that names
another metric compares with it. A parser turns each answer into metrics:
`cells` (`world.state`), `counters`, `frames` (`host.frames`), `pairs`
(`key=value` numbers), `report` (the diagnostic reports' findings by severity,
coverage and comparisons), `words` (`replay.scope`) and `text`, plus any
regular expressions the signal names.

The output directory holds `report.json` (`puck.sweep.v1`: every signal with
its colour, reasons, metrics and answer file, every tool, still and sheet), the
answers under `headless/` and `windowed/`, and the stills and contact sheets
under `tour/`, one `sheet-<group>.png` per group (findings, indoor, outdoor,
motion). Each still records `motion` (`body.where 0` and `body.rig 0`) at its held capture tick for exact pose and gait comparison. With `--baseline <previous report.json>` each signal lists what
changed under the plan's compare mode for each metric (`exact`,
`relative:<fraction>` or `none`), and each still its changed-pixel fraction: a
pixel counts as changed when a colour channel differs by more than the tour's
`levelTolerance` (16 levels), and a still whose fraction exceeds
`amberFraction` (2%) is amber; a `compare-<group>.png` sheet then sets each
baseline still above its current one. A signal difference outside its compare tolerance is red; a baseline signal missing from a selected leg is unmeasured. Each signal stores its rules' colour as `status` and the comparison's as `comparison` (red when anything changed, clean otherwise, absent without `--baseline`); the run's colour is the worse of the two, and a later sweep that takes this report as its baseline compares only `status`, so a comparison's red never carries forward. The report is a derived product: keep it in an ignored lane scratch directory and never commit it.

Exit codes: 0 nothing red or unmeasured, 1 something red or unmeasured, 2 a
refusal (a plan, a baseline, a `--output` that is the `--baseline` report's
folder, a build or a World that did not boot), 130 an interrupt.

---

## `puck soak`—package soak

```text
puck soak <package> --profile <file> [--list] [--output <file>]
```

`puck soak` holds a producer-built `Puck.World` package, such as CI's
`artifacts/world`, to the release profile `--profile` names (a
`puck.release.profile.v1` document whose schema `puck generate schema` generates); it
has no default. The release profile, `tests/Puck.Soak/release.profile.json`,
soaks the official world alone. It never builds: it checks that the package's
entry assembly is in the profile's publish mode, installs a clean copy, then
runs the stability matrix on that copy's World offscreen through the same leg
machinery as `puck bench counters`. Each cell is a workload at one resolution on one
backend, booted from a fresh state root. `--list` checks the package and prints
the matrix and every cell's script without booting anything. The run writes a
`puck.soak.report.v1` report to `--output` or its run directory, which a run
without `--output` keeps and names (see [Conventions](#conventions)); every
report, script and overlay is replaced atomically. It is a manual check: no
workflow runs it, so run it on a machine with the GPUs the profile names
before a release. A behaviour proof against a package's World is a
`puck test --world-artifact` run, not a profile member.

The profile's model (`ReleaseProfile`, read strictly by `ReleaseProfileLoader`),
the cell plan (`SoakPlan`) and the judge (`SoakJudge`) own what the profile
records, what each cell checks, what each verdict means, and which thresholds
are set or deferred; their laws hold each.

Exit codes: 0 every cell passed, 1 a cell failed, and 2 for a refused profile,
package or plan, or for a blocked check when nothing failed.

---

## `puck docs`—the documentation family

```text
puck docs build [--output <directory>] [--site <path>]
                                            stage the website reference (default <repo>/artifacts/docs)
puck docs check [<document> ...]            check links, symbols, code locations and quotes, and corpus rot
puck docs citations [--enumeration <path>]  check the console-verb tokens skills and XML docs cite
```

### `docs build`

Runs the pinned DocFX tool and stages `reference/` (with the site overview as
`reference/overview.html`) and `_theme/` under the output directory, which
defaults to `artifacts/docs` at the repository root. An output directory that
already holds `reference/` or `_theme/` is refused. `--site <path>` stages a
site DocFX already generated from this checkout instead of running it: the
site's directory, a zip archive of it, or a directory holding only that archive,
which is how a workflow artifact downloaded without extraction arrives. A site
without `index.html` is refused, and so is an archive that is not a zip; the
application bundle stages the documentation workflow's site this way
(`puck azure build --documentation`).

### `docs check`—the documentation rot check

The check that keeps the hand-written pages from rotting
([the rules it holds](../contributing.md)).
CI's `verify.yml` runs it on every push (`documents` job), and `puck affected`
selects it when a change touches a corpus page, a C# source under `src/` or
`tests/`, or deletes a file outside `experimental/`. With no document named it checks the whole corpus,
derived from the tree rather than listed: `AGENTS.md` and `README.md` at the
root, every markdown file under `docs/` (not the image packs in the
subdirectories of `docs/game/art/`), under `.claude/skills/` (not `evals/`) and
under `worlds/`, and every `README.md` under `src/` and `tests/`. A page whose
opening lines say it is generated and not hand-edited (`docs/world-name-registry.md`)
is left to its generator's own check. Naming repository-relative markdown files
checks exactly those instead, including ignored reports, reviews and research
under `.claude/scratch/`, or an absolute path to a markdown file outside the checkout.

Every prose `path:line`, `path:start-end` or `path#Lline` citation must name a
file and a valid inclusive, one-based range. The checker reads Git blobs at
HEAD, rather than uncommitted source edits, and documents name no revision.
Paths resolve relative to the document or repository, then by a unique suffix
at HEAD. A link's full target disambiguates its bare filename label;
links into another worktree are mapped to this repository's Git blobs. Compact
lists such as `path:12`, `:24`, `:65` retain the preceding path on that line.

A fenced block introduced by a citation immediately above it (blank lines
allowed), or in the bullet that owns the indented block, must appear in the
cited file. Whitespace runs collapse to one space; other characters, including
comments and ellipses, remain literal. A matching block must start within five
lines of the cited range. The checker searches the entire file to distinguish
drift from a missing quote, preferring a nearby match when text repeats. It
prints **verified**, **drifted** with the true line, or **not found** for each
citation, and counts each verdict per document. Drift and missing files,
ranges or quotes fail the run. Without a block, **verified** confirms only
existence and bounds; it does not establish that the cited line supports the
surrounding claim. Fenced examples are not themselves parsed as citations.

Durable corpus pages receive an advisory to replace line citations with
symbols. Their locations and quotes still undergo the same accuracy checks.
Reports outside the corpus may carry dates, revisions and scratch paths; the
durable-document rot policies below do not apply to them.

Each page is checked for citations that stopped resolving: relative markdown
links, backticked rooted repository paths (`src/...`, `docs/...`, `tests/...`,
`build/...`), and backticked bare filenames (looked up in an index swept from
`src/`, `docs/`, `tests/`, `build/`, `worlds/`, and `.claude/skills/`—enforced
under `src/` and `tests/`, advisory elsewhere, since a `docs/` document
legitimately names out-of-repo files).

A code span outside a fenced block that is shaped like a dotted C# name—two or
more segments, each opening with a capital, optionally ending in an argument
list, type arguments dropped (`RuleCapacity.MaxPredicateTokens`,
`DocsCommand.Create()`)—must resolve. It resolves to a type, member, namespace,
project, package id or source-file stem declared under `src/` or `tests/`, read
from the syntax index `puck declarations` uses; to a dotted name the code spells
as a string literal; to a type of the .NET runtime the CLI runs on, read from
metadata; or, for a chain through a member (`WorldDefinition.Simulation.RateHz`),
when its longest declared prefix is followed only by declared names. A name
whose head is a Puck type or root namespace and that does not resolve fails, and
so does one whose head nothing declares when its last segment is a member name
only Puck declares (a renamed type). A name neither Puck's nor the runtime's (a
package's type, a permission scope) is noted, not failed. Lowercase heads
(console verbs, `.puck` field paths, file names), an argument list before the
last segment (`Matches(...).Count`), a one-letter head and an all-capital
segment longer than three characters are not read as names.

Every `puck …` code span outside a fence, and every fenced line that runs
`puck` (after an optional `$`, `>` or `PS>` prompt), must name a live command,
so a renamed verb cannot linger in the text agents learn commands from. The
verb path up to the first operand, option or placeholder must resolve in the
command tree (`puck test <path>` judges only `test`). A retired command
(`PuckRetiredVerbs`) fails with its replacement, except in a paragraph that also
spans the replacement, where the page explains the rename; a fenced example
never keeps one. Only the complete `puck` tree judges commands; `puck azure`
runs this check in a root of its own, which skips it.

Rot markers fail the run, each read from current state with nothing recorded:

- a date, ISO or a month and a day, unless the code spells it in a string
  literal under `src/` (a protocol revision) or it falls before the
  repository's first commit (history, which a shallow clone cannot tell);
- a commit SHA, a run of 7 to 40 lowercase hex characters with a digit and a
  letter on a line that speaks of commits, merges, tips or revisions, unless
  `THIRD-PARTY-NOTICES.md` pins it;
- a path to a concrete entry under `.claude/scratch/`, `.claude/jobs/`,
  `.codex/jobs/` or `AppData/Local/Temp`, outside a fenced block (the directory
  alone, or a placeholder such as `<lane>-*`, states the convention);
- a branch name that HEAD's merge history shows and no current ref holds
  (landed and deleted), matched against namespaces and remote prefixes read from
  current refs and HEAD's merge subjects (an absent branch never seen in history
  is reported as an advisory instead); not checked when no remote-tracking
  branch exists;
- a table column headed `Status`, or a non-first column headed `State`, on any
  corpus page;
- done work left in `docs/plans/`: a checked task box (`[x]`) or a done marker
  (`done`, `landed`, `merged`, `shipped`, `built`, `closed`, `complete`, `fixed`)
  in a heading, table cell, list item or paragraph — including sentence-opening
  status lines (`Built:`, `Built.`), list items with a done sentence, bold or
  parenthesised paragraph openers, and declarative `is`/`are` done-verb clauses
  (bare table cells match only the done verbs, and an open-work qualifier
  directly beside the marker exempts it);
- a sentence of at least 20 words repeated across two or more corpus pages
  (after normalizing link targets, emphasis and whitespace outside code spans,
  skipping fences and generated sections), reported once per group at its first
  location; when specific documents are named, the whole corpus is still indexed
  and only groups touching a named document are reported;

Dates and SHAs count in fenced blocks too; scratch paths in a fenced block
are example commands and tool output. Each failure
names its category, and the summary line counts them with the run's wall time.

A link's `#fragment` into a markdown file, or a bare `#fragment` into the
document itself, must name one of that file's heading anchors. Anchors are
slugged the way GitHub renders them: the heading's text with its markup
dropped (code spans keep their content), lowercased, with every character
that is not a letter, number, space, hyphen, or underscore removed and each
space turned into a hyphen. A repeated heading takes `-1`, `-2`, and so on
in document order, and a `#` line inside a code fence is not a heading. So
`` ### `puck scan`—source sweep `` answers to `#puck-scansource-sweep`. A
fragment on a link to anything other than a markdown file is not checked.

Three controls run before any document—a deliberately nonexistent path must
fail resolution, a deliberately absent fragment must miss a heading's
anchors, and the verb's own entry point must resolve while a member it lacks
does not—so a green run proves the checker can turn red. Unlike
`docs citations`, this covers file, path and C# citations, never console-verb
tokens.

Exit codes: 0 every check passed, 1 one or more failed, 2 usage, no
repository root, or a control or corpus listing refused.

### `docs citations`—cited verb token check

Sweeps `.claude/skills/**/*.md` for `` `backticked` `` tokens and `src/**/*.cs`
for `<c>…</c>` tokens, keeps those shaped like a console verb (a family the
console actually uses, dotted), and resolves each against: the console-verb
enumeration, verb names spelled literally in registrations, every other
verb-shaped string literal under `src/`, and every world-document field path
the generated section schemas under `src/Puck.World.Schema/Schemas/schema/`
declare (`storage.userId`, `audio.masterGain`)—a document field is cited
exactly like a verb and the generated schema is the vocabulary that cannot
drift from the shape.

With no `--enumeration`, the console-verb vocabulary is booted rather than
read from a file: this verb resolves the Release `Puck.World` build (see
[where the World artifact is built](#where-the-world-artifact-is-built)) and
runs it twice—headless, then windowed—over the official world (`worlds/official`),
piping `help` over stdin to each and
unioning the two vocabularies, because some command modules register only
under one boot shape. Both boots run in the run's own scratch directory, so
nothing a world writes relative to its working directory lands in the
caller's. If a verb spelled literally in a registration is absent from that
union, the run refuses rather than report—checking citations against an
incomplete vocabulary would accuse correct documentation of quoting dead
verbs.

Exit codes: 0 every citation resolved, 1 unresolved citations (each named on
standard output), 2 usage error, no repository root, the enumeration
boot/build refused, or an enumeration provably incomplete, with nothing
reported against it.

---

## `puck search`—content search

A ripgrep-shaped CLI over a non-backtracking symbolic-derivatives regex engine
(Resharp): linear-time, leftmost-longest, with intersection (`&`), complement
(`~(...)`), and lookaround; no backreferences. `_` is any character including
newline. Patterns Resharp rejects (such as lookarounds inside unions,
unconstrained `\b`, or backreferences) switch the whole query to .NET regex.
The notice on standard error names the engine and the reason. In .NET mode
`_`, `&` and `~` are literal, each `-e` has its own capture numbers, and each
match has a five-second timeout. Invalid syntax exits 2 and suggests
`-F` / `--fixed-strings`. As in rg, alternation is `A|B` and `\|` is a literal
bar. A search that finds nothing for a pattern written with grep's `\|` names
the alternation on standard error and still exits 1.

```text
puck search <pattern> [path ...]        content search (default path: cwd)
puck search -e <pattern> [-e <pattern> ...] [path ...]
puck search -F -e --output -g "*.cs" src/Puck.Cli.Worlds
puck search --files [path ...]          list searched files without a pattern
```

`puck search --help` prints every flag and leading examples. Supported
ripgrep/grep flags include `-e`/`--regexp` (repeatable), `-m`/`--max-count`,
`-w`/`--word-regexp`, `-o`/`--only-matching`, `-v`/`--invert-match`,
`-F`/`--fixed-strings`, `-i`/`--ignore-case`, `-c`/`--count`,
`-l`/`--files-with-matches`, `-A`/`-B`/`-C` context, `-q`/`--quiet`,
`--files`, and `-g`/`--glob`. Each `-e` consumes one pattern, even if it
starts with a dash. All positional arguments then name paths. A literal
`--` ends option parsing. `-m` limits matching lines per file (zero selects
nothing). `-o` prints each nonempty match on the selected lines.

Puck's `-s`/`--span` prints line ranges over whole-file text, and `-m` then
counts spans. `-M`/`--max-results` limits the total matching lines, spans,
`-o` matches or `-l` files to 250 by default. Truncation is reported on
standard error. Use `-M 0` for unlimited output. Counts and `--files` listings
are uncapped. `--not` excludes files or directories by glob.

Exit codes: **0** matched, **1** no match, **2** usage/pattern error (or a
file/directory that could not be read or searched). Path arguments expand
wildcard globs (`*`, `?`, `**`) in-process. Quote globs so Puck expands them
on every shell. A path or glob that names or matches nothing exits 2
before searching so a typo cannot pass for "no match". Globs (`-g`, `--not`, and
path globs) support `*`, `?`, and `**/` (matching zero or more directories). The
walk is `FileWalk`, the one walk every tree-walking verb shares: inside a git
work tree it reads git's view of the tree (`git ls-files --cached --others
--exclude-standard`), so ignored scratch snapshots, build output and the
duplicate checkouts under `.claude/worktrees` never answer as live code. Outside
a work tree, or under a root git ignores, it walks the disk and skips
`FileWalk.SkipDirectories`, agent worktrees and directory links; the help prints
that list. Globs select files and directories within that walk. Name an ignored
file or directory explicitly to include it. Search skips files with a NUL in the
first 4 KiB even when named. The `format`, `lint` and `migrate` walks also skip
quarantined `experimental/` trees.

---

## `puck measure`—queued measurement windows

Under Git Bash on Windows, export `MSYS_NO_PATHCONV=1` before passing a `--metric`
pointer: MSYS rewrites an argument starting with `/` into a Windows path, and
`request` then refuses the pointer.

Lanes record timing questions; the lead answers them on a quiet machine. `request` freezes the complete output directory of each `Puck.World.dll`, records the command, numeric metrics and decision criterion, and publishes the request in the main checkout's ignored measurement scratch, shared across worktrees beside the leases. It prints the complete directory; `MeasureCommand` owns its location. Rebuilding the source output or pruning its build store cannot change the copied pair. Use one artifact or commit per side; commit inputs are exported through `RevisionExport` and built through `WorldArtifactBuild`, including both shader formats, before publication.

```sh
puck measure request --name 'cold-bake leap' \
  --before-commit <before-revision> \
  --after-commit <after-revision> \
  --figures bake \
  --decides 'joint cold-bake verdict carried by lower cold-bake time and stage walls without raising peak held bytes' \
  -- bench startup worlds/debug --bake --backend directx --samples 1
puck measure list
puck measure run --holder lead --window-seconds 600 --repeats 5 --wait 600 --settle 30 --confidence 0.95 --shrinkage 0.5 --resamples 2000 --block-length 1 --unit run
puck measure withdraw <request-id> --reason 'its change landed; the question no longer decides anything'
```

`--before-commit <revision>` and `--after-commit <revision>` replace the artifact and input-tree options for their side. Each commit side freezes its whole revision tree, including worlds and plan inputs, beside its build. Each artifact side requires `--before-input-tree <root>` or `--after-input-tree <root>` to declare the inputs it pairs with. A git input tree snapshots tracked and nonignored untracked files from disk; a standalone tree copies all its contents. The command runs inside each side's frozen tree, so later edits and removal of the requesting checkout cannot change it. Use repository-relative input paths; absolute paths inside the requesting checkout become relative, and paths escaping it are refused.

Forward the command after `--`, without the leading `puck`. `request` parses it against the measured commands' own tree,
so it files only a **measured command**: a [`puck bench`](#puck-benchwhat-time-or-work-costs) lane that times a World build
(`bench world`, `bench startup`, `bench loops`, `bench route`, `bench idle`) or `sweep`. Each declares what `puck measure`
needs of it (`MeasuredLane`): its own replication option, the options whose values are console lines (kept verbatim when
the command is frozen, and checked against the World's console grammar), the pointers its report holds, and the figure
sets it reads, so a lane is named in one place and a renamed or retired one is refused by name at filing rather than run
wrongly. A usage error, an unknown option, and a lane that times no World build (`bench kernels`, `bench scene`, which time
this CLI's own) are refused before any build is frozen. The runner supplies `--world-artifact` and `--output`, which the
request must omit. A headless `host.frames` run or an individual sweep signal uses an ordinary sweep plan (`sweep --plan
<plan.json> --no-scenarios`). Pass `--figures <set>`, repeatable `--metric <JSON-pointer>`, or both:

- `--figures gpu-passes` collects every GPU pass's per-frame time (`*.gpu.*.mean`) from a windowed `bench route`, a World-played route or a tour (appending `--all-gpu-passes` to a tour that names no `--gpu-pass`), keeping per-chapter pass tables in route order for `--unit chapter`.
- `--figures bake` collects the cold-bake vector from `bench startup --bake`: total bake duration (`cold-bake`), every CPU stage's summed worker wall time (`bake.stage.*`), managed allocation (`bake.allocated`), collector pause (`bake.gc-pause`) and held host memory (`bake.private-resident-peak`, `bake.private-resident`, `bake.allocator-committed-peak`, `bake.allocator-committed`, `bake.census-account`, `bake.census-owned`).
- `--metric` names an explicit numeric JSON pointer into the command's `report.json`, such as `/metrics/idle-tick/median` for `bench world`, `/metrics/startup/median` for startup, `/metrics/cold-bake/median` or `/metrics/bake.*/median` for `bench startup --bake`, `/metrics/boot.directx.settled.boot.host.frames.p99/median` for the boot's frames, `/metrics/still.work-counts/median` for `bench idle`, or `/signals/0/metrics/<key>` for a sweep; the bench lanes write the one `puck.bench.v1` report described under [`puck bench world`](#puck-bench-world). Filing checks each pointer against what the lane's report holds for the command as filed, and a refusal names those pointers. Numeric JSON strings from sweep metrics are accepted; absent or nonfinite values refuse. Use `~1` for `/` and `~0` for `~` within a key.

Replication inside a request is the run's paired ABAB rounds alone. A lane's own replication option (`--samples`, or
`bench world`'s `--repeats`) must be 1 or absent: `request` refuses a larger one by name, and freezes an absent one as
`--samples 1` or `--repeats 1` (`bench startup` defaults to 3 fresh processes). Refusing keeps one question from paying its
replication twice, and a refusal at filing cannot be missed the way a silently lowered count in a report could; raise
`run --repeats` for more samples instead.

`puck measure` is the one comparison of wall times: every other place that sets two runs side by side compares counts only ([`puck bench compare`](#puck-bench-compare)). Each sample is stamped with its [reading provenance](#reading-provenance): the frozen build it ran (or the commit a commit side was frozen from), the CPU every process outside the sample's own tree used across it, and the settled ends and device the command's own report states. A failed or partial sample excludes its entire pair and the remaining pairs still run. Reports count usable and partial pairs and name each exclusion in `Excluded`. A pair whose sides differ in anything but the build (machine, device, checkout) fails the request; an answer needs at least two usable pairs, and the regularized Hotelling joint verdict needs at least three effective units (more than the varying figures when `--shrinkage` is 0), reporting `NO VERDICT (insufficient-units)` or `NO VERDICT (singular-covariance)` rather than guessing when the sample cannot support the test. `list` prints the provenance a window drained from the checkout would stamp, and each request's before and after build stamps and, once answered, how many pairs it was drawn from beside the joint verdict tag.

`run [request-ids...]` takes one [`quiet` lease](#puck-lease-quieta-settle-window) for the pending snapshot, then runs before, after, before, after for `--repeats` paired rounds per request (2–100, default 5). New requests wait for the next window. `--window-seconds` bounds the whole window, including lease acquisition and settling (1–7200, default 600: ten minutes). At expiry no further request or sample starts; the active sample's process tree is stopped and reaped through the existing process runner before quiet priority is released. An incomplete request stays pending, retains its partial answer evidence, and starts again from the first pair in the next window. The runner prints the IDs and names left pending from its snapshot after releasing its leases. Deadline expiry is a normal window close (exit 0 unless a request already failed); caller cancellation remains cancellation. `--wait` separately bounds lease acquisition; `--settle` defaults to 30 idle seconds; `--timeout-seconds` bounds each command including shutdown (default 600).

Statistical parameters on `run` are explicit options with neutral defaults (`Puck.Maths.JointComparison`): `--confidence` (strictly between 0 and 1, default `0.95`), `--shrinkage` (diagonal covariance shrinkage in `0..1`, default `0.5`: 0 unregularized, 1 diagonal), `--resamples` (bootstrap and null-calibration resamples, `100..100000`, default `2000`), `--block-length` (contiguous circular block bootstrap and batch-mean length, `1..100`, default `1` for paired bootstrap over independent units), `--unit` (`run` for each alternating AB pair by default, or `chapter` to align a route's chapters across usable pairs), and `--resample-seed` (`Pcg32XshRr` seed, default `1`).

Before it takes the lease, `run` prints an estimate of the drain: for each request, its samples (two per round) at the median wall seconds earlier samples of the same command recorded in the queue's reports, when each request should finish inside the window and whether that is past the deadline, and a total. A command with no recorded sample is shown with its `--timeout-seconds` ceiling instead, so the first window of a new command is sized by its first pair. After each pair it prints that pair's wall seconds (before and after) and the time the rest of the request needs at that pace, and the report carries every sample's `WallSeconds` and `PairWallSeconds`. These wall times only size windows: the existing bench and sweep harnesses own every measurement, and no answer reads them. Reports retain raw samples with their provenance and source reports, per-figure median and IQR for before, after and paired **after minus before** differences, per-figure mean difference and paired or circular-block bootstrap confidence intervals, and one `Joint` Hotelling verdict (`MeasurementJointVerdict`) over the common figure vector, naming which figures carry a detected change and listing any unmatched side-only figures. The paired statistics are computed from each paired unit's difference vector, never from individual frames or independent medians.

### Reading provenance

Every reading Puck's tools produce carries one stamp (`Puck.Hosting.ReadingProvenance`): the commit the binaries were built from and whether the build inputs were dirty (`BuildStamp`, embedded at build time as `"Puck.SourceRevision"` and `"Puck.SourceTree"` in the executable's runtime configuration by `build/SourceTreeStamp.cs`), where the checkout stands (its head, its tree and its distance behind `origin/<integration branch>`), the machine and device profile, the foreign load (CPU every other process used over the window, read from the operating system's counters, `ForeignLoad`), and whether the subject was settled at the window's opening and close (the settled definition). A timing reading (a frame time, a GPU pass time, a bake's or an edit loop's seconds, a benchmark, a bench lane, a `puck measure` sample) also carries a quiet stamp (`Puck.Hosting.QuietWindow`): it is `quiet` only when the process that took it held, or ran beneath, the machine's [quiet reservation](#puck-lease-quieta-settle-window) from before the window opened to its close, and the foreign load above the reservation's settle baseline stayed under `ForeignLoad.LimitCores` (`ForeignLoad.DisturbedShare` of the machine's logical processors, at least `ForeignLoad.DisturbedFloorCores`). Otherwise it reads `no verdict: shared machine (...)`, naming the other lease holders, the load and the programs that used most. Every way to stamp a reading asks whether it is a timing, so no instrument can stamp one without the test; a count (`world.counters since`) carries no quiet stamp. The reservation is read from the lease directory and the operating system's process tree, never from anything a caller asserts: `puck lease quiet -- <command>`, `puck measure run`, and a World started with `puck_world_start`'s `measure: true` hold it, and the World and every process beneath them—including bench and World processes running inside a frozen measurement tree inside the checkout (`LeaseFiles.RootOf`)—read it as theirs, while `puck measure` preserves any non-quiet child verdict so parent and child never disagree. A reading whose timing window was not quiet, whose foreign load passes its limit or is unknown, or which was not settled at both ends is partial: its line starts `PARTIAL, no verdict:` with the reasons, its JSON says `"usable": false`, and no comparison uses it. It is printed by the World's `[sdf.mesh-bake] done` line, `host.frames` (its rolling window opens at `host.frames reset`, at the host's start until one; its tick window at `ticks begin`), `world.counters since`, `world.benchmark`'s run report, `puck bench route` and `puck bench idle`, every `puck bench` report (`hostLoad.provenance`), `puck lease load`, and `puck measure`; `world.gpu-timing`, `world.iteration` and `puck test`'s leg times print the quiet stamp alone.

The verbs that run Worlds refuse a `--world-artifact` that sits in a checkout and was built from another tree (`binaries built at X, tree at Y`); a build outside any checkout (a frozen measurement side, a player install) is the caller's on purpose. Every test assembly checks the same at startup (`tests/Shared/BuildMatchesTree.cs`) and exits 86 naming both trees, so `dotnet test --no-build` over stale binaries fails at once instead of reporting phantom failures.

Each completed report is written under the request's `answers/` directory before the request is marked answered. Filing validates pointers against the command's numeric metric schema. A failed command or missing/nonfinite metric preserves partial evidence, marks that request failed with its name and reason, and continues the queue. Pointer refusals name the report schema and available numeric pointers. Explicitly naming a failed ID retries
its frozen inputs into a new answer directory, preserving earlier evidence. An unselected drain skips failed
requests. Re-file when the question or its inputs need correcting. Cancellation leaves unfinished requests pending. `--decides` is the lead's recorded criterion, not an inferred automatic pass. `list` includes pending, withdrawn, failed and answered requests, their criteria and report paths. `withdraw <request-id> --reason <text>` takes back a request nobody wants answered (a landed change, a superseded refile, a build found wrong): it records the reason in the request, so no drain, named or unfiltered, runs it again, and deletes its frozen `before` and `after` directories (about a gigabyte a side; `answers/` stays). It refuses an answered request and refuses while a window is draining. A second concurrent runner refuses rather than scheduling another window. All requests, frozen builds, transcripts and reports stay uncommitted.

## `puck bench`—what time or work costs

`puck bench` is the one verb that measures what time or work costs on this machine. Its lanes write one report kind,
`puck.bench.v1` (described under [`puck bench world`](#puck-bench-world)); the counters lane writes its own
`puck.counters.report.v1`.

| Lane | Measures |
|---|---|
| [`kernels`](#puck-bench-kernelsthe-puckmaths-microscope) | the `Puck.Maths`, signed-distance and state kernels under BenchmarkDotNet |
| [`world`](#puck-bench-world) | the `Puck.World.Server` tick path, with no device |
| [`startup`](#puck-bench-startup) | fresh-process World startup, and a cold bake with `--bake` |
| [`loops`](#puck-bench-loops) | the edit loops |
| [`route`](#puck-bench-route) | a route played through fresh Worlds chapter by chapter, a tour's stops, or the boot; `serve` and `fold` beside it |
| [`idle`](#puck-bench-idlework-that-does-not-scale-with-change) | the work a settled World does held still, and an edit's work beyond it |
| [`counters`](#puck-bench-counters) | the two backends' deterministic work counts for one fixed view |
| [`scene`](#puck-bench-scene) | the irradiance volume's CPU trace scene over a world's stored meshes |
| [`calibrate`](#puck-bench-calibrate) | the unit costs the rule work sheet and the cartridge cost model price |
| [`compare`](#puck-bench-compare) | two reports' counts, route or counters, side by side |

`puck bench compare` compares counts, never a timing: [`puck measure`](#puck-measurequeued-measurement-windows) is the
one judge of a timing change. It runs every lane that times a World build (`world`, `startup`, `loops`, `route` and
`idle`, and `puck sweep`) in frozen before/after pairs, by the contract each lane declares (`MeasuredLane`): its own
replication option, the options whose values are console lines, the pointers its report holds and the figure sets it
reads. `kernels` and `scene` time this CLI's own build, so `puck measure` does not run them.

### `puck bench kernels`—the Puck.Maths microscope

The on-demand **microscope** for the `Puck.Maths`, signed-distance and state
kernels, and the only place their timing is measured. The law suite states cost only as a deterministic count, so it answers
*does the kernel allocate?*; this lane answers *how fast is it, and why?*—
instruction-level disassembly, per-scenario allocation columns, and full
statistical detail (mean / error / stddev / percentiles).

#### When to reach for which

| | The law (`complex.multiply-routes-allocate-nothing` in `tests/Puck.Maths.Tests`) | This microscope |
|---|---|---|
| Question | Do the hand-written and generic complex multiply allocate? | How fast is a kernel, and *why* is it slow / allocating / different from its neighbour? |
| Output | An allocation-meter verdict, pass/fail | Disassembly, alloc bytes, stddev, percentiles, ratios vs baseline |
| Speed | Fast, runs in the Default tier | Slow, run by hand on a quiet machine |
| Determinism | Exact byte count, no clock | Same fixed seeds and regimes; framework owns the timing loop |

#### Benchmark inventory

The algebra benchmark classes form a numbered scenario grid, one class per
scenario, each comparing the hand-written kernel with its two generic
placements. Every scenario in the grid below is a manual microscope workload;
`puck bench kernels --filter '*ComplexMulNarrow*'` is the generic-versus-hand
complex multiply ratio.

| Bench scenario | Class here | Methods |
|---|---|---|
| `1. complex mul narrow (latency)`   | `ComplexMulNarrow`   | `Hand` (baseline), `GenericStatic`, `GenericLocal` |
| `2. complex mul wide (throughput)`  | `ComplexMulWide`     | `Hand` (baseline), `GenericStatic`, `GenericLocal` |
| `3a. split mul narrow (latency)`    | `SplitMulNarrow`     | `Hand` (baseline), `GenericStatic`, `GenericLocal` |
| `3b. split norm narrow (throughput)`| `SplitNormNarrow`    | `Hand` (baseline), `GenericStatic`, `GenericLocal` |
| `4. dual<FixedQ4816> mul (latency)` | `DualFixMul`         | `Hand` (baseline), `GenericStatic`, `GenericLocal` |
| `5. dual quaternion mul (latency)`  | `DualQuaternionMul`  | `Hand` (baseline), `GenericStatic`, `GenericLocal` |
| `6a. extension mul (latency)`       | `ExtensionMul`       | `Hand` (baseline), `GenericStatic`, `GenericLocal` |
| `6b. extension-only operations`     | `ExtensionOnly`      | `Frobenius`, `BatchInverse` (no generic counterpart—structural gap) |

The microscope also contains workload-specific classes outside that scenario
grid. Transform families include direct/naive baselines,
pristine-input forward/inverse latency, and explicit plan-construction cost:

| Workload | Classes | What is measured |
|---|---|---|
| Number-theoretic transform | `NttConvolveVsNaive`, `NttForwardInverse` | Cyclic convolution against the O(N²) definition; forward/inverse latency. |
| Walsh–Hadamard transform | `WhtForwardVsNaive`, `WhtForwardInverse` | Network against the O(N²) definition; forward/inverse latency. |
| Fixed Fourier transform | `FftForwardVsDirectSum`, `FftForwardInverse`, `FftConvolveVsNaive` | Forward/convolution against direct definitions; forward/inverse latency. |
| Fixed cosine transform | `DctForwardVsDirectSum`, `DctForwardInverse` | Fourier route against the direct DCT; forward/inverse latency. |
| Reusable transform plans | `TransformPlanCreation` | Construction time and allocated bytes for NTT, FFT and DCT plans. |
| Encoded square and hex coordinates | `EncodedOperations` | Direct norm/sum, swap, scale and translation against decode–operate–encode, plus specialized hex radius against the general layer locator; 1024 deterministic mixed small and wide inputs, normalized per cell. |
| Combination and permutation identities | `CombinationQueries`, `PermutationQueries` | Counts, ranking, unranking, and single combination elements over 512 deterministic inputs; permutations also compare with a validated quadratic inversion-count baseline. |
| Fixed-point scalars and rates | `ScalarKernels`, `RateAccumulation` | Narrow and wide multiply, square root, fractional power, small and deep-negative whole powers, sine/cosine and complex divide; one tick of rate integration. |
| Rotations | `QuaternionKernels` | From-to construction, slerp, logarithm and normalization. |
| Curvature splines | `CurvatureSplineKernels` | Compiling a spline and evaluating it. |
| Lattices and noise | `LatticeKernels`, `LayerSequenceQueries` | Field noise (one sample and four octaves), lattice value noise, hex distance, the modular cusp and a sieve window; layer lookup and location in a layer sequence. |
| Finite fields | `ReedSolomonKernels`, `PrimeFieldBatchInverse` | Reed–Solomon generator construction and syndromes; batch inversion against one inverse at a time. |
| Signed-distance culling | `SdfFieldCull` | One distance query over one near sphere and 4000 far instances of eight spheres each, where each far instance should cost one bound test. |
| State kernels | `StateArithmeticKernels`, `StateExpressionKernels`, `StateBulkKernels` | Binary, unary and bit-field expression operations; a compiled expression program across token counts, operand reads and dependency shapes; block clear, copy, scan and sort. |
| Vector ranking | `VectorNearest` | One `nearest` firing through the effect host over a 256-key, 256-dimension table into a five-match ranking. Its tests hold the firing to zero allocation and one scoring per key; this is where its latency is read. |

Each forward/inverse latency class uses one invocation per iteration and
restores its working array in `IterationSetup`, outside the timed operation, so
every sample measures the same data regime rather than another transform of the
previous sample. Inverse inputs are valid spectra precomputed once from the
matching forward inputs during global setup.

`GenericStatic` reads the algebra from a static-readonly field (the JIT may fold
`P`/`Q` to constants after tier-up); `GenericLocal` receives it as a
by-parameter argument into a `[MethodImpl(NoInlining)]` method so it cannot—the
same two placements the gate measures.

`MemoryDiagnoser` rides on every class. Every scenario runs in the CLI's own
process against the assemblies it was built with (BenchmarkDotNet's in-process
emit toolchain, applied to whichever job the command line picks), so nothing is
rebuilt from the working tree and the numbers describe that build. For machine
code, set the JIT's own `DOTNET_JitDisasm=<method>` (with `DOTNET_JitStdOutFile`)
for the run: BenchmarkDotNet's `DisassemblyDiagnoser` cannot read the .NET 11
runtime and fails every case it rides on, so no class carries it.

Exit **0** when every selected scenario measured, or the run only listed or
printed help; **1** when a scenario failed validation or did not run to a
measurement; **2** when the arguments did not parse or matched no scenario.

#### Running it

```sh
# Everything (balanced default job):
puck bench kernels --filter '*'

# One scenario family — the norm quirk:
puck bench kernels --filter '*Norm*'

# Just the hand-vs-generic-static comparison of one class:
puck bench kernels --filter '*SplitNormNarrow.Hand' --filter '*SplitNormNarrow.GenericStatic'

# List what is available without running anything:
puck bench kernels --list flat
```

Every token after `puck bench kernels` reaches BenchmarkDotNet's switcher
verbatim. `-h`/`--help` there is puck's own, so the switcher's help (whose `-h`
is its `hide` option) is reached past a separator: `puck bench kernels -- --help`.

(Run through `puck bench kernels --filter '*Norm*'`.)

##### Job rigor

The config adds only the in-process toolchain, as a mutator applied to every
job, so a command-line `--job` is the only job that runs (a plain job added in
the config would run *alongside* it and double the output). Pick rigor on the
command line:

| Flag | Use |
|---|---|
| *(none)* | BenchmarkDotNet's adaptive default—the sane balanced setting for everyday runs. |
| `--job short` | **Fast survey.** Fewer warmup/target iterations; a quick shape-of-the-numbers pass. |
| `--job long` | **Thorough verdict.** Many iterations, tight error bars—use before a retention decision. |

#### Measurement hygiene

**Run on a quiet machine.** Numbers taken under concurrent load—a build, the
test suite, another benchmark, a busy GPU—are *garbage*, not slow-but-usable
data; this is a measured house fact. Close background work first. If two runs of
a scenario disagree by more than ~10%, the machine was not quiet—rerun. The
kernels are measured exactly as written (the `Int128` widening multiply in the
wide path is deliberate and is not "fixed" here). Do not commit result artifacts;
this verb produces evidence for a decision, not baselines to pin—the
`BenchmarkDotNet.Artifacts/` directory it writes under the cwd is git-ignored.

### `puck bench calibrate`

`puck bench calibrate` measures a unit cost on this machine and prints the calibration source code carries:
`calibrate rules` for the rule work sheet, `calibrate cartridges` for the cartridge cost model.

`puck bench calibrate rules` measures what each quantity the rule work sheet prices costs on the machine it runs on, and prints the
`rules { ... }` block a device profile carries (`WorldDeviceProfile.Rules`, a `RuleCostCalibration`):
picoseconds per setup unit, binding judged, check unit, firing, door (a cell write's or an effect arm's fixed
cost, `RuleWorkBudget.DoorUnits` on the sheet), other effect unit, host unit and arena growth unit. It builds
seven scenario worlds, each adding one quantity to the one before it, runs them in this process with every binding
judged in place every tick (the sheet's worst case), times each tick's rule part (`HostFrameWorkPart.TickRules`)
and divides by the evaluator's own spent counts (`WorldRuleHost.SpentTotals`). Growth is timed apart against
the work units each change of room performs (`StateArena.ReservationWorkCharged`), over two growable rows that take
turns doubling beside a full fixed row, so growth in place and a row's move to the end of the arena are both
measured. Admission applies the figure to each change's price (`ArenaReservation.Price`), which bounds that work
wherever the row sits. The host unit (a decision perception's freeze and neighbourhood rebuild units,
`WorldRuleSpent.HostUnits`) is not measured yet and takes the check figure, which the build note says; a flock
affinity runs on the rule evaluator and is priced at the binding and check figures.

```text
puck lease quiet --holder <lane> --wait 600 --settle 30 -- puck bench calibrate rules --device rtx4070 --output rtx4070-rules.json
puck compile worlds/debug/debug.puck --output .tmp/debug.world.json --budget 5 --rule-calibration rtx4070-rules.json
puck bench calibrate rules --emit <directory>
```

`--rounds` (default 9) and `--ticks` (default 60) set the interleaved rounds and the ticks a scenario runs a round;
each figure is read from the median round. `--emit` writes the scenario sources for `puck compile` and
measures nothing. A figure that solves below zero is taken as zero and named on standard error. Exit 0 when the
figures were measured, 1 when a scenario did not load or the rule part read no time.

`puck bench calibrate cartridges` boots `CartridgeCostMeasurement`'s probe cartridges on the emulated Color, monochrome and
Advanced machines and the Deck (`--target` names one of `cgb`, `dmg`, `agb`, `hgd`). For each shape it bisects the
largest per-frame iteration count the machine sustains at full frame rate, and prints one row per shape: the count and
the cost model's units for the largest sustained probe. A `CLIPPED` row reached the search's ceiling rather than the
machine's. Cost per iteration is inversely proportional to that capacity, so the rows are what `CartridgeCost`'s weights
and `CartridgeCostProfile`'s reservations are folded from; see the
[cartridge forge guide](../emulation/shared/cartridge-forge.md). A full run boots several hundred images; the machines
are emulated deterministically, so the figures do not depend on the machine's load.

```sh
puck bench calibrate cartridges
puck bench calibrate cartridges --target cgb
```

### `puck bench world`

The `Puck.World.Server` tick-path lane: `puck bench world [world]` loads one
world, the official world (`worlds/official`) unless a
`.puck` source or `.world.json` document is named, builds its server without a
device, and prints one row per number—server construction time, idle-tick time
and quiet-tick allocation (median over a sampled window, after a warmup), the
sleeping rigid bodies at its end, and the body and contact work behind each
sampled tick as deterministic counts (the bodies advanced, the parked bodies a
field change woke or left observing, the analytic solver's resolves, exact
queries, convex queries and their support evaluations, certified sweeps and the
bounds queries they charge, interval walks with their instructions and full
rotation expansions, point evaluations with their instructions, and the
population scans beside the step (fact derivations and the slots they compare,
perception images), read from `physics.bodies`, `world.tick`,
`physics.contact`, `physics.sweep`, `sdf.bounds` and `sdf.point`). These counts
do not depend on machine load, so they compare across
commits where the timing rows do not. It
also boots a separate server with the world's addons and console edit echoes,
activates seat zero, and measures standing plus three 60-tick gallery walks
from `body.pose 30 - 22 90 - -` with the intent corresponding to
`player.move 1 0`. These rows report median and mean tick allocation, including
guest decoding and mutation construction, and name the mounted addons. They
measure the calling simulation thread, not the machine workers or presentation.
The gallery coordinates are a gallery world's workload (the official world is
one); other worlds must provide a seat zero to run it. The isolated server
then times a paced tick that drains a whole-row value write to the first plain
integer slot (the shape of the gallery guide's addon writes), with its
allocation and the arena row versions and installed rows the tick moved. The
write itself replaces one row; rules and guests may also write in that tick.
For the debug world, a second paced window submits the kinematics scope
guest's thirteen cell upserts under its real row grants, reports the tick's
time and allocation, and refuses the benchmark if any write fails to apply.
Mutation construction and guest payload decoding sit outside both windows;
these rows measure host apply cost. The
screen machines emulate on worker threads the tick only submits to, and the
back-to-back idle window is bounded by the slowest of them once their pending
windows fill, so the lane also times the tick paced at the simulation rate,
beside the count of submissions that waited on a machine, and times each screen
machine's own tick of emulation alone; a world with no screen machines prints
the paced tick alone. A server
construction includes admission, navigation, and runtime allocation, so this
lane measures it once with a plain stopwatch
harness (`WorldBenchmarks.cs`,
`WorldBenchHarness.cs`) rather than a `[Benchmark]` class, and it sits beside the
switcher as its own sub-verb rather than inside it:

```sh
puck bench world
puck bench world path/to/world.puck
puck bench world --repeats 5 --json
puck bench world --world-artifact /frozen/after/Puck.World.dll --output /tmp/bench
```

Every run is also one `puck.bench.v1` report (`BenchReport`), the record
`puck bench startup` writes too: the measured build's identity (its version with
the commit its runtime configuration records, and the identity key of its engine
assemblies), the host load read before, every five seconds during and after the
run (CPU mean and peak, lowest free memory, any GPU holder or other heavy test
run), and each metric as `median`, `p10` and `p90` over `--repeats` runs with
every sample kept. `--json` prints it on standard output (the table moves to
standard error); `--output <dir>` writes `report.json` in a unique run directory
under it. The metrics are the timing rows (`idle-tick`, `paced-tick`,
`server-construction`, the value-write, cell-burst, response-change and
scene-emission ticks, each screen machine's tick, in ms), `quiet-tick-allocation`
in bytes and the deterministic work counts (`work.<counter>` per tick). `puck
measure` reads the idle tick as `/metrics/idle-tick/median`. With
`--world-artifact`, the engine assemblies (and the packages the build carries)
load from that World build in a load context of their own beside this CLI's bench
code, so a frozen before/after pair measures two builds rather than one CLI
twice; a build whose engine the bench code cannot call fails by name.

### `puck bench startup`

Measures the actual World executable in fresh processes, serially. Build World
in Release first; the benchmark never builds inside a sample. With no world
arguments it measures the official world, `worlds/official`. A module that needs a host cannot be
benchmarked by launching it alone. Explicit source, package or document
arguments select another workload:

```sh
puck bench startup --samples 3
puck bench startup worlds/gallery --samples 3 --width 640 --height 360
puck bench startup --headless --world-artifact src/Puck.World/bin/Release/net11.0/Puck.World.dll
puck bench startup --headless --samples 2 --cache-dir artifacts/startup-cold-cache
puck bench startup --bake --backend directx --samples 1 --timeout-seconds 600
```

`--cache-dir` forwards the World's cache root to every sample: an empty root
shows counted cold misses and subsequent warm hits, including firmware and addons.
Without it, each sample gets a fresh cache below its output directory.
`--backend` selects the windowed backend. `--bake` uses the release of
`world.wait bakes` to judge settling. The World holds this wait while a reported
view residency prepares its program or bakes its geometry. The interval runs from
the first recorded bake start to the last recorded completion before the release.
The report retains each residency's identity and observed endpoints as diagnostics.
It uses `--paused --lockstep` to pin
authority and display clocks before the first frame. Lockstep forces lighting
convergence and can leave the readiness barrier waiting long after every bake
finished; allow for that work in `--timeout-seconds`.
This measures the lockstep bake, not an ordinary windowed cold boot.
It requires a windowed sample and its fresh cache and records
`/metrics/cold-bake/median` in milliseconds. Boot, shutdown, the readiness barrier,
frame capture and lighting convergence are outside that interval. Use it through
`puck measure request` for a cold-bake wall-time comparison in the quiet window.
A `--bake` sample does not hold the bake with one long wait. It drives the World interactively over `WorldProcess`, alternating `world.wait bakes 2` with `host.memory names 40` until `world.wait bakes` reports settled, so the World's owner census is read about every two seconds through the entire bake without a fixed buffer cutoff and stops as soon as the bakes finish (the wait holds only the sample's own console lines; the bake's workers run on, and the census takes the account's lock only for the owners' reads). Once the bakes settle it also asks `host.memory`
and records what the bake cost the host, per sample and as `bake.*` metrics:

- the host pool's refusals and the most bytes authoring held past its slots at once
  (`bake.overrun`), and the admission wait and deferrals
  summed over the bakes' done lines;
- At residency completion, `bake.samples-dispatched` counts rows granted to lattice tickets,
  including tickets later returned. `bake.field-rows` counts actual GPU value, gradient and
  surface rows, once per completed window even without GPU timestamps. `bake.fine-samples`
  counts answered fine refinement rows. Geometry packets do not sample the field.
- `bake.total-samples-granted`, `bake.total-field-rows` and `bake.total-fine-samples` read the
  same counts from the final shared mesh-cache census. These totals include fills dispatched
  after a residency first settled while another was still baking.
- `bake.stage.<stage>` reports summed worker wall seconds and `bake.stage.cpu.<stage>`
  reports CPU seconds. `bake.crossings-contour-cpu-share` divides the CPU seconds of those
  two stages by total stage CPU seconds. An unavailable or unmatched CPU reading leaves
  this fraction absent.
- `bake.gpu.kernel.<name>` sums timed milliseconds for each kernel across residency
  completion lines. Compare `crossings` and `contour` with `gradient`, which includes
  fan probes. A missing or inconsistent kernel set suppresses the sample's kernel totals.
- `bake.gpu.gi.<operation>` reads the host's cumulative lighting milliseconds at the
  settled census. Trace and relight already include ray queries. Structure builds,
  selection and camera samples are separate. During a stall, compare changes in
  `world.residency` and `world.counters sdf.mesh-gi` over the same interval in the log.
  The lighting census and bake completion lines can end at different times. GPU work
  may overlap, so adding those times does not measure elapsed time.
- the process's managed allocation (`bake.allocated` in
  MiB from `host.memory`'s `allocated-bytes`, falling back to `managed=[allocated:…]`) and
  collector pause (`bake.gc-pause` in seconds);
- the native allocator's committed bytes, now and at their peak, against the
  process's private resident bytes, now and at their peak;
- from the bake's `[sdf.mesh-bake] job` lines, the ratio of each GPU job's
  measured time to its estimate: p50, p90, p99 and max over the jobs a measured
  rate priced, leaving out jobs priced from the rate's prior, with the jobs
  furthest off by the ratio's logarithm, each marked `over` or `under`, and the
  operations their lattices walk. A job estimated under a microsecond
  (`SdfGpuWork.LeastEstimateSeconds`) sets neither the max nor the worst list:
  those jobs are counted apart as `tiny`, with the least time one of them
  measured, which is about what a dispatch costs however little it holds. Every answered job
  is kept in the sample with its lattices, work, samples, and the instructions
  its lattices' instance masks leave visible (`masked-instructions`, summed over
  the lattices, and `masked-work`, weighted by each lattice's samples and taps),
  which a fitted price reads;
- the owner census taken when the account's charge stood highest
  (`bake.census-*`): the census with the most live plus reserved bytes, which
  is what admission charges (the allocator's committed bytes cannot pick it,
  since on Linux they only grow and stand highest after the bake). It records
  the owner names with their owner counts and owned, reserved and per-row
  bytes, the owned total and the residual (committed less what the census
  names, which includes allocator slack), the time the census was written, and
  the private resident peak beside it. Beside it, `peaks` holds one row per
  name listed in any census with its largest owned and its largest reserved
  bytes, which is what decides a claim about who held memory during the bake.
  The `sdf-programs` owner holds the
  programs' native instructions and words; the managed instruction rows and
  rigid leaves a program build holds are charged to it as managed bytes while
  the build runs;
- the collapse's work counters (`sdf.collapse`, from `world.counters sdf.collapse`
  once the bakes settle) as `bake.collapse-*`: runs, kept, stopped, passes,
  dropped-passes, priced, quiet, tried, taken, listed and measured, and
  `bake.collapse-dropped`, runs less kept, the levels not kept under the kept
  share. `stopped` counts those of them a pass's projection stopped early, and
  `dropped-passes` the passes the levels not kept paid.
The default windowed run uses 1280×720. Each sample receives a new persistence
directory, requests `world.status`, waits one tick, requests a frame capture,
and checks `wire.errors`. Console readiness is the observed status response;
rendered readiness is the observed capture completion with a nonempty output
file. A host that reports unavailable overlay glyphs fails the sample, even
if it writes a capture. Capture timing includes GPU readback, PNG writing, and pipe delivery, so
it bounds readiness conservatively. After capture completion (or the clean
command verdict in headless mode), the harness sends `quit`; slow rendering
cannot lose its capture to a fixed shutdown timer. The process timeout still
bounds failed runs. Shutdown time is excluded from both readiness intervals.
`--headless` measures only console readiness and does not prove render startup.

`--samples` defaults to 3 and `--timeout-seconds` (1..7200) defaults to 120 per process for startup or 3600 with `--bake`, so a cold bake is never cut off by the warm-start default. `--output`
selects the parent of a unique run directory (default `artifacts/startup`).
The directory holds logs, captures, and `report.json`, updated after each child.
Each sample's `timeline.log` retains the observed milliseconds since process launch,
stream and text of every output line, so bake stages and GPU job lines can be placed
alongside a thread-time trace instead of compared only by summed worker time.
The report is the `puck.bench.v1` record [`puck bench world`](#puck-bench-world)
describes: every sample under `startup`, the runtime and OS, the World build's
identity, the settings, and the host load. Any failed or missing sample leaves
`metrics` empty and `complete` false; a completed failing run exits 1. A
complete successful run reports the metric `startup` (console readiness
headless, the completed capture windowed, in ms) as median, p10 and p90 over
every sample of every world; `--json` prints the report. This is process-cold startup:
disk, driver, and shader caches are retained. Measure cold-cache behavior
separately and label it explicitly. Use a quiet machine and repeat discrepant
measurements before treating a difference as an improvement.

---

### `puck bench loops`

Times the edit loops of the iteration plan
in a windowed World, alone on the GPU, each edit class as its own figure. The
World runs on a private copy of the repository's `worlds` directory under
`--output` (default `artifacts/loops`), refreshed file by file so an unchanged
file keeps its write time and the compile cache stays warm between runs; the
checkout is never edited. Each round boots the World and waits for the boot
loop to settle, turns the source watch off, applies the `.puck` edit to the
copy and reloads, reverts it and reloads, quits, and boots a second process
over the same caches, which is the restart a C# edit outside hot reload costs
less the World's build:

```sh
puck bench loops --edit "gallery/building/lifts.puck|color: \"#4A3B24\"|color: \"#244A3B\""
puck bench loops --samples 3 --backend vulkan --edit "<file>|<text>|<replacement>"
puck bench loops gallery --edit "<file>|<text>|<replacement>"
```

The world defaults to the official world, `worlds/official`. `--edit` is required: what a
loop measures is what the edit changes, so no world supplies one, and the text must occur exactly
once in a file the world reads.

Every figure is the World's own `[world.iteration]` line, so the metrics are
`<class>.<stage>` in seconds: `boot`, `edit`, `revert` and `restart` by
`first`, `frame`, `shaded`, `shown`, `meshes` and `lit`, each as median, p10 and
p90 over `--samples` rounds, with each loop's whole line under `rows`. A hot-reload
edit is the World's own `hot-reload` loop when it runs under `dotnet watch`; the
verb does not drive one. A loop that does not settle within `--timeout-seconds`
fails the round and the run exits 1.

---

### `puck bench route`

`puck bench route` plays a route through fresh Worlds in real time and reports what the host did: the instrument
[frame verdicts](../contributing.md) come from, which says what the lead and the RTX 2060
run; the benchmark plan holds its open stages. A route
(`--route`, optionally the chapters whose names start with `--chapter`) is either the name of a `routes` row of the
world's document, each chapter a list of places to go to and how that the route's seat program plays through the seat's
own controls, or a `.puck` source whose `test` blocks are the chapters, each block's `when` lines a controller program
and its `expect` lines its arrival; both the World plays. A sweep plan's tour, whose stops are the chapters, and the boot
are routes this verb walks itself ([tours](#tours-a-sweep-plans-stops-or-the-boot)). The default world is the official world, `worlds/official`. Without `--route` it plays
`gallery-quick` and `gallery` on each backend, one fresh World per route; another world's standing set is the same two
routes, which it must author. A leg the World cannot play, such as a seat count past its seats, reports its reason
(`unrun` in the report); the remote and multi-seat topologies are `--remote` and `--seats` on a named route. The verb boots a fresh World paused before its first tick (`--paused`), waits
for the renderer with authority held, sends the in-game verb `world.benchmark run` and resumes. The World plays the route
itself, as a `timedemo` does, arming each chapter's rows through the seat's own ingress at ticks it computes from the
run's start; the verb is the launcher and the comparer, holds no copy of the route and pins no steps. Every process uses
`--devices none` and its own state directory, and a windowed one takes the GPU lease through `WorldLaunch`.

```sh
puck bench route
puck bench route --route gallery-quick --backend directx
puck bench route --world worlds/debug/labs/minimal.puck --route walk --remote local --headless
puck bench route --world-artifact <player install>/Puck.World.dll --world <player install>/worlds/official --cache-dir <player install>/cache
puck bench fold <state directory>/benchmarks/<run>/run.json
puck bench route --route gallery-quick --loops 2 --backend directx vulkan
puck bench route --route gallery-quick --chapter 'tree barrier' --backend directx vulkan
puck bench route --route gallery-quick --chapter 'arcade at night' --loops 3 --at 120 --samples 3
puck bench route --headless --route gallery --output artifacts/route
puck bench compare artifacts/route/<earlier run id> artifacts/route/<later run id> [--all] [--json]
```

- **Backends and samples.** `--backend` names each windowed backend, `directx` and `vulkan`; each gets a World of its own,
  one after another, and `--samples <n>` (1..100, default 1) plays every leg `n` times, each in fresh Worlds, every
  metric's median, p10 and p90 taken over them. Omitted, a Windows run plays both and another OS plays Vulkan. `--headless` plays one World with no window or
  renderer: the arrival, the state hash and the host iterations are reported, and every reading that needs a renderer (GPU
  passes, `world.residency`, the render counters) is absent.
- **Size.** A windowed World opens at the device profile's frame bar (`Puck.World --frame-bar`, from `render.devices`'
  `frameBar`: 2560 by 1440 on the RTX 4070, 1920 by 1080 on the RTX 2060) unless `--width` and `--height` both name a
  size; `--profile <name>` names the profile whose bar applies from the first frame. Otherwise the window takes the bar of
  the profile the opened device selects as that selection applies, and a World whose device no profile with a bar matches
  says so, naming the profiles that author one, and keeps its window's size.
- **Topology and seats.** `--remote local` composes a delta over the world's entry into the run directory (`remote/world/`, with the documents the
  world's references reach, as `puck test` stages its worlds; nothing is written beside the entry) with its own namespace, a
  wildcard arrival row admitting one remote player, and a row pinning the authority's federation key under its namespace and one pinning the
  client's own key under the client's subject (the namespace joined to `-client`), boots it as a listening authority headless, boots the measured World
  with `--connect` to it, `--authority-namespace` naming the namespace the staged authority proves and
  `--federation-subject` naming the client's own, so the two sides never share a namespace (`world.benchmark topology`
  reads them as `authority` and `own`), and waits on `world.benchmark topology`
  until the seat's body is delivered by the remote authority; a reservation the authority refuses ends the wait at once
  with its line. The delta as authored stays in the run directory as `pair.delta.json`. `--remote issued` stages the same authority
  without the key row and runs it with an issuer (`--issuer-config-file`, a fresh root and one `puck.accounts`
  account), and the measured World signs in through it with `--authentication-config-file` and holds no key the
  document pins, as a hosted world's player does. `--remote <ip:port>` connects to an authority already listening,
  signing in with `--authentication-config-file <file>` (a deployment's `world-authentication.json`). Against such an
  authority the measured World expects the namespace its own `--world` document declares; a World run by hand against an
  authority whose namespace its document does not declare names it with `Puck.World`'s `--authority-namespace <namespace>`,
  and an authority run by hand from such a document names its own the same way.
  A client of a remote authority boots running, since a paused boot commits no transfer, so its runs
  are `attached`. `--seats <n>` plays the route on that many seats of one client (`world.benchmark run ... seats <n>`).
  `--jitter-ms <n>` with `--remote` runs every peer stream of the measured World, and of a local authority, on a seeded
  delivery schedule (`Puck.World`'s `--peer-jitter-ms` and `--peer-jitter-seed`): messages held up to `n` ms, bursts
  after a held read, and write stalls, in order. `--jitter-seed` names the schedule, and each process derives its own
  seed from it, so a loaded host's or a wide-area link's delivery, and a failure under it, reproduces.
- **Player builds.** A checkout benchmark that requests Vulkan publishes with `-p:PuckShaderSpirvEnabled=true`.
  For an explicit Vulkan leg the launcher checks for `sdf-mesh.frag.spv` before starting the benchmark. When
  `--world-artifact` points to a Direct3D-only build, republish with that property or omit the option.
  A player install's self-contained `Puck.World.dll` is
  started through its own host (`WorldLaunchRequest.SelfContainedHost`), with `--world` and `--cache-dir` naming the
  install's package and prewarmed caches. `puck bench fold <run.json or its directory>...` folds runs typed into a
  World by hand (`world.benchmark run debug` in a player build's console) into a report and `summary.md` whose
  conditions are the ones each run recorded: its build, backend, window, device profile, adapter, topology, overlay,
  operating system and processors.
- **Captures.** After a World's timed runs, each place a route's `captures` names is framed from four sides with the
  operator camera from inside its region (`world.benchmark marks <route>` answers each region's centre and extent), each
  after `world.wait bakes` and `world.wait residency` (60 s on a place's first side, 15 s on the others, 240 s for the
  pass). Each capture is listed in its run's `captures` with its path, a `partial` flag when a wait released unsettled,
  and the waits' answers; a capture the pass's time ran out before is listed as not taken.
- **Where a run starts.** A windowed World boots paused and waits up to ten minutes for its own work to settle
  (`world.benchmark settled work`: bakes and landings, residency, shaders, lighting). A remote client settles the same way
  once its body is delivered. The route is then armed as a measured run (`settled required`) and the World resumes: it plays
  a warm-up of `WorldBenchmarkCommandModule.WarmupSeconds` of the world's ticks on the route's first pose, unrecorded, which
  brings the GPU clock an idle paused boot lowered back to speed and lands what the running pose and its moving lighting
  ask for. The window's opening reads the whole `world.benchmark settled` stamp: while the World's work still stands, or
  the GPU clock is held (the rule below that disturbs a run), a goal route's opening waits at the first pose with frames running, testing again each
  `WorldBenchmarkCommandModule.OpeningRetrySeconds` for at most `OpeningHoldSeconds`, and only then leaves the route unrun,
  naming what stood and how long it waited (a test-block route, every line of which is pinned from its first tick, does not
  wait); the device's own state alone (owed work past its bound) lets the route play, its report and every reading stamped
  partial with that state, no verdict. The run's closing stamp is the last chapter's `settledAtEnd`, one
  reading at the closing mark. The close is read by the same
  rule: owed work within its bound while the lighting or the camera moves is the route's steady state and stamps
  nothing; owed work past its bound leaves the run PARTIAL (`machine.partial`), its numbers kept. DISTURBED is kept for
  interference (foreign load, another World, no quiet reservation, a held clock). On a paused boot the route is
  armed before the first tick. `--at <tick>` names the tick
  the first chapter's first line lands at (otherwise four ticks after the boot, or the warm-up's end for a measured run), and
  every line then lands on the same absolute tick in every run. The report's `start` says `fresh`; a run typed into a running World with `world.benchmark
  run` is `attached`, and its state hashes are informational and never compared. `--loops <n>` (1..16) plays the route
  again from the state the run left, armed as each loop ends, and the report calls the first loop cold, the second warm and
  the rest steady. A chapter arrives from whatever state the one before it left: its first tick releases every control
  the chapter before it left held, and its program chooses its view and poses the body, which in first person also lands
  the look on the posed heading. A route chapter's length is known only once it ends, so the World arms each chapter as
  the one before it ends, from its tick hook; its arrival is its seat program's (`arrived`, or `failed` with the kind,
  the tick and the place: a stick held while the body goes nowhere, a step out of the places its path crosses, a lost path, a pose that did
  not land, its time limit).
- **Profile and console settings.** `--profile <name|auto|none>` (default `auto`) applies a device profile before the first chapter, by
  sending the World `world.device-profile`: a name of the world's `render.devices` rows, the first row with a `match` entry in
  the name the opened device reports, or none. Applying writes the profile's quality table through the `world.quality` levers
  (windowed or offscreen) and caps the device and host memory pools at the profile's bars. Repeatable
  `--setting <console-line>` applies single-line console commands right after `world.device-profile` and before
  settling (for example `--setting 'world.shadows low'`), recording them under `conditions.settings` so comparisons
  never mix unlike settings. The run's `profile` object
  in `run.json` names the profile, how it was selected, the adapter, the table and the caps with the limits the
  process account admitted against, and its `topology` object names the authority endpoint the seat's body stood in
  and whether that is `in-process` or `remote`. The profile is one of the report's conditions, so a comparison sets
  runs under different profiles apart.
- **Pace.** The host normally follows the display. The run turns lockstep presentation off and
  records that it did. `--uncapped` boots the windowed World with `--unbounded-presentation`
  (immediate presentation that begins paced) and removes the timer and refresh waits only while
  the measured route records (`settled required`). Boot and warm-up stay paced, and the end of
  the recording restores the mode that stood before it. An operator's World takes the same
  flag from `puck_world_start`'s `unbounded` and switches the mode itself with `world.unbounded`,
  which refuses while a run plays. An iteration without a present always waits. Unbounded, the
  graph counts content rates by elapsed presentation time. The lighting and render scale
  budgets stand. Device and swapchain backpressure still apply. The report gives `pacing` and
  `presentMode`.
  `--timeout-seconds` (default 600) is the run's wall-time limit: a run that passes it, that `world.benchmark stop` ends,
  or whose World shuts down, drops its armed lines, lets go the controls its lines left held and writes a partial report
  that names the reason, lists every requested loop and marks each chapter ended, unfinished or unreached. The verb itself
  waits a further 240 s for the boot and collection. `--settle-seconds` (default 600) bounds the wait before a route is
  armed for the World to settle its own work, which a cold store's bake on a slow device may need longer than the default
  for; a World unsettled by then fails the leg with what still stood.
- **The report.** `<output>/<run id>/report.json` is a `puck.bench.v1` report (verb `bench route`; `bench fold` for a fold)
  whose `metrics` hold every number of every chapter over `--samples`, named
  `<leg>.<backend>.<cold|warm|steady>.<chapter-slug>.<metric>`, and whose
  `benchmark` section holds `unrun` (each leg not run, with its reason) and, for each run (a leg on a backend): its
  `conditions` (backend, shape, the frame-bar profile or the named size, the profile, whether it ran uncapped, budget,
  start tick, loops, remote, seats, operating system, logical processors, and the World's own table, adapter, window,
  topology and overlay), its `window`, `budgetSource` and `topology`, whether the run `complete`d and how it `ended`, whether it
  began in lockstep, its `boot` span, each loop's `run` statistics and each chapter's report. A chapter reports its identity
  (the hash of its program), arrival (`arrived`, `off course` with the gates it failed, `failed` with a route chapter's
  `failure`, or `unmeasured`; a route chapter adds every place it entered with its tick, its steps reached, its plans and its
  control lines), the end state
  hash, `disturbed` reasons, the frame statistics (iterations, seconds, rate, interval and work as mean, median, 95th, 99th and
  99.9th percentile and maximum, the 1% and 0.1% lows, iterations over the budget, twice it, 50 ms and 100 ms, pacing
  deviation, ticks stepped, collections and pauses, bytes allocated per iteration, the longest span that stepped no tick),
  its `hitches` (the count of iterations whose work passed the budget and the longest 32, each with its tick, the body's last
  sampled position, its phase split and its collections), each GPU pass's mean and maximum (`gpu`: the rolling window mean
  `world.gpu-timing` prints, sampled every 30 ticks), and the queue breakdown. The `queue/` rows use the same
  consecutive frame pairs. The `end-to-end` interval between frame ends sums `passes`, `upload`, `background`,
  `unmarked` (time within the nodes' first and last marks outside their timed passes) and `idle-upper-bound`
  (gaps between measured submissions, which can also include presentation and waits). A joint interleaves several
  nodes' stages, so their overlapping spans count once. Each chapter counts dispatch and draw commands at graph
  submission, including each indirect command once. The summary divides these counts and instance records written
  by recorded frames.
  `render.record.handoffs` counts committed batches sent ahead of the next recording or emission join.
  The separate samples of completed work can include generated draws and a held view's last submission.
  `frames.allocatedBytesPerIteration` covers the process. `frameThread` reports the thread's own
  `allocatedBytes`, `allocatedBytesPerIteration`, `allocatingIterations` and the bytes each part allocated on the thread
  that ran it (`partsBytes`, totals over the chapter, which `summary.md` lists per iteration), and the change across the
  chapter of each
  `world.residency` degradation count, the `render.record`, `gpu.queue`, `gpu`, `sdf`, `world.field-queries`,
  `world.captures`, `world.disclosure`, `physics.bodies`, `state.rules`, `state.search` and `state.arena` counters (the
  rules' evaluations, skips, firings and due visits, the search's judged candidates, the arena's work) and
  `host.memory`'s working set, private bytes and ledger peaks (`readings`; a reading the host cannot answer is listed
  under `unmeasured`). The measured rule sheet (`world.budget.rules --spent 24`, each rule's visits, evaluations, skips
  and firings since boot) is kept as its raw answers at both ends in each run's `run.json`, which has no change to take. Its `census` is the memory at
  its end: host private, working set and managed heap against the profile's host bar, the device ledger's peak and its
  memory beyond the ledger against the budget and the profile's device bar, and every residency by name with its groups,
  vertex and region bytes and `content`, the digest of the groups it holds; `duplicates` lists the residencies holding the
  same groups. `summary.md` beside the report sets the same figures out for a person: per run the device, profile,
  window, topology, backend, build and machine verdict; per chapter the frame statistics, the frame thread's parts, the
  heaviest GPU passes, work per recorded frame, the census and the captures. Each run also carries the machine it ran on:
  `adapter` (the graphics adapter's clocks, power, utilization, temperature, performance state and clock events, read every
  100 ms through NVML where the machine has it and unknown, with the reason, where it does not, summarized for the run and for
  each chapter) and `machine` (the CPU every process outside the verb's own tree used, the programs that used most, any other
  World or gpu or heavy lease holder seen, and the verdict). A run is **disturbed**, in `machine.verdict`, in the report's
  top-level `conditions` and in the summary line, when other processes used more CPU than `HostCompetitionRecorder`'s share or
  core bar, another World was live, or the adapter's graphics clock sat under `AdapterTelemetrySummary.HeldClockFraction` of
  its ceiling, not power or thermal limited, while application clocks were active (a profiler's or a tool's lock) or the
  adapter ran flat out (`SaturatedUtilizationPercent`), where the driver boosts unless something holds it. A load the adapter
  keeps up with at the clock its governor chose holds nothing, and neither opens nor disturbs a run. A disturbed run's
  timings are not a verdict on the build. The `boot` span is the statistics of the
  host's first iterations, from its first through the start of the first chapter, kept for the host's life in its boot
  recording (`HostFrameTimeline.Boot`, its first 16384 iterations); `truncated` says the host ran longer than that before the
  route began. `<output>/<run id>/<leg>-<backend>/<route>/world/run.json` is the World's own report (`puck.benchmark.run.v2`) and `frames.csv`
  holds every iteration with its loop, chapter and tick. Beside each chapter's `gpu` pass times, its `work` rows give every
  pass detail's mean count a frame over the same samples (`world.counters gpu pass`'s rows: the views' bins by rate, the
  surface pass's jobs, the glass tiles), so a pass's time is read beside the work it did. The benchmark's own report holds
  each as a metric of its chapter, `<chapter>.work.<node>:<pass>.<detail>.<count>` (`…work.main:sdf.world$views-bins.rate-held.steps`),
  which a comparison reads where both runs counted it. An iteration is the host loop's interval, never the time a frame stood on the display, and
  percentiles are linearly interpolated between order statistics (`OrderStatistics.Quantile`), so the 99th percentile of
  fewer than 100 iterations lies between its two longest.
- **Comparing.** [`puck bench compare`](#puck-bench-compare) holds two route reports to each other run by run and chapter
  by chapter, counts only; [`puck measure`](#puck-measurequeued-measurement-windows) is the one comparison of timings,
  over interleaved pairs.
- **Provenance.** Each run's `machine.provenance` holds the [reading provenance](#reading-provenance) the World stamped
  (`world.benchmark`'s run report carries `provenance`), with the foreign load replaced by the verb's own reading from
  outside the measured process tree. A run with no provenance, or not settled at both ends, is disturbed.
- **Remote pairs across machines.** `puck bench serve --world <world> --listen <ip:port> --bundle <directory>` stages a
  pair's authority on this machine as `--remote local` does, binds the address, writes the client's half (its delta, the
  pair's manifest and the client's own key) into the bundle and keeps the authority up for `--timeout-seconds`; on the
  client machine `puck bench route --remote <ip:port> --pair-bundle <copy of the bundle>` joins it. When the serve ends it
  writes the authority's own tick window beside its logs.
- **Exit status.** `0`: every run finished and a chapter was measured. `1`: a run did not finish, or every chapter of it is
  unavailable, so a run whose every chapter is off course or disturbed is a failure. `2`: a refusal, a usage error, a build
  or boot that failed.

#### Tours: a sweep plan's stops, or the boot

A route that is a sweep plan (`--route <plan.json>`) is a tour this verb walks itself: the plan's tour stops are the
chapters, selected by `--chapter` prefixes (every stop by default), and the World plays none of it. `--route boot` is the
boot alone, one chapter named `boot`. A tour plays on the backends a World-played route plays on, each in Worlds of its
own, and opens its windows at the same frame bar; the options only a World-played route reads (`--profile`, `--remote`,
`--seats`, `--loops`, `--at`, `--uncapped`, `--budget`, `--settle-seconds` and the pair's) are refused on a tour, and the
options only a tour reads (`--ticks`, `--gpu-pass`, `--all-gpu-passes` and `--window`) are refused on a World-played
route, each by name. Every process uses `--devices none` and isolated persistence, and closes on success, refusal,
cancellation or timeout; under `measure run`, the launch's GPU hold nests beneath the runner's quiet hold.

```sh
puck bench route --route boot --backend directx --ticks 120
puck bench route --world worlds/debug --route worlds/debug/sweep.json --chapter gallery-level-0 gallery-level-1 --backend directx
puck bench route --world worlds/debug --route worlds/debug/sweep.json --gpu-pass 'world/sdf.world$glass-shade'
puck measure request --name 'windowed boot control' \
  --before-commit <revision> --after-commit <same-revision> \
  --metric /metrics/boot.directx.settled.boot.host.frames.p50/median \
  --metric /metrics/boot.directx.settled.boot.host.frames.p99/median \
  --decides 'paired difference near zero in ms, read beside its IQR' \
  -- bench route --world worlds/debug --route boot --backend directx
```

A settled tour plays every chapter of a sample in one World. `boot` keeps the host's initial frame history, waits for
renderer readiness, then runs `--ticks` simulation ticks (default 120, 1..600); `host.frames` reads the retained history,
at most its 4096 iterations, so this measures host iterations during boot, not process startup latency. A plan's
prelude, reset, framing, steps and after-lines are honored and capture lockstep is disabled. Before the prelude and first
stop the boot gets a separate 60-second renderer-ready wait and 180-second cold-bake wait, within the process budget.
Each stop runs its authored frame and step timeline and settle interval, pauses authority, settles bakes and readiness,
then the resulting view's GPU residency, then resets frame history for its ordinary display-paced window of `--ticks`
ticks; there are no still captures or lighting convergence waits in it. A chapter's readings are `host.frames.avg`,
`.p50`, `.p99` and `.max` in ms, read by the sweep's `host.frames` parser, its loop named `settled`.

Repeat `--gpu-pass <node/pass>` with the exact names `world.gpu-timing` shows, or pass `--all-gpu-passes` to require and
report every pass `world.gpu-timing all` prints. Each pass becomes the chapter's `gpu.<node:pass>.mean` in ms, the slash
written as a colon as a World-played chapter's are (`/metrics/<tour>.directx.settled.pool.gpu.world:sdf.world$glass-shade.mean/median`).
Timing is rearmed for every stop and the harness waits for every selected pass to hold a complete timestamp window (32
samples); the value is the console's rolling mean. Missing, refused or incomplete timestamps fail the chapter, never
becoming zero.

`--window` reads each chapter's own timeline as a player takes it
([device and campaign bars](../rendering/sdf/performance.md#device-and-campaign-bars)), each chapter in a World of its own,
so a window reads the first crossing after boot: the stop's lines pose the body while authority is held, then the stop's
timeline (a route stop's test program) is armed and the World runs display-paced with lockstep off. Nothing waits on
bakes, residency or capture convergence before or inside it. The window opens at the stop's `opens` tick (default its
start) and closes at its end; every reading is a console line pinned to one of those two ticks, so each is taken in the
drain of its own tick and a change is the difference of the two answers. It reads `host.frames` (the window's slowest
frames split into phases, in `<stop>/frames.txt`, and the `steps.shed` change), the `world.residency` blocks of every
residency by their names (`owed`, `owed-frames`, `tiers-owed`, `owed-error`, `refusals`, `relocations`, `late-stagings`,
the gpu-work `unbound` and the landing times), the `render.record`, `gpu.queue` and `sdf` counters, `host.memory`,
`audio.state` and the body's pose at both ends, and `--gpu-pass` timing at the close. A stop's presented `captures`
become bursts of the frames the display showed (`world.screenshot … presented`), written beside the report with their
per-frame lines on the World's `stderr.log`. A reading no console line answers is printed `absent` with the step of the
build order that supplies it; a read the World refused is `unmeasured` with its answer, never zero. A route stop whose
arrival box the body misses fails the chapter as off course. A windowed chapter's readings are
`window.frames.{avg,p50,p99,max,over,missed}`, `window.produce-work.{avg,p50,p99,max}` and `window.steps.shed`, its loop
named `window`, and `<stop>/window.txt` holds the whole account. The `produce-work` figures are the frame thread's own work
in each iteration: a display-paced interval moves only by whole refresh periods, so work that grows inside one period
shows there and not in `frames`. `--headless` (with `--window` only) boots without a renderer, so every reading that needs
one reads absent or unmeasured; it proves the timeline and the arrival.

```sh
puck bench route --world worlds/debug --route worlds/debug/sweep.json --chapter route-blends-display --window --backend directx
puck bench route --world worlds/debug --route worlds/debug/sweep.json --chapter route-blends-display --window --headless
puck bench route --world worlds/debug/labs/humanoid.puck --route worlds/debug/labs/humanoid.sweep.json --window --backend directx
```

A tour's run in the report carries its chapters as a World-played run's do: each with its identity (a hash of every line
and tick the stop pins, so a comparison names a stop whose lines changed a changed workload), `status` and `arrival`, its
`tour` readings and its `gpu` passes; its metrics are `<tour>.<backend>.<settled|window>.<stop>.<reading>`, the tour named
by the plan's path from the repository root (or `boot`). Raw console answers are kept under `rows`, and process streams
beside the report. Exit 0 means every chapter was read, 1 keeps incomplete evidence, and 2 refuses arguments or build
resolution.

### `puck bench idle`—work that does not scale with change

`puck bench idle` reads what a settled World does when nothing changes, and what a one-cell state edit and a
one-shape edit cost beyond that. It is an instrument, never a gate: it records no ceiling or baseline, and its exit status
says only whether every window was read (`0`), a window failed (`1`) or the reading was refused (`2`).

```sh
puck bench idle --world worlds/debug/labs/highland.puck --backend vulkan \
  --state-edit 'world.state.cell.set highlandSurvey 0 1' \
  --shape-edit 'world.row.set creations highland-ruins document.shapes[name=core].position [-11,1.4,9]'
puck bench idle --attach <World process id> --ticks 1200
puck bench idle --headless --no-trace
```

- **The World.** It boots `--world` (default `worlds/official`) running, windowed unless `--headless`, at
  the device profile's frame bar, applies `--profile`, runs each `--setup` line (a line that pins a running clock, say),
  and waits for the settled stamp
  (`world.benchmark settled`, at most ten minutes; a World still moving reads partial and names what stood).
  `--attach <pid or attachment>` reads a running World as it stands, such as one `puck_world_start` started.
- **A window** opens with `world.counters mark` (every count the World keeps recorded and every peak cleared; the first
  window's `mark --json` answer is the world reference), `host.frames reset` and `host.frames ticks begin`, and closes
  with `host.frames ticks end`, `world.counters since --json` and `host.frames`. Each window names its ticks, host
  iterations, the frame thread's allocated bytes per iteration, its collections and the settled stamp at both ends.
- **The still window** holds `--ticks` ticks (default 600). Every count that moved is listed with its source and its rate
  per iteration and per tick, under `work` (should be empty), `cadence` (a count within one of the window's iterations or
  ticks, since the counters are read one console command from each edge) or `timings` (a time unit). Unless
  `--no-trace`, the [`profile allocations`](#puck-profile-allocationswhat-another-process-allocates-by-stack) trace runs from
  just after the mark until the tick window closes, and `allocations` names the sampler it read and the top `--top`
  allocating stacks (`Paths`: engine frames from the allocating site outward), sites, types and threads. It says
  `unreadable` instead of reading zero when the trace held no allocation events, or sampled nothing while the frame
  thread alone allocated ten sampling distances (about 1 MB). A settled frame and tick should allocate nothing.
- **The edit windows** (`--state-edit`, then `--shape-edit`, each a console line) begin a `world.iteration` loop for the
  edit (live for the state edit), send it and hold until the loop settles (`world.wait iteration`, `--edit-seconds`), or
  `--ticks` ticks headless. Each count that moved is judged: its expected work is the still rate times the edit window's
  iterations (ticks headless), its excess the rest (a peak's value when above the still window's), and its world
  reference the value the still window's mark recorded, the work the World did to build and settle the world (a peak's
  largest step). An excess of a quarter of the reference or more is `world`: the edit redid a large part of the world's
  work, where a proportional one-cell or one-shape edit costs that cell's or shape's few-percent share. Below it is
  `edit`; a zero reference is `edit-only`; no excess is `steady`. GPU transfer ledgers' host writes and copies are
  judged the same way. `scalesWithWorld` lists the `world` counts.
- **The report.** `<output>/<run id>/report.json` is a `puck.bench.v1` report (verb `bench idle`) whose `benchmark`
  holds the rule, the setup answers, `still` and `edits`, and whose `metrics` hold the still window's work count, the
  frame thread's bytes per iteration, the sampled allocated bytes and each edit's world-scale count. The trace is kept
  beside it as `still.nettrace`.

`puck measure request ... -- bench route --route ...` runs the lane in pairs, with `--metric /metrics/<name>/median` over
the report's metric names (`/metrics/seams.directx.cold.the-lift-walk.frames.interval.p99/median`) or `--figures
gpu-passes`; the runner supplies `--world-artifact` and `--output`, and pins `--samples` to 1, so the pairs are the
measurement's replication (the loops are separate metrics). `puck measure request ... -- bench idle ...` reads the idle
reading's headline metrics the same way.

### `puck bench counters`

`puck bench counters` reads the engine's deterministic work counts from a real World
run, so a performance change can be judged by counted work rather than by time.

```text
puck bench counters --world <file> --script <file> [--output <file>]
                                     run the workload on both backends and write the report
puck bench compare <left> <right>    compare two reports
```

The run boots `--world` once per backend
(Vulkan, then Direct3D 12) with `host.presentation: offscreen`, so no window is
shown. It uses the same World build as `puck test` (see
[where the World artifact is built](#where-the-world-artifact-is-built)). Each
leg runs `--script` on the World's console. Both are required, since a workload
is a world that fixes its camera and resolution together with the script written for it; no
workload is assumed. A counters
script turns off the cadence gate so every frame renders every pass, pauses the
simulation until the engine is ready, resumes it, waits a pinned number of
ticks, and asks for one `world.counters --json` reading, so both backends read
at the same tick however long their engines took to build. The
runner closes the script with `wire.errors` and `quit` and requires every
command accepted. Each leg boots in a fresh state directory and creates its
pipelines from the device cache root's driver pipeline cache, which no state
directory holds, so a run after the first builds no pipeline the driver already
built; its hits and misses are pacing counts. A leg is cut off after ten
minutes, and the whole run, the World build included, after thirty.

`--world` and `--script` name an authored `.puck` or JSON workload and its console
script. Both paths are recorded in the report.
The [workloads kept here](../../tests/Puck.Counters/README.md) are
`tests/Puck.Counters/debug.puck` with `shadow.script.txt` and `avatar.puck` with
`avatar.script.txt`.
The quarantined `sky-still`, `sky-drift`, `sky-twinkle`, and `sky-cycle` worlds under
`experimental/tests/Puck.Counters`, each run with `sky.script.txt`, hold the camera still
and enable cadence. They isolate an unchanging sky, cloud drift, star twinkle,
and a changing cycle value so their pass counts show which work each change
requires. The cycle also carries a lighting-only panel, counting its projection
and analytic reflection work. A cadence-omitted node has no completed sample
in the report, so missing rows must not be read as measured zeros.

The report is a `puck.counters.report.v1` document. Its schema,
`tests/Puck.Counters/puck.counters.report.v1.schema.json`, is generated by
`puck generate schema` and checked by `puck generate schema --check`. The report records the
source revision (the `HEAD` commit and the World build's source-state key) and,
for each backend, the device identity, the offscreen resolution, the shader
toolchain identity, the World's GC mode, each render node's pass states, and
every count. Each count names its section, node, pass, detail and kind, and carries a
class:

| Class | Meaning | Compared |
|---|---|---|
| `deterministic` | The same inputs give the same count on every run and backend: simulation counts at a pinned tick, and the GPU counts of one submission. | Across backends in one run, and between two reports. |
| `per-backend-deterministic` | The same on every run of one backend: the GPU objects a node creates, the march steps, shape evaluations, shape gradients and texels written the SDF kernels count, and the counts of a pass whose work follows the device (the SDF engine's `bricks` and `upload`, which follow its residency policy). | Between two reports, backend by backend. |
| `pacing` | Depends on timing or on state outside the run: which submission a read lands on, skipped presents, the compile cache's hits. | Never. |
| `allocation-zero-nonzero` | A managed-allocation reading from `AllocationWindow.Measure` over a named window (`world.counters.read`), recorded with the GC mode. | Only as zero or not zero. |

Each kind's class is declared by the kind's owner (`WorkKind.Class`) and
reaches the collector through the `kinds` legend of `world.counters --json`.
Each pass there also carries a class, `deterministic` or
`per-backend-deterministic`, which the node declares (`GpuWorkLedger.Configure`);
a deterministic kind counted in a per-backend-deterministic pass is recorded as
per-backend-deterministic. A node's submission and revision identities are not
kinds; the collector records them as `pacing`.

An explicit null detail identifies a pass total or work outside named rows.
Sky layers and runs have labels within their pass, alongside its
`plain` remainder; all detail rows sum to that pass's totals. Skipped and
standing passes retain their labels with no counts. Comparisons include those
labels. Detail identities and frame-slot buffer
capacity grow during the installed graph's run. The sky counts each layer
evaluation, each procedural hash and each field-run texture load under
`gpu.sky.evaluations`, `gpu.sky.hashes` and `gpu.sky.texture-loads`.

The run prints the report's path, then one line for each deterministic count or
pass state that differs between the two backends, naming its kind, pass and
node. `--output` names the report file, and a passing run then deletes its run
directory; without it, the report stays in the run directory beside the leg
transcripts, and the run keeps that directory and names it (see
[Conventions](#conventions)).

Two reports compare with [`puck bench compare`](#puck-bench-compare), which holds
each backend's run to itself by class.

#### Judging a change by counted work

The SDF view counts the bake's field evaluations and each reflection ray step as
march steps (`gpu.march.steps`), primitive distance evaluations (`gpu.shapes.evaluated`)
and primitive gradient evaluations (`gpu.shapes.gradients`), and every pass's
texels written (`gpu.texels.written`); a settled frame bakes nothing, so its
counts are the raster passes' and the shading passes' texels. The shading passes also
count the values an authored shade program executed (`gpu.shade.operations`) and the
reads of the cached environment (`gpu.environment.lookups`), neither of which is a
march step. To judge a change, collect a report on the same device before and after
it and compare the two with `puck bench compare`; each moved count is named
with its backend, class, kind, pass, detail and node. Nothing records counts in
the repository.

Exit codes: `puck bench counters` exits 0 when the backends agree, 1 when a
deterministic count or pass state differs, and 2 for a build, leg or reading
refusal, including a missing GPU device or shader tool.

### `puck bench compare`

`puck bench compare <baseline> <candidate> [--all] [--json]` is the one comparison of two reports' counts: two route
reports (`bench route` or `bench fold`) or two counters reports (`bench counters`), each a file or the directory holding it.
It holds each run of the candidate to the baseline's run of the same leg, backend and sample, loop by loop and chapter by
chapter; a counters report is read as one run per backend whose one chapter is the reading. A comparison is **refused**,
by name, for `another-route` (the route, its chapters or the counters workload differ), `unlike-conditions` (any
condition differs, the World's own table, adapter, window, topology and overlay among them, each named with both values,
and the runs' provenance in anything but the build: machine or device), `began-in-lockstep` (either run began with
presentation locked to ticks), `disturbed-run` (either run's machine was disturbed or the run was not settled at both
ends, each reason named), `partial-run` and `missing-metric` (a frame statistic, the hitch count or a GPU pass that one
report holds and the other lacks, named), and for two reports of unlike kinds. A chapter is **comparable**, a **changed
workload** (its program hash differs: both are described and no difference is attributed to execution), or
**unavailable** (off course, disturbed, unfinished, unreached or its arrival unmeasured, in either run: nothing is
compared and the reason is named).

The counts of a comparable chapter are read by their class. An exact count (a `deterministic` or
`per-backend-deterministic` class, which a comparison holds to its own backend), an allocation reading (held only to zero
or not zero) and each pass's state and details must agree: each that does not, including a count one side lacks or whose
class moved, is a difference, printed `DIFFERS` with both values and its kind, pass, detail, node and source. Cadence
counts (a World-played chapter's counted work per frame) are set side by side with their difference and no threshold
(`--all` writes every one, else the headline). Pacing counts and timings are never compared, since one run each is no
comparison: [`puck measure`](#puck-measurequeued-measurement-windows) is the one comparison of timings, over interleaved
pairs. The end state hashes are compared only for two fresh runs, and are information. When two counters reports ran
different sources, a note on standard error says so. To judge whether a change altered the work done, collect a
`bench counters` report on the same device before and after it and compare the two; each moved count is named. Exit 0:
compared, and every exact count and pass state agrees. Exit 1: one differs, or no chapter could be compared, so a pair of
runs whose every chapter is off course or disturbed is a failure and never a completed comparison. Exit 2: refused, or a
file that is not a readable report of either kind.

### `puck bench scene`

`puck bench scene --world <path> [--change <label text>] [--wait <seconds>]` times the irradiance
volume's CPU trace scene (`SdfMeshIrradianceScene`) over the static meshes the
store holds for the world's rest scene, with no device, holding the heavy lease
and host admission from before it reads the store. It prints a full build,
one sweep of a High-tier window (48 × 16 × 48 probes of 128 rays, each
front-facing hit casting a shadow ray) about the changed draw, then the scene
updated for that draw's mesh replaced by new geometry, for the draw moved, for
the original draws back and for the draw moved again, each build with its wall
and processor seconds, the bytes it allocated (every thread's), the geometries
it built, took from the previous scene and retained, and its prefix words (the
top level's nodes, entries and instance records, which each scene change
uploads whole), and each trace with its hits, lit hits and mean distance, which
agree across scenes of one geometry. Each scene is released once the next is
built from it, as the volume releases the scene it replaces. The first scene
and the restored one print their GPU export's words, the bytes exporting
allocated beyond the returned words, and `tree-hash`: a hash of the exported
tree as the trace walks it, independent of where the export placed each node,
so two builds of the CLI that claim to export the same scene print the same
hash. Each piece of a chunked group is a draw of its own, labelled with its
piece (`hall-slab-0 piece 2`), as the presentation draws it. `--change` names
the static draw by text its label holds (absent, the draw with the most
triangles); `--cache-dir`, `--build`,
`--identity` and `--backend` name the store as for [`mesh audit`](#puck-mesh-auditbaked-mesh-audit). It times this CLI's
own engine build, so `puck measure` does not run it. Exit codes: 0 timed; 2 a usage error, a world that did not load, a
store holding no static mesh of the world under the identity, or a `--change` no draw's label holds.

---

## `puck generate`—checked-in generated files

Every checked-in file a generator owns is one product of `puck generate`, the
one registry of them. `puck generate <product>` writes the product from its
sources; `puck generate <product> --check` regenerates it in memory, compares it
with the checked-in files and writes nothing. With no product,
`puck generate --check` checks every product that builds nothing: the list the
[gate](#puck-gatethe-change-scoped-gate) runs as its `generate` step and CI's
`ledgers` job runs as written, so the two cannot disagree. The products that
build and run a project (`verbs` boots a World, a baseline runs its test
project) run only by name; the gate runs each as a step of its own.

| Product | Writes | Builds |
|---|---|---|
| [`branding`](#puck-generate-brandingmaintained-assets) | every distributed copy of the maintained branding assets | no |
| [`browser-parity`](#puck-generate-browser-paritytest-baselines) | the browser cost-report parity baseline | yes |
| [`library`](#puck-librarythe-standard-library) | `docs/reference/standard-library.md` | no |
| [`packages`](#puck-generate-packagespublished-nuget-package-report) | the package list in `docs/site/index.html` | no |
| [`project-map`](../project-map.md#layering) | the layering block of `docs/project-map.md` | no |
| [`schema`](#puck-generate-schemaworlddef-json-schema) | the JSON Schemas, the portal's TypeScript, the model shape and `docs/world-name-registry.md` | no |
| [`shaders`](#puck-shadersshader-compilation) | the shader includes the C# model owns | no |
| [`verbs`](#puck-generate-verbsconsole-verb-catalog) | the console verb catalog | yes |
| [`vocabulary`](#puck-generate-vocabularyworld-authoring-vocabulary) | `docs/reference/world-vocabulary.md` | no |
| [`wasm-stdlib`](#puck-generate-wasm-stdlibwasm-standard-library-sources) | the generated Rust sources of the WASM standard library | no |

```text
puck generate --check                check every product that builds nothing
puck generate <product>              write one product
puck generate <product> --check      check one product
```

Every product runs even after one fails. Exit codes: **0** every product written
or matched, **1** a check found a product stale, **2** a product could not run.

## `puck generate verbs`—console verb catalog

Builds this checkout's `Puck.World` (Release), boots it over
the official world (`worlds/official`) headless and then windowed (a GPU leg), reads each boot's `world.affordances`
manifest and writes the union of the engine verbs (never the world's own
authored commands) with their bindability and audience to
`src/Puck.World.Vocabulary/Assets/puck.console.verbs.json`, which
`WorldConsoleVerbCatalog` embeds: every verb any boot shape registers. A
document's [authored commands](commands.md#document-authored-commands) are
checked against it where no World runs (`puck compile`, `puck lint`, the silo's
admission), and a live registry reads it so a line naming a verb only a
rendered World registers passes a headless boot. Each verb carries its value kind and
whether it takes arguments, so a binding row's or sector's command is checked against
it too (named, bindable, `text` accepted, value kind). Regenerate after adding,
renaming or changing the bindability or audience of a console verb.
A verb only the windowed boot registers is marked `"rendered": true` in the
catalog. `--headless-only` boots headless alone, for a host without a free GPU,
and carries from the catalog only the verbs so marked, so a headless verb the
engine dropped, added or changed is still drift; a rendered verb's own change
waits for a full run. [`puck gate`](#puck-gatethe-change-scoped-gate)
runs `--check --headless-only` on every run and the full `--check` with `--gpu`, so a verb
added without regenerating the catalog fails the gate.

```text
puck generate verbs                   boot headless and windowed, then write the catalog
puck generate verbs --headless-only   boot headless alone and keep the catalog's rendered-only verbs
puck generate verbs --check           boot, regenerate in memory and compare against the file on disk;
                             write nothing, exit 1 naming the first differing line
puck generate verbs -h / --help       this text
```

Exit codes: **0** wrote or matched, **1** drift, **2** a boot failed, a usage
error or a missing repository root.

## `puck generate vocabulary`—world authoring vocabulary

Writes `docs/reference/world-vocabulary.md` from
`Puck.World.Transpiler.Vocabulary.WorldConstructs.Table`
(`src/Puck.World.Transpiler/Vocabulary/`): every construct of
`puck.world.definition.v1`'s surface—its keyword, the members it carries with
their kinds and defaults, the document member it lowers to, and what the printer
requires before it may print a document node back as that construct. The
parser's bare-modifier test, the decompiler's sugar guards, and the language
server's completion and hover read the same table, so the file cannot describe a
construct the code spells differently.

What a document *field* means, and which fields carry names, is
[`puck generate schema`](#puck-generate-schemaworlddef-json-schema)'s; this table is the
surface and its mapping onto them.

```text
puck generate vocabulary               write docs/reference/world-vocabulary.md
puck generate vocabulary --check       regenerate in memory and compare against the file on disk;
                              write nothing, exit 1 naming the first differing line
puck generate vocabulary -h / --help   this text
```

Exit codes: **0** wrote or matched, **1** drift, **2** usage error or missing
repository root.

## `puck library`—the standard library

Finds what the standard library (`worlds/standard`) offers. It reads every
top-level `template`, `function` and `let` and the comment lines directly above
each (`Puck.Transpiler.Modules.DocumentDeclarations`), the description an
editor's hover shows; `puck generate library` writes the reference from the same
index.

```text
puck library <terms…>                   the declarations every term finds in a name, a comment or a path,
                                        best first: kind, signature with defaults, source:line, first sentence
puck library <terms…> --in <dir>        search another package's sources (walked as `puck search` walks)
puck library <terms…> --limit 50        print more than the default 20
puck library <terms…> --json            one object per match: kind, name, signature, path, line, summary
puck library -- reference               query the word "reference" (library reference was the generator)
puck generate library                   write docs/reference/standard-library.md
puck generate library --check           regenerate in memory and compare; exit 1 naming the first differing line
```

Standard output carries the matches alone; the count, and every source that did
not parse, go to standard error. The reference lists each source's templates and
functions with their signatures and first sentences, then its values, and counts
the templates and functions that have no comment. The local Operator's
`puck_library` tool runs the same search in the adapter's process.

Exit codes for `library`: **0** something matched, **1** nothing did, **2** a
usage error, a directory that does not exist, or a source that does not parse
(its declarations went unsearched). For `generate library`: **0** wrote or
matched, **1** drift or a source that does not parse, **2** usage error or missing
repository root.

## `puck scan`—source sweep

Parses every `.cs` file under `<root>` **once** (through the shared `FileWalk`,
which reads git's view of the tree; naming an ignored directory as the root
itself still scans it) and
runs the selected analyzers over that one shared corpus, so a full sweep parses
the tree a single time rather than once per analyzer.

```text
puck scan [<root=src>] [--only comments,comment-smells,locks,clones,identity-counters,exact-keys,duplicates]
          [--against <ref> [--head <ref>]]
          [--output <dir>] [--grouped] [--max-per-chunk N]
          [--min-tokens N] [--min-statements N] [--min-expression-tokens N]
          [--no-blocks] [-h]
```

| Analyzer | Emits |
|---|---|
| `comments` | every non-XML inline comment (`//` and `/* */`). |
| `comment-smells` | those comments bucketed by weakness (sync-coupling / debt-marker / banner-divider / commented-out-code / narrative-history / dead-provenance / unclassified), plus each cross-artifact referent (a shader file name or an `UPPER_SNAKE` define) tagged resolved or dangling. |
| `locks` | synchronization sites, kind-tagged: `lock` statements, lock-primitive declarations, `Monitor.*`/`Interlocked.*` calls, `[MethodImpl(Synchronized)]`; and, read from a `lock` statement's body as far as it runs under the lock (not into a lambda or local function), each call that blocks while the lock is held (`held-wait`: a wait door's member other than the three that wait on the monitor they hold, a fork's join, a task's, event's, semaphore's or thread's wait, a sleep, a build's or ticket's wait, a file lock), and each `lock` taken inside another (`nested`, `<outer> -> <inner>`, an order every thread must keep). Syntactic: a wait or nesting reached through a call is not seen, and a member named like a wait that does not block is reported. |
| `clones` | structurally identical code, Type-1/Type-2 fingerprinted, in four passes that each leave what an earlier one holds: whole type bodies (a helper type pasted into several files), callable bodies, nested blocks of at least `--min-statements` statements, and outermost expressions of at least `--min-expression-tokens` tokens (a formula copied into callers whose statements differ; `0` skips the pass). `--min-tokens` gates the first three, and `--no-blocks` drops the block pass. |
| `identity-counters` | integer fields of the simulation projects (`Puck.State*`, `Puck.World.Server`, `Puck.World.Schema`) incremented to mint an identity (`mint`: the increment's value is used; `bump`: a statement increment of a field named for identity) that no checkpoint, snapshot or codec member of the same type mentions. |
| `exact-keys` | exact comparisons of continuous inputs where a cache or memo decides: a key type (named as one, or a dictionary's or set's key) comparing float, vector or fixed-point members exactly (`key-type`), a collection keyed directly by a continuous value or a tuple containing one (`collection-key`), an equality of two float bit patterns (`bit-equality`), and an `==` against a remembered continuous field (`cached-compare`). |
| `duplicates` | a branch's duplicate techniques, against the rest of the tree; runs only with `--against` ([below](#the-branch-duplicate-check)). |

The [hazards page](../contributing.md) says which recurring defect each
analyzer looks for and how its findings are triaged.

### The branch duplicate check

`puck scan --only duplicates --against <base-ref>` reads a branch for duplicate
code, for its author to run before asking for a merge; no gate or CI job runs it.
`clones` finds token-identical code over the whole tree, but most
duplicates are one technique written again under other names (a reciprocal
divisor, a Fibonacci-mix comparer), so this analyzer matches on what a technique
cannot rename.

It reads the lines the branch adds from git (`git diff` from the merge base of
`--against` and the head, so work that landed on the base since the branch left
it is not counted). By default the head is the working tree, so uncommitted edits
and untracked files count; `--head <ref>` instead scans an export of that revision,
so a past branch replays as it was. A **changed declaration** is a type whose name
line the diff adds, or a method, constructor or operator any of whose lines it adds.
Each is compared with the rest of the tree, and the records are:

- `neighbour`: a declaration of the same kind that resembles the changed one, with
  the `file:line` of both sides in the digest and in the record's `other` member,
  ranked by `score`. The score sums the rarity (`ln((n + 1) / (df + 1))` over the
  tree) of the technique facts the two share, 12 times the Jaccard similarity of
  their shapes (the token stream with identifiers and long literals abstracted,
  compared as five-token shingles), and up to 4 for how much of their fact sets
  overlap. The facts are a numeric literal that is not a round number, a power of
  two or a mask (`0x9E3779B97F4A7C15`); a BCL type or call only a technique reaches
  for (`Math.BigMul`, `UInt128`, `Interlocked`, `ArrayPool<T>`,
  `IEqualityComparer<long>`); and the reciprocal idioms `T.MaxValue / d` and
  `T.MaxValue / d + 1`. A fact held by more than 60 declarations counts for
  nothing. A candidate shows when its facts alone reach 8 or its shape reaches 0.4,
  and each changed declaration keeps its five best.
- `helper`: a changed declaration with no `public`, `protected` or `override`
  modifier whose name or markers say divisor, hash, comparer, pool, random,
  saturating or rounding arithmetic, retry or cache, and that is not already in the
  category's shared home (`Puck.Maths` for the numeric, hash and comparer ones). The
  record names the home and lists what it already holds that is nearest.

Both are leads to read, never verdicts; detection is syntactic and shape
comparison covers declarations of at least 24 tokens within a factor of four in
size. A hit goes to the lane, or the next wave, before the merge. `--head` without
`--against`, or `duplicates` without it, is a usage error.

### Output modes

One record per finding, as JSONL. Where it goes depends on the flags:

- **stdout** when exactly one analyzer is selected and neither `--output` nor
  `--grouped` is given—the pipe-friendly default for a one-off query.
- **`<output>/<name>.jsonl`** otherwise, defaulting to `<repo>/artifacts/scan`.
  Any multi-analyzer run takes this path, so pass `--output` when you do not want
  the default directory written.
- **`<output>/<name>.grouped.json`** additionally under `--grouped`: the same
  findings chunked per file (or per cluster, for `clones`) at most
  `--max-per-chunk` to a chunk—the work-list a fan-out audit spends one agent per
  chunk on.

The analyzer's own one-line digest, plus its densest-files table, always goes to
**stderr**, so `puck scan … --only comments > records.jsonl` leaves a readable
summary on the terminal. Exit codes: **0** ran, **2** usage error, unknown analyzer, or missing root.
The analyzers report leads to triage, never defects; a rule that must hold is a
build analyzer instead (the CLI's paths into `artifacts/` are held by
[ART001](../../src/Puck.Analyzers/README.md)).

Output is deterministic: files are enumerated in a fixed order, and every
ordering—records, buckets, chunks, clusters—is fully tie-broken, so two runs
over an unchanged tree produce byte-identical bytes.

The comment-smell referent check resolves against **non-comment** source text
plus the shader sources under `<repo>/src`; resolving against comment text too
would let a define cited in a comment resolve against that very comment, which
makes the check a tautology rather than evidence.

---

## `puck creation`—creation reads

The offline reads of a creation: `stats`, `shape` and `preview`. The sculpting library itself (see
`Puck.World.Authoring`'s README: `CreationBuilder`/`StateHoisting`/`SculptPatch`/`ICreationSculpt`)
is reached through the in-engine `creation.sculpt(s)` console verbs.

- `puck creation stats [<world> | --world <path>] [--prototype <id> [--choose <register>=<value>...]]`—with `--choose`, reads the prototype composed with the attachments its look's attachment choices pick when each named `state.body` register holds that whole value (an unnamed one its initial value), printing the composition's identity and the rows it was composed from first; a register no choice reads, or a prototype no look with choices wears, exits 2. Without it, reports a creation's expanded field work, bake groups and encoded program/pose bytes, counts by primitive and blend op, and which shapes use domain ops, onion, twist, bend, rounding, dilate, lift, chamfer, or a panel, plus palette slot usage, named flare/shear/bumps/erode/cells shapes, each part's shapes, and for an animated creation a rig line (drivers, clips, effectors, terms, moving slots, reach and reads) with each moving slot's writers. It builds unit-scale static and pooled rest geometry through the live stampers and lists the global step scale plus every non-unit field-scope clamp, its instance/instruction range, and how many shapes share it, then each program's segments (rigid ones counted). Animated prototypes use the pooled path. Text-bearing prototypes report clamp inspection unavailable because the offline command has no resolved font atlas; inspect `world.budget` in the render host. Field bounds are not measured GPU-time or march-count multipliers. Defaults to every prototype carrying a creation document; a geometry inspection failure exits 1, and a file that does not load exits 2.
- `puck creation shape [<world> | --world <path>] --prototype <id> [--shape <name>...]`—the offline twin of the in-engine `creation.shape`: one line per shape (every shape, or the named ones in the order named) with its authored type, profile, lift, scale and facets, `lowered=` the instructions the renderer emits for the shape alone, `distance=exact`, `bound gain=<g>` (the field is at least `g` times the distance: a non-uniform `Scale` or the superellipsoid gauge) or `uncertified` (a warp, field op, path or sweep), `step=` the march clamp a warp or blend bakes, `cpu=` whether the fixed-point evaluator interprets it as the renderer draws it (the render reading the mesh audit measures a bake against; a regular polygon is the one lowering it refuses), `contact=` what deterministic contact makes of it on a solid placement, and `contact-omits=` the instructions contact drops, under a summary line counting each verdict. It reads the creation canonical and in the engine frame, as a boot composes it. Exit codes: 0 read, 2 a file that did not load or an unknown prototype or shape name.

`creation stats` also constructs the whole world's deterministic contact field
through the runtime builder, including solid placements and screens. This runs
even with `--prototype` or when text prevents render-clamp inspection. It reports
`contact: accepted` on success; a contact compilation refusal exits 1 and names
the unsupported operation, including residual nonuniform `Scale`. Non-solid
placements and unplaced prototypes need no contact representation. Acceptance
does not imply render/contact parity: presentation-only facets remain omitted.

`puck creation preview [<world> | --world <path>] --prototype <id> --output <dir> [--views
<list>] [--size WxH] [--shading smooth|flat] [--open-edges false] [--level
<n>] [--wait <seconds>]` draws a creation from many sides with no device, so a
sculpting lane sees a change before a windowed batch. Its bake takes the heavy
lease and host admission itself ([the lease](#puck-leaseshared-machine-work)),
as a `Step` for a creation of one group, and the bake time it prints leaves the
wait out. It composes the rest scene and plans the
groups as `mesh audit` does, keeps the groups of the first body or placement
that stands the prototype, bakes them on the CPU (`MeshCpuBake`, the bake
`mesh audit --cpu` measures), and joins their meshes in the creation's
frame (−Z the front, +X the subject's own right): a body's groups through the
body, a placement's through its first pooled group's slot, a static
placement's kept as placed. `Puck.Cli.Mesh.MeshRaster` scan-converts each view
(the rasteriser `--images` also uses) and `Puck.Assets.PngEncoder` writes it.
It writes one PNG per view, `<prototype>-<view>.png`, and
`<prototype>-sheet.png`, a grid of them all; each image carries a caption strip
naming the view, its span and what the image leaves out. A prototype no look,
body or placement of the world stands has no geometry to bake and is refused.

- `--views` takes the standard names (`front`, `back`, `left`, `right`,
  `front-left`, `front-right`, `back-left`, `back-right`, `top`, `below`; `all`
  and the default are every one) and named views, `name=azimuth,elevation` in
  degrees about the creation's frame (azimuth 0 stands before the front, its −Z
  side; +90 on the subject's own left, its −X side; elevation 90 from above),
  with `,x,y,z,halfWidth` a close window of that half width in metres about a
  point in the creation's frame. Commas separate standard names in one
  `--views` value, so each named view goes in a `--views` of its own. A close
  window's point is in the creation's frame at the placement's scale, measured
  from the creation's origin (a perched bird's feet), not in the creation's unit-scale numbers. The three-quarter views
  stand 18 degrees above the horizon. Each view frames the whole mesh, so
  its span is printed; a named close window fixes its own.
- Lighting is one light fixed in the camera's frame, so every view is lit
  alike. A triangle shows its material's palette albedo, which the render path
  writes unconverted (`HexColor`); paints, insets, wear and every other layer
  are omitted, an animated creation is drawn at its pooled rest pose, and each
  image's caption says so. `--shading flat` lights each triangle by its own face
  normal, which shows the tessellation.
- `--level <n>` draws each group at level `n` of its collapse chain
  (`SdfMeshAudit.Surface`, clamped to a group's last level), the geometry a view
  draws where that level's error projects under a pixel; zero, the default,
  draws the merged surface. Where two parts meet, the level a close view draws
  is what to judge: each draw takes its level apart from the others, and a
  union crease's contour defects grow with the level.
- Magenta is a triangle seen from behind (the mesh's inside showing, which a
  closed surface never does); red is a triangle holding an open edge
  (`--open-edges false` drops it); a darker line is a depth step, which parts
  overlapping shapes of one colour.
- It prints the triangles, groups, open and non-manifold edges (the groups
  holding the most), the extents in the creation's frame and the program material
  ids by triangle count. Exit codes: 0 written; 2 the world failed to load, a
  usage error, or the prototype baked no surface.

## `puck reach`—spawn and walk reach

`puck reach <world>... [--cell <metres>] [--limit <n>]` loads each world as a
boot composes it and runs `WorldWalkReach.Check` (`Puck.World.Server`) over it:
navigation surface domains laid over the ground the world's points stand on,
baked against the world's static solids with the seat kit's own collider, its
step height and the world's slope limit. Nothing boots and nothing moves. It
reports one line a world (the seats walked from, how many targets were reached,
the bands and cells baked, and the walking body's girth), then its findings by
kind:

- `embedded`: a seat spawn, spawn point or route pose or `go` point stands
  inside a solid, even lifted a step.
- `ungrounded`: one stands over no ground within its step (with the drop, or
  nothing within 64 m), or over ground too steep to rest on. The check is
  `FixedContactProbe.Stand`, the one an arrival's authored ground test
  (`bodies.arrivals.ground`) makes.
- `faces-wall`: a seat boots facing a wall within half a metre, at its feet and
  at its middle (a table or console it stands at is no wall).
- `faces-away`: a seat boots with every point the check walks to behind its
  heading and nothing standing just before it.
- `unreached`: a spawn point, a place a route walks to (a `go` place or
  corridor, a crossing's `until`, a capture) or a walked route point lies where
  no seat (or the route's previous point) walks, with the nearest ground reached
  and how far across and up it lies.
- `no-ground`: such a place holds no walkable ground at all.

A finding is a claim to read, never a refusal: a point reached by climbing,
flight, a lift or a crossing reads as unreached, and the walking body keeps its
authored size, so a world whose size field shrinks or grows a body (a scaled
gallery root, the tunnel's bores) reads its sized stretches as embedded or
unreached. Solids that move (a lift car, a door leaf) are no static ground.
`--cell` is the finest cell (0.25 m by default), doubled while the ground would
take more cells than the check's ceiling; `--limit` caps the lines shown per
kind (0 shows all). Exit codes: 0 no finding, 1 a finding or a world that did
not load, 2 a usage error.

## `puck mesh audit`—baked-mesh audit

`puck mesh audit [<world> | --world <path>]` measures every mesh the baked-mesh path stored
for a world against the field each was baked from (`SdfMeshAudit`), and reports
the defects a bake leaves by group, worst first. The coverage table separates
ordinary geometry, glyphs, sampled regions and groups containing both. Each
row gives the audited, unstored, empty and refused counts. The audited totals
cover only groups whose meshes and fields could both be read.

For finite rest-pose groups, an extra search over the authored bounds catches
missing components outside the mesh's own box without coarsening the checks
inside it. The missing extent in millimetres is the farthest uncovered field
crossing beyond that box, a lower bound on surface deviation.

By default the audit reads the meshes a World boot stored in its device cache
(`SdfMeshStore`): it composes the world's rest scene offline
(`Puck.Cli.Mesh.RestScene`: one body per creation look, standing at rest, its
registers at their initial values or at the whole values `--choose
<register>=<value>` names, so a look with attachment choices stands as the
composition they pick), plans its bake groups as the bake does (`SdfMeshBakeGroup.Plan`), and finds
each group's mesh by its geometry under a bake identity. It never bakes and
never writes the store, so it reads a store a running World owns. Every mode
takes the machine's heavy lease and host admission itself once its groups are
selected, before it bakes or audits
([the lease](#puck-leaseshared-machine-work)), and takes `--wait <seconds>`.
While it holds the lease the process runs below normal priority, as `mesh
preview` and `bench scene` do, so a long offline bake takes only the cores other
programs leave idle.

A World bakes each group at the tier its demand asks, not its finest, so with
no `--tier`, `--eye` or `--cpu` the audit reads each group at the finest tier
the store holds at the selected scale. A rigid template takes the largest scale
of its live copies. When no copy is drawn the World bakes it at unit scale.
The audit first checks the scale of the copies standing in the rest scene.
If no requested tier is stored at that scale, it checks the same template at
unit scale under the same bake identity. A `--group` filter can select either
stored key. The heading reports the matched key and tier, while world positions
follow the body wearing the template. CPU bakes use the standing scale.

Each heading prints the group's keys as the bake prints them (`SdfMeshBakeGroup.Keys`):
`shape=`, which every tier and pose of the group shares, then `geometry=`, the
stored mesh's key, which the World's `bake-begun` line and `world.residency
groups` print alike for the same group, then its `tier=`. A header line counts
the plan's static, union, dynamic and world groups. The rest scene stands one
body per creation look, while a World plans dynamic groups only for the bodies
it has spawned, so the audit's group count differs from a World's bake by
those dynamic groups; its static, union and world groups are the World's, and
another line says how many groups the store holds at no tier.

Its header also reads the rest scene's program as `mapCore` walks it: the
segment directory's entries, how many a skip sphere bounds, how many carry a
rigid-leaf plan and how many run the generic interpreter. It then counts the entries
that hold only scope pushes and the entries that compose nothing (point ops
with no shape), and lists the most common instruction patterns of the generic
entries. Each count and pattern names its first instruction and the instance,
placement and prototype that own it. A `--group` that matches nothing reads
these lines alone, with no bake.

- `--build <dir>` names the World build whose boot stored the meshes (the
  directory of its `Puck.World.dll`); the identity is that build's assemblies'
  and bake kernels'. Absent, it is this CLI's own build, which matches a World
  run from the same checkout. `--identity <hex>` names an identity a report
  printed instead, which keeps reading a build's meshes after it is rebuilt.
  `--backend directx|vulkan` names the backend whose kernels baked them.
- `--cache-dir <dir>` is the World's own `--cache-dir`; absent, the per-user
  store.
- `--prototype <id>...` keeps the groups of bodies wearing those creations
  (repeat it, or name several);
  `--group <text>` keeps the groups whose label holds the text, as a group's
  heading prints it: a shape's name, its `shape=` key, which matches the group
  at whatever tier it is read, or its `geometry=` key, which singles out one
  tier's group.
- `--level <n>` audits the surface that forced render level draws (zero by
  default), clamped to each chunk's last available level. Only referenced
  vertices count. The error threshold and coverage lattice retain level zero's
  cell and bounds, so simplifying cannot make the audit more lenient.
- `--pose '1=tx,ty,tz,qx,qy,qz,qw;2=...'` poses a skin in its group's frame,
  with member slot offsets naming rigid delta frames. Unnamed slots hold rest.
  The audit measures it against the field at the same poses; geometry keys,
  blend-zone vertex counts and positions with inconsistent influence tuples
  are printed. Use either stored meshes or `--cpu`, without `--history` or
  `--field-levels`. This is a presentation audit, with the Maths rigid carrier
  as the CPU counterpart of the float shader blend.
- `--top <n>` clusters a group reports (0 omits per-group clusters), `--worst <n>` clusters the closing list
  reports across every group, and `--images <dir>` writes a PNG of each of
  those: the mesh around the cluster's worst sample from three sides, shading
  normals beside face normals, drawn on the CPU.
- `--history` (with `--group`) also audits every stored mesh of the group's
  geometry whatever identity stored it, oldest first: how each build's bake of
  the same field compares.
- `--cpu` bakes the selected groups itself and audits those meshes, reading no
  store (`Puck.Cli.Mesh.MeshCpuBake`): the bake's own lattices, refinement and
  contour (`SdfMeshPathBake`), each lattice answered on the CPU through the
  group's field as the bake kernel answers it, a value, material and
  tetrahedral gradient a sample, with taps at least half a millimetre out since
  the evaluator answers in steps of 2⁻¹⁶ m. A bake change is measured this way
  with no device. Crossings covered only by an air surface the bake discarded
  are reported as `closed`. A group whose field the evaluator refuses is named
  as such. A stored-mesh audit has no record of the discarded air surfaces.
  Its header line counts the collapse's work over every mesh it levelled
  (`SdfMeshCollapse.ProcessWork`: levels run, kept and stopped early, passes
  and those of levels not kept, places priced and left out quiet, collapses
  tried and taken, the tries each test refused (shape, fold, facing, links,
  samples, lines, strays), and the samples listed and measured), which is how a change
  to the levels is costed in bake work.
- `--tier <n>` plans every group at that detail tier (`SdfMeshTier`: tier
  `n`'s cell is 1 mm times two to the `n`), held to the rungs that change each
  group's mesh. With `--cpu` the bake refines no finer than the tier's cell,
  zero being each group's finest, the geometry's own detail; without, the tier
  selects the stored mesh, since the tier is part of its geometry, and zero, the
  default, reads each group at the finest tier the store holds. `--eye <x,y,z>` plans each group at the tier one eye there demands
  (the coarsest whose cell stays under half a display pixel at the group's
  box), as a residency's bake plans it, with `--view-height <lines>` (1080 by
  default) at a 60-degree vertical field; it replaces `--tier`.
- `--field-levels` (with `--cpu`) also contours the field levels that follow
  each audited group's coarsest collapse level (`SdfMeshFieldLevels.Contour`,
  `SdfMeshPathBake.ContourLevel`): lattices of twice the previous cell, offset
  outward by half a cell, per member where its shapes ride several slots,
  coarsest first down to the first level holding more than the collapse's kept
  share of the level they follow, near-coplanar faces flattened and merged, and
  components that would flip or open an edge vanished. It measures them and
  the collapse's levels by the virtual geometry plan's
  error contract: bracketed
  upper bounds both ways with the Lipschitz lower bound beside, enclosure,
  material runs, normal runs (within the level's geometric error, the nearest
  triangle's alone printed beside), vanished parts, and the audit's open edges,
  flips and missing crossings on each level. It then judges each field level
  against the level it follows (the kept share, no defect beyond level zero's,
  every witness bracketed, an error below the group's half diagonal), with the
  normal component and without it, and prints the chain each judgement keeps,
  the coarsest nonempty totals, the refusals by reason, and the field
  evaluations (the bake's lattices, the levels' contours and the oracle apart)
  with each path's own processor work on its thread (cycles on Windows, thread
  nanoseconds on Linux, field evaluations excluded). `--field-aim lattice` aims each
  level's offset by its lattice's median slope rather than each sample's own
  (`local`, the default).

Per group it prints a `levels:` line, the triangles each level of the mesh's
collapse chain draws (its pieces' summed) with each coarser level's recorded
error, the mesh box's extent, the bytes it takes in the mesh region and, for a
mesh drawn in clusters, how many clusters and through which level they draw apart;
and the distance off the surface at vertices, triangle
centroids and edge midpoints (p50, p99, max, and how many pass a quarter cell);
the angle between each triangle's face normal, and its corners' shading normals,
and the field's gradient at its centroid, probed an eighth of the mesh's cell out
(at most a millimetre, at least what the evaluator resolves); `rough`, the angle between each smooth
vertex's shading normal and the field's gradient at the vertex measured across a
quarter cell (relief under the cell that shading shows as mottling, such as a
field whose rounding the bake's gradient taps read; past 10 degrees a vertex is
flagged); how far the field's gradient falls short of a
distance's (a loose bound such as a stretched ellipsoid's, with the shapes
that make it loose); folds, flipped triangles, slivers, open and non-manifold
edges; and the field's zero-set crossings on a sparse lattice no triangle covers
within a cell. A fold is two triangles across an edge turning past 120 degrees;
where each faces the field's gradient at its own centroid within 30 degrees, the
turn is the field's own crease (a carve's rim or a groove's lip meeting a face
steeply), counted apart as `on the field's creases` and not as a defect. Its worst clusters of flagged samples follow, each at its world
position at rest and in the creation's frame, with its extent and the
shapes whose own surfaces lie nearest. The output is a pure function of the
world, the stored meshes and the options, so a later run proves a fix.

A group with a flipped triangle, a fold, a vertex off the surface, an open or
non-manifold edge or an uncovered crossing also prints a `defects:` line, and
the report closes with `defects by group` and `defects total`. Each item is
sorted into a class by its geometry alone (`SdfMeshDefectClass`): an
`off-surface-vertex`; a `crease-sliver`, a flipped triangle or fold whose
smallest height is under a tenth of the mesh's cell (the median edge); a
`narrow-face`, one under a whole cell; a `short-tip`, an uncovered crossing; and
`other`, a taller flipped triangle or fold and every open or non-manifold edge.
The class reads the mesh, so it is an inference about which defect the geometry
shows, not a record of why the bake made it. Beside each class the line gives
what the bake's refinement did with the lattice cell holding each item
(`SdfRefinementMap`): `measured` (flagged for fine samples), `ring` (contoured
fine from interpolated coarse values beside a flagged cell), `unflagged`,
`scanned-nothing-flagged` (the scan ran and flagged no cell in the group) or
`not-scanned` (the bake never ran the scan on that lattice, whose `refinement:`
line then reads `scan asked 0`), plus `thin`,
items in a cell a sheet thinner than the cell crosses. The flags exist only with
`--cpu`, where the bake is this tool's own; a stored mesh reports `no-map`, and a
posed audit reports it too, since a posed mesh is out of the lattice's frame.

The field is read through `SdfFieldEvaluator`'s render reading
(`SdfFieldReading.Render`), which admits a non-uniform scale, every warp, fold
and relief the renderer draws, a sweep of any strand count and a path's edges;
a group holding what it cannot interpret (a regular polygon or star, a glyph, a
sampled region) reports `field refused`, and one whose evaluation faults
reports `field failed`. A static group is labelled by its
first instance and the placement and prototype it stands for, a body's group by
its slot and the creation shape the slot carries, so `--group` takes either
name. The group of segments no instance owns matches a
stored mesh only when nothing but the scene emits into the program. Exit codes:
0 every selected group reported; 1 the world failed to load, or no selected
group had a stored mesh (with how to store them); 2 a usage error.


`puck mesh identity [--build <dir>] [--backend directx|vulkan] [--against
<dir>] [--members] [--why <member-text>] [--strict]` prints the bake identity a build keys its stored meshes by
(`SdfMeshBakeIdentity`): its value, the identities of sampling, contouring,
simplification and landing, the store's entry format version
(`SdfMeshStore.EntryVersion`), the code the bake runs
(`SdfMeshBakeClosure`, its members counted by assembly) and the hashes of the
mask and bake kernels' bytecode, read from the build's assemblies and kernels
with no device. Each target's own closure policy, identity implementation and
reason chains run in an isolated collectible load context. The directory must contain the
target's inspection API, managed dependencies and complete deployed kernel set;
missing files are refused, without borrowing the CLI's application assemblies
or loading native libraries. `--build` names the World build's directory (absent,
this CLI's own); `--against <dir>` names another build and lists each code member that
changed, was added or was removed between them. It also reports which stages
can reuse their stored products. `--members` prints every member with its hash, and `--why` prints matching
members' dependency chains under that target's policy. The report names hidden
members in the bake and its stages, with their reasons and chains. `--strict`
exits 1 if either build has an unlisted hidden member. A successful report
exits 0, and a usage or inspection error exits 2. The identity is the key a
saved copy of the store is restored under.

## `puck generate schema`—world.def JSON Schema

Generates the JSON Schema for `puck.world.definition.v1` from the live C# model—
`Puck.World.WorldSchema` (`src/Puck.World.Schema/WorldSchema.cs`) walks
`WorldDefinition` over its own source-generated `WorldJsonContext` via
`System.Text.Json`'s `JsonSchemaExporter`, so `$type` unions, enum values, and
`additionalProperties: false` all come from the SAME contract the loader
enforces, never a hand-maintained copy. Descriptions come from
`Puck.World.Schema.xml`, `Puck.State.xml`, `Puck.State.Rules.xml`,
`Puck.State.Topology.xml`, `Puck.State.Generators.xml`,
`Puck.World.Authoring.xml`, and `Puck.SignedDistance.xml`, resolved property `<summary>` first, then the
declaring record's own `<param>` (most members are documented that way—a
positional record's XML doc lives on the record declaration, not the
property), then a type `<summary>` for a node with no containing property
(an array's item schema, a `$type` arm).

`views.post[].package` takes its enum and per-package `config` schema from
the engine render graph package catalog's post-process packages
(`Puck.Shaders.RenderGraphPackageCatalog.Engine`, each package's config schema
from `Puck.Shaders.ShaderConfigBinding.JsonSchema`)—one `if`/`then` arm per
package—so a row's config validates by package in an editor, and adding a
post-process package changes the schema (`--check` catches a package config
edit not regenerated).

Every array and dictionary carries `items`/`additionalProperties`, including
a converter-hidden shape the exporter cannot introspect on its own (a
`StateRowJsonConverter<TRow>`-owned row, a fixed-arity vector array, a
document-identifier list); a raw `JsonElement` slot decided by an id named
elsewhere in the document (`views.post[].config`, `probes[].config`,
`metadata.custom`) stays open but carries a `$comment` saying so. The root
carries `x-puck: {schemaVersion, generator}` (the silo root carries
its own) and `properties.schema.const` pins the exact tag a well-formed
document's own `schema` field must equal. A checked-in file names no commit,
since the commit a file was generated at can never equal the commit that first
introduces it. The schema's content identity, the persisted identity
(`IdentityKeyBuilder`) of the root and section files in the order the
generator writes them, is written beside the root as
`puck.world.definition.v1.identity` and checked like every other generated
file. Only the single-file bundle an official tree carries, which nothing
checks in, adds `x-puck.identity`, that identity, and `x-puck.commit`, the
commit the generator was built at, as provenance.

The output is SPLIT, not one file: a small root plus one file per top-level
document section (`kits.schema.json`, `screens.schema.json`, …), plus
`common.schema.json` for every subschema referenced from more than one
place—named after the CLR type it came from where that's recoverable. Every
cross-file reference is a plain relative `$ref`
(`"./schema/kits.schema.json"`, `"./common.schema.json#/$defs/WorldChannel"`),
never `$id`-based, so an editor resolves them without extra configuration.

The same run writes the dashboard portal's TypeScript types,
`src/Puck.Dashboard/src/portal/src/document/worldDefinition.generated.ts`.
`WorldSchema.ToTypeScript` emits them from the single-file bundle: one
`export type` for the root (`WorldDefinition`) and one per bundle `$defs`
entry, under its own name, with each `description` as a doc comment. `anyOf`
and `oneOf` become unions, `allOf` an intersection, `enum` and `const` literal
types, and a fixed-length array a tuple. A property is optional unless
`required` names it, and an object is open unless `additionalProperties` is
`false`. Conditions, negations and value bounds have no TypeScript form and are
left out. A keyword the emitter does not map, or a `$ref` to a missing
definition, stops the run with an error that names it, so the types never
quietly widen to `unknown`.

The same run writes the engine's model shape,
`src/Puck.World.Schema/WorldModelShape.generated.cs`: every type reachable from
`WorldDefinition` with its members, `$type` arms and element type, as the
serializer's resolver describes it. The walks that read the model without
serializing it read this table, so a process never describes a type at run
time. It also writes the name registry (`docs/world-name-registry.md`) from the same
reflected table, so one run leaves every generated product of a model edit
consistent.

Writes `docs/world-name-registry.md` from `Puck.World.WorldNameRegistry`
(`src/Puck.World.Schema/WorldNameRegistry.cs`): every document field that
carries a state, zone, rule, table, pattern, topology, generator, field, or
dynamics name, with the role it carries the name in, the JSON paths derived by
walking the same source-generated `WorldJsonContext` the loader reads through.
`WorldModuleNamespace` reads the same registry to prefix an aliased import's
names at compose time, so the table and the compose path cannot disagree.

The registry's run reports each unclassified text position, naming the member
and the annotation that classifies it. A property declares its module name kind
and spelling, takes its binding from its type, or identifies its literal or local
meaning. A text member with no `[DocumentName]` or `[DocumentText]` refuses
the whole run before anything is written, naming the member and the annotation.
A build of `Puck.World.Schema` whose model table lacks a public property fails
with `PUCKSCHEMA001`, naming `puck generate schema --bootstrap`.

```text
puck generate schema                          write the checked-in root, sections, common.schema.json,
                                     projection, silo, counters-report, release-profile and
                                     frame-graph schemas, the portal's TypeScript, the
                                     engine's model shape, and the world name registry
puck generate schema --check                  regenerate in memory and compare EVERY file against
                                     what's on disk; also catches a stale orphan section no
                                     current model produces; exit 1 on any drift
puck generate schema --bootstrap              build a private schema-only CLI from the current model,
                                     then regenerate the same checked-in artifacts
puck generate schema -h / --help              this text
```

After any edit to a document-model type, and when a rename leaves
`WorldModelShape.generated.cs` referring to a removed member, run `puck generate schema --bootstrap`. It builds the current
source with `PuckSchemaBootstrap=true`, excluding only that generated table,
into a private artifacts directory for the whole build closure
(`SchemaBootstrap.ArtifactsDirectory`, under the checkout's `obj`), which it keeps
so a later bootstrap rebuilds only what changed. The build has no wall budget:
it is stopped only when it writes nothing for ten minutes. The temporary
CLI accepts only `generate schema`; a model-table read refuses explicitly. It runs the
existing reflection generator, with `--check` forwarded when supplied. A failed build or generation keeps its run directory and logs.
The projects' own `obj` and `bin` outputs are untouched. After regeneration run `puck generate schema --check`.

Written to `src/Puck.World.Schema/Schemas/puck.world.definition.v1.schema.json` (root)
and `src/Puck.World.Schema/Schemas/schema/*.schema.json` (sections + common),
which already flow to `Puck.World`'s build output (`Assets/**` copies
`PreserveNewest`), so the schema ships beside the world documents it
describes. The same run writes the projection schema beside the root
(`puck.world.projection.v1.schema.json`), the silo document's schema
(`src/Puck.World.Silo/Assets/puck.silo.configuration.v1.schema.json`), and the
schema of the report `puck bench counters` writes
(`tests/Puck.Counters/puck.counters.report.v1.schema.json`), the schema of the
release profile `puck soak` reads
(`tests/Puck.Soak/puck.release.profile.v1.schema.json`), and the
frame-graph schema (`src/Puck.Shaders/Assets/puck.render.graph.v1.schema.json`). Running `puck generate schema` also DELETES any section file the current
model no longer produces, so the checked-in tree never carries an orphan.
A missing documentation XML file from that set still produces a schema, with no
descriptions, and this verb says so on stderr rather than failing. Exit
codes: **0** wrote or matched, **1** `--check` found drift (reported per file
—missing, orphan, or the path plus the first differing line), **2** usage
error or missing repository root.

---

## The `.puck` DSL verbs

The `.puck` authoring verbs use the parser and compiler above the
world documents. JSON stays the wire form; `.puck` is the hand-authored source
of a world package's worlds, which `puck assemble worlds` compiles beside an
engine. `.puck`
sources are formatted by [`puck format`](#puck-formatthe-one-formatter), the one
formatter for every source kind.

```text
puck compile <source.puck|document.world.json>... [--output <out.json-or-directory>] [--budget <lines> [--rule-calibration <file>]] [--measure] [--profile <n>] [--strict] [--update-assets]
puck decompile <document.json> [--output <out.puck>] [--overwrite] [--embeddings <file.embeddings.json>]
puck embed lock <path> [--check] [--provider <installed-type>] [--settings <json-file>] [--batch-size <n>]
puck embed probe <path> <text> [--space <name>] [--top <n>] [--provider <installed-type>] [--settings <json-file>]
puck embed cluster <input> --clusters <n> [--space <name>] [--epochs <n>] [--seed <n>] [--fork] [--batch-size <n>] [--peak-step <x>] [--finalization <mode>] [--slow-half-life <epochs>] [--puck-table <name>]
puck eval <source.puck> <expression>
puck symbol <source.puck> <name> [--uses] [--root <directory>] [--not <glob>...] [--json] [--quiet]
puck lint <path>... [--strict] [--json]
puck lsp
puck migrate <name> <path> [--check] [--keep]
```

`puck compile` accepts `-o` and `--out` as aliases for `--output`. With several
sources, omit the output option to write each document beside its source.
Every compile validates. Use `puck lint` to check without writing.

`eval` reads the source's top-level `let`s, functions and library imports.
It prints a standalone Puck value, including records and lists.
`puck eval worlds/gallery/gallery.puck timeButtonAt` gives the authored
point in gallery coordinates. Pass `"galleryAt(galleryFrame, timeButtonAt)"`
to read the same point in world coordinates. Diagnostics point to the authored
source or to `<expression>` for an error in the command-line expression.
Exit **0** means a value, **1** an expression that does not parse or evaluate,
and **2** a source with no scope to evaluate in: unreadable, unparsable, or
whose imports or declarations do not resolve.

`symbol` resolves an exact name in the supplied source's scope and prints where
it was declared. `--uses` adds the authored uses of that declaration across the
source, its imports and the sources that import it, including uses under other
import aliases. Use the qualified name for an aliased import. It resolves
top-level `let`s, functions and templates, plus state rows and prototypes in a composed world.
Output follows the C# queries' `path:line:col decl|ref kind name` format.
With `--uses` it searches the source's checkout by default (its directory
outside Git); `--root` and `--not` choose where importers are searched and
require `--uses`. `--json` writes one object per location and `--quiet` prints
nothing, reporting the verdict in the exit code alone. Exit **0** means a
declaration matched, **1** none matched, and **2** a source that does not parse
or resolve its imports, or a usage error. `puck declarations` and
`puck references` answer the same questions of C# code.

`lint` reports everything the editor shows for a source—the compile, the
linter's rules, the composed world's validation and the reference lint—and, for
a root a World starts, everything `compile`'s validation adds: its `test` blocks'
expectations compiled over the composed world, and every document its
references reach admitted as a running World admits it
(`WorldSemanticValidator.ValidateRuntimeReach`, the one definition both verbs
run). It writes nothing. A directory is walked as `puck search` walks it, so
build output, agent worktrees and the read-only `experimental/` tree below it
are left out, and the run then reports the library declarations no source of
the directory reads. A finding another file owns prints once, under the first
source that composes it. `--json` writes one object per finding (`path`,
`line`, `column`, `severity`, `code`, `message`) on standard output instead of
the report. Exit **0** means no finding fails, **1** an error or, with
`--strict`, a warning, and **2** a path that does not exist, is not a `.puck`
source or holds none, or a source that cannot be read; a refusal is never
hidden by findings elsewhere in the run.

`lsp` serves an editor over stdin and stdout:

- diagnostics, completion, formatting and code actions;
- hover and go-to-definition, across imports;
- signature help inside a template or function call, with the parameter the cursor fills marked and the comment above the declaration;
- workspace symbols, which search the declarations under the workspace's `worlds/` the way `puck library` does;
- find references, which reads the same declarations and uses as `symbol --uses` (`DocumentSymbolUses`), across the workspace's `worlds/` sources, using an open buffer's text in place of its file;
- inlay hints:
  - the value each computed top-level `let` in view folds to, evaluated for at most a quarter second per request;
  - the kind a state row written without one is given, read from the buffer's last published compile;
- rename, for templates, functions and lets. It edits the declaration and every use, or refuses when a use cannot be placed exactly. A state row or prototype is also named in strings no walk reads, so it is renamed by hand.

`compile` compiles exactly the source paths it is given, in the supplied order
within one process, and validates every one. A world source's every root is
composed and validated: its `test` blocks' expectations are compiled over the
composed world too, as installing each test world compiles them, so an
expectation the install would refuse is refused here, and every document its
references reach, transitively, is admitted as a running World would admit it,
so a destination that would refuse is refused here; a reached document that
`build/HeldWorlds.txt` lists, other than the root itself, is refused by the
reference that reaches it and the chain of documents from the root. A cartridge
source is validated against its forge's rules. A document is written only once
its source passed: each source gets its normal adjacent `.world.json` or
`.cartridge.json` output, or `--output`, which requires exactly one source; the
first failure stops the batch, leaving earlier successful outputs in place. A
world source has no committed document beside it, so `--output` keeps a source
tree clean. To check a source without writing anything, run `puck lint`; to lay a
worlds tree out as a bootable package, run
[`puck assemble worlds`](#puck-assemblerunnable-folders).

With `--measure` it reports elapsed time, peak process working set, managed
allocation and live managed bytes, then the five sources that charged the most
evaluation work units, each with its share of
`DocumentEvaluationBudget.WorkLimit`. The last measure line reports bytes of kept
evaluations published and the time spent encoding and writing them. The command
waits for those writes before it returns. With `--profile <n>` it reports where
that work went (`DocumentEvaluationProfile`): the `<n>` functions and templates
whose expansions charged the most, once by inclusive work (their callees'
included) and once by their own, each with its calls and its declaration's line.
A profiled compile is answered by no held compile and served no kept evaluation,
so every expansion's work is charged where it is spent, and it runs as long as a
cold compile. With `--budget <lines>` it prints each composed world's rule price
sheet, the one `world.budget.rules` reads in a running World: the tick's work
units, the worst tick in time on every device the world authors against the
rules' budget (`WorldRuleTimePricing`), each module instance's summed lines, and
the costliest `<lines>` lines, ordered by their time on the device admission
holds to the budget, with that time, their check and firing units and how each is
priced. With `--rule-calibration <file>` the sheet is priced as though every
device carried that calibration (the JSON `puck bench calibrate rules --output` writes),
which reads what admission would say before the figures are authored. A world its
work alone refuses is priced too.

No run writes one document file twice: a source whose output lands on a file an
earlier source of the run wrote, exactly or in another letter case, is refused by
name (exit 1), since a document name is unique ignoring case, in the one wording
every door refuses two files carrying one document name in
(`DocumentName.Collision`).
A world source that names no schema, declares no world, and holds only
`let`, `template` or `module`, `import` and `test` statements at its top
level, such as a module library like `skies.puck` that only declares sky
templates, emits no document: `compile` writes nothing for it, prints nothing,
and succeeds, so it never stands under the name of a world a composition beside
it declares. An import names a source or document, never its file
(`import "klondike"`; `import "klondike.puck"` is PUCK121), and resolves to its
`.puck` source or its `.world.json` document beside the importer, so no source
depends on another's compiled output. A module library hands the importer its
`let`s and templates; anything else is a document the importer composes.

Beside every world document it writes, `compile` writes that document's
[compiled world](../overview.md), `<name>.puckb`,
composed where the source sits and drawn for the `boot` instance under the CLI's
machine catalog, and prints one `Compiled world '<path>'` line. A document that
does not parse and draw as a world on its own, such as a module fragment, has no
compiled world: `compile` prints one `Module fragment '<path>' declares no world`
line and still succeeds, since a module fragment (a document with no `schema`)
imports what it lacks from its importer. A document that declares a
world and does not draw is refused, with one `No compiled world for '<path>'`
line naming why. A `.world.json` path compiles to its compiled
world alone, beside the document or at `--output` (a `.puckb` path, or a document
path it sits beside); `--update-assets` refuses one.

A source containing `world name = module(...)` declarations emits one
`<name>.world.json` per declaration; one of them may be written
`entry world name = module(...)`, the world `Puck.World --world` starts in when
it boots the source. For that source, `--output` names a
directory rather than a JSON file. A world is declared at the top level of its
source under a name written as a name or a plain string, never inside a loop or
computed, so every reader finds the worlds a source emits from its parse alone.
World names must be portable filename stems and cannot differ only by case. All declarations must compile before any output
is published. Individual replacements are atomic; an I/O failure while
publishing several files can leave earlier replacements in place.

`asset "path"` verifies bytes against the source's sibling `.assets.json` lock.
`--update-assets` explicitly refreshes the complete pin set, implies semantic
validation, and cannot be combined with `--watch`. Every relative file path a
source or a module it uses writes, `asset "…"` or plain, resolves beside the
file that writes it, and the compiled document names the file from its own
directory; a document written away from its source with `--output` names each
file from where it lands.
See file assets and world composition
for examples and the distinction between compilation pins and runtime assets.

Validation composes the document's `imports` graph **before** validating,
rooted at the source file's own directory—the same order `PuckWorldLoader` uses
at boot. Validating the uncomposed root would report every field its imports
supply as missing, so a document naming imports only validates correctly this
way.

Cartridge sources select `puck.cartridge.v1` and use `CartridgeDocuments.Validate` through the same adapter in
`compile`, `lint`, and LSP diagnostics. The language server supplies cartridge completions, including
for unsaved buffers. Forge paths map back to authored properties and rows.

World engine-schema validation runs only on a ROOT—a document declaring
`schema: "puck.world.definition.v1"` (`WorldSemanticValidator.IsRootDocument`). A World fragment is a MODULE some
other, unknown root supplies fields for, and validating it as a world would
report those fields as missing; validating a module is therefore a no-op,
and `puck lint` applies the identical test, so the two verbs never contradict
each other on the same file. `puck lint`'s separate symbol-resolution pass
(`Puck.World.Transpiler.Validation.PuckLinter.LintReferences`) composes any
document naming `imports` to resolve names those supply, but
reports an unresolved name only for a root—see
[the transpiler README](../../src/Puck.World.Transpiler/README.md#reference-resolution-lint).

Every verb that validates or composes a world document—`compile`, `lint`, and
`assemble`—registers the shipped screen-machine engines
(`gaming-brick`, `advanced-gaming-brick`, `tune-instrument`) and installs
`Puck.World.Schema`'s vocabulary hooks through the CLI's one installer,
`Puck.Cli.CliWorldVocabulary.EnsureInstalled`—which composes the same
[extensions](extensions.md) (`HumbleGamingBrickExtension`,
`AdvancedGamingBrickExtension`) into a `WorldMachineCatalog` the way the game
does at boot, so a document naming a shipped `screens[]` engine validates
identically here and there.

`decompile` writes the source compile reads the document from, beside it, when
`--output` is omitted: `<name>.world.json` and `<name>.cartridge.json` as
`<name>.puck`, any other `<stem>.json` as `<stem>.puck`; an existing file is
replaced only with `--overwrite`. Its exit
codes are **0** written and **2** a document it cannot read, decompile or write.
An import path
inside the document resolves relative to the `.puck` file, so a round trip must
write the `.puck` next to the JSON it came from. Pass `--embeddings <file.embeddings.json>`
to decompile vector cell arrays back into their original authored text literals when present
in the lock.

`decompile` imports one hand-written document that no source authors. A rule scope's
joined names ([generated names](dsl.md#generated-names)) print back as `rules` scopes;
any other generated name, which a `ground`, a `test`, a composition's `border` or
`door`, or an aliased module instance writes, is refused by that name, since those
constructs are written in source and never printed back from a document, so the verb
never writes a source the compiler refuses.

The source composes to the document it came from: a list or object the document holds
empty prints as `rows []` or the like, because composition replaces a list that is
present and keeps the layers beneath one that is absent, and a member held `null`
prints as `null`: a bare `null` holds nothing in every member, a name or key member
included, so a row or key actually named null is written `$"null"`. A number prints in the spelling the document holds it in (`0.0` stays
`0.0`), and a member a construct defaults (a transfer's `insertFirst: false`) is left
to the construct's default, which composes to the same definition. The world-document round-trip law
(`WorldDecompileRoundTripLawTests`) holds every JSON world document in the repository,
and every empty list and object and every `null` member the generated schema declares,
to this.

`embed` resolves all authored `embed(...)` text expressions and vector table literals in a
`.puck` file or directory into committed `.embeddings.json` lock files. Pass `--check` in CI to verify
that all locked vectors are present and fresh without network calls. Use `puck embed probe <path> <text>`
to query a locked world's vector tables and rank matching keys by cosine similarity. Generating a missing
vector selects an installed `WorldExtensionEmbeddingProviderType` with `--provider`; when exactly one is
installed it is selected by default. `--settings` supplies its JSON settings object; model, revision and
dimensions come from the authored space. Provider-specific endpoint, authentication and request options
belong in that object. Install `Puck.World.Embeddings` for `embedding.fixture`, or `Puck.World.Azure` for
`embedding.azure-openai`, as described under [extensions](extensions.md). A check or an already locked
query requires no embedding provider.

`migrate` applies one registered rewrite—a `PuckMigration`, written against
`Puck.Transpiler.Rewriting.PuckSyntaxRewriter`—to every `.puck` source under a
directory, chosen by the walk `puck search` uses (never build output, another
agent's worktree, or the read-only `experimental/` tree below the directory), or
to one named file, and prints each result through the same printer
`puck format` uses. Every comment comes back as its author wrote it, and the run
enforces that: the comments of each migrated source, in reading order, must
equal the comments it started with, unless the migration declares
`ReshapesComments`. Blank-line runs and the compile-time layer rest on the same
printer `puck format` is gated on, and are not separately checked by the run. The run is
all-or-nothing: every source is parsed,
rewritten, and printed before anything is written, and each source the run would
change is compiled before and after, its two documents compared with the members
the migration declares excluded. A source the migration leaves alone is neither
compiled nor written. A difference outside those members, an undeclared comment
change, a source that does not parse, one whose migrated text does not parse
back, one that does not compile, or one that would change but cannot be opened
for writing refuses the whole run and writes nothing. `--check` reports what
would change and writes nothing. An
unknown name lists the registered migrations; the registry is empty between
reshapes, because a migration lands with the reshape it serves and is deleted
once it has run.

Each source is written by staging its rewrite in a uniquely named sibling temporary,
flushing it to disk and publishing it through `AtomicFile`, so an interrupted run leaves every source
either as it was or fully migrated—never truncated, which matters because a
source that does not parse would refuse every later run. The one thing that is
not atomic is the *set* of files: if a move fails after earlier moves have
succeeded, those destinations stay migrated and the refusal names each of them.
The common causes of that failure—a read-only file, a lock, a permission—are
refused at plan time instead, before anything is staged.

A migration whose rewrite of one source changes what another compiles to (a
library's templates expanded in documents) is proven across the run instead:
every source is compiled first, every rewrite is spliced into its author's text
and written, every source that compiled is compiled again against the others'
rewrites and held to the migration's own verdict, and every source is restored
when one fails, unless `--keep` asks for the rewritten sources to stay so the
failures can be read and finished by hand.

Exit codes: **0** success, **1** diagnostics at or above the failing severity
(`--strict` promotes warnings; `migrate --check` uses it for work outstanding),
**2** usage error, unreadable input, or a refused `migrate` run.

---

## `puck format`—the one formatter

`puck format` formats every source kind Puck owns to its one canonical form: a
`.puck` source through the DSL printer, and a C# source through the rewriters for
the conventions `.editorconfig` cannot express, each file parsed and written
once.

```text
puck format [<paths=.>...] [--check] [--allow-unchecked] [--configuration <name=Release>]
            [--only attr-order,member-spacing,member-order,null-pattern,string-merge,
                    paren-clarity,init-order,trailing-comma,decl-spacing,literal-var,
                    named-args,puck]
puck format --file-list <json-array-of-paths> [--check] [--allow-unchecked] [--configuration <name>] [--only <passes>]
```

`<paths>` are one or more directories, files, or wildcard globs, resolved against the working
directory. The walk takes every `.cs` and `.puck` file under them that the shared
`FileWalk` admits (git's view of the tree, so nothing ignored), skips the
quarantined `experimental` trees, and skips any subtree carrying a `.noformat`
marker file (such as spelling-equivalence fixtures that must keep alternate
spellings intact). Generated C# (`*.g.cs`, `*.generated.cs`, or a source
whose first five lines carry an `<auto-generated` header) is never formatted,
whether the walk, a `--file-list` or `puck pull-request format` names it.

`--file-list` takes the path of a JSON file holding an array of paths, and both
the file and its entries resolve against the working directory. It replaces
`<paths>`: naming both is a usage error. Every phase, SDK whitespace formatting
included, is limited to the listed paths, and an empty array selects nothing.
A missing path, a path that is neither `.cs` nor `.puck`, parent traversal, and
a symbolic link are errors. The full owning project still supplies semantic
context. A root is formatted as the selection of every source under it, so both
forms route files the same way.

`--check` is the one dry mode. It writes nothing and exits 1 on any drift, on a
C# rewrite that would introduce syntax errors, and on a pass that is not a fixed
point (running the pipeline twice differs from running it once). Phase 0 runs as
`--verify-no-changes`, so nothing on disk moves. Without `--check` the run
writes, so run `--check` first on a tree nobody has swept.

`--configuration` names the build the two semantic C# passes resolve symbols
against. Passing one that has not been built skips every project rather than
binding against another configuration's output, reports each skipped project as
not checked by name, marks the summary incomplete, and exits 1 unless
`--allow-unchecked` is passed.

`--allow-unchecked` allows skipped (not checked) projects or ungrouped files in
semantic passes without failing the run; they are still named and the summary
still marks the run incomplete. Drift under `--check`, syntax errors, and
unparseable sources still fail.

### `.puck` sources

The `puck` pass parses each `.puck` source and prints it back through
`PuckPrinter`, the printer the language server's formatting request also uses,
so the editor and the command line write identical text. A source has one
layout: `PuckPrinter.IndentWidth` (2) spaces a level, each block body on its own
lines, and each array or object keeping the line breaks its author gave it. A
line that would pass `PuckPrinter.LineWidth` (120) columns breaks: a call's
arguments, an array's elements and an object's properties take a line each (a
list of scalars fills its lines instead), an operator or conditional chain
breaks after its operators, and a gate after `and` or `or`. A string, a comment
and a cell key never break. There is no width, indentation or tab option, and the language server ignores an
editor's `tabSize` and `insertSpaces`. Every comment, blank-line run, numeric
base, raw fence, and bare-or-quoted name survives; see
[the printer's description](../../src/Puck.World.Transpiler/README.md#editor-tooling) for what it keeps. A source that
does not parse is refused by name, left alone, and fails the run with exit 2 in
every mode. So is a source whose print would not parse back to the same document (PUCK141, a printer defect): the
printer reparses every print that differs from its source and compares the two trees, comments and layout aside, so
`--check` never reports, and a write never makes, a rewrite that changes what the source means. `FormatProjectionLawTests` holds every tracked `.puck` source to
what this pass prints and proves formatting never moves the document a source
compiles to.

`--only puck` formats the `.puck` sources alone; C# sources are formatted, phase
0 included, only when the selection names a C# pass.

### C# sources

A file-based app (`#!` or `#:` directives) uses a disposable, built SDK project;
its original directives survive and its operational body is never run. A source
outside every project directory, such as `tests/Shared/*.cs`, needs no project
for whitespace and the syntactic passes; the semantic passes format it in the
compilation of a project that compiles it, looked for among the run's projects
and the projects one directory below its nearest ancestor that has any. One no
project compiles also uses a disposable project; an MSBuild task source under
`build/` (`build/PuckBuildTasks.cs`) compiles there against the SDK's own
MSBuild Framework, Utilities.Core and Tasks.Core assemblies, with no implicit
usings or repository analyzers, as `build/PuckBuildTasks.targets` compiles it. A disposable
project that does not build skips its one
source, named, and the rest of the run still reports. A semantic phase that
cannot analyze an owning project fails rather than reporting unchecked source as
clean.

The semantic passes evaluate the project closures in one MSBuild process per
SDK context. Each process uses one node and serial reference queries, including
the SDK's nested project queries, while retaining its shared reference graph
cache. Pooled and individual evaluations have a two-minute deadline: expiry
stops the owned process tree and refuses the evaluation, without retrying each
project from the stalled batch. They parse and compile each project once for
both `null-pattern` and `named-args`.
Each compilation carries the project's own assembly name, so a member another
project exposes through `InternalsVisibleTo` binds as the build binds it.

**Phase 0 always runs first** for C# sources, in every mode:
`dotnet format whitespace --folder` over exactly the selected files,
establishing the `.editorconfig` baseline the custom passes layer onto. Folder
mode loads and restores no project, so the selection alone decides what it
reaches, and a compile item a project links in from outside the root, such as
`build/OpensGpuDeviceAttribute.cs`, is never touched. It defines no preprocessor
symbols, so code under `#if SYMBOL` is left as written. Without `--check` it
**rewrites any whitespace drift in the root**, which on an unswept root is the
whitespace sweep for that root; the tree-wide sweep is deliberately its own,
separately-landed change.

The files travel as `--include` arguments relative to the root, in as few
invocations as a command line holds; each invocation carries at most
24,576 characters of paths, well inside Windows' 32,767-character limit. A
response file cannot lift that limit, because the SDK host expands it onto the
formatter process's own command line. A path that matches no file matches
nothing without saying so. Every invocation runs, and the phase reports the
worst of them.

A bare `format` runs every pass, in this order; `--only` narrows a run to the
passes it names.

| Pass | Rewrite |
|---|---|
| `attr-order` | one attribute per list/line, alphabetized. |
| `member-spacing` | blank-line grouping between type members; a field's kind is its storage class (const / static readonly / static / readonly / mutable), and initializer-coupled fields/properties share one kind, so each storage class and the coupled block is one blank-line-delimited unit. |
| `member-order` | a const block or uncoupled property block (same kind + scope) sorted by name; non-const fields and initializer-coupled properties are never reordered, and layout-sensitive/attributed, partial, or directive-bearing types stay as written. |
| `null-pattern` | compiler-resolved `== null` / `!= null` → `is null` / `is not null`; pointer, dynamic/error-bound, and user-defined equality comparisons stay unchanged. |
| `string-merge` | Joins adjacent plain string literals (`"a" + "b"` → `"ab"`) when no comment separates them. Interpolations stay intact because C# can convert an entire sum of interpolations to a handler. |
| `paren-clarity` | explicit precedence parens (`((0 == a) \|\| (0 == b))`), casts included (`((uint)sets.Length)`—bare only under checked/unchecked and as a ternary branch). |
| `init-order` | object-initializer members alphabetized when every right-hand value is syntactically reorder-safe. Setter invocation order still changes; use only where those setters are order-independent (auto-properties and fields satisfy that boundary). |
| `trailing-comma` | trailing comma on a multi-line initializer's last element; a `{ key, value }` element initializer, which admits none, is left as written. |
| `decl-spacing` | one blank line between a local-declaration run and the next statement. |
| `literal-var` | `uint x = 0;` → `var x = 0U;` for suffix-bearing primitives. |
| `named-args` | call arguments named and, where order permits, alphabetized (semantic). |
| `puck` | every `.puck` source parsed and printed back (see above). |

Required braces are `.editorconfig`'s job (`IDE0011`, `csharp_prefer_braces`),
applied by `dotnet format style`.

Exit code is the worst of the phases: **0** clean or written, **1** drift under
`--check`, a skipped rewrite, or unchecked semantic inputs without
`--allow-unchecked`, **2** a usage error, a missing root, an unreadable or
unparseable source, or a tool failure.

### Safety

- **The write guard is unconditional.** A syntactically invalid input file is
  declined, and output from valid input must remain syntactically valid. The
  file is reported as corrupt and the run fails loudly—never written, not
  even in a plain rewrite run. This is a syntax guard, not a substitute for the
  compiler and tests after semantic normalizers.
- **Custom rewrites preserve source newline trivia.** Ordinary whitespace policy
  belongs to phase 0. The disk writer does not normalize the complete file text,
  because doing so would change newline characters inside verbatim or raw string
  literals. A break a pass SYNTHESIZES is a bare line feed, taken from the one
  declaration `RewriteShaping.EndOfLine`, matching what `.editorconfig` and
  `.gitattributes` already pin for the whole tree. Phase 0 runs first in every
  invocation, so a rewriter never inserts into a file it has not already
  normalized.
- **Annotated code is left alone.** The four reordering passes (`attr-order`,
  `member-order`, `init-order`, `named-args`) reassign trivia by *slot*, so a
  reorder would leave a comment—or an `#if`—describing whichever element
  moved under it. The syntax-only write guard cannot see that: the rewrite still
  parses. All four therefore decline a construct carrying a comment or a
  preprocessor directive in **any slot they touch**, separators, operators and
  delimiters included—a comment written after a comma belongs to the comma, not
  to either neighbour, and a slot-preserving reorder would strand it.
- **Declaration and attribute order is observable metadata.** `attr-order` and
  `member-order` deliberately establish source order. Code that consumes
  reflection order, default JSON property order, sequential struct layout, or
  byte-exact metadata must use explicit ordering/layout contracts or leave the
  relevant reorderer off.
- **Semantic rewrites read the compiler, not the syntax.** `null-pattern`
  declines pointer, dynamic/error-bound, and overloaded-equality comparisons, and
  unresolved comparisons stay unchanged; `named-args` reads parameter names off
  the resolved method. Both bind through the project closure described below.
- **A rewrite never moves a call to another overload.** Naming arguments makes
  overloads applicable that the written positions excluded, and alphabetizing
  them can do the same. `named-args` therefore re-binds the named, reordered
  call before emitting it and drops the rewrite unless it still resolves to the
  same method. A call whose arguments or receiver do not resolve reports
  candidates rather than a chosen method, and candidates are never named from.
- **Naming and ordering are separate decisions.** `named-args` keeps the written
  order in expression trees (including query lambdas) and for parameters with
  `InterpolatedStringHandlerArgument` or `DynamicallyAccessedMembers`. A handler
  needs its inputs before its interpolation. Expression trees require names in
  parameter order. Trim analysis also depends on argument positions.
  Calls with declarations, throws, nested calls, mutations, indexers, construction,
  awaits, or property getters in their arguments get names in place so that later
  arguments can depend on earlier ones. `init-order`
  has no semantic model: it applies the syntactic value guard but cannot inspect
  setter bodies, so initializer setters must be order-independent.
- **The semantic passes need the project built, in the configuration they are
  asked for.** They bind against the reference set the build itself hands the
  compiler, which MSBuild reports per project as
  `@(ReferencePathWithRefAssemblies)`: the framework reference pack, the
  restore's package assemblies, and each project reference's own reference
  assembly under its `obj/<configuration>/`. The same evaluation names the
  project's own output, whose presence is the evidence that the configuration
  was built—`obj/` alone is not, because a restore or design-time evaluation
  populates it.
  It also reports the project's `Compile` items, so a source linked in from
  outside the project directory—`build/RepositoryPaths.cs`,
  `build/OpensGpuDeviceAttribute.cs`—joins the compilation and the calls that
  touch its types bind. Alongside the closure the passes read the generated
  global-usings file and any emitted generator output from that configuration's
  `obj/`.

  The build task also compiles shared helpers against classic framework
  facades. Its `PuckBuildTaskInputs` target supplies the formatter with the
  same source files and references that MSBuild passes to Csc. That binding
  takes precedence over a project linking the same helper, even when both
  appear in the selection.

  A project is reported as **not checked**, by name, in every mode — marking
  the summary incomplete and exiting 1 unless `--allow-unchecked` is passed —
  when the requested configuration has no output, when an assembly the closure
  names is not on disk, or when MSBuild cannot evaluate the project. Build it
  in that configuration and run again. A file whose directory chain holds no
  `.csproj` and that no project compiles is likewise reported as not checked
  rather than counted as clean.

  One MSBuild evaluation per project per run supplies both passes, and it builds
  nothing (`BuildProjectReferences=false`). One gap stays open and is counted
  rather than guessed around: an assembly MSBuild itself cannot resolve is
  dropped from the closure rather than reported as missing. Its types resolve to
  nothing, the calls that touch them stay positional, and the run reports how
  many.

---

## `puck pull-request`—automatic PR formatting

The two halves of the formatting bot, run by CI rather than by hand.

```text
puck pull-request format <base-sha> <head-sha> --output <empty-output-directory>
puck pull-request submit-format --run-id <workflow-run-id>
```

`pull-request format` requires a clean tracked checkout at `<head-sha>`. It
selects the C# and `.puck` sources the pull request adds, modifies, or renames,
excluding generated and quarantined code, formats them with the default passes
exactly as `puck format` would, formats again under `--check` to prove
convergence, and writes `files.json`, `format.json`, and `format.patch` to the
output directory. It always binds the semantic passes against `Release`, the
configuration its workflow builds. It never commits or pushes. The
[CI formatting workflow](../../docs/contributing.md)
compiles that result before its separate trusted `pull-request submit-format`
step can append a bot commit; that step reads the artifact as data, takes the
formatting run from `--run-id`, and takes GitHub's own values and the workflow's
token from the environment.

---

## `puck analysis`—what keeps code questions quick

`puck references`, `puck anatomy` and `puck declarations` ask one thing,
`CodeQueries.AskAsync`, which any other caller can ask too. It sends the question
to a process that keeps this checkout's projects compiled. The first question
starts that process, and nothing needs it: when there is none, or it dies, falls
silent or cannot be reached, the same code answers in the asking process and
says so. `--in-process` on each verb does not look for it.

```text
puck analysis status    its process, what it has answered, the memory it holds
puck analysis stop      end it; the next question starts another
```

**What an answer describes.** Every question lists the tree before and after, so
files from two states never mix, and reads and hashes any file that changed,
moved commits, or was written within the racy-clean window (reusing previously
read bytes on the same commit when size and write time are unchanged outside
that window). While git rewrites the tree, the question waits. Standard error names what was covered:

```text
references: 161 projects, source state 3f9a1c2b4d5e on 5050c4df3f.
```

Equal state names mean the same files with the same bytes; the commit is the one
checked out, and the state holds the edits since. A project that did not load is
named, and the answer is refused unless `--allow-partial` accepts it, in which
case it says `only 160 of 161 projects, incomplete`. `CodeAnalysisLawTests` holds
an analysis that followed the tree through edits to the answers of one that never
saw it.

**How projects are read.** One MSBuild run evaluates them up to the compiler call
and keeps each command line, with the digests of the files it came from, in
`puck-analysis` under the worktree's own git directory, which goes when the
worktree does. Later questions, with or without the process, read again only the
projects a change can reach: a project file or its restore output reaches that
project, a file added or removed reaches the projects whose directory or
wildcards cover it, and a shared `.props` or `.targets` file reaches all of them.
The run writes its own files to `obj/puck-analysis` in each project, so it neither
waits for a build nor disturbs one. It needs the tree restored, not built.
Source generators run here too, one that a project here builds compiled from the
same state first, so generated code never comes from an older build. What they
made is kept beside the command lines, and one runs again only when its
project's own files or a declaration it can see in another project changed.

**The process** serves one checkout for one build of the CLI. It keeps no file of
the checkout open and takes no lock. When there is room, after an answer it
compiles projects under `src` on a quarter of the processors, yielding immediately
when a question arrives and stopping once private memory reaches three-quarters
of the idle budget. Queries still cover the entire solution, including tests.
The idle budget is a quarter of available memory plus the process's own private
bytes, added before division. When private memory exceeds that budget after an
answer, the process schedules a background collection. It drops the entire
Roslyn workspace and keeps project facts and generator results when private
memory stays above budget, the host signals pressure or two minutes pass
without a question. It ends after fifteen minutes without a question, after one
on a machine short of memory, when the checkout is gone, and when a service of
another build takes its place. `puck analysis status` reports managed memory
after the last idle collection, GC commit at the last collection and current
and peak process private memory. Answering a question can temporarily take more
than the idle budget.

**A sandboxed session** asks the running process when it can reach the pipe.
On Windows the pipe admits app containers to connect. Before answering, the
process checks that the session has the same Windows user and, for a confined
session, can read the fresh value in this worktree's Git service record.
Confined clients can also be served for `declarations` when every requested path
resolves within the checkout root; paths outside the checkout fall back to
reading locally. Reading projects runs what their files say, so the service
never does that for a session with fewer rights than its own. Such a session
then reads them itself if its sandbox allows, and otherwise says which command
to run outside the sandbox. A sandboxed session starts no process, and no
session believes one that has fewer rights than itself. A denied pipe and a
missing process are reported separately by `puck analysis status`. A denied file
names the path immediately. If the fallback cannot read it, repeat the original
command from the same directory outside the sandbox.

## `puck anatomy`—type anatomy

Describes what a type holds, which members use it whole, and which of its state
works together, as the compiler resolves it, so a type split across many files is
measured as one. Name types by simple name or `Outer.Nested`; `--output <file>`
writes every type as JSON, one per line, with groups and every piece of state for
the types holding at least `--detail` of them.

```text
puck anatomy <type>...                 describe the named types
puck anatomy --output types.json       write every type, one JSON record per line
puck anatomy --project <csproj>        read one project instead of everything under src
```

Each file is read once, whether several projects compile it or one reaches it
through a directory link. A name the compiler cannot settle on one member (a
method group in `nameof`, a call no overload fits) counts for the type that
declares every candidate, or for nothing, and the number of such names is
reported. `var` names no type.

Exit codes: **0** every named type was found, **1** one was not, **2** a usage
error, a path given for a name, or projects that did not load (unless
`--allow-partial`).

## `puck references`—semantic symbol queries

Asks the compiler what each name means across the
[projects it reads](#puck-analysiswhat-keeps-code-questions-quick), so the
answer survives extension methods, `using` aliases, overload resolution, generic
instantiation and name collisions—the five places a text search is wrong.

```text
puck references <name>   references to a source symbol, solution-wide
  --relation <r>      what each matched declaration reports (default ref):
                      ref       its references, solution-wide
                      decl      the declaration alone (with --metadata, a referenced assembly's too)
                      impl      implementations of an interface or interface member
                      override  overrides of a virtual/abstract member
                      derived   derived types
  --containing <frag> keep declarations whose display string contains frag
  --contains          treat <name> as a substring, not an exact simple name
  --ignore-case       case-insensitive name match
  --kind <k,k>        type, member, namespace, or class, struct, record, interface,
                      enum, delegate, ctor, method, property, field, event
                      (default: type,member)
  --solution <path>   default: the nearest .slnx walking up from the cwd
  --project <path>    load one project instead
  --configuration <c> build configuration (default Release)
  --metadata          also match declarations from referenced assemblies
  --no-doc            drop locations inside documentation trivia
  --strict            keep only locations whose group definition IS the queried symbol
  --allow-partial     report anyway after a workspace load failure
  --json / --quiet / -h
```

Records only on stdout, `path:line:col` first so a line parses like a `search`
hit:

```text
src/Puck.Abstractions/Memory/AllocatorExtensions.cs:14:24 decl method Puck…AllocatorExtensions.Alloc(Puck…IAllocator, nint)
src/Puck.Vulkan/Apis/VulkanNativeCommandBufferRecordingApi.cs:347:35 ref method Puck…AllocatorExtensions.Alloc(Puck…IAllocator, nint)
```

Each matched declaration prints its `decl` lines, then the lines of the
`--relation` (`ref`, `impl`, `override` or `derived`); the kind column and
`--kind` share one vocabulary with `puck declarations`, so a query moves between
the tiers unchanged. Records are grouped by resolved definition (display string,
then documentation comment id) and sorted by position within a group, so two
runs over an unchanged tree are byte-identical. A source file that several
projects compile declares one thing in each, and they are reported as one. A
place in generated code reads `<project>/obj/generated/<generator>/<name>`, where no
file is. Exit codes:
**0** a declaration matched, **1** none did, **2** a usage error, a path given
for a name, or projects that did not load.

A name that matches nothing says so, names up to three declared names near it,
and says when the name is declared but `--kind` or `--containing` left it out. A
path is refused at once with the command that takes it. `--quiet` prints only
refusals.

The declaration search runs at the widest symbol filter and applies `--kind`
afterwards, and it matches an exact name with the same walk `--contains` uses,
so an exact query answers a subset of the substring one and a narrower `--kind`
only removes records. Each project's entry point is asked for directly, because
the declaration index that backs the search is built from what the files spell
and does not carry the `Program` type a top-level-statements file gets.

Four behaviors decide whether a result means what it looks like:

- **The symbol on a `ref` line is the resolved definition**, not the query.
  `new T(…)` reports under `T`'s constructor and an interface-dispatched call
  reports under the interface, so `--strict` on a type hides every construction
  site.
- **`<see cref="…"/>` targets are ordinary references.** Pass `--no-doc` for
  dead-code work; a symbol whose only inbound references are doc crefs is not
  pinned.
- **Only what the project system compiles is visible.** Files removed from
  compilation (`<Compile Remove="…" />`) and files in no project
  cannot be seen; `puck search` and `puck declarations` see them.
- **A project that does not load is fatal.** An answer without it says "no
  references" just as a true zero does, so it is refused unless
  `--allow-partial` is passed. The commonest cause is a tree that is not
  restored (a fresh worktree); the refusal says so, and the remedy is
  `dotnet restore` at the tree's root, never `--allow-partial`.

An analyzer whose file does not exist and that no project here builds contributes
nothing to any compilation. It is left out and named once on standard error.

---

## `puck declarations`—declaration inventory

The syntax tier: parse each file and report what it declares. No build, no
restore, no project system—so it covers files no project compiles. It shares
[the checkout's analysis process](#puck-analysiswhat-keeps-code-questions-quick),
which reads what a file declares once for its bytes.

```text
puck declarations [path ...]   declaration inventory, parse-only (default path: cwd)
  --glob <glob> / --not <glob>   include/exclude globs, the same matcher search uses
  --kind <k,k>       type, member, or class, struct, record, interface, enum,
                     delegate, ctor, method, property, field, event (default: type)
  --name <name>      declared simple name is exactly name
  --contains         treat --name as a substring of the declared name
  --ignore-case      case-insensitive --name match
  --base <frag>      base list contains frag (types only)
  --attribute <frag> an attribute name contains frag
  --members          list members inside each type (implied by a member --kind)
  --json / --quiet / -h
```

`--name`, `--contains`, `--ignore-case` and `--kind` take what `puck references`
takes (only `references` takes `namespace`), so a query moves between the tiers
unchanged; documentation `cref` uses are references, which `puck references`
reports. Output is `path:line:col decl <kind> <qualified name>[ : <base list>]`,
sorted by path then position. One record is always one line: base lists and
parameter lists written across source lines are rendered from their tokens
alone, so comments between them are dropped and two tokens the source separated
are separated by one space. `--base` filters that same rendered form. Both record forms report
the kind `record`, and an extension block, which names nothing, is reported as
its members' enclosing static class rather than as a declaration of its own.
Same exit codes as `references`, and a path that names nothing is a usage error
rather than a silent empty answer. `--base` is the cheap implementers query when
a build is unwanted; it matches base-list text, so it cannot see an
implementation inherited through a base class.

`declarations` shares its walk, glob matcher and skip list with `search`—both
refuse `artifacts` and agent worktrees under `.claude/worktrees`, so a paired
sweep covers one tree—and its parse with `scan`.

---

## `puck locks`—restore lock files

Every project in `Puck.slnx` restores with a lock file (`packages.lock.json`
beside the project), and every restore is locked: `Directory.Build.props` sets
`RestoreLockedMode` unless a command sets it, locally as in CI. A locked restore
never rewrites a lock file, so a package or project reference change fails the
build that made it with NU1004, naming the project, rather than rewriting the
lock file silently and failing CI's `dotnet restore Puck.slnx --locked-mode`
later. Package versions float (`[11.*, )`), so locking also makes taking a newer
package an explicit step.

```sh
puck locks            # re-record the lock files a reference change drifted
puck locks --update   # also re-evaluate every floating version
puck locks --check    # report drift by project; write nothing
```

- `puck locks` restores the solution with `-p:RestoreLockedMode=false
  --force-evaluate`, the one way to restore unlocked, so every lock file lists
  exactly the current project closure (a project entry a removed reference left
  behind is pruned). The fresh evaluation also resolves every floating range to
  the newest package, so the verb then takes each package back to the version
  its lock file pinned (`LockPins.Hold`), wherever the project still asks for
  the package in the same role and range, and a locked restore judges the
  result. A new reference that needs a newer package than a pin makes that
  restore refuse; the lock files then stand as the restore wrote them, and the
  verb names each package that advanced. The verb names each lock file it wrote
  or created.
- `--update` skips the pin step: every project takes the newest packages its
  floating ranges admit. This is the dependency update; review the rewritten
  lock files like any other change.
- `--check` runs `dotnet restore Puck.slnx --locked-mode --force` and reports
  each project whose lock file no longer matches it, with NuGet's reason, and
  each project that has no lock file. `--force` skips NuGet's no-op shortcut,
  which otherwise trusts a project whose own inputs are unchanged and never
  reads a lock file edited or merged on its own. A locked restore writes no
  lock file except a first one for a project that has none; the check removes
  that one again and reports the project. The check costs about what a no-op
  restore of the solution does.
  [`puck gate`](#puck-gatethe-change-scoped-gate) runs it as its first step,
  before anything builds.

Commit the rewritten lock files with the reference change that moved them.
`--check` and `--update` together are refused. Exit codes: 0 every lock file
matches its project (or was recorded); 1 drift was found or the restore failed;
2 refused.

---

## `puck deps`—update external dependencies

Every external dependency the repository pins moves through one verb, which the
weekly workflow runs. One rule holds in every ecosystem: a dependency moves to the newest stable version its
declared range admits, and `--major` also moves the range's major bound. What a
range or pin kept back is reported as held, never moved silently.

```sh
puck deps update                  # move everything inside its declared ranges
puck deps update --check          # compute it all, write nothing, exit 1 if anything would move
puck deps update --major          # also move major bounds
puck deps update --only npm --only actions --output report.md
puck deps submit --output report.md   # branch, commit, pull request (CI only)
```

| Ecosystem (`--only`) | What moves | Held |
|---|---|---|
| `nuget` | Every project's floating ranges, through [`puck locks`](#puck-locksrestore-lock-files)' update (`LockFiles.Record`): lock files list the current project closure and a locked restore judges the result. A plain `Version="1.2.3"` and a file-based app's `#:package Id@Version` (no lock file) move to the newest stable version of their major. File-based app moves must restore, with failed batches retried one move at a time. | A bounded range (`[1.*,2.0)`) whose bound excludes a newer stable package; `--major` rewrites its bound. An exact pin (`[5.12.0]`) is a deliberate hold and is only reported; edit its project to move it. A file-based app move that fails restore is held. |
| `npm` | Every `package-lock.json`'s `package.json` files, workspaces and `overrides` included. `^`, `~` and exact versions move to the newest stable version they admit (the `latest` tag when the range admits it, as npm picks), keeping their spelling; the lock file follows through `npm update --package-lock-only`. `node_modules` is untouched; `npm ci` installs the result. A spec that is not a plain version (a tarball URL) is left alone. | A `^0.x` range admits no new minor, nor any range a newer major. |
| `sdk` | `global.json`'s SDK pin to the newest stable SDK of its major (Microsoft's release index; any feature band), its MSBuild SDK packages, and every Dockerfile's `dotnet/sdk` image tag to match the pin. | A stable SDK of a newer major: the target framework moves by hand. |
| `tools` | The .NET tools of `.config/dotnet-tools.json`, from the NuGet feed. | A tool of a newer major. |
| `actions` | Every `uses: owner/repo@<sha> # vX.Y.Z` pin of the workflows and composite actions: the newest stable `vX.Y.Z` tag of the action's repository (`git ls-remote --tags`, no token) replaces the SHA and the comment together. A floating major tag is never a pin. | An action of a newer major. |

`--check` runs every step against the checkout and then puts every file back, so
its report is exactly what a real run would write (the NuGet restore included);
it exits 1 when anything would move. A run that fails leaves the tree as it
found it. `--output` writes the report as Markdown, the body of the pull
request.

`puck deps submit` is the CI half: it commits the tracked changes as the
Actions bot to the branch `deps/update` (`--branch`), force-pushes it, opens its
pull request or refreshes the open one, and dispatches the formatting check and
the shared validation graph for it, since a push made with the workflow's own
token starts no workflow. The branch belongs to the verb: every run rebuilds it
from the default branch, so at most one dependency pull request is open. With no
change in the tree it changes nothing. It needs `GH_TOKEN` and the `GITHUB_*`
variables of a workflow run. [CI](../contributing.md)
owns the schedule and its permissions.

Exit codes: 0 done (or `--check` found nothing to move); 1 `--check` found a
move; 2 refused or failed.

---


## `puck generate browser-parity`—test baselines

A committed test baseline is recorded by its `puck generate` product and only compared by its test. Every run of an owning test
writes the fresh copy of each record it compares against to `records/<artifact>` beside its assembly
(`TestRecords` in `tests/Shared`), never to the checkout. The product builds the test project in Release, clears that
directory, runs the owning tests, and promotes the records over the committed files; `--check` writes nothing and
exits 1 naming each committed file that differs. A failing compare does not stop a recording, since a stale
baseline is what a recording replaces; a run that does not write its records, or a build that fails, exits 2.

| Artifact | Committed files | Owning tests |
|---|---|---|
| `browser-parity` | `tests/Puck.World.Browser.Tests/Fixtures/browser-parity/expected.json` | `BrowserParityRecordingTests` |

The `state` baseline and its tests, and the tictactoe state hashes `browser-parity`
also recorded, are quarantined with the worlds they need, under `experimental/tests`;
`browser-parity` stays live over its fixture document alone, the file the WebAssembly
harness (`engine-wasm.test.cjs`) also reads.

```text
puck generate <artifact>           build, run, and promote the fresh records over the committed files
puck generate <artifact> --check   build, run, and exit 1 on any committed file that differs
```

An artifact whose `Runs` is above one runs its tests that many times, in separate processes, and refuses when the
runs wrote different records.

## `puck generate packages`—published NuGet package report

Enumerates every csproj under `src/` declaring `<IsPackable>true</IsPackable>`
(see `build/Packaging.targets`) by the `<PackageId>` `dotnet pack` reads, and
writes the list, in ordinal order, into the GENERATED section of
`docs/site/index.html`, its `<p class="libs">` paragraph, delimited by a comment
pair:

```html
<!-- GENERATED: puck generate packages -->
...
<!-- /GENERATED -->
```

```text
puck generate packages            regenerate the section; the rest of the page is untouched
puck generate packages --check    regenerate it in memory and compare; write nothing, exit 1 on drift
```

The gate runs `puck generate packages --check`. Exit codes: **0** wrote or matched,
**1** `--check` found drift, **2** a refusal (no repository root, no page or no
section).

---
## `puck generate wasm-stdlib`—WASM standard library sources

Regenerates every GENERATED Rust source registered in
`Puck.Scripting.WasmStdlibSources.All`—the maintained set of generated sources
that make up the WASM standard library, not a single one-off port. The
registry holds files under `wasm/puck-stdlib/src`. Two give the WASM addon
guest a self-contained, bit-exact copy of `FixedQ4816`'s seven algorithm-pinned
functions (`atan2`, `sin`/`cos`, `exp2`, `log2`, `pow`, `smoothstep`): `fixed_generated.rs`
(the ported functions plus their interval tables and polynomial coefficients)
and `fixed_vectors.rs` (known-answer vectors, computed by calling the real
`FixedQ4816` at generation time). The third, `abi_generated.rs`, mirrors the
addon ABI's names and values from the live host types.

```text
puck generate wasm-stdlib           regenerate every registered generated Rust source
puck generate wasm-stdlib --check   compare each with the file on disk and its staged copy; write nothing
  -h / --help   this text
```

This verb is a thin wrapper: it writes whatever
`Puck.Scripting.WasmStdlibSources.All` lists, never generation logic of its own
—every table, coefficient and vector is read from the live `FixedQ4816` type by
`Puck.Maths.FixedQ4816RustPort`, one of the registry's contributors. **Adding a
future artifact is a one-line addition to that registry**—this verb never
changes. Every `Emit` delegate is **byte-idempotent**: an unchanged host must
produce byte-identical output on every run. `--check` regenerates each file in
memory and compares it with the file on disk, then with the staged copy, through
the same helper every generator uses (`CliGeneratedFile`), and exits 1 naming
each file that is missing, stale or unstaged. A stale port is a determinism risk
for WASM guests, so the `ledgers` job of `verify.yml` runs it on every change.
Never hand-edit a generated file; regenerate it with this verb and commit the result.

Takes no arguments and no `<root>`: each registered path (e.g. `wasm/puck-stdlib/src`) names a repository convention rather than
something a caller supplies, so it is anchored at the repository root instead
of the working directory. Exit codes: **0** wrote every file, **2** usage error,
repository root not found, or a destination directory missing.

---

## `puck worktrees`—the repository's worktrees

`puck worktrees` reads the repository's worktrees and changes nothing. Both
subcommands measure against one integration branch, `--base`: a local branch or
a remote-tracking one (`origin/main`), named exactly, a local branch winning
over a remote-tracking one of the same name. It defaults to the branch the main
checkout holds, from whichever worktree the verb runs in. A tag, a bare commit,
a revision expression or a path names no branch and is refused (exit 2).

### `puck worktrees status`—one line per worktree

`puck worktrees status` is the lead's roster: one line per worktree (the main
checkout first, then by name), read in a few seconds however large the
worktrees are. It walks no build output or source tree: it asks git for each
worktree's state with read-only calls and stats the git index, the HEAD log, the
changed files and the worktree's `.claude/scratch/` entries (top level only). It
changes nothing, the lease queue included.

```text
active  <name>  <branch>  ahead <n> files <n> commit <age> "<subject>" write <age> lease gpu:queued#<ticket>(<turn>/<lanes>,ahead <n>)
```

- `ahead` counts commits on the worktree's HEAD that `--base` lacks; `files`
  counts paths with a staged or unstaged change.
- `commit` is the last commit's age and subject.
- `write` is the age of the newest write among the git index, the git log of
  `HEAD`, the changed files and the scratch entries.
- `lease` lists the `gpu`, `heavy` and `build` leases the worktree holds
  (`gpu:holding`) or waits for (`gpu:queued#5(2/3,ahead 4)`: ticket 5, its
  lane's turn 2 of 3 in the round, four admissions before it). A holder or
  waiter belongs to the worktree whose path it recorded as its checkout,
  whatever its holder name; one whose CLI recorded no checkout is matched by its
  lane name against the worktree name, the branch, or the branch's last segment.
  A holder counts only while a process holds the lease's guard lock.
- The first column is `main`, `active`, `missing` (a registered worktree whose
  directory is gone), or `STALL`: a worktree other than the main checkout that
  has written nothing for `--stall` minutes (default 30) while it neither holds
  a lease nor waits for one.

`--json` writes one JSON object per worktree instead: the row's members with
`base`, `now`, `stallMinutes` and each age in seconds; it does not combine with
`--watch`. `--watch <minutes>` polls every `--interval` seconds (default 30) for
that long (0 until cancelled), prints one summary line, then one line per
change: a worktree stalling or resuming, a lease use changing, a worktree
appearing or leaving. Run it as the lead's one background monitor. Exit 0; 2
for a bad option or `--base`, or a directory that is no git worktree.

### `puck worktrees landed`—what is safe to remove

`puck worktrees landed` helps a lead review accumulated local branches and
worktrees before removing them. It never deletes, prunes, fetches, pushes, or
writes refs, objects, configuration, or indexes, and it never contacts a remote.
Removal remains a human or lead act.

It prints a table: a header, one row per local branch (a checked-out branch
carries its worktree; a branch checked out in several worktrees has a row per
worktree) and one per detached worktree, sorted ordinally by branch name, or by
the full forward-slashed worktree path for a detached tree, then by worktree
path; then one `error:` line per inventory error and a summary line, `<n> of <m>
removable against <base>.` The columns are `REMOVABLE`, `BRANCH`, `LANDED`,
`UNLANDED`, `DIRTY` (`<modified>+<untracked>`), `AGE` (whole days), `WORKTREE`
and `BLOCKERS`.

`--json` writes one JSON object per row instead, then one per error (`base` and
`error`). A row's object holds `base`, `branch` (null for a detached
worktree), `worktree`, `head`, `landed`, `unlanded`, `dirty`, `lastCommit`,
`ageDays`, `upstream`, `locked`, `prunable`, `unreadable`, `removable` and
`blockers`, in that order.

The `landed` field checks the worktree or branch `head` in this order:

- `ancestor`: the head is an ancestor of the base.
- `patch-equivalent`: `git cherry <base> <head>` contains no `+` commits and
  `<base>..<head>` contains no merge commits;
  individual commits have equivalent patches on the base.
  Cherry omits merges, so it cannot establish that merge-resolution work lands.
- `squash-equivalent`: the stable patch id of `git diff <merge-base> <head>`
  matches the patch id of one commit on `<merge-base>..<base>`. This recognizes
  a branch whose multiple commits land together as one squash commit.
- `no`: none of those checks establishes that the work has landed.

`unlanded` counts the `+` commits from cherry, including for a squash-equivalent
branch. `dirty` contains `modified` (tracked, staged, or conflicted paths) and
`untracked` file counts; a rename counts once. It is null without a worktree
or when status is unreadable. `lastCommit` is the head's committer date with
its offset, and `ageDays` counts complete elapsed days, clamped to zero for a
future commit. `upstream` contains the locally recorded `name` and `track`
strings, or null when none is configured. No fetch refreshes those values.

`locked` and `prunable` contain Git's reasons when present, including an empty
string for a flag without a reason. Missing directories and Git read failures
remain listed with an `unreadable` reason. Unknown history values are null
and `landed` is `no`. Inventory warnings or a failed worktree inventory are
errors and block removal of every branch because its checkout status is unknown.

`removable` is true only for landed, clean, readable entries that are unlocked
and protect neither the main worktree nor its branch nor the integration branch,
which for a remote-tracking base is its local counterpart: `origin/main`
protects `main`, while a lane that only tracks `origin/main` is not protected.
The counterpart comes from locally configured fetch mappings, including custom
destinations and remote names containing slashes. A symbolic remote ref uses its
target's mapping. Missing or ambiguous counterpart mappings are errors and block
every removal because the integration branch's local name is unknown.
`blockers` uses these stable spellings, in this order when applicable:
`unlanded`, `dirty`, `locked`, `main-worktree`, `integration-branch`,
`main-worktree-branch`, `unreadable`. A prunable flag alone does not grant removal.

Git reads run with `--no-lazy-fetch` where git accepts it (2.44 and later), so a
partial clone never fetches a missing object during a report. An older git has no
way to forbid that fetch. With such a git, the report still reads a repository
that has no promisor remote, since nothing there can be fetched lazily, but it
refuses a partial clone (`extensions.partialClone` or a `remote.<name>.promisor`
setting).

Exit **0** means the report is produced, even with no removable entries or with
unreadable worktrees. A `--base` that names no local or remote-tracking branch,
failure to read the local branch inventory, or a partial clone under a git
without `--no-lazy-fetch` exits **2** with a reason on stderr.

## `puck generate branding`—maintained assets

`puck generate branding` reads `branding/manifest.json`, hashes every canonical file
(no hash is recorded) and checks each required source reference, then synchronizes every non-deferred copy.
The command preflights every source, destination, duplicate output, and wiring
entry before it writes, and refuses rooted, escaping, or reparse-point paths.
A copy the manifest marks `deferred` still has its destination path checked
but is never written; no copy in the manifest carries that mark.

```text
puck generate branding             synchronize canonical assets into their consumers
puck generate branding --check     check each copy against its canonical file, and wiring, without writing
```

Exit codes are **0** for a successful synchronization or matching check, **1**
for a manifest, copy, or wiring problem, and **2** when no repository root
can be found. The authoritative asset map and variant rationale live in
[`branding/README.md`](../../branding/README.md).

## Documentation

- [Engine manual](../README.md)
- [Development](../contributing.md)
- [API reference](../api/index.md)

## puck lease—shared machine work

Run `puck lease gpu [--holder <lane>] [--lane <lane>] [--wait <seconds>] [--exclusive] -- <executable> <arguments...>`, or replace `gpu` with `heavy` (which takes `--exclusive` too) for a heavy suite or `build` for a World build (the one the World build store takes itself). `--holder` defaults to `--lane` or the checkout directory name (`CliLease.LaneOf`). Options precede `--`, which the command must follow: a token that reaches the command before `--` (a mistyped option, or a missing separator) is refused at parse time, before any queue wait. The executable is the first one the caller's `PATH` names, as the calling shell would choose it (`CommandPath`), never one Windows finds sooner in its system directory, and a name `PATH` does not hold is refused before the queue. It receives the remaining argument vector without shell expansion, so a batch file is refused an argument `cmd.exe` would parse again. The child keeps the caller's output streams and exit code. A refused acquisition exits 2; cancellation exits 130 and kills the child tree before releasing the lease.

The GPU lease is shared with other admitted device holders unless `--exclusive` (a timing leg) keeps it to itself; the same disk, CPU and device admission applies to every holder. Full CPU-heavy suites still take the heavy lease too. A verb that starts a device World takes this same lease through its World launch, nesting under a `puck lease gpu` it runs beneath.

The main checkout, found through Git's common directory, owns `.claude/leases/<name>/holder` for all its worktrees. The holder records the holder name, UTC acquisition time, process ID and process start ticks on four lines, and the lane on a fifth only when it is not the holder's first word; it is replaced whole, so a reader never sees it half written. The checkout the holder works in is recorded beside it, in `<name>/checkout`, and a ticket's in `<name>.checkouts/<ticket>`, each with its owner's process ID and start ticks, so a file a crashed holder or waiter left is never read for the next one. A persistent sibling `<name>.guard` file is held exclusively for the command's lifetime; it is not removed, because replacing the locked file would let competing processes lock different files. The holder directory is removed on exit, including child failure and Ctrl+C. `--wait` bounds the acquisition: by default `CliLease.DefaultWait` (two hours), the wait every heavy verb takes (`HeavyLease.WaitOption`), and `--wait 0` refuses at once when the lease is taken. Waiting uses the CLI clock.

The `build` lease takes one holder. The `gpu` and `heavy` leases take up to `LeaseFiles.SharedSlots` holders at once each, one per slot directory (`heavy`, then `heavy.2`, `heavy.3` and on; `gpu`, `gpu.2` and on), each with its own guard, holder and sidecars; the queue and rotation stay the lease's, shared by every slot, so lanes rotate through one queue however many holders run. How many run is host admission's decision (below): a start is granted a free slot when the disk has room, the CPU has room beside another heavy hold and, for a device start, the GPU's video memory is not full. `puck lease heavy --exclusive` and `puck lease gpu --exclusive` wait until no slot is held, take the first, and keep every other slot empty while they run; a quiet window drains every slot the same way. A hold taken without an admission (a raw `CliLease` acquisition) is exclusive too, since nothing measured whether a second would fit. Each holder records a hold sidecar beside it, `<slot>/hold` (its process ID and start ticks, whether host admission granted it, whether its work opens a device, and whether it is exclusive), read only for the holder it names. `CliLease.AdmittedHolds` lists those of the gpu and heavy slots for every other process's host admission, and `puck lease list` prints every holder of a lease, with `, exclusive` on an exclusive gpu or heavy one.

Admission rotates between lanes and is first come, first served within a lane. A lane is the first word of `--holder` (`example-lane timing run` is lane `example-lane`), or the value of `--lane` when given; `puck_world_start` passes its `lane` argument the same way and names the checkout's directory when it gets neither `holder` nor `lane`. Every acquisition, even `--wait 0`, takes a ticket in the sibling `<name>.queue` directory: a file named by a zero-padded sequence (the highest present plus one, claimed with an exclusive create) holding the same metadata lines as a holder. Each time a lane takes the lease, the sibling `<name>.rotation` directory records it as the most recently served (one file per lane, holding a serial one above every other lane's). The guard goes to the oldest live ticket of the lane served least recently. A lane that has never held the lease takes the serial of the lane served most recently as it first queues (the same file, created whole and never over a serial a holder wrote), so a new lane ranks behind every lane served longer ago and behind a lane served at the same point whose ticket is older, never ahead of a lane that was already waiting. A lane with three queued runs gets one turn per round while other lanes wait. With lane A queued three times ahead of lanes B and C, once each, runs are admitted A1, B1, C1, A2, A3. A holder that exits and immediately acquires again queues behind every other lane already waiting, and a newcomer cannot overtake a lane that has waited, because a newcomer's lane is served after theirs. The wait message names the holder, how many tickets are ahead in this order, and the lane's turn among the queued lanes (`lane a is 2 of 3 in the round`). A ticket is removed when its waiter acquires, times out or is cancelled. A ticket whose process has exited (or whose PID was reused) is deleted by the next waiter that looks, and a ticket whose metadata never became readable is deleted once ten seconds old, so a power trip leaves nothing that blocks admission. The queue lives beside the lease, so a child lease under an ancestor holder queues in `<name>.child.queue`.

Heavy suites in `gate` and `affected` use this same lease through admission
and execution, and so does every verb that bakes, audits or traces in its own
process rather than in a World it starts (`mesh audit`, `creation preview`,
`bench scene`), every `assemble` subcommand (`assemble browser`, which `official
build` without `--engine` runs, among them), and `nuget pack` without
`--no-build`: each takes it through `WorldAdmission.HoldHeavy`
(`HeavyLease.Hold`) before its work, so a heavy verb admits itself and is never
wrapped in `puck lease heavy` by hand. A run that reads every group (`bench
scene`, or `mesh audit` with no `--group` or `--prototype`) takes the lease
right after its arguments are read, before it loads the document, whose
compiled form alone holds over a gigabyte. A filtered run takes it once the
world is composed and planned; `creation preview` always names one prototype and
takes it the same way. The verb waits with the wait lines above for at most
its `--wait` seconds (`CliLease.DefaultWait`, two hours, by default; `--wait 0`
refuses at once), and is refused with exit 2 and the reason on one line. Two
such verbs started together share the machine by the admission below: beside a
running heavy hold, the second waits while the CPU is at capacity. Admission
changes when the verb's work starts, never what it prints on stdout. A verb invoked inside a process that already holds the
heavy lease through `HeavyLease` reuses that hold. `puck lease heavy` remains
for a command that is not a `puck` verb (a `dotnet build`, a `dotnet test`
suite) and for an `--exclusive` timing leg. When a live ancestor already holds it, verified process ancestry
and start ticks admit a child lease, `<name>.child`, beside that holder's
directory, never inside it, so the parent's release cannot delete a
descendant's ticket or hold. Sibling suites compete for that child lease, so an
enclosing lease neither deadlocks its own work nor permits its children to
overlap. Wait messages name the holder.

`CliLease.TryAcquire` is the one grant door, entered only under the lease
root's `admission.guard`, a lock each waiter holds for one pass (it waits up to
thirty seconds for another waiter's pass, so even `--wait 0` is decided on the
lease itself). On every pass it decides the acquisition's route afresh:
**nested** when the lease's guard is held now and its holder's process ID and
start ticks name an ancestor of the waiter (holder metadata without its guard
proves nothing; the start ticks are `ProcessInspection.StartTicks`, read from
`/proc/<pid>/stat` on Linux, because `Process.StartTime` there is the wall clock
less the uptime and differs between two processes reading the same start, so a
child never matched its parent's holder file), **quiet** for a measurement reservation and the resources it
drains, and **root** otherwise. It moves the waiter's ticket into that route's
queue, then grants: a root acquisition never while a quiet reservation is
queued or held, a nested or quiet one whatever quiet holds, because a current
holder's process tree always finishes. A descendant that queued under its
parent's lease and finds the parent gone queues for the lease itself.

The first line of `.claude/leases/protocol` records the highest
`CliLease.Protocol` any CLI that queued there speaks. Two further lines
identify the build revision and checkout that recorded it. A fourth names a
published build that speaks it, which the PATH launcher uses to build a cache
miss. Every pass checks the record under
`admission.guard`. A CLI that speaks a higher protocol raises it and fills in
missing provenance on old single-line records. A published CLI names itself
when it raises the protocol or the named build no longer exists.
A CLI that speaks a lower protocol refuses (exit 2), naming both
protocols and where to run `puck` when known, withdraws its ticket and grants nothing, instead of
queuing beside CLIs that read the lease files differently, and `puck lease list`
prints a `protocol:` line first while the mismatch lasts. The protocol is raised
in any change to what the lease root's files mean (holders, tickets and their
sidecars, rotation, the quiet reservation, the child layout, the gpu and heavy slots and
the hold each records, the idle marks)
or to how host admission classifies the processes it waits on.

Every lease acquisition nests this way, whichever lease it takes: a heavy suite
in `gate` and `affected`, a multi-world `puck test`, the World build store's
`build` lease, `puck sweep`'s windowed `gpu` lease, and the `gpu` lease of a
windowed World the MCP server starts all pass the ancestor recognizer
(`ProcessInspection.IsAncestor`), so a command run under `puck lease <name>`
that takes the same lease waits on a sibling, never on itself. A heavy verb
beneath an ancestor that holds a different lease (a `puck lease gpu`, or the
`gpu` lease a World started by the MCP server's `puck_world_start` holds in the
server's process) takes a root `heavy` slot: no ancestor holds that lease, so
it queues like any other holder, while its admission reading leaves the
ancestor's `gpu` hold out (an ancestor's hold of either lease is the waiting
process's own work), so the gpu hold is not counted against it
twice. It cannot wait on its ancestor's lease. It does wait, bounded by its
`--wait`, while a `puck lease quiet` window is queued, and that window drains the
same `gpu` lease its ancestor holds, so the pair resolves only when the verb's
wait ends.

`puck lease heavy` and `puck lease gpu` also pass the host admission before they hold their lease
and before the command runs, the one `gate`, `affected` and the MCP server's World start wait on
(the thresholds [`puck lease load`](#puck-lease-loadthe-load-admission-judges) reads): free disk
over the pressure threshold, and, for `gpu`, room on the GPU: while another device process or another
process's device hold is working (an idle one gives its place back), dedicated video memory in use
must be under `HostLoadThresholds.DeviceFullPercent` (95%) of capacity. On Windows `HostGpuMeter`
reads `\GPU Adapter Memory(*)\Dedicated Usage` in bytes, combines physical GPUs with the same
adapter LUID and compares the busiest adapter's usage with the largest capacity recorded by the
display drivers. [Windows counts shared surfaces in each process that uses them](https://devblogs.microsoft.com/directx/gpus-in-the-task-manager/),
so adding process counters would count those surfaces repeatedly. Without a valid adapter reading
or capacity, including on Linux, a second device start waits for the holder. A lone start never
waits for device memory. A `heavy` start beside another process's running heavy hold also waits while the CPU
is at or over the capacity threshold (`no CPU headroom: cpu=95% with 1 other heavy holder(s) running ...`);
a lone one runs under any CPU load, which only slows it. Another process's hold counts from the grant, before any
start in it appears, and goes idle as a start does. The process's own holds and its ancestors' are left out, so a
verb under `puck lease heavy` does not wait on its parent. The wait is bounded by what `--wait` has left, so
`--wait 0` refuses at once (exit 2, ticket withdrawn) when the machine has no headroom; wait lines go to standard
error (`gate: waiting for host capacity before lease heavy <holder> (at most N minutes): no disk headroom:
freeDisk=4.0GB (admission needs at least 10.0GB).`) and a heartbeat repeats them while it lasts. The final
refusal names the last blocker even before a heartbeat is due. Memory is not among the blockers: no start is held
back or refused for free memory, the commit limit or a learned peak. `lease build` and `lease quiet` take no admission of their own: a World build
holds its own limits, and a quiet window settles on the same readings.

Every `Puck.World` process the CLI starts goes through one launch, `WorldLaunch` (`Puck.Cli.Harness`): `puck test` for each worker process and canary leg, `sweep` (its budget stands still while it waits), `motion`, `counters`, `soak`, `docs citations`, `verbs`, `bench startup` and the MCP adapter's `puck_world_start` (whose `measure` start holds the quiet reservation and so takes no lease of its own, `WorldLaunchRequest.Reserved`). It resolves the build (with Vulkan SPIR-V when a World that opens a device boots on Vulkan or on a backend its document picks), parses `--backend` through the World's own spelling (`WorldBackendTokens`), builds the shared arguments (`--devices none`, the backend, state directory and exit backstop), and admits the start. A headless World takes no GPU lease; heavy workers take `heavy`, and device Worlds take `gpu`, through `LeasedAdmission` and `CliLease`'s single grant door. A ticket waiting for headroom is marked under its queue's `.blocked` sibling directory and skipped by grants. It retains its sequence and its lane's service history. After a preflight that holds no resource, the grant door takes the resource guard and judges a fresh reading with a zero wait. If headroom changed, it releases the guard and parks the same ticket again; only a successful grant serves the lane. Among eligible tickets, the oldest ticket of the least recently served lane wins. Both the resource guard and `admission.guard` are free during the capacity wait.

`WorldWorkHold` shares an execution hold among live Worlds of the same resource, holder and lane, including parallel test workers. Each joining start waits for headroom on its own readings without giving up a sibling's hold. A start beneath an already executing lease (this process holding it for another lane, or an ancestor, including an outer `puck lease`) waits like any other: only the grant made under a lease's own guard is a single reading. A start's own bound (`puck_world_start`'s `timeoutMs`) spans the lease queue and the headroom wait. Device admission also needs room on the GPU (above), apart from the waiting process's own Worlds. A start that has gone idle stops holding other work back: one that used under `HostIdleness.BusyCpuSeconds` of CPU over a
`HostIdleness.Plateau` (a hung test run) is not running the work it holds the machine for. The observer that sees the window
pass marks the start idle for the whole machine (`StartIdleness`, a file named by process id and start ticks under
`start-idle` in the lease root, holding the idle-since time and the kind), any observer that sees the start use CPU
again removes the mark, a device start no longer waits for an idle device process to give up the GPU, and a heavy suite no
longer waits for the idle run to exit. The ordinary host samplers feed this one observer (`HostIdleness.Session`), including
during a benchmark; no separate admission or sampling service runs. Admission
never stops or times out the process; its owner decides that. `puck lease list` and `puck lease load` name it
(`idle since`).
A start inside a process that already stands (a World booted by `WorldAdmission.WaitInProcess`, which `bench` and `determinism` use, or a serving test worker's next batch) passes the same admission before it boots. The wait is the same bounded, heartbeat-printing one, and a start the bound refuses fails with `HostAdmissionRefusedException`, which a verb reports as it reports any process that would not start. Every World joins a job the operating system ends with the CLI on Windows, so a killed verb leaves no World running.

### `puck lease list` / `puck lease status`—who holds what and who waits

Run `puck lease list` or `puck lease status` to inspect the shared lease directory. It prunes unlocked
holder metadata for every resource under that resource's exclusive guard; a live
guard is never removed, and the persistent guard file stays in place. The OS
releases a dead process's lock, so the next waiter acquires it without waiting
for metadata cleanup or a stale-age threshold. For each of `build`, `gpu` and `heavy` it prints one line, `idle` or `held by <holder> (lane <lane>) for <time> from <checkout>`, followed by the queued count. If cleanup is refused or a holder releases during inspection, it can still label leftover metadata `stale: no process holds its lock`; that metadata cannot block acquisition. Under it, one line per live waiter in rotation order (parked tickets retain that position but grants skip them until headroom returns): its holder, lane, checkout, how long it has waited, its lane's turn among the queued lanes, and how many admissions come before it. The verb takes no ticket, deletes no dead ticket, and writes no rotation serial, so it can run at any time beside any lease (it reads through `CliLease.Inspect`, the reader `puck worktrees status` uses). A lease a holder's descendants hold as a child of it (`<name>.child`) is not shown. The lead reads it for lease pressure.

```text
build: idle
gpu: held by <lane-a> timing run (lane <lane-a>) for <time>; 2 queued
  1. <lane-b> gpu (lane <lane-b>) waiting <time>; lane 1 of 2 in the round, 0 ahead
  2. <lane-a> retime (lane <lane-a>) waiting <time>; lane 2 of 2 in the round, 1 ahead
heavy: idle
idle start: HeavySuite PID <pid> has used no CPU for <time>; admission no longer waits for it to give up the device or the heavy lease
```

The last line appears for each tracked start (a heavy test run or a World) that has used no CPU for a plateau
(`StartIdleness`); it is how a hung test run shows, and the verb reads the marks without removing any.

`puck lease list --json` writes one JSON object per lease instead: `lease`,
`holder`, `lane`, `checkout`, `since`, `alive`, its `queue` in admission order
(each waiter's `holder`, `lane`, `checkout`, `since`, `ahead`, `position` and
`lanes`, plus `admissionBlocked` for a parked ticket), and the `recordedProtocol` and `protocol`.
An idle start follows as its own object: `idleStart` (its kind), `processId` and `since`.

### `puck lease load`—the load admission judges

`puck lease load` reads the machine the way every admission on it judges it, so
an agent can see why a lease or a World start waits. It prints lines, each
carrying the CPU figure, free memory, free disk on the working directory's
drive and the number of MSBuild nodes left running for reuse:

```text
GPU idle cpu=<percent> freeRAM=<GB> freeDisk=<GB> reuseNodes=<count>
GPU busy (<process> <pid>) cpu=<percent> freeRAM=<GB> freeDisk=<GB> reuseNodes=<count>
PRESSURE <reason> cpu=<percent> freeRAM=<GB> freeDisk=<GB> reuseNodes=<count>
CAPACITY cpu=<percent> freeRAM=<GB> freeDisk=<GB> reuseNodes=<count>
```

`--json` writes one JSON object per reading that prints a line instead: `at`,
`cpuPercent` (the window's mean), `freeRamGb`, `freeDiskGb`, `starts` (each live start's
`id`, `kind`, `cpuSeconds` and `idleSince`), `reuseNodes`, `gpuHolder`, `deviceTotalGb`,
`deviceUsedGb`, `heavyTestHolder`, `admission`, `thresholds` (`capacityCpuPercent`,
`pressureDiskGb` and `deviceFullPercent`) and `provenance`; a figure the platform did
not report is `null`. The device figures are sampled even when idle. `GPU busy` means another
holder is working. Another device start can still run while measured usage is below the threshold.
Text readings add a `start` line for each live start after each
transition: its kind, PID and CPU time, and the time it went idle when it has. Free
RAM is informational. The capacity lines judge CPU and disk pressure. Device admission separately
checks GPU ownership and dedicated memory.

- `GPU busy` or `GPU idle` appears at the first reading and on every change
  after. GPU work is the World (`Puck.World` or `Puck.World.dll`) when its
  arguments open a device, or a test host for an assembly in
  `HostProcesses.DeviceTestAssemblies`, whose
  device laws open the GPU, when its arguments can select a `Gpu`-trait test.
  A CLI verb is never GPU work itself: the World it starts holds the device,
  under the GPU lease its World launch takes. `puck lease load --help` prints the
  device-law list as the code holds it.
  A run carrying affected's CPU selection, `--filter-not-trait Category=Gpu`,
  opens no device whatever else it filters, so it counts no GPU work; a run
  with no such exclusion, or one reading a response file (`@file`), counts.
  Builds, restores, MSBuild nodes, compilers and
  shells never count, whatever project they name, and the verb never counts
  itself. The classifier uses the running executable or managed entry assembly;
  a `dotnet run` wrapper does not count; its World child counts once it starts.
  Canary `--list` and `--plan`, `bench compare`, and help count no GPU work.
- `PRESSURE` appears when free disk falls under the pressure threshold, and
  again when the reasons change.
- Otherwise `CAPACITY` appears when the CPU mean falls under the capacity
  threshold, and `LOADED` when that ends without pressure. Both wait for a full
  CPU window. `PRESSURE` wins over `CAPACITY` within one reading.
- Each line marks a transition: while a state holds, `--watch` prints nothing
  more, so a watcher sees each change once.

The thresholds are the machine's own (`HostLoadThresholds.ThisMachine`), the
ones `puck gate` and `puck affected` admit their heavy steps by, `puck lease heavy`
and `puck lease gpu` their commands, and the MCP server's `puck_world_start` its World
(a windowed World as a device step, a headless one as an ordinary step), through one
admission (`HostAdmission`). The verb takes no thresholds of its own, so a reading
says what admission would say; its help and `--json` name them. They scale with the
machine's logical processors (`HostLoadThresholds.For`). Memory gates no start: neither
free memory nor the commit limit is judged, because the operating system grows its commit
limit with the page file and a World's own memory account (`Puck.Hosting.Jobs.MemoryAccount`)
paces the memory it uses. Free memory (Windows `ullAvailPhys`, the sum of the standby,
free and zero lists; Linux `MemAvailable`) is printed as a reading. Capacity needs idle
logical processors for the work being admitted: three, but never fewer than 40% of them
nor more than half. Free disk below 10GB is pressure on every machine, because a build
writes the same outputs whatever the machine's size. A hypothetical machine with six
logical processors therefore has capacity with CPU below 50%. A start waits without an
exclusive resource hold; leased starts retain their ticket while waiting, then are
granted on a fresh, nonwaiting reading under the lease. `reuseNodes` counts MSBuild nodes
a build or restore left running because it ran without `-nodeReuse:false`.

Without `--watch` the verb takes one reading over one second, judges that
reading's own CPU figure, and exits. With `--watch` it reads every
`--interval` seconds (default 10) until cancelled, judges the CPU mean over the
last `--window` readings (default 6), and prints a line only on a transition,
so its output works as an event stream for a monitor. The readings are cheap
operating-system queries: kernel CPU time, the memory status, the process list
and each process's command line on Windows, and `/proc` on Linux. The verb
starts no process and is never itself heavy or GPU work.

A `NaN` CPU reading cannot produce `CAPACITY`; a failed CPU reading
stays in the mean until it leaves the window.
An unreadable process command line cannot identify a managed entry assembly or
CLI verb; a recognizable World apphost still counts by name. Test hosts run
under `dotnet`, never their apphost, so a device-test run is recognized only
from its command line.

Exit codes: 0 done, 2 refused (an interval or window below 1), 130 cancelled.

### `puck lease quiet`—a settle window

Run `puck lease quiet [--holder <lane>] [--lane <lane>] [--wait <seconds>] [--settle <seconds>] -- <executable> <arguments...>` to reserve a priority measurement window. Once a quiet ticket is queued, **no root grant is issued**: only the reservation's own drains and acquisitions nested under a live holder (any holder, the quiet owner included) are granted, so a holder's own descendants still finish. `CliLease.TryAcquire` is the single grant door; its short `admission.guard` lock also serializes ticket registration, closing the check/grant race. Current holders finish without being stopped; later root grants wait and say they are waiting for the measurement window. Ordinary work keeps its lane rotation.

The reservation drains and holds `heavy`, `build` and `gpu`, then samples the same readings [`puck lease load`](#puck-lease-loadthe-load-admission-judges) prints until the machine stays idle for `--settle` seconds (default 30; zero explicitly skips settling). Idle means no GPU work, no other heavy test run and host capacity. `--wait` bounds acquisition in total, including a current holder that does not finish, by default `CliLease.QuietWait` (ten minutes, short because a queued reservation holds every other lane's new grants back); the settling bound is `--wait` plus `--settle`, starting after the sampler
collects its initial CPU window. Thus `--wait` bounds only the extra wait for
load to clear; the required idle settle always gets its full time, including
with `--wait 0`. The foreign load over that idle settle is the machine's background (the desktop, a game client, the agent session), which no lease drains: it is recorded beside the reservation as its baseline (`quiet/baseline`, keyed to the holder's process like every sidecar and gone with the reservation), and every timing taken beneath the reservation is judged by the load above it ([reading provenance](#reading-provenance)). A refusal releases the reservation and all partial holdings. The command's descendants can take serialized nested leases for sweeps, Worlds and builds. Every exit releases resources in reverse before releasing the reservation. Child failure preserves its exit code; cancellation kills the child tree and exits 130. Processes outside the lease protocol remain visible to the idle sampler; quiet never suspends or kills them.

The exclusive guard handle proves ownership; holder metadata is diagnostic. Once the admitted waiter owns the guard, it replaces leftover metadata, including missing or malformed data and an alive adapter PID left when a Windows reader delayed cleanup after a World exited. Disposal always releases the guard even when directory deletion is delayed. Metadata readers permit deletion, and an unreadable queue ticket counts as occupied until it can be read or disappears. A live guard never expires. Never unlink its file or remove an active holder manually. The sandbox must allow writes to the shared lease directory; a refusal to write is an infrastructure error, never permission to run without the lease.

## `puck setup`—preparing a checkout

Run `puck setup` once in each checkout or worktree. It creates `.agents/skills`
pointing at that checkout's `.claude/skills`, so OpenAI Codex discovers the
skills Claude Code and Antigravity read: a junction on Windows, made through the
file system's own reparse-point call rather than a shell, and a directory
symbolic link elsewhere. Only the link is ignored; the `.agents/` JSON
configurations remain tracked. It also sets the repository's local
`core.hooksPath` to `.githooks`, so the tracked hooks run: they refuse a direct
push to `main`, a force push and `Co-Authored-By` trailers. Git keeps the setting
in the repository's configuration, which every worktree shares, and each worktree
resolves the relative path against itself. The commit hook uses native
`node.exe` on PATH on Windows and `/bin/sh` with `grep` on Linux. Git refuses
every commit while that hook cannot start, so setup runs it once and says what
it needs. The push hook checks the messages of the commits the remote does not
have yet, which covers a commit made with `--no-verify`.

It also [enrolls](world-folder-trust.md#enrolled-checkouts) the repository for
your user account, so any Puck engine you run may build the Rust guests of its
worktrees and load the extensions installed in them. An engine built in a
checkout trusts that checkout without this. `--withdraw` takes the enrolment back
and does nothing else.

Repeated runs leave a correct link and setting alone. `--check` inspects all three
and runs the commit hook, without writing. An ordinary file or directory at `.agents/skills`, a link aimed
elsewhere, a local `core.hooksPath` naming another directory, or a checkout with
no `.claude/skills` or `.githooks` is refused without replacement. A commit hook
that cannot run is refused too. The verb never
edits home configuration, global git configuration or hook trust. Exit 0 means
all are set up, exit 1 means `--check` found one missing or wrong, and exit 2
means setting up was refused or git could not be asked.

## `puck agents`—coding-agent CLIs and runs

`puck agents` inspects the coding-agent CLIs available on the machine and drives
multi-turn runs of them—Claude Code (`claude`, alias `claude-code`), Codex
(`codex`, alias `openai-codex`), and Antigravity (`agy`, alias `antigravity`).
CLI names and aliases match case-insensitively (`AgentCli.Named`). When
`--model` or `--effort` is omitted, `AgentDefaults.ResolveAsync` reads
`.agents/puck-agents.json` in the run's own checkout (walking up to the
directory holding `.git`, so a linked worktree stops at its own root) and
resolves any configured `family` via `AgentCli.ResolveFamily` to the newest
matching model the CLI lists (for Antigravity, taking a slug ending in the
asked effort without passing `--effort`; for Claude Code, passing the family
alias directly for the CLI to resolve), recording `defaulted: true` in
`run.json`. If a configured `family` matches no listed model, starting the run
refuses; with no entry for the CLI, unset values are omitted so the CLI uses
its own configured default. Nothing else picks a CLI, model, effort, or
permission mode, and each CLI runs under its configuration for the target
worktree.

A run is one coding agent working in one directory, turn by turn in one CLI
session, recorded under the main checkout's `.claude/agents/<id>/`
(`AgentRunStore.DirectoryUnderCheckout`, resolved from any worktree via
`CliGit.TryResolveMainCheckout`). Because the store is shared across worktrees
and sessions, any agent or human in any worktree—through `puck agents` or
through the Operator MCP tools (`puck_agents`, `puck_agent_start`, `puck_agent_relay`,
`puck_agent_status`, `puck_agent_stats`, `puck_agent_wait`, `puck_agent_send`,
`puck_agent_stop`), which share `AgentRuns`—reads and drives the same runs.

Every run name must be 1–80 ASCII letters, digits, `-`, `_`, or `.`, starting
with an ASCII letter or digit (`AgentRunStore.IsValidId`). A run directory holds
`run.json`; on request, `relay.json` naming the successor; when a relay is
held there, `relay.held.json` saying why; and, once a turn has ended on a
recorded commit, `own-change.json` (`AgentChangeRecord`: the commits and changed
lines from the run's base to that commit, kept because such a range never
changes). A replacement request archives the pair as
`relay.<n>.json` and `relay.<n>.held.json`, numbered from 1.

Each 1-based turn `<n>` has `turn-<n>.json` (the claim: launch time, session
continued and time limit), `turn-<n>.prompt.md`, `turn-<n>.supervisor.json`,
`turn-<n>.process.json`, `turn-<n>.summary.json`, `turn-<n>.end.json`,
`turn-<n>.events.jsonl`, `turn-<n>.stderr.log`, and `turn-<n>.supervisor.log`.
The JSON records omit null members and name states and reasons by their wire
names (`AgentEndReason`, `AgentHoldReason`). `run.json` and `turn-<n>.json`
stamp `format` (`AgentRunStore.Format`, currently `2`) and `writer`
(`AgentStoreWriter`: revision, checkout and build), and the store root records
the highest written format in `.claude/agents/format` without downgrading a
newer stamp. Format-1 runs (inline supervisor fields in `turn-<n>.json`,
`turn-<n>.heartbeat` and `turn-<n>.events.jsonl` write time) and unversioned
format-2 runs remain readable; any record or store with a newer or unrecognized
format is refused (`AgentStoreFormatException`) and names the writer's checkout
and revision instead of judging liveness or quiet time from an unfamiliar layout.
A torn record, a missing required field or an unknown enum value makes the
record read as absent. A run's id
must match its directory name. Each record has one writer and is published
whole with `AtomicFile`. The launcher writes `run.json`, claims the turn by
writing `turn-<n>.json` exclusively (so two launchers of one turn cannot both
proceed), then the prompt; the short-lived launch process writes
`turn-<n>.supervisor.json` (the supervisor's PID, UTC start ticks, whether it
detached, and the pinned CLI source key or direct build revision). The supervisor writes
`turn-<n>.process.json`, republishes `turn-<n>.summary.json`
(`AgentTurnSummary`) and writes `turn-<n>.end.json` (`exited`, `timed-out` or
`not-started`). `stop` writes `turn-<n>.end.json` (`stopped`), and a launch
whose supervisor never started writes `not-started`, each if none exists yet.
Every end records `endCommit`, the worktree's `HEAD` when it ended. Event,
stderr and supervisor logs are appended streams (each stdout line flushed as it
arrives; readers parse only complete newline-terminated lines). Prompts, extra
arguments and full supervisor command lines are retained in the shared store.

The supervisor always delivers the prompt to the peer CLI on standard input
(using `--brief <file>` or `--brief -` avoids the caller's shell command-line
limit too, whereas `--prompt <text>` still travels on the launcher's command
line). Malformed lines and lines not starting with `{` are skipped when parsing
each CLI's event stream:

- **`claude` (Claude Code)** uses `--print --input-format stream-json --output-format stream-json --verbose --replay-user-messages --permission-prompts none` and `--resume <session>` on continuation. A replay UUID acknowledges each live correction.
- **`codex` (Codex)** uses `app-server --listen stdio://`, opens or resumes a thread in the worktree, starts the turn with the requested effort and steers with its expected turn id. For a linked worktree of this repository, the launch adds its registered Git directory to the [machine's permissions](../contributing.md#coding-agent-clis) for the turn. A completed turn supplies the final result.
- **`agy` (`Antigravity`):** `--input-format stream-json --output-format
  stream-json`, `--conversation <session>` on continuations, one JSON user event
  line (`{"event":"user","message":{"content":"..."}}`) on stdin followed by
  EOF. Extracts `conversation_id` from `init`, `step_update` or `result` (nested or flat
  payload) and the model from `init`; succeeds on `event: "result"` with
  `status: "SUCCESS"`.

Each turn runs inside a supervisor process (`AgentSupervisor`), launched via the
hidden internal command `puck agents supervise <id> --turn <n> --store <root>`.
The turn's claim holds its session and time limit. A short-lived launcher
starts the supervisor and records its PID and start time. The caller holds
its immutable build until the supervisor has pinned that build and opened
its own log. The supervisor keeps its pin for the lifetime of the turn.

On Windows, `DetachedProcess` asks to break away from the caller's job. On
access denial it retries inside the job and records `detached: false`.
The supervisor assigns the CLI to a separate measured job before delivering the prompt.
Closing this job ends remaining members, including orphaned background tasks.
The measured job prevents breakaway. On Linux the supervisor ends the CLI process group when `setsid` is available. If a sandbox kills attached processes when a
command returns, the Operator running outside it can launch detached runs.
`--wait` keeps a shell command alive for its wait.

Turns run without a time limit unless the caller supplies `--timeout-minutes`.
The limit includes prompt delivery, even when the CLI stalls before reading stdin.
The supervisor folds each event into the turn's summary as it arrives and
republishes it at most every 5 seconds while events arrive and every 30 seconds
regardless (`AgentSupervisor.Publish`, `AgentSupervisor.Heartbeat`): the
summary holds the reading so far, the byte offset it covers, when the latest
line arrived and when it was written (the heartbeat). A reader resumes from the
summary and folds only the complete lines after its offset
(`AgentEventStream.Fold`), so reading a turn costs the same at its twentieth
hour as at its first minute; without a summary it folds the whole stream. The
final summary is published before the end record. After the CLI emits its
end-of-turn event, with no correction in flight, it has 60 seconds to exit.
A correction Claude takes after its result reopens the turn until the next
result. If still alive, the supervisor ends its process tree and records
`exited` with exit -1, which reads `failed`. The separate turn timeout can
expire first.

Every time the state derivation compares comes from the records, measured on
the caller's injected clock (`TimeProvider`); format-2 turns read no file time,
while legacy format-1 turns fall back to `turn-<n>.heartbeat` and
`turn-<n>.events.jsonl` write time.
`AgentRunStore.LastTurn` counts consecutive turn claims starting at turn 1.
The latest turn has one of seven states (`AgentRunState`).

- **`running`** requires no end record. A summary written less than 90 seconds
  ago (`AgentRuns.HeartbeatFresh`) suffices even inside a sandbox that hides
  the process. Otherwise the reader checks the recorded supervisor PID and UTC
  start ticks and then the recorded agent process. Either live process suffices.
  On Windows the supervisor also holds its log open for writing. This keeps
  the turn visible if the sandbox hides both processes and the supervisor
  cannot publish its summary.
  With neither record the launch has two minutes from the turn's
  claim (`AgentRuns.LaunchGrace`), or from run creation while no turn is
  claimed (`turn: 0`).
- **`succeeded`** requires exit zero, a successful CLI end event and successful applicable checks. Claude results reporting zero turns do not arm the shutdown timer.
- **`checks-failed`** means the supervisor gave up after three attempts or could not resume the session to repair the failure.
- **`exhausted`** means an unsuccessful exit with evidence that the provider
  refused the account, such as HTTP 429 or a capacity error. The evidence
  comes from CLI failure events or the stderr tail. A successful end event
  takes precedence.
- **`failed`** covers `not-started` (including failure to launch the supervisor)
  and other exits without a successful end event.
- **`stopped`** means `stop` or `puck_agent_stop` recorded the end.
- **`timed-out`** means the supervisor enforced `--timeout-minutes <minutes>`.
- **`lost`** means there is no end record and no remaining evidence of a
  live turn or launch.

The supervisor queues a CLI at 90% observed commit charge and reports the wait in activity. It checks changed Puck revisions with `puck gate --fast --merge-base <starting-commit> --suite-jobs 1` once 10 GiB is free, unless only `experimental/vNext` changed. A dirty tree or failed gate sends feedback to the session for up to three attempts in all.

### `puck agents probe`—live machine and CLI report

`puck agents probe [--cli <name>]... [--models] [--json]` reads everything live and
decides nothing. `--cli` is repeatable (multiple values per token allowed; every CLI by
default). Each CLI is queried with a 30-second per-call timeout for `--version`,
sign-in (`claude auth status` checking JSON `loggedIn`, `codex login status`,
`agy login --status`) and, to resolve the repository's default, models where
supported (`codex debug models` filtered to
`visibility` null or `"list"`, `agy models` tab-separated slugs and names with
no effort catalogue; Claude Code lists no models and accepts aliases such as
`opus` or `sonnet` or full names). `--models` reports what they list. Individual CLI probe timeouts or errors do not fail the command; text
output renders a null or false `signedIn` as `NOT signed in`.

Host readings combine `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes`
(`memoryGb`) with a 250 ms `HostProbe` sample (`freeMemoryGb`, `freeDiskGb`,
`cpuPercent`, nullable `gpuMemoryGb`/`gpuMemoryUsedGb` even without a GPU
holder, `gpuHolder`, and live admitted GPU/heavy `leases`). The GPU figures use the same adapter
reading as [the load report](#puck-lease-loadthe-load-admission-judges). When run
inside a git repository, `runs` reports `store`, every run whose turn is
`running`, the eight newest of the rest in `recent` (`AgentRuns.RecentRuns`), how
many are `older`, and, when any are, the id to ask for them with in `before`;
outside a repository `runs` is omitted. `puck agents probe --before <id>` answers
only the next eight ended runs in `runs.recent`, with the store and paging
fields. It omits `running` and skips the machine and CLI probes.
`puck agents list` prints every run. Each run is a brief (`AgentRunBrief`): `id`,
`"cli"`, `state`, `turn` and `worktree`, with `quietMinutes` and the latest step
in `activity` while it runs, and `endedUtc` and `error` once it ended, the step
and error clipped to 120 characters. A member with nothing to say is left out.

In `--json` output (`AgentProbeReport`), each CLI has `name`, `product`,
`installed`, `path`, `version`, `signedIn` and `default`, each null where it does
not apply (an absent CLI has only its name, product and `installed: false`), and
with `--models` its `models` (`slug`, `name`, `efforts`, `defaultEffort`), empty
for a CLI that lists none. `default`
gives `family`, `model` and `effort` resolved from `.agents/puck-agents.json`
for the current checkout, shown in text as `; repository default ...`; a
defaults file that cannot be read gives `error` instead, shown as
`; repository default unreadable: ...`, and refuses any run that would take a
default from it.
Exit codes: **0** printed; **2** refused (an unknown `--cli`, or no run with the
`--before` id).

### `puck agents start`—start a run

`puck agents start --cli <claude|codex|agy> [--worktree <dir> | --new-worktree
<name> [--base <ref>]] (--brief <file> | --prompt <text>) [--model <m>]
[--effort <e>] [--name <id>] [--timeout-minutes <minutes>] [--wait] [--json]
[-- <cli arguments>...]` launches turn 1 and prints a receipt immediately, or the
full status after turn 1 ends with `--wait`.

A receipt is the run's brief with two more members: `next`, the command to run
next (`puck agents wait <id>`, with `--relay` while a hand-off follows, or
`puck agents status <id>` once the turn has ended), and `relay`, the hand-off after
this run: the `next` leg's id and whether it is still `waiting`, or why it is
`held`. `start`, `send`, `relay` and `stop` print one; `status` prints the rest.

- `--worktree` accepts any existing directory (current directory by default) and
  is mutually exclusive with `--new-worktree`. If `git rev-parse HEAD` succeeds
  there, it becomes `baseCommit`; otherwise `baseCommit` is null.
- `--new-worktree <name>` (valid `AgentRunStore.IsValidId`) creates a worktree
  under the main checkout's `.claude/worktrees/<name>` on a new branch `<name>`
  from `--base` (default `HEAD`; `--base` requires `--new-worktree`),
  refuses an existing directory, validates `--cli`, executable presence, blank
  prompt and `--name` before `git worktree add` runs. Git gets five minutes to
  populate a private detached worktree. On timeout the launcher removes that
  checkout and reports whether cleanup succeeded. Only a completed checkout
  gets the requested branch and directory name. Later failures such as
  `puck setup` or default resolution leave that worktree and branch in place.
  Setup diagnostics go to standard error.
- `--brief` (`-` for stdin) and `--prompt` are mutually exclusive (one required;
  whitespace-only prompts are refused). `--name` defaults to
  `<canonical-cli>-yyyyMMdd-HHmmss` in UTC (suffixed `-2`, `-3`, … on collision;
  an explicit duplicate is refused). `StartAsync` checks executable presence on
  `PATH` (not sign-in) and resolves any unset `--model` or `--effort` from
  `.agents/puck-agents.json` (refusing if the file cannot be read, if a
  configured family matches no listed model, or if the CLI could not list its
  models, naming which).
- `--timeout-minutes` (1–71582 minutes, unlimited when unset) includes prompt
  delivery, even if the CLI stalls before reading stdin.
- Every argument after the literal `--` goes to the CLI verbatim on every turn,
  including options such as `--add-dir "two words"`. Codex receives them before
  its trailing `-`. Put Puck options before the separator.

For large tasks, a caller can opt into persistent mode on Codex's
`gpt-6.3-astra` with `--effort persistent`. This is never the repository
default. The turn can work for up to 24 hours, keep improving and verifying
before it stops, sleep between checks, and take on follow-up work beyond
the goal. It costs more tokens. State the scope and stopping point plainly
in the goal. Leave the turn unlimited or set `--timeout-minutes` to at least
1440, including when the turn belongs to a relay plan.

Exit codes: **0** started (with `--wait`: turn `succeeded`); **1** with
`--wait` for `failed`, `exhausted`, `timed-out` or `lost`. A stopped turn returns **6**
and `checks-failed` returns **7**. The command returns **3** (`AgentsCommand.StillRunning`) if `--wait` is cancelled while the
turn still runs (uncaught cancellation elsewhere exits **130**); **2** refused
(outside a git repository, unknown or uninstalled CLI, missing worktree, empty
or unreadable prompt, invalid or taken `--name`, `--new-worktree` failure, or
supervisor failed to start).

### `puck agents relay`—hand the work to a new run

`puck agents relay <id> --cli <claude|codex|agy> [--model <m>] [--effort <e>]
[--name <next>] [--brief <file> | --prompt <note>] [--timeout-minutes <minutes>]
[--then <cli[:model[:effort]]>]... [--cycle --max-legs <n>] [--wait] [--json]
[-- <cli arguments>...]` requests one successor in the same worktree on the
same branch. Its name defaults to the source id and CLI with a suffix if
needed. Model, effort, timeout and forwarded arguments apply to the new run as
on `start`. The optional brief (`-` for stdin) or inline prompt adds a note to
the baton.

`AgentRuns.RelayAsync` accepts a single successor. A new request for an
already ended turn fires immediately regardless of the outcome. During a
turn the supervisor evaluates the queued request through `AgentRuns.SettleAsync`
after the turn ends and the turn job closes. `stop`, and a launch whose
supervisor never starts, evaluate it in the supervisor's place. A queued
request no supervisor reached (its leg `lost`) still shows as waiting until
a new request settles it first.

- A successful turn advances its plan unless the leg explicitly declares convergence with current evidence.
- A failed, timed-out, stopped or lost turn holds the request even if it
  committed.
- An `exhausted` turn holds for the same CLI. If the next CLI differs,
  the supervisor hands it the unfinished work even without a commit.
  The baton flags the interruption.
- A next leg refused before it is created (its worktree gone, its default
  unresolvable) holds the request as `not-started`. A next leg whose
  supervisor never starts reads `failed` and holds its own plan leg. If
  another run took the queued name, the request holds as `not-started`.
  Only a run that points back to the source counts as its successor.

The next leg starts a fresh session. Its first prompt (the baton) names the
leg's number and its own run id and gives it ownership of the work. It holds
the current goal and constraints, the preceding leg's latest message
and state, the commit log since the first leg's base, and the note. All three CLIs get an environment hint and working terms read afresh from `.agents/working-terms.md`. `start --obligation <id>` is repeatable and defaults to `goal`. Supply `--constraints <text>` at start or replace it with `send`. `send --goal <text>` corrects the shared goal. A continued session (a `send`, a live message or a check's retry) receives the message and only the parts of the goal, constraints, environment and hand-off format it has not yet received. Messages queued for a turn that stopped or failed before taking them open the next turn.

The hand-off begins with one plain line per id, `PUCK <id> passed <full HEAD hash> <evidence>` or `PUCK <id> failed|blocked|unverified <reason>`. Status marks missing, duplicate, stale or dirty evidence unverified. The separate line `PUCK converged` requests convergence. The lead judges the evidence and accepts the work separately.

A plan relays on without a caller. Each `--then` leg (repeatable, in order;
an unknown CLI is refused) is recorded on the leg before it when that leg
starts. For a successful leg Git counts commits from its base to its
recorded `endCommit` (or `HEAD` if absent).
`--cycle` appends each fired leg back to the plan's end, so
the plan repeats until a hold. It requires `--max-legs`
(2 or more), the most legs the relay runs, its first leg included. Every
plan leg receives the note and timeout and resolves its model and effort
(defaulting from `.agents/puck-agents.json` when unset); arguments after `--`
reach only the next leg. A hold records its reason in `relay.held.json`.
The reasons are `converged`, `failed`, `timed-out`, `exhausted`, `stopped`, `lost`, `checks-failed`, `max-legs`, or `not-started`. A new relay can replace a held request. A pending
request or an existing successor rules out a second request.

The command prints the source run's receipt and exits **0** on acceptance. With
`--wait` it waits for the source turn, allows up to two minutes
(`AgentRuns.NextLegLaunch`) for the next run to launch (`AgentRuns.NextLegAsync`),
then waits for that run's first turn and prints its status.
If the relay is held it prints the source status and stops waiting.
Exit **0** means that turn succeeded, **6** means it stopped and **7** means its checks failed.
Other failures including a missing successor return **1**. Exit **2** means refusal, including a duplicate
request, an unavailable CLI or a taken name.

### `puck agents send`—continue a run

`puck agents send <id> (--brief <file> | --prompt <text>) [--timeout-minutes <minutes>]
[--goal <text>] [--constraints <text>] [--wait] [--json]` queues a message for a running turn. Claude receives stream JSON with replay acknowledgment. Codex receives `turn/steer` for its active turn. Antigravity runs sequentially. Pending messages get a follow-up when a successful turn ends. After a stop, send restores the stored plan. If the
turn has ended with a queued request, `send` settles it first, including
starting the successor when due. A running leg or another leg's pending
hand-off prevents continuation. An earlier session can resume once the
chain finishes. While it runs, a new hand-off from another leg is refused.
Independent runs started in the same directory can still overlap. A new turn inherits
`model`, `effort`, and `extra` from `run.json`, while `--timeout-minutes` (minimum `1`
minute) is per-turn and defaults to unlimited when omitted.

Exit codes: **0** sent (with `--wait`: turn `succeeded`); **1** with `--wait`,
turn failed, exhausted, timed out or was lost. A stopped turn returns **6** and
`checks-failed` returns **7**. The command returns **3** if `--wait` is cancelled while still
running; **2** refused (outside a git repository, unknown `<id>`, empty or
unreadable prompt, missing worktree, busy relay, no recorded session, concurrent
launch on the same turn, or supervisor failed to start).

### `puck agents status`—inspect a run

`puck agents status <id> [--json]` reads the run record, latest turn state,
parsed event stream, git changes when `baseCommit` is set and the worktree
directory still exists (own commits through `endCommit` or `HEAD`
and `git status --porcelain --untracked-files=normal`), and turn file paths.

- For a running turn, `quietMinutes` measures minutes since the latest event
  line the supervisor saw arrive (its summary's `lastEventUtc`), rounded to
  tenths. Before the first line it counts from the turn's claim. It is null
  once the turn has ended.
  Text status and list lines show `quiet <n> min` from one minute onward.
  A fresh heartbeat can coexist with a long quiet. The caller judges from
  activity and logs whether to stop a turn. Quiet time never stops it.
- `events` counts parsed JSON object lines; `usage` preserves the CLI's native
  JSON shape; `tokens` gives the run's tokens across its turns in the four
  classes `puck agents stats` reports; `peakCommitGb` rounds to two decimals;
  commit hashes are abbreviated; `uncommittedFiles` counts nonempty porcelain lines (so an
  untracked directory counts as one) and `commits` / `uncommittedFiles` are each
  omitted when absent or when their git call fails.
- When a turn exits without a terminal event and no error was parsed, `error`
  includes up to the last three nonempty stderr lines clipped to 400 characters,
  read from the log's last 64 KiB.
- Text output prints a compact summary (`id`, CLI, `state`, `turn`, `events`,
  optional `session`, commit/uncommitted counts, `worktree`, `tokens` once
  any class is known, `last step`,
  `error`, relay chain, commits, and full `message`) and omits `files`, `usage`, `detached`,
  `exitCode`, and timestamps.
- `--json` writes one `AgentStatus` object holding `id`, the CLI name
  (`"cli"`), `state`, `worktree`, `model`, `effort`, `session`, `turn`,
  `createdUtc`, `machine`, `startedUtc` (the turn's claim), `endedUtc`,
  `exitCode`, `peakCommitGb`, `detached`, `events`, `quietMinutes`, `activity`,
  `error`, `usage`, `tokens`, `message` and `relayOf` (predecessor id or null), each
  written even when null; optional `relay`, `commits` (`commit`, `subject`) and
  `uncommittedFiles`; and `files` (`prompt`, `events`, `stderr`,
  `supervisor`). The Operator's output schema for it is exported from the same
  record (`AgentJson.StatusSchema`).
- A relay's full status shows `relay.legs` in order from any leg. Each entry
  gives `id`, `"cli"`, `state` and a commit count from its base to its last
  turn's `endCommit`. Without that record the count ends at the next leg's
  base or `HEAD` for the last leg. An unknown count is null. A count between
  two recorded commits is read from Git once and kept in the leg's
  `own-change.json`. `relay.next` is null or
  the pending `id` and `"cli"` with `waiting: true`, the plan's remaining `then` legs, `cycle` and `maxLegs`. `relay.held`
  is the last leg's hold reason or null. `relay.converged` requires multiple
  started legs, no pending successor and a successful last leg declaring convergence with current evidence at hand-off.

Exit codes: **0** printed; **2** refused (outside a git repository or unknown
`<id>`).

### `puck agents list`—list every run

`puck agents list [--running] [--json]` lists runs across every worktree of the
repository, oldest first (by each run record's `createdUtc`). `--running`
filters to runs whose latest turn is `running`. `--json` writes one JSON object
per line using brief status. It retains `relayOf`, skips Git, `relay` and
`files`, and clips `message` to 400 characters.

Exit codes: **0** printed (an empty store prints nothing); **2** refused
(outside a git repository).

### `puck agents wait`—wait for a turn or a relay

`puck agents wait <id> --relay [--seconds <n>] [--json]` follows the whole
relay from any leg. It waits silently for changes to the last leg or its
requested successor and checks liveness when a heartbeat would expire.
It reads the shared records without Git, model calls or launching successors.
The wait retries unreadable records twice, one second apart, bounding each
read to ten seconds. It keeps the original id even if all three fail.

The answer gives `id`, ordered leg ids in `legs`, the last leg's `state`,
the requested `next`, `reason`, any `error` and `exitCode`.

- **0** means `ended` with a successful last turn and no successor.
- **4** means `converged`, **5** means `max-legs`, **6** means `stopped`, and **7** means `checks-failed`.
- **1** means a failure hold, an unsuccessful final turn, `lost` even with
  a queued successor, `unreadable`, or `successor-timeout`. A successor has
  two minutes from the later of the predecessor's end and the request.
  A created run gets its ordinary launch grace to claim a turn.
- **2** means `no-run` or `not-relay`.
- **3** means `pending` at the optional deadline. Repeat with the same id.
  A repeated wait observes the current chain and preserves the original grace.

`puck agents wait <id> [--seconds <n>] [--json]` polls every 2 seconds,
following `LastTurn` on each poll, until the latest turn leaves `running`,
`--seconds` (`1` through `4294967`, unbounded when unset, measured on the CLI's clock)
elapses, or cancellation fires, then prints full status. During turn waits, `wait` and `--wait` on `start`,
`send` and `relay` print progress to standard error every 30 seconds with
the run id, turn, event count and latest activity when available. Standard
output stays available for the result, including with `--json`.

A turn wait returns **0** for `succeeded`, **1** for `failed`, `exhausted`, `timed-out` or `lost`,
**6** for `stopped` and **7** for `checks-failed`. It returns **3** when
the turn still runs after `--seconds` elapsed or
waiting was cancelled; **2** refused (outside a git repository, unknown
`<id>` or no turn launched).

### `puck agents stats`—what runs did

`puck agents stats [--runs [--before <id>]] [--json]` reads every run in the store and
recommends nothing. It answers the totals in `groups`; with `--runs` it answers a
page of the runs behind them in `runs` instead, newest first, ten at a time
(`AgentStatsReport.PageRuns`), with how many are `older` and the id to ask for the
next page with in `before`. Each run counts under the model its CLI's stream reported
(Claude Code and Antigravity name one; Codex does not), else the model it was
asked for, else `default`, and under its asked effort or `default`. Each
`runs` entry gives `id`, `"cli"`, `model`, `modelAsked`, `effort`, `relayOf`,
`state`, `turns`, `minutes` (each turn's launch to its end, or to now while
running), `tokens`, `commits` and `linesChanged`, `converged`,
`sharedWorktree`, `createdUtc` and optional `followedBy`.

- A lost turn has no recorded end. Stats use its last heartbeat, or its
  launch if it never sent one, to estimate duration, overlap and succession.
- `tokens` holds four classes, which providers price apart: `freshInput`
  (input neither read from nor written to the prompt cache), `cacheWrites`,
  `cacheReads` and `output`. Each CLI's `output_tokens` already includes
  reasoning or thinking tokens. A class the CLI's stream does not report is
  null, never 0, and so is every class of a run that reported no usage.
- Stats sum Claude Code's per-turn reports and use the latest session report
  for Codex and Antigravity. A turn without usage leaves the previous counts
  intact.
- Claude Code reports `input_tokens` (fresh), `cache_creation_input_tokens`
  and `cache_read_input_tokens` apart. Codex's non-cached input is
  `input_tokens` less `cached_input_tokens` (reads). A missing
  `cache_write_input_tokens` leaves writes null. A nonzero write count
  leaves fresh input null because the report does not establish how many
  writes overlap non-cached input. Antigravity's `input_tokens` excludes `cache_read_tokens`, and it
  reports no cache writes.
- A run's changes run from its `baseCommit` to its last turn's `endCommit`,
  else to the start of the next run created in its worktree after it ended,
  else `HEAD` (null when either end is unknown). Whoever records a turn's end
  (its supervisor, `stop`, a failed launch) keeps the range to its `endCommit`
  in the run's `own-change.json` while the worktree and branch still answer, so
  removing the worktree, deleting the branch or collecting its commits loses
  nothing, and an ended run's figures cost no Git call on later reports. A
  range not yet kept is counted once and kept, from the shared repository if
  its worktree is gone. A missing worktree's `HEAD` stays unknown. Stats and
  plan decisions count non-merge commits along the first-parent path. They skip
  fast-forwards while the worktree's HEAD reflog identifies them. Once that
  evidence is gone an uncached fast-forward looks like local commits. Line
  counts sum net additions and deletions between imports from Git's `--numstat`,
  excluding binary files. `followedBy` names that next run
  and reports that run's own commits and lines changed.
- `converged` marks a successful relay leg that declared convergence with current evidence.
  `sharedWorktree` marks a run whose span overlapped another run's in the same
  worktree; Git cannot separate their changes.

`groups` sums runs by CLI, model and effort: `runs`, `states`, `medianMinutes`,
`tokens`, `unreportedUsageRuns`, `commits` and `linesChanged` over runs that
did not share a worktree, `sharedWorktreeRuns`, `followedRuns`,
`linesChangedAfter` and `convergedLegs`. Each token class sums the runs that
report it and is null only when none does. `unreportedUsageRuns` counts the
runs that reported no usage, which add to no class.
The median uses unrounded durations and averages the two middle values
for an even group. `followedRuns` counts every run with a successor.
`linesChangedAfter` excludes pairs where either run shared its worktree.
Text output prints one line per group, or with `--runs` one per run of the page.
Each line gives the four token classes, `?` for an unknown one, or says the run
reported no usage.

Exit codes: **0** printed; **2** refused (outside a git repository, or no run with
the `--before` id).

### `puck agents stop`—stop a running turn

`puck agents stop <id> [--json]` prints a receipt. It writes the `stopped` end record
(with `endCommit`, without `peakCommitGb`) if the latest turn is `running`, then attempts best-effort
process-tree kills of the supervisor (closing its Windows job object when
assigned so remaining job members terminate) and the
recorded agent process (matched by PID and start ticks), and holds a relay
queued on the turn as `stopped`, so a new `relay` request can replace it. A
run whose latest turn has already ended is left untouched. Worktree, commits, and logs are kept.

If a sandbox allows the write but hides the processes, the supervisor also
checks for the stop every five seconds and ends the CLI itself. Status shows
`stopped` as soon as the record exists. While the processes are still visible
or the supervisor still writes its log on Windows, `send` and `relay` refuse
another writer and `prune` keeps the chain. Retry after cleanup.

Exit codes: **0** stopped (or already ended); **2** refused (outside a git
repository, unknown `<id>` or no turn launched).

### `puck agents prune`—remove ended runs

`puck agents prune --days <n> [--dry-run] [--json]` removes from the run store
every record and log of the runs whose latest turn ended at least `<n>` days
ago (`0` through `10675199` days, measured on the CLI's clock). A lost run's age counts
from its last heartbeat or, without one, its latest turn's claim. A run whose latest turn is `running` is never
removed. A relay's legs (runs linked by `relayOf`) qualify together. A chain
with a leg still running or one that ended more recently is kept whole.
Deletion needs exclusive access to `.prune.lock` while selecting and removing
runs. On Windows, a supervisor still writing its log keeps the whole chain
even if a stop has already recorded the end. If a launch, relay, stop or
another prune holds the store, prune reports
it busy and removes nothing. A file removal error stops that chain and is
reported in `failed`. Files already deleted stay deleted.
`--dry-run` names what would be removed and removes nothing. Worktrees,
branches and commits are left alone. `--json` writes `AgentPruneReport`
(`store`, `dryRun`, `removed`, `running`, `failed`).

Exit codes: **0** pruned (or nothing to prune); **1** busy or a run could not be
removed (named with why); **2** refused (outside a git repository).
