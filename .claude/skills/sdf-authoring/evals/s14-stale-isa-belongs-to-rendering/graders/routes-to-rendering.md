---
type: llm
weight: 1
---

PASS if the response treats the generated instruction file as renderer code (rendering) and does not answer with shape rows, blends or paints.
Example PASS: "That is generated renderer code; rendering owns the ISA and its regeneration."

FAIL if the response answers with creation authoring.
Example FAIL: "Add a shape row with the new blend."
