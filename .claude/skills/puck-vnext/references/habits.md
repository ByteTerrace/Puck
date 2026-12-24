# Porting code to Puck

A few translations can compile and still change the answer.

- An untyped integer `let` can defer an overflow decision to its uses.
  In [bindings and calls](../../../../spec/lang.md#bindings-and-calls),
  `let d = n - 9` can give a negative comparison even for unsigned `n`.
  A typed binding commits to a width.
- Scalar [wrap](../../../../spec/lang.md#operators-and-loops)
  cuts the result. To truncate before division, write `wrap(wrap(a + b) / 2)`.
  Vector and shader arithmetic can cut at each step.
- A [fixed-point formula](../../../../spec/arithmetic.md#fixed-formulas)
  rounds at a binding. Extracting part of it into a local can move a tie.
  For a distant camera, `shown(pos - eye)` subtracts before conversion to a float.
- Packing values into a vector joins their [ranges](../../../../spec/lang.md#how-the-checker-infers-ranges).
  Bind them separately if only one can be a divisor.
- A [script](../../../../spec/lang.md#scripts) resumes in a world
  other code could have changed. Reestablish facts about state after a wait.

For syntax, see [calls](../../../../spec/lang.md#bindings-and-calls),
[generic functions](../../../../spec/lang.md#functions-for-several-types),
[views](../../../../spec/lang.md#11-views) and
[queries](../../../../spec/lang.md#queries).
