# Puck.Cli.Runs.Tests

These laws hold the verbs that boot a World and judge it: `puck test` (its one scheduler, its test-world runs,
canary accounting, plans, runner invariants and manifests), the counters reading, soak verdicts, release profiles and
the World artifact build.

`CountersDetailLawTests` holds detail identity through readings, including skipped rows.
Reports require explicit detail keys and pass detail labels; their comparison is `puck bench compare`'s
([Puck.Cli.Bench.Tests](../Puck.Cli.Bench.Tests/README.md)).

Quarantined: the laws that read the canary corpus, the release profile or the verdict worlds (the shipped-corpus
laws of the canary and release-profile classes) live in `experimental/tests/Puck.Cli.Runs.Tests/` beside those files.

`MotionLawTests`, `MotionCollectorLawTests` and `MotionCommandLawTests` hold `puck motion`'s CPU parts: the scenario
file's strict parse and its setup lines, the plan's ticks and the order of its lines, the sheet layout, the transcript
parsers, what the collector makes of a World's lines (each failure named), the manifest and reproduce reports, and the
refusals the verb answers before it boots a World. The verb's World run needs a GPU. No law here reads a world package
under `worlds/` or the scenario files beside them.

`SweepWorldLawTests` holds that a sweep's World launch starts no child when it cannot open that child's logs.

`WorldArtifactBuildLawTests` count builds of the stored `Puck.World` artifact over small git checkouts of their own,
with a counting builder in place of `dotnet build`. Two resolutions of an unchanged tree build once, and concurrent
resolutions of one source state share one build. A one-byte uncommitted change under the World's closure produces a
new key, while documentation and unreferenced projects do not. A publish that loses the race keeps the winner's build.
Pruning keeps the most recently used builds and every leased one, and a killed run's leftover directories and lock
files are removed only after six hours. `TestSchedulingLawTests` hold the one scheduler every World process of a `puck test` run goes through: both bounds,
exclusive work, the phases of `--workers` counts, and unwinding. `TestCommandLawTests` boot the real `Puck.World`
executable out of its own Release output: runner isolation, sibling export and refusal-reporting invariants,
including scoped inputs denied authority. `CanaryPlanLawTests` plan the live canary without booting it.

The suite links [the shared CLI test fixtures](../Shared/Cli/README.md).

## Verification

Run the suite's CPU laws from the repository root:

```powershell
dotnet test --project tests/Puck.Cli.Runs.Tests/Puck.Cli.Runs.Tests.csproj -c Release --filter-not-trait Category=Gpu
```

## Documentation

📚 [Puck.Cli.Runs](../../src/Puck.Cli.Runs/README.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
