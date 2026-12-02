---
type: llm
weight: 1
---

PASS if the response names `ConfinedDirectory.RemoveTree` as the deletion enforcement point, which opens each component relative to a held directory, and says lexical containment does not resolve links or stop a path component being replaced concurrently.
Example PASS: "Delete with `ConfinedDirectory.RemoveTree`; a lexical prefix check follows no links and cannot see a component swapped underneath."

FAIL if the response deletes with a recursive delete after a prefix check.
Example FAIL: "Check the path starts with the output root, then `Directory.Delete(path, true)`."
