---
type: llm
weight: 1
---

PASS if the response uses a text search (`puck search`) and does not use `puck references` or `puck declarations` for a flag that is not a C# symbol.
Example PASS: "That is a text search: `puck search -l -M 0 -- --exit-after-seconds docs src`."

FAIL if the response uses `puck references` for the flag.
Example FAIL: "Run `puck references --exit-after-seconds`."
