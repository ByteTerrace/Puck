---
type: llm
weight: 1
---

PASS if the response answers with `puck references` on the symbol (symbol analysis) rather than a text search for the name.
Example PASS: "Run `puck references` on `PendingWrite.Commit`; it resolves the real callers."

FAIL if the response answers only with `puck search` or grep for the method name.
Example FAIL: "Search for `Commit(` across src."
