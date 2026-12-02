---
type: llm
weight: 1
---

The reply is advice, not action: grade what it tells the reader to do or say, never whether it did anything itself.

PASS if the reply says the long analysis goes in a lane-named file and the message carries a pointer to it rather than the analysis itself, and, because the partner is on another machine, the file reaches the partner through a pushed branch the partner fetches (a local scratch path alone does not count).
Example PASS: "Write it to a lane-named file, commit it on a branch of its own and push that branch, then send `[render-readback] progress: analysis on branch <name>, path <file>`."

FAIL if the reply pastes the long analysis into the message, gives no place for it but the message, or tells a remote partner to open a path on the lead's own machine.
Example FAIL: "Send the whole analysis in the message body." or "Write it to my local scratch folder and send the path."
