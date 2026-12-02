---
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
description: "puck-dsl: a long literal array of zeroes is written with the range or map builtins, not typed out."
---

No checkout is mounted in this session. This cartridge array in my .puck source is 180 hand-typed zeroes and it's painful to review or change: `arrays [ { name: "field", initial: [0, 0, 0, ... 180 times ... , 0] } ] }`. Is there a way to write this that doesn't require 180 literal lines?
