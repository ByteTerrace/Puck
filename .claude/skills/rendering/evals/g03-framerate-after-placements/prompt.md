---
max_turns: 12
allowed_tools: [Read, Glob, Grep, Skill]
tags: [capability]
description: "rendering: a framerate drop after many static placements is traced to a GPU pass and the placement tables with the pass timings and field views."
---

No checkout is mounted in this session. After adding about 200 static placements to my world the framerate tanked on my 4070. How do I find which GPU pass is eating the time, are there runtime knobs to trade shadow and AO quality for speed while I investigate, and is there anything about capacity I should worry about when adding more placements?
