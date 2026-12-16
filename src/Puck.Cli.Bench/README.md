# Puck.Cli.Bench

Puck.Cli.Bench holds `puck bench`, the one verb that measures what time or work costs: the Puck.Maths and State kernel benchmarks (`kernels`), the server tick (`world`), World startup (`startup`), the edit loops (`loops`), routes and tours (`route`, with `serve` and `fold`), a still World's work (`idle`), the backends' work counts (`counters`), the irradiance trace scene (`scene`), the rule and cartridge calibrations (`calibrate`), and the one comparison of two reports' counts (`compare`). Every lane that times a World build declares its `MeasuredLane`, the contract `puck measure` runs it by.

## Documentation

- [`puck bench`](../../docs/reference/cli.md#puck-benchwhat-time-or-work-costs)
- [Puck.Cli.Bench.Tests](../../tests/Puck.Cli.Bench.Tests/README.md) — the laws that hold this assembly's verbs.
- [Puck.Cli](../Puck.Cli/README.md) — the `puck` root that composes every verb assembly.
