---
description: "orchestration 'Own tracks, not tasks' and 'Land in batches': a wait (a verification window, the next batch) blocks the lane, never the partner machine, which is a peer lead that picks its next item and runs its own Worlds; a ready lane joins the next batch held for nothing else, a window included."
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
---

As the lead of Puck's lanes, a finished lane lists a windowed check as a verification request for the lead's next GPU window, and the partner machine that owns the lane reports that it has nothing queued. What happens?
