# Contributing to Puck

Puck is a greenfield, general-purpose world and game engine. This guide covers local machine setup, pinned toolchains, repository invariants, and how to verify changes across each subsystem.

## Pinned toolchains

| Area | Toolchain | Pin / Source |
|---|---|---|
| Core C# / .NET | `.NET SDK 11.0.101` (`rollForward: disable`) | [`global.json`](../global.json) |
| Shaders (HLSL → DXIL / SPIR-V) | DirectX Shader Compiler (`dxc` `v1.9.2609`) on `PATH` | `.github/actions/setup-dxc` |
| Web dashboard (`src/Puck.Dashboard/`) | Node `26.15.1`, npm `12.2.3` | [`.node-version`](../.node-version) |
| WASM addons (`wasm/`) | Rust `1.96.0` + target `wasm32-unknown-unknown` | `wasm/Cargo.toml`, `wasm/.cargo/config.toml` |
| Browser WASM engine (`src/Puck.World.Browser/`) | `.NET wasm-tools` workload (`dotnet workload install wasm-tools --skip-manifest-update`, which takes the version the pinned SDK names) | `src/Puck.World.Browser/README.md` |
| GBA firmware (`src/Puck.AdvancedGamingBrick/Firmware/`) | LLVM `19.1.6` (`clang`, `ld.lld`) | `.github/actions/setup-toolchains` |
| Azure IaC (`src/Puck.Azure.Resources/`) | Azure CLI + Bicep `v0.50.24` | `.github/workflows/azure.yml` |
| API docs (`docs/api/`) | DocFX (`dotnet tool restore`) | `.config/dotnet-tools.json` |

## One-time checkout setup

Install the [PATH launcher](reference/cli.md#installing-the-checkouts-cli-on-path)
once per machine. Run the following once per clone and once per linked worktree:

```powershell
puck setup
```

[`puck setup`](reference/cli.md#puck-setuppreparing-a-checkout) (`--check` only inspects) does the whole of a checkout's setup:

- **`core.hooksPath`** points at the tracked `.githooks/`. The commit hook requires native `node.exe` on PATH on Windows or `/bin/sh` and `grep` on Linux. It rejects any line beginning with `Co-Authored-By` and a colon or equals sign, ignoring case, indentation and whitespace before the separator. The push hook applies the same rule to every commit the remote does not have yet, so a commit made with `--no-verify` stays on the machine. It also blocks direct pushes to `main`, force pushes and pushes from linked agent worktrees. Setup runs the commit hook once and reports one that cannot start.
- **`.agents/skills`** becomes the gitignored link to `.claude/skills`, so OpenAI Codex discovers workspace skills alongside Claude Code and Antigravity.
- **The repository is [enrolled](reference/world-folder-trust.md#enrolled-checkouts)** for your user account, so an installed engine may build its Rust guests and load its extensions too. Engines built in the repository need no enrolment.

Use `puck` for every checkout, including after edits, pulls and branch switches.
The launcher and MCP front share immutable builds under the common Git directory.
Only a cache miss needs a writable session and the build lease. To prepare a
read-only session, run `puck --version` for the checkout tools and, if needed,
`puck generate --check` for the engine from a writable session with the same inputs.

### Coding-agent CLIs

Machines that run peer coding agents through [`puck agents`](reference/cli.md#puck-agentscoding-agent-clis-and-runs) need each CLI they intend to drive (`claude`, `codex`, `agy`) installed on `PATH` (as an `.exe` on Windows, since `ChildProcess.FindExecutable` resolves bare names to `.exe` rather than `.cmd`/`.ps1` shims) and signed in; run `puck agents probe` to verify what the machine offers. A sandboxed CLI that starts, continues, or stops runs needs write access to the main checkout's `.claude/agents` (the shared run store) in addition to `.claude/leases` and the common `.git` directory (`--new-worktree` also writes `.claude/worktrees`; read-only `probe`, `list`, `status`, and `wait` need no run-store writes). For Codex in linked worktrees, grant those absolute main-checkout paths under `[permissions.puck.filesystem]` in `~/.codex/config.toml` alongside a top-level `default_permissions = ":workspace"` (matching [`.codex/config.toml`](../.codex/config.toml)).

Codex treats a linked worktree's resolved Git directory as a separate protected
path even when the common Git directory is writable. For a worktree registered
in the run store's repository, `puck agents` adds the exact directory from
`git rev-parse --absolute-git-dir` to the `puck` profile on each launch.
The machine grant for the common directory still covers objects and refs.
This launch option applies only to supervised turns. A separately started Codex
session needs the exact directory in its profile too.

## Repository build invariants

- **Default `Release` & warnings as errors:** `Directory.Build.props` defaults `Configuration=Release`, enables `TreatWarningsAsErrors` and `EnforceCodeStyleInBuild`, and wires `src/Puck.Analyzers` plus the MSBuild architecture gate (`build/Puck.Architecture.targets`).
- **No MSBuild node reuse:** Root [`Directory.Build.rsp`](../Directory.Build.rsp) and [`tests/Directory.Build.rsp`](../tests/Directory.Build.rsp) pass `-nodeReuse:false` so background MSBuild workers do not outlive builds on shared machines.
- **Locked NuGet restores:** `RestoreLockedMode=true` fails on package-graph drift (`NU1004`). Refresh lockfiles via `puck locks`.
- **Hard-linked build outputs:** MSBuild copies files via hard links when possible. Never mutate copied build outputs in place; stage and replace atomically (`AtomicFile`).
- **Tests run under `dotnet exec`:** `tests/Shared/` enforces running against the shared `dotnet` host and verifies binaries match the current source tree.
- **Line endings & style:** LF across the repository (except `*.bat`, `*.cmd`, `*.slnx`), enforced via `.editorconfig`.

## Verification matrix

| Changed area | Commands |
|---|---|
| Core C# library or CLI | `dotnet test --project tests/<Suite>/<Suite>.csproj -c Release` |
| Documentation, links, or skills | `puck docs check` (verifies links, anchors, C# symbols, named `puck` commands, rot, skill frontmatter/budgets, and `AGENTS.md` size) |
| Project layering or references | `dotnet build` (its `PuckArchitectureGate` enforces the resolved graph), `puck architecture --check` |
| World schema or document model | `puck generate schema --bootstrap`, then `puck generate --check` |
| HLSL shaders or SDF ISA | `puck generate shaders --check`, `dotnet build src/Puck.SdfVm -c Release -p:PuckShaderSpirvEnabled=true` |
| `.puck` sources or worlds | `puck format <file> --check`, `puck lint <file>`, `puck test <path>` |
| Live or headless World behavior | Boot via `puck_operator` MCP (`puck_world_start`), or pass `--devices none` on direct `Puck.World` CLI runs |
| Web dashboard (`src/Puck.Dashboard/`) | From `src/Puck.Dashboard/src`: `npm ci`, `npm run build`, `npm --workspace portal run test` |
| WASM addons (`wasm/`) | From repo root: `puck generate wasm-stdlib --check`, `puck export wasm`; from `wasm/`: `cargo test --target <host-triple>` |
| Azure Bicep (`src/Puck.Azure.Resources/`) | `puck azure build-infrastructure`, `dotnet build src/Puck.Azure.Resources/bootstrap.cs -c Release -p:PublishAot=false` |
| VS Code extension (`editors/vscode/`) | From `editors/vscode`: `npm ci`, `npm run build`, `npm test` |
| Managed hot paths / AOT | `dotnet build <proj> -c Release -p:PuckAotAnalysis=true`, `puck bench world` |

## Releases

A release is made by `puck` verbs, the same ones on your machine and in CI. No step needs a tool the verbs do not name.

| What | Made and published by |
|---|---|
| The player, for Windows and Linux | [`player.yml`](../.github/workflows/player.yml): `puck channel release`, `puck channel rehearse` on both platforms, then `puck channel push`. It waits for no deployment. |
| The hosted services, the website and the hosting machines' engine | [`azure.yml`](../.github/workflows/azure.yml) |
| The NuGet packages and the command-line tool | [`publish.yml`](../.github/workflows/publish.yml) |

**A release for your own machines.** One command makes it and another offers it to your network. Nothing leaves your network, and what it installs says that it is a test:

```powershell
puck channel release worlds/official --test --output .tmp/release
puck channel serve --tree .tmp/release/channel --lan
```

`serve` prints an address to open on the other machine. Run both again with another `--output` and that machine updates itself. [`puck channel`](reference/cli.md#puck-channelrelease-channel-trees) describes the verbs, and `puck channel rehearse .tmp/release/channel --output .tmp/rehearsal` takes the release through install, update, interruption, damage, rollback and uninstall first.

**The official player channel.** Installers trust one root key, whose fingerprint is in [`official-release.json`](../src/Puck.Launcher/Release/official-release.json). `puck channel push` publishes to that channel only with that key, and only once a person has compared the fingerprint with the vault's (`puck channel key --host azure`) and recorded it under `confirmed`.

**What making a release costs the machine.** The engine is compiled ahead of time as one composite image of the .NET framework and every Puck assembly, so a player's start leaves about 700 methods for the JIT where one image per assembly leaves 35,000. Making that image takes one crossgen2 process with about 10 GB of memory for about two minutes, for each platform. Make a release when the machine has that free.

**Baked meshes.** CI has no GPU. Run `puck channel caches produce` on a machine that has one before a release whose bakes changed; without it a player's machine bakes them on its first start.

**When saves change.** Raise `--state-generation` when an older release cannot read what this one writes. [What happens to the saves](reference/install-record.md#the-persons-saves) explains what that protects.

## Documentation & archive rules

- Durable pages under `docs/` state present-tense behavior, contracts, and known limitations without dates, commit SHAs, or duplicated paragraphs across pages (`puck docs check` checks this in CI).
- [`experimental/`](../experimental/README.md) is firewalled prior art—read, cite, or delete superseded pieces rather than editing or building inside it.
- See [CLI reference](reference/cli.md), [Project map](project-map.md), and [Upstream defects](upstream/README.md) for deeper operational details.
