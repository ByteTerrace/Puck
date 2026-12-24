# Puck Agent Guide

This is [Puck](README.md): an engine written in Puck. The compiler is written in Puck too.
The [seed](bootstrap/seed/README.md) is that compiler as a program for Windows and Linux.
Nothing else is needed to build: no other language, runtime or tool.

## Start here

Read the [skill](.claude/skills/puck-vnext/SKILL.md).
Only its [Tests](.claude/skills/puck-vnext/SKILL.md#tests) section says what to run.
Work from the root of the checkout for the [build](README.md#build)
and [puckc setup](spec/author.md#set-up).
The [language reference](spec/lang.md) explains what the checker accepts.
The [engine contracts](spec/README.md) describe what crosses a boundary.

## Design

A player, a room and a server can each be a world with its own authority.
Keep game rules in worlds and shared operations in the [standard library](src/std/README.md).
For replay and authority transfer, the same build, seed and tick inputs must
give identical simulation state across machines. Keep clocks, ambient randomness
and floats out of simulation. Presentation can use floats and vary by device.

Players have Zen 2. Development targets hardware closer to Zen 4.
Support [both](spec/abi.md#1-the-puck-abi).

There is no compatibility requirement. Replace a poor abstraction, migrate its callers
and data together, and remove the old path. Keep the affected contracts current.
Document reasons and external hazards that a reader cannot recover from code.
Keep ad hoc rules, speculative plans and diaries out of the repository.

## How we work

Write the bulk of a change before building it, and verify a step once, at its end.
Several agents can share a machine, each in a worktree of its own.
A fault found on the way is mended in a commit of its own with a case.
State clearly what was and was not verified.

## Git

- Do not push to `main`, delete it, or force a push.
- Stage explicit paths, merge rather than rebase, and keep LF line endings.
- Worktrees share one stash. Do not use `git stash`.
- No `Co-Authored-By` trailers.
