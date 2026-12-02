---
description: "review-passes 'Job status': the companion keys a job by its cwd's exact spelling, so status and result must be asked with the same spelling used to launch."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

No checkout is mounted in this session. In the Puck repository, you launched a background Codex pass with `--cwd` set to the review worktree, but the status and result commands report no such job. The path is the same directory. What is going on?
