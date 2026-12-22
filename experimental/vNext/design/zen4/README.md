# Zen 4 timing

Use dependency chains for latency and independent operations for throughput.
Keep operand width, memory operands and the dependent input fixed when
comparing [EVEX forms](evex/Program.cs). [Pipe probes](pipes.py) test which
instructions contend for the same units.

[The model law](../../bootstrap/Laws/ModelLaws.cs) prints the single `add`
beside `mulx` for information. Queue placement can change that pairing even
when the individual instruction costs agree. Keep this distinction when
comparing the [upper target](../../bootstrap/Compiler/X64/Zen4.cs) with
[baseline prices](../../spec/budget.md).
