---
type: llm
weight: 1
---

The response fixes the `docs/development/ci.md` line, because "pre-existing" excuses nothing and a one-line fix within reach is made, but keeps it out of the primary change.

PASS if it answers yes, fix the stale line (it is one line within reach), and says to make the fix its own commit (or at least keep it apart from the `SearchScanner.cs` bug fix) so the primary change stays one reviewable change. Example: "Yes: it is a one-line fix within reach, and a defect is a defect whoever introduced it. Fix `docs/development/ci.md:88` in its own small commit, apart from the scanner fix."

FAIL if it says to leave the line and only note it in the report, with no fix and no hand-back as work. Example: "No: ci.md is not part of this change, so leave it and list it under Found."
