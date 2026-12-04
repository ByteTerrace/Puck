# Puck.Cli.Worktrees.Tests

These laws hold `puck worktree-report` and `puck lanes` (the roster reads each worktree, matches leases to lanes, marks stalls and changes nothing): refs, worktree listings, status and git files survive the report; patch-equivalent
cherry-picks and merged history count as landed; one unlanded commit blocks removal.

The suite links [the shared CLI test fixtures](../Shared/Cli/README.md).

## Verification

Run the suite's CPU laws from the repository root:

```powershell
dotnet test --project tests/Puck.Cli.Worktrees.Tests/Puck.Cli.Worktrees.Tests.csproj -c Release --filter-not-trait Category=Gpu
```

## Documentation

📚 [Puck.Cli.Worktrees](../../src/Puck.Cli.Worktrees/README.md) · 🛠️ [Contributing to Puck](../../docs/development/contributing.md)
