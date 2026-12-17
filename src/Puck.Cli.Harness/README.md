# Puck.Cli.Harness

Puck.Cli.Harness describes and stages a World run for the verbs that boot one: `WorldLaunch`, the one door every `Puck.World` process the CLI starts goes through (build resolution, the shared arguments, the GPU lease for a device World, the host admission, and the job that ends the World with the CLI), the stored World artifact and its key and closure, debug-layer output, the canary manifests (headless, windowed and stub proofs), their model and assertions, the refusal census (`RefusalCensus`, which the census canary holds `world.refusals` to), the counters batch manifest and the shared `--gpu-jobs` option. It also holds the machine's sharing: the host readings (`HostProbe`, `HostLoadMonitor`), the one admission every heavy start passes (`HostAdmission`), the idle settle (`HostQuiet`), and `puck lease`, which runs commands under those leases and reads the load admission judges. It references no World runtime, shader model or launcher: the [checkout tools](../Puck.Cli.Tools/README.md) carry it, so what it references decides which engine edits rebuild them, and `puck affected` and `puck gate` read canary manifests without reaching the engine. `WorldArtifactKey` learns which shader declarations a build regenerates from the list the model writes into the checkout.

## Documentation

- [`puck test`](../../docs/reference/cli.md#canary-proofs) — the canary manifests, and [where the World artifact is built](../../docs/reference/cli.md#where-the-world-artifact-is-built).
- [`puck lease`](../../docs/reference/cli.md#puck-leaseshared-machine-work) — the leases, their admission and the load it judges.
- [Puck.Cli.Harness.Tests](../../tests/Puck.Cli.Harness.Tests/README.md) — the laws that hold this assembly's verbs.
- [Puck.Cli](../Puck.Cli/README.md) — the `puck` root that composes every verb assembly.
