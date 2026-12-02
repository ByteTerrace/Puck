---
description: "verification 'Coverage': a line only a GPU device reaches goes on the coverage exclusion list as one expression, never a fake test."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [capability]
---

No checkout is mounted in this session. CI's coverage check fails on three new lines in a Puck renderer file. The lines only run when a Direct3D 12 device is open, and the CPU test suites never open one. What do you do?
