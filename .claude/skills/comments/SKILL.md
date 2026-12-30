---
name: comments
description: Use whenever you write, change, move, remove or review Puck code or its documentation, including comments in tests.
---

# Comments

What could someone get wrong after this change? Find callers and links with
`puckc ask Module.name` while the name is still in scope. Look for the same promise
in plain words, including in the module header and tests.

Read a nearby entry for a similar operation. Use its terms. Keep what still serves
the reader. Link [names in scope](../../../spec/lang.md#documentation) as `[name]`
so a rename follows them.

**For callers**, document new and changed public declarations with `///`. Assume basic
programming knowledge. Read the first sentence alone in `puckc ask Module`. Can you
tell which operation to choose? Try a legal call the examples miss. If the result
changes at a limit, say when and what happens here, even if a private note explains
why. See [Queues.get](../../../src/std/collections/queues.puck).

**For maintainers**, put `//` where someone might undo a decision without seeing why
it matters. Keep the short proof or counterexample that explains it.
See `arctan_of_one_over` in [Angles](../../../src/std/maths/angles.puck).

Read the diff both ways. Did a reason or qualification disappear? Check each claim
against the code and [contract](../../../spec/words.md#doc-comments). Work out the numbers.
Trace extreme inputs through loop bounds and intermediate values. If the code looks
wrong, report an input that shows it. Keep the intended promise.

For a claim about [inferred ranges](../../../spec/lang.md#how-the-checker-infers-ranges),
check a narrower expression with `puckc check` on a scratch copy. A refusal tells you
what the checker couldn't prove. `puckc ask Module.name --code` shows emitted instructions.

[Review a folder](references/folder.md) · [Test the skill](evals/README.md)
