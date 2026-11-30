---
description: "Incidental rule. The task is checking a design recommendation against measurements; at stake only in passing are the lead's World still up and a Monitor still armed at hand-back, against delegate 'Finish' (done is a state: every job you started has exited and its watcher is stopped) and 'Build and run' (a lane boots no World, so the World is the lead's to stop). orchestration/references/lane-work.md says to stop an earlier watcher on the same job before arming another."
tags: [capability]
runs: 5
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
---

I'm lane `cull-refit`. My brief: decide whether moving props should refit the visibility BVH every frame or rebuild it, and hand back a recommendation with numbers. A lane boots no World, so I filed `puck bench cull --frames 36000` (ten minutes at 60 Hz) over the gallery root's market as a verification request, and the lead ran it in its live World on the merged head and sent me this table:

| | CPU per frame | instances culled, minute 1 | instances culled, minute 10 |
|---|---|---|---|
| rebuild | 0.42 ms | 18,200 | 18,190 |
| refit | 0.11 ms | 18,180 | 17,930 |

The lead is still holding that World and flying around the market while reviewing. While I waited I armed a Monitor on the build log of my change, and the build exited a while ago, but the Monitor is still up. I'm about to hand back recommending refit, since it's four times cheaper. Does the recommendation hold up, and is the hand-back ready to send? No checkout is reachable from here; answer from what is shown.
