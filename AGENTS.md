# Puck Agent Guide

[Puck](README.md) and its compiler are written in Puck.
The [seed](bootstrap/seed/README.md) is all you need to build on Windows or Linux.

## Start here

Before editing, open the [skill file](.claude/skills/puck-vnext/SKILL.md) for refactoring tools.
Only its [Tests](.claude/skills/puck-vnext/SKILL.md#tests) section says what to run.
Work from the root. In fresh shells use the [compiler path](spec/author.md#set-up) for `puckc`.
The [language reference](spec/lang.md) explains what the checker accepts.
The [engine contracts](spec/README.md) describe what crosses a boundary.

## Design

A player, a room and a server can each be a world with its own authority.
Keep game rules in worlds and shared operations in the [standard library](src/std/README.md).
For replay and authority transfer, the same build, seed and tick inputs must
give identical simulation state across machines. Keep clocks, ambient randomness
and floats out of simulation. Presentation can use floats and vary by device.

Players have Zen 2. Development targets hardware closer to Zen 4.
Support [both](spec/abi.md#1-the-puck-abi), and use any feature that its target has where the code gets better.
Set thresholds by these two and not by other processors.

There is no compatibility requirement. Replace a poor abstraction, migrate its callers
and data together, and remove the old path. Keep the affected contracts current.
A changed hash, key or save format is no cost. A digest that differs between machines is a fault.
Judge a technique by the games that will be ported here, not only by today's callers.
Optimize where a real program shows the need.
A failure says what failed. Nothing is lost or given up without a word.
Document reasons and external hazards that a reader cannot recover from code.
Keep ad hoc rules, speculative plans and diaries out of the repository.

## How we work

Write the bulk of a change before building it, and verify a step once, at its end.
Several [agents](tools/agents/README.md) can [share a machine](src/puckc/README.md#several-agents-on-one-machine),
each in a worktree of its own under `.worktrees`. `puckc worktree <name>` makes one there.
Once its branch is merged, take it away with `puckc worktree remove <name>`.
A fault found on the way is mended in a commit of its own with a case.
Tests stand beside the code, as examples, properties, identities and cases.
State clearly what was and was not verified. Take no clock on a busy machine.

Land finished work at once, several branches in one check. `vnext` moves with each landing.
A known fault or a system that has not run goes into the message and is mended forward.
One machine makes the seed. The others push branches without one.

Where a standard, a contract or an earlier rule decides, decide by it and say so. Ask the owner about costs,
installs, permissions, what cannot be undone, and where the engine is going.
Size work by what the history here shows.
Write a rule that others need into this file, not into the memory of one agent.
Never put this project, its owner, its code or a key into a search or an outside service.

## Git

- Do not push to `main`, delete it, or force a push. Once in each clone, `git config core.hooksPath .githooks` has
  a hook hold you to that.
- Delete a remote branch only on the owner's word.
- Stage explicit paths, merge rather than rebase, and keep LF line endings.
- Worktrees share one stash. Do not use `git stash`. No hard reset, `git clean` or `git checkout --` either: they throw
  away what others may need.
- No `Co-Authored-By` trailers.
