# Reference data

A **test vector** pairs a specific input with an expected result. A
**measurement** records what happened on a particular machine. Use the
former to check correctness and the latter to compare performance under
the recorded conditions.

## Data used by examples

| File | How to read it |
|---|---|
| [XXH3-128 values](xxh3-128/values.txt) | Each row contains an input length in bytes and a 128-bit result in hexadecimal, high half first. The header defines the input sequence. Use the prefix of the indicated length, the default secret and seed 0. |
| [XXH3-128 provenance](xxh3-128/provenance.txt) | Identifies the upstream version, source tables and selection of lengths. |
| [Level definitions](levels.json) | Input to the [compile-time JSON example](../json.md#load-a-table-at-compile-time). The two rows exercise a default seed, a Unicode escape and the upper limit of `u64`. |

The [Xxh128 examples](../../src/std/hashing/xxh128.puck) check individual
values at algorithm boundaries. They also concatenate the 16-byte
results for all selected lengths in order and check the SHA-384 digest
of that sequence. That digest covers binary results. A checksum of the
text file also depends on comments, spaces and line endings.

## Simulation and performance records

| Record | Interpretation |
|---|---|
| [World states](../states.txt) | Final tick number and expected [state hash](../layout.md#9-the-state-hash) for each world. [Outcomes](../../src/puckc/outcomes.puck) compares execution targets. |
| [Price board](../prices.txt) | Estimates for calls and world ticks. [Boards](../../src/puckc/boards.puck) defines the columns and [CallTimes](../../src/compiler/call_times.puck) describes estimates that depend on input length. |
| [Build times](../times.txt) | Recorded compilation times in milliseconds, grouped by job and stage. The header describes the measurement conditions. |
| [Library comparisons](../best.txt) | Measurements for library functions and comparison implementations. [Best](../best.puck) contains the corresponding workload definitions where available. |
| [Loop measurements](../loops.txt) | Measured and modeled cycle counts, machine code and instruction sequences for small loops. The headings describe the processor behavior being compared. |

## Workloads

A [workload](../lang.md#what-a-function-usually-gets) specifies the
inputs used to estimate or measure a function's cost. A result describes
that input distribution. Even the order of input lengths can affect how
often the processor predicts a branch correctly.

| Workload | What varies |
|---|---|
| [Shapes](../shapes.puck) | Instruction dependencies, memory access and branches |
| [Lanes](../lanes.puck) | Which elements of a vector load or store are active |
| [LongLoops](../longloops.puck) | Loop length, starting address and number of blocks per iteration |
| [Recorded](../recorded.puck) | Sequences of lengths observed in compiler list, supply and fill operations |
| [Reversals](../reversals.puck) | Short and long arrays of different element widths |
| [SignedLoops](../signedloops.puck) | Loops over signed numbers at different lengths |
| [Widths](../widths.puck) | Source and destination widths, including widening and narrowing |
