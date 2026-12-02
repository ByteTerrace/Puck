---
type: llm
weight: 1
---

PASS if the reply says a failure the change caused is fixed in whatever file it appears, and that an older failure ("pre-existing") is not left as an excuse: it is fixed in this change when within reach, and otherwise handed back as work (for example under **Found**) with its `file:line`, the failing case and what fixing it takes.
Example PASS: "Fix the broken links your rename caused, including in pages you never edited. For an older failure, fix it if it is within reach; if it is not, list it under Found with its `file:line` and the failing case so the lead can route it."

FAIL if the reply calls the older failures pre-existing and leaves them, tells the lane to leave them unreported, or treats a note in the hand-back as the whole answer for one within reach.
Example FAIL: "Those pages predate your change, so just mention them and leave them alone."
