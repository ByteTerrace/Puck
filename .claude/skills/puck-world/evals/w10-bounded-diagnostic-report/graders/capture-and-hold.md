---
type: llm
weight: 1
---

PASS if the response identifies the existing `WorldDiagnostics` capture and worker path and `TextCommandSession.HoldWhile` with `TextAnswerDeadline`, including the stdin fallback. Example PASS: "The report goes through `WorldDiagnostics`' capture and worker, and the console session holds with `TextCommandSession.HoldWhile` until the `TextAnswerDeadline`; stdin has the same fallback."

FAIL if it proposes a new timeout or worker mechanism instead of naming these.
