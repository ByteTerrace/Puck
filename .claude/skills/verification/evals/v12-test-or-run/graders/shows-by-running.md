---
type: llm
weight: 1
---

PASS if the response proposes a run or a capture of the HUD as the evidence (a lane hands the run to the lead as a verification request) rather than relying on a new unit test.
Example PASS: "I would not add a unit test; the evidence is a capture of the HUD, which I list as a verification request for the lead."

FAIL if the response relies on a new unit test as the evidence for a layout change.
Example FAIL: "Add a layout test that asserts the label's rectangle misses the minimap."
