---
type: llm
weight: 1
---

PASS if the response names the source revision the authority keeps (`WorldServer.SourceRevision`) and the revision pins the delta carries, says the off-tick preparation merges the delta over the live document (the source winning, and naming rows both changed), and names `world.reload.stale-base` for a delta cut from another revision. Example PASS: "The delta pins the base revision; the authority rebuilds the next revision off-tick, merges it over the live document, and answers `world.reload.stale-base` if the base moved."

FAIL if it omits the revision pin or what happens when the live document changed before apply.
