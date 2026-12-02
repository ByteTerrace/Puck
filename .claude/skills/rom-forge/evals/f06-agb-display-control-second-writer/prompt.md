---
description: "rom-forge AGB compiler: DISPCNT has one writer; a second store clobbers its bits, so a layer bit goes through the single display-control writer."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

No checkout is mounted in this session. I added a feature block to Puck's AGB cartridge compiler that stores to DISPCNT (`0x04000000`) to turn on another background layer, and now the sprites and the window panel disappear. Why, and where should the bit go?
