---
type: llm
weight: 1
---

PASS if the response names `AtomicFile` staging (`StageAllText` or `StageAllBytes`) and `PendingWrite` for publishing a batch, with a failed batch disposing its pending writes.
Example PASS: "Stage with `AtomicFile.StageAllText`, then `PendingWrite.Commit` each; disposing the pending writes discards a failed batch."

FAIL if the response writes temporary files by hand or invents a staging helper.
Example FAIL: "Write each file to a `.tmp` name and rename them in a loop."
