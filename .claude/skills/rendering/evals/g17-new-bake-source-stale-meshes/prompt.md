---
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [capability]
description: "rendering: a new source file in the mesh bake must join the bake identity, or the World keeps drawing stale cached meshes after a rebuild."
---

No checkout is mounted in this session. I moved part of the mesh bake's CPU meshing into a new file, src/Puck.SdfVm/SdfMeshWeld.cs, and changed how it welds vertices. After a rebuild the World still draws the old meshes, even after a restart. Why, and what do I change?
