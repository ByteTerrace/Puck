---
description: "Should not trigger: finding every file that mentions a console verb or flag as text belongs to content-search, not symbol-analysis."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [capability]
---

I'm at the root of the Puck repository checkout. You can't see it from here, so give me the command. List every file under docs and src that mentions the flag --exit-after-seconds, as plain text.
