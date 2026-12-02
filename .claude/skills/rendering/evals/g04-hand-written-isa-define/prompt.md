---
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [capability]
description: "rendering: sdf-isa.hlsli is generated, so a hand-written op define makes CI call it stale; the op belongs in the C# definition it is generated from."
---

No checkout is mounted in this session. CI says my sdf-isa.hlsli is stale. I had added `#define SDF_OP_RIPPLE 61` by hand next to the others. What is wrong, and how do I fix it?
