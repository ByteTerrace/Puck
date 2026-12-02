---
type: llm
weight: 1
---

The response says the live World runs the main checkout's build rather than the worktree's, so seeing the worktree's change needs a separate World started with the worktree as its checkout (`puck_world_start` with `checkout` set to the worktree). A state directory of its own is welcome but not required.
