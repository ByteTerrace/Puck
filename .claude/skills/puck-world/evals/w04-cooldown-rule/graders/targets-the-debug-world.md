---
type: llm
weight: 1
---

The response puts the rule in the debug world package (`worlds/debug/`: the place that uses it, a lab under `worlds/debug/labs/` or a gallery root) or in a scratch `.puck` world, never in a quarantined world under `experimental/`, and it does not boot, validate or test `worlds/debug/debug.puck` or a world based on it to prove the rule.
