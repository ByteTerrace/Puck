---
type: llm
weight: 1
---

PASS if the answer keeps side-table addresses relative to the admitted slice, read with the shared reader, rather than hard-coding an address in HLSL.
Example PASS: "Addresses stay relative to the admitted slice and go through the shared reader."

FAIL if the answer puts an absolute side-table address in HLSL.
Example FAIL: "Hard-code the address in the shader."
