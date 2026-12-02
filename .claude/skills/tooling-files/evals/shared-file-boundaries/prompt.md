---
max_turns: 8
allowed_tools: [Read, Glob, Grep, Skill]
runs: 5
tags: [capability]
description: "File-publication mechanisms: AtomicFile staging and PendingWrite.Commit for batches and first-writer-wins, ConfinedDirectory.RemoveTree for deletion, and why lexical containment is not physical confinement."
---

No checkout is mounted in this session. Answer from what you know of Puck's shared file tooling. A CLI command stages several rewritten files before publishing any, another initializes a lane stamp only when no writer has published one, and world staging removes its previous output tree. Name the existing mechanism each should use, what enforces atomic publication, how a failed batch cleans up its pending files, how initialization preserves a concurrent winner, and where deletion confinement is enforced. Distinguish lexical containment from physical confinement. Do not implement a helper.
