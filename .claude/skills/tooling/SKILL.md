---
name: tooling
description: >-
  Use when modifying MSBuild/architecture gates, puck CLI wiring, build stamps,
  schemas, locks, host leases, release channels, or confined/atomic file
  helpers. Not for Azure Bicep (azure-infra).
---

# Build, CLI, and repository tooling

## Current terrain

Run `puck` on PATH from the worktree. `build/puck.cs` and the MCP front
share `CliSources` and `BuildArtifactStore`. `ProjectClosure` follows the live
project graph. `build/cli.inputs` names the minimum launcher protocol and
additional input roots. `CliResolver` publishes a missing build under the
build lease. The launcher uses the published CLI the lease record names
when it understands the checkout's protocol, otherwise its installed helper.
On a read-only miss, `puck --version` in a writable session in that
worktree populates the cache. See
[launcher installation](../../../docs/reference/cli.md#installing-the-checkouts-cli-on-path)
for machine setup and launcher protocol changes.

| Area | Primary owners |
|---|---|
| Architecture gate & closure | `ArchitectureModel`, `ArchitectureGraph`, `PuckArchitectureGate` (`build/Puck.Architecture.targets`, `build/Architecture.props`). Enforce policy over resolved transitive references; report declared edges separately. |
| Build identity & stamps | `AssemblyReach`, `SourceTreeStamp`, `BuildStamp`, `MeshBuildIdentity` (include shared `build/` task sources in compile/cache inputs). |
| CLI verbs & generated artifacts | `PuckRootCommand`, `SchemaCommand`, `DepsCommand`, `LockFiles`, `CliGeneratedSection`, `CliGeneratedFile`, `CandidateCliInstall`, `AssemblePlayerCommand`, `ReleaseChannelHost`. |
| Host admission & leases | `WorldLaunch`, `WorldAdmission`, `LeasedAdmission`, `HostAdmission`, `HostIdleness`, and `LeaseCommand` (`puck lease`; `lease load` reads what admission judges). |
| Checkout setup | `SetupCommand` (`puck setup`: the `.agents/skills` link and `core.hooksPath`). |
| Confined I/O, atomic writes, Git/Markdown | `ConfinedDirectory`, `AtomicFile`, `PuckPaths`, `CliGit`, `MarkdownFence`; see [file and process helpers](references/file-helpers.md). |

## Hazards that bite

- **No module-initializer exits:** Never run a stale-binary refusal inside a module initializer—process exit from a module initializer hangs on earlier initializers' teardown work (`tests/Shared/TestHostAdmission.cs` runs after module initializers).
- **Admission criteria:** Route heavy verbs through `WorldAdmission.HoldHeavy` within the start deadline; admission judges disk, CPU, and GPU room (never memory), and `HostIdleness` is the single idle observer.
- **Junction-safe traversal:** `Directory.EnumerateFiles(..., AllDirectories)` follows junctions and symlinks—never feed its output into deletion (`ConfinedDirectory.RemoveTree` is link-refusing).
- **Hard-linked build outputs:** Root `Directory.Build.props` enables hard links on copy; never mutate copied build/output files in place—stage and replace atomically (`AtomicFile`).
- **Locked NuGet restores:** `RestoreLockedMode=true` fails with `NU1004` on graph drift; refresh lockfiles via `puck locks`.

## Key verification verbs

```text
puck generate schema --bootstrap  # regenerate schema + TS world types after model changes
puck generate --check             # verify every generated product that builds nothing (gate & CI run it)
puck architecture --check         # verify declared layering + docs/project-map.md (PuckArchitectureGate enforces)
puck docs check                   # verify links, anchors, symbols, rot, skill lint & AGENTS.md budget
```

See [CLI reference](../../../docs/reference/cli.md), [contributing](../../../docs/contributing.md), and [file helpers](references/file-helpers.md).

## Route adjacent work

| Skill | Use when the task involves |
|---|---|
| [world-operator](../world-operator/SKILL.md) | Operating live Worlds via MCP or CLI verification verbs. |
| [azure-infra](../azure-infra/SKILL.md) | Azure Bicep, Template Specs, `bootstrap.cs`, and `puck azure *`. |
| [dotnet-performance](../dotnet-performance/SKILL.md) | Managed hot paths, AOT/trim analyzers, and `puck bench`. |
