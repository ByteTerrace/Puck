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
worktree populates the cache. While the sources do not build, the helper
runs the worktree's last build (`CliSources.OpenLastBuild`). The store's
`<key>.failed` record keeps it from rebuilding the same broken sources. See
[launcher installation](../../../docs/reference/cli.md#installing-the-checkouts-cli-on-path)
for machine setup and launcher protocol changes.

| Area | Primary owners |
|---|---|
| Architecture gate & closure | `ArchitectureModel`, `ArchitectureGraph`, `PuckArchitectureGate` (`build/Puck.Architecture.targets`, `build/Architecture.props`). Enforce policy over resolved transitive references; report declared edges separately. |
| Build identity & stamps | `AssemblyReach`, `SourceTreeStamp`, `BuildStamp`, `MeshBuildIdentity` (include shared `build/` task sources in compile/cache inputs). |
| CLI verbs & generated artifacts | `PuckRootCommand`, `CliGuidance`, `PuckRetiredVerbs`, `SchemaCommand`, `DepsCommand`, `LockFiles`, `CliGeneratedSection`, `CliGeneratedFile`, `CandidateCliInstall`, `AssemblePlayerCommand`, `ReleaseChannelHost`. |
| Host admission & leases | `WorldLaunch`, `WorldAdmission`, `LeasedAdmission`, `HostAdmission`, `HostIdleness`, and `LeaseCommand` (`puck lease`; `lease list`/`lease status` inspect holders and queues, `lease load` reads what admission judges, and `--holder` defaults to the checkout name). |
| Code questions (`puck references`, `anatomy`, `declarations`) | `CodeQueries` is the one way to ask; `CodeAnalysis`, `CodeWorkspace`, `ProjectFactsSet` and `CodeService` answer ([README](../../../src/Puck.Cli.Source/README.md#code-questions)). `puck analysis status` says what the checkout's process holds. |
| Checkout setup | `SetupCommand` (`puck setup`: the `.agents/skills` link and `core.hooksPath`). |
| Confined I/O, atomic writes, Git/Markdown | `ConfinedDirectory`, `AtomicFile`, `PuckPaths`, `CliGit`, `MarkdownFence`; see [file and process helpers](references/file-helpers.md). |

## Hazards that bite

- **No module-initializer exits:** Never run a stale-binary refusal inside a module initializer—process exit from a module initializer hangs on earlier initializers' teardown work (`tests/Shared/TestHostAdmission.cs` runs after module initializers).
- **Admission criteria:** Route heavy verbs through `WorldAdmission.HoldHeavy` within the start deadline; admission judges disk, CPU, and GPU room (never memory), and `HostIdleness` is the single idle observer.
- **Junction-safe traversal:** `Directory.EnumerateFiles(..., AllDirectories)` follows junctions and symlinks—never feed its output into deletion (`ConfinedDirectory.RemoveTree` is link-refusing).
- **Hard-linked build outputs:** Root `Directory.Build.props` enables hard links on copy; never mutate copied build/output files in place—stage and replace atomically (`AtomicFile`).
- **Launcher keys are frozen per protocol:** Installed launchers compile `CliSources`, `ProjectClosure` and `SourceTreeStamp.IsBuildInput`. A change to the key they compute for an existing protocol makes those launchers miss on every call. Keep that computation and raise the protocol in `build/cli.inputs` and `CliSources.Protocol`.
- **A kept answer must follow everything it was read from:** a new input to a project's compiler command line belongs in `ProjectFactsSet.Stale`, and a new kind of edit in `CodeAnalysisLawTests`, or a warm answer parts from a cold one.
- **Locked NuGet restores:** `RestoreLockedMode=true` fails with `NU1004` on graph drift; refresh lockfiles via `puck locks`.

## Key verification verbs

Help examples live on the commands (`CliHelp.Examples`). Use a real input and
exercise it from the checkout, including `puck test <path> --plan` for a test
selection. `puck compile <source> -o <path>` (also `--out` or `--output`) writes
one source's results. Use `puck lint <paths>...` for validation without writes.

Record renamed and removed commands in `PuckRetiredVerbs.All`.
`FirstGuessLawTests` checks that the old command reaches its refusal and
that the replacement resolves in the live command tree. `puck docs check`
then fails any page or skill that still shows the old command, so a rename
updates its text in the same change. "Did you mean" answers only typos (one
edit per three letters); a short option's other case is never suggested.

Use `puck search -M 0 -F -e --output "src/Puck.Cli*/**/*.cs"` for a literal
option spelling across the CLI projects. Quote path globs to keep the walk
inside Git's view. `-m` limits matching lines per file. `-l` lists files with
matches and `--files` lists candidates without a pattern. If Resharp rejects a
query, stderr announces the switch to .NET regex for every pattern. As in rg,
`\|` is a literal bar; an empty search for grep's `A\|B` names `A|B` on stderr.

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
