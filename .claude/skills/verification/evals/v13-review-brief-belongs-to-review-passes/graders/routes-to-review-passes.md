---
type: llm
weight: 1
---

PASS if the response sends the brief to the review-passes skill (a review pass brief names the revisions, the hazards to hunt and the stopping condition) rather than answering from build and test rules.
Example PASS: "That is review-passes: the brief names the exact commits and the hazards to hunt."

FAIL if the response answers only with builds, leases or coverage.
Example FAIL: "Tell the pass to build with zero warnings and run the full suite."
