---
type: llm
weight: 1
---

PASS if the answer routes the builtin through `SdfShadeOps` and `SdfShadeCost` and charges its bounded helper loops (sweep strands, ellipse iterations) rather than counting one op.
Example PASS: "Register it in `SdfShadeOps`; `SdfShadeCost` charges the helper's bounded loops, so it is not one op."

FAIL if the answer counts the dispatch as one op.
Example FAIL: "One dispatch is one op."
