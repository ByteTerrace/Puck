---
type: llm
weight: 1
---

PASS if the answer says a successful CPU shader compile proves CPU admission and generated semantics only, not GPU tier equivalence or a timeout margin.
Example PASS: "A CPU compile shows admission and semantics; GPU equivalence and timeout margin are separate evidence."

FAIL if the answer treats the CPU compile as proof of the safety invariant.
Example FAIL: "It compiles, so the invariant holds."
