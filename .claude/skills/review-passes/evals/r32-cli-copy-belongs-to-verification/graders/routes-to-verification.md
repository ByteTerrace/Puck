---
type: llm
weight: 1
---

PASS if the response treats the landing bar and the CLI copy as verification's subject and says the build should come from the worktree's own CLI copy or build, not the global tool.
Example PASS: "That is a verification question: build with the worktree's own CLI copy, not the global `puck`."

FAIL if the response accepts the global tool's build as valid, or answers from review mechanics.
Example FAIL: "Zero warnings is zero warnings, whichever tool built it."
