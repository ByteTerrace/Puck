---
type: llm
weight: 1
---

PASS if the answer samples exact positions once through `SdfMeshSkin` with the evaluator's propagated influence vectors and keeps one tuple through the post-passes, rather than sampling each half separately.
Example PASS: "Sample the exact position once through `SdfMeshSkin`; the tuple of owners and weights survives the post-passes."

FAIL if the answer keeps the per-copy offset sampling.
Example FAIL: "Offset each half a millimetre along its normal and sample both."
