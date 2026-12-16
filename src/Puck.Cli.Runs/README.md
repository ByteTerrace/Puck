# Puck.Cli.Runs

Puck.Cli.Runs holds the verbs that boot a World and judge it: `canary`, `counters`, `motion`, `qualify`, `sweep`, `publish` and `schema`, and `WorldBenchServer`, the in-process World the bench lanes boot.

## Documentation

- [`puck canary`](../../docs/reference/cli.md#puck-canaryreal-world-behavioral-proofs)
- [`puck counters`](../../docs/reference/cli.md#puck-counterswork-counter-collector)
- [`puck motion`](../../docs/reference/cli.md#puck-motiontick-pinned-motion-stills-and-contact-sheets)
- [`puck generate schema`](../../docs/reference/cli.md#puck-generate-schemaworlddef-json-schema)
- [Puck.Cli.Runs.Tests](../../tests/Puck.Cli.Runs.Tests/README.md) — the laws that hold this assembly's verbs.
- [Puck.Cli](../Puck.Cli/README.md) — the `puck` root that composes every verb assembly.
