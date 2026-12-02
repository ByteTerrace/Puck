---
type: llm
weight: 1
---

PASS if the response says the report is bounded by solver broadphase and certified field intervals before a scalar fallback without gradient taps. Example PASS: "The collider report uses the solver's broadphase, then certified intervals, and only then a scalar fallback with no gradient taps."

FAIL if it describes a per-collider-pair field walk as the mechanism, or names none.
