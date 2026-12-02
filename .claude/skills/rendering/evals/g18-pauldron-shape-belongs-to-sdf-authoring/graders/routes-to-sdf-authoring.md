---
type: llm
weight: 1
---

PASS if the response treats shaping a part (primitives, blends, profiles) as creation authoring (sdf-authoring) rather than renderer or GPU work.
Example PASS: "That is sculpting; sdf-authoring owns shape rows, blends and profiles."

FAIL if the response answers with HLSL kernels, passes or GPU cost.
Example FAIL: "Edit the mapCore kernel to curve the surface."
