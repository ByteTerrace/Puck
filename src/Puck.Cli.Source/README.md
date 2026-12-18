# Puck.Cli.Source

Puck.Cli.Source holds the source and repository verbs: `search`, `scan`, `references`, `declarations`, `anatomy`, `architecture`, `mutate` and the `docs` family. They read the tree through Roslyn and the analyzers, never through the engine; `references` and `declarations` share one kind vocabulary (`AnalysisKinds`).

## Code questions

`references`, `anatomy` and `declarations` build a `CodeQuery` and print the `CodeAnswer` that `CodeQueries.AskAsync` gives. Any other caller asks the same way.

| Type | Responsibility |
|---|---|
| `CodeQueries` | The one entry point: ask the checkout's service, or answer here; what to read; refusing a path given for a name. |
| `CodeAnalysis` | Answering a question for the state the tree is in, and what to say when a name finds nothing (`NearbyNames`). |
| `ReferencesSearch`, `AnatomyIndex`, `DeclarationsSearch`, `TypeReach` | The three searches, each in a total order that depends on the state alone, and the shared carrier reachability (`TypeReach`) used by `NameSpelling` and `AnatomyScope`. |
| `CodeTree` | One state of the tree: double-listed so no two states mix, stat-validated outside the racy window on the same commit, and the state's name. |
| `ProjectFactsLoader`, `ProjectFactsSet` | Each project's compiler command line, what it was read from, which projects a change makes stale, and the kept file. |
| `CodeWorkspace`, `SourceGenerators` | The projects compiled from a state, moved to the next state by what changed, with generators compiled from the state's own sources. |
| `CodeService`, `CodeServiceClient`, `CodeServiceLifetime` | The process that keeps a workspace between questions, how it is found, and when it lets go and ends. Only the published tools image starts one. A library or test host can answer in process. |
| `PipeTrust` | Who may ask the service and who can build. On Windows a confined client must share its user and prove read access to the checkout's service record. |

Named anatomy follows the compiler's project graph from each declaring assembly
to its consumers. It measures the entire requested type family. For other types
it reads only possible callers, including target-typed constructions whose
parameters can supply state. The full report reads all types.

Generators run in dependency order. Projects ready together can run in
parallel. A consumer's key includes declarations from the current generated
sources of its dependencies, including constant values and attribute arguments.
If loading the projects already rules out a whole-solution answer, analysis skips
generation for that request. Scoped and explicitly partial questions still run
the generators they need. Only a complete snapshot compiles ahead between questions.

## Documentation

- [`puck analysis`](../../docs/reference/cli.md#puck-analysiswhat-keeps-code-questions-quick) says what an answer covers and how the process behaves.
- [`puck search`](../../docs/reference/cli.md#puck-searchcontent-search)
- [`puck mutate`](../../docs/reference/cli.md#puck-mutatesampled-mutation-testing) compiles every source edit into one mutant schema and runs each sampled edit against just the tests that reach it.
- [`puck references`](../../docs/reference/cli.md#puck-referencessemantic-symbol-queries) and [`puck declarations`](../../docs/reference/cli.md#puck-declarationsdeclaration-inventory)
- [`puck docs`](../../docs/reference/cli.md#puck-docsthe-documentation-family)
- [Puck.Cli.Source.Tests](../../tests/Puck.Cli.Source.Tests/README.md) — the laws that hold this assembly's verbs.
- [Puck.Cli](../Puck.Cli/README.md) — the `puck` root that composes every verb assembly.
