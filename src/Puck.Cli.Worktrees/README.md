# Puck.Cli.Worktrees

Puck.Cli.Worktrees holds `puck worktrees`, which reads the repository's worktrees against one integration branch (`--base`) and changes nothing: `status`, the one-line-per-worktree roster and stall watch, and `landed`, which says which local branches and worktrees have landed and are safe to remove.

## Documentation

- [`puck worktrees`](../../docs/reference/cli.md#puck-worktreesthe-repositorys-worktrees)
- [Puck.Cli.Worktrees.Tests](../../tests/Puck.Cli.Worktrees.Tests/README.md) — the laws that hold this assembly's verbs.
- [Puck.Cli](../Puck.Cli/README.md) — the `puck` root that composes every verb assembly.
