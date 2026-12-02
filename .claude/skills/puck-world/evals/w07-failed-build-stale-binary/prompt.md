---
description: "A failed build leaves the previous binaries in place, so a run exercises the old code: the lead's recipe is to fix the build to exit 0, then run again."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [capability]
---

No checkout is mounted in this session. I'm the lead, and a lane's World change failed to compile. To keep going I piped a stdin script into the Puck.World.dll already under src/Puck.World/bin, and it behaves as the change intended. Is the change verified?
