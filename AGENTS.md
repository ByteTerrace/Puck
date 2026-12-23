# Puck Agent Guide

Work in [Puck vNext](experimental/vNext/README.md). We are writing the engine in Puck.
The C# engine in `src/`, its [manuals](docs/README.md) and its skills are prior art for ports.
Their instructions do not apply to vNext.

The [checker in Puck](experimental/vNext/src/compiler/checker/) is replacing the
[C# checker](experimental/vNext/bootstrap/Compiler/Front/). **The language is frozen until that replacement is complete.**

## Start here

Read the [vNext skill](.claude/skills/puck-vnext/SKILL.md).
Only its [Tests](.claude/skills/puck-vnext/SKILL.md#tests) section says what to run.
Work from `experimental/vNext` for the [build](experimental/vNext/README.md#build-and-laws)
and [puckc setup](experimental/vNext/spec/author.md#set-up).
The [language reference](experimental/vNext/spec/lang.md) explains what the checker accepts.
The [engine contracts](experimental/vNext/spec/README.md) describe what crosses a boundary.

## Design

A player, a room and a server can each be a world with its own authority.
Keep game rules in worlds and shared operations in the [standard library](experimental/vNext/src/std/README.md).
For replay and authority transfer, the same build, seed and tick inputs must
give identical simulation state across machines. Keep clocks, ambient randomness
and floats out of simulation. Presentation can use floats and vary by device.

Players have Zen 2. Development targets hardware closer to Zen 4.
Support [both](experimental/vNext/spec/abi.md#1-the-puck-abi).

There is no compatibility requirement. Replace a poor abstraction, migrate its callers
and data together, and remove the old path. Keep the affected contracts current.
Document reasons and external hazards that a reader cannot recover from code.
Keep ad hoc rules out of this guide and speculative plans and diaries out of `docs/plans/`.

## Shared machines and files

`experimental/` is read-only prior art: read, cite, or delete when eclipsed—do not edit, build, or run it. The one exception is `experimental/vNext`, the next engine, which is written, built and run there.

On shared machines running concurrent agents, wrap heavy builds or GPU workloads with `puck lease`.
Pass `--devices none` on any direct `Puck.World` shell invocation so physical input stays free for the owner (`puck_world_start` does this automatically).
Build outputs can be hard links. Replace files atomically via `AtomicFile`, never mutate copied outputs in place.

## Multi-Machine & Git Hygiene

- **Protect `main`:** Do not push directly to `main`, delete `main`, or force-push. Run `puck setup` once per checkout or worktree: it points `core.hooksPath` at the tracked `.githooks` (blocks direct `main` pushes, force-pushes, and `Co-Authored-By` trailers) and links `.agents/skills/` so Codex discovers the skills.
- **Clean diffs:** Stage explicit paths so unrelated local work is preserved, merge rather than rebase, and keep LF line endings.
- Worktrees share one stash. Do not use `git stash`.
- **Definition of done:** State clearly what was and was not verified.
