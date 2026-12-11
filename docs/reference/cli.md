# The puck command line

Normal builds generate the registered world JSON and shader bytecode from their
tracked parents. See [generated assets](../../build/README.md) for build,
source-control, and packaging rules.

`Puck.Cli` provides `puck`, the repository's developer command line. Its
commands share the System.CommandLine tree declared in `PuckRootCommand.cs`,
which composes the verb assemblies under `src/Puck.Cli.*` through `CliRoot`;
each assembly references only what its own verbs need.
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
3. **Options use the GNU long form.** Every option is `--kebab-case`, and the only
   short alias is help's `-h`/`-?`. One spelling means one thing on every verb
   that has it: `--check` is the only dry mode (write nothing, exit 1 on drift),
   `--json` switches results to one JSON object per line, `--output` names the one
   path a verb writes (never a positional argument), and `--configuration`, `--jobs`, `--timeout-seconds`
   and `--file-list <json>` mean the same thing everywhere. A number option is built by `CliOptions.Count`
   or `CliOptions.Amount`, which parse and bound it at parse time, so a value that is not a number or lies
   outside its bounds is a usage error naming the option. A name a verb records (a holder, a lane, a
   symbol) refuses a blank value, contradictory options refuse each other (`CliOptions.Exclusive`), and a
   program a verb runs (`puck lease`) follows a literal `--`. A verb that mirrors a named external tool keeps
   that tool's short flags and mode names: `search` is ripgrep-shaped, so it keeps
   ripgrep's short flags and its `--files` list mode.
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
   imperative sentence. A verb's own `--help` carries its detail: modes, exit
   codes, and examples.
7. **Paths resolve against the working directory.** A relative argument resolves
   against the working directory, printed paths use forward slashes, and a verb
   writes into the working directory only when told to. The repository a verb acts
   on is the one containing the working directory; the CLI binary's own checkout is
   only the fallback, so a CLI built in one worktree acts on the worktree it is run
   from.
8. **Errors are named.** A refusal says what was refused and why, on one line on
   standard error. Standard output carries only results.
9. **No dead reach.** A verb that drives quarantined `experimental/` code, or
   duplicates another verb, is deleted along with every caller.
10. **Startup is cheap.** `puck --help` and `puck <verb> --help` load no Roslyn
    (`Microsoft.CodeAnalysis*`), no MSBuild, no BenchmarkDotNet, and no GPU
    assembly; the law counts the assemblies help loads.
11. **A run directory outlives only a failure.** A verb that needs scratch space
    for one run (canary legs and packages, counters, test, qualify,
    docs citations, firmware, `compile --check`, the
    formatter's closure evaluation, the NuGet smoke install) creates a uniquely
    named `puck-<verb>-…-<process id>-<token>` directory under the temporary
    directory through one policy, `RunDirectory` (`build/RunDirectory.cs`). A
    run that passes deletes it. A run that fails, or stops before it reaches a
    verdict, keeps it and prints `run directory kept: <absolute path>` on
    standard error, so the evidence survives, and then keeps only the newest
    four directories of its kind whose processes have finished. The first
    directory a process creates sweeps every kind the same way and removes any
    finished process's directory older than six hours, which is how a killed
    run's leftovers and old kept evidence go away; a directory whose process
    still runs is never removed. A directory that holds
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
| [`puck agents`](#puck-agents-linknative-skill-discovery) |
| [`puck architecture`](../project-map.md) |
| [`puck artifacts`](#automation-commands) |
| [`puck baselines`](#puck-baselinestest-baselines) |
| [`puck bench`](#puck-benchthe-puckmaths-microscope) |
| [`puck benchmark`](#puck-benchmarkthe-route-benchmark) |
| [`puck branding`](#puck-brandingmaintained-assets) |
| [`puck bundle`](#automation-commands) |
| [`puck canary`](#puck-canaryreal-world-behavioral-proofs) |
| [`puck cartridge-cost`](#puck-cartridge-costcartridge-cost-measurement) |
| [`puck cartridges`](#puck-cartridgestool-built-cartridges) |
| [`puck channel`](#automation-commands) |
| [`puck compile`](#the-puck-dsl-verbs) |
| [`puck counters`](#puck-counterswork-counter-collector) |
| [`puck creation`](#puck-creationcreation-reads) |
| [`puck declarations`](#puck-declarationsdeclaration-inventory) |
| [`puck decompile`](#the-puck-dsl-verbs) |
| [`puck deps`](#puck-depsupdate-external-dependencies) |
| [`puck disclosure`](#puck-disclosurethe-noninterference-harness) |
| [`puck docs`](#puck-docsthe-documentation-family) |
| [`puck embed`](#the-puck-dsl-verbs) |
| [`puck eval`](#the-puck-dsl-verbs) |
| [`puck evals`](#puck-evalsskill-evaluation) |
| [`puck firmware`](#puck-firmwarebundled-boot-images) |
| [`puck format`](#puck-formatthe-one-formatter) |
| [`puck gate`](#puck-gatethe-change-scoped-gate) |
| [`puck host`](#puck-host-loadadmission-lines-for-the-machine) |
| `puck kernel-statistics` |
| [`puck landing`](#puck-landingthe-leads-landing-checks) |
| [`puck lanes`](#puck-lanesone-line-per-worktree) |
| [`puck laws`](#puck-laws-provea-law-against-its-fix) |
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
| [`puck nuget`](../development/ci.md#publish) |
| [`puck official`](#puck-officialthe-local-official-tree-producer) |
| [`puck packages`](#puck-packagespublished-nuget-package-report) |
| [`puck prewarm`](../../src/Puck.Cli.Worlds/PlayerDerivedProducts.cs) |
| [`puck publish`](#puck-publishunsigned-release-source-trees) |
| [`puck pull-request`](#puck-pull-requestautomatic-pr-formatting) |
| [`puck qualify`](#puck-qualifypackage-qualification) |
| [`puck reach`](#puck-reachspawn-and-walk-reach) |
| [`puck references`](#puck-referencessemantic-symbol-queries) |
| [`puck registry`](#puck-registryworld-name-registry) |
| [`puck scan`](#puck-scansource-sweep) |
| [`puck schema`](#puck-schemaworlddef-json-schema) |
| [`puck search`](#puck-searchcontent-search) |
| [`puck shaders`](#puck-shadersshader-compilation) |
| [`puck sweep`](#puck-sweepa-worlds-sweep) |
| [`puck symbol`](#the-puck-dsl-verbs) |
| [`puck test`](#puck-testtest-worlds) |
| [`puck verbs`](#puck-verbsconsole-verb-catalog) |
| [`puck vocabulary`](#puck-vocabularyworld-authoring-vocabulary) |
| [`puck wasm`](../../wasm/README.md) |
| [`puck wasm-stdlib`](#puck-wasm-stdlibwasm-standard-library-sources) |
| [`puck worktree-report`](#puck-worktree-reportremoval-report) |
| [`puck world`](#automation-commands) |

The index follows the root listing: every verb once, in the same order.
`CliConventionLawTests` fails when a verb is missing, extra, or out of place.
An installed provider extension adds its own verbs after `puck artifacts`, which
the table does not list: the Azure provider (`Puck.Cli.Azure`) adds
[`puck azure`](../development/ci.md#azure-production-deployment), which builds,
deploys, publishes and verifies Puck's Azure production from anywhere in the checkout.

This project is a **first-class member of `Puck.slnx`** and joins the full root build regime (warnings-as-errors,
analyzers, code-metric ceilings, doc generation, committed `packages.lock.json`).

**One parser, one grammar.** `-h`/`--help` answers on the root and on every verb
and sub-verb; option spellings are exact. A usage error—no verb, an unknown
verb or option, a missing required option, an option-looking token where a value
belongs—prints the parse errors and `Run 'puck <verb> --help' for usage.` on
stderr and exits 2. Output is UTF-8 on both streams regardless of the host
console's code page, so a non-ASCII source line survives being captured to a
file.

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

The installable package is `ByteTerrace.Puck.Cli`, a .NET tool whose command is
`puck`. Its version comes from the same `build/Packaging.targets` as the libraries.
`puck --version` reports the running CLI's version with the commit it was built
at as build metadata (`0.1.0-alpha+<commit>`), and warns on stderr when the
Puck checkout it runs in is at another commit.
See [the CLI used by CI](../development/ci.md#the-cli-used-by-ci) for candidate
installation, package installation checks, and release adoption.

### Installing the checkout's CLI on PATH

An editor, a terminal and a task all run `puck` from `PATH`, never from a
project's build output: a build writes `src/Puck.Cli/bin`, and a process
running from it holds every assembly there, so the next build cannot replace
them. Install the checkout as the global tool:

```sh
dotnet pack src/Puck.Cli -c Release --output .tmp/puck-pack
dotnet tool uninstall --global byteterrace.puck.cli
dotnet tool install --global byteterrace.puck.cli --prerelease --add-source .tmp/puck-pack --no-http-cache
puck --version
```

A running `puck` holds the installed tool, so close whatever launched one
first: the editor's language server, an MCP client's server, a lead's
`puck lanes --watch` monitor. The uninstall
otherwise fails with `The file exists` and leaves the earlier install in place.

An agent reinstalls the global tool this way whenever it finds it stale (a
verb it needs is missing, or `puck --version` names an older revision), without
asking (the owner's ruling).

`puck --version` names the revision it was packed from. The package version
does not change between commits, so a reinstall that reports the old revision
restored the earlier package from the NuGet cache; remove
`byteterrace.puck.cli` from the global packages folder
(`dotnet nuget locals global-packages --list`) and install again. CI avoids the
same trap with a private cache per run, in `.github/actions/setup-puck`.

An installed tool keeps its revision while the checkout moves on. Run inside a
Puck checkout, `puck --version` and `puck mcp --profile operator` print
`puck: this CLI was built at <commit>, but the checkout at <root> is at <HEAD>`
on stderr when the commits between the two change a build input (anything but
Markdown, `docs/`, `worlds/` and `.claude/`); reinstall as above when the tool's behavior
should match the checkout's. An MCP client launches the installed tool, so its
server log carries that line. Outside a checkout, or without git, the check
says nothing; the tool never needs a checkout to run.

To build the candidate directly for local development:

```sh
dotnet publish src/Puck.Cli -c Release -o src/Puck.Cli/publish
```

produces the candidate executable under `src/Puck.Cli/publish`—`puck.exe` on
Windows, `puck` elsewhere—a framework-dependent .NET executable. Each
invocation starts a .NET process, so call it per query rather than per file.
Do not attempt AOT: the search engine's F# runtime dependency and the
BenchmarkDotNet host code both preclude it. `publish/` is git-ignored.

The publish layout carries a `BuildHost-netcore/` directory (and its `net472`
sibling) beside the executable. That is the out-of-process build host
`references` launches to load the project graph; it arrives as package
`contentFiles` copied to the output. Adding `ExcludeAssets` or
`PrivateAssets=contentfiles` to either workspace package reference would silently
remove it and break every `references` run.

---

## `puck firmware`—bundled boot images

HGB startup images derive and calibrate in process when requested, cached by generator code and revision.
`puck firmware hgb` exports those images. The AGB command requires the native toolchain.
From a clean checkout, use `dotnet run --project src/Puck.Cli -c Release -- firmware ...` in place of `puck firmware ...`.

```sh
puck firmware hgb --output .claude/scratch/hgb-firmware
puck firmware agb --source src/Puck.AdvancedGamingBrick/Firmware --output artifacts/firmware/puck-agb.bin --clang <clang-executable> --linker <ld.lld-executable>
```

The HGB command runs `BootRomBuilder.Build` with the compatible cartridge policy for every `ConsoleModel`.
Each image uses its lowercase revision name, such as `dmg0.bin` or `cgbd.bin`.
The AGB command builds the maintained freestanding C and ARM sources with Clang's `armv4t-none-eabi` target
and links them with the source directory's `firmware.ld`. Supply native compiler and ELF-linker executable paths;
no shell, downloaded toolchain, or system C library is involved. Object files and the linked candidate live in a
fresh run directory that a successful build deletes and a failed one keeps and names (see
[Conventions](#conventions)). The candidate must be exactly 16 KiB.

Both commands report SHA-256 hashes. No mode compares generated bytes with an existing image.
Invalid command syntax exits 2; generation failures exit 1. Emulator and firmware execution checks own compatibility claims.

## `puck cartridge-cost`—cartridge cost measurement

```sh
puck cartridge-cost
puck cartridge-cost --target cgb
```

The verb boots `CartridgeCostMeasurement`'s probe cartridges on the Color, monochrome and Advanced machines and the Deck (`--target` names one of `cgb`, `dmg`, `agb`, `hgd`). For each shape it
bisects the largest per-frame iteration count the machine sustains at full frame rate, and prints one row per shape:
the count and the cost model's units for the largest sustained probe. A `CLIPPED` row reached the search's ceiling
rather than the machine's. Cost per iteration is inversely proportional to that capacity, so the rows are what
`CartridgeCost`'s weights and `CartridgeCostProfile`'s reservations are folded from; see
the [cartridge forge guide](../emulation/shared/cartridge-forge.md). A full run boots several hundred images.

## `puck cartridges`—tool-built cartridges

```sh
puck cartridges deck --output .claude/scratch/deck
```

`deck` writes one `.nes` image per Humble Gaming Deck cartridge and reports its SHA-256 hash: each test cartridge
assembled by `DeckProgram` in `Puck.HumbleGamingDeck.Forge` (see the [Deck's hosting page](../emulation/hgd/hosting.md#test-cartridges)),
and each authored `*.hgd.puck` cartridge in `--source` (the checkout's `worlds/gallery/cartridges/deck` when omitted),
compiled by the [Deck's cartridge compiler](../emulation/hgd/README.md#compiled-cartridges). Worlds commit authored
sources and selections; native images are derived on demand and cached by the generator code and input, never
committed or compared by a gate.

## Automation commands

```sh
puck artifacts capture | restore | test-world
puck artifacts test-windows [--shard <index> --shards <count>]
puck docs build [--output <directory>] [--site <path>]
puck bundle create <directory> <commit>
puck bundle verify <directory> <commit>
puck world prepare <primary-world> --output <directory>
puck world federate <world>@<ip:port> <world>@<ip:port>... --output <directory>
puck world player <package|entry> --output <directory> [--extension <project>...] [--sign-in <file>] [--backend directx vulkan] [--target [profile@]WIDTHxHEIGHT...] [--no-bake] [--worlds-only] [--bake-seconds <seconds>] [--direct3d-agility] [--channel-url <url> [--channel-name <name>]]
puck world host build <package> --output <directory> [--extension <project>...] [--tls-front]
puck world host fetch <signed tree> --to <install root> [--source <url|directory>]
puck world host install | serve --silo <file> [--mcp <file>] [--extensions-dir <directory>] | tls --machine <file> | guard <request> | probe | request <method> <path> [--timeout-seconds <seconds>]
puck world caches produce <player folder> [--output <directory>] [--host <installed-host> | --to <directory>]
puck world caches status <world> --store <url|directory> [--backend directx vulkan] [--build <directory>]
puck world caches fetch <player folder> --store <url|directory> [--notes <file>] [--wait <minutes>]
puck channel push --tree <tree> --channel <name> --sequence <n> [--host <installed-host> | --to <directory> --signing-key <file>] [--validity-days <days>]
puck world release prepare <package-directory> --silo <silo.json> [--output <manifest>] --label <label> --source-revision <sha> --engine <sha256/payload-identity> --persistence-contract <name> --peer-protocol-contract <name>
puck world release status [group-file] [--json] [--host <installed-host>]
puck world release finalize [--host <installed-host>]
puck world release resume [--host <installed-host>]
puck world release deploy <package-directory> [--operation <id>] [--host <installed-host>]
puck world release rollback [--operation <id>] [--host <installed-host>]
puck world release checkpoint [--request <guid>] [--host <installed-host>]
puck world release restore <recovery-point> [--operation <guid>] [--discard-progress] [--host <installed-host>]
puck azure prepare-world-release [--output <package-directory>]
puck world release qualify <source-manifest> <target-manifest> <fixture-directory> --source-engine <install root> --target-engine <install root> --output <evidence-directory> [--steps <count>] [--document-directory <asset-layout>]
puck world release rehearse [<package-directory>] (--silo <path> | --install <install root>) [--extensions-dir <directory>] [--document-directory <directory>] [--mode scratch|durable] [--output <directory>] [--timeout-seconds <seconds>]
puck world probe <host> <port> <public-key-file>
puck wasm build
```

`artifacts capture` archives one build's compiled Release outputs with their
source identity so consumer jobs restore rather than recompile; `restore` extracts
that archive into place, and the two test sub-verbs run the archived assemblies
through the producer's manifest. `test-windows` runs each with the CPU selection
`puck affected` uses (`--filter-not-trait Category=Gpu`) and leaves out the laws
that read a build tree (`--filter-not-trait Category=BuildTree`), which a
restored archive is not. `--shard <index> --shards <count>` runs one zero-based
shard of the manifest, one per CI runner: the shards deal it round-robin in
ordinal order, so together they run every assembly exactly once. Without them
the one shard is the whole manifest. Each run writes its TRX report to
`artifacts/test-results`. `docs build` is described with [the `docs` family](#puck-docsthe-documentation-family). `bundle create` writes a stable
deployment manifest containing the source commit and every file's SHA-256.
`bundle verify` checks provenance, containment, hashes, and the complete inventory,
including hidden files.

`world federate` stages two or more named worlds as authorities that trust each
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
pinned-row and delta staging serves `benchmark --remote` and the canary's
federated legs (`FederationStaging`).

`world prepare` uses the engine's composer and validator to package a primary
world (its `.puck` source or `.world.json` document) and the neighbours it
references under canonical hosted file names; no reference may leave the primary
world's directory. The host release and the Azure release prepare the debug world,
`worlds/debug/debug.puck`, which production hosts as `debug`. It
rebases provider-declared asset paths from nested documents to the common worlds
directory; the image retains the neighbouring asset directories. `world probe` checks
QUIC reachability and the endpoint's expected public key; it requires QUIC support
and contacts the supplied host. `wasm build` exports the Rust guest variants
in `wasm/builds.json` through the addon loader's counted cache; its `dist` outputs
are ignored exports. `world prepare` also writes a prewarmed `derived` store into
its output, holding only what the prepared worlds reference: the AGB BIOS when a
machine of the `advanced-gaming-brick` engine takes the bundled firmware, each
Rust addon guest variant an addon row's module path names, and the map's ground of
each world that shows its map (a screen or HUD frame naming the `worldMap`
producer). That ground is derived from the field a World presents the world with
(`WorldPresentationField.Of`), over the lattice the map producer draws, so the
player's minimap reads it at its first boot. It takes the highland about five
seconds on twelve threads. A world whose field reads values no key names (a
sampled field) is skipped and named, and its player derives the ground. A world that references
neither needs no `clang`, `ld.lld` or Rust toolchain; one that does needs them at
prepare time. `prewarm --output <player>` prepares every BIOS and addon variant the
engine can derive, for a player executable directory; the artifact producer
runs it on the published World.

`world player` assembles the folder a consumer machine runs, one that never builds
from source, compiles a cartridge or cold-bakes. It publishes each `--extension` project into
`extensions/<name>/`, where the host discovers it (a hosted authority's sign-in
provider is one). `--sign-in` names the sign-in configuration the deployment the
build is for publishes (its `world-authentication.json`): the verb ships it in the
folder under that name, records its provider and the extension that contributes it
under `signIn` in `player.json`, and refuses the folder (exit 1) unless the folder's
extensions, or the engine's own, provide that sign-in, selected as a booting World
selects it. A player of the build then joins with
`--connect <host:port> --authentication-config-file world-authentication.json`. The verb then builds `Puck.World` in Release
with SPIR-V under the build lease and publishes it self-contained for this
machine's runtime, without the Direct3D 12 Agility SDK unless `--direct3d-agility`
opts the build into it and its licence duties ([vendor binaries](../decisions/runtime-and-delivery.md#vendor-binaries));
publishes the stub and the installer (`Puck.Launcher.Setup`)
self-contained, one file each, into `launcher/`; and ships only the packages the entry
reads. The argument is a package folder (its manifest names the entry) or a `.puck`
source or `.world.json` document inside one. The verb composes the entry's worlds
and records every file the composition reads through the compile door
(`CompileInputs`: each import, neighbour, library and asset); the package
owning a file is the nearest `manifest.json` at or above it
(`WorldPackageManifest.TryFindRoot`). It compiles the world sources among those
files into `worlds/` and copies every other file of those packages beside them
(`compile --tree --copy`), whole, since a document names files (cartridge
folders, fonts, tunes) that no compile reads; a package no read lies in is never
compiled, copied or validated, and `player.json` lists the shipped ones under
`packages`. A file the composition reads that lies in no package ships as itself.
`--worlds-only` stops after `worlds/`, with no engine publish, cache or boot, and
leaves the folder marked incomplete. The verb also exports the composed worlds' specialized shading kernels into
`derived/` as `world prepare` does, prewarms the AGB BIOS, the Rust addon guests
and the map grounds those worlds reference there (so a world that references the
first two needs the toolchains above), and prepares every file a machine of the
package can mount from its content folders into `cache/derived/`. It then boots
the published engine itself, windowed, with `--cache-dir cache`. Every boot
waits for its bakes to settle where it spawns and then at each spawn point the
world's documents author, posing the first body there (`body.pose spawn:<id>`),
so the residencies a place opens (a portal's far side, a screen's session) are
drawn too.

- **The fill**, once per `--backend`, runs with `--mesh-cache ladder`: it bakes
  every detail tier of every mesh those places draw, not only the tier its own
  view asks, so the tiers a target's window size, distance or memory budget
  asks are all in the store. It fills `cache/` with the baked meshes, compiled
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
`world caches produce` refuses the folder. A shipped cache is a warm start, so
a check that missed a tier or baked a group besides live geometry, which the
world makes as it runs (a mesh that reads an operand's pose or a sampled field
that moved, and the tiers asked of a field state the world then moved past)
and no cache can hold, still settles, baking what its cache lacks as a
player's machine does: each boot's `cacheWhole` says whether it did, and
`cacheMisses` lists what the cache lacked, which the verb prints. Settling and baking are read apart: a boot can
settle having baked, and can bake nothing while its detail still moves between
stored tiers under a memory budget. With `--no-bake` (a machine without a GPU)
one headless boot fills the device-free caches instead, and the mesh store
stays empty until `world caches fetch` fills it. The mesh store keys by the
bake's code and kernel bytecode, never the adapter. The driver's pipeline cache
is per adapter and is not shipped. A consumer starts the folder with
`--world worlds/<package> --cache-dir cache`. The verb writes `player.json` at
its first write (incomplete) and again at its end, and rebuilds only a folder
that holds one: everything but `cache/` is replaced, and the caches stay, since
each entry is keyed by its inputs and the code that derives it, so a rerun bakes
only what changed or was never baked. It prints each part's size and keeps each
boot's logs in `player-logs/`. Its `README.md` names how to install the build from
its channel: with `--channel-url`, the one command that downloads the installer
from `<url>/<channel-name>/<rid>/` and installs the channel's newest release.

`world caches` carries a baked mesh store from a machine with a GPU to a release
built without one ([the player channel](../decisions/runtime-and-delivery.md#the-player-channel)).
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
([CI](../development/ci.md#the-player-channel)); run it from the repository
root. `status` answers, with no device and without downloading a mesh, whether a
release of a build would find whole sets in `--store` (an `https` URL of a
channel tree, or a directory): it computes each backend's identity from
`--build` (absent, the tool's own build), plans the world argument offline,
reads only each matching manifest and compares its plan. It names each backend
that lacks a whole set and what to run in the job summary and as a warning
annotation, and exits 1; CI runs it on every Azure run, holding nothing. `fetch`
computes the same identities for a folder built with `--no-bake`, reads each
matching manifest from `--store`, refuses one that names another backend or
identity or lists an entry that is not one mesh file of the set, plans the
folder's own world offline and compares it with the set's recorded plan before
taking any mesh. It then keeps each mesh `cache/meshes/<identity>/` already holds
with its pin's bytes and fetches the rest, many at a time, each verified against
its pin; only when all have verified do they move in, and the files the set does
not list leave. A backend with no matching set, a set whose manifest holds no
plan, or a set produced for other groups holds the channel's publish; `--wait
<minutes>` first looks again each minute until that long has passed, so a set
the GPU machine is still producing is taken when it lands. A held publish writes
why and what to run into the job summary, `--notes` and the folder's
`README.md`, and exits 1. It records each backend's outcome under `caches` in
`player.json`; when every backend is whole, `--notes` writes a release-notes
line naming each set. Exit 0 every backend whole, 1 a set was held, a manifest
was damaged or a mesh could not be fetched, 2 an invalid folder.

`channel push` signs the release a `puck publish` tree holds and writes the tree
through a channel host: a deployment provider's installed host (`--host`, which
also keeps the root key), or a local mirror directory (`--to`, signed by the
`--signing-key` file, created on first use). It signs
`<tree>/<channel>/manifest.json` with a fresh issuing and application key vouched
for by the root, valid for `--validity-days` (at most the consumers' replay
horizon), writes the root's anchor as `<tree>/<channel>/trust.json`, then writes
every object the host lacks, the channel directory's other files, and the
manifest last. `--sequence` must exceed every sequence the root signed for the
application before. Exit 0 pushed, 1 the host failed, 2 an unreadable tree or
usage error.

`world release prepare` loads the validated silo inventory, requires one canonical
composed `*.world.json` output for every owner/world row, validates each beside
the silo's `documentDirectory` (the asset layout the documents run in, which the
package does not carry; a silo naming none refuses a relative asset path), and writes a
content-addressed manifest (`release.json` in the package directory unless
`--output` names another path) after hashing those definitions and the remaining
package artifacts. Stable owner/world identities and package paths are recorded
separately; authored `.puck` inputs are artifacts and are never treated as ready
definitions. New manifests require `puck.world.release.restore.v1` coordinator
support, including receipt-aware qualification and closed-group rewind enforcement.
Official preparation and bootstrap read composed published definitions, allowing
unfilled boot draws. Bootstrap retries compare exact published bytes, without
running those draws or comparing them with a newly initialized world.
Release operations select an installed `WorldReleaseHost` with `--host`, or require
exactly one installed host when no key is supplied. `Puck.Cli.Azure` contributes
the `azure` host and its `puck azure` command tree; see [deployment setup](../development/ci.md#azure-production-deployment).
`world release status` reads the managed group selected by that host. It reports the active and previous
releases, admission, rollback eligibility, pending phase, recovery scope, and next
operator action. Supply a saved group file for offline inspection; add `--json`
for the complete validated record plus the next action. A deployment without a
managed group is refused by name and returns exit code 2.
A release command that fails prints one `puck world release <subcommand>:` line and
returns exit code 2; cancellation returns 130. A deploy, rollback, resume, or
discarding restore that does not complete, or ends with the source recovered
instead of the target committed, returns exit code 1, as does a `qualify` whose
pair ran and failed a leg's claim. A failed or canceled mutation directs the operator to inspect `status`
and use `resume` for unfinished work. Neither an exit
code nor a lost response establishes whether the durable operation committed.
`world release checkpoint [--request <guid>]` captures a coherent recovery point
without stopping gameplay and prints its request ID, capture time, and world ticks.
It requires a managed closed group; older qualification captures without durable
boundary proof cannot be used for intentional rewind. `world release restore
<recovery-point>` previews the saved release and ticks against current durable
ticks. Add `--discard-progress` to explicitly rewind the entire group, and optionally
`--operation <guid>` to identify that operation. Current request receipts survive;
the same `status` and `resume` commands handle interruption. The implementation is
under local acceptance and has not been accepted on Azure.
`world release finalize` closes the current admitted rollback window with a
guarded group write; a deploy of the next release closes it the same way. It preserves gameplay, recovery history, and retained
artifacts. Repeating it after finalization succeeds without another mutation;
an uncommitted or closed deployment refuses. It uses the same configured Azure
group as `status`, and acquires the deployment controller lease before its write.
`world release resume` reads the configured group's pending operation and resumes
that exact source and target. It loads verified retained packages, the retained
deployment inputs (compute parameters and template, bootstrap script) from the
release content store, and a pinned Key Vault secret version holding only the
signing keys and the inputs' pin. It never substitutes the latest secret value or
the current checkout's template. Missing or conflicting retained inputs refuse before a worker effect.
A recovered source is reported as a failed deployment, not a successful upgrade.

`world release deploy` verifies the package, retains its files and versioned
deployment inputs, protects and pulls the exact source and target registry
digests, and runs qualification before entering the coordinator. A host whose
deployment declares its hosted data scratch replaces the hosted world instead
([the decision](../decisions/runtime-and-delivery.md#releases)): it qualifies the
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

`world release rollback` selects the retained predecessor, exports current source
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

`world release qualify` runs four isolated legs over a marked, coherent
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
`world release exercise <fixture-directory> [--steps <count>]` command belongs
to this isolated runner: it opens the fixture's own admission gate and advances
the normal silo simulation. Do not point it at a live store. These tests cover
the supplied states; qualifying new gameplay values still requires representative
fixtures that reach those values. Machine and addon state that the checkpoint
contract cannot capture rejects qualification.
Rollback and restore remain hosted maintenance operations
until their coordinator can perform the corresponding guarded storage and
admission transitions.

`world release rehearse [<package-directory>] (--silo <path> | --install <install root>) [--extensions-dir <directory>] [--document-directory <directory>] [--mode scratch|durable] [--output <directory>] [--timeout-seconds <seconds>]`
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
release package, or a `puck world prepare` output, which is packaged first under
one generated owner.
`--silo` names a built `Puck.World.Silo.dll`, its executable, or a host release's
`puck` (run as `puck world host serve`); the release's machine providers must be
installed where the silo looks (`--extensions-dir`). `--install` runs the same verb
through an installed host release's own CLI, silo, extensions and asset layout;
without an argument it rehearses the release's own composed worlds. Qualification
is not part of a rehearsal.

`world host build <package> --output <directory>` assembles a host release for this
machine's runtime: the CLI (which carries the silo) published self-contained at the
root, the stub and installer in `launcher/`, each `--extension` in
`extensions/<name>/`, every package the package's world reads (the shipment `world player`
plans) laid out under `worlds/<package>/` as authored, its composed hosted documents in the
primary package's directory (`worlds/official`, the silo's `documentDirectory`), the prewarmed
`derived/` caches beside the executable, and, with `--tls-front`, Caddy's pinned Linux release at
`tls/caddy`. `puck publish --app puck.world.host --channel server` turns it into a
release. `world host fetch <signed tree> --to <install root>` installs the tree's
payload for this runtime exactly as a hosting machine does: the installer the
payload carries, fetched by its pin, installs the signed manifest by its pin; it
prints the installed version's directory. The other `world host` verbs are what a
hosting machine runs from its install: `install` (its bootstrap, as root, with the
protected bootstrap on standard input), `serve` and `tls` (its services), and
`guard`, `probe` and `request` (the guest commands a deploying controller sends);
[the decision](../decisions/runtime-and-delivery.md#hosting-machines) describes
them.

Azure credentials, deployment ordering, and access restoration belong to
[`puck azure`](../development/ci.md#azure-production-deployment), which reaches these
verbs in process.

## `puck publish`—unsigned release-source trees

```sh
puck publish --app <id> --channel <name> --version <semver> --rid <rid> --input <built output> --output <tree> [--minimum-supported <semver>] [--notes <text>] [--rollout-percent <percent>] [--state-generation <n>] [--exclude <path>...] [--bootstrap <directory>]
```

Walks one runtime identifier's built output into a `puck.release.manifest.v1`
release-source tree: `<tree>/<channel>/manifest.json`, canonical and unsigned,
and every payload file under `<tree>/objects/sha256/<hex[0..2]>/<hex64>`.
`Puck.Launcher.Release.DirectoryReleaseSource` rooted at `<tree>` reads it as
written. `--exclude` leaves a file or directory under the input out of the
payload (a player build's `player-logs`, `cache/meshes-intermediates` and
`player-caches`). `--bootstrap` also copies one input directory's files to
`<tree>/<channel>/<rid>/`, the stable path a first install downloads its
installer from (a player build's `launcher`). Signing and upload belong to
`channel push`. An unreadable input or an unwritable output exits 2.

## `puck official`—the local official tree producer

```sh
puck official engine [--wait <seconds>]
puck official build --tree <dir> --channel <name> [--engine <AppBundle dir>] --worlds <package> [--allow-dirty] [--wait <seconds>]
puck official verify --tree <dir> --channel <name> [--expect-commit <hex>]
puck official serve --tree <dir> [--port 61102]
```

`engine` publishes the browser engine's AppBundle ahead of time to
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
admission and printed. `--wait` bounds the wait for the lease and headroom; a
refusal exits 2 and a failed restore or publish exits 1. Another command
admitted the same way takes `puck lease heavy --kind EnginePublish`.

Writes, serves, and verifies a `puck.official.manifest.v1` tree: the shipped browser-wasm
engine (the AppBundle `--engine` names, or without it the one `build` publishes
from its own checkout first, as `engine` does), the world schema bundle (the same `WorldSchema.Export`/`Bundle` path
`puck schema --bundle` uses), the authoring workspace (every package the
`--worlds` package's worlds read, named relative to the worlds tree that holds
the packages), the world documents it authors, every world the `--worlds`
package itself authors fully composed (each resolved through its whole imports
graph, parsed, migrated, validated, and re-serialized, the package manifest's
entry first and named as the manifest's `entry`, every other world one a visitor
opens on its own, such as the website's tables), every text font those worlds declare (published as a `font` asset
pinned by the sha256 of its bytes, so a page letters a table in the world's own font), and every off-disk asset a music/table/tune/patch row
references—all content-addressed under
`<tree>/objects/sha256/<hex[0..2]>/<hex64>` (the same layout `puck publish`'s
dry-run and `Puck.Launcher.Release.DirectoryReleaseSource` already read) and
hash-checked, so `verify` and a client both catch a mismatch
by name. `build --channel` requires one portable directory name, refusing roots,
separators, traversal and device names before writing the tree.
`build` refuses unless `puck schema --check` and `puck registry --check`
both pass, unless the engine was built with the schema the bundle describes,
and unless the worlds tree is clean (or `--allow-dirty` is given); a refusal
exits 2.

The engine and the schema bundle each carry the world schema's content
identity ([`puck schema`](#puck-schemaworlddef-json-schema)): the engine's build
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
(`worlds/debug/debug.puck`, the same world `world prepare`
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

No subcommand here uploads, signs, or drives a GitHub workflow—publishing a
signed release to a real channel is a separate, later concern.

---

## `puck shaders`—shader compilation

```sh
puck shaders cache prune --unused-minutes <n> [--cache <directory>]
puck shaders collect <directory>
puck shaders compare <expected> [<actual>] [--build [--cache <directory>]]
puck shaders compile <source> --output <directory> [--name <name>] [--toolchain <directory>] [--stage compute|vertex|fragment] [--entry <name>]
puck shaders generate [--check]
puck shaders interface <source> [--write] [--echo]
puck shaders loop-weight <file>... [--toolchain <directory>]
puck shaders package <source> --output <directory> [--root <directory>] [--toolchain <directory>] [--cache <directory>] [--json]
puck shaders pipeline <source> [--inspect] [--toolchain <directory>] [--cache <directory>]
puck shaders specialize <world> [--tree <directory>] [--target dxil|spirv] [--cache <directory>] [--includes] [--compile] [--serial] [--profile <directory>] [--edit-probe] [--output <directory>] [--set]
```

`compile` writes SPIR-V and DXIL for one HLSL source stage; `--entry` names its
entry point and defaults to `main`. `pipeline`
loads a `puck.render.graph.v1` graph document or reads a one-off shader as a one-pass graph,
validates its resource graph, and compiles every planned pass. `--inspect`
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
if the edit changes anything other than that program's three outputs.
With `--compile`, `--output` writes one directory a program: the deployed
kernels with that program's specialized kernels in their place, which
`puck kernel-statistics --directory` reads, and the program's generated
`sdf-shade.hlsli`, the HLSL those kernels were compiled from. `--set` plans one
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
([CI tooling](../development/ci.md)), the binding contract's cross-host gate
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
the model and its first differing line; CI runs it beside `puck schema --check`.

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
break, and nothing wider. `--merge-base <revision>` takes the base as the merge
base of `HEAD` and that revision instead, so the commits a target branch gained
after the branch left it are never read as the branch's change; diffing against
the target's tip would count them. `--since` and `--merge-base` each name the
base, so passing both is refused. `--json` writes the plan as one JSON object
per line: what was compared (`changed`, `against`, `everything`), then each
chosen item's `kind` (suite, test, canary, canary-check, docs-links,
baseline), `name` and the `command` the gate runs for it.

- **Suites** follow the project graph. A changed project chooses its own suite
  and the suite of every project that references it, transitively, counting a
  build-order-only reference such as a test that launches `Puck.World`. A file
  no project owns, such as a test data directory under `tests/`, chooses the
  projects whose sources name that directory, spelled by its first two
  segments such as `experimental/tests/Puck.World.Verdicts` or `worlds/parlor`. A file a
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
- **Worlds**: a changed `.puck` source that declares `test` blocks is run with
  [`puck test`](#puck-testtest-worlds).
- **Documentation**: a changed page of the documentation corpus, a C# change
  under `src/` or `tests/` that is not trivia alone, or any deleted file
  prints a `docs-links` line and `puck docs links`, which `--run` runs over the
  whole corpus ([`docs links`](#docs-linksthe-documentation-rot-check)).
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
  that canary's strict load/list check. Every other JSON field remains in the
  comparison, including nested assertion names and text. The plan prints
  `canary-check <id>` and the shared `puck canary --list <id...>` command;
  `--run` executes it without building or booting a World. Invalid prose still
  fails strict loading. An execution or verdict field change chooses the run.
  These rules leave the gate's repository checks intact: format
  for changed C# sources, and docs citations in the GPU gate. JSON manifests are not formatter inputs.
- A restore lock (`packages.lock.json`) reaches its own project's
  suite alone, never the projects that reference it, and every canary only when
  its project is one the World is built from. Build infrastructure reaches every
  suite, and every canary only when the file is an input of the World build: one
  of the paths the World build key hashes (`WorldArtifactClosure`), which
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
  `Puck.slnx`) chooses every suite. Prose, `.claude/`, `editors/` and
  `experimental/` choose nothing.

The plan names each choice:

```text
suite Puck.World.Tests
test worlds/debug/debug.puck
canary pipeline-ink
```

A `test` line is a `.puck` source run with `puck test`.

Each `baseline <artifact>` line is followed by its exact
`puck baselines <artifact> --check` command. The gate owns these checks;
`affected --run` does not run them a second time.

`--run` first strictly loads and lists the prose-edited manifests, then builds
the chosen suites once, in one build over a solution filter of exactly those
projects, then runs their CPU tests (`--filter-not-trait Category=Gpu`) side by
side on that build, then `puck test` on the chosen worlds,
and exits 1 when any of them fails. At most `--suite-jobs` suites run at
once (default: a quarter of the logical processors). A heavy suite
(an assembly in `HostProcesses.HeavyTestAssemblies`) starts first and holds
the shared `heavy` lease through host admission and its whole run. Admission
also samples unleased heavy processes and memory/disk headroom
(see [`puck gate`](#puck-gatethe-change-scoped-gate)). Each suite prints one verdict line with its wall time
as it ends; a failed one follows it with its whole report, each failed test
with its message and stack, and a failed build prints its errors and runs no
suite, so the log `puck gate` keeps names every failure. `--gpu`, which needs
`--run`, then runs the chosen canaries, up to `--gpu-jobs` legs on the GPU at
once: they boot real Worlds, so they run only when asked for, on a machine with
no competing build or GPU work.
[`puck gate`](#puck-gatethe-change-scoped-gate) runs this step on the
candidate's own CLI.

## `puck gate`—the change-scoped gate

`puck gate` is the batch qualification for a branch. It reads the change
against the merge base of `HEAD` and `--merge-base`, which is required:
the branch the change lands on is the caller's to name, since no default
could know it. The plan runs serially in this order:

1. `locks`: `puck locks --check`, run by the gate's own CLI before anything
   builds: `dotnet restore Puck.slnx --locked-mode --force`, reporting by name
   each project whose `packages.lock.json` no longer matches it or that has none
   ([`puck locks`](#puck-locksrestore-lock-files)). It writes no lock file. A
   failure stops the gate, since the build after it restores nothing.
2. `build`: `dotnet build Puck.slnx -c Release -nodeReuse:false --no-restore -v q -nologo`.
   A failed build stops the gate before it can use stale binaries. The build
   restores nothing, so no unlocked restore can rewrite a lock file the first
   step passed; CI pairs the same locked restore with a `--no-restore` build.
3. `bootstrap`: `dotnet build src/Puck.Azure.Resources/bootstrap.cs -c Release --disable-build-servers -v q -nologo`,
   the compile CI runs over the Azure bootstrap [C# file app](../development/contributing.md#c-file-apps).
   A file-based build reads `-nodeReuse:false` as its project, so it takes the
   SDK's switch instead, which leaves no build server behind.
4. `copy CLI`: copy the freshly built CLI into the run's own directory.
   Subsequent puck steps use this candidate copy.
5. `affected`: `puck affected --merge-base <merge base> --run --suite-jobs <n>`
   for the selected suites, side by side, and worlds, and `puck docs links`
   when the change reaches the documentation corpus. The gate's
   `--suite-jobs` sets the bound.
6. `format`: `puck format --check --file-list <file list>` over changed C# and
   `.puck` sources; skipped when no such source changed.
7. `schema`: `puck schema --check`.
8. `architecture`: `puck architecture --check`.
9. `registry`: `puck registry --check`.
10. `vocabulary`: `puck vocabulary --check`.
11. `verbs`: `puck verbs --check --headless-only`, which boots the headless World and fails on a console verb
    the catalog lacks or records with another bindability or audience.
12. `shaders generate`: `puck shaders generate --check`.
13. `wasm-stdlib`: `puck wasm-stdlib --check`.
14. `branding`: `puck branding --check`.
15. `baselines browser-parity`: `puck baselines browser-parity --check` when reached.
16. `affected canaries`: `puck canary --gpu-jobs <n> <canaries>` for the selected canaries, side by side, only with `--gpu`.
17. `Puck.World.Tests`: device suite, only with `--gpu`.
18. `Puck.DirectX.Tests`: device suite, only with `--gpu`.
19. `Puck.Vulkan.Tests`: device suite, only with `--gpu`.
20. `Puck.Platform.Windows.Tests`: device suite, only with `--gpu`.
21. `docs citations`: `puck docs citations`, only with `--gpu`.
22. `verbs windowed`: `puck verbs --check`, the full catalog check over a headless and a windowed World, only with `--gpu`.

The device suites run `dotnet test --project <suite> -c Release --no-build` over the
solution build's binaries, as affected's suites do, since Microsoft.Testing.Platform hands
MSBuild switches to the test application, which refuses them. Each selects its device laws
with `--filter-trait Category=Gpu`, the trait GPU001 holds every class that opens a device to.
Each test application already runs its device laws one at a time: every class carrying
the trait joins one collection that disables parallelization
([Contributing](../development/contributing.md#device-laws)). Affected's CPU runs
take the complement, `--filter-not-trait Category=Gpu`. One list
holds that selection (`GatePlan.DeviceSuites`). A law walks the complete
root command tree: every `--check` command has a step or an explicit reasoned
exclusion beside the plan. Another law holds this ordered list and help to that
plan.

Each baseline declares its owning test project and the data globs its tests read
outside that project's reach. The affected map selects the checks against the
same merge base as the suites. The gate runs each reached baseline once, after
the repository checks and before the selected GPU commands. The completeness
law requires every baseline check to have a baseline step.

Before the solution build, affected run, each baseline check, selected canaries,
each device suite, each counters
workload and citations, admission uses
[`puck host load`](#puck-host-loadadmission-lines-for-the-machine)'s default
thresholds in-process. Memory and disk decide: every heavy step waits while free
memory is under the pressure threshold or the step's own expected peak does not
fit in free memory above it, and while free disk is under its pressure threshold
(10 GB), since running out of either is what fails a build or a heavy suite. CPU load only slows a step, so it is advisory: a step admitted while the
CPU is over the capacity threshold (50%) runs, and the gate prints the load it
ran under; the gate never waits or refuses for CPU alone. A step that opens a
device (the canaries, each device suite, counters and citations, the steps that run only with `--gpu`) also waits while the GPU's video memory is full beside another working device holder; the
build, affected run and baseline checks run no `Gpu`-trait test and never wait
on a GPU holder. A heavy suite (an assembly in `HostProcesses.HeavyTestAssemblies`, whatever its filter) also
waits for admission before taking the same `heavy` lease as `puck lease heavy`
for execution. It reserves on a fresh, nonwaiting reading under that lease;
lost headroom parks the same ticket without serving the lane. A validated ancestor lease admits one child lease at a time;
nested runs do not wait on their parent and siblings remain exclusive. Unleased
heavy processes still hold capacity back. A step with what it needs admits immediately. Otherwise the
gate reports waiting on stderr, naming the holder again when it changes, samples
every ten seconds, prints a still-waiting line after ten silent minutes, and
reports when capacity returns. A step waits at most thirty minutes and a heavy
suite at most two hours, since a full `Puck.World.Tests` under load takes up to
half an hour and a gate can queue behind two; expiry refuses the remaining run. Completed child processes do not hold admission; builds and
reusable MSBuild nodes are not GPU holders.

A failed build or CLI copy stops the gate. Other failed steps allow later checks
to run. Checks write nothing.
`gate.log` keeps every step's full output. Beside it, `gate.steps` flushes a line
at each start and exit, naming the step, its exit code (`-` until it exits),
elapsed whole seconds and an ISO-8601 UTC time from the CLI host's clock. The
console summary names both files. The CLI copy and format list are removed. Each
step's console verdict carries its wall time (`gate: schema passed (3s)`), the
canary step echoes each canary's `PASS`/`FAIL` verdict as it lands, and a wait for
host capacity names what holds it back: the process holding the GPU, named again
when it changes, or the CPU and memory reading.

Run from a CLI copy outside the checkout, because the build rewrites the
CLI project's own Release output. GPU work runs serially on a machine with no
competing GPU work.

Exit codes: 0 every step passed, 1 a step failed, 2 refused (invalid record,
missing merge base, admission timeout, or a CLI running from the checkout).
## `puck host load`—admission lines for the machine

`puck host load` reports whether the machine an agent runs on has room for more
work and whether its GPU is in use. It prints lines, each carrying the CPU
figure, free memory, free disk on the working directory's drive and the
number of MSBuild nodes left running for reuse:

```text
GPU idle cpu=<percent> freeRAM=<GB> freeDisk=<GB> reuseNodes=<count>
GPU busy (<process> <pid>) cpu=<percent> freeRAM=<GB> freeDisk=<GB> reuseNodes=<count>
PRESSURE <reason> cpu=<percent> freeRAM=<GB> freeDisk=<GB> reuseNodes=<count>
CAPACITY cpu=<percent> freeRAM=<GB> freeDisk=<GB> reuseNodes=<count>
```

`--json` writes one JSON object per reading that prints a line instead: `at`,
`cpuPercent` (the window's mean), `freeRamGb`, `freeDiskGb`, `commitPercent`,
`commitChargeGb`, `commitLimitGb`, `starts` (PID, kind, private GB, private working set,
working set, the resident figure admission judged, and readiness), `demands` (headroom, free
RAM, own peak, growth, total need, private working-set peak, growth and need, working-set
peak, and commit and RAM coverage by kind), `reuseNodes`, `gpuHolder`, `heavyTestHolder` and
`admission`; a figure the platform did not report is `null`. Text readings add the same
per-kind admission demands and running starts after each transition.
A demand line's `admitted` is the memory decision a start of that kind gets: its private
bytes (expected peak plus the growth running starts have left) fit the commit headroom
with the commit reserve left over (`commit-covered`), and its private working set (the same
sum in privately resident memory, `privateResidentNeed`) fits free RAM with the pressure
floor left over (`ram-covered`). The line also prints the kind's expected whole working set
(`workingSet`, `unmeasured` before the first observation), which admission reports and never
judges: the difference is clean mapped-file and image pages the system shares and reclaims,
so a refusal can be read against both. The expected figures are this machine's own: each
kind of start (a windowed World also by backend and by warm or cold mesh store) keeps its
last ten observed peaks under the lease root. Cold windowed bakes use the largest recent peak.
Other starts use their high percentile. A ready World records its peaks before an interactive
shutdown. Until a kind has a record its private bytes
are the World's memory budget here (three quarters of installed memory, at most the
large-machine figure) and its private working set is 0.7 of that, held to the free memory
the idle machine leaves above the pressure floor, so a kind never measured still runs on a
small machine, while commit and a start beside running ones are judged by the whole guess.
A start whose measured need does not fit is refused. A `start` line prints each live start's private bytes,
private working set, working set and the figure admission judged for it (`judged`). The
capacity lines judge CPU, commit headroom against its reserve and pressure, and device
admission separately checks GPU ownership.

- `GPU busy` or `GPU idle` appears at the first reading and on every change
  after. GPU work is the World (`Puck.World` or `Puck.World.dll`) when its
  arguments open a device, or a test host for an assembly in
  `HostProcesses.DeviceTestAssemblies`, whose
  device laws open the GPU, when its arguments can select a `Gpu`-trait test.
  A CLI verb is never GPU work itself: the World it starts holds the device,
  under the GPU lease its World launch takes. `puck host load --help` prints the
  device-law list as the code holds it.
  A run carrying affected's CPU selection, `--filter-not-trait Category=Gpu`,
  opens no device whatever else it filters, so it counts no GPU work; a run
  with no such exclusion, or one reading a response file (`@file`), counts.
  Builds, restores, MSBuild nodes, compilers and
  shells never count, whatever project they name, and the verb never counts
  itself. The classifier uses the running executable or managed entry assembly;
  a `dotnet run` wrapper does not count; its World child counts once it starts.
  Canary `--list` and `--plan`, `counters compare`, and help count no GPU work.
- Each line also carries `commit=<percent>` where the platform reports a commit
  limit: the commit charge as a share of that limit. Windows reads the memory
  status's page-file total and what is left of it; Linux reads `Committed_AS`
  and `CommitLimit`, and only under strict overcommit (`vm.overcommit_memory` 2),
  since the kernel enforces no limit otherwise.
- `PRESSURE` appears when free memory falls under `--pressure-ram` or free
  disk under `--pressure-disk`, and again when those reasons change.
- Otherwise `CAPACITY` appears when the CPU mean falls under `--capacity-cpu`
  and the commit headroom at or above `--commit-reserve` percent of the commit
  limit (default 10: allocation fails at the limit while physical memory is
  still free, and builds charge commit that admission does not predict), and `LOADED` when that ends without
  pressure. Both wait for a full CPU window. `PRESSURE` wins over `CAPACITY`
  within one reading.
- Each line marks a transition: while a state holds, `--watch` prints nothing
  more, so a watcher sees each change once.

The default thresholds scale with the machine (`HostLoadThresholds.For`).
The memory threshold is a fraction of the installed memory, rounded up to whole
gigabytes: pressure begins when free memory is below one eighth of it. No fixed
amount of free memory or of commit gates a start. A start has two needs. Its
private working set (its expected peak of privately resident memory plus the growth
the running starts have left in it) must fit in free memory with the pressure floor
left over (`HostLoadThresholds.PhysicalCovers`). Its private bytes (its expected commit
peak plus the running starts' private-byte growth) must fit in the commit headroom
with the commit reserve left over (`HostLoadThresholds.CommitCovers`; the reserve
is 10% of the commit limit, `--commit-reserve`). The two are not the same
quantity. Private bytes are commit, which includes memory a process has reserved and
never touched and, on a driver that mirrors device memory into the process (NVIDIA's
Direct3D 12), a commit byte for every device-local byte with no physical page behind it;
judging free memory against private bytes would refuse every windowed start on an idle
32 GB machine. The whole working set overstates the need too: it counts the clean pages of
mapped files and images (NVIDIA's shader disk cache alone is a few hundred megabytes to a
gigabyte of a Direct3D 12 process), which other processes share and the system takes back
under pressure. The private working set (`Puck.Hosting.HostMemory.PrivateResidentBytes`: on
Windows the process's private working set, a driver's write-combined host views included;
on Linux `RssAnon` plus `RssShmem`) is what a start holds that only paging gives back. A
reading that cannot split residency judges the whole working set instead, and one with no
working set the private bytes. Free memory is what the operating system can hand out
without writing to disk (Windows `ullAvailPhys`, the sum of the standby, free and
zero lists; Linux `MemAvailable`), so reclaimable cache already counts. Commit is
the hard limit and physical memory short of a start makes every process page, so
the first is judged against the headroom and the second against the pressure
floor. Capacity also needs idle logical processors for the
work being admitted: three, but never fewer than 40% of them nor more than half.
Free disk below 10GB is pressure on every machine, because a build writes the
same outputs whatever the machine's size. A hypothetical machine with 16GB and
six logical processors therefore has capacity with CPU below 50% and is under
pressure below 2GB. Options override these
defaults, and `puck gate` and `puck affected` admit their heavy steps, `puck lease heavy`
and `puck lease gpu` their commands, and the MCP server's `puck_world_start` its World
(a windowed World as a device step, a headless one as an ordinary step) by the
same machine thresholds, through one admission (`HostAdmission`). A start waits
without an exclusive resource hold; leased starts retain their ticket while waiting,
then reserve on a fresh, nonwaiting reading under the lease. A machine that cannot report its installed memory is
judged as a 16GB one. The [orchestration skill](../../.claude/skills/orchestration/SKILL.md)
documents what an agent does on each line. `reuseNodes` counts MSBuild nodes a build or restore left running because
it ran without `-nodeReuse:false`.

Without `--watch` the verb takes one reading over one second, judges that
reading's own CPU figure, and exits. With `--watch` it reads every
`--interval` seconds (default 10) until cancelled, judges the CPU mean over the
last `--window` readings (default 6), and prints a line only on a transition,
so its output works as an event stream for a monitor. The readings are cheap
operating-system queries: kernel CPU time, the memory status, the process list
and each process's command line on Windows, and `/proc` on Linux. The verb
starts no process and is never itself heavy or GPU work.

Thresholds must be finite and nonnegative; `--capacity-cpu` must be at most 100.
A `NaN` CPU or memory reading cannot produce `CAPACITY`; a failed CPU reading
stays in the mean until it leaves the window.
An unreadable process command line cannot identify a managed entry assembly or
CLI verb; a recognizable World apphost still counts by name. Test hosts run
under `dotnet`, never their apphost, so a device-test run is recognized only
from its command line.

Exit codes: 0 done, 2 refused (invalid thresholds or an interval or window below
1), 130 cancelled.

## `puck host heap`—the large object heap of another process

`puck host heap --pid <pid> [--min-mib <n>] [--depth <n>]` names the large object heap's
tenants of another .NET process from the runtime's own heap dump, the technique
`dotnet-gcdump` uses. The CLI opens an EventPipe session on the target's
diagnostics port with the runtime provider's heap-collect and heap-dump
keywords; the runtime runs one blocking full collection with every managed
thread suspended and writes each live object and root to the stream, which the
CLI reads. The target pays the collection's pause and nothing else, so no World
carries the trace-parsing package. The report starts with the large objects'
totals (objects of at least 85,000 bytes), then one `tenant` line per type and
first holder, largest first, for every tenant of at least `--min-mib` MiB
(default 4), with its bytes and its largest object's; the holder is the type of
the first referrer found, or the kind of root that keeps it. `--depth` (default
1) names that referrer's own first referrers too, as a chain `A <- B <- C`, so
an array a list or a record holds is traced to the type that keeps it. Reading the stream takes seconds on a heap of a few
gigabytes, and the pause shows as one long frame in the target's `host.frames`,
so the verb never runs during a frame-time reading. A World's process id comes
from `puck_world_start`.

Exit codes: 0 done, 2 refused (the process exposes no diagnostics port or the
runtime wrote no dump).

## `puck host allocations`—what another process allocates, by stack

`puck host allocations (--pid <pid> [--seconds <n>] [--output <file>] | --trace <file>) [--thread <id>] [--from <s>] [--to <s>] [--focus <text>] [--top <n>]`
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
its outermost engine frame (the host loop, a bake worker), every gen2
collection and every pause of 50 ms or more with its reason, then the bytes by
type, by call site (the innermost engine frame, so a collection's growth is
charged to the code that added to it) and beneath each engine frame.
`--thread` reads one thread (an id the thread lines name), `--from` and `--to`
read a window in seconds from the trace's start (the collection lines' `at-ms`
over 1000) to look at one stall, and `--focus` keeps the ticks beneath an
engine frame naming the text and lists the `path`s of callers from it outward.
The target pays only the sampling, so a recording can run beside a
`puck benchmark` route; its figures are counts, never timings.

Exit codes: 0 done, 2 refused (no diagnostics port, or the trace could not be
read).

## `puck host samples`—where another process's threads spend their time, beneath a frame

`puck host samples (--pid <pid> [--seconds <n>] [--output <file>] | --trace <file>) [--thread <id>] [--focus <text>] [--depth <n>] [--leaves <n>] [--from <s>] [--to <s>] [--top <n>]`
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

## `puck laws prove`—a law against its fix

`puck laws prove <law>` shows that a law fails without its fix and passes
with it, and prints the evidence for the commit that lands them. The law is a
test name of dotted identifiers, `Class` or `Class.Method`, matched anywhere in
each test's fully qualified method name (`--filter-method "*<law>*"`); its project is the test project whose sources
declare that class, or `--project`.

Repeat `--also-law <Class[.Method]>` to prove independent selectors in that same
project against one withheld fix. Each side builds the project once, then runs
each selector separately against those binaries with its own report. Every
selector must execute at least one test and fail without the fix; a failure in
another selector cannot supply its evidence. The restored side must run the same
tests for each selector and pass them all. Duplicate or overlapping selections,
different owning projects, skipped tests and incomplete reports are refused.
Use separate proofs for different projects or mutations that mask each other.

The fix is one of:

- `--fix <revision>`: the commit's first-parent change, reversed three-way
  over `HEAD` on every path it changes outside `tests/`, so a law the commit
  adds stays in place. The commit must be in `HEAD`'s history. `--file-list`
  narrows the reversal to the listed paths, which the commit must change.
- `--file-list <json>` alone: the working tree's uncommitted change to the
  listed paths, each put back to `HEAD` (a path `HEAD` lacks is removed).

The proof never touches the working tree. It keeps one persistent proof clone
per repository under `law-trees` in the [per-user Puck
directory](../development/contributing.md#per-user-directory), in a subdirectory
named by the first 16 hexadecimal digits of the SHA-256 of the repository's common
Git directory (`git rev-parse --git-common-dir`, case folded on Windows), so every
worktree of one repository shares one clone. The name is short because the
clone's own build writes deep paths (the Azure Functions worker extension builds
under `obj`), and Windows refuses a copy past 260 characters unless long paths
are enabled. The clone is made from that common Git
directory and shares its objects through alternates; it is never a worktree
and never registers in the caller's worktree list. Leasing a clone stamps its lease
and keeps it and the most recently leased other clone, removing the rest once
their own leases can be taken, so a clone another proof holds stays and the clone
of a repository that is gone ages out.

Each proof fetches the caller's `HEAD` by object id, checks it out detached,
removes untracked files Git does not ignore, and mirrors the caller's
uncommitted and untracked files. Ignored managed build outputs stay in the clone at
the paths where MSBuild produced them. Nothing copies or links the caller's
`obj` or `bin`. The clone's ordinary shader build reaches the same default
per-user shader cache as the caller. Valid entries with matching closures,
options, and toolchain publish without DXC; missing or invalid entries compile
([freshness](shaders.md#freshness)). A cache override passed only to the caller's
build is not forwarded to the proof. Git rewrites changed
tracked files; unchanged files retain their timestamps, so MSBuild's ordinary
incremental checks apply.
Each native proof build uses one MSBuild node (`-m:1`), disables build servers
and forbids node reuse. Shader compiles still run on the cores MSBuild grants.

There the proof withholds the fix, builds the law's project in Release and
runs the law, which must fail. It then restores the fix, builds and runs
again, and the law must pass. Rewritten inputs are touched newer than the
tree's outputs before each build, including after restoring the fix. Each
side builds only the selected project's dependency closure, never the
solution, once for all tests the law name selects. Outcomes come from the test run's
TRX report together with the process's completion verdict. A run that selects
no test, skips a selected test, aborts or executes different tests between legs
is refused. Both legs execute the same tests, and every selected test must
finish with a passed or failed outcome; an explicit test the run did not opt into
was never selected. Caller Git hooks are disabled, and
projects outside the proof tree and links in it are refused.

An exclusive lock file beside the clone leases it for the whole proof. A
concurrent proof immediately falls back to a fresh detached scratch worktree
and reports the cold build on standard error. A missing or corrupt clone,
or one whose origin names another caller, is recreated cold. If the cache
cannot be opened or repaired, the proof also uses the scratch fallback.

A failed build naming a corrupt reference assembly with `CS0009` can retain
an interrupted build's `obj` output. The proof runner and CLI project builds
keep that first failure in a `reference-recovery.build.log`, remove only the
diagnosed `obj/.../ref` or `refint` directories inside their build tree, and
retry once within the original build deadline. Outside paths, links and
assemblies with readable managed metadata refuse recovery. A retry that fails
remains a failed build, and no test runs against it. Proof work counts include
both attempts; a missing or malformed report from either attempt refuses the
proof even when its retry builds successfully.

Cancellation kills and waits for the active child process before cleanup.
The persistent clone survives success, refusal, exceptions and cancellation;
per-proof scratch holds results, build counts, patches and the empty hooks
directory and is removed on every outcome. A fallback worktree and only its
own registration are removed too. Git operations enable long-path support
for that command alone. Cleanup never prunes another worktree's registration.
A cleanup failure is reported on standard error with the failed operation and
scratch directory;
files or the proof's registration may remain. Cleanup never changes the exit
code, which reports the proof, even if standard error cannot receive the warning.

Each side reports this stable work-count line on standard error (the second
side says `with the fix restored`):

```text
laws prove: built with the fix withheld: <n> project(s) compiled, <m> up to date, <t> target(s)
```

Counts come from MSBuild events across the selected closure, including restore.
A compiled project executes a C#, F# or Visual Basic compiler task; an
up-to-date project skips `CoreCompile` because its outputs are current and
executes no compiler task in any of its target frameworks. Projects are
counted distinctly, and targets count executions, excluding skipped targets.
A failed build's partial counts do not establish a proof. A successful build
without a valid count report is refused.

```text
Law: BackgroundBuildLawTests (tests/Puck.Hosting.Tests/Puck.Hosting.Tests.csproj)
Withheld: <commit> hosting: keep a canceled build's source alive until its callbacks finish
  docs/reference/hosting.md
  src/Puck.Hosting/BackgroundBuild.cs
Without the fix: 1 of 3 failed
  Puck.Hosting.Tests.BackgroundBuildLawTests.CancelKeepsACompletedBuildUntilItsCallbacksFinish: Assert.True() Failure
With the fix: 3 of 3 passed
```

A law that passes with the fix withheld cannot fail and exits 1, as does one
that fails with the fix in place. A build that fails in either phase is
refused with its errors, never read as the law failing: when the law itself
calls what the fix added, narrow the withheld paths with `--file-list` to the
change the law judges.

Exit codes: 0 proven, 1 cannot fail or fails with the fix, 2 refused (a build
failed, the test run cannot be judged, or the fix cannot be withheld), 130
cancelled after cleanup.

## `puck canary`—real-World behavioral proofs

While the debug world is the one live world, the canary fixtures are quarantined under
`experimental/` apart from `tests/Puck.World.Canaries/self-update`, and the verb is
not run ([quarantined gates](../plans/open-items.md#quarantined-gates) judges
each gate on its merits).

`puck canary` is deliberately narrow: it runs deterministic stdin-driven
behavioral proofs that fit a strict transcript vocabulary. Every manifest owns
a positive leg and an executable discriminating leg; both start from fresh
state, and the positive observation must turn red under the discriminator while
the declared opposite observation holds. The runner resolves one `Puck.World`
build for the checkout's current sources and runs every leg against that exact
artifact (see [where the World artifact is built](#where-the-world-artifact-is-built));
`--world-artifact <dll>` runs every leg on the named entry assembly instead and
builds nothing. `--debug-layers` boots every leg that names a backend with its
backend's validation layer and fails a leg whose stderr holds a validation
message or never says the layer is live. The runner keeps stdout and stderr
separate, closes stdin after the script, adds `wire.errors` and `quit` after it,
enforces per-leg and whole-suite budgets, and kills the process tree on timeout.
A leg that cannot exercise its environment (no usable device, a missing shader
tool) is **unsupported**, not failed, and a selection with an unsupported proof
exits 2. A script whose timing matters states it with `world.wait`.

The manifest format (boot shapes, relaunch, packages, federated authorities,
assertions and their vocabulary) is owned by the loader in
`src/Puck.Cli.Harness/Canary`, which `puck canary --list` runs strictly over any
manifest without building or booting. Read the loader and its laws, not a copy
of them here.

Legs run concurrently under two bounds. `--jobs` bounds the World processes
running at once; the default is the logical processor count. `--gpu-jobs`
bounds the legs on the GPU at once, a windowed or offscreen leg or one that
requires `gpu`; the default is 4. Every leg runs in its own run directory,
state directory and loopback endpoints, so legs side by side share nothing they
write. A manifest that declares `"exclusive": true` runs each of its legs alone,
before every other leg. The first Ctrl+C kills every World process the runner
started, starts no further leg, and exits with code 2.

```text
puck canary                         run the automatic set (headless, no environmental requirements)
puck canary <id> ...                explicitly run named proofs
puck canary --all                   explicitly run every proof; does not change automatic eligibility
puck canary --list [id ...]         strictly load and list named manifests, or all when unnamed, without building or running
puck canary --capability <class>    filter automatic/headless/windowed/offscreen or an environmental requirement
puck canary --merge                 run the merge gate: the automatic set plus every proof requiring gpu
puck canary --backend <name> ...    run every backend-declaring proof on vulkan or directx only
puck canary --jobs <n>              run at most n World processes at once (n ≥ 1)
puck canary --gpu-jobs <n>          run at most n legs on the GPU at once (n ≥ 1)
puck canary --plan                  print a selection's counts without building or running
puck canary --plan|--list --json    the plan or the listing as one JSON object per line
```

Each leg runs in its own run directory under the temporary directory, which
the leg's `canary <id> <leg>: transcripts <path>` line names. A proof that
holds deletes both legs' directories once its report prints; a proof that fails
keeps both and names each with a `run directory kept:` line, as does a run that
stops before every proof reported (see [Conventions](#conventions)). The run's
shader packages follow the run's verdict the same way. A selection, or the
plan of a named selection, that names no proof is refused before anything is
built; the plan of an empty automatic set is a notice.

`puck canary --merge` is the merge gate. The automatic set alone skips every
offscreen GPU proof, because each requires `gpu`; `--merge` runs the union of
the automatic set and `--capability gpu`, each proof once, in authored order.
Like the automatic set and `--all`, a merge run fails when a manifest was
skipped as unreadable.

`--plan` counts a selection from its manifests alone and prints it without
building or running anything: one line per proof, then the legs (alone, on
the GPU, and headless), the World boots, the processes the run would start for its legs,
the builds, and the summed per-leg timeouts. Every value is a count of the
manifests, so the output is the same on every machine, and a GPU selection can
be costed on a machine without a GPU.

The selection forms are mutually exclusive and every execution selection must
be nonempty. `--jobs` and `--gpu-jobs` combine with any of them, `--plan` with
any but `--list`, and `--backend` with any but `--merge` and `--list`.
`--backend vulkan` or `--backend directx` runs every backend-declaring proof on
that backend alone; omitted, both run. A selection with an offscreen or windowed
proof first warms the engine's pipeline cache once per backend
(`CanaryCommand.WarmSeconds`), so no leg builds the engine's pipelines on a cold
driver inside its own timeout; a warm boot that fails fails the selection with
exit 2.

Exit codes are 0 for all proofs held, 1 for an observed proof failure, and 2 for
usage, manifest, build, or infrastructure refusal, including an unsupported
environment.


### Where the World artifact is built

`puck canary`, `puck counters`, `puck test`,
`puck docs citations` and the MCP adapter's `puck_world_start` boot the Release build of `src/Puck.World`. They share one store of these builds, one
per source state, and build only when the store has no build for the
checkout's current sources. A second run over an unchanged checkout builds
nothing. `puck test --world-artifact <dll>` and `puck canary --world-artifact
<dll>` bypass the store and launch the named entry assembly as given, which is
how `puck qualify` runs canaries on a published package, or how a run boots a
build made some other way.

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
[per-user Puck directory](../development/contributing.md#per-user-directory):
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

On a miss, the run publishes the World into a sibling directory of the store
and renames it into place once the publish succeeds. The closure builds into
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
[checkout build rules](../development/contributing.md#build-output-and-hard-links)
for a hand build. A World started from the checkout's
`bin` (`dotnet run`) holds those assemblies open, so a store build of the same
checkout fails while it runs. A run that finds another run building the same key waits for that build
and uses it. The progress line
(`<verb>: building and publishing Puck.World once (Release, ReadyToRun) for source state <key>.` or
`<verb>: reusing the Puck.World build of source state <key>.`) goes to standard
error, so standard output carries only results. Each build is several hundred
megabytes. The store keeps the four most recently used builds, plus any build a
run still holds, and prunes the rest, under the per-user caches' one
[retention policy](../development/contributing.md#per-user-directory). A build directory left by a killed run is
deleted after six hours.

Every build restores first. NuGet's no-op check compares each closure
project's restore inputs with the ones its last restore recorded. An unchanged
closure therefore restores without another process, a written file, or a
network request, while a closure that has gained a project or a package since
its last restore is restored before it builds. A run that builds keeps the
build's standard output and error in `Puck.World.build.log` in its own scratch
run directory. A failed build's refusal quotes the output's first error lines,
or its last lines when none is an error, and names that log. `puck test` keeps
its run directory when the build fails and the directory holds that log;
otherwise it removes the directory unless `--keep` is supplied. Canary names
its World build-log directory without creating it: reusing a stored build or
naming `--world-artifact` leaves that directory absent.

When a selected canary needs `Puck.Launcher.Stub`, the same helper builds it
with restore and `--output` into the canary run's own directory. Its log,
`Puck.Launcher.Stub.build.log`, stays beside the output directory, so copying
the stub output into a leg's install carries only the build artifacts. This
run directory is also created only when the build writes output or its log.
Build log names come from the project name, so projects can share a log
directory without overwriting each other's output.

None of these verbs builds in place. `Puck.World` has a build-time reference to
`Puck.Cli.Worlds`, the world-authoring verbs' own executable, whose build compiles
the shipped `.puck` worlds; no other verb assembly is in the World's closure, so a
change to another verb neither rebuilds the World nor changes its key. Because the
build goes to the store, a branch can run these verbs from its own build output:

```text
dotnet build src/Puck.Cli -c Release
dotnet src/Puck.Cli/bin/Release/net11.0/Puck.Cli.dll canary self-update
```

---

## `puck landing`—the lead's landing checks

The lead runs two checks before landing a lane. Both read Git state only, build
nothing and boot no World.

`puck landing loss --against <tip> --base <authoring-base>` refuses a commit that
drops content its author never worked from — the shape a `git reset --soft
<tip>` before a squash produces, which re-parents the author's own tree onto
a newer tip and silently reverts everything that tip added. It compares the
lines HEAD deletes relative to `<tip>` against the lines it deletes relative
to `<base>`; anything in the first set and not the second arrived on the tip
while the author was working and would be lost. `<base>` is required and
cannot be derived — `merge-base(tip, HEAD)` returns the tip itself for a
re-parented tree, which would make every deletion look intended — and a
`<base>` equal to `<tip>`, or one HEAD does not descend from, is refused for
the same reason.

Preserve the authoring base across integration merges. Merge the integration
tip and inspect deleted content; reconstruct a re-parented tree from the
intended change instead of guessing a new base. Exit codes: 0 deletions
accounted for; 1 unaccounted deletions; 2 invalid input or Git refusal.

`puck landing handback --against <integration tip> [--base <rev>] [--checkout <lane worktree>]`
checks the commits a lane wrote against the hand-back contract the
[`delegate` skill](../../.claude/skills/delegate/SKILL.md#finish) states. The
lane's commits are the first-parent chain from the checkout's HEAD back to the
integration tip and the branch's creation point (its reflog's creation entry,
or `--base`), less what a fast-forward or reset brought onto that chain. A merge
of the integration tip keeps the lane as first parent, so what it brings in is
not judged. It prints one verdict line per leg:

| Leg | Passes when |
|---|---|
| `brief` | The final commit (the newest non-merge lane commit) carries `Brief: <id> done` or `Brief: <id> blocked: <question>`, no other lane commit carries a `Brief:` line, and only merges of the integration tip follow it. |
| `subjects` | Every non-merge lane commit's subject is a lowercase `area: sentence`. |
| `coauthor` | No lane commit carries a `Co-Authored-By` trailer. |
| `plumbing` | Every lane commit is the new value of a `commit`, `merge`, `cherry-pick` or `revert` entry in the branch reflog, and none records the empty tree. A branch with no reflog fails the leg as unverifiable. |
| `docs` | The checkout is clean, so its files are HEAD's, and `puck docs links` passes on the whole corpus there. |

A lane runs it after its final commit and amends that commit to fix a finding.
Exit codes: 0 every leg passed; 1 a leg failed; 2 invalid input or a Git
refusal.

---

## `puck test`—test worlds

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
Spider's (`spider-tests.puck`, `spider-station-tests.puck`, `spider-tables-tests.puck`),
poker's (`poker-tests.puck`, `poker-computer-tests.puck`, `poker-station-tests.puck`),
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
[`test` blocks](../authoring/testing-a-world.md) generate are what run, one per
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
to the instance the run booted ([crossing into another
document](../authoring/testing-a-world.md#crossing-into-another-document)). The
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
puck test <path>                       a .puck source, a *.world.json document, or a
                                       directory of either
puck test <path> <path> ...            every path's worlds as one set: one build, one
                                       compile session and one pool of workers
puck test <path> --world-artifact <p>  boot this already-built Puck.World.dll instead of
                                       the stored build of the checkout's sources
puck test <path> --keep <dir>          run in <dir> and keep it: every generated test world
                                       in its own directory under <dir>/generated, beside
                                       the documents it reaches, plus transcripts, exports
                                       and manifests
puck test <path> --jobs <n>            run at most n worker processes concurrently (default: 2,
                                     or 1 on a machine with fewer than four logical CPUs)
puck test <path> --reproduce           restore each authority's checkpoint and replay its recorded input
puck test <path> --workers 1,2,0       run every scenario at each Puck.World --workers count and
                                       require their hashes, snapshots, exports and crossing logs to match
puck test <path> --record <dir>        keep each world's hashes, snapshots, exports and crossing log
                                       under <dir>/<world> (lane scratch, never committed)
puck test <path> --compare <dir>       require each world to match its recording under <dir>
puck test <path> --cache-dir <dir>     share this device-cache root across workers and runs
puck test <path> --measure             report compile work and allocation for preparation and kept publication at exit
puck test <path> --json                one JSON object per world, then one of totals, on standard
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
the [per-user Puck directory](../development/contributing.md#per-user-directory)), as does every import its test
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
`--jobs` bounds concurrent workers. For 96 scenarios, `--reproduce --jobs 2`
uses two workers, 96 native container boots and 96 authored scenario runs. The
default of at most two concurrent workers leaves memory headroom on a
development machine; use `--jobs 1` alongside other heavy work.

A run of more than one world (a directory, or a source with several `test`
blocks) takes the machine's `heavy` lease, the one `puck lease heavy`, `puck gate`
and `puck affected` use, in a slot of its own beside other admitted heavy holders. `WorldLaunch` admits before acquiring it for a worker;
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
([job system](../plans/engine-job-system.md)).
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

Exit codes: 0 every verdict passed and every row answered what it declared, 1 a
verdict failed or a row's recorded outcome was not the one it declared, 2 usage —
a world declaring no `schedule` section or no verdict row, a build or boot
refusal, a leg that did not reach its authored export tick or account for every
declared row, a row whose outcome the host rather than the world answered, or a
world whose `--reproduce` runs disagreed.

The worlds are under [`experimental/tests/Puck.World.Verdicts`](../../experimental/tests/Puck.World.Verdicts/README.md);
the pairs reproducing each repaired hole are in
[`proofs/`](../../experimental/tests/Puck.World.Verdicts/proofs/README.md) beside them, run by
law rather than by a directory sweep.

---

## `puck disclosure`—the noninterference harness

```text
puck disclosure <world.puck | world.disclosure.json> [--keep <dir>] [--seed <n>] [--lines <n>] [--actions <n>]
    [--world-artifact <dll>] [--cache-dir <dir>]
```

A world hides cells from some readers; the guarantee is that a reader the policy
excludes cannot tell the world from the same world without them
([the plan](../plans/disclosure.md)). This verb checks it the only way that
covers every door at once: it boots worlds identical but for hidden state,
drives the same non-operator principals with the same inputs in each, and
compares what each principal received, byte for byte.

The fixture is `<stem>.disclosure.json` beside the world
(`puck.disclosure.fixture.v1`, its contract [below](#the-disclosure-fixture)). The
verb compiles and stages the world as `puck test` does, then runs one worker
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

Exit codes are 0 when no principal can tell any variant from the first, 1 for
a leak, and 2 for usage, a fixture or world that does not load, a world that did
not finish, a run that is INVALID (a variant step refused, answered after the
fuzz window began when it was armed before it, or never answered; an operator
act refused; a step or script line at or after the export tick; a fixture
session the world did not admit; a variant whose steps left the authority's
live document failing validation, since a recipient's document edits would then
refuse for a reason hidden state decided), or a control that differs from the first
variant: such a recipient is told something with no hidden difference at all,
so the run judges nothing. `--seed`, `--lines` and `--actions` override the
fixture's draws; `--keep` keeps the staged world, every world's transcripts and
exports.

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
revoked and regranted mid-run ([the disclosure plan's step 0b](../plans/disclosure.md#the-build-order)).
Each is added as a principal of the same transcript, so a fixture written now
gains those doors without changing.

---

## `puck counters`—work-counter collector

`puck counters` reads the engine's deterministic work counts from a real World
run, so a performance change can be judged by counted work rather than by time.

```text
puck counters --world <file> --script <file> [--output <file>]
                                           run the workload on both backends and write the report
puck counters compare <left> <right>       compare two reports
```

The run boots `--world` once per backend
(Vulkan, then Direct3D 12) with `host.presentation: offscreen`, so no window is
shown. It uses the same World build as `puck canary` (see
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
`puck schema` and checked by `puck schema --check`. The report records the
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

`counters compare` holds each backend's run in the right report to the same
backend's run in the left. Deterministic and per-backend-deterministic counts
must be equal, an allocation reading must be zero in both or not zero in both,
and pacing counts are ignored. A count or pass one side lacks, a pass state that
moved, or a class that moved is a difference. It prints one line per
difference, naming the backend, class, kind, pass and node. When the reports ran
different sources, a note on standard error says so.

### Judging a change by counted work

The SDF view counts the bake's field evaluations and each reflection ray step as
march steps (`gpu.march.steps`), primitive distance evaluations (`gpu.shapes.evaluated`)
and primitive gradient evaluations (`gpu.shapes.gradients`), and every pass's
texels written (`gpu.texels.written`); a settled frame bakes nothing, so its
counts are the raster passes' and the shading passes' texels. The shading passes also
count the values an authored shade program executed (`gpu.shade.operations`) and the
reads of the cached environment (`gpu.environment.lookups`), neither of which is a
march step. To judge a change, collect a report on the same device before and after
it and compare the two with `puck counters compare`; each moved count is named
with its backend, class, kind, pass, detail and node. Nothing records counts in
the repository.

Exit codes: `puck counters` exits 0 when the backends agree, 1 when a
deterministic count or pass state differs, and 2 for a build, leg or reading
refusal, including a missing GPU device or shader tool. `counters compare`
exits 0 when every comparable count agrees, 1 on a difference, and 2 for a usage
error or a file that is not a readable report.

---

## `puck look`—a place from every side

`puck look <world> --attach <running World>` captures a running World through each of the world's fixed cameras and
writes the stills, one contact sheet of them and the same sheet in five grey values. A look is judged from every side
on settled scenes, and this takes all of them in one command.

```sh
puck look worlds/debug/labs/highland.puck --attach <process id> --cameras highland-overview,highland-cliff --output look
```

- **What it does at each camera.** It frames the camera (`view.override layout <name>`), waits for the bakes to stand
  at their demanded detail (`world.wait residency`, up to `--settle` seconds, 1 to 600, 90 by default) and takes a settled
  capture. The World keeps the last camera's view.
- **The cameras.** Every fixed camera the document authors, in order, or those `--cameras` names. A world that
  imports the standard also holds its character cameras, so a place usually names its own.
- **What it writes** into `--output` (`look` by default): `<camera>.png` for each still; `sheet.png`, the stills
  box-filtered to tiles `--tile` pixels wide (64 to 1920, 640 by default), row-major in the order taken, two columns for up to
  four stills and three beyond; and `values.png`, the same sheet with each pixel at the grey of its value band, which
  shows a scene's value masses with its colour and detail taken away.
- **What it prints** for each still: its tile on the sheets; its mean luma (Rec. 709 weights over the display-encoded
  channels); the share of its pixels in each of five equal value bands, dark to light; its three strongest hues among
  twelve named ones, each with its share of the pixels and its mean saturation (pixels under 0.15 saturation count
  toward no hue); whether its bakes settled; and the capture's own answer. A scene with one band holding most of its
  pixels has no value structure, and a palette is read from the hue line as numbers.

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
  player package carries the minimap's tiles prewarmed (`world prepare`, above).
- **One field:** the map builds the same field a World presents (`WorldPresentationField.Of`, its screen faces
  included), so the tools and a World share their tiles.

The output's second line says how many tiles were read back and how many derived. It also gives the box bounds,
probes and field samples the derived tiles took, and how many regions the field's index recorded. The highland
basin's 386-by-372 map derives from nothing in about six seconds on the Steam Machine's twelve threads. Scatter copies
cost more than the ground, since each is a ground projection of its own; `--no-scatter` leaves them out.

## `puck motion`—tick-pinned motion stills and contact sheets

`puck motion` is the one command for judging how the Moth moves, and how a
camera moves ([camera shots](#camera-shots)). It boots the
real `Puck.World` on the world `--world` names (required: the world whose layout
the scenarios or the route are written for; windowed, always with `--devices none`, with a
state directory of its own that the run removes), turns `world.lockstep` on
before waiting for the bakes, selects the scenario file's layout (a world's
`motion` layout, such as the Moth lab's (`worlds/debug/labs/motion-studio.puck`, run with
`--world worlds/debug/labs/moth.puck --scenarios worlds/debug/labs/moth-motion.scenarios.json`):
four cameras riding body 0, `profile`, `front`, `feet` and a world-axes `turn` camera), and runs each scenario from a
reset body on exact ticks with `world.at` and settled `world.screenshot … slots`
stills. Every scenario runs in the avatar studio, a neutral grey room with
judging aids ([the studio](#the-studio)). It is GPU work: take the GPU lease and
run nothing else on the GPU beside it. One World runs every selected scenario;
allow for a cold mesh bake as well as captures and contact-sheet generation.

```text
puck motion --world <world> --scenarios <file>                     # every scenario of the file
puck motion --world <world> --scenarios <file> --scenario walk-stop  # one (repeat or list several)
puck motion --world <world> --scenarios <file> --list              # names, forms, still counts and notes; boots nothing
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
scenario its steps, the form body 0 was observed to wear at tick 0, its cameras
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

The scenarios run in `worlds/debug/studio.puck`'s avatar studio, a 48 by 56 m
room spanning x 24 to 72 and z -80 to -24, with a 12 m wall, an open sky, a
floor top at 0.01 and a 3 m radius, 0.3 m tall platform at 48, -48, so nothing
of the debug world is in frame. The far end provides run-out and camera
clearance at the kits' 5 m/s walk and 10 m/s run. Its aids are authored in
`studio.puck` (`studioAidPrototypes`):

| Aid | Where (world) | What it shows in a still |
|---|---|---|
| Metric floor grid | the lane at x 29.5 to 34.5, z -51 to -27 (poses start at 32, -26.5, walking toward -Z) | 1 m lines (dark), 0.25 m lines (light) and a wide orange line every 5 m, so stride length, stopping distance and a foot's slide read against the floor |
| Height poles | x 35, z -48, -43, -38, -33, -28 | a red tick every 0.5 m and a yellow one every metre up to 3 m, behind the body in the `profile` camera: a jump's apex, the flight climb and the hip's bob |
| Contact course | x 60, z -33 to -69 | a 0.15 m and a 0.30 m step, a 15 degree and a 30 degree ramp (up and down), and a stair of six 0.17 m risers with 0.3 m treads, a landing and the stair down: planted-foot judgement on edges, slopes and risers |
| Platform | x 48, z -48 | the 0.3 m step-up and step-down onto a round edge |

The course scenarios set `"layout": "motion-course"`, which swaps the `front`
camera (5.2 m ahead of her, so inside the ramps she walks toward) for `rear`,
behind and above; switching layouts costs 150 ticks of exposure adaptation. A
`motion.scenarios.json` pose is in world coordinates; a creation in `studio.puck`
is authored in the creation frame, the world turned a half turn about Y.

### Camera clearance

A camera that stands in a wall, or looks at her through one, is a failed still, so
the run checks every slot camera at every still, from the stills' own
`body.where 0` reads. Each camera's rig is compiled as the World compiles it
(`WorldCameraRigCompiler`) and resolved against body 0's pose, giving the eye and
the aim point; the geometry is the one the seat camera's clearance keeps its eye
out of (`WorldCameraClearance`): the world's placements as `WorldPlacementStamper.EmitStatic`
emits them, read through the CPU field evaluator, which holds no body. An eye is
blocked when a 0.3 m sphere about it overlaps geometry, and a sight line is
blocked when a 0.05 m sphere swept from the eye toward the aim point (stopping
0.2 m short, so the floor she stands on is not an obstruction) hits geometry. A
blocked camera is a problem of its scenario that names the scenario, the tick,
the camera, where the eye and the point are and the placement nearest the
obstruction (`scenario 'against-the-wall' tick 612 (t+0): camera 'motion-turn' is
blocked: the line from the eye (…) to the aim point (…) meets geometry …, nearest
placement 'avatar-studio' …`), exits 1 and writes no contact sheet for that
scenario; its stills stay in `raw/` as evidence. The check is built before the
World boots, so a world it cannot read refuses the run. The shipped scenarios keep
the eye offsets of the `motion` layout (profile 5.2 m to her left, front 5.2 m
ahead, feet 2.2 m to the left, turn 3.8 m west and south of her in world axes) in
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
  "scenarios": [
    {
      "name": "run-stop",
      "note": "What the scenario shows.",
      "form": "suited",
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
| `settle`, `tail`, `pose` | File-level defaults of the scenario members below. |
| `name` | Lowercase words joined by hyphens; the scenario's folder. |
| `note` | What the scenario shows and what to look for; printed by `--list` and kept in the manifest. |
| `form` | `suited` (the 2.06 m Moth) or `pilot` (out of the suit). The run presses the suit channel before the scenario when the form differs from the form the previous scenario ended in. A step that presses the suit (`body.press suit …`) flips the form the scenario ends in. |
| `pose` / `spawn` | `[x, y, z, yawDegrees]` or a `spawnPoints` id (`spawn` replaces `pose`). World coordinates; the shipped file defaults to the grid lane's start, `[32, 0, -26.5, 0]`. |
| `settle` | Ticks body 0 stands still after the reset and before tick 0, at least 8. Default 45. |
| `steps` | `{ "at": <tick>, "run": "<console line>" }`, pinned `at` ticks after tick 0: `body.fly`, `body.press`, `player.signal`, `body.pose`, any verb `world.at` admits. `world.at`, `world.wait`, `quit` and `world.screenshot` are refused; the verb owns them. A step at a tick runs before the still of that tick, and a `body.*` step applies in the tick after it, so a still at the step's own tick shows the state before it. |
| `capture` | The ticks to capture, counted from tick 0: whole numbers and `{ "from", "to", "step" }` ranges. Any tick, here or in `steps`, is at most 9000 (five minutes at 30 ticks a second). |
| `tail` | Ticks the scenario runs past its last step or capture before the next scenario resets. Default 0. |
| `track` | `true` makes the scenario a camera shot ([below](#camera-shots)): the first seat's camera is recorded on every tick from 0 to the last and judged. Default `false`. |
| `subjects` | For a shot, the points it frames, as `{ "<name>": [x, y, z] }` in world metres: each one's place in the frame is plotted and measured, and it is marked on the plan. |

Each scenario starts with `body.stop 0`, a `body.pose`, `view.reseed 0` and the
suit press if needed, so it does not depend on the one before it, with three
exceptions the scenario must handle itself: flight mode (a scenario that
switches it on, `body.press flight 1 0.2`, switches it off again before it
ends), the form it ends in (a suit press in its steps is counted), and a
`body.fly` or `body.press` whose seconds outlast the scenario, which the next
reset cancels. The run reads `body.rig 0` at tick 0 and reports a body that
wears the wrong creation as a problem, and every pinned line the World refuses
is a problem.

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
The small remaining residue stays an [open item](../plans/open-items.md#dual-stick-play-and-the-moths-motion).
Investigate any failed still by scenario, tick and camera before judging its animation; the
[tick-exact procedure](../../.claude/skills/puck-world/references/running.md#tick-exact-debug-capture)
describes the measurement sequence. Do not increase the bound to admit those
differences.

Exit codes: 0 every scenario ran clean, 1 a refused line, a missing still, a
blocked camera, a body in the wrong form or a failed reproduction, 2 a refusal
(a scenario file that does not parse, a build, or a World that did not complete).

---

## `puck sweep`—a world's sweep

`puck sweep` reads every signal a world produces and writes one report
that a later sweep compares with
([the instrument decision](../decisions/engine-design.md#the-debug-world-is-the-engines-instrument)).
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

## `puck qualify`—package qualification

```text
puck qualify <package> --profile <file> [--list] [--output <file>]
```

`puck qualify` holds a producer-built `Puck.World` package, such as CI's
`artifacts/world`, to the release profile `--profile` names (a
`puck.release.profile.v1` document whose schema `puck schema` generates); it
has no default. The release profile,
`tests/Puck.Qualification/release.profile.json`, qualifies the official world
alone, its functional canaries quarantined
([quarantined gates](../plans/open-items.md#quarantined-gates)). It never builds: it checks
that the package's entry assembly is in the profile's publish mode, installs a
clean copy, runs the profile's functional canaries on the copy's World with
`puck canary --world-artifact`, then runs the stability matrix offscreen
through the same leg machinery as `puck counters`. Each cell is a workload at
one resolution on one backend, booted from a fresh state root. `--list` checks
the package and prints the matrix and every cell's script without booting
anything. The run writes a `puck.qualification.report.v1` report to `--output`
or its run directory, which a run without `--output` keeps and names (see
[Conventions](#conventions)).

[Qualifying a package](../development/qualification.md) owns what the profile
records, what each cell checks, what each verdict means, and which thresholds
are set or deferred.

Exit codes: 0 everything passed, 1 a canary or a cell failed, and 2 for a
refused profile, package or plan, or for a blocked check when nothing failed.

---

## `puck docs`—the documentation family

```text
puck docs build [--output <directory>] [--site <path>]
                                            stage the website reference (default <repo>/artifacts/docs)
puck docs links [<document> ...]            check links, symbols, code locations and quotes, and corpus rot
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

### `docs links`—the documentation rot check

The check that keeps the hand-written pages from rotting
([the rules it holds](../development/documentation.md#keep-documents-from-rotting)).
CI's `verify.yml` runs it on every push (`documents` job), and `puck affected`
selects it when a change touches a corpus page, a C# source under `src/` or
`tests/`, or deletes a file. With no document named it checks the whole corpus,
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

## `puck evals`—skill evaluation

The family the [skill evaluation procedure](../development/documentation.md#evaluate-an-agent-skill)
runs on. Each verb's `--help` holds its full contract.

- `puck evals run <skill> [--cases <glob>...] [--tag <tag>...] [--revision <rev>] [--model <id>] [--judge <id>] [--runs n] [--ablation with-without|none] [--max-cost-usd x] [--jobs n] [--no-fixture] [--preload] [--dry-run]`
  checks `<rev>` (default HEAD) out as a detached worktree under the main
  checkout's `.claude/worktrees/`, copies HEAD's `evals/` into it when `<rev>`
  is older, puts the rules-file fixture (HEAD's `AGENTS.md` text, and HEAD's
  `delegate` skill for non-scout tiers on skills a lane loads; scout-tier Haiku
  runs leave `delegate` out) ahead of the task in every case's
  `prompt.md`, both arms, and runs
  `claude plugin eval` on that tree's skill with full model IDs and a judge no
  weaker than the model. The result, report, `run.json` manifest and each run's
  trace go under `.claude/skills/<skill>/evals/results/<stamp>/`, temporary
  sandboxes (including any `claude plugin eval` could not seal) are removed or
  the run fails loudly, and the worktree is removed. `--cases` supports `*` and
  `?` only and refuses bracket or brace globs such as `[0-9]`; selected cases
  missing `tags`, `description` or the no-checkout notice print warnings.
  `--preload` adds the skill's own `SKILL.md` text at `<rev>` to the fixture,
  drops `tool_used: Skill` activation graders from the frozen tree so the
  printed score leaves them out, and is refused without `--ablation none`.
  `--dry-run` prints the plan, the estimated cost and the `claude` command
  line and creates nothing. A lane is refused this verb, except `--dry-run`
  and help, by the session-launch hook. Exit codes: 0 every run completed and
  every sandbox removed; 1 a load or API error, a partial run, or a sandbox
  could not be removed; 2 invalid input or a refusal; 130 interrupted.
- `puck evals compare <a.json> <b.json> [--a-arm with|without] [--b-arm with|without]`
  recomputes each run's score with activation graders left out on both sides
  and only executed graders counted, leaves out and lists runs that reached
  `max_turns`, errored, were aborted or had judge graders skipped, reports
  cost per arm and, beside each non-preloaded with-arm score, the score over
  only the runs that called `Skill`, and reports regression cases by pass^k
  and capability cases by mean and per-run vector, marking a difference real
  when the vectors do not overlap and either the case has one comparable grader
  or the difference exceeds one grader's share. Exit codes: 0 compared; 1 a
  regression case regressed; 2 a document could not be read.
- `puck evals graders <result.json> [--arm with|without] [--evidence-chars n]`
  lists every comparable grader that fails at least one executed run, with its
  rubric and each run's verdict, votes, explanation, trace and judged excerpt,
  and every comparable grader whose pass rate is the same in both arms (all
  pass or all fail), marked as measuring nothing, as the hand-labelling and
  pruning work list. Exit codes: 0 listed; 2 the document could not be read.

---

## `puck search`—content search

A ripgrep-shaped CLI over a non-backtracking symbolic-derivatives regex engine:
linear-time, leftmost-longest, with intersection (`&`), complement (`~(...)`),
and lookaround; no backreferences. `_` is any character including newline.

```text
puck search <pattern> [path ...]        content search (default path: cwd)
```

`puck search --help` prints every flag. The ones that change what a result means are
`-F` (a literal pattern), `-s` (span mode: whole-file text, line ranges printed),
`-M` (the result cap; 250 by default and silent when reached, 0 for unlimited),
`--files` (the files the walk would read) and a literal `--` before a pattern that
starts with `-`.

Exit codes: **0** matched, **1** no match, **2** usage/pattern error (the
engine's own parse message is printed verbatim). A path argument that names
nothing on disk is one of those usage errors—every bad path is reported before
the run gives up, so a typo cannot pass for "no match". The walk is `FileWalk`,
the one walk every tree-walking verb shares: inside a git work tree it reads
git's view of the tree (`git ls-files --cached --others --exclude-standard`),
so ignored scratch snapshots, build output and the duplicate checkouts under
`.claude/worktrees` never answer as live code. Outside a work tree, or under a
root git ignores, it walks the disk and skips `FileWalk.SkipDirectories`, agent
worktrees and directory links; the help prints that list. Binary files are
skipped too, and naming an ignored directory or a file searches it anyway.
`format` alone also skips the quarantined `experimental/` trees, which every
reading verb still searches. The full flag, glob, and engine-semantics
reference—including the leftmost-longest and complement gotchas—lives in the
`content-search` skill (`.claude/skills/content-search/SKILL.md`), which drives
every content search in this repo through the checkout's own `puck search` build.

---

## `puck benchmark`—the route benchmark

`puck benchmark` plays routes through Worlds in real time and reports what the host did: the instrument
[frame verdicts](../development/contributing.md#frame-verdicts) come from, which says what the lead and the RTX 2060
run; [the benchmark plan](../plans/benchmark.md) holds its open stages. A route
(`--route`, optionally the chapters whose names start with `--chapter`) is either the name of a `routes` row of the
world's document, each chapter a list of places to go to and how that the route's seat program plays through the seat's
own controls, or a `.puck` source whose `test` blocks are the chapters, each block's `when` lines a controller program
and its `expect` lines its arrival. The default world is the official world, `worlds/official`. Without `--route` it plays
`gallery-quick` and `gallery` on each backend, one fresh World per route; another world's standing set is the same two
routes, which it must author. A leg the World cannot play, such as a seat count past its seats, reports its reason
(`unrun` in the report); the remote and multi-seat topologies are `--remote` and `--seats` on a named route. The verb boots a fresh World paused before its first tick (`--paused`), waits
for the renderer with authority held, sends the in-game verb `world.benchmark run` and resumes. The World plays the route
itself, as a `timedemo` does, arming each chapter's rows through the seat's own ingress at ticks it computes from the
run's start; the verb is the launcher and the comparer, holds no copy of the route and pins no steps. Every process uses
`--devices none` and its own state directory, and a windowed one takes the GPU lease through `WorldLaunch`.

```sh
puck benchmark
puck benchmark --route gallery-quick --backend directx
puck benchmark --world worlds/minimal --route walk --remote local --headless
puck benchmark --world-artifact <player install>/Puck.World.dll --world <player install>/worlds/official --cache-dir <player install>/cache
puck benchmark fold <state directory>/benchmarks/<run>/run.json
puck benchmark --route gallery-quick --loops 2 --backend directx vulkan
puck benchmark --route gallery-quick --chapter 'tree barrier' --backend directx vulkan
puck benchmark --route gallery-quick --chapter 'arcade at night' --loops 3 --at 120
puck benchmark --headless --route gallery --output artifacts/benchmark
puck benchmark --route gallery-quick --against artifacts/benchmark/<earlier run id>
puck benchmark compare <baseline report.json or directory> <candidate report.json or directory> [--all] [--json]
```

- **Backends.** `--backend` names each windowed backend, `directx` and `vulkan`; each gets a World of its own, one after
  another. Omitted, a Windows run plays both and another OS plays Vulkan. `--headless` plays one World with no window or
  renderer: the arrival, the state hash and the host iterations are reported, and every reading that needs a renderer (GPU
  passes, `world.residency`, the render counters) is absent.
- **Size.** A windowed World opens at the device profile's frame bar (`Puck.World --frame-bar`, from `render.devices`'
  `frameBar`: 2560 by 1440 on the RTX 4070, 1920 by 1080 on the RTX 2060) unless `--width` and `--height` both name a
  size; `--profile <name>` names the profile whose bar applies. The World refuses a boot whose adapter no profile with a
  bar matches, naming the profiles that author one.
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
- **Player builds.** `--world-artifact` names any World build: a player install's self-contained `Puck.World.dll` is
  started through its own host (`WorldLaunchRequest.SelfContainedHost`), with `--world` and `--cache-dir` naming the
  install's package and prewarmed caches. `puck benchmark fold <run.json or its directory>...` folds runs typed into a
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
  sending the World `world.device-profile`: a name of the world's `render.devices` rows, the row whose `match` the
  adapter's name contains, or none. Applying writes the profile's quality table through the `world.quality` levers
  (windowed or offscreen) and caps the device and host memory pools at the profile's bars. Repeatable
  `--setting <console-line>` applies single-line console commands right after `world.device-profile` and before
  settling (for example `--setting 'world.shadows low'`), recording them under `conditions.settings` so comparisons
  never mix unlike settings. The run's `profile` object
  in `run.json` names the profile, how it was selected, the adapter, the table and the caps with the limits the
  process account admitted against, and its `topology` object names the authority endpoint the seat's body stood in
  and whether that is `in-process` or `remote`. The profile is one of the report's conditions, so a comparison sets
  runs under different profiles apart.
- **Pace.** A run is display-paced with the ordinary lighting budget; nothing in it pauses, settles or waits, and the run
  turns lockstep presentation off at its start and records that it did. `--uncapped` boots with the immediate present mode for a throughput
  trend, and the report records it in the run's conditions; the presentation target itself is the host's own cap (`world.target`
  is bounded by the display), so an uncapped run is bounded only by what the present mode lets the swapchain do.
  `--timeout-seconds` (default 600) is the run's wall-time limit: a run that passes it, that `world.benchmark stop` ends,
  or whose World shuts down, drops its armed lines, lets go the controls its lines left held and writes a partial report
  that names the reason, lists every requested loop and marks each chapter ended, unfinished or unreached. The verb itself
  waits a further 240 s for the boot and collection. `--settle-seconds` (default 600) bounds the wait before a route is
  armed for the World to settle its own work, which a cold store's bake on a slow device may need longer than the default
  for; a World unsettled by then fails the leg with what still stood.
- **The report.** `<output>/<run id>/report.json` is a `puck.bench.v1` report (verb `benchmark`) whose `metrics` hold one
  sample of every number of every chapter, named `<leg>.<backend>.<cold|warm|steady>.<chapter-slug>.<metric>`, and whose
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
  `world.gpu-timing` prints, sampled every 30 ticks), its `frameThread` parts with the bytes each part allocated on the thread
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
  timings are not a verdict on the build ([the benchmark plan](../plans/benchmark.md)). The `boot` span is the statistics of the
  host's first iterations, from its first through the start of the first chapter, kept for the host's life in its boot
  recording (`HostFrameTimeline.Boot`, its first 16384 iterations); `truncated` says the host ran longer than that before the
  route began. `<output>/<run id>/<leg>-<backend>/<route>/world/run.json` is the World's own report (`puck.benchmark.run.v2`) and `frames.csv`
  holds every iteration with its loop, chapter and tick. An iteration is the host loop's interval, never the time a frame stood on the display, and
  percentiles are linearly interpolated between order statistics (`OrderStatistics.Quantile`), so the 99th percentile of
  fewer than 100 iterations lies between its two longest.
- **Comparing.** `--against <report>` and `compare` compare each run of the candidate with the baseline's run of the same
  leg and backend, loop by loop and chapter by chapter. A comparison is **refused**, by name, for `another-route` (the
  route or its chapters differ), `unlike-conditions` (any condition differs, the World's own table, adapter, window,
  topology and overlay among them, each named with both values, and the runs' provenance in anything but the build:
  machine or device), `began-in-lockstep` (either run began with
  presentation locked to ticks), `disturbed-run` (either run's machine was disturbed or the run was not settled at both
  ends, each reason named) and `missing-metric` (a frame statistic, the hitch count or a GPU pass that one report holds
  and the other lacks, named). A chapter is **comparable**, a **changed workload** (its program hash differs: both are
  described and no difference is attributed to execution), or **unavailable** (off course, disturbed, unfinished, unreached or
  its arrival unmeasured, in either run: nothing is compared and the reason is named). The counts of a comparable chapter
  (its exact and per-frame readings) are set side by side with their difference; its timings are never compared, since one
  run each is no comparison: [`puck measure`](#puck-measurequeued-measurement-windows) is the one comparison of timings,
  over interleaved pairs. The comparer applies no threshold. The end state hashes are compared only for two fresh runs, and
  are information.
- **Provenance.** Each run's `machine.provenance` holds the [reading provenance](#reading-provenance) the World stamped
  (`world.benchmark`'s run report carries `provenance`), with the foreign load replaced by the verb's own reading from
  outside the measured process tree. A run with no provenance, or not settled at both ends, is disturbed.
- **Exit status.** `0`: the run finished and the comparison, if asked, was made. `1`: the run did not finish, or every chapter
  of it (or of the comparison) is unavailable, so a run whose every chapter is off course or disturbed is a failure and never
  a completed comparison. `2`: a refusal, a usage error, a build or boot that failed.

### `puck benchmark idle`—work that does not scale with change

`puck benchmark idle` reads what a settled World does when nothing changes, and what a one-cell state edit and a
one-shape edit cost beyond that. It is an instrument, never a gate: it records no ceiling or baseline, and its exit status
says only whether every window was read (`0`), a window failed (`1`) or the reading was refused (`2`).

```sh
puck benchmark idle --world worlds/debug/labs/highland.puck --backend vulkan \
  --state-edit 'world.state.cell.set highlandSurvey 0 1' \
  --shape-edit 'world.row.set creations highland-ruins document.shapes[name=core].position [-11,1.4,9]'
puck benchmark idle --attach <World process id> --ticks 1200
puck benchmark idle --headless --no-trace
```

- **The World.** It boots `--world` (default `worlds/official`) running, windowed unless `--headless`, at
  the device profile's frame bar, applies `--profile`, runs each `--setup` line (a line that pins a running clock, say),
  and waits for the [settled](../../.claude/skills/verification/SKILL.md#readings-and-measurement) stamp
  (`world.benchmark settled`, at most ten minutes; a World still moving reads partial and names what stood).
  `--attach <pid or attachment>` reads a running World as it stands, such as one `puck_world_start` started.
- **A window** opens with `world.counters mark` (every count the World keeps recorded and every peak cleared; the first
  window's `mark --json` answer is the world reference), `host.frames reset` and `host.frames ticks begin`, and closes
  with `host.frames ticks end`, `world.counters since --json` and `host.frames`. Each window names its ticks, host
  iterations, the frame thread's allocated bytes per iteration, its collections and the settled stamp at both ends.
- **The still window** holds `--ticks` ticks (default 600). Every count that moved is listed with its source and its rate
  per iteration and per tick, under `work` (should be empty), `cadence` (a count within one of the window's iterations or
  ticks, since the counters are read one console command from each edge) or `timings` (a time unit). Unless
  `--no-trace`, the [`host allocations`](#puck-host-allocationswhat-another-process-allocates-by-stack) trace runs from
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
- **The report.** `<output>/<run id>/report.json` is a `puck.bench.v1` report (verb `benchmark idle`) whose `benchmark`
  holds the rule, the setup answers, `still` and `edits`, and whose `metrics` hold the still window's work count, the
  frame thread's bytes per iteration, the sampled allocated bytes and each edit's world-scale count. The trace is kept
  beside it as `still.nettrace`.

`puck measure request ... -- benchmark --route ...` admits the verb, with `--metric /metrics/<name>/median` over the report's
metric names (`/metrics/seams.directx.cold.the-lift-walk.frames.interval.p99/median`); the runner supplies
`--world-artifact` and `--output`. The verb takes no sample count of its own: the loops are separate metrics and the pairs are
the measurement's replication.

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
puck measure experiment request --name 'render knobs' \
  --commit HEAD \
  --factor 'views-rate=world.views-rate 1|world.views-rate 2' \
  --factor 'shadows=world.shadows low|world.shadows high' \
  --factor 'gi=world.gi off|world.gi on' \
  --fraction 1 \
  --figures gpu-passes \
  --decides 'main effects of views-rate, shadows and gi across all GPU passes' \
  -- benchmark --route gallery-quick --backend directx
puck measure experiment list
puck measure experiment run --holder lead --window-seconds 1800 --repeats 3 --seed 1
puck measure experiment withdraw <experiment-id> --reason 'superseded by updated settings'
```

`--before-commit <revision>` and `--after-commit <revision>` replace the artifact and input-tree options for their side. Each commit side freezes its whole revision tree, including worlds and plan inputs, beside its build. Each artifact side requires `--before-input-tree <root>` or `--after-input-tree <root>` to declare the inputs it pairs with. A git input tree snapshots tracked and nonignored untracked files from disk; a standalone tree copies all its contents. The command runs inside each side's frozen tree, so later edits and removal of the requesting checkout cannot change it. Use repository-relative input paths; absolute paths inside the requesting checkout become relative, and paths escaping it are refused.

Forward the command after `--`, without the leading `puck`. Supported forms are `bench world`, `bench startup`, `bench frames`, [`benchmark`](#puck-benchmarkthe-route-benchmark) and `sweep`; the runner supplies `--world-artifact` and `--output`, which the request must omit. A headless `host.frames` run or an individual sweep signal uses an ordinary sweep plan (`sweep --plan <plan.json> --no-scenarios`). Pass `--figures <preset>`, repeatable `--metric <JSON-pointer>`, or both:

- `--figures gpu-passes` collects every GPU pass's per-frame time from `benchmark` (`*.gpu.*.mean`) or windowed `bench frames` (`*.gpu.*`, appending `--all-gpu-passes` automatically when `bench frames` names no pass), keeping per-chapter or per-stop pass tables in route order for `--unit chapter`.
- `--figures bake` collects the cold-bake vector from `bench startup --bake`: total bake duration (`cold-bake`), every CPU stage's summed worker wall time (`bake.stage.*`), managed allocation (`bake.allocated`), collector pause (`bake.gc-pause`) and held host memory (`bake.private-resident-peak`, `bake.private-resident`, `bake.allocator-committed-peak`, `bake.allocator-committed`, `bake.census-account`, `bake.census-owned`).
- `--metric` names an explicit numeric JSON pointer into the command's `report.json`, such as `/metrics/idle-tick/median` for `bench world`, `/metrics/startup/median` for startup, `/metrics/cold-bake/median` or `/metrics/bake.*/median` for `bench startup --bake`, `/metrics/boot.frames.p99/median` for windowed boot frames or `/signals/0/metrics/<key>` for a sweep; the bench lanes write the one `puck.bench.v1` report described under [`puck bench world`](#puck-bench-world). Numeric JSON strings from sweep metrics are accepted; absent or nonfinite values refuse. Use `~1` for `/` and `~0` for `~` within a key.

Replication inside a request is the run's paired ABAB rounds alone. A bench command's own sample count (`--samples` for `bench startup` and `bench frames`, `--repeats` for `bench world`) must be 1 or absent: `request` refuses a larger one by name, and freezes an absent one as `--samples 1` or `--repeats 1` (`bench startup` defaults to 3 fresh processes). Refusing keeps one question from paying its replication twice, and a refusal at filing cannot be missed the way a silently lowered count in a report could; raise `run --repeats` for more samples instead.

`puck measure` is the one comparison of wall times: every other place that set two timings side by side compares counts only (`puck benchmark compare` and `--against`). Each sample is stamped with its [reading provenance](#reading-provenance): the frozen build it ran (or the commit a commit side was frozen from), the CPU every process outside the sample's own tree used across it, and the settled ends and device the command's own report states. A failed or partial sample excludes its entire pair and the remaining pairs still run. Reports count usable and partial pairs and name each exclusion in `Excluded`. A pair whose sides differ in anything but the build (machine, device, checkout) fails the request; an answer needs at least two usable pairs, and the regularized Hotelling joint verdict needs at least three effective units (more than the varying figures when `--shrinkage` is 0), reporting `NO VERDICT (insufficient-units)` or `NO VERDICT (singular-covariance)` rather than guessing when the sample cannot support the test. `list` prints the provenance a window drained from the checkout would stamp, and each request's before and after build stamps and, once answered, how many pairs it was drawn from beside the joint verdict tag.

`run [request-ids...]` takes one [`quiet` lease](#puck-lease-quieta-settle-window) for the pending snapshot, then runs before, after, before, after for `--repeats` paired rounds per request (2–100, default 5). New requests wait for the next window. `--window-seconds` bounds the whole window, including lease acquisition and settling (1–7200, default 600: ten minutes). At expiry no further request or sample starts; the active sample's process tree is stopped and reaped through the existing process runner before quiet priority is released. An incomplete request stays pending, retains its partial answer evidence, and starts again from the first pair in the next window. The runner prints the IDs and names left pending from its snapshot after releasing its leases. Deadline expiry is a normal window close (exit 0 unless a request already failed); caller cancellation remains cancellation. `--wait` separately bounds lease acquisition; `--settle` defaults to 30 idle seconds; `--timeout-seconds` bounds each command including shutdown (default 600).

Statistical parameters on `run` are explicit options with neutral defaults (`Puck.Maths.JointComparison`): `--confidence` (strictly between 0 and 1, default `0.95`), `--shrinkage` (diagonal covariance shrinkage in `0..1`, default `0.5`: 0 unregularized, 1 diagonal), `--resamples` (bootstrap and null-calibration resamples, `100..100000`, default `2000`), `--block-length` (contiguous circular block bootstrap and batch-mean length, `1..100`, default `1` for paired bootstrap over independent units), `--unit` (`run` for each alternating AB pair by default, or `chapter` to align chapters or stops across usable pairs), and `--resample-seed` (`Pcg32XshRr` seed, default `1`).

Before it takes the lease, `run` prints an estimate of the drain: for each request, its samples (two per round) at the median wall seconds earlier samples of the same command recorded in the queue's reports, when each request should finish inside the window and whether that is past the deadline, and a total. A command with no recorded sample is shown with its `--timeout-seconds` ceiling instead, so the first window of a new command is sized by its first pair. After each pair it prints that pair's wall seconds (before and after) and the time the rest of the request needs at that pace, and the report carries every sample's `WallSeconds` and `PairWallSeconds`. These wall times only size windows: the existing bench and sweep harnesses own every measurement, and no answer reads them. Reports retain raw samples with their provenance and source reports, per-figure median and IQR for before, after and paired **after minus before** differences, per-figure mean difference and paired or circular-block bootstrap confidence intervals, and one `Joint` Hotelling verdict (`MeasurementJointVerdict`) over the common figure vector, naming which figures carry a detected change and listing any unmatched side-only figures. The paired statistics are computed from each paired unit's difference vector, never from individual frames or independent medians.

### Designed experiments (`puck measure experiment`)

`puck measure experiment` estimates main effects and resolvable interactions across named settings or options on one frozen build in one set of quiet runs, instead of one A/B pair per knob (`Puck.Maths.FractionalFactorial` and `Puck.Maths.JointComparison`). Its queue sits under `experiments/` inside the shared measurement scratch and shares `run.guard` and `build-store` with paired requests.

- `experiment request` freezes one build (`--commit <rev>`, or `--world-artifact` with `--input-tree`) and takes repeatable `--factor <name>=<low>|<high>` definitions. Each side is a single-line console setting (forwarded via `--setting`, accepted by `benchmark` and `bench frames`), explicit CLI tokens starting with `--` (double-quote values holding spaces), or empty for the baseline level; identical low and high levels are refused. `--fraction <p>` (default `0` for full `2^k`) selects standard minimum-aberration Box–Hunter–Hunter / Montgomery generators for `2^(k-p)`, or repeatable `--generator <generated>=<base1>*<base2>[*...]` overrides them; designs with resolution below III are refused before any build is frozen. `--max-order` (default `2`) sets the highest interaction order estimated. Filing checks each treatment's expanded command, catalogued console grammar and selected figures before freezing. It prints the design's resolution and each estimable effect's alias chain.
- `experiment run [experiment-ids...]` takes one priority `quiet` lease, runs `--repeats` randomized replicate blocks (`Pcg32XshRr.Shuffle` per replicate from `--seed`, default `1`; `--repeats` defaults to `3`, minimum `2` for `--unit run` and `1` for `--unit chapter`), and persists partial evidence after every run. A failed or partial sample excludes its entire replicate block and the remaining blocks still run. Reports count usable and partial blocks. Usable runs must match on build, machine, device and checkout provenance. For each estimable effect up to `--max-order`, `FractionalFactorial.Analyze` forms per-block high-minus-low contrast vectors (per replicate under `--unit run`, or per `(replicate, chapter)` slice in route order under `--unit chapter`) and feeds them into `JointComparison.Evaluate` with the same `--confidence` (`0.95`), `--shrinkage` (`0.5`), `--resamples` (`2000`) and `--block-length` (`1`) options as `measure run`. The report records grand means, every effect's alias chain (`[clear]` or `(= ...)`), joint verdict, carriers, per-figure low/high/contrast distributions and bootstrap intervals, and any unmatched figures absent from at least one treatment run.
- `experiment list` shows queued, withdrawn, failed and answered experiments with their design, build stamp, usable replicates and changed effects; `experiment withdraw <experiment-id> --reason <text>` withdraws a pending or failed experiment and deletes its frozen build directory.

### Reading provenance

Every reading Puck's tools produce carries one stamp (`Puck.Hosting.ReadingProvenance`): the commit the binaries were built from and whether the build inputs were dirty (`BuildStamp`, embedded at build time as `"Puck.SourceRevision"` and `"Puck.SourceTree"` in the executable's runtime configuration by `build/SourceTreeStamp.cs`), where the checkout stands (its head, its tree and its distance behind `origin/<integration branch>`), the machine and device profile, the foreign load (CPU every other process used over the window, read from the operating system's counters, `ForeignLoad`), and whether the subject was settled at the window's opening and close (the [settled definition](../../.claude/skills/verification/SKILL.md#readings-and-measurement)). A timing reading (a frame time, a GPU pass time, a bake's or an edit loop's seconds, a benchmark, a bench lane, a `puck measure` sample) also carries a quiet stamp (`Puck.Hosting.QuietWindow`): it is `quiet` only when the process that took it held, or ran beneath, the machine's [quiet reservation](#puck-lease-quieta-settle-window) from before the window opened to its close, and the foreign load above the reservation's settle baseline stayed under `ForeignLoad.LimitCores` (`ForeignLoad.DisturbedShare` of the machine's logical processors, at least `ForeignLoad.DisturbedFloorCores`). Otherwise it reads `no verdict: shared machine (...)`, naming the other lease holders, the load and the programs that used most. Every way to stamp a reading asks whether it is a timing, so no instrument can stamp one without the test; a count (`world.counters since`) carries no quiet stamp. The reservation is read from the lease directory and the operating system's process tree, never from anything a caller asserts: `puck lease quiet -- <command>`, `puck measure run`, `puck measure experiment run`, and a World started with `puck_world_start`'s `measure: true` hold it, and the World and every process beneath them—including bench and World processes running inside a frozen measurement tree inside the checkout (`LeaseFiles.RootOf`)—read it as theirs, while `puck measure` preserves any non-quiet child verdict so parent and child never disagree. A reading whose timing window was not quiet, whose foreign load passes its limit or is unknown, or which was not settled at both ends is partial: its line starts `PARTIAL, no verdict:` with the reasons, its JSON says `"usable": false`, and no comparison uses it. It is printed by the World's `[sdf.mesh-bake] done` line, `host.frames` (its rolling window opens at `host.frames reset`, at the host's start until one; its tick window at `ticks begin`), `world.counters since`, `world.benchmark`'s run report, `puck benchmark` and its idle mode, every `puck bench` report (`hostLoad.provenance`), `puck host load`, and `puck measure`; `world.gpu-timing`, `world.iteration` and `puck test`'s leg times print the quiet stamp alone.

The verbs that run Worlds refuse a `--world-artifact` that sits in a checkout and was built from another tree (`binaries built at X, tree at Y`); a build outside any checkout (a frozen measurement side, a player install) is the caller's on purpose. Every test assembly checks the same at startup (`tests/Shared/BuildMatchesTree.cs`) and exits 86 naming both trees, so `dotnet test --no-build` over stale binaries fails at once instead of reporting phantom failures.

Each completed report is written under the request's `answers/` directory before the request is marked answered. Filing validates pointers against the command's numeric metric schema. A failed command or missing/nonfinite metric preserves partial evidence, marks that request failed with its name and reason, and continues the queue. Pointer refusals name the report schema and available numeric pointers. Explicitly naming a failed ID retries
its frozen inputs into a new answer directory, preserving earlier evidence. An unselected drain skips failed
requests. Re-file when the question or its inputs need correcting. Cancellation leaves unfinished requests pending. `--decides` is the lead's recorded criterion, not an inferred automatic pass. `list` includes pending, withdrawn, failed and answered requests, their criteria and report paths. `withdraw <request-id> --reason <text>` takes back a request nobody wants answered (a landed change, a superseded refile, a build found wrong): it records the reason in the request, so no drain, named or unfiltered, runs it again, and deletes its frozen `before` and `after` directories (about a gigabyte a side; `answers/` stays). It refuses an answered request and refuses while a window is draining. A second concurrent runner refuses rather than scheduling another window. All requests, frozen builds, transcripts and reports stay uncommitted.

## `puck bench`—the Puck.Maths microscope

Queue timing comparisons for the lead's quiet window with [`puck measure`](#puck-measurequeued-measurement-windows).

The on-demand **microscope** for the `Puck.Maths`, signed-distance and state
kernels, and the only place their timing is measured. The law suite states cost only as a deterministic count, so it answers
*does the kernel allocate?*; this verb answers *how fast is it, and why?*—
instruction-level disassembly, per-scenario allocation columns, and full
statistical detail (mean / error / stddev / percentiles).

### When to reach for which

| | The law (`complex.multiply-routes-allocate-nothing` in `tests/Puck.Maths.Tests`) | This microscope |
|---|---|---|
| Question | Do the hand-written and generic complex multiply allocate? | How fast is a kernel, and *why* is it slow / allocating / different from its neighbour? |
| Output | An allocation-meter verdict, pass/fail | Disassembly, alloc bytes, stddev, percentiles, ratios vs baseline |
| Speed | Fast, runs in the Default tier | Slow, run by hand on a quiet machine |
| Determinism | Exact byte count, no clock | Same fixed seeds and regimes; framework owns the timing loop |

### Benchmark inventory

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

### Running it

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

(Run through `dotnet run --project src/Puck.Cli -c Release -- bench kernels --filter '*Norm*'`.)

#### Job rigor

The config adds only the in-process toolchain, as a mutator applied to every
job, so a command-line `--job` is the only job that runs (a plain job added in
the config would run *alongside* it and double the output). Pick rigor on the
command line:

| Flag | Use |
|---|---|
| *(none)* | BenchmarkDotNet's adaptive default—the sane balanced setting for everyday runs. |
| `--job short` | **Fast survey.** Fewer warmup/target iterations; a quick shape-of-the-numbers pass. |
| `--job long` | **Thorough verdict.** Many iterations, tight error bars—use before a retention decision. |

### Measurement hygiene

**Run on a quiet machine.** Numbers taken under concurrent load—a build, the
test suite, another benchmark, a busy GPU—are *garbage*, not slow-but-usable
data; this is a measured house fact. Close background work first. If two runs of
a scenario disagree by more than ~10%, the machine was not quiet—rerun. The
kernels are measured exactly as written (the `Int128` widening multiply in the
wide path is deliberate and is not "fixed" here). Do not commit result artifacts;
this verb produces evidence for a decision, not baselines to pin—the
`BenchmarkDotNet.Artifacts/` directory it writes under the cwd is git-ignored.

### `puck bench rules`

Measures what each quantity the rule work sheet prices costs on the machine it runs on, and prints the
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
puck lease quiet --holder <lane> --wait 600 --settle 30 -- puck bench rules --device rtx4070 --output rtx4070-rules.json
puck compile worlds/debug/debug.puck --validate --budget 5 --rule-calibration rtx4070-rules.json
puck bench rules --emit <directory>
```

`--rounds` (default 9) and `--ticks` (default 60) set the interleaved rounds and the ticks a scenario runs a round;
each figure is read from the median round. `--emit` writes the scenario sources for `puck compile --validate` and
measures nothing. A figure that solves below zero is taken as zero and named on standard error. Exit 0 when the
figures were measured, 1 when a scenario did not load or the rule part read no time.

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
- each CPU stage's summed worker wall time (`bake.stage.<stage>` in seconds, parsed from
  every done line's `stages=[…]`), the process's managed allocation (`bake.allocated` in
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

Times the edit loops of [the iteration plan](../plans/iteration.md)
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

### `puck bench frames`

Measures windowed host frame times and explicitly selected GPU passes through
`WorldLaunch` and the sweep's Operator session. Every process uses `--devices none`
and isolated persistence, and closes on success, refusal, cancellation or timeout.
Under `measure run`, the launch's GPU hold nests beneath the runner's quiet hold.

```sh
puck bench frames worlds/debug --backend directx --samples 1 --ticks 120
puck bench frames --plan worlds/debug/sweep.json --stop gallery-level-0 gallery-level-1
puck bench frames --plan worlds/debug/measure-water.json --stop pool falls lake
puck bench frames --plan worlds/debug/measure-water.json --gpu-pass 'world/sdf.world$glass-shade'
puck measure request --name 'windowed boot control' \
  --before-commit <revision> --after-commit <same-revision> \
  --metric /metrics/boot.frames.p50/median \
  --metric /metrics/boot.frames.p99/median \
  --decides 'paired difference near zero in ms, read beside its IQR' \
  -- bench frames worlds/debug --backend directx
```

Without `--plan`, the `boot` window retains the host's initial frame history,
waits for renderer readiness, then runs `--ticks` simulation ticks (default 120,
1..600). `host.frames` reads the retained history, at most its 4096 iterations;
this measures host iterations during boot, not process startup latency.
With `--plan`, the existing sweep plan reader selects its tour and `--stop`
names (all stops by default). Prelude, reset, framing, steps and after-lines
are honored. Capture lockstep is disabled. Before the prelude and first stop,
the boot gets a separate 60-second renderer-ready wait and 180-second cold-bake
wait, within the process budget. Each stop runs its authored frame/step timeline
and settle interval, pauses authority, settles bakes and readiness,
then settles the resulting view's GPU residency,
then resets frame history for its ordinary display-paced measurement window.
There are no still captures or lighting convergence waits in that window.

The `puck.bench.v1` report contains `<stop>.frames.avg`, `.p50`, `.p99` and
`.max`, in ms, read by the sweep's existing `host.frames` parser. Each is a
`BenchMetric` over `--samples` fresh processes (default 1, 1..100): for example
`/metrics/pool.frames.p99/median` is the median of the processes' p99 frame
times, not a percentile computed by pooling their windows. Raw console answers
are kept under `rows`, and process streams alongside the report.

Repeat `--gpu-pass <node/pass>` with the exact names shown by `world.gpu-timing`, or pass
`--all-gpu-passes` to require and report every pass printed by `world.gpu-timing all`.
Each selected pass becomes `<stop>.gpu.<node/pass>` in ms; escape its slash in
a pointer, for example `/metrics/pool.gpu.world~1sdf.world$glass-shade/median`.
Timing is rearmed for every stop and the harness waits for all selected passes
to have a complete timestamp window (32 samples). The value is the console's
rolling mean for that pass. Missing, refused or incomplete timestamps fail the
sample; they never become zero. Additional timestamp waits extend the frame
window. Filing a request uses the same option grammar and stop/pass selection
as execution, so unsupported metric names are refused with available pointers.

`--window` (with `--plan`) reads each selected stop's own timeline as a player
takes it
([streaming and memory](../plans/streaming-and-memory.md)):
the stop's lines pose the body while authority is held, then the stop's timeline
(a route stop's test program) is armed and the World runs display-paced with
lockstep off. Nothing waits on bakes, residency or capture convergence before or
inside it. The window opens at the stop's `opens` tick (default its start) and
closes at its end; every reading is a console line pinned to one of those two
ticks, so each is taken in the drain of its own tick and a change is the
difference of the two answers. It reads `host.frames` (the window's slowest frames
split into phases, in `<stop>/frames.txt`, and the `steps.shed` change), the
`world.residency` blocks of every residency by their names (`owed`,
`owed-frames`, `tiers-owed`, `owed-error`, `refusals`, `relocations`,
`late-stagings`, the gpu-work `unbound` and the landing times), the
`render.record`, `gpu.queue` and `sdf` counters, `host.memory`, `audio.state` and the
body's pose at both ends, and `--gpu-pass` timing at the close. A stop's presented
`captures` become bursts of the frames the display showed (`world.screenshot …
presented`), written beside the report with their per-frame lines on the World's
`stderr.log`. A reading no console line answers is printed `absent` with the step
of the build order that supplies it; a read the World refused is `unmeasured`
with its answer, never zero. A route stop whose arrival box the body misses fails
the sample as off course. `<stop>.window.frames.{avg,p50,p99,max,over,missed}`,
`<stop>.window.produce-work.{avg,p50,p99,max}` and `<stop>.window.steps.shed`
are the metrics, and `<stop>/window.txt` holds the whole report. The
`produce-work` figures are the frame thread's own work in each iteration: a
display-paced interval moves only by whole refresh periods, so work that grows
inside one period shows there and not in `frames`. `--headless` boots without a renderer, so every reading that needs
one reads absent or unmeasured; it proves the timeline and the arrival. Each stop
of each sample is a fresh process, so a window reads the first crossing after
boot:

```sh
puck bench frames --plan worlds/debug/sweep.json --stop route-blends-display --window --backend directx
puck bench frames --plan worlds/debug/sweep.json --stop route-blends-display --window --headless
```

`--backend`, `--width` and `--height` select the renderer and window (2560×1440
by default, the frame bar's size on the RTX 4070); repeatable `--setting <console-line>`
applies single-line console commands after renderer readiness and before settling
(recorded in `settings`); `--cache-dir` forwards the World cache root. `--timeout-seconds`
bounds each process and its calls (default 600, 1..7200); `--output` selects a
parent for a unique report directory. `--json` prints the report. Exit 0 means
every window completed, 1 keeps incomplete evidence, and 2 refuses arguments
or build resolution. `puck measure run --repeats N` pairs these reports and
reports medians and IQR over N independent A/B samples.

## `puck registry`—world name registry

Writes `docs/world-name-registry.md` from `Puck.World.WorldNameRegistry`
(`src/Puck.World.Schema/WorldNameRegistry.cs`): every document field that
carries a state, zone, rule, table, pattern, topology, generator, field, or
dynamics name, with the role it carries the name in, the JSON paths derived by
walking the same source-generated `WorldJsonContext` the loader reads through.
`WorldModuleNamespace` reads the same registry to prefix an aliased import's
names at compose time, so the table and the compose path cannot disagree.

```text
puck registry               write docs/world-name-registry.md
puck registry --check       regenerate in memory and compare against the file on disk;
                            write nothing, exit 1 naming the first differing line
puck registry -h / --help   this text
```

Both modes report each unclassified text position, naming the member and the annotation
that classifies it. A property declares its module name kind and spelling, takes its binding
from its type, or identifies its literal or local meaning. This verb walks the compiled
model; after a model edit, `puck schema --bootstrap` writes this file with every other
generated product from the source model, so there is no rebuild between the edit and the
regeneration. Exit codes: **0** wrote or matched, **1**
drift or an uncovered member, **2** usage error or missing repository root.

## `puck verbs`—console verb catalog

Builds this checkout's `Puck.World` (Release), boots it over
the official world (`worlds/official`) headless and then windowed (a GPU leg), reads each boot's `world.affordances`
manifest and writes the union of the engine verbs (never the world's own
authored commands) with their bindability and audience to
`src/Puck.World.Vocabulary/Assets/puck.console.verbs.json`, which
`WorldConsoleVerbCatalog` embeds: every verb any boot shape registers. A
document's [authored commands](commands.md#document-authored-commands) are
checked against it where no World runs (`puck compile --validate`, the silo's
admission), and a live registry reads it so a line naming a verb only a
rendered World registers passes a headless boot. Each verb carries its value kind and
whether it takes arguments, so a binding row's or sector's command is checked against
it too (named, bindable, `text` accepted, value kind). Regenerate after adding,
renaming or changing the bindability or audience of a console verb.
`--headless-only` boots headless alone, for a host without a free GPU, and
keeps every catalogued verb the headless World does not register; only a full
run drops a verb no shape registers any more. [`puck gate`](#puck-gatethe-change-scoped-gate)
runs `--check --headless-only` on every run and the full `--check` with `--gpu`, so a verb
added without regenerating the catalog fails the gate.

```text
puck verbs                   boot headless and windowed, then write the catalog
puck verbs --headless-only   boot headless alone and keep the catalog's other verbs
puck verbs --check           boot, regenerate in memory and compare against the file on disk;
                             write nothing, exit 1 naming the first differing line
puck verbs -h / --help       this text
```

Exit codes: **0** wrote or matched, **1** drift or the boot failed, **2** usage
error or missing repository root.

## `puck vocabulary`—world authoring vocabulary

Writes `docs/reference/world-vocabulary.md` from
`Puck.World.Transpiler.Vocabulary.WorldConstructs.Table`
(`src/Puck.World.Transpiler/Vocabulary/`): every construct of
`puck.world.definition.v1`'s surface—its keyword, the members it carries with
their kinds and defaults, the document member it lowers to, and what the printer
requires before it may print a document node back as that construct. The
parser's bare-modifier test, the decompiler's sugar guards, and the language
server's completion and hover read the same table, so the file cannot describe a
construct the code spells differently.

What a document *field* means is [`puck schema`](#puck-schemaworlddef-json-schema)'s
and which fields carry names is [`puck registry`](#puck-registryworld-name-registry)'s;
this table is the surface and its mapping onto them.

```text
puck vocabulary               write docs/reference/world-vocabulary.md
puck vocabulary --check       regenerate in memory and compare against the file on disk;
                              write nothing, exit 1 naming the first differing line
puck vocabulary -h / --help   this text
```

Exit codes: **0** wrote or matched, **1** drift, **2** usage error or missing
repository root.

## `puck library`—the standard library

Finds what the standard library (`worlds/standard`) offers, and writes its
reference. Both read every top-level `template`, `function` and `let` and the
comment lines directly above each (`Puck.Transpiler.Modules.DocumentDeclarations`),
the description an editor's hover shows.

```text
puck library search <terms…>            the declarations every term finds in a name, a comment or a path,
                                        best first: kind, signature with defaults, source:line, first sentence
puck library search <terms…> --in <dir> search another package's sources
puck library search <terms…> --limit 50 print more than the default 20
puck library reference                  write docs/reference/standard-library.md
puck library reference --check          regenerate in memory and compare; exit 1 naming the first differing line
```

The reference lists each source's templates and functions with their
signatures and first sentences, then its values, and counts the templates and
functions that have no comment. The local Operator's `puck_library` tool runs the
same search in the adapter's process.

Exit codes for `search`: **0** something matched, **1** nothing did, **2** usage
error. For `reference`: **0** wrote or matched, **1** drift or a source that does
not parse, **2** usage error or missing repository root.

## `puck scan`—source sweep

Parses every `.cs` file under `<root>` **once** (through the shared `FileWalk`,
which reads git's view of the tree; naming an ignored directory as the root
itself still scans it) and
runs the selected analyzers over that one shared corpus, so a full sweep parses
the tree a single time rather than once per analyzer.

```text
puck scan [<root=src>] [--only comments,comment-smells,locks,clones,identity-counters,exact-keys,artifact-paths,duplicates]
          [--against <ref> [--head <ref>]]
          [--output <dir>] [--grouped] [--max-per-chunk N]
          [--min-tokens N] [--min-statements N] [--min-expression-tokens N]
          [--no-blocks] [-h]
```

| Analyzer | Emits |
|---|---|
| `comments` | every non-XML inline comment (`//` and `/* */`). |
| `comment-smells` | those comments bucketed by weakness (sync-coupling / debt-marker / banner-divider / commented-out-code / narrative-history / dead-provenance / unclassified), plus each cross-artifact referent (a shader file name or an `UPPER_SNAKE` define) tagged resolved or dangling. |
| `locks` | synchronization sites, kind-tagged: `lock` statements, lock-primitive declarations, `Monitor.*`/`Interlocked.*` calls, `[MethodImpl(Synchronized)]`. |
| `clones` | structurally identical code, Type-1/Type-2 fingerprinted, in four passes that each leave what an earlier one holds: whole type bodies (a helper type pasted into several files), callable bodies, nested blocks of at least `--min-statements` statements, and outermost expressions of at least `--min-expression-tokens` tokens (a formula copied into callers whose statements differ; `0` skips the pass). `--min-tokens` gates the first three, and `--no-blocks` drops the block pass. |
| `identity-counters` | integer fields of the simulation projects (`Puck.State*`, `Puck.World.Server`, `Puck.World.Schema`) incremented to mint an identity (`mint`: the increment's value is used; `bump`: a statement increment of a field named for identity) that no checkpoint, snapshot or codec member of the same type mentions. |
| `exact-keys` | exact comparisons of continuous inputs where a cache or memo decides: a key type (named as one, or a dictionary's or set's key) comparing float, vector or fixed-point members exactly (`key-type`), a collection keyed directly by a continuous value or a tuple containing one (`collection-key`), an equality of two float bit patterns (`bit-equality`), and an `==` against a remembered continuous field (`cached-compare`). |
| `artifact-paths` | a path into the repository's `artifacts/` directory spelled as a literal in a `Puck.Cli.*` project: a string beginning `artifacts/` or `@artifacts/` (`literal`, interpolated strings included) or a bare `"artifacts"` argument of `Path.Combine` or `Path.Join` (`combine-arg`). Every such path goes through the `Artifact` door of `build/RepositoryPaths.cs`, which is outside the scanned projects, so no verb writes below the working directory. Unlike the other analyzers its records are defects: a scan that records one exits 1. |
| `duplicates` | a branch's duplicate techniques, against the rest of the tree; runs only with `--against` ([below](#the-branch-duplicate-check)). |

The [hazards page](../development/hazards.md) says which recurring defect each
analyzer looks for and how its findings are triaged.

### The branch duplicate check

`puck scan --only duplicates --against <integration-ref>` is the landing check for
duplicate code: a lane runs it before it hands back, and the lead runs it before
it lands a lane. `clones` finds token-identical code over the whole tree, but most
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
summary on the terminal. Exit codes: **0** ran, **1** a selected check
(`artifact-paths`) recorded a defect, **2** usage error, unknown analyzer, or
missing root.

Output is deterministic: files are enumerated in a fixed order, and every
ordering—records, buckets, chunks, clusters—is fully tie-broken, so two runs
over an unchanged tree produce byte-identical bytes.

The comment-smell referent check resolves against **non-comment** source text
plus the shader sources under `<repo>/src`; resolving against comment text too
would let a define cited in a comment resolve against that very comment, which
makes the check a tautology rather than evidence.

---

## `puck creation`—creation reads

The offline reads of a creation. The sculpting library itself (see
`Puck.World.Authoring`'s README: `CreationBuilder`/`StateHoisting`/`SculptPatch`/`ICreationSculpt`)
is reached through the in-engine `creation.sculpt(s)` console verbs.

- `puck creation stats --world <path> [--prototype <id> [--choose <register>=<value>...]]`—with `--choose`, reads the prototype composed with the attachments its look's attachment choices pick when each named `state.body` register holds that whole value (an unnamed one its initial value), printing the composition's identity and the rows it was composed from first; a register no choice reads, or a prototype no look with choices wears, exits 2. Without it, reports a creation's expanded field work, bake groups and encoded program/pose bytes, counts by primitive and blend op, and which shapes use domain ops, onion, twist, bend, rounding, dilate, lift, chamfer, or a panel, plus palette slot usage, named flare/shear/bumps/erode/cells shapes, each part's shapes, and for an animated creation a rig line (drivers, clips, effectors, terms, moving slots, reach and reads) with each moving slot's writers. It builds unit-scale static and pooled rest geometry through the live stampers and lists the global step scale plus every non-unit field-scope clamp, its instance/instruction range, and how many shapes share it, then each program's segments (rigid ones counted). Animated prototypes use the pooled path. Text-bearing prototypes report clamp inspection unavailable because the offline command has no resolved font atlas; inspect `world.budget` in the render host. Field bounds are not measured GPU-time or march-count multipliers. Defaults to every prototype carrying a creation document; a geometry inspection failure exits 1.
- `puck creation shape --world <path> --prototype <id> [--shape <name>...]`—the offline twin of the in-engine `creation.shape`: one line per shape (every shape, or the named ones in the order named) with its authored type, profile, lift, scale and facets, `lowered=` the instructions the renderer emits for the shape alone, `distance=exact`, `bound gain=<g>` (the field is at least `g` times the distance: a non-uniform `Scale` or the superellipsoid gauge) or `uncertified` (a warp, field op, path or sweep), `step=` the march clamp a warp or blend bakes, `cpu=` whether the fixed-point evaluator interprets it as the renderer draws it (the render reading the mesh audit measures a bake against; a regular polygon is the one lowering it refuses), `contact=` what deterministic contact makes of it on a solid placement, and `contact-omits=` the instructions contact drops, under a summary line counting each verdict. It reads the creation canonical and in the engine frame, as a boot composes it. Exit codes: 0 read, 1 the file did not load, 2 an unknown prototype or shape name.

`creation stats` also constructs the whole world's deterministic contact field
through the runtime builder, including solid placements and screens. This runs
even with `--prototype` or when text prevents render-clamp inspection. It reports
`contact: accepted` on success; a contact compilation refusal exits 1 and names
the unsupported operation, including residual nonuniform `Scale`. Non-solid
placements and unplaced prototypes need no contact representation. Acceptance
does not imply render/contact parity: presentation-only facets remain omitted.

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

`puck mesh audit --world <path>` measures every mesh the baked-mesh path stored
for a world against the field each was baked from (`SdfMeshAudit`), and reports
the defects a bake leaves by group, worst first. The bake runs on the GPU alone,
so the audit reads the meshes a World boot stored in its device cache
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
preview` and `mesh scene` do, so a long offline bake takes only the cores other
programs leave idle.

A World bakes each group at the tier its demand asks, not its finest, so with
no `--tier`, `--eye` or `--cpu` the audit reads each group at the finest tier
the store holds a mesh of it at, trying rung after rung from the finest. Each
heading prints the group's keys as the bake prints them (`SdfMeshBakeGroup.Keys`):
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
- `--top <n>` clusters a group reports, `--worst <n>` clusters the closing list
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
  the collapse's levels by the [virtual geometry plan](../plans/virtual-geometry.md)'s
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

`puck mesh preview --world <path> --prototype <id> --output <dir> [--views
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

`puck mesh scene --world <path> [--change <label text>] [--wait <seconds>]` times the irradiance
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
`--identity` and `--backend` name the store as for `mesh audit`. Exit codes: 0
timed; 1 the world failed to load or no static group had a stored mesh; 2 a
usage error.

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

## `puck schema`—world.def JSON Schema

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
file. Only the `--bundle` output, which nothing checks in, adds
`x-puck.identity`, that identity, and `x-puck.commit`, the commit the
generator was built at, as provenance.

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
time. It also writes the name registry (`docs/world-name-registry.md`, the page
[`puck registry`](#puck-registryworld-name-registry) checks) from the same
reflected table, so one run leaves every generated product of a model edit
consistent. A text member with no `[DocumentName]` or `[DocumentText]` refuses
the whole run before anything is written, naming the member and the annotation.
A build of `Puck.World.Schema` whose model table lacks a public property fails
with `PUCKSCHEMA001`, naming `puck schema --bootstrap`.

```text
puck schema                          write the checked-in root, sections, common.schema.json,
                                     projection, silo, counters-report, release-profile and
                                     frame-graph schemas, the portal's TypeScript, the
                                     engine's model shape, and the world name registry
puck schema --check                  regenerate in memory and compare EVERY file against
                                     what's on disk; also catches a stale orphan section no
                                     current model produces; exit 1 on any drift
puck schema --bundle [--output path] emit the single-file equivalent with every cross-file $ref
                                     resolved through named $defs (not a checked-in artifact),
                                     to the --output path if given, else stdout
puck schema --bootstrap              build a private schema-only CLI from the current model,
                                     then regenerate the same checked-in artifacts
puck schema -h / --help              this text
```

After any edit to a document-model type, and when a rename leaves
`WorldModelShape.generated.cs` referring to a removed member, run `schema --bootstrap`
from an existing CLI copy. It builds the current
source with `PuckSchemaBootstrap=true`, excluding only that generated table,
into a private artifacts directory for the whole build closure
(`SchemaBootstrap.ArtifactsDirectory`, under the checkout's `obj`), which it keeps
so a later bootstrap rebuilds only what changed. The build has no wall budget:
it is stopped only when it writes nothing for ten minutes. The temporary
CLI accepts only `schema`; a model-table read refuses explicitly. It runs the
existing reflection generator, with `--check`, `--bundle` and `--output` forwarded
when supplied. A failed build or generation keeps its run directory and logs.
The projects' own `obj` and `bin` outputs are untouched. After regeneration, rebuild normally
and run `schema --check` from the newly built CLI.

Written to `src/Puck.World.Schema/Schemas/puck.world.definition.v1.schema.json` (root)
and `src/Puck.World.Schema/Schemas/schema/*.schema.json` (sections + common),
which already flow to `Puck.World`'s build output (`Assets/**` copies
`PreserveNewest`), so the schema ships beside the world documents it
describes. The same run writes the projection schema beside the root
(`puck.world.projection.v1.schema.json`), the silo document's schema
(`src/Puck.World.Silo/Assets/puck.silo.configuration.v1.schema.json`), and the
schema of the report `puck counters` writes
(`tests/Puck.Counters/puck.counters.report.v1.schema.json`), the schema of the
release profile `puck qualify` reads
(`tests/Puck.Qualification/puck.release.profile.v1.schema.json`), and the
frame-graph schema (`src/Puck.Shaders/Assets/puck.render.graph.v1.schema.json`). Running `puck schema` also DELETES any section file the current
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
of a world package's worlds, which a release publish compiles with
`puck compile --tree`. `.puck`
sources are formatted by [`puck format`](#puck-formatthe-one-formatter), the one
formatter for every source kind.

```text
puck compile [<source.puck|document.world.json>...] [--output <out.json-or-directory>] [--tree <root> [--entry <world>...] [--copy <path>...] [--written <report>] [--check]] [--validate [--budget <lines>]] [--measure] [--profile <n>] [--strict] [--update-assets]
puck decompile <source.json> [--output <out.puck>] [--overwrite] [--embeddings <file.embeddings.json>]
puck embed lock <path> [--check] [--provider <installed-type>] [--settings <json-file>] [--batch-size <n>]
puck embed probe <path> <text> [--space <name>] [--top <n>] [--provider <installed-type>] [--settings <json-file>]
puck embed cluster <input> --clusters <n> [--space <name>] [--epochs <n>] [--seed <n>] [--fork] [--batch-size <n>] [--peak-step <x>] [--finalization <mode>] [--slow-half-life <epochs>] [--puck-table <name>]
puck eval <source.puck> <expression>
puck symbol <source.puck> <name> [--uses] [--root <directory>] [--not <glob>...] [--json] [--quiet]
puck lint <path> [--strict]
puck lsp
puck migrate <name> <path> [--check] [--keep]
```

`eval` reads the source's top-level `let`s, functions and library imports.
It prints a standalone Puck value, including records and lists.
`puck eval worlds/gallery/gallery.puck timeButtonAt` gives the authored
point in gallery coordinates. Pass `"galleryAt(galleryFrame, timeButtonAt)"`
to read the same point in world coordinates. Diagnostics point to the authored
source or to `<expression>` for an error in the command-line expression.
Exit **0** means a value, **1** an evaluation or source error, and **2** an unreadable source.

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

`lsp` serves an editor over stdin and stdout:

- diagnostics, completion, formatting and code actions;
- hover and go-to-definition, across imports;
- signature help inside a template or function call, with the parameter the cursor fills marked and the comment above the declaration;
- workspace symbols, which search the declarations under the workspace's `worlds/` the way `puck library search` does;
- find references, which reads the same declarations and uses as `symbol --uses` (`DocumentSymbolUses`), across the workspace's `worlds/` sources, using an open buffer's text in place of its file;
- inlay hints:
  - the value each computed top-level `let` in view folds to, evaluated for at most a quarter second per request;
  - the kind a state row written without one is given, read from the buffer's last published compile;
- rename, for templates, functions and lets. It edits the declaration and every use, or refuses when a use cannot be placed exactly. A state row or prototype is also named in strings no walk reads, so it is renamed by hand.

`compile` requires source paths unless `--tree <root>` is supplied. With
`--tree` and no source paths, it selects every world `.puck` source (one whose
`schema:` is the world vocabulary's, or absent) and every `.world.json` file
under `<root>` recursively, in ordinal path order; a cartridge source is
selected by its schema, never by its folder or suffix. A world source given
`--validate` without `--output` is validated and writes nothing (its `test` blocks' expectations are compiled over the
composed world too, as installing each test world compiles them, so an expectation the install would refuse is
refused here, and every document its references reach, transitively, is admitted as a running World would admit
it, so a destination that would refuse is refused here; a reached document that `build/HeldWorlds.txt` lists, other
than the root itself, is refused by the reference that reaches it and the chain of documents from the root); a world
source has no committed document beside it. With source paths, it
may report elapsed time, peak process working set, managed allocation and live
managed bytes with `--measure`, then the five sources that charged the most evaluation work units, each with its share
of `DocumentEvaluationBudget.WorkLimit`. The last measure line reports bytes of kept evaluations published and the
time spent encoding and writing them. The command waits for those writes before it returns. With `--profile <n>` it
reports where that work went (`DocumentEvaluationProfile`): the `<n>` functions and templates whose expansions charged
the most, once by inclusive work (their callees' included) and once by their own, each with its calls and its
declaration's line. A profiled compile is answered by no held compile and served no kept evaluation, so every
expansion's work is charged where it is spent, and it runs as long as a cold compile. With
`--validate --budget <lines>` it prints each composed world's
rule price sheet, the one `world.budget.rules` reads in a running World: the tick's work units, the worst tick in
time on every device the world authors against the rules' budget (`WorldRuleTimePricing`), each module instance's
summed lines, and the costliest `<lines>` lines, ordered by their time on the device admission holds to the budget,
with that time, their check and firing units and how each is priced. With
`--rule-calibration <file>` the sheet is priced as though every device carried that calibration (the JSON
`puck bench rules --output` writes), which reads what admission would say before the figures are authored. A world its work alone refuses is priced too. It
compiles only those paths, in the supplied order within one process. Each
source gets its normal adjacent `.world.json` or
`.cartridge.json` output; the first failure stops the batch, leaving earlier
successful outputs in place. `--output` requires exactly one
source, except with `--tree <root>`: every source must lie under `<root>`, each
world document is written to the same relative place under the `--output`
directory, every other file of the tree (a package manifest, fonts, tunes,
cartridges and their sources, pipeline sources) is copied to
the same place, and any other `*.world.json` or `*.puckb` under that
directory is removed once all sources compiled, so the output is the tree as a
bootable package. No run writes one
document file twice: a source whose output lands on a file an earlier source of
the run wrote, exactly or in another letter case, is refused by name (exit 1),
since a document name is unique ignoring case, in the one wording every door
refuses two files carrying one document name in (`DocumentName.Collision`).
`--written <report>` writes the
files the run left under the output directory to `<report>`, one
output-relative path with forward slashes per line in ordinal order, once the
run succeeds; the run removes the report before it starts, so a failed run
leaves none. Which documents a source emits, and under which names, is not its
file name, so a caller reads the report rather than deriving it from the
sources' names. A release publish runs the tree form over the worlds directory
for the entries it ships (`puck compile --tree worlds --entry worlds/official --output <publish>/worlds`),
so a package and the packages it imports by relative path keep their authored
layout. `--copy <path>` (repeatable) replaces "every other file of
the tree" with the files under the folders and the files it names, and checks
document names for collisions only in those folders: a build that ships the packages one
world reads (`puck world player`) names exactly those packages, and with no source
paths the sources are the tree sources among those files.
`--entry <world>` (repeatable) names what the run ships by the worlds, never by
the tree: each entry (a package folder, or a world source or document inside one)
is composed, every file the composition reads is recorded, and the run compiles
the sources among them and copies the packages they lie in whole, the same
shipment `puck world player` plans (`WorldShipment`), unioned over the entries.
A package no entry reads is never composed, compiled or copied, so a world
that no longer composes is harmless to a build that does not ship it. It requires `--tree`
and takes no source paths and no `--copy`.
`--check` compiles the tree into a scratch directory and compares it with
`--output` instead of writing there. It exits 1 naming each file a fresh run
writes that the output lacks or holds with other bytes, and each document,
compiled world or stored package the output holds that the run does
not write. Run over the game's Release catalog, it proves the tree compile is
deterministic across processes; [`puck affected`](#puck-affectedthe-checks-a-change-needs)
chooses it when a shipped world or the code the compile's output depends on
changes.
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
[compiled world](../architecture/worlds.md#compiled-worlds), `<name>.puckb`,
composed where the source sits and drawn for the `boot` instance under the CLI's
machine catalog, and prints one `Compiled world '<path>'` line. A document that
does not parse and draw as a world on its own, such as a module fragment, has no
compiled world: `compile` prints one `Module fragment '<path>' declares no world`
line and still succeeds, since a module fragment (a document with no `schema`)
imports what it lacks from its importer. A document that declares a
world and does not draw is refused, with one `No compiled world for '<path>'`
line naming why. A `.world.json` path compiles to its compiled
world alone, beside the document or at `--output` (a `.puckb` path, or a document
path it sits beside); `--watch` and `--update-assets` refuse one. A `--tree`
run resolves every document name under `<root>` before it writes anything, by
the rule the composer resolves a name by: to the `.puck` source that emits it,
whatever that source's stem, and to its `.world.json` document otherwise, each
source's names read from its parse alone (`WorldSourceIndex`). A `.world.json`
source is written under the output directory as it stands, with its compiled
world beside it, unless the `.puck` source of its exact name emits that name,
which wins and leaves it unshipped. A source carries exactly the names it emits,
so one beside a module library of its name ships, and so does one beside a
composition of its name that declares other worlds. Any other two files
carrying one name, ignoring case — a `.world.json` beside a source of another
stem that declares its name, or two sources emitting one name — are refused by
name before anything is written (`DocumentName.Collision`), as the composer
refuses the same pair. The sweep removes every `*.puckb` the run did
not write along with every such `*.world.json`, so the build ships exactly the
documents and compiled worlds the run wrote.

A `--tree` run also packages every pipeline its compiled worlds name by source:
each `views.graphs` row's `source` (a row naming an engine `package` has none),
resolved from the document's place in the
tree, is compiled with `dxc` from the search path into one
[shader package](shaders.md#the-builds-package-store) under its key in
`packages/` at the root of the output, and every package file joins the report.
It prints one `Packaged pipeline` line for each package it writes or keeps. A
row naming a package directory ships that directory as it stands. A source that
does not exist, does not fit a package or does not compile fails the run (exit
1, or 2 when a shader tool is missing), and the sweep removes every package in
`packages/` that no row of the run names.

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
See [file assets and world composition](../authoring/README.md#pinning-file-assets)
for examples and the distinction between compilation pins and runtime assets.

`--validate` composes the document's `imports` graph **before** validating,
rooted at the source file's own directory—the same order `PuckWorldLoader` uses
at boot. Validating the uncomposed root would report every field its imports
supply as missing, so a document naming imports only validates correctly this
way.

Cartridge sources select `puck.cartridge.v1` and use `CartridgeDocuments.Validate` through the same adapter in
`compile --validate`, `lint`, and LSP diagnostics. The language server supplies cartridge completions, including
for unsaved buffers. Forge paths map back to authored properties and rows.

World engine-schema validation runs only on a ROOT—a document declaring
`schema: "puck.world.definition.v1"` (`WorldSemanticValidator.IsRootDocument`). A World fragment is a MODULE some
other, unknown root supplies fields for, and validating it as a world would
report those fields as missing; `--validate` on a module is therefore a no-op,
and `puck lint` applies the identical test, so the two verbs never contradict
each other on the same file. `puck lint`'s separate symbol-resolution pass
(`Puck.World.Transpiler.Validation.PuckLinter.LintReferences`) composes any
document naming `imports` to resolve names those supply, but
reports an unresolved name only for a root—see
[the transpiler README](../../src/Puck.World.Transpiler/README.md#reference-resolution-lint).

Every verb that validates or composes a world document—`compile --validate`,
`lint`, and `world prepare`—registers the shipped screen-machine engines
(`gaming-brick`, `advanced-gaming-brick`, `tune-instrument`) and installs
`Puck.World.Schema`'s vocabulary hooks through the CLI's one installer,
`Puck.Cli.CliWorldVocabulary.EnsureInstalled`—which composes the same
[extensions](extensions.md) (`HumbleGamingBrickExtension`,
`AdvancedGamingBrickExtension`) into a `WorldMachineCatalog` the way the game
does at boot, so a document naming a shipped `screens[]` engine validates
identically here and there.

`decompile` writes beside its source when `--output` is omitted. An import path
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
directory, or to one named file, and prints each result through the same printer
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

`puck migrate frame <path>` is that kind. It converts every `puck.creation.v1`
creation, written in the retired author frame (x and z mirrored), into a
`puck.creation.v2` creation in the engine's own frame, so it draws, collides and
moves exactly as before ([the creation frame](../../.claude/skills/sdf-authoring/SKILL.md#the-creation-frame)).
The schema version is its marker: a `v2` creation is left alone, so a second run
changes nothing. Run it over the whole `worlds` tree, so it sees every template
and function a creation reads; a template or function both a `v1` and a `v2`
creation reach is refused by name for conversion by hand. Its proof is each
document compared with the retired conversion of what it compiled to before.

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
puck format [<root=.>] [--check] [--allow-unchecked] [--configuration <name=Release>]
            [--only attr-order,member-groups,member-spacing,member-order,null-pattern,
                    string-merge,paren-clarity,logical-lines,arg-lines,ternary-lines,
                    init-order,trailing-comma,decl-spacing,literal-var,named-args,puck]
puck format --file-list <json-array-of-paths> [--check] [--allow-unchecked] [--configuration <name>] [--only <passes>]
```

`<root>` is a directory or a single source, resolved against the working
directory. The walk takes every `.cs` and `.puck` file under it that the shared
`FileWalk` admits (git's view of the tree, so nothing ignored), skips the
quarantined `experimental` trees, and skips any subtree carrying a `.noformat`
marker file (such as spelling-equivalence fixtures that must keep alternate
spellings intact). Generated C# (`*.g.cs`, `*.generated.cs`) is
never formatted.

`--file-list` takes the path of a JSON file holding an array of paths, and both
the file and its entries resolve against the working directory. It replaces
`<root>`: naming both is a usage error. Every phase, SDK whitespace formatting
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

| Pass | Rewrite | In the bare-`format` set |
|---|---|---|
| `attr-order` | one attribute per list/line, alphabetized. | yes |
| `member-spacing` | blank-line grouping between type members; a field's kind is its storage class (const / static readonly / static / readonly / mutable), and initializer-coupled fields/properties share one kind, so each `member-groups` group is one blank-line-delimited unit. | yes |
| `member-order` | a const block or uncoupled property block (same kind + scope) sorted by name; non-const fields and initializer-coupled properties are never reordered, and layout-sensitive/attributed, partial, or directive-bearing types stay as written. | yes |
| `null-pattern` | compiler-resolved `== null` / `!= null` → `is null` / `is not null`; pointer, dynamic/error-bound, and user-defined equality comparisons stay unchanged. | yes |
| `string-merge` | `+` of two string/interpolated literals → one literal (`"a" + $"b{x}"` → `(string)$"ab{x}"`), so message text is searchable contiguously. The explicit cast preserves the concatenation's string type and overload binding. A seam carrying a comment, a verbatim/raw interpolated operand, and any non-literal operand are left alone. | yes |
| `paren-clarity` | explicit precedence parens (`((0 == a) \|\| (0 == b))`), casts included (`((uint)sets.Length)`—bare only under checked/unchecked and as a ternary branch). | yes |
| `init-order` | object-initializer members alphabetized when every right-hand value is syntactically reorder-safe. Setter invocation order still changes; use only where those setters are order-independent (auto-properties and fields satisfy that boundary). | yes |
| `trailing-comma` | trailing comma on a multi-line initializer's last element; a `{ key, value }` element initializer, which admits none, is left as written. | yes |
| `decl-spacing` | one blank line between a local-declaration run and the next statement. | yes |
| `literal-var` | `uint x = 0;` → `var x = 0U;` for suffix-bearing primitives. | yes |
| `named-args` | call arguments named and alphabetized (semantic). | yes |
| `puck` | every `.puck` source parsed and printed back (see above). | yes |
| `member-groups` | fields, properties, and methods each gathered at their first occurrence. Fields use kind order (const → static readonly → static → instance readonly → instance mutable), then accessibility scope, then name; properties and methods use accessibility scope then name, with overloads stable in source order. Struct/record-struct instance-field declarations stay fixed, while constants, static fields, properties, and methods still group; on an unattributed struct this opt-in may change generated auto-property backing-field order. Complete declarations move, so comments and attributes travel with them. Initializer-coupled movable members stay together in source order. A type is left as written when moving could change behavior: attributed or partial types, members carrying `#directives`, or a coupled member that would cross a fixed field or field-like event initializer. | `--only` |
| `logical-lines` | multi-operand `&&`/`\|\|` one operand per line, operator trailing. | `--only` |
| `arg-lines` | a call with >1 argument: one argument per line, hanging close paren. | `--only` |
| `ternary-lines` | `c ? t : f` across three lines, operators leading; a statement-ending paren-wrapped ternary's trailing close parens hang at the root's indent. | `--only` |

The three vertical line-wrappers stay opt-in because their one-per-line layout
is a deliberate choice, not a baseline; `member-groups` stays opt-in because
regrouping a type's declarations changes source and metadata order and is a
reorganization to ask for, not a convention to drift into. Run it with the
default set (or run a bare `format` after it) so `member-spacing` renormalizes
the blank lines the moved declarations carried along.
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
  moved under it; the three line-wrappers (`logical-lines`, `arg-lines`,
  `ternary-lines`) reissue their layout slots outright, so a comment in one would
  be deleted. The syntax-only write guard sees neither: both rewrites still
  parse. All seven therefore decline a construct carrying a comment or a
  preprocessor directive in **any slot they touch**, separators, operators and
  delimiters included—a comment written after a comma belongs to the comma, not
  to either neighbour, and a slot-preserving reorder would strand it.
- **`member-groups` moves complete declarations.** A field, property, or method
  keeps its attributes and leading/trailing comments when it moves. A type with
  any preprocessor directive is left as written because a directive's guarded
  region cannot safely be inferred from syntax trivia alone.
- **Declaration and attribute order is observable metadata.** `attr-order`,
  `member-order`, and `member-groups` deliberately establish source order. Code
  that consumes reflection order, default JSON property order, sequential struct
  layout, or byte-exact metadata must use explicit ordering/layout contracts or
  leave the relevant reorderer off. `member-groups` additionally calls out its
  auto-property backing-field boundary in the pass table above.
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
- **Evaluation-order rewriters are conservative, not omniscient.** `named-args`
  uses the semantic model and declines calls whose moved arguments contain calls,
  mutations, indexers, construction, awaits, or property getters. `init-order`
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
[CI formatting workflow](../../docs/development/ci.md#automatic-pr-formatting)
compiles that result before its separate trusted `pull-request submit-format`
step can append a bot commit; that step reads the artifact as data, takes the
formatting run from `--run-id`, and takes GitHub's own values and the workflow's
token from the environment.

---

## `puck references`—semantic symbol queries

Loads the project graph and asks the compiler what each name means, so the
answer survives extension methods, `using` aliases, overload resolution, generic
instantiation and name collisions—the five places a text search is wrong.

```text
puck references <name>   references to a source symbol, solution-wide
  --declarations      declarations only, no reference search
  --implementers      implementations of an interface or interface member
  --overrides         overrides of a virtual/abstract member
  --derived           derived types
  --containing <frag> keep declarations whose display string contains frag
  --contains          treat <name> as a substring, not an exact simple name
  --ignore-case       case-insensitive name match
  --kind <k,k>        type, member, namespace (default: type,member)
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
src/Puck.Abstractions/Memory/AllocatorExtensions.cs:14:24 decl Method Puck…AllocatorExtensions.Alloc(Puck…IAllocator, nint)
src/Puck.Vulkan/Apis/VulkanNativeCommandBufferRecordingApi.cs:347:35 ref Method Puck…AllocatorExtensions.Alloc(Puck…IAllocator, nint)
```

Records are grouped by resolved definition (display string, then documentation
comment id) and sorted by position within a group, so two runs over an unchanged
tree are byte-identical. Exit codes: **0** a declaration matched, **1** none did,
**2** usage error or workspace load failure.

The declaration search runs at the widest symbol filter and applies `--kind`
afterwards, and it matches an exact name with the same walk `--contains` uses,
so an exact query answers a subset of the substring one and a narrower `--kind`
only removes records. Each project's entry point is asked for directly, because
the declaration index that backs the search is built from what the files spell
and does not carry the `Program` type a top-level-statements file gets.

Four behaviors decide whether a result means what it looks like, and all four
are documented at length in the `symbol-analysis` skill:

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
- **A workspace load failure is fatal.** A partly loaded solution answers "no
  references" indistinguishably from a true zero, so any `Failure` diagnostic
  prints and exits 2 unless `--allow-partial` is passed. The commonest cause is
  an unrestored tree (a fresh worktree): the design-time build resolves an
  incomplete reference closure and the architecture gate's lane profiles trip
  on the missing edges. The refusal counts the projects carrying no
  `obj/project.assets.json`, and the remedy there is `dotnet restore` at the
  tree's root—never `--allow-partial`.

An analyzer or source generator whose file does not exist—a project-built
analyzer not yet built in the loaded configuration—contributes nothing to any
compilation. The load reports it as unresolved, and the verb drops it and names
it once on stderr rather than failing the search; build it in that
configuration to include what it generates.

Loading is not a pure read: it runs a design-time build, which writes generated
files into each project's `obj/<Configuration>/`.

---

## `puck declarations`—declaration inventory

The syntax tier: parse each file and report what it declares. No build, no
restore, no project system—so it covers files no project compiles.

```text
puck declarations [path ...]   declaration inventory, parse-only (default path: cwd)
  --glob <glob> / --not <glob>   include/exclude globs, the same matcher search uses
  --kind <k,k>       class, struct, record, interface, enum, delegate,
                     method, property, field, event, ctor
  --name <frag>      declared simple name contains frag
  --base <frag>      base list contains frag (types only)
  --attribute <frag> an attribute name contains frag
  --members          list members inside each type (implied by a member --kind)
  --doc              also emit XML-doc cref targets, filtered by --name alone
  --json / --quiet / -h
```

Output is `path:line:col decl <kind> <qualified name>[ : <base list>]`, sorted by
path then position, with a `cref` relation under `--doc`. One record is always
one line: base lists, parameter lists and crefs written across source lines are
rendered from their tokens alone, so comments between them are dropped, two
tokens the source separated are separated by one space, and the `///` opening a
continued line of a documentation comment is a continuation rather than a
separator—a cref split across two lines still reads as one dotted path.
`--name` and `--base` filter that same rendered form. Both record forms report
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
variables of a workflow run. [CI](../development/ci.md#dependency-updates)
owns the schedule and its permissions.

Exit codes: 0 done (or `--check` found nothing to move); 1 `--check` found a
move; 2 refused or failed.

---


## `puck baselines`—test baselines

A committed test baseline is recorded by this verb and only compared by its test. Every run of an owning test
writes the fresh copy of each record it compares against to `records/<artifact>` beside its assembly
(`TestRecords` in `tests/Shared`), never to the checkout. The verb builds the test project in Release, clears that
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
puck baselines <artifact>           build, run, and promote the fresh records over the committed files
puck baselines <artifact> --check   build, run, and exit 1 on any committed file that differs
```

An artifact whose `Runs` is above one runs its tests that many times, in separate processes, and refuses when the
runs wrote different records.

## `puck packages`—published NuGet package report

Enumerates every csproj under `src/` declaring `<IsPackable>true</IsPackable>`
(see `build/Packaging.targets`) by the `<PackageId>` `dotnet pack` reads, and
writes the list, in ordinal order, into the GENERATED section of
`docs/site/index.html`, its `<p class="libs">` paragraph, delimited by a comment
pair:

```html
<!-- GENERATED: puck packages -->
...
<!-- /GENERATED -->
```

```text
puck packages            regenerate the section; the rest of the page is untouched
puck packages --check    regenerate it in memory and compare; write nothing, exit 1 on drift
```

The gate runs `puck packages --check`. Exit codes: **0** wrote or matched,
**1** `--check` found drift, **2** a refusal (no repository root, no page or no
section).

---
## `puck wasm-stdlib`—WASM standard library sources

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
puck wasm-stdlib           regenerate every registered generated Rust source
puck wasm-stdlib --check   compare each with the file on disk and its staged copy; write nothing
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

## `puck worktree-report`—removal report

`puck worktree-report --into <branch>` helps a lead review accumulated local
branches and worktrees before removing them. `--into` is the required
integration branch's exact name, local or remote-tracking (`origin/main`), with
no default. An exact local name takes precedence over a remote-tracking name.
Tags, bare commits, revision expressions and paths are refused. The command is
report-only: it never
deletes, prunes, fetches, pushes, or writes refs, objects, configuration, or
indexes, and it never contacts a remote. Removal remains a human or lead act.

Stdout contains one indented JSON document with `into`, `entries`, and `errors`.
Each local branch has an entry; a checked-out branch carries its worktree in
that entry, and a detached worktree has its own entry with `branch: null`.
If a branch is checked out in several worktrees, each worktree is retained.
Entries sort ordinally by branch name, or by the full forward-slashed worktree
path for a detached tree, then by worktree path. Member order is stable.

The `landed` field checks the worktree or branch `head` in this order:

- `ancestor`: the head is an ancestor of the integration branch.
- `patch-equivalent`: `git cherry <into> <head>` contains no `+` commits and
  `<into>..<head>` contains no merge commits;
  individual commits have equivalent patches on the integration branch.
  Cherry omits merges, so it cannot establish that merge-resolution work lands.
- `squash-equivalent`: the stable patch id of `git diff <merge-base> <head>`
  matches the patch id of one commit on `<merge-base>..<into>`. This recognizes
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
and `landed` is `no`. Inventory warnings or a failed worktree inventory appear in
`errors` and block removal of every branch because its checkout status is unknown.

`removable` is true only for landed, clean, readable entries that are unlocked
and protect neither the main worktree nor its branch nor the integration branch,
which for a remote-tracking `--into` is its local counterpart: `origin/main`
protects `main`, while a lane that only tracks `origin/main` is not protected.
The counterpart comes from locally configured fetch mappings, including custom
destinations and remote names containing slashes. A symbolic remote ref uses its
target's mapping. Missing or ambiguous counterpart mappings appear in `errors`
and block every removal because the integration branch's local name is unknown.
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
unreadable worktrees. Missing or unknown `--into`, failure to read the local
branch inventory, or a partial clone under a git without `--no-lazy-fetch` exits
**2** with a reason on stderr.

## `puck lanes`—one line per worktree

`puck lanes` is the lead's lane roster: one line per worktree (the main
checkout first, then by name), read in a few seconds however large the
worktrees are. It is report-only and changes nothing, the lease queue included.
It walks no build output or source tree: it asks git for each worktree's state
with read-only calls and stats the git index, the changed files, the worktree's
`.claude/scratch/` entries (top level only) and the lane's log.

```text
active  <name>  <branch>  ahead <n> files <n> commit <age> "<subject>" write <age> log <age> lease gpu:queued#<ticket>(<turn>/<lanes>,ahead <n>) brief <id> done
```

`--json` writes one JSON object per lane instead: the row's members with
`base`, `now`, `stallMinutes` and each age in seconds; it does not combine with
`--watch`.

- `ahead` counts commits on the branch that `--base` (default:
  the branch the main checkout holds) lacks, and a `--base` that names no commit
  is refused (exit 2); `files` counts paths with a staged or unstaged change.
- `commit` is the last commit's age and subject; `brief` is the last `Brief:`
  trailer between the base and HEAD.
- `write` is the age of the newest write among the git index, the git log of
  `HEAD`, the changed files, the scratch entries and the lane's log.
- `log` is `.claude/scratch/<name>.log` (or `<branch>.log`) in the worktree or
  the main checkout: its age, and its final `codex exit N` or `agy exit N` line
  when the log ends with one.
- `lease` lists the `gpu`, `heavy` and `build` leases the lane holds
  (`gpu:holding`) or waits for (`gpu:queued#5(2/3,ahead 4)`: ticket 5, the
  lane's turn 2 of 3 in the round, four admissions before it). A holder or
  waiter belongs to the worktree whose path it recorded as its checkout,
  whatever its holder name; one whose CLI recorded no checkout is matched by its
  lane name against the worktree name, the branch, or the branch's last segment.
  A holder counts only while a process holds the lease's guard lock.
- `mode findings-only` marks a lane that delivers a report instead of commits:
  its `.claude/scratch/<name>.task` file holds `mode: findings-only` (and may
  name `report: <path>`), or its log's Codex header names a read-only sandbox.
  Its report is that path, else `.claude/scratch/<name>-findings.md` in the
  worktree or the main checkout; `report <path>` shows it once it is a
  non-empty file.
- The first column is the lane's state, what it delivered before whether its
  process ended: `done` or `blocked` (the last commit's `Brief:` trailer);
  `reported` (a findings-only lane's report); `exited` (the log ends with an
  exit line and nothing was delivered, which `--watch` says); `active`; `main`;
  or `STALL`, an active lane that shows no progress for `--stall` minutes
  (default 30) while it neither holds a lease nor waits for one. A writer's
  progress is its newest write; a findings-only lane writes nothing until it
  reports, so its progress is its log's growth, and one whose log is still
  empty is never marked.

`--json` prints the same rows as one JSON document with ages in seconds.
`--watch <minutes>` polls every `--interval` seconds (default 30) for that long
(0 until cancelled), prints one summary line, then one line per change: a lane
finishing, stalling or resuming, a lease changing, a lane appearing or leaving.
Run it as the lead's one background monitor. Exit 0; 2 for a bad option or a
directory that is no git worktree.

## `puck branding`—maintained assets

`puck branding` reads `branding/manifest.json`, hashes every canonical file
(no hash is recorded) and checks each required source reference, then synchronizes every non-deferred copy.
The command preflights every source, destination, duplicate output, and wiring
entry before it writes, and refuses rooted, escaping, or reparse-point paths.
A copy the manifest marks `deferred` still has its destination path checked
but is never written; no copy in the manifest carries that mark.

```text
puck branding             synchronize canonical assets into their consumers
puck branding --check     check each copy against its canonical file, and wiring, without writing
```

Exit codes are **0** for a successful synchronization or matching check, **1**
for a manifest, copy, or wiring problem, and **2** when no repository root
can be found. The authoritative asset map and variant rationale live in
[`branding/README.md`](../../branding/README.md).

## Documentation

- [Engine manual](../README.md)
- [Development](../development/README.md)
- [API reference](../api/index.md)

## puck lease—shared machine work

Run `puck lease gpu --holder <lane> [--lane <lane>] [--wait <seconds>] [--kind <kind>] [--cold] [--exclusive] -- <executable> <arguments...>`, or replace `gpu` with `heavy` (which takes `--kind` and `--exclusive`) for a heavy suite or `build` for a World build (the one the World build store takes itself). Options precede `--`, which the command must follow: a token that reaches the command before `--` (a mistyped option, or a missing separator) is refused at parse time, before any queue wait. The executable receives the remaining argument vector without shell expansion. The child keeps the caller's output streams and exit code. A refused acquisition exits 2; cancellation exits 130 and kills the child tree before releasing the lease.

The GPU lease defaults to the `HostStartKind.WindowedWorld` peak. For a bounded small device check that boots no World, add `--kind Step`; other declared `HostStartKind` values select their own expected peak. `--cold` says the command boots a World with an empty mesh store, whose cold bake is judged by its own, larger, measured peak. Both change the child command's memory estimate, while the same RAM, commit, disk and device admission applies; the lease is shared with other admitted device holders unless `--exclusive` (a timing leg) keeps it to itself. Full CPU/memory-heavy suites still take the heavy lease too. A verb that starts a device World takes this same lease through its World launch, nesting under a `puck lease gpu` it runs beneath.

The main checkout, found through Git's common directory, owns `.claude/leases/<name>/holder` for all its worktrees. The holder records the holder name, UTC acquisition time, process ID and process start ticks on four lines, and the lane on a fifth only when it is not the holder's first word; it is replaced whole, so a reader never sees it half written. The checkout the holder works in is recorded beside it, in `<name>/checkout`, and a ticket's in `<name>.checkouts/<ticket>`, each with its owner's process ID and start ticks, so a file a crashed holder or waiter left is never read for the next one. A persistent sibling `<name>.guard` file is held exclusively for the command's lifetime; it is not removed, because replacing the locked file would let competing processes lock different files. The holder directory is removed on exit, including child failure and Ctrl+C. A taken lease refuses immediately unless `--wait` supplies a nonnegative number of seconds. Waiting uses the CLI clock.

The `build` lease takes one holder. The `gpu` and `heavy` leases take up to `LeaseFiles.SharedSlots` holders at once each, one per slot directory (`heavy`, then `heavy.2`, `heavy.3` and on; `gpu`, `gpu.2` and on), each with its own guard, holder and sidecars; the queue and rotation stay the lease's, shared by every slot, so lanes rotate through one queue however many holders run. How many run is host admission's decision (below): a start is granted a free slot when admission covers its expected peak beside what every running start and every other admitted hold still has to grow, and, for a device start, the GPU's video memory is not full. `puck lease heavy --exclusive` and `puck lease gpu --exclusive` wait until no slot is held, take the first, and keep every other slot empty while they run; a quiet window drains every slot the same way. A hold taken without an admission (a raw `CliLease` acquisition) is exclusive too, since nothing measured whether a second would fit. Each holder records a hold sidecar beside it, `<slot>/hold` (its process ID and start ticks, the profile it was admitted as (`HostStartProfile.Name`), whether its work opens a device, and whether it is exclusive), read only for the holder it names. `CliLease.AdmittedHolds` lists those of the gpu and heavy slots for every other process's host admission, and `puck lease list` prints every holder of a lease, with `, exclusive` on an exclusive gpu or heavy one.

Admission rotates between lanes and is first come, first served within a lane. A lane is the first word of `--holder` (`example-lane timing run` is lane `example-lane`), or the value of `--lane` when given; `puck_world_start` passes its `lane` argument the same way and names the checkout's directory when it gets neither `holder` nor `lane`. Every acquisition, even `--wait 0`, takes a ticket in the sibling `<name>.queue` directory: a file named by a zero-padded sequence (the highest present plus one, claimed with an exclusive create) holding the same metadata lines as a holder. Each time a lane takes the lease, the sibling `<name>.rotation` directory records it as the most recently served (one file per lane, holding a serial one above every other lane's). The guard goes to the oldest live ticket of the lane served least recently. A lane that has never held the lease takes the serial of the lane served most recently as it first queues (the same file, created whole and never over a serial a holder wrote), so a new lane ranks behind every lane served longer ago and behind a lane served at the same point whose ticket is older, never ahead of a lane that was already waiting. A lane with three queued runs gets one turn per round while other lanes wait. With lane A queued three times ahead of lanes B and C, once each, runs are admitted A1, B1, C1, A2, A3. A holder that exits and immediately acquires again queues behind every other lane already waiting, and a newcomer cannot overtake a lane that has waited, because a newcomer's lane is served after theirs. The wait message names the holder, how many tickets are ahead in this order, and the lane's turn among the queued lanes (`lane a is 2 of 3 in the round`). A ticket is removed when its waiter acquires, times out or is cancelled. A ticket whose process has exited (or whose PID was reused) is deleted by the next waiter that looks, and a ticket whose metadata never became readable is deleted once ten seconds old, so a power trip leaves nothing that blocks admission. The queue lives beside the lease, so a child lease under an ancestor holder queues in `<name>.child.queue`.

Heavy suites in `gate` and `affected` use this same lease through admission
and execution, and so does every verb that bakes, audits or traces in its own
process rather than in a World it starts (`mesh audit`, `mesh preview`,
`mesh scene`), and the browser engine's publish (`official engine`, and
`official build` without `--engine`): each takes it through
`WorldAdmission.HoldHeavy` (`HeavyLease.Hold`) before its work, so a heavy verb
admits itself and is never wrapped in `puck lease heavy` by hand. A verb whose
work runs in child processes (the publish) records the peak of its whole process
tree, read from a job object, rather than its own. A run that reads every group (`mesh
scene`, or `mesh audit` with no `--group` or `--prototype`) is an `OfflineBake`
and is admitted right after its arguments are read, before it loads the
document, whose compiled form alone holds over a gigabyte. A
filtered run is sized from its selection once the world is composed and planned
(`MeshCommand.PeakOf`: one creation group is a `Step`, anything more, or a world
group, an `OfflineBake`), because which groups a filter names is known only from
the plan; `mesh preview` always names one prototype and is sized that way. The
verb waits with the wait lines above for at most
its `--wait` seconds (`CliLease.DefaultWait`, two hours, by default; `--wait 0`
refuses at once), and is refused with exit 2 and the reason on one line. An
`OfflineBake` has its own peak (`HostLoadThresholds.OfflineBakePeakGb`, held to
the machine) rather than a heavy test suite's, because a hold is never observed
into a window: a test suite this machine measured small would otherwise let
every bake in at that figure. Two such verbs started together share the machine
by the admission below: the second counts the first's hold growing toward its
peak and, beside a running heavy hold, waits while the CPU is at capacity. On a
platform that enforces no commit limit (Linux without strict overcommit), free
memory alone judges them, and the `gate: admitted` line says so. The lease's
headroom pass only waits; its reserving pass prints the one `gate: admitted`
line. Admission changes when the
verb's work starts, never what it prints on stdout. A verb invoked inside a process that already holds the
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

The lease root also records the lease protocol, `.claude/leases/protocol`: one
integer, the highest `CliLease.Protocol` any CLI that queued there speaks. Every
pass checks it under `admission.guard`. A CLI that speaks a higher protocol
raises it; one that speaks a lower protocol refuses (exit 2), naming both
protocols and the rebuild, withdraws its ticket and grants nothing, instead of
queuing beside CLIs that read the lease files differently, and `puck lease list`
prints a `protocol:` line first while the mismatch lasts. The protocol is raised
in any change to what the lease root's files mean (holders, tickets and their
sidecars, rotation, the quiet reservation, the child layout, the gpu and heavy slots and
the hold each records, readiness and profile marks)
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
process's own work), so the gpu hold's expected peak is not counted against it
twice. It cannot wait on its ancestor's lease. It does wait, bounded by its
`--wait`, while a `puck lease quiet` window is queued, and that window drains the
same `gpu` lease its ancestor holds, so the pair resolves only when the verb's
wait ends.

`puck lease heavy` and `puck lease gpu` also pass the host admission before they hold their lease
and before the command runs, the one `gate`, `affected` and the MCP server's World start wait on
([`puck host load`](#puck-host-loadadmission-lines-for-the-machine)'s thresholds): free memory
above the pressure threshold, commit headroom that covers the start's expected peak in private bytes
(the machine's observed peak for that start's profile, plus what admitted starts still running and other processes' admitted holds have left to grow) and still holds the
commit reserve (10% of the commit limit), free memory that covers the start's expected private working set (measured per profile the same way,
plus the same private working-set growth) and still sits at the pressure floor, free disk
over the pressure threshold, and, for `gpu`, room on the GPU: while another device process or another
process's device hold is working (an idle one gives its place back), the dedicated video memory in use
(`HostGpuMeter`: the `GPU Process Memory` counters against the adapter's recorded size) must be under
`HostLoadThresholds.DeviceFullPercent` (`--device-full`, 95%) of the device's, and a GPU the platform cannot measure
reads as full. A lone device start is never held back. A `heavy` start beside another process's running heavy hold also waits while the CPU
is at or over the capacity threshold (`no CPU headroom: cpu=95% with 1 other heavy holder(s) running ...`);
a lone one runs under any CPU load, which only slows it. Another process's hold counts its holder's whole
process tree toward the hold's `--kind` peak from the grant, before any start in it appears, or the growth
of the tracked starts inside the tree when that is more, never both; it tapers and goes idle as a start
does. The process's own holds and its ancestors' are left out, so a verb under `puck lease heavy` does not
reserve its parent's peak again. The wait is bounded by what `--wait` has left, so `--wait 0` refuses at once
(exit 2, ticket withdrawn) when the machine has no headroom; wait lines go to standard error
(`gate: waiting for host capacity before lease heavy <holder> (at most N minutes): no memory
headroom: commit headroom 16.0GB (admission needs at least 24.4GB (18.0GB expected peak of a windowed World plus 0.0GB still to grow in 0 admitted start(s) plus the 6.4GB commit reserve)).`) and a heartbeat repeats them
while it lasts. The final refusal names the last blocker even before a heartbeat
is due; growth shortfalls also name the live starts by kind and PID. `lease build` and `lease quiet` take no admission of their own: a World build
holds its own limits, and a quiet window settles on the same readings.

Every `Puck.World` process the CLI starts goes through one launch, `WorldLaunch` (`Puck.Cli.Harness`): `puck test` for each worker process, `canary`, `sweep` (its budget stands still while it waits), `motion`, `counters`, `qualify`, `docs citations`, `verbs`, `bench startup` and the MCP adapter's `puck_world_start` (whose `measure` start holds the quiet reservation and so takes no lease of its own, `WorldLaunchRequest.Reserved`). It resolves the build (with Vulkan SPIR-V when a World that opens a device boots on Vulkan or on a backend its document picks), parses `--backend` through the World's own spelling (`WorldBackendTokens`), builds the shared arguments (`--devices none`, the backend, state directory and exit backstop), and admits the start. A headless World takes no GPU lease; heavy workers take `heavy`, and device Worlds take `gpu`, through `LeasedAdmission` and `CliLease`'s single grant door. A ticket waiting for headroom is marked under its queue's `.blocked` sibling directory and skipped by grants. It retains its sequence and its lane's service history. After an unreserved preflight, the grant door takes the resource guard and reserves on a fresh reading with a zero wait. If headroom changed, it releases the guard and parks the same ticket again; only a successful reservation serves the lane. Among eligible tickets, the oldest ticket of the least recently served lane wins. Both the resource guard and `admission.guard` are free during the capacity wait.

`WorldWorkHold` shares an execution hold among live Worlds of the same resource, holder and lane, including parallel test workers. Each joining start waits for headroom on its own readings without giving up a sibling's hold. A start beneath an already executing lease (this process holding it for another lane, or an ancestor, including an outer `puck lease`) waits like any other: only the reservation made under a lease's own guard is a single reading, and a start is refused early only when it can never fit the machine, named in the refusal. A start's own bound (`puck_world_start`'s `timeoutSeconds`) spans the lease queue and the headroom wait. Device admission also needs room on the GPU (above), apart from the waiting process's own Worlds. The admission reserves growth only while a process is still growing: it tapers
the unused reserve over one minute without a material allocation (64 MB),
releasing it entirely at the plateau and restoring it if growth resumes. A start that has gone idle
releases its reserve too: one that used under `HostStartTracker.BusyCpuSeconds` of CPU over a
`HostStartTracker.Plateau` (a hung test run, whose private bytes may still wobble past the material step and so never
plateau by memory alone) holds what it holds now and nothing more is expected of it. The tracker that sees the window
pass marks the start idle for the whole machine (`StartIdleness`, a file named by process id and start ticks under
`start-idle` in the lease root, holding the idle-since time and the kind), any observer that sees the start use CPU
again removes the mark, and a heavy suite no longer waits for the idle run to exit: an idle run does not hold the
machine's one heavy slot, since the memory it holds is already in the headroom a start is admitted by. Admission
never stops or times out the process; its owner decides that. `puck lease list` and `puck host load` name it
(`idle since`). A World
that reports ready also releases its reserve: the launch reads the World's output and marks it ready (`WorldReadiness`, a mark beside the leases) once a headless World answers on its console or publishes its attachment, or a device World's renderer is ready or its bakes settle, and from then on its actual usage is what counts. Beyond that usage a ready World reserves exactly the host bytes its own memory account has promised and not yet allocated, which no reading from outside the process can see: the World prints `[memory: host promised B bytes]` (`MemoryPromiseLine`) whenever that figure moves by 64 MiB or more or reaches or leaves zero, and the launch records the latest figure (`HostPromises`, a mark under `host-promise` in the lease root). The figure is the World's promise, not an estimate, and a World that has printed none promises nothing: a bake it begins after ready (a reload, a row edit, demand resampling finer, a promotion) prices each group exactly once it plans the group's lattice and admits it against the machine's measured free memory in process (`MemoryAccount`'s authoring allowance), so until then its own door paces it, and a start admitted meanwhile slows the bake without overcommitting the machine. Each start names its profile (`HostStartProfile`): its kind (a windowed World, a headless World, or a `--test-batch` replica) and, for a windowed World, the backend it boots on, whether its mesh store is warm or cold, and the world document it boots (`HostStartProfile.DocumentOfWorld`: the `--world` path's last name up to its first dot, so a checkout's `worlds/debug`, its `debug.puck` and a player install's compiled document of it are all `debug`, and a gallery-only root world beside it is measured apart; a run that boots a staged copy names the world it stands for, `WorldLaunchRequest.AdmissionWorld`). The launch predicts the store once (`WorldLaunchRequest.PredictProfile`): a World reads and fills only the set of its `--cache-dir`'s `meshes` folder, or of the per-user store, that its build's bake identity names (`MeshBuildIdentity.ValueOf`, read through the build's own code, the identity `puck mesh identity` prints), so the store is warm only when that set holds an entry, a store holding only another build's sets bakes every mesh as an empty one does, and a build whose identity cannot be read is predicted cold and records the profile for every observer (`StartProfiles`, a file named by process id and start ticks under `start-profile` in the lease root); the World's own `[sdf.mesh-bake] start ... baking=N` report before it is ready makes its store cold whatever was predicted, so the cold bake's far larger peak is learned apart from a warm session's.
`HostStartTracker` keeps, per profile, the private-byte, private working-set and working-set peaks of its last ten observed
processes (plateaued, or finished after a full plateau window; a shorter run counts only to raise a profile that has
observations). The estimate uses the largest recent peak for a cold windowed bake and the 80th percentile
for other starts. A peak ages out after ten newer observations. A live process above the estimate is still
counted at its own usage. The windows persist per machine in the
shared lease root, one file per profile name (`WindowedWorld`, `WindowedWorld.vulkan`, `WindowedWorld.directx.cold`, `WindowedWorld.vulkan@debug`, `HeavySuite`) under `HostStartTracker.ObservationDirectory` (a line per process:
start ticks, process id, private GB, private working-set GB, working-set GB). Every CLI copy on the machine
rewrites these files, so a change to their lines or names takes a new directory name and raises `CliLease.Protocol`. An exclusive sibling guard merges each process's own new
observations into the file, which decides the estimate: a long-lived CLI or MCP session holds nothing the file does not.
A process reads only the files of the profiles it judges. An observation of a document's start is also one of its kind,
backend and store with no document (`HostStartProfile.AnyDocument`), so a document this machine has not measured, and a
start that names none (a `puck lease gpu` hold), is judged by what any World of that kind reached here, and by the fallback
(below) only when nothing of the kind has been measured. `puck host load` prints a demand line for every measured profile.
An estimate the machine could not hold even with every admitted start gone (its private bytes against the commit headroom
plus the live starts' private bytes and the reserve, its private working set against free memory plus theirs and the pressure
floor) is not waited on: the start is judged by the lesser of the estimate and the profile's fallback (below). No wait for an
admitted start would admit it, and a profile whose estimate refused every start would run nothing that could lower it, so one
pathological session would lock its profile out for good. The start still has to hold the commit reserve and the pressure floor
beside the live starts' remaining growth, and the demand reports the figure judged.
A profile this machine has not measured itself (its document included) is a guess, and a guess refused with nothing else
running would never run, so never be measured. Its private working set is held to the free memory the idle machine leaves
above the pressure floor. A start of it alone (no live Puck start, no other process's hold, no reservation of this
process's own) is judged in commit by its lone need, its expected private working set: every privately resident page is
committed, so no start can need less. It reserves its whole guess for the starts this process asks next, runs, and records
what it reached as it stops (`HostStartTracker.Finish`), so a machine learns a profile on its first boot. Beside other Puck
work the whole guess judges it, so admitted work never grows into a start that guessed low. A step is never tracked once it
runs, so its whole guess judges it alone too. The admission line names the lone need beside the expected figure
(`6.3GB lone need (9.0GB expected) of a test-batch replica`).
A windowed World with a cold mesh store is never lowered to a lone need, measured or not: its figure is what a bake of every
mesh reaches, no guess at a play session, and a cold bake let in at a warm session's least commit drives a small machine out of
memory before it can teach anything. It is judged as a measured profile is, by its cold figure: this machine's cold window of
its document, else its cold window of any document, else the cold fallback, and only an estimate the idle machine could not
hold falls to the lesser of it and that fallback.
A start whose least figure on an idle machine (its lone need for an unmeasured profile other than a cold windowed World; for a
measured one or a cold windowed World the lesser of its estimate and the fallback) plus the commit reserve exceeds the commit limit, or whose private working set at that figure plus the
pressure floor exceeds the installed memory, is refused by name at once (`gate: refused <step>: a windowed World can
never be admitted on this machine, it needs at least ...`) instead of waiting out the bound. Before the first observation, `HostLoadThresholds.DefaultPeakGb`
provides the private-byte fallback: the profile's figure from a large machine (a windowed World with a cold mesh store 22 GB, with a warm one 18 GB), held to what a Puck process's
account lets it reach on this machine's installed memory: the host budget it plans its storage to (`MemoryAccount.DefaultBudgetOf`,
three quarters of it) less the free memory its authoring work leaves the machine (`MemoryAccount.AuthoringMarginOf`, an eighth),
the bake being what sets a session's peak. That is five eighths of the machine: 10 GB on a 16 GB machine, the top of the 8 to
10 GB private a windowed World read there, and above every profile's figure from 32 GB up. `HostLoadThresholds.ResidentFraction` (0.7) of the profile's expected
private-byte peak is the private working-set fallback until the profile's private working set is measured. The ordinary host samplers feed this same tracker,
including during a benchmark; no separate admission or sampling service runs.
A start's reservation stays local to the process that admitted it, and the start's launch (`WorldLaunch`) owns it: the launch ends it as soon as the World's process stands and is marked with its profile, so every reader counts it as a live start, or when the process has exited, and no reading is awaited to answer it. A reading taken before the reservation ended still counts it (`HostStartTracker.Epoch`), so a start never goes uncounted between a reading and its process. A start inside a process that already stands (a World booted by `WorldAdmission.WaitInProcess`, which `bench` and `determinism` use, or a serving test worker's next batch) holds its expected peak until the launch or the World's holder disposes it, so a row of them never stacks. A caller that owns no reservation (`puck lease`, `puck gate`) reserves nothing in its own process; another process counts the lease it holds from the lease's record. The wait is the same bounded, heartbeat-printing one, and a start the bound refuses fails with `HostAdmissionRefusedException`, which a verb reports as it reports any process that would not start. Every World joins a job the operating system ends with the CLI on Windows, so a killed verb leaves no World running.

### `puck lease list`—who holds what and who waits

Run `puck lease list` to inspect the shared lease directory. It prunes unlocked
holder metadata for every resource under that resource's exclusive guard; a live
guard is never removed, and the persistent guard file stays in place. The OS
releases a dead process's lock, so the next waiter acquires it without waiting
for metadata cleanup or a stale-age threshold. For each of `build`, `gpu` and `heavy` it prints one line, `idle` or `held by <holder> (lane <lane>) for <time> from <checkout>`, followed by the queued count. If cleanup is refused or a holder releases during inspection, it can still label leftover metadata `stale: no process holds its lock`; that metadata cannot block acquisition. Under it, one line per live waiter in rotation order (parked tickets retain that position but grants skip them until headroom returns): its holder, lane, checkout, how long it has waited, its lane's turn among the queued lanes, and how many admissions come before it. The verb takes no ticket, deletes no dead ticket, and writes no rotation serial, so it can run at any time beside any lease (it reads through `CliLease.Inspect`, the reader `puck lanes` uses). A lease a holder's descendants hold as a child of it (`<name>.child`) is not shown. The lead reads it for lease pressure ([orchestration](../../.claude/skills/orchestration/SKILL.md#schedule-machines)).

```text
build: idle
gpu: held by <lane-a> timing run (lane <lane-a>) for <time>; 2 queued
  1. <lane-b> gpu (lane <lane-b>) waiting <time>; lane 1 of 2 in the round, 0 ahead
  2. <lane-a> retime (lane <lane-a>) waiting <time>; lane 2 of 2 in the round, 1 ahead
heavy: idle
idle start: HeavySuite PID <pid> has used no CPU for <time>; admission no longer waits for it to grow or exit
```

The last line appears for each tracked start (a heavy test run or a World) that has used no CPU for a plateau
(`StartIdleness`); it is how a hung test run shows, and the verb reads the marks without removing any.

`puck lease list --json` writes one JSON object per lease instead: `lease`,
`holder`, `lane`, `checkout`, `since`, `alive`, its `queue` in admission order
(each waiter's `holder`, `lane`, `checkout`, `since`, `ahead`, `position` and
`lanes`, plus `admissionBlocked` for a parked ticket), and the `recordedProtocol` and `protocol`.
An idle start follows as its own object: `idleStart` (its kind), `processId` and `since`.

### `puck lease quiet`—a settle window

Run `puck lease quiet --holder <lane> [--lane <lane>] [--wait <seconds>] [--settle <seconds>] -- <executable> <arguments...>` to reserve a priority measurement window. Once a quiet ticket is queued, **no root grant is issued**: only the reservation's own drains and acquisitions nested under a live holder (any holder, the quiet owner included) are granted, so a holder's own descendants still finish. `CliLease.TryAcquire` is the single grant door; its short `admission.guard` lock also serializes ticket registration, closing the check/grant race. Current holders finish without being stopped; later root grants wait and say they are waiting for the measurement window. Ordinary work keeps its lane rotation.

The reservation drains and holds `heavy`, `build` and `gpu`, then samples the same readings [`puck host load`](#puck-host-loadadmission-lines-for-the-machine) prints until the machine stays idle for `--settle` seconds (default 30; zero explicitly skips settling). Idle means no GPU work, no other heavy test run and host capacity. `--wait` bounds acquisition in total, including a current holder that does not finish; the settling bound is `--wait` plus `--settle`, starting after the sampler
collects its initial CPU window. Thus `--wait` bounds only the extra wait for
load to clear; the required idle settle always gets its full time, including
with the defaults `--wait 0 --settle 30`. The foreign load over that idle settle is the machine's background (the desktop, a game client, the agent session), which no lease drains: it is recorded beside the reservation as its baseline (`quiet/baseline`, keyed to the holder's process like every sidecar and gone with the reservation), and every timing taken beneath the reservation is judged by the load above it ([reading provenance](#reading-provenance)). A refusal releases the reservation and all partial holdings. The command's descendants can take serialized nested leases for sweeps, Worlds and builds. Every exit releases resources in reverse before releasing the reservation. Child failure preserves its exit code; cancellation kills the child tree and exits 130. Processes outside the lease protocol remain visible to the idle sampler; quiet never suspends or kills them.

The exclusive guard handle proves ownership; holder metadata is diagnostic. Once the admitted waiter owns the guard, it replaces leftover metadata, including missing or malformed data and an alive adapter PID left when a Windows reader delayed cleanup after a World exited. Disposal always releases the guard even when directory deletion is delayed. Metadata readers permit deletion, and an unreadable queue ticket counts as occupied until it can be read or disappears. A live guard never expires. Never unlink its file or remove an active holder manually. The sandbox must allow writes to the shared lease directory; a refusal to write is an infrastructure error, never permission to run without the lease.

## `puck agents link`—native skill discovery

Run `puck agents link` from each checkout or worktree. It creates
`.agents/skills` pointing to that checkout's `.claude/skills`: a junction on
Windows, a directory symlink elsewhere. Repeated runs leave a correct link
alone. `--check` inspects without writing. An ordinary file or directory, a
link aimed elsewhere, or a missing source is refused without replacement.
Only the link is ignored; the `.agents/` JSON configurations remain tracked.
Exit 0 means the link is correct, exit 1 means `--check` found drift, and exit 2
means creation was refused or failed. The verb never edits home configuration or hook trust.

`puck agents provenance [--checkout <dir>] [--project-root <dir>]` checks which
checkout a session's agent configuration comes from. It reads `.claude/agents`,
`.claude/skills`, `.claude/hooks`, `.claude/settings.json` and `AGENTS.md` in
the checkout the session works in (`--checkout`, default the current
directory's), the project root Claude Code loads agents, skills and hooks from
(`--project-root`, the `CLAUDE_PROJECT_DIR` its hooks see; without it only the
other two are compared), and the main checkout (the
parent of git's common directory). Each path's key is computed at run time from
git's committed entry and the bytes of every changed or untracked file under
it, and nothing is recorded. It prints each checkout with its branch, and exits
0 when all agree, 1 with a `MISMATCH` line per differing checkout naming the
paths, both checkouts and their branches, and 2 when a checkout cannot be read.
Claude's SessionStart hook runs it on startup, resume and compact, and the lead
runs it before dispatching lanes
([orchestration](../../.claude/skills/orchestration/SKILL.md#launch-capabilities)).
