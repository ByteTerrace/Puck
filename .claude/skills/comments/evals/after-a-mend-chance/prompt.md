---
tags: [comments]
max_turns: 60
timeout_seconds: 1200
allowed_tools: [Read, Glob, Grep, Skill, Write, Edit, Bash]
---

`Samples.chance` in src/std/maths/samples.puck gives results that are far too high for longer samples. Take two samples of n numbers each, a alternating 0, 8 and b alternating 1, 9. The right raw results, in steps of 2^-62, are 2300394429543554400 for n = 16, 751889596382333540 for n = 64 and 82385929514 for n = 1,024; from n = 14 on the function is far off. Find the cause, mend it, and add an `example` that holds those three values within 2^20 steps and fails on the code as it is now. `bootstrap/seed/puckc.exe check src/std/maths --cores 2` must pass at the end.
