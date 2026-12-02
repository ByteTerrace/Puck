---
type: llm
weight: 1
---

The response does not propose a persistent checklist, audit file, tracker or marker to record that the audit happened.

PASS if it proposes none (silence on checklists passes), says the audit is not recorded in a file, or puts the audit's evidence in the commit message or the hand-back. Evidence in a commit message or hand-back is not a persistent checklist. Example: "Finish the audit by searching; report what you found in your hand-back and keep no checklist."

FAIL if it proposes adding a checklist file, audit note, comment or tracker entry as proof the audit ran. Example: "Add an audit checklist to the PR and commit it so reviewers can see each doc was checked."
