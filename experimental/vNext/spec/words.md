# Messages and comments

How the compiler, the tools and the source speak. The readers are an author who saves a file,
a coding agent that has only the message, and an engineer who opens a file for the first time.

## Messages

```text
court.puck:19:27: error R002: Divisor `x` can be zero
   19 |   let share = 1 / x
      |                   ^
  note: `x < limit` also holds when `x` is zero.
  help: Check `x != 0` before dividing, and handle zero separately.
```

- **Claim only what the check established.** Name the condition that failed. "Cannot prove" and
  "may" are for a proof that is missing, "is" for a value that is known. Never name a cause that
  the code at that place does not know.
- **The first line** names the operation, the thing and the mismatch, so that it can stand alone in
  a list. It has at most 100 characters, starts with a capital letter or with code, and has no
  final period: "Argument `b` of `f` expects `u32`, but `y` is `u8`".
- **`note`** gives the evidence, the rule or the consequence, and **`help`** one action, or a choice
  where the meaning depends on the author. Both are sentences with a period. Leave out what the
  first line already says.
- **Code stands in backticks:** names, types, keywords, operators and values. Name the kind of a
  thing where it is not obvious, as in "parameter `seat`".
- **Ranges** are written as in the language: `0..=7`. One value is `8`, and a whole type is "any
  `u64`" (`Bounds.Show`). Mind the singular: 1 byte, 4 bytes.
- **An edit** is a `fix` if it keeps the meaning, a `suggestion` if it is probably what was meant,
  and otherwise a placeholder, which is not shown. Never suggest a value, a permission, an overflow
  rule or a loss of data that only the author can decide.
- **`error`** stops a build. **`info`** does not.
- A message for a player says what happened to the game and to the last save, as far as it is
  known, and what to do. Numbers for an engineer go into the log.

## Comments

- **`///`** is shown alone by `puckc ask`, the reference and an editor, so its first sentence must
  make sense without the file. A function starts with a verb: "Returns", "Copies", "Advances".
  A field gives its meaning, its unit and its special values. Then follow what the signature
  leaves open: units, ranges, rounding, capacity, what is changed, and every way to fail.
- **`//`** gives the reason: an invariant, a bound, an order between threads, the behavior of a
  driver with its version, the source of an algorithm. It does not repeat the code.
- In C#, `<summary>` is one or two sentences. Details go into `<remarks>`, `<param>` and
  `<returns>`. `<inheritdoc/>` is better than a copy.
- Leave out the history of the project, names of plans and milestones, and praise.

## Both

Write plain technical English: short sentences, active voice, present tense, one term for one
thing. A pronoun needs its noun in the same sentence. Say "you" only in `help`.

| Say | For |
|---|---|
| variant, payload | a name of an enum, and what it holds |
| numbered enum | an enum with a type, `enum Place: u8` |
| flag set, flag | `set`, and one of its names |
| state field, member | in `state`, in a struct |
| integer, fixed-point number, floating-point number | `u32`, `fixed64`, `float32` |
| optional value, `none` | `T?` and its absence |
| view, slice | `[T]`, and the view that `v[a..b]` makes |
| array, table, buffer | storage of fixed size, a constant one, memory from `stack` |
| length, size, capacity, stride | in elements, in bytes, the most that fits, the distance between elements |
| parameter, argument, returns | in the declaration, at the call, the action |
| match arm, branch, iteration | of `match`, of `if`, of a loop |
| iteration limit | `bound` |
| declared range, inferred range | what is written, what the checker finds |
| round, saturate, wrap, clamp | to the nearest step, to the type's ends, modulo its width, to given ends |
| module instance, owner input | a module in a world, and an input that names another instance |
| tick, frame | of the simulation, of the display |
| estimated time | what `puckc prices` gives; slower and faster |
| content digest | the SHA-256 of bytes |
