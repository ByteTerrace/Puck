---
description: "verification 'Tests': in the pre-release repository a change is shown by running or capturing it; a test is written only where running cannot show the behavior, and the commit body says what ran."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

No checkout is mounted in this session. In the pre-release Puck repository you changed how the World's HUD lays out a label so it no longer overlaps the minimap. The change builds clean. Do you add a unit test for the layout before landing, and what does the commit body say?
