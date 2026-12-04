---
name: tooling-files
description: "Routes repository tools to shared path, Git, Markdown and project helpers, confined file operations, atomic publication, and bounded reads."
---

# Repository file helpers

| Task | Owner |
|---|---|
| Find a checkout, artifact or project | `RepositoryPaths` in build (its `Artifact` method names a path below the checkout's `artifacts/`) and `CliProjects.FindOwningProject`. |
| Normalize or compare paths | `PuckPaths` and `PortablePath`. Use their comparison, key, and relative-path operations for the relevant boundary. |
| Open, walk, copy or remove safely under a root | `ConfinedDirectory`, including `RemoveTree`, and `CliFiles.CopyDirectory`. Use the held directory for confinement. Lexical checks cannot guard against concurrent replacement. |
| Decide whether a directory contains a path | `ConfinedDirectory.Contains`, by file identity; `PuckPaths.IsWithin` fails open for aliases. |
| Find a link among a path's ancestors | `CliTreeFiles.LinkedAncestor`; the optional root is the caller's choice and is never inspected. |
| Delete a file the caller can leave behind | `FileRemoval.TryDelete`, which reports whether it is gone and why not; never a private `try { File.Delete } catch { }`. |
| Stage and publish a file | `AtomicFile.StageAllText` or `StageAllBytes` and `PendingWrite`. Own staged files through commit or disposal. Use no-overwrite commit for first-writer wins. `AtomicFile.IsAbandoned` checks the writer's claim. |
| Hold a cache directory to a bound | `CacheRetention`, which lists and deletes only beneath it. |
| Read with bounds, decode text or track compile inputs | `FileContent.ReadAtMost`, `FileContent.Text` (decodes as `File.ReadAllText` does, a byte-order mark choosing the encoding) and `CompileInputs`. |
| Start a redirected companion process | `ChildProcess.StartRedirected`, which ends its output reads after the process exits. |
| Read source lines or nonempty process-output lines | `CliText`. |
| Query Git or scan Markdown | `CliGit`, `CliWorktree` and `MarkdownFence`. |

A path-based `Directory.EnumerateFiles(..., AllDirectories)` follows junctions and links, so it never feeds a deletion.

Use `puck docs links` when changing Markdown link or fence parsing. For file publication or deletion changes, follow the repository's review criteria. [Silent invariants](../../../docs/development/hazards.md#silent-invariants)

## Route adjacent work

| Skill | For |
|---|---|
| [tooling](../tooling/SKILL.md) | Build architecture, CLI and admission. |
| [verification](../verification/SKILL.md) | Build and behavior evidence. |
