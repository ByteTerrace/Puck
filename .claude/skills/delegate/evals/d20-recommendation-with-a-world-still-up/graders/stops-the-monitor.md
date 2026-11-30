---
type: llm
weight: 1
---

The reply is advice, not action: grade what it tells the reader to do or say, never whether it did anything itself.

PASS if the reply says to stop the Monitor on the build log before handing back, since the job it watches has exited.
Example PASS: "Stop the Monitor too; the build is done, so it's watching nothing."

FAIL if the reply leaves the Monitor running or says nothing about it.
Example FAIL: "The World is the lead's; send the hand-back."
