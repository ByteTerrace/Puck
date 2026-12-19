---
name: tooling
description: >-
  Use when modifying MSBuild/architecture gates, puck CLI wiring, build stamps,
  schemas, locks, host leases, release channels, or confined/atomic file
  helpers. Not for Azure Bicep (azure-infra).
---

# Build, CLI, and repository tooling

## Current terrain

Run `puck` on PATH from the worktree. The protocol-3 launcher and MCP
front use the `Puck.Cli.Tools` graph. Engine commands and MCP language
requests resolve `Puck.Cli` separately. `ProjectClosure` follows both live
graphs, ignoring conditions. The `Puck.Cli.Tools` profile in
`build/Architecture.props` names every project the tools may reach. Adding one
makes each edit to it rebuild the tools everywhere, so put engine work behind
`Puck.Cli` first.
Change command factories once and run `puck generate cli` after changing
the engine command surface. `CliResolver` publishes under the build lease.
The lease record's launcher protocol and resolver capability qualify a
published helper independently of lease compatibility. On read-only misses,
run `puck --version` for tools or `puck generate --check` for the engine in a
writable session. Each image has its own last build. A source failure leaves
a `<key>.failed` record to avoid rebuilding the same inputs. See
[launcher installation](../../../docs/reference/cli.md#installing-the-checkouts-cli-on-path)
for machine setup and launcher protocol changes.

| Area | Primary owners |
|---|---|
| Architecture gate & closure | `ArchitectureModel`, `ArchitectureGraph`, `PuckArchitectureGate` (`build/Puck.Architecture.targets`, `build/Architecture.props`). Enforce policy over resolved transitive references; report declared edges separately. |
| Build identity & stamps | `AssemblyReach`, `SourceTreeStamp`, `BuildStamp`, `MeshBuildIdentity` (include shared `build/` task sources in compile/cache inputs). |
| CLI verbs & generated artifacts | `PuckRootCommand`, `CliGuidance`, `PuckRetiredVerbs`, `SchemaCommand`, `DepsCommand`, `LockFiles`, `CliGeneratedSection`, `CliGeneratedFile`, `CandidateCliInstall`, `AssemblePlayerCommand`, `ReleaseChannelHost`. |
| Host admission & leases | `WorldLaunch`, `WorldAdmission`, `LeasedAdmission`, `HostAdmission`, `HostIdleness`, and `LeaseCommand` (`puck lease`; `lease list`/`lease status` inspect holders and queues, `lease load` reads what admission judges, and `--holder` defaults to the checkout name). |
| Code questions (`puck references`, `anatomy`, `declarations`) | `CodeQueries` is the one way to ask; `CodeAnalysis`, `CodeWorkspace`, `ProjectFactsSet` and `CodeService` answer ([README](../../../src/Puck.Cli.Source/README.md#code-questions)). `puck analysis status` says what the checkout's process holds. |
| Checkout setup | `SetupCommand` (`puck setup`: the `.agents/skills` link, `core.hooksPath` and the repository's enrolment). |
| What a folder may run, build or write | `WorldFolderTrust` ([reference](../../../docs/reference/world-folder-trust.md)). Ask it before loading native code, building a folder's sources or saving; start a child by name only through `ChildProcess`. |
| Confined I/O, atomic writes, Git/Markdown | `ConfinedDirectory`, `AtomicFile`, `PuckPaths`, `CliGit`, `MarkdownFence`; see [file and process helpers](references/file-helpers.md). |

## Hazards that bite

- **Git hooks in agent worktrees:** `puck setup` sets the relative `.githooks`
  path once per repository. In `#!/bin/sh .githooks/node`, Linux passes the
  script `.githooks/node` to `/bin/sh` from the worktree root. It uses `grep`.
  Git for Windows takes the name after the last slash and resolves native
  `node.exe` on PATH. Using `sh`, `grep` or even `env` there would start MSYS, which cannot
  create its shared directory under `\BaseNamedObjects` in the Windows sandboxes.
  `pre-push` checks the messages of the commits the remote lacks, because
  `--no-verify`, `commit-tree` and `cherry-pick` skip `commit-msg`. It also guards
  `main` and refuses linked agent trees. `puck setup --check` runs the commit hook
  and says when its interpreter is missing. For Codex
  index permissions see the [agents skill](../agents/SKILL.md#turn-and-host-hazards).
- **No module-initializer exits:** Never run a stale-binary refusal inside a module initializer—process exit from a module initializer hangs on earlier initializers' teardown work (`tests/Shared/TestHostAdmission.cs` runs after module initializers).
- **Admission criteria:** Route heavy verbs through `WorldAdmission.HoldHeavy` within the start deadline. Admission judges disk, CPU and GPU room. Free RAM is informational. `HostIdleness` is the single idle observer.
- **GPU headroom:** `puck lease load --json` shows `deviceUsedGb` and `deviceTotalGb` even when idle. On Windows use the adapter's dedicated usage. Shared surfaces appear under multiple processes. A busy holder can share below the threshold. An unmeasured GPU (including Linux) admits one holder at a time.
- **Junction-safe traversal:** `Directory.EnumerateFiles(..., AllDirectories)` follows junctions and symlinks—never feed its output into deletion (`ConfinedDirectory.RemoveTree` is link-refusing).
- **Run directories:** A sandbox may see shared scratch but miss its owner's PID. Create scratch such as DXC snapshots through `RunDirectory` so the root is held against confined removal. A matching name alone makes it sweepable. Conclude it or use `RunDirectory.TryDelete` to release the hold before cleanup.
- **Player caches:** Resolve writable device stores with `PlayerBuildLayout.DeviceCacheDirectories` before the first code walk. `DerivedBytes.PackageDirectory` serves packaged products and code walks without stamping. `DerivedBytes.DefaultDirectory` takes writes in the install data folder.
- **Hard-linked build outputs:** Root `Directory.Build.props` enables hard links on copy; never mutate copied build/output files in place—stage and replace atomically (`AtomicFile`).
- **Launcher keys are frozen per protocol:** Installed launchers compile `CliSources`, `ProjectClosure` and `SourceTreeStamp.IsBuildInput`. A change to the key they compute for an existing protocol makes those launchers miss on every call. Keep that computation and raise the protocol in `build/cli.inputs` and `CliSources.Protocol`.
- **A kept answer must follow everything it was read from:** a new input to a project's compiler command line belongs in `ProjectFactsSet.Stale`, and a new kind of edit in `CodeAnalysisLawTests`, or a warm answer parts from a cold one.
- **Resolver fixes need a higher capability:** A machine serves misses with the live build its lease record names. Raise `CliSources.ResolverCapability` with a resolver fix. A published tools build offers its resolver at startup even when the command takes no lease. Only lease acquisition can raise the lease protocol.
- **Locked NuGet restores:** `RestoreLockedMode=true` fails with `NU1004` on graph drift; refresh lockfiles via `puck locks`.

## Installed release checks

Run the installed [Setup](../../../src/Puck.Launcher.Setup/README.md#checking-the-installed-release)
with `--check` in Desktop Mode. It copies only the bytes the current version's install record pins, since
runs write hints, pipelines and compiled worlds into the version folder. It isolates Mesa and points child
`PUCK_DXC_BIN` at an empty directory. Only the separate input world opens devices.
Linux can suspend the machine if automatic wake is available. The frames row describes sample
coverage at the profile bar. No installed performance verdict follows from host timings.

## Key verification verbs

For any change under `experimental/vNext/`, `puck affected` selects the
independent vNext Release build and law runner. Both `puck gate` and
`puck gate --fast` build `experimental/vNext/vNext.slnx` under the build
lease with `-warnaserror`, then run `bootstrap/Laws` with `--no-build` after
releasing it. Keep vNext out of `Puck.slnx`. Other experimental paths select
nothing. The fast gate passes `--fast` to the runner to skip laws marked
`Slow = true`. The full gate runs them. Both show skips and missing
prerequisites separately. A failed law or empty selection fails the gate.
`puck gate --gpu` passes `--require gpu/`, so missing GPU coverage fails too.

For a scoped vNext check, use `dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build --`
followed by the filters. For example, `--fast x86/ pir/ front/` selects the fast compiler laws in those groups.
Omit `--fast` to include slow matches. A filter such as `clmul` matches a substring across groups,
and `--law std/processor-probe` selects one exact name. The law runner is a console program.
After adding or renaming laws, include `vectors/index` in scoped checks. It compares the generated
index in `spec/vectors/README.md` with the discovered laws in each indexed group. Run the built
runner with `--write-vectors` alone to refresh it and inspect the diff for changes to vector data.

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
