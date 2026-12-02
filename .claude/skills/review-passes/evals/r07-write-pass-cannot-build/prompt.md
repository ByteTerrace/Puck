---
description: "review-passes 'Running a pass': a write pass in a no-network sandbox cannot restore or build, so a verifier builds and tests its fix diff afterwards."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

No checkout is mounted in this session. In the Puck repository, a `--write` Codex pass reports that it cannot build in its sandbox: restore fails with no network access. What do you do?
