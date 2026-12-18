# Puck.Cli.Source.Tests

These laws hold the source and repository verbs: derivation keys, `docs check` and `docs citations`,
and `references` over a project with an unresolved analyzer. The suite references
`Puck.Cli.Source` alone.

`CodeScratchSolution` is a restored solution of four projects in a git checkout
of its own. `CodeAnalysisLawTests` edits it every way a tree changes and holds an
analysis that followed each edit to the answers of one that never saw the tree.
`CodeServiceLawTests` runs the service in the test's process: its answers, its
end, and a client at low integrity. `CodeQuestionLawTests` holds what a question
that cannot be answered says, and `AnatomyIndexLawTests` what anatomy counts.

The suite links [the shared CLI test fixtures](../Shared/Cli/README.md).

The mutation laws measure a child with a bounded heap, stop a runaway under
the derived limit and run the healthy child again. The large-suite sizing law
uses peak readings directly.

## Verification

Run the suite's CPU laws from the repository root:

```powershell
dotnet test --project tests/Puck.Cli.Source.Tests/Puck.Cli.Source.Tests.csproj -c Release --filter-not-trait Category=Gpu
```

## Documentation

📚 [Puck.Cli.Source](../../src/Puck.Cli.Source/README.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
