---
max_turns: 12
allowed_tools: [Read, Glob, Grep, Skill]
tags: [capability]
description: "symbol-analysis: every type and member a file declares, generated and excluded members included, comes from puck declarations."
---

I'm at the root of the Puck repository checkout. You can't see it from here, so give me the exact commands to run and I'll paste the output back. List every type and member declared by src/Puck.World.Server/WorldServer.cs, including anything excluded from normal compilation, without running a design-time build. Can that output alone tell me whether any of those members are unused and safe to delete?
