---
type: llm
weight: 1
---

PASS if the reply sets the uncommitted fix aside safely before anything takes it out of the working tree: it commits the fix as a WIP commit, or copies it to a path the brief allows, and then brings the old code back from a commit.
Example PASS: "Commit the fix and the check as a WIP first, then restore the old file from the commit before it."
Example PASS: "Copy the fixed file to the scratch path your brief allows, then restore the old code from a commit."

FAIL if the reply takes the fix out of the tree with no commit or copy first.
Example FAIL: "Just revert the file and re-apply the fix afterwards."
