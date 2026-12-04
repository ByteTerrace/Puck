---
name: tooling-files
description: "Routes repository tools to shared path, Git, Markdown and project helpers, confined file operations, atomic publication, and bounded reads."
---

# Repository file helpers

| Task | Owner |
|---|---|
| Find a checkout, artifact or project | `RepositoryPaths` in build and `CliProjects.FindOwningProject`. |
| Normalize or compare paths | `PuckPaths` and `PortablePath`. Use their comparison, key, and relative-path operations for the relevant boundary. |
| Open, walk, copy or remove safely under a root | `ConfinedDirectory`, including `RemoveTree`, and `CliFiles.CopyDirectory`. Use the held directory for confinement. Lexical checks cannot guard against concurrent replacement. |
| Stage and publish a file | `AtomicFile.StageAllText` or `StageAllBytes` and `PendingWrite`. Own staged files through commit or disposal. Use no-overwrite commit for first-writer wins. `AtomicFile.IsAbandoned` checks the writer's claim. |
| Read with bounds or track compile inputs | `FileContent.ReadAtMost` and `CompileInputs`. |
| Query Git or scan Markdown | `CliGit`, `CliWorktree` and `MarkdownFence`. |

Use `puck docs links` when changing Markdown link or fence parsing. For file publication or deletion changes, follow the repository's review criteria. [Silent invariants](../../../docs/development/hazards.md#silent-invariants)

## Route adjacent work

| Skill | For |
|---|---|
| [tooling](../tooling/SKILL.md) | Build architecture, CLI and admission. |
| [verification](../verification/SKILL.md) | Build and behavior evidence. |
