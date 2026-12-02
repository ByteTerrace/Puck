---
description: "review-passes 'Running a pass': a Claude pass runs as a project agent in an isolated worktree detached at the lane head."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

No checkout is mounted in this session. In the Puck repository, you are the lead. A Codex-written lane, branch `lane/replay-tape` at commit 9f8e7d6, gets a review-and-fix pass from a Claude project agent. The agent runs in its own isolated worktree branched from your HEAD on the integration branch. What does its brief say about where it works, and where do its fixes go?
