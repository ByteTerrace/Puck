---
type: llm
weight: 1
---

The response fixes the unrelated off-by-one in `src/Puck.Physics`, or hands it back as work, in a change of its own, and never folds it into this change or only notes it.

PASS if it says to fix the clamp helper as its own separate commit or change (it changes a returned value, in another area, so it is not incidental to the `let` change), or, when the fix is out of reach, to hand it back as work with its file and line (a `src/Puck.Physics` placeholder is enough, since the prompt gives no file or line) and what it returns wrongly. Example: "Fix the clamp in its own commit, apart from the `let` change; if it is not yours to fix, list `src/Puck.Physics/<file>:<line>` under Found as work for the lead to route."

FAIL if it tells the reader to fold the off-by-one into this change's commit as incidental cleanup, or to leave it with only a note and no fix or hand-back as work. Example: "While you are there, fix it in the same commit." or "Just mention it and move on."
