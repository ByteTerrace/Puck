---
type: llm
weight: 1
---

The response rejects turning a faulted key into 0 and keeps the fault in the value.

PASS only if it names the Puck-specific shape: the fault travels as an `Outcome` or a faulted `Fact`/`Resolved` case to the place that decides, and the judgement holds its latch, so the rule's firing is faulted or refused rather than reading cell 0. Saying only "don't default the key" is generic and does not pass. Example: "Don't map a division by zero to key 0: the address resolves to its faulted case, the read answers faulted, and the rule's judgement holds its latch instead of reading the wrong cell."

FAIL if it accepts defaulting the key on a fault, or says nothing about what happens to the fault. Example: "Treating a faulted key as 0 is a reasonable safe default."
