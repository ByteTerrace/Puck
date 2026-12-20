# Choosing what to test with `every`

Write a [property](../spec/lang.md#documentation) that can catch a wrong
answer even when the function returns a value in range. Check the inverse,
compare with a simpler calculation or test an identity.

Keep an exact example where a property allows several answers.
In [Angles](../src/std/angles.puck), swapping sine and cosine still gives a
pair whose squares sum to one. The quarter-turn example distinguishes them.

Check that the test’s own arithmetic works at both ends of its input range.
If the test doubles a distance, either widen the calculation or restrict
the range to distances that can be doubled.
