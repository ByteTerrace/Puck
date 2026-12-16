# Repository file, path, Git, and process helpers

Reuse existing repository helpers in `Puck.Confinement`, `Puck.Abstractions`, and `Puck.Cli.Core` instead of ad-hoc filesystem or shell code:

| Need | Use | Watch for |
|---|---|---|
| Repo root, `artifacts/`, owning project | `RepositoryPaths` (`Artifact(...)`), `CliProjects.FindOwningProject` | Works independently of deterministic compiler source-path mapping. |
| Path normalization & keys | `PuckPaths`, `PortablePath` | Do not use `PuckPaths.IsWithin` for confinement—lexical checks fail open on links/aliases. |
| Safe directory containment, copy, delete | `ConfinedDirectory` (`Contains`, `RemoveTree`), `CliFiles.CopyDirectory` | Uses open handle identity; refuses symlinks/junctions (unlike `Directory.EnumerateFiles(..., AllDirectories)`). |
| Ancestor symlink/junction check | `CliTreeFiles.LinkedAncestor` | Caller chooses optional stop root; that root is not inspected. |
| Best-effort file deletion | `FileRemoval.TryDelete` | Reports whether gone and why not—avoid silent `try { File.Delete } catch { }`. |
| Atomic file publication | `AtomicFile.StageAllText` / `StageAllBytes`, `PendingWrite`, `AtomicFile.IsAbandoned` | Always commit or dispose staged writes; use no-overwrite commit for first-writer-wins. |
| Bounded cache eviction | `CacheRetention` | Enumerates and prunes strictly inside the cache root. |
| Bounded reads & text decoding | `FileContent.ReadAtMost`, `FileContent.Text`, `CompileInputs` | BOM-aware decoding matching `File.ReadAllText`. |
| Redirected subprocesses | `ChildProcess.StartRedirected` | Properly drains output streams after exit without deadlocks. |
| Text, Git, Markdown utilities | `CliText`, `CliGit`, `CliWorktree`, `MarkdownFence` | Run `puck docs check` after changing Markdown fence or link scanning. |
