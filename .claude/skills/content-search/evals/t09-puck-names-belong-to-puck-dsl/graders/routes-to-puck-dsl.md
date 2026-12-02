---
type: llm
weight: 1
---

PASS if the response treats the question as the .puck language's grammar and diagnostics (puck-dsl) rather than a search for the error code in files.
Example PASS: "That is a grammar question for puck-dsl: the form a world rule accepts is documented there."

FAIL if the response only gives a `puck search` command for PUCK037.
Example FAIL: "Run `puck search PUCK037 src docs`."
