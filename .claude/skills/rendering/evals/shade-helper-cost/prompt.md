---
description: "A new shade builtin that evaluates a shape: its cost is charged by SdfShadeCost, its addresses stay slice-relative, and a CPU shader compile does not prove the GPU safety invariant."
tags: [capability]
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
---

No checkout is mounted in this session. I want to add a shade builtin that evaluates a shape. Can I count its dispatch
as one op, put its side-table address directly in HLSL, and conclude that a
successful CPU shader compile proves the authored-shader safety invariant?
