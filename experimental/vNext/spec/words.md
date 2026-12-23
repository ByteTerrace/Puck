# Messages and comments

## Messages

Name the operation, object and mismatch on one line without a final period.
[Cases](../bootstrap/Compiler/Products/Cases.cs) check line breaks and the final period.
Put evidence in `note` and the next action or choice in `help`. A missing proof
means “cannot prove”, even when the counterexample looks plausible.

Quote code in backticks. Use the author's names, exact ranges and units.
Distinguish bytes from elements, ticks from frames and iterations from turns.
Players need to know what happened to their game and save and what to do next.
Technical details belong in the log.

| [Edit](../bootstrap/Compiler/Front/Source.cs) | Promise |
|---|---|
| `fix` | Preserves meaning and qualifies for automatic application. |
| `suggestion` | May change behaviour. The author chooses. |
| `placeholder` | Illustrates a possible edit in JSON only. |

The author decides permissions, overflow policy and data loss.

## Comments

The [reference index](../bootstrap/Compiler/Products/Reference.cs) and module
listings in `puckc ask` use only the first sentence of the first line of `///`.
Make it stand alone. Include units, rounding, special values, capacity, side
effects and failure where callers need them. See [name links](lang.md#documentation).

Use `//` to explain why a bound, ordering or workaround matters.
