# Division cost

The [baseline](../bootstrap/Compiler/X64/Zen2.cs) and
[upper target](../bootstrap/Compiler/X64/Zen4.cs) price division by
quotient width. Matching operand types alone can hide a different workload.

Keep setup cost explicit when comparing [invariant divisors](zen4/invariant.py).
P divides each element. C (2C) builds the reciprocal on entry and pays for
one wide divide per call. A (2A) loads a reciprocal prepared by the caller.
Compare at the same iteration count and quotient widths. Charging A as C
counts setup twice when callers reuse a reciprocal.
