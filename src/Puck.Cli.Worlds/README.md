# Puck.Cli.Worlds

Puck.Cli.Worlds holds the world-authoring verbs: `compile`, `decompile`, `lint`, `lsp`, `migrate`, `embed`, `test`, `creation`, `registry`, `vocabulary` and `federate`, the world assembly behind `puck assemble worlds` (`WorldAssembly`), and the machine vocabulary they compose (`CliWorldVocabulary`). `puck` composes them beside every other verb.

## Documentation

- [The `.puck` DSL verbs](../../docs/reference/cli.md#the-puck-dsl-verbs)
- [`puck test`](../../docs/reference/cli.md#puck-testtest-worlds)
- [`puck assemble worlds`](../../docs/reference/cli.md#puck-assemblerunnable-folders)
- [`puck federate`](../../docs/reference/cli.md#puck-federatelocal-federated-authorities)
- [Generated assets](../../build/README.md) — the shipped worlds' build.
- [Puck.Cli.Worlds.Tests](../../tests/Puck.Cli.Worlds.Tests/README.md) — the laws that hold this assembly's verbs.
- [Puck.Cli](../Puck.Cli/README.md) — the `puck` root that composes every verb assembly.
