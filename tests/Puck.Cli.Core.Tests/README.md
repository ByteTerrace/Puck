# Puck.Cli.Core.Tests

These laws hold the plumbing every `puck` verb shares: process runs and their
deadlines on a virtual clock, git runs, path display, the project build, scratch
directories and a root's invocation. `RunDirectorySweepLawTests` checks that a
sweep preserves a held root even with a misleading creation time, removes a
stale run directory of any depth and leaves a link out of its root untouched.
`CliProcessHandshakeTests` checks that
output can release a final stdin command without closing input early, and that
early exit and timeout remain bounded. `CheckoutBuildLockLawTests` serializes the builds of one checkout,
`DetachedProcessQuoteLawTests` reads a detached start's command line back as Windows does,
`CommandPathLawTests` finds a wrapped command where a shell would,
`ReferenceAssemblyRecoveryLawTests` repairs a diagnosed corrupt reference once, and `SetupCommandLawTests` holds
`puck setup` to making the skills link and the hooks path without replacing what it did not make. The suite references `Puck.Cli.Core`
and the shared run-directory policy's `Puck.Confinement` leaf.

The suite links [the shared CLI test fixtures](../Shared/Cli/README.md).

## Verification

Run the suite's CPU laws from the repository root:

```powershell
dotnet test --project tests/Puck.Cli.Core.Tests/Puck.Cli.Core.Tests.csproj -c Release --filter-not-trait Category=Gpu
```

## Documentation

📚 [Puck.Cli.Core](../../src/Puck.Cli.Core/README.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
