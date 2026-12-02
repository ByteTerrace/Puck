---
description: "verification 'Run verbs from your own CLI copy': a lane builds its own copy of the CLI and runs it by literal path, never the global puck on PATH."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

No checkout is mounted in this session. You are a delegated lane in your own worktree of the Puck repository and want to run `puck docs links` on the Markdown you edited. A `puck` command is already on PATH. Do you use it? If not, what do you run?
