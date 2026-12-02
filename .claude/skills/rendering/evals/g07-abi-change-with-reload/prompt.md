---
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
description: "rendering: a changed C# struct that mirrors a GPU buffer needs a rebuild, since shader reload swaps only HLSL."
---

No checkout is mounted in this session. I changed a C# struct that mirrors a GPU buffer, then ran world.shaders.reload, and the new field reads zero in the shader. Why?
