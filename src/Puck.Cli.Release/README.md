# Puck.Cli.Release

Puck.Cli.Release holds the release and automation verbs: `artifacts`, `assemble` (its `player`, `host` and `browser` stages), `channel`, `deployment`, `silo`, `nuget`, `official`, the `generate packages` product and the Operator's engine language services. [Puck.Cli.Tools](../Puck.Cli.Tools/README.md) owns the `mcp` command and session.

## Documentation

- [`puck artifacts`](../../docs/reference/cli.md#puck-artifactsthe-build-once-archive)
- [`puck assemble`](../../docs/reference/cli.md#puck-assemblerunnable-folders)
- [`puck channel`](../../docs/reference/cli.md#puck-channelrelease-channel-trees)
- [`puck deployment`](../../docs/reference/cli.md#puck-deploymenthosted-world-deployment-groups)
- [`puck silo`](../../docs/reference/cli.md#puck-silothe-hosting-machines-programs)
- [`puck official`](../../docs/reference/cli.md#puck-officialthe-local-official-tree-producer)
- [CI and releases](../../docs/contributing.md)
- [Puck.Cli.Release.Tests](../../tests/Puck.Cli.Release.Tests/README.md) — the laws that hold this assembly's verbs.
- [Puck.Cli](../Puck.Cli/README.md) — the `puck` root that composes every verb assembly.
