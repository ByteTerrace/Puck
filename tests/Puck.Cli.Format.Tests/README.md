# Puck.Cli.Format.Tests

These laws hold `puck format` (selection, whitespace scope, trailing commas, named arguments and their closure
deadline, static initialization order, `.puck` sources) and the pull-request
formatter's submission policy (`FormatSubmissionTests`). The suite references `Puck.Cli.Format` alone; the law that
formatting every tracked `.puck` source leaves its compiled document unchanged needs the compiler and lives in
[`Puck.Cli.Worlds.Tests`](../Puck.Cli.Worlds.Tests/README.md).

The suite links [the shared CLI test fixtures](../Shared/Cli/README.md).

## Verification

Run the suite's CPU laws from the repository root:

```powershell
dotnet test --project tests/Puck.Cli.Format.Tests/Puck.Cli.Format.Tests.csproj -c Release --filter-not-trait Category=Gpu
```

## Documentation

📚 [Puck.Cli.Format](../../src/Puck.Cli.Format/README.md) · 🛠️ [Contributing to Puck](../../docs/development/contributing.md)
