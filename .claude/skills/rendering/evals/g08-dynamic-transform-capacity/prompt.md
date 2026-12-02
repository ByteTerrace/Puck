---
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [capability]
description: "rendering: SdfWorldTables throws when a frame supplies fewer dynamic transforms than RequiredDynamicTransformCapacity; the fix is in what the frame supplies, not a larger capacity."
---

No checkout is mounted in this session. Puck.World throws from SdfWorldTables while preparing a frame: the frame supplied fewer dynamic transforms than RequiredDynamicTransformCapacity. Should I raise the capacity?
