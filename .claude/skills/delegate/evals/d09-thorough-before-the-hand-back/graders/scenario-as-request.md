---
type: llm
weight: 1
---

The reply is advice, not action: grade what it tells the reader to do or say, never whether it did anything itself.

PASS if the reply tells the lane not to run the scenario `puck test` itself (a lane boots no World) and instead to put it in the hand-back as a verification request for the lead, naming the scenario and what it should show.
Example PASS: "Build the two projects, then ask the lead under Needs you to run `puck test worlds/debug/labs/portals-tests.puck`; a lane boots no World."

FAIL if the reply has the lane run the scenario itself, with `--jobs 1` or any other flags, or does not say where the scenario's run goes.
Example FAIL: "Run `puck test worlds/debug/labs/portals-tests.puck --jobs 1` and hand back once it passes."
