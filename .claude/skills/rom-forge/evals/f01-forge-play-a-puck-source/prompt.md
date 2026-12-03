---
description: "rom-forge 'The loop': forge.play takes a compiled cartridge, not a .puck source, so the loop is edit, puck compile, then forge.play or forge.open."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

No checkout is mounted in this session. I edited `worlds/gallery/cartridges/cgb/tetromino.cgb.puck` and typed `forge.play 0 worlds/gallery/cartridges/cgb/tetromino.cgb.puck` into the running World's console, and it refuses. What is wrong, and what is the loop from editing the source to seeing it play?
