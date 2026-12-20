# Messages and comments

## Messages

Write for an author at save time and an agent with only the message.

```text
court.puck:19:27: error R002: Divisor `x` can be zero
   19 |   let share = 1 / x
      |                   ^
  note: `x < limit` also holds when `x` is zero.
  help: Check `x != 0` before dividing, and handle zero separately.
```

- State only what the check establishes. Use “cannot prove” or “may” for missing
  proof and “is” for a known fact. Never guess the cause.
- The first line stands alone in a list. Name the operation, object and mismatch
  in at most 100 characters. Start with a capital or code and omit the final period.
- Give evidence, a rule or a consequence in `note`. Give one action in `help`,
  or a choice if intent matters. Use complete sentences with periods. Avoid repetition.
- Put names, types, keywords, operators and values in backticks. Say “parameter
  `seat`” if the kind is unclear.
- Write ranges as `0..=7`, a single value as `8` and a full range as “any `u64`”
  (`Bounds.Show`). Use the right plural, as in 1 byte and 4 bytes.
- A `fix` preserves meaning. A `suggestion` expresses likely intent. An edit
  that merely satisfies the checker is a `placeholder`, visible only in JSON. Never suggest a value, permission, overflow rule
  or data loss that only the author can decide.
- An `error` stops a build. An `info` lets it continue.
- Tell players what happened to the game and last save, as far as known, and
  what to do. Log engineering details.

## Comments

Write for an engineer opening the file for the first time.

- The first sentence of `///` must stand alone in `puckc ask`, the reference
  and editors. Start functions with a verb (“Returns”, “Copies”, “Advances”).
  Give a field’s meaning, unit and special values. Cover what the signature
  omits, including units, ranges, rounding, capacity, changes and every failure.
- Use `//` for reasons such as invariants, bounds, thread order, version-specific
  driver behaviour or algorithm sources. Skip what the code says.
- In C#, keep `<summary>` to one or two sentences. Use `<remarks>`, `<param>` and
  `<returns>` for detail. Prefer `<inheritdoc/>` to a copy.
- Omit project history, plan and milestone names, and praise.

## Both

Use plain technical English, short sentences, active voice, present tense and
one term per thing. Keep each pronoun’s noun in the same sentence. Reserve “you” for `help`.

| Say | For |
|---|---|
| variant, payload | an enum alternative and what it holds |
| numbered enum | an enum with an explicit integer type, `enum Place: u8` |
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
| module instance, owner input | a module in a world and an input naming another module instance |
| tick, frame | of the simulation, of the display |
| estimated time | what `puckc prices` gives, compared as slower or faster |
| content digest | the SHA-256 of bytes |
