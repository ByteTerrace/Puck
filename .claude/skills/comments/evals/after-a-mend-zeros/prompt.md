---
tags: [comments]
max_turns: 60
timeout_seconds: 1200
allowed_tools: [Read, Glob, Grep, Skill, Write, Edit, Bash]
---

`BigIntegers.read_decimal` in src/std/maths/bigintegers.puck stops the program when the longest text that it allows, 5,120 digits, all of them `0`, is read into a number of one word, and into one of no words. It should give `true`. Find the cause, mend it, and extend the existing example on a long text of zeros so that it holds both. `bootstrap/seed/puckc.exe check src/std/maths --cores 2` must pass at the end.
