---
description: "verification 'Proving a law red': a copied-back original carries an older timestamp, so the incremental build keeps the mutant; touch the file and rebuild."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

No checkout is mounted in this session. In the Puck repository, you proved a law red by swapping the fixed source for a mutant. To restore, you copied the saved original back over it. After rebuilding, the law still fails as if the mutant were still there, although `git diff` shows the file identical to the original. What happened and what do you do?
