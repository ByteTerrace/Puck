---
name: tooling
description: "Maps Puck project policy, CLI wiring, build identity, generated schemas, dependency and lock tooling, host admission, leases, candidate installs, and release channels."
---

# Build and CLI tooling

| Task | Owner |
|---|---|
| Project closure and policy | `ArchitectureModel`, `ArchitectureGraph` and `PuckArchitectureGate`. Use evaluated references when enforcing policy and declared edges for a declared report. |
| Derived inputs and binary identity | `AssemblyReach`, `SourceTreeStamp`, `BuildStamp` and `MeshBuildIdentity`. Include shared build-task source in the compiler inputs and cache identity. |
| Candidate bootstrap and generated files | `CandidateCliInstall`, `CliGeneratedSection` and `CliGeneratedFile`. Keep bootstrap I/O separate from the install logic. |
| Admit work and start a World | `WorldLaunch`, `WorldAdmission`, `LeasedAdmission` and `HostAdmission`. Route heavy verbs through `WorldAdmission.HoldHeavy`. Keep the admission wait within the start deadline. Admission judges disk, CPU and GPU room, never memory, and `HostIdleness` is the one observer that marks idle starts for every process. |
| Schema, dependencies or release | `SchemaCommand`, `DepsCommand`, `LockFiles`, `WorldPlayerCommand` and `ReleaseChannelHost`. |
| Verb behavior | The [CLI reference](../../../docs/reference/cli.md). |

A stale-binary refusal never runs from a module initializer, whose exit hangs on the process-exit work earlier initializers registered.

Use `puck schema --bootstrap` for source-model changes and `puck schema --check` to detect generated drift. Inspect operations and ownership in the CI manual and CLI reference. [CI](../../../docs/development/ci.md), [CLI](../../../docs/reference/cli.md)

## Route adjacent work

| Skill | For |
|---|---|
| [tooling-files](../tooling-files/SKILL.md) | Repository paths, file publication and Git queries. |
| [verification](../verification/SKILL.md) | Build provenance, leases and machine checks. |
| [puck-world](../puck-world/SKILL.md) | World launch and Operator sessions. |
