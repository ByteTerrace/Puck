# Puck.Cli.Bench.Tests

These laws hold `puck bench`. `StartupBenchmarkTests` checks that incomplete or failed samples cannot produce a
corpus average, pending or unrelated captures cannot prove rendered readiness, missing overlays fail rendered samples,
and process output carries elapsed observation times. Actual startup performance requires running
`puck bench startup` against the built World executable. `StateKernelMatrixLawTests` holds the scenario matrices
the State kernel micro-benchmarks run. `BenchCompareLawTests` holds `puck bench compare`, the one comparison of two
reports' counts: counters reports held to each other by class (an exact count, an allocation reading's zero or not, a
pass's state and details), route reports set side by side and refused by name when unlike, and the counters lane's own
check of its two backends. `BenchRouteLawTests` holds that `puck bench route` refuses, before it builds anything, an
option its way of playing a route does not read, that retired lanes are gone, and that `bench counters` keeps the
cancellable action guard. What `puck measure` runs of these lanes is held by `MeasureLawTests` in
[Puck.Cli.Tests](../Puck.Cli.Tests/README.md).

The suite links [the shared CLI test fixtures](../Shared/Cli/README.md).

## Verification

Run the suite's CPU laws from the repository root:

```powershell
dotnet test --project tests/Puck.Cli.Bench.Tests/Puck.Cli.Bench.Tests.csproj -c Release --filter-not-trait Category=Gpu
```

## Documentation

📚 [Puck.Cli.Bench](../../src/Puck.Cli.Bench/README.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
