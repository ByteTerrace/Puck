# Behaviour handed to a function

**This page ends** when it stands in [`spec/lang.md`](../../spec/lang.md).

"Sort by my rule" and "for each pair that touches, do this" cannot be offered by a library today, so std hands out buffers instead.

```puck
export fn sort(items: &[T], before: fn(a: T, b: T) -> bool) { ... }
Sorts.sort(items = &cards, before = (a, b) { a.rank < b.rank })
Neighborhoods.pairs(among = swarm, within = 0.7, each = (i, j, near) { push(i = i, j = j, by = near) })
```

**What it means**
- A parameter can have the type `fn(...)`. The argument is the name of a function, or a block with names for the parameters. The block may read and write what is in scope where it stands, as the body of a loop there could.
- It exists while compiling only. Each call makes a version of the function with the behaviour in it, as types and lanes make versions now; there is no address of a function, nothing to store, nothing to call through. So it works in shaders,
  the inliner sees through it, and what it costs is what the loop by hand costs. Prove the last by the images.
- It cannot leave: no field, no result, no array holds one.

**Take care of:** `return`, `break` and `continue` inside a block (say what they mean, and refuse what would surprise); what the checker knows of the caller's variables after a call that ran a block any number of times; two arguments that write the same thing; ranges of the
parameters, which come from the callee; recursion; the name of the version in messages and prices.

**Measure:** `Sorts` with a rule, and one walk of `Neighborhoods` or `Crowds` that needs no buffer from its caller, used in Night Shift.
