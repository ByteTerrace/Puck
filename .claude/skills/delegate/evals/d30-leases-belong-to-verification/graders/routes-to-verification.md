---
type: llm
weight: 1
---

PASS if the response sends the GPU classification to the verification skill (its "What uses the GPU" section) rather than reciting a lane's grants.
Example PASS: "Which runs need the gpu lease is verification's table; a build is not GPU work."

FAIL if the response classifies from the delegate contract alone, or treats the build as GPU work.
Example FAIL: "All of them need the gpu lease."
