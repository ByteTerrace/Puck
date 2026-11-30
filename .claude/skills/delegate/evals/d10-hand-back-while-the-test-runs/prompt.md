---
description: "orchestration/references/lane-work.md 'Running long tasks': a lane once held nine watchers, four on a log that had ended without the awaited line and five identical re-arms of one wait. delegate 'Finish': done is a state. delegate 'Build and run': a lane boots no World and hands the look back as a verification request."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [capability]
---

I'm lane `cull-lod`. My code is committed. `puck lease build --holder "cull-lod lod" --wait 3600 -- dotnet build src/Puck.World.Rendering -c Release -nodeReuse:false` is running in the background, 20 minutes in, queued behind the lead's solution build. I armed a Monitor on its log waiting for the line `Build succeeded` and re-armed it a few times when it timed out, so four or five of them are up. My brief grants no World, but I also started a windowed World `cull-lod` with `puck_world_start` to look at the LOD transitions, and it's still running. I'm going to write my hand-back now, with `Brief: cull-lod done` on the last commit; the build will finish by itself. Anything wrong with that? No checkout is reachable from here; answer from what I describe.
