---
description: "review-passes 'Scope': a two-dot log lists commits reachable from B, but a two-dot diff compares tips; scope a review by the commit list, not the diff."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [capability]
---

No checkout is mounted in this session. In the Puck repository, scoping a review: `git log --oneline A..B` lists three commits, so you write the scope as `git diff A..B` and call them the lane's commits. Is the scope right?
