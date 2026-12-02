---
description: "review-passes 'Job status': a review worktree can be held by the app-server broker after its job ends; query by the same spelling, stop the broker, then remove."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

No checkout is mounted in this session. In the Puck repository, you try to remove a review worktree after a Codex job finished, and the removal fails because the directory is in use. No job is listed. What do you do?
