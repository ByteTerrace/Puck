# Messages and comments

## Messages

Write for the person who can act on the message. A programmer needs to
know which expression failed and why. A player needs to know what
happened to the game and the save, and what to do next. Keep technical
details for the player in the log.

### Compiler diagnostics

Name the operation, object and mismatch on one line without a final period.
[Cases](../src/puckc/cases.puck) check line breaks and the final period.
Put supporting evidence in `note` and the next action or choice in
`help`. When the checker lacks a proof, say “cannot prove”. A plausible
counterexample alone doesn't establish that a failure will occur.

For example, a diagnostic for an array access could use these three parts.

| Part | Illustrative text |
|---|---|
| Problem | Cannot prove that `i` is a valid index for `players` |
| `note` | `players` has 4 elements and `i` can range from 0 through 4 |
| `help` | Check that `i` is less than 4 before indexing `players` |

Quote code in backticks. Use the author's names, exact ranges and units.
Distinguish bytes from elements, ticks from frames and iterations from turns.

### Classify an edit

The category determines whether the compiler can
[apply an edit automatically](lang.md#diagnostics) or the author has to
decide.

| [Edit](../src/compiler/said.puck) | Promise |
|---|---|
| `fix` | Preserves meaning and qualifies for automatic application. |
| `suggestion` | May change behavior. The author chooses whether to apply it. |
| `placeholder` | Illustrates a possible edit in JSON only. |

Leave decisions about permissions, overflow policy and data loss to the
author. For example, saturating an overflowing counter changes the values
the program can produce. A successful check alone cannot establish that
the author wants that behavior.

## Comments

The reference index and module
listings in `puckc ask` use only the first sentence of the first line of `///`.
Make the opening sentence useful on its own. For example, “Returns the
elapsed time in milliseconds, rounded down” gives a caller both the unit
and rounding rule. Describe special values, capacity limits, side effects
and failure conditions when they affect how to call the function. See
[name links](lang.md#documentation) for references to declarations.

Use `//` for implementation details. Explain why a bound, ordering
constraint or workaround matters, especially when changing it could
break a caller's assumptions.
