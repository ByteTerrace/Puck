---
name: world-operator
description: >-
  Use when booting, scripting, testing, profiling, or capturing live or headless
  Worlds via puck_operator MCP or puck CLI verification verbs (test, look, map,
  bench). Not for World C# or HLSL edits.
---

# Operating and verifying Puck Worlds

## Choose the right verification tool

| Goal | Use |
|---|---|
| Validate `.puck` compilation offline without writing | `puck_compile` (MCP) or `puck lint <file>` |
| Search `worlds/standard` templates and helpers | `puck_library` (MCP) or `puck library <words>` |
| Run `.puck` inline `test` blocks, canary proofs and disclosure fixtures | `puck_test` (MCP) or `puck test <source, canary dir, fixture or dir>` (`--plan` boots nothing) |
| Inspect static map layout, elevation, spawn/walk reach | `puck map <world> --output <png>`, `puck reach <world>` |
| Capture multi-camera stills + tolerance reference audit | `puck look <world> --attach <pid> [--reference]` |
| Judge tick-pinned body/camera motion or sweeps | `puck motion`, `puck sweep` |
| Run live console commands and inspect/capture frames | `puck_worlds` → `puck_world_start` (→ `puck_wait` while pending) → `puck_exec` → `puck_capture_frame` → `puck_world_stop` |
| Judge whether a change altered the work done (deterministic counts per backend) | `puck bench counters`, then `puck bench compare <before> <after>` |
| Judge whether a change altered timing (the one timing judge) | `puck measure request` over a timed `puck bench` lane (`route`, `startup`, `world`, `loops`, `idle`), then `puck measure run` |
| Read live GPU frame timings and pass counters | `puck_world_start(windowed: true, unbounded: true, measure: true)` + `world.gpu-timing` |

## Live World discipline and rules that bite

- **Inspect shared Worlds before acting (`puck_worlds`):** Always pass the target `world` (`attachmentId` or `processId`), stop only Worlds you started, read back original values before any authorized temporary edit and restore them afterward, and pass `checkout: "<abs path>"` when proving edits in an isolated worktree. A World whose sources speak another control revision than this adapter is listed `unreachable` with a `reason`, and its start is refused: operate it with `puck mcp operator` from its own checkout.
- **Finish source changes before starting (`WorldArtifactKey`):** Complete file edits/staging before `puck_world_start` so build hashing does not race the build lease. The start answers `started`, or `pending` with an `operationId` when the call's wait ends first; then `puck_wait` it, never repeat the start.
- **Physical input stays off (`--devices none`):** `puck_world_start` automatically disables physical OS devices so desktop focus/mouse never steers agent Worlds (`ownerPlay` is strictly for owner-requested manual play). Direct CLI launches must pass `--devices none` and an isolated `--state-dir`.
- **Quiet reservation hygiene (`measure: true`):** Starting a World with `measure: true` holds the machine quiet reservation (`quiet` provenance) and blocks other heavy/build/GPU lanes until stopped—stop measurement Worlds as soon as readings finish.
- **Wait for conditions, not time:** `world.wait bakes`, `world.wait residency`, `world.wait ready`, `world.wait captures`, `world.wait iteration` with no seconds hold until the condition is met. `world.wait until <tick>` waits for a tick. Omit `timeoutMs` to let a script or capture run until completion or cancellation. Set it only for an explicit deadline (1–3600000 ms). Never loop short waits or sleeps.
- **Pending is not lost:** Every `puck_exec`, `puck_capture_frame`, `puck_test` and `puck_world_start` is an operation. When its call's wait ends first it answers `pending` with an `operationId` and keeps running in order on its World; `puck_wait` answers it the moment it ends, from this or a later session. A later call on the same World is `queued behind` it; If you missed the id, `puck_worlds` lists every pending operation and the eight most recently ended across adapter updates. `puck_wait` with `cancel` ends one.
- For a long build, lease or bake, use `waitMs: 0` and run `puck mcp wait "<record>"` once in a shell with the returned absolute path. This also works for a pending relay wait. Keep the owning session open. A start has no overall deadline unless you give `timeoutMs`. Host admission limits still apply.
- **A closed operation says what ran:** When an operation's own deadline, a `puck_wait` `cancel` or a dead session closes it, `closed` names why and each line carries its own status; a line marked not run changed nothing. A separate operation still queued when its attachment closed also answers `refused` without running. `status: unknown` means a line is still in flight or the World has exited: `puck_wait` with the `operationId` asks the World again, from any session. Only when that stays unknown, inspect live state (`world.state`, `body.where`, `world.why`, `host.log last 20`) before retrying. Multi-line `puck_exec` scripts execute in tick order without rollback.
- **Refusals teach:** An unknown verb, a `help` prefix with no match or a wrong argument shape answers the nearest registered verbs and forms; an unknown tool argument answers the nearest declared names and shapes. Read the refusal before guessing again.

## Essential console inspection verbs

Use `help <prefix>` for exact live grammar: `body.where`, `body.rig`, `world.view.camera`, `world.view.pick`, `world.state`, `world.why`, `world.budget`, `world.counters`, `world.gpu-timing`, `world.looks`, `world.text`, `world.rate` (completed ticks), `host.frames`, `host.log`, and `host.memory`.

## References and routing

- Deep-dive runbook: [Captures, scripts, and headless runs](references/captures-and-scripts.md) (`puck_exec`, settled vs. presented `puck_capture_frame`, `world.at` tick-exact capture, headless stdin recipes, `--devices none`).
- Reference manuals: [`Puck.Mcp` tools and results](../../../src/Puck.Mcp/README.md#tools-and-results), [CLI reference](../../../docs/reference/cli.md), [`Puck.World` console commands](../../../src/Puck.World/README.md#the-console), [Labs index](../../../worlds/debug/labs/README.md).

| Skill | Use when the task involves |
|---|---|
| [puck-world](../puck-world/SKILL.md) | Changing World C# schema, server, authority, federation, or presentation code. |
| [puck-dsl](../puck-dsl/SKILL.md) | Editing `.puck` sources, modules, and diagnosing `PUCKnnn` errors. |
| [sdf-authoring](../sdf-authoring/SKILL.md) | Modeling/tuning creations, rigs, paints, attachments, and volumes. |
| [rendering](../rendering/SKILL.md) | Interpreting GPU profiling spikes, shader reloads, and bake/GI counters. |
| [gpu-backends](../gpu-backends/SKILL.md) | Booting with `--debug-layers`, `--capture-tool`, or `--withhold-gpu` for backend work. |
| [tooling](../tooling/SKILL.md) | Host admission, machine leases (`puck lease`), and build provenance. |
