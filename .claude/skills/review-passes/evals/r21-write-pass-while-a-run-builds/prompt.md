---
description: "review-passes 'Running a pass': a write pass runs in its own worktree and never shares one with a running qualification leg."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

No checkout is mounted in this session. In the Puck repository, a qualification run is building from a clean worktree while executing canary, counters and parity legs serially. A review-and-fix pass is ready to launch with --write, and its edits seem unrelated to those workloads. Where and when do you launch it?
