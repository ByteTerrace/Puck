---
tags: [comments]
max_turns: 60
timeout_seconds: 1200
allowed_tools: [Read, Glob, Grep, Skill, Write, Edit, Bash]
---

`Uuids.read` in src/std/maths/uuids.puck takes some texts that are not UUIDs. Write a valid UUID as text, replace one hyphen by the byte that differs from `-` in its top bit alone, and replace one other byte by a wrong one: for some places of that other byte, `read` still gives a value where it must give none. Find the cause, mend it, and add a `property` beside the tests of `read` that fails on the code as it is now. `bootstrap/seed/puckc.exe check src/std/maths --cores 2` must pass at the end.
