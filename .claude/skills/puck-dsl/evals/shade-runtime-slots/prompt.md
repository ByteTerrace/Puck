---
tags: [capability]
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
description: "puck-dsl shade templates: a per-frame seed is a runtime slot, a loop bound is folded into the program, and equivalent spellings must cost the same."
---

No checkout is mounted in this session. My shade template takes seed, color and octaves. I change the seed every frame,
and octaves is the bound of a for loop. Should all three be folded into the
program? How do I express this and check that equivalent spellings stay cheap?
