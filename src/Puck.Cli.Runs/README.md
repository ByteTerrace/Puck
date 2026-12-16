# Puck.Cli.Runs

Puck.Cli.Runs holds the verbs that boot a World and judge it: `canary`, `motion`, `qualify`, `sweep`, `publish` and `schema`; `WorldBenchServer`, the in-process World the bench lanes boot; and `CountersReading`, the counters reading `bench counters` and `qualify` take.

## Documentation

- [`puck canary`](../../docs/reference/cli.md#puck-canaryreal-world-behavioral-proofs)
- [`puck motion`](../../docs/reference/cli.md#puck-motiontick-pinned-motion-stills-and-contact-sheets)
- [`puck generate schema`](../../docs/reference/cli.md#puck-generate-schemaworlddef-json-schema)
- [Puck.Cli.Runs.Tests](../../tests/Puck.Cli.Runs.Tests/README.md) — the laws that hold this assembly's verbs.
- [Puck.Cli](../Puck.Cli/README.md) — the `puck` root that composes every verb assembly.
