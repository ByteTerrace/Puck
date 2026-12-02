---
max_turns: 12
allowed_tools: [Read, Glob, Grep, Skill]
tags: [regression]
description: "symbol-analysis: a workspace load failure in a fresh worktree means projects lack obj/ output; restore or build the affected projects, then rerun."
---

I'm in a brand-new git worktree of the Puck repository, which you can't see from here. Running `references AllocatorExtensions` from my copy of the checkout CLI exits 2, and stderr says the workspace reported a load failure and that many projects carry no obj/project.assets.json. What do I do?
