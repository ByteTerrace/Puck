# Zen 4 timing

Use dependency chains for latency and independent operations for throughput.
Keep operand width, memory operands, and the dependent input fixed when
comparing EVEX forms. [Pipe probes](pipes.py) ([times](pipes.txt)) test which
instructions contend for the same units, and [row probes](probe.py) ([times](zen4.txt))
compare single costs with the price model.

The Python scripts need a module `clock` that counts the cycles of the processor on
Linux. It is not in this repository, so they show what was timed and do not run from it.

Queue placement can change that pairing even
when the individual instruction costs agree. Keep this distinction when
comparing the [upper target](../../src/compiler/cores.puck) with
[baseline prices](../../spec/budget.md).

Limb products time full products of n words using `mulx`
and `vpmadd52` in 256 and 512 bits, including splitting and rejoining
([times](limbs.txt)), checked against `BigInteger`. Those measurements were
taken on a busy Zen 4 PC that splits 512-bit operations into two halves, so
remeasure them on a quiet machine before deciding anything. All three use
rows or columns without Karatsuba.

## Division

The [baseline](../../src/compiler/cores.puck) and
[upper target](../../src/compiler/cores.puck) price division by
quotient width. Keep setup cost explicit when comparing
[invariant divisors](invariant.py) ([times](invariant-zen4.txt)): `P` divides
each element, `C` builds the reciprocal on entry with one wide divide, and
`A` loads a reciprocal prepared by the caller. Compare at the same iteration
count and quotient width. [Known divisors](divide.py) have [times](divide.txt) too.

## 512 bits

ISA 2 has all of this, and ISA 1 keeps 32-byte vectors and 16 registers:

- [PIR](../../spec/pir.md) has vectors of 64 bytes and masks, a truth value for each lane. The
  language itself has `u64x4` and no wider vector.
- [Instructions](../../src/compiler/instructions.puck) encodes the forms of 64 bytes and vector registers 16 to 31, and
  [Registers](../../src/compiler/registers.puck) gives those and the masks to values.
- [Abreast](../../src/compiler/abreast.puck) makes loops of up to 64 lanes, and does what is left of the turns under a
  mask.
- [Cores](../../src/compiler/cores.puck) has the costs. Its core for ISA 2 is a Zen 4, which splits an operation on 64
  bytes into two halves. No processor that does them whole was measured.

[Cpu](../../src/std/cpu.puck) takes ISA 2 only where the system saves masks and full wide
registers (XCR0 bits 5, 6 and 7). [Every call may change them](../../spec/abi.md).
