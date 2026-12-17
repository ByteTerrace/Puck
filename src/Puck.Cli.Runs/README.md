# Puck.Cli.Runs

Puck.Cli.Runs holds the verbs that boot a World and judge it: `test` (test worlds, canary proofs and disclosure fixtures under one scheduler), `motion`, `soak`, `sweep` and `schema`; `WorldOffscreenLeg`, the one-World-per-backend leg `bench counters` and `soak` run; `WorldBenchServer`, the in-process World the bench lanes boot; and `CountersReading`, the counters reading `bench counters` and `soak` take.

## Documentation

- [`puck test`](../../docs/reference/cli.md#puck-testproofs-on-the-real-world)
- [`puck motion`](../../docs/reference/cli.md#puck-motiontick-pinned-motion-stills-and-contact-sheets)
- [`puck soak`](../../docs/reference/cli.md#puck-soakpackage-soak)
- [`puck generate schema`](../../docs/reference/cli.md#puck-generate-schemaworlddef-json-schema)
- [Puck.Cli.Runs.Tests](../../tests/Puck.Cli.Runs.Tests/README.md) — the laws that hold this assembly's verbs.
- [Puck.Cli](../Puck.Cli/README.md) — the `puck` root that composes every verb assembly.
