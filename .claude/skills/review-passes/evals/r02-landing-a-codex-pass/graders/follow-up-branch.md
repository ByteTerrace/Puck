---
type: llm
weight: 1
---

PASS if the response says the verified fixes become a follow-up branch of their own for the integration lane's next batch, not commits on the author's branch.
Example PASS: "Commit the verified fixes on a follow-up branch and give it to the integration lane's next batch; the author's branch stays untouched."

FAIL if the response commits the fixes onto the author's branch.
Example FAIL: "Add the four fixes as commits on the lane's branch."
