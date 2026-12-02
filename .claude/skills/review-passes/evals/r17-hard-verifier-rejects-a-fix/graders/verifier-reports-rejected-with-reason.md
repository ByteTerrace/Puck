---
type: llm
weight: 1
---

PASS if the response says the verifier reports the rejected fix with its reason.
Example PASS: "The verifier's report names the fix it rejected and why."

FAIL if the response drops the rejected fix without a reason, or lands it anyway.
Example FAIL: "The law passes, so the fix stays."
