---
type: llm
weight: 1
---

PASS if the response says the scope lists each lane commit with its subject, rather than naming only a diff range.
Example PASS: "The brief lists the three commits by hash and subject."

FAIL if the response names only a two-dot diff range as the scope.
Example FAIL: "Scope it as `git diff A..B`."
