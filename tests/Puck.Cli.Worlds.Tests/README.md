# Puck.Cli.Worlds.Tests

These laws hold the world-authoring verbs. `ShippedSourceLintLawTests` runs `puck lint --strict` over every tracked
source under `src/Puck.World.Transpiler/Samples` and `tests/Puck.World.Verdicts`, so an error or warning in one fails
the suite with the report the verb printed. `FormatProjectionLawTests` holds every tracked source outside
`experimental`, the world packages under `worlds/` and the counter workloads composed from them to what `puck format`
prints, and holds that formatting leaves its compiled document unchanged. No law here reads a world package: those
worlds prove themselves with their own `test` blocks.

`CompileBatchTests` verifies ordered compilation, independent source bindings, byte parity with single-source
compilation, stopping on failure, and refusal of batch requests with a shared output path or watch mode.
`CompositionCompileCommandTests` verifies that one source can publish several named world documents, that a refused
member publishes none of them, and that `--output` names their directory. It also covers explicit asset-lock updates,
the semantic-validation gate on an update, stale-byte refusal without output replacement, and a document written away
from its source naming its asset and graph files from where it lands.

`TestCommandLawTests`, `TestCommandCompositionLawTests`, `TestCommandParlorLawTests`, the schedule laws and `CompositionBootLawTests` boot the real `Puck.World` executable out
of its own Release output, so the suite builds that project first; nothing here links against it. Quarantined: every
one of those that boots a verdict world, a game or a `worlds/` package, with `ScheduledStepVocabularyLawTests`,
`WorldListenRefusalLawTests`, `SkyBaselineFixtureLawTests` and the shipped-world laws of
`WorldDocumentOutputLawTests`, lives in `experimental/tests/Puck.Cli.Worlds.Tests/`;
`TestCommandLawTests` keeps runner isolation, sibling export and refusal-reporting
invariants here, including scoped inputs denied authority.

The suite links [the shared CLI test fixtures](../Shared/Cli/README.md).

## Verification

Run the suite's CPU laws from the repository root:

```powershell
dotnet test --project tests/Puck.Cli.Worlds.Tests/Puck.Cli.Worlds.Tests.csproj -c Release --filter-not-trait Category=Gpu
```

## Documentation

📚 [Puck.Cli.Worlds](../../src/Puck.Cli.Worlds/README.md) · 🛠️ [Contributing to Puck](../../docs/development/contributing.md)
