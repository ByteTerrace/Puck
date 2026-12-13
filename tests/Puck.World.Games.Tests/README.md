# Puck.World.Games.Tests

These laws check the engine's handling of authored worlds: fixture worlds
compiled from `.puck` source through the same `WorldCompileSession` path as the
executable host, then run on the authoritative server. They cover state programs
and rules, module imports and aliases, document round trips through the
decompiler, compiled worlds and the boot's counted work, and navigation. The
suite references `Puck.World.Transpiler`, the server, the console, the machine
host and both Gaming Brick cores, so a fixture's machine screens validate; it
references no client, renderer or graphics backend.

No law here reads the world packages under `worlds/`: those worlds prove
themselves with their own `test` blocks.

Its fixtures come from [`tests/Shared/World`](../Shared/World/README.md), with the
server vocabulary hooks and the Gaming Brick machine catalog.

Quarantined: the laws that boot the island, the game modules, `pipeline.puck`,
the fixture worlds of `experimental/tests/Puck.World.Fixtures` and the canaries,
among them `PaddleballContactLawTests` and `ShippedWorldStateBaselineTests` with
its `ShippedWorldStateBaselines` records (`puck baselines state`), live under
[`experimental/tests/Puck.World.Games.Tests`](../../experimental/tests/Puck.World.Games.Tests)
beside the documents they read.

## Verification

Run the suite's CPU laws from the repository root:

```powershell
dotnet test --project tests/Puck.World.Games.Tests/Puck.World.Games.Tests.csproj -c Release --filter-not-trait Category=Gpu
```

## Documentation

📚 [Worlds and federation](../../docs/architecture/worlds.md) · 🛠️ [Contributing to Puck](../../docs/development/contributing.md)
