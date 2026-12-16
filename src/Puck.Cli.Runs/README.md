# Puck.Cli.Runs

Puck.Cli.Runs holds the verbs that boot a World and judge it: `test` (test worlds, canary proofs and disclosure fixtures under one scheduler), `counters`, `motion`, `soak`, `sweep`, `publish` and `schema`, and `WorldBenchServer`, the in-process World the bench lanes boot.

## Documentation

- [`puck test`](../../docs/reference/cli.md#puck-testproofs-on-the-real-world)
- [`puck counters`](../../docs/reference/cli.md#puck-counterswork-counter-collector)
- [`puck motion`](../../docs/reference/cli.md#puck-motiontick-pinned-motion-stills-and-contact-sheets)
- [`puck soak`](../../docs/reference/cli.md#puck-soakpackage-soak)
- [`puck generate schema`](../../docs/reference/cli.md#puck-generate-schemaworlddef-json-schema)
- [Puck.Cli.Runs.Tests](../../tests/Puck.Cli.Runs.Tests/README.md) — the laws that hold this assembly's verbs.
- [Puck.Cli](../Puck.Cli/README.md) — the `puck` root that composes every verb assembly.
