# Puck.Cli.Worktrees.Tests

These laws hold `puck worktrees`. `status` reads each worktree, matches leases to worktrees by the checkout their holders
recorded, marks stalls and changes nothing. `landed` keeps refs, worktree listings, status and git files as they were;
patch-equivalent cherry-picks, squashes and merged history count as landed; one unlanded commit blocks removal; and it
prints a table, or JSON lines with `--json`. Both take one `--base`: a branch, local first, defaulting to the branch the
main checkout holds.

The suite links [the shared CLI test fixtures](../Shared/Cli/README.md).

## Verification

Run the suite's CPU laws from the repository root:

```powershell
dotnet test --project tests/Puck.Cli.Worktrees.Tests/Puck.Cli.Worktrees.Tests.csproj -c Release --filter-not-trait Category=Gpu
```

## Documentation

📚 [Puck.Cli.Worktrees](../../src/Puck.Cli.Worktrees/README.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
