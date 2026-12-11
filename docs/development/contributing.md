# Contributing to Puck

This guide covers setting up a machine, the edit-and-run loops, verifying a change, and the toolchain and hardware hazards you would otherwise meet. The [project map](../project-map.md) owns project ownership and layering, the [architecture guide](../architecture/README.md) the engine's boundaries, and the [CI guide](ci.md) hosted validation and releases. [AGENTS.md](../../AGENTS.md) holds the working rules every agent follows.

## Setting up a machine

A person and an agent need the same toolchain. CI runs on Windows and Ubuntu, so a Linux machine differs only where this list says; nothing is verified on macOS.

Harness settings a tool reads from the project are versioned: `.claude/settings.json`, `.claude/launch.json`, `.claude/agents/`, `.claude/hooks/`, `.mcp.json`, `.codex/config.toml`, `.codex/hooks.json`, `.codex/rules/`, `.agents/*.json` and `.agents/plugins/`. The only home-directory policy a machine needs is listed under each tool below. Login and hook-trust state stay local.

- **The .NET SDK `global.json` pins.** Roll-forward is disabled, so install exactly that version (`dotnet --version` in the checkout prints it), and add the `wasm-tools` workload (`dotnet workload install wasm-tools`), which `Puck.World.Browser` needs.
- **LLVM 19.1.6 or later**, with `clang` (ARM target) and `ld.lld`. Discovery searches `PATH`, then `%ProgramFiles%/LLVM/bin` on Windows, or `/usr/local/bin`, `/usr/bin`, `/opt/llvm/bin`, `/usr/lib/llvm-*/bin` and `/opt/llvm-*/bin` on Linux; `PUCK_LLVM_BIN` names an exclusive directory instead. The AGB BIOS compiles from source on a cache miss. Without the tools only that machine refuses, by name, and the World boots the rest.
- **Rust 1.96.0 or later with `wasm32-unknown-unknown`**: `rustup toolchain install 1.96.0 --profile minimal --target wasm32-unknown-unknown`, then `rustup default 1.96.0`. Rust addons compile on a cache miss. Cargo and rustc are found on `PATH`, then `~/.cargo/bin` (and `/usr/local/bin`, `/usr/bin` on Linux); `CARGO_HOME` selects its `bin` exclusively. Published players carry prewarmed BIOS and addon caches and need neither LLVM nor Rust.
- **DXC**, at the release `.github/actions/setup-dxc/action.yml` pins. Every build compiles shaders, so a machine without a GPU needs it too. The resolver searches `PATH`, `$VULKAN_SDK/Bin` (`bin` on Linux), installed `VulkanSDK/*/Bin` directories on the Windows system drive, then `/usr/local/bin` and `/usr/bin` on Linux; `PUCK_DXC_BIN` names an exclusive directory. Only Windows builds DXIL.
- **`git`, and `gh` signed in** (`gh auth status`): the release verbs and agent sessions call `gh`.
- **Node.js** at the release `.node-version` pins, with npm at the release `.github/actions/setup-node` installs (`npm install --global npm@<release>`), for the dashboard's npm projects and the browser payload's harness. CI installs both through that action, and npm writes the lock files `puck deps update` commits, so every machine runs the same pair.
- **PowerShell 7 (`pwsh`).** The hooks in `.claude/settings.json` run through it; without it every shell command and edit reports a hook error. Windows PowerShell is not `pwsh`.
- **`libmsquic` on Linux.** World networking is QUIC only, and .NET loads `libmsquic.so.2` at run time (Windows ships it). Without it every networked host refuses with `ListenEndpointUnavailableException`. Install it from Microsoft's package feed; on a read-only root such as SteamOS, extract the feed's `.deb` into your home directory and add its library directory to `LD_LIBRARY_PATH`.
- **The Khronos validation layer on Linux**, for `--debug-layers` on Vulkan (otherwise `ErrorLayerNotPresent`). On a read-only root, extract the distribution's package into your home directory and put its manifest, with an absolute `library_path`, in `~/.local/share/vulkan/explicit_layer.d`.
- **The global `puck` tool**, installed from the checkout as [the CLI reference](../reference/cli.md#installing-the-checkouts-cli-on-path) describes. `puck --version` warns when the commits since the installed tool's change a build input, so reinstall after pulling code. The agents' MCP server does not use it: `.claude/hooks/puck-mcp.ps1` runs the checkout's own Release build of `src/Puck.Cli`, falling back to the main checkout's when the worktree has none ([the MCP adapter](../../src/Puck.Mcp/README.md)).
- **Claude Code.** Trust the folder when asked; the plugin marketplace entry loads only in a trusted project. Keep every project setting in `.claude/settings.json`; the only home setting is `{"permissions":{"defaultMode":"auto"}}`. The repository commits no `CLAUDE.md` at any level, because Claude Code reads `AGENTS.md` only when no Claude memory file exists; likewise no `GEMINI.md` exists for Antigravity.
- **Codex.** Install the CLI with OpenAI's standalone installer (`curl -fsSL https://chatgpt.com/codex/install.sh | sh`, a native binary under `~/.local/bin` that needs no Node and survives a read-only root's updates) or `npm install -g @openai/codex`, keeping one install; on Windows run `codex update` from PowerShell, since under Git Bash its installer reaches Git's GNU `tar`, which reads a `C:\` path as a remote host and fails with "did not contain the expected package layout". Then sign in (`codex login`) and install the Claude Code plugin `codex@openai-codex`, which `.claude/settings.json` offers. Trust the project, then open `/hooks` in the checkout and trust each definition in `.codex/hooks.json`; a changed definition is skipped until trusted again. Probe the hooks with `git --no-pager push --dry-run origin HEAD:main`, which a lane must refuse. Run `puck agents link` in each checkout and worktree (`--check` inspects it) so `.agents/skills` links to `.claude/skills`. The repository's `.codex/config.toml` grants `.git` and `.claude/leases` inside each workspace root, so it holds on any machine. A linked worktree's common Git and lease directories lie outside it: find them with `git rev-parse --path-format=absolute --git-common-dir` and grant those absolute paths in the machine's own `~/.codex/config.toml` under `[permissions.puck.filesystem]`, which layers onto the repository's `puck` profile. That file must also set a top-level `default_permissions = ":workspace"`, which the repository's `puck` overrides inside the checkout: outside it the machine's file is the whole config, and Codex (CLI and desktop app alike) refuses to start on one that defines a permissions profile without a default. `codex sandbox -P puck -C <worktree> -- touch <path>` checks a grant without a model call.
- **Antigravity.** Install its CLI, sign in, and write the home settings below. [Orchestration](../../.claude/skills/orchestration/SKILL.md#antigravity-lanes) holds the launch. The committed `.agents/hooks.json`, `.agents/skills.json` and `.agents/plugins.json` supply hooks, skills and the `puck` MCP server; a bare `.agents/mcp_config.json` is not discovered. Antigravity reads at most 24,000 bytes of a rule file and truncates `AGENTS.md` past that (`rules.go: Rule file … truncated` in `~/.gemini/antigravity-cli/cli.log`), so `AGENTS.md` stays under that size. A headless run waits for the `puck_operator` MCP server to connect, which can take a minute or two before its first step appears in the lane log.
- **Optional: `dotnet-stack`** (`dotnet tool install -g dotnet-stack`), to capture a hung process before stopping it. Installing it is the owner's action.
- **A GPU machine** also follows [GPU support and shader builds](#gpu-support-and-shader-builds) and the [hardware and toolchain cautions](#hardware-and-toolchain-cautions).

### Antigravity user settings

`~/.gemini/antigravity-cli/settings.json` gives Antigravity the same rights as the lead's lanes: every command, with the git-safety hook still refusing lane pushes and shared-state Git, and the `puck` MCP tools, which Antigravity names `puck_operator` (the workspace plugin `puck` registers the server `operator`). `<checkout>` is the checkout's absolute path, with forward slashes in `write_file` and as a Windows path in `trustedWorkspaces`.

Lanes build outside the terminal sandbox, which cannot write a worktree's `obj/` or read `NuGet.Config` under `AppData`. On Windows auto mode keeps the sandbox on whatever `enableTerminalSandbox` says, and only `command(*)` lets a matched command run outside it without a prompt ([antigravity-cli#619](https://github.com/google-antigravity/antigravity-cli/issues/619)), so the allow list carries it. A launch passes no `enableTerminalSandbox` setting: it changes nothing on Windows, and the auto-mode classifier refuses a launch that turns the sandbox off. Use an operation timeout of 600 seconds; `-1` fails validation.

```json
{
  "agentMode": "auto",
  "model": "Gemini 4 Neon (High)",
  "permissions": {
    "allow": [
      "command(*)",
      "command(regex:.*)",
      "command(git)",
      "command(dotnet)",
      "command(pwsh)",
      "command(node)",
      "read_url(*)",
      "mcp(puck_operator/*)",
      "write_file(<checkout>)",
      "write_file(<checkout>/.git)"
    ],
    "ask": [
      "command(regex:git push.*\\b(main|refs/heads/main)\\b)",
      "command(regex:git push.*(--force|\\s-f\\b|--delete|--mirror|\\s:))",
      "command(git reset)",
      "command(git clean)",
      "command(git branch -D)",
      "command(git worktree remove)",
      "command(git stash drop)",
      "command(git stash clear)",
      "command(git stash pop)",
      "command(git checkout --)",
      "command(git restore)",
      "command(git filter-branch)"
    ]
  },
  "trustedWorkspaces": [
    "<checkout>"
  ]
}
```

## File paths

Write `/` in authored paths, configuration, stored path identities and path output on every platform, MSBuild files included (a `Puck.Cli.Tests` law refuses a backslash in a tracked MSBuild file). Pass such paths straight to `System.IO`; don't convert separators first.

- Normalize a platform-produced path at an output or storage boundary with `PuckPaths.Normalize`.
- Compare file-system paths with `PuckPaths.Comparer` or `PuckPaths.Comparison`: case-insensitive on Windows, ordinal elsewhere. Where a comparer can't reach (a composite key, a hashed name), key by `PuckPaths.Key`, and spell a relative path with `PuckPaths.Relative`.
- A document name (`DocumentName.Comparer`) is case-insensitive everywhere and never shares the path comparer.
- `Path.Combine` lets a rooted argument replace the base; `Path.Join` only joins. They are not interchangeable.
- Native device-path syntax belongs only at an interop boundary that requires it.

## Per-user directory

Per-user state and caches live in one directory, `Puck` under local application data (`%LOCALAPPDATA%/Puck`, `~/.local/share/Puck`), found by `PuckUserDirectory`. Each owner keeps one subdirectory:

| Subdirectory | Owner |
|---|---|
| `world` | The game's state root: profiles and replays (`--state-dir` replaces it) |
| `pins` | The pins file a World saves and restores per source (`WorldPinsCommandModule`) |
| `pipelines` | Each device's driver pipeline cache (`--cache-dir` replaces it) |
| `projections` | Content-addressed prototype bodies shared by projection recipients |
| `compiled-worlds` | The compiled worlds boots derive |
| `compilations` | The `.puck` compile cache the game and CLI share |
| `derived` | Derived products (`DerivedBytes`: the AGB BIOS, Rust addons) and code identity records (`CodeIdentity`) |
| `shaders` | The shader compile cache ([freshness](../reference/shaders.md#freshness)) |
| `meshes` | Baked meshes shared by every World and worktree, one directory per bake identity (`SdfMeshStore`) |
| `world-builds` | The shared Release builds of `Puck.World` the CLI gates run (`WorldArtifactStore`) |
| `law-trees` | Proof clones and locks for `puck laws prove` |
| `corpora` | The emulator batteries' fetched conformance corpora |
| `player` | The player install the launcher's setup writes when no channel subscription sits beside it |

Each cache declares its bound in code as a `CacheBound`. Every bound follows `CacheRetention`: least recently used out, by each entry's last write time, which reading an entry refreshes. A writer trims past its bound, never removes the entry it is using or one another process holds open, and removes set-shaped caches (`meshes`) a whole set at a time. Every cache is content-addressed, so an eviction costs a derivation, never a different answer. `puck shaders cache prune` applies the policy with an age bound.

## Temporary directories

Every directory a run makes under the temporary directory follows `RunDirectory` (`build/RunDirectory.cs`, linked into the CLI, test projects and file apps). It is named `<kind><pid>-<token>`, deleted when the run passes, and kept and printed as `run directory kept: <path>` when it fails; a sweep keeps the newest four kept directories per kind and removes finished processes' directories older than six hours. Removal goes through `ConfinedDirectory.DeleteTree`, which never follows links and supports Windows and Linux x64 only. The [CLI conventions](../reference/cli.md#conventions) list the verbs that follow it.

A law takes its directory from `TemporaryDirectory` (`tests/Shared`), never `Path.GetTempPath()` or its relatives: a passing law deletes it, a failing one keeps it, and a deletion failure fails the law, which catches a handle the code under test left open.

On Linux the temporary directory is often tmpfs, whose files are held in memory and counted against the machine's available memory. A mesh store (`--cache-dir`), a bake's logs or any large run output never goes there: the bake's memory budget is carved from the machine's free memory ([the residency decisions](../decisions/residency.md#one-selector-passive-by-default-explicit-by-choice), "Nothing admitted is refused"), so every byte written to tmpfs comes out of the room the bake and play share.

On Windows a long worktree path runs close to `MAX_PATH` (CS2012 names a file a build could not write), so a verb that builds into a directory of its own keeps it short and inside the checkout, as `puck schema --bootstrap` uses `obj/sb`.

## Build output and hard links

`Directory.Build.props` enables hard links for copy-local assemblies and content. A package file links to the NuGet cache, a project reference links to the referenced project's `bin`, and a content item links to its source. Writing through any of these names changes the same file. Replace an output with `AtomicFile`, or delete it before writing a new file. A build that must outlive later edits passes `--output` and links no content.

Builds of one checkout share each project's `bin` and `obj`. When a Puck tool may be building that checkout, queue a hand build with `puck lease build --holder <name> --wait 7200 -- dotnet build <project> -c Release -nodeReuse:false`. Use separate worktrees to build independently. Puck stages changed reference assemblies beside `obj/.../ref` and publishes them by rename so every successful open sees a complete assembly. Direct builds of one checkout can still collide on open files, compiler intermediates and restore outputs.

## C# file apps

Repository automation is `puck` verbs (`puck --help`), never scripts. Two C# files also run as file apps:

- `src/Puck.Azure.Resources/bootstrap.cs`, an identity-team operation run outside CI. It declares `#:property PuckProvider=Azure` so PUCKARCH009 admits its Azure SDK.
- `build/CandidateCliInstall.cs`, which the `setup-puck` action runs to install the candidate CLI before any CLI exists. The same source compiles into `Puck.Cli.Release`.

A file app follows the project code's formatting, keeps its package versions pinned, starts children through `ProcessStartInfo.ArgumentList`, and finds the checkout through the linked `build/RepositoryPaths.cs`, never from a compiler source path. Compile the bootstrap without running it:

```sh
MSBUILDDISABLENODEREUSE=1 dotnet build src/Puck.Azure.Resources/bootstrap.cs -c Release
```

A file app takes no MSBuild switch: `-nodeReuse:false` makes the SDK read the `.cs` as a project file (MSB4025), so node reuse is turned off through the environment. A build that names no configuration is Release (`Directory.Build.props`), including projects a probe's `#:project` directives name; the probe file itself defaults to Debug, so time its own loops with `dotnet run -c Release probe.cs`.

Format a file app with `puck format --file-list files.json` (a JSON array of paths); `--check` leaves it untouched. Never sweep the repository to fix one entry point.

## Verification

The [verification skill](../../.claude/skills/verification/SKILL.md) owns the landing bar, CLI copies, leases and how to read a result. While test requirements are lifted (AGENTS.md), a lane builds what it touched and runs the checks that read its tree; the lead runs the change in its batch pass.

### Edit to running

The forcing figure is about half a minute from saving an engine C# or HLSL file to seeing it in a running world, such as `worlds/gallery/gallery.puck` or `worlds/debug/debug.puck`, on Direct3D 12.

**C#**: run the World under `dotnet watch`, with only the projects you are editing built unoptimized:

```powershell
$env:DOTNET_WATCH_RESTART_ON_RUDE_EDIT = '1'
dotnet watch --project src/Puck.World --non-interactive run -c Release --no-restore --property:PuckHotReload=Puck.World.Client -- --world worlds/gallery/gallery.puck --devices all
```

`PuckHotReload` takes a comma-separated project list; spell it `--property:`, since `dotnet watch` reads `-p:` as `--project`. Unoptimized code costs frame time, so list only what you edit. A save then does one of three things:

- **A method-body edit, or an added member, in a listed project** applies in place: the watch prints `C# and Razor changes applied`, and the World prints `[world.hot-reload] applied revision N: <types>`. Code-derived caches rebuild on the next frame through `CodeRevision`, the one invalidation contract for products of code; `Puck.Analyzers` holds caches to it (CACHE001, CACHE002).
- **A rude edit** (a new struct field, a changed layout) prints `Restart is needed to apply the changes.`, and the watch rebuilds and reboots.
- **An edit to an unlisted project** is refused by the runtime and nothing reboots; restart the watch with that project listed.

An agent passes `--devices none`. Keep `--state-dir` and `--cache-dir` outside the checkout, or the watch's file watcher overflows (`Too many changes at once`).

Without hot reload, one command builds and boots:

```powershell
dotnet run --project src/Puck.World -c Release --no-restore -- --world worlds/gallery/gallery.puck --devices none
```

A Windows build of one project compiles DXIL alone, so a Vulkan run (`-- --backend vulkan`) needs `-p:PuckShaderSpirvEnabled=true` or a solution build. Drop `--no-restore` after a package or project-reference change. A body edit that keeps a project's public surface keeps its reference assembly, so nothing downstream recompiles, and a reboot reloads every baked mesh the edit did not invalidate.

**HLSL** (an SDF kernel module under `src/Puck.SdfVm/Assets/Shaders/Sdf`): keep the World running, save, and type `world.shaders.reload` in its console. Each kernel whose include closure changed recompiles and installs as soon as its DXIL compiles (`[shaders.reload: request=N installed pipelines=K kernels=…]`); the rest are cache hits, and the next build reuses the reloaded outputs. A change to a C# struct, buffer layout or binding needs the C# loop.

**A world edit** is `world.reload`: the engine build compiles no world, and a world boots from its source.

Time each loop by its phases (build, boot to `world.wait ready`, save to `applied` or `installed`) on a quiet machine ([readings](../../.claude/skills/verification/SKILL.md#readings-and-measurement)).

### Checks and gates

- [`puck gate`](../reference/cli.md#puck-gatethe-change-scoped-gate) runs a batch's locked restore, solution build, affected suites and static checks; `--gpu` adds device work. [CI](ci.md#which-ci-checks-the-local-gate-runs) maps its steps to the hosted ones.
- A package or project-reference change needs [`puck locks`](../reference/cli.md#puck-locksrestore-lock-files).
- [`puck laws prove <law> --fix <commit>`](../reference/cli.md#puck-laws-provea-law-against-its-fix) shows a law fails without its fix and passes with it, in a worktree of its own. Never prove a law by reverting files in a shared tree.
- `puck canary` runs real-World behavioural proofs; the only live one is `self-update`, which installs signed development releases through the real updater and launcher. The parity world, the determinism manifest and the other canaries are quarantined under `experimental/` until the owner calls for qualification ([quarantined gates](../plans/open-items.md#quarantined-gates)).
- `puck canary`, `puck test` and the other gates share one Release build of `Puck.World` per source state ([where it is built](../reference/cli.md#where-the-world-artifact-is-built)).
- Run one xUnit test with `dotnet test --project <suite> -c Release --filter-method "<Namespace.Class.Method>"` (or `--filter-class`, `--filter-trait Name=Value`). The Maths suite's tiers are in [maths-laws](../../.claude/skills/maths-laws/SKILL.md#run-a-tier).
- A change to a persisted format (a world document, an identity document, a checkpoint or journal, a replay tape) names the format and makes the strict parser refuse old data rather than reinterpret it.

### Device laws

A test class that opens a GPU device carries `[Trait("Category", "Gpu")]`, which the build requires (GPU001). Every test project links `tests/Shared/GpuDeviceCollection.cs`, which puts those classes in one serial collection that xUnit runs after the parallel ones, so a device law never shares the GPU or the processors, and a law that enables the Direct3D 12 debug layer runs with no other device alive. A class with its own collection must disable parallelization too.

Beside another GPU leg, leave the device laws out with `--filter-not-trait Category=Gpu`, as `puck affected` and CI do; `puck gate --gpu` runs them alone. CI's GPU-less runner exposes a Direct3D 12 adapter DXGI does not flag as software, so `DirectXTestDevices.Hardware()` does not skip there and SDF kernels never finish: the trait, not the skip, keeps device laws off it.

### Game changes

Composed game behaviour is checked by running `Puck.World`, never by a `--validate-*` mode or a Post stage. The lead runs it; a lane files a verification request. The by-hand boot recipe is in [puck-world](../../.claude/skills/puck-world/SKILL.md#running-it), and every agent-booted World passes `--devices none`. The console and stdin share one command registry: answers go to stdout, refusals and log lines to stderr. End a scripted run with `wire.errors` and check `[wire.errors: 0 rejected]` when every command must be accepted. The [World guide](../../src/Puck.World/README.md) owns scripting and replay.

### Emulator changes

```powershell
dotnet run --project src/Puck.HumbleGamingBrick.Post -c Release -- --fetch-corpora
dotnet run --project src/Puck.HumbleGamingBrick.Post -c Release -- --artifacts artifacts/hgb-post
dotnet run --project src/Puck.AdvancedGamingBrick.Post -c Release -- --fetch-corpora
dotnet run --project src/Puck.AdvancedGamingBrick.Post -c Release -- --bios <GBA_bios.rom>
```

Each battery pins its corpora in its `corpora.json`; `--fetch-corpora` fills the local cache once. A run reports every corpus ROM and exits 1 while any fails; nothing records expected outcomes. Iterate with `--filter`. A retail ROM or BIOS is a local, by-hand input, never committed or read by CI. The Advanced battery's diagnostics are in its README.

### Performance changes

Judge a performance change by counts first, with timing beside them only from a quiet machine ([verification](../../.claude/skills/verification/SKILL.md#readings-and-measurement)). In a live World, sample `world.counters` after frames render: its `gpu` section is per-pass counted work, and every other section is a registered engine counter. `world.budget` separates live program size from reserved capacity. For a repeatable reading, [`puck counters`](../reference/cli.md#puck-counterswork-counter-collector) boots the counters workload on each backend and `puck counters compare` compares two reports. The agent maps for cost are [.NET performance](../../.claude/skills/dotnet-performance/SKILL.md#measure-the-path-that-changes) and [GPU performance and cost](../../.claude/skills/rendering/SKILL.md#performance-and-cost).

### Frame verdicts

A frame verdict comes from [`puck benchmark`](../reference/cli.md#puck-benchmarkthe-route-benchmark), which plays a world's authored routes in real time. The lead runs it on the RTX 4070, under an exclusive quiet lease, at the start of a session, whenever a campaign says it is near its line, and after each merge batch:

```sh
puck lease quiet --holder lead --wait 600 -- <puck's absolute path> benchmark
puck benchmark compare <earlier report directory> <this report directory>
```

Without `--world` or `--route` the verb opens the [official world](../../worlds/official/official.puck) and plays `gallery-quick` and `gallery`, each in a fresh World on each backend; `--route gallery-quick` or `--route gallery` runs one alone, and the [gallery guide](../../worlds/gallery/README.md#benchmark-routes) describes the walks. The remote and four-seat legs are named explicitly (`--route <route> --remote local --seats 4`). On the RTX 2060's consumer install, point the checkout's CLI at the installed player artifact and cache (`puck benchmark --world-artifact <install>/Puck.World.dll --world <install>/worlds/gallery/gallery.puck --cache-dir <install>/cache`), or fold a run typed into the player build's console (`puck benchmark fold <run.json>`). [The benchmark plan](../plans/benchmark.md) holds the instrument's open stages.

### Browser engine changes

Remove `C_INCLUDE_PATH` from the shell first if a Cosmocc toolchain set it ([cautions](#hardware-and-toolchain-cautions)).

```powershell
dotnet build tests/Puck.World.Browser.Tests -c Release -nodeReuse:false
dotnet test --project tests/Puck.World.Browser.Tests -c Release --no-build
puck official engine
node --test src/Puck.Dashboard/src/portal/tests/engine-wasm.test.cjs
```

`puck official engine` publishes the AppBundle ahead of time under the heavy lease, admitted at the publish's measured peak ([the verb](../reference/cli.md#puck-officialthe-local-official-tree-producer)); never run the publish beside other heavy work without it.

The test project links the engine sources and runs on the ordinary test host. The Node harness runs the published AppBundle on the system Node and skips by name when the payload is absent. [The project README](../../src/Puck.World.Browser/README.md) owns the bundle's layout, its exported surface and its scope.

## Working with world documents

The validator checks the whole composed document, and builders never repeat its checks. To add or change a document field or polymorphic kind:

1. Update the nullable model and its XML documentation; a text member carries `[DocumentName]` or `[DocumentText]`.
2. Add its semantic validation to `WorldDefinitionValidator`.
3. Register the type in `WorldJsonContext`, with a `[JsonDerivedType]` line for a polymorphic kind.
4. Run `puck schema --bootstrap`, which regenerates the JSON schemas, the portal's TypeScript, `WorldModelShape.generated.cs` and the [name registry](../world-name-registry.md), then rebuild and stage the regenerated files. Until then `Puck.World.Schema` fails with `PUCKSCHEMA001`.
5. Verify by running `Puck.World` and round-tripping the document over stdin.

## Configuration and diagnostics

No environment variable switches Puck. Durable configuration lives in the world document (for example `host.genlock`), live operations in console verbs, a run's diagnostics in flags, and a committed test baseline is regenerated by a verb with a `--check` twin. `ENV001` refuses any environment read not named in `EnvironmentReadAllowlist`, which holds only variables the OS, toolchain or CI defines and the tool directories in [machine setup](#setting-up-a-machine).

| To | Use |
|---|---|
| Turn on the backend's validation layer | `Puck.World --debug-layers`, `puck canary --debug-layers`, or a release profile's `debugLayers`; Vulkan device laws follow `HeadlessVulkanDevice.Validation` |
| Capture frames in PIX or RenderDoc | `Puck.World --capture-tool pix` (Direct3D 12) or `renderdoc`, then `gpu.capture <path> [<frames>]` ([Vulkan](../rendering/vulkan.md#gpu-captures), [Direct3D 12](../rendering/directx.md#gpu-captures)); PIX analysis needs Windows developer mode |
| Hunt with the GPU's own checks | `Puck.World --debug-layers full`: GPU-based validation on both backends; the first frame takes minutes |
| Find native heap misuse | `Puck.World --debug-allocator`, which ends the run at the misuse with `[memory.guard]` and the freeing stack |
| Re-record a test baseline | [`puck baselines <artifact>`](../reference/cli.md#puck-baselinestest-baselines), with `--check` to compare |

## GPU support and shader builds

The supported floor is the RTX 2060, RTX 4070, the RDNA3 Steam Machine and the RDNA2 Steam Deck. Shaders target Vulkan 1.3 / SPIR-V 1.6 and Shader Model 6.6; don't raise that without evidence for every device. Claims about a device with no run are marked unverified.

DXC compiles the HLSL sources to SPIR-V and, on Windows, DXIL during the build, into the per-user shader cache keyed by each source's include closure, options and compiler, so a fresh worktree reuses valid entries and an edited `.hlsli` invalidates only what includes it. A Windows build of one project skips SPIR-V unless `-p:PuckShaderSpirvEnabled=true` (which `tests/Directory.Build.rsp` sets for a suite). The `Puck.World` build also packages every pipeline source a shipped world names into the [package store](../reference/shaders.md#the-builds-package-store): with DXC an edited source compiles live, and a packaged runtime without DXC loads packages and refuses a missing one (`SHADERPKG_ABSENT`). The [shader reference](../reference/shaders.md#freshness) owns the cache and its rules. A change to the SDF C# ISA updates the HLSL decoder in the same change; the SDF VM README lists the contract pairs.

## Hardware and toolchain cautions

**Builds and toolchain**

- A build cut off by a power loss or killed session, or two builds of one worktree at once, can leave a truncated assembly under `obj/` (often `obj/Release/<tfm>/ref/<Project>.dll`). Delete that project's `obj/` and build again; never test what a failed build left. Treat a one-off CS0234 for a referenced project right after a merge the same way.
- In PowerShell, quote colon-bearing switches forwarded after `--` (`'-nodeReuse:false'`), or MSBuild receives two arguments (MSB1041).
- With Windows PowerShell's `Start-Process -PassThru`, read `$child.Handle` before waiting, or `ExitCode` can come back null.
- The .NET host picks the SDK from the nearest `global.json`, and with none rolls to the newest installed, preview included. A verb that builds a scratch project outside the checkout pins it with `CliScratchDirectories.PinSdk` and runs the SDK from that directory.
- An MSBuild SDK that generates a project of its own (the Azure.Functions.Sdk writes `obj/azure_functions/azure_functions.g.csproj`) needs its version in `global.json`'s `msbuild-sdks`, or an MSBuild node that never resolved it fails intermittently with MSB4236.
- The .NET 11 JIT can emit GC info that reports a pointer live in a callee-saved register across an inline P/Invoke, ending the process with `Internal CLR error. (0x80131506)` on an innocent allocator's stack. `DirectXCommandListRecorder.RecordBackBuffer` carries `[MethodImpl(MethodImplOptions.NoOptimization)]` for it ([the defect and how to check a build](../upstream/dotnet-jit-inline-pinvoke-gc-info.md)).
- An access violation in `MimallocAllocator.mi_malloc` is first a question of which thread loaded mimalloc: a thread that reuses the exited loader's TEB faults in `mi_thread_init`. `MimallocAllocator` loads it on its own owner thread. Otherwise look for heap misuse with `--debug-allocator`.
- Windows Smart App Control blocks freshly built unsigned assemblies (`FileLoadException 0x800711C7`), including a file app's never-seen Debug build, so build or run those with `-c Release`; a blocked dependency shows as `WorldJsonContext` failing to initialize. Event 3077 in `Microsoft-Windows-CodeIntegrity/Operational` confirms it. Rebuilding doesn't help; the machine's owner turns it off.
- A Cosmocc toolchain may leave `C_INCLUDE_PATH` in the shell, which breaks every emscripten compile of `Puck.World.Browser` with libc header collisions. Remove it before building that project.
- Docker Desktop's service may be set to manual start: when `docker version` shows no server, start Docker Desktop before building the actors image (`docker build --file src/Puck.Actors/Dockerfile --tag puck/web-actors:local .`).

**Shells and sandboxes**

- In Git Bash on Windows, `python` can resolve to the Microsoft Store alias, which waits on stdin until it times out. `kill` and `pkill` don't reach native Windows processes, and the permission checks refuse a process kill from a shell ([what passes](../../.claude/skills/delegate/SKILL.md#commands-that-pass-the-permission-checks)). Never search from `/`, which walks every drive.
- PowerShell can hold a native process's redirected output until it exits; `Puck.World` flushes stderr per line, so late lines come from the harness.
- The Codex Windows sandbox reads profile folders through an inherited `CodexSandboxUsers` grant. A folder with inheritance disabled (`%LOCALAPPDATA%/Microsoft SDKs`, `%APPDATA%/NuGet`) fails MSBuild with MSB4184 or NuGet with "unauthorized access"; re-enable inheritance or grant read and execute. A folder a sandboxed run created can end up owned by a `CodexSandbox*` account, failing every job with `helper_unknown_error`: recreate it as the user.
- A sandbox can refuse the .NET SDK's telemetry registry read (`DeviceIdGetter.GetCachedDeviceId`, `SecurityException`); that is an environment block, not a compile failure.
- A workspace-only sandbox cannot write the per-user caches. Shader builds accept `PuckShaderCacheDirectory`; `puck counters` needs `world-builds` and `puck laws prove` needs `law-trees`. Report these as setup blocks with no verdict.
- A sandboxed build reporting CS0016 for an output in its own worktree needs `-p:UseSharedCompilation=false`. So does
  any build on a machine where a sandboxed lane is building: the Roslyn compiler server is shared by user, and a build
  that reuses one a sandboxed lane started writes through that lane's sandbox, failing with CS0016 "Read-only file
  system" on its own `obj`.
- `git worktree remove` on Windows deletes through a directory junction inside the worktree. A worktree whose
  `src/Puck.Dashboard/src/node_modules` was a junction to the main checkout's took the main checkout's packages with
  it, and through their workspace links its tracked `host` and `portal` sources. Before removing a worktree, list its
  links (`Get-ChildItem -Recurse -Force -Attributes ReparsePoint` from its root) and remove each one
  alone with `rmdir` (which deletes the link, not its target). If it happens, `git checkout HEAD -- <path>` restores the
  tracked files and `npm ci` from `src/Puck.Dashboard/src` the packages.

**GPUs and displays**

- The NVIDIA driver maps its whole DirectX shader cache file (`%LOCALAPPDATA%/NVIDIA/DXCache/*.nvph`) into a D3D12 process, and on a cold bake its pages become resident. On the RTX 4070 machine an 8 GB cache file held 7.98 GB of a debug-world bake's 15 GB working set, took available memory below 4 GB, and got the bake stopped for low memory. `host.memory` names it under `walk-mapped-largest` and the `host.mapped` row. The file's size follows the driver's "Shader Cache Size" setting (NVIDIA Control Panel, Manage 3D settings), so a machine that bakes and measures keeps it small enough to leave the bake its memory.

- DXC's SPIR-V backend compiles `RWByteAddressBuffer`'s 64-bit atomics to 32-bit atomics on the low word without a diagnostic. A 64-bit atomic both backends must agree on uses a `RWStructuredBuffer<uint64_t>` element; check the disassembly (`-Fc`) for `OpAtomic* %ulong`.
- A frame-time reading needs the compositor composing. With the monitor off after the display timeout, presents retire on a slow fallback: a few frames a second, `host.frames` showing `wait` or `begin` near 100 ms, and the GPU at idle clocks (`nvidia-smi --query-gpu=display_active,pstate,clocks.gr --format=csv` reading `Disabled` and P8). The World's display-required request does not always wake a display that is already off. Check before any timing, and compare builds only in the same display state ([host pacing](../reference/hosting.md#host-pacing)).
- Under Remote Desktop an NVIDIA GPU can hold idle clocks for a whole run, so no frame-time verdict comes from there; `world.gpu-timing` prints a `gpu-clock:` line that shows it. RenderDoc's per-event durations still compare kernels, since replay runs at working clocks.
- Under Remote Desktop the client draws the session's cursor and never follows a warp, so where the World hides the cursor only its drawn cursor shows, and a camera drag ends at the client screen's edge. An agent-driven World locks the session's real mouse while it is foreground: minimize it. The remote display adapter's signal rate is on the boot log (`Display pacing: signal <n> Hz`).
- On a variable-refresh display a window in front runs variable refresh and one behind is composed at the desktop rate; record which a `host.frames` reading is. NVIDIA's Vulkan driver engages variable refresh only for a swap chain created while in front.
- Enabling the Direct3D 12 debug layer can make `D3D12CreateDevice` fail (`0x887A0007`).
- A redistributed WARP (`Microsoft.Direct3D.WARP`'s `d3d10warp.dll`) copied beside `Puck.World.exe` makes every software device fail with `DXGI_ERROR_UNSUPPORTED` (`0x887A0004`) under either runtime: Windows finds it there by name first, and its initialization refuses that folder. A development build carries it in `WARP/`, which the device path loads by full path ([the runtime](../rendering/directx.md#the-runtime)); developer mode is not needed for that or for the Agility SDK.
- Direct3D 12 compute descriptor slots pack in binding order: derive pool sizes with `GpuDescriptorPoolSizes.ForSets`, never from a binding number.
- RenderDoc, and some drivers, reuse a destroyed Vulkan object's handle value at once, so anything keyed by a handle releases its entry before destroying the handle, and keys by handle and kind.
- Vulkan import of a Direct3D 12 shared texture on NVIDIA uses handle type `D3D12_RESOURCE` (`0x40`).
- Full GPU removal can wedge the NVIDIA Vulkan driver in process; TDR recovery works, physical removal may need a new process.
- RADV may pick wave32 or wave64: a wave-intrinsic kernel is subgroup-size independent or requests a size.
- A physical controller connected at boot writes `[gamepad]` lines to stderr; checks that assert on stderr allow for them.
- GBA co-simulation compares instruction deltas because mGBA rebases its cycle counters each frame, and Puck's exposed PC is four bytes ahead of mGBA's.

## Verification practices

The verification skill holds how to tell [a flake from a failure](../../.claude/skills/verification/SKILL.md#flake-or-failure) and how a reading names [its window and settled state](../../.claude/skills/verification/SKILL.md#readings-and-measurement).

- A check derives its expected outcome another way than the code it checks, and names what in the observation is bound to the variable under test. A replay hash covers only the hashed state trajectory, so undo and checkpoint restore need their own assertions.
- Exit code 0 is not success: read the streams. A check must be able to fail visibly: never suppress its error stream, and read a program's exit status from the program, not from a pipeline after it.
- Run a control in the same configuration, changing one variable, and confirm the control fails at the intended check with the intended message.
- Choose inputs that differ from the documentation's worked examples.
- A first-error-wins tool (a parser, validator or compiler) samples a defect surface; loop it until a pass finds nothing new.
- An unverified security claim means still open, not done.
- Allocation is measured through `AllocationWindow` alone. Test hosts run blocking collections (`ConcurrentGarbageCollection` in `Directory.Build.targets`), because a background collection inflates the counter; don't set `DOTNET_gcConcurrent=1` for these suites.
- A host or service with background workers returns from disposal only after every worker has joined (`DisposeAsync`, or a `Completion` task it awaits). A law that gives a host a state directory registers it with `TemporaryDirectory.Own(host)`, which disposes owners before deleting.
- xUnit runs one class's laws in sequence and classes in parallel, so split a slow class's laws into sealed classes over an abstract base that holds the fixtures.

## Code and documentation conventions

- Public APIs use XML documentation that describes current behavior, parameter units, ownership, lifetime, failure behavior, and determinism where relevant. Do not narrate the change that introduced the API. [Writing documentation](documentation.md#the-register-characterized) holds the register.
- Name files, types, tests and law ids for their subject, never their history (`Port`, `Migrated`, "moved from"); provenance belongs in the commit.
- A comment earns its place by stating what the code cannot and a reader would act on wrongly without: an invariant, a sign convention or unit, a packing layout, an external specification or hardware citation, or a coupling the compiler cannot check, naming the other side. Delete a comment that loses nothing the code and history can't recover. Never write dates, commit references, citations of plans, reviews or conversations, accounts of a defect or its fix, changelogs, commented-out designs, capitals for emphasis, or counts and line numbers that drift. `puck scan --only comment-smells` classifies offenders.
- `*Options` denotes configuration-bound data. Command-module conventions are documented on `ICommandModule`, and the headless/presentation split on `WorldBootComposition`.
- CA1502, CA1505 and CA1506 are design signals: simplify real coupling, never add a facade to move a metric.
- A strictly versioned format (a checkpoint or journal version, a replay tape version, a magic, a `puck.<name>.vN` schema) writes its version in its header and refuses any other by name before changing state. A layout change raises the version to a value it never had. The network wire is the exception: `WireIdentityGenerator` derives `WorldWire.Identity` from the source of every project that sets `PuckWireSource`, so nothing is bumped and a peer of another build is refused at the handshake. A project whose types cross the wire sets `PuckWireSource` in its project file. Nothing checks that a new one did, so name the property in the change that adds such a project.
- A listener takes its address from configuration and defaults to loopback (NET001). Because msquic on Windows opens its UDP port on every interface and the firewall asks once per executable path, every locally started process that may listen runs under `dotnet <assembly>.dll`, never a per-worktree apphost: `Directory.Build.targets` points `dotnet test` and `dotnet run` there, and test assemblies refuse to run under their apphost (exit 87).
- A call through an unmanaged function pointer may not use a signature that mentions a type parameter except behind a pointer (INTEROP001): call through a closed signature, or cast the entry point to a view that passes the value as `T*`. Declaring or passing a generic signature is fine.
- [`Puck.Analyzers`](../../src/Puck.Analyzers/README.md) holds the build's other exact rules: ENV001, HASH001, the OUTCOME, STALE, DOOR, WAIT, HOT and CACHE families.
- Derive descriptor counts, pool sizes, strides and capacities from the data that defines them.
- .NET 11 is the only target. Measure before keeping a hand optimization or claiming a performance gain.

## InternalsVisibleTo is forbidden

No assembly grants another its internals, test assemblies included: a member another project or test needs is public. A grant hands a whole assembly's internals over, invisibly at every call site; if a member looks wrong to make public, that is a design finding to raise. IVT001 refuses both the attribute and the csproj item.
