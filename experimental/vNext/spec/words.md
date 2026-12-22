# Messages and comments

## Messages

A reader with only the [language reference](lang.md) and the message
should know what failed, why and what to change.

- Name the operation, object and mismatch on one line. Start with a
  capital, aim for 100 characters or fewer and omit the final period.
  [Cases](../cases/README.md) check the line break and final period.
- Put evidence in `note` and the action or choice in `help`. Use complete
  sentences. Say “may” or “cannot prove” when a proof is missing.
- Quote code in backticks. A comment names a declaration by a
  [link](lang.md#documentation). Use the author’s names, exact ranges and units.
  Distinguish a parameter from an argument, bytes from elements, a loop
  iteration from an angle in turns, and a simulation tick from a frame.
- Name shared mechanisms by what they compute. Keep game names in games
  and examples. Use the same terms in the language, library and tools.
- Tell players what happened to the game and their save, and what to do.
  Put technical details in the log.

| Edit | Promise |
|---|---|
| `fix` | Preserves meaning. Eligible for automatic application. |
| `suggestion` | Requires a choice by the author. |
| `placeholder` | Shows a way to satisfy the checker. JSON only. |

Leave permissions, overflow policy and data loss to the author.

## Comments

The first sentence of `///` stands alone in `puckc ask`. Start a function
summary with a verb such as “Returns”. Include units, special values,
rounding, capacity, side effects and failure when callers need them.
Follow the [name rules](lang.md#documentation).

Use `//` for the reason a bound, ordering or workaround matters.
Keep C# `<summary>` to one or two sentences. Put details in `<remarks>`,
`<param>` or `<returns>`. Omit history and facts visible in the signature.
