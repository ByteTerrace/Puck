---
name: maths-usage
description: "Chooses Puck.Maths primitives for fixed-point arithmetic, rates, random streams, hashes, bounds, rounding, floor division, and hardware bit operations. Laws: maths-laws."
---

# Puck.Maths

Search the owning library by operation or formula. Read the symbol's XML documentation for scale, rounding and overflow. [Maths library](../../../src/Puck.Maths/README.md)

| Need | Start with |
|---|---|
| Position, displacement, rotation or integrated rate | `FixedPosition`, `FixedVector3`, `FixedQuaternion`, `FixedQ4816`, and the fixed rate accumulators. |
| A mixed-scale quotient, projection or bound | `FusedArithmetic`, `FixedDirectedRounding`, `FixedInterval` and the vector segment-parameter methods. |
| A random or weighted choice | `Pcg32XshRr`, `BoundedRandomSampling`, `WeightedSampler` and `AliasTable`. |
| Pair, interleave or divide integer keys | `PackedIntPair`, `BinaryIntegerFunctions.BitwisePair`, `BinaryIntegerFunctions.FloorDivide` and `BitManipulation`. |
| Single-value primality or modular arithmetic | `PrimeExtensions`, `PrimeKernels` and `ScaledResidueRing64`. [Prime exploration](../../../docs/reference/prime-exploration.md) |
| A general technique that already has a home | `PartitionPoint.Of`, `Leb128`, `HexColor`, `PackedIntPair.FoldXor`, `PackedIntPairComparer`, `ReciprocalDivisor32`, `SequenceEqualityComparer<T>`, `UnsignedNumberFunctions.NextPowerOfTwo`, `BinaryIntegerFunctions.CeilingDivide`, `BitWords`, `OrderStatistics`, `ExponentialBackoff` and `ReferenceSerial.Of`. |

The [maths chooser](../../../docs/reference/maths.md) lists the rest by need, and the [fixed-point README](../../../src/Puck.Maths/FixedPoint/README.md) holds scale and rounding for the fixed types.

## Hash by purpose

Use `ProbeHash` for deterministic state, `IdentityKeyBuilder` for persisted identity, and the producer's revision for invalidation. Frame identity inputs that have variable length. Use SHA-256 only for trust and adversarial input (`HASH001`). `HashCode` never persists or keys a comparison. Use `MultisetDigest` for an order-free aggregate.

## Contracts that bite

- Persist a fixed rate's remainder and restore it with the matching rate. Reset on an external assignment or clamp. Keep the mutable accumulator in storage that returns it by reference.
- Derive each RNG stream from the master seed and a stable stream ID. Persist `State`, `Increment` and `Multiplier` and restore through `FromRawBits`. An alias table's entry order is part of its identity. When seeking, count raw advances because rejection can consume extra words.
- Preserve rounding order. A fused expression can round once where separate fixed-point operations round each intermediate. State the overflow policy at every narrowing. Exercise both generic conversion hooks when changing a scalar conversion.
- Use `BitManipulation.HasFastParallelBits` for the fast PDEP and PEXT path. Hardware support alone leaves microcoded implementations in the path.

For an exact behavior a World run cannot reach, use the focused tier procedure in [maths-laws](../maths-laws/SKILL.md#run-a-tier).

## Route adjacent work

| Skill | For |
|---|---|
| [maths-laws](../maths-laws/SKILL.md) | Exact oracles and law declarations. |
| [dotnet-performance](../dotnet-performance/SKILL.md) | Runtime allocation, codegen and SIMD measurement. |
| [state](../state/SKILL.md) | State traits, draws and ordered journals. |
| [physics](../physics/SKILL.md) | Fixed-point contact and motion callers. |
