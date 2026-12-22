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

[Limb products](limbs/Program.cs) time whole products of n words by `mulx` and by
`vpmadd52` in 256 and 512 bits, cutting and joining included ([times](limbs.txt)).
IFMA beats `mulx` from 8 words on. The times are of a Zen 4, which does 512 bits in
two halves, so they do not rank the two widths for processors that do them whole. All three are
rows or columns without Karatsuba's trick, which would help each of them for long numbers.
