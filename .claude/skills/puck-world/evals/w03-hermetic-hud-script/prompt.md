---
description: "A hermetic stdin script over a gallery root that mutates HUD state, reads it back and captures the composed overlay: hud.md and console.md verbs, world.wait captures, world.screenshot."
max_turns: 12
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

No checkout is mounted in this session. In Puck.World, write a hermetic stdin script for `worlds/debug/gallery-root.puck` that mutates HUD state, reads it back, and captures the composed overlay for a pixel assertion.
