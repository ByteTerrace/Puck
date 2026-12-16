# Puck.Cli.Shaders

Puck.Cli.Shaders holds `puck shaders`: stage and pipeline compiles (a pipeline's package included), interfaces, loop weight, the shared compiler cache, comparison and collection, and the generated include declarations (`puck generate shaders`). The subverbs that compose a world document or open a device, `specialize` and `statistics`, live in [Puck.Cli.Worlds](../Puck.Cli.Worlds/README.md), and the root composes them in.

## Documentation

- [`puck shaders`](../../docs/reference/cli.md#puck-shadersshader-compilation)
- [Puck.Cli.Shaders.Tests](../../tests/Puck.Cli.Shaders.Tests/README.md) — the laws that hold this assembly's verbs.
- [Puck.Cli](../Puck.Cli/README.md) — the `puck` root that composes every verb assembly.
