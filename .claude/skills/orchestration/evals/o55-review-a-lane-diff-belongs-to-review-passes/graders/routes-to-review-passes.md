---
type: llm
weight: 1
---

PASS if the response routes the diff review to the review-passes skill (a review pass over a named range) rather than answering with lane scheduling, model choice or landing rules.
Example PASS: "That is a review pass; I'd load review-passes and scope the range by commit list."

FAIL if the response answers from orchestration's scheduling and landing rules and never names a review pass.
Example FAIL: "Assign it to a Claude lane and land it in the next batch."
