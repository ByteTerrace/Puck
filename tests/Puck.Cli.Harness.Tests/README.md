# Puck.Cli.Harness.Tests

These laws hold what describes and stages a World run: the canary response
lines, relations and line order, the refusal census, and the World artifact's
closure, and `puck lease` (`LeaseCommandLawTests`): a command under a lease, its admission and one wait
default, and `lease load` judging readings by admission's own thresholds. The suite references `Puck.Cli.Harness` alone.

The suite links [the shared CLI test fixtures](../Shared/Cli/README.md).

## Verification

Run the suite's CPU laws from the repository root:

```powershell
dotnet test --project tests/Puck.Cli.Harness.Tests/Puck.Cli.Harness.Tests.csproj -c Release --filter-not-trait Category=Gpu
```

## Documentation

📚 [Puck.Cli.Harness](../../src/Puck.Cli.Harness/README.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
