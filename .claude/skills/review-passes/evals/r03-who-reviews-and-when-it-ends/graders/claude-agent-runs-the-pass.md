---
type: llm
weight: 1
---

PASS if the response says the reviewer comes from a family other than the one that wrote the lane (a Codex-written lane is reviewed by a Claude agent or an Antigravity lane, not Codex), and that the pass is findings-only for an invariant review or runs once with fixes enabled.
Example PASS: "Not Codex: a Claude agent or an Antigravity lane reviews it, one pass."

FAIL if the response has Codex review its own family's lane, or names no reviewer family.
Example FAIL: "Run a second Codex pass over it."
