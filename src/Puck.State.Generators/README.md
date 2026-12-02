# Puck.State.Generators

Puck.State.Generators draws reproducible random values for a state arena. It
holds the generator engine (uniform, weighted, without-replacement,
low-discrepancy, and stratified draws including 2D `UniformPlane` and spread
dealer permutations), draw-site bookkeeping, seeded Penrose patches, and static
lookup tables.

## Documentation

- [Generators and draw sites](https://github.com/ByteTerrace/Puck/blob/main/docs/reference/state/generators.md) — sources, cursors, exhaustion, and seeding.
- [Reads and expressions](https://github.com/ByteTerrace/Puck/blob/main/docs/reference/state/expressions.md#tables) — static lookup tables.
- [State and rules overview](https://github.com/ByteTerrace/Puck/blob/main/docs/reference/state.md) — the model these draws write into.
- [Development and verification](https://github.com/ByteTerrace/Puck/blob/main/tests/Puck.State.Generators.Tests/README.md).
- [License](https://github.com/ByteTerrace/Puck/blob/main/LICENSE.md): Apache 2.0.
