---
description: "review-passes 'Scope': a review range is the lane's own commits from a merge base, never a two-dot diff against a moving integration branch."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

No checkout is mounted in this session. In the Puck repository, a brief's scope reads `git diff integration..lane` with the branch names. The integration branch has moved since the lane started. Is that the right scope?
