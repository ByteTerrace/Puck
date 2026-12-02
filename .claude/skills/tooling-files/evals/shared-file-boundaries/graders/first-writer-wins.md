---
type: llm
weight: 1
---

PASS if the response initializes the stamp with `PendingWrite.Commit(overwrite: false)` so a concurrent winner is preserved.
Example PASS: "Commit with `overwrite: false`; if another writer published first, its stamp stays."

FAIL if the response checks whether the file exists and then overwrites it.
Example FAIL: "If the stamp is missing, write it."
