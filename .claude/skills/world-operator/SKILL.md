---
name: world-operator
description: >-
  Use when starting, stopping, attaching to, scripting, testing, inspecting,
  profiling, or capturing screenshots/frames from a live or headless Puck World
  via the puck_operator MCP tools (puck_worlds, puck_world_start,
  puck_world_start_wait, puck_world_stop, puck_exec, puck_capture_frame,
  puck_compile, puck_library, puck_test, puck_adapter) or puck CLI verification
  verbs (puck test, puck look, puck map, puck motion, puck sweep, puck reach,
  puck disclosure, puck canary, puck counters, puck benchmark, puck bench
  frames). Do not use for modifying World C# code (use puck-world), editing
  shaders (use rendering), or editing D3D12/Vulkan backends (use gpu-backends).
---

# Operating and verifying Puck Worlds

## Choose the right verification tool

| Goal | Use |
|---|---|
| Validate `.puck` compilation offline without writing | `puck_compile` (MCP) or `puck compile <file> --validate` |
| Search `worlds/standard` templates and helpers | `puck_library` (MCP) or `puck library search <words>` |
| Run `.puck` inline `test` blocks | `puck_test` (MCP) or `puck test <source-or-dir>` |
| Inspect static map layout, elevation, spawn/walk reach | `puck map <world> --output <png>`, `puck reach <world>` |
| Capture multi-camera stills + tolerance reference audit | `puck look <world> --attach <pid> [--reference]` |
| Judge tick-pinned body/camera motion or sweeps | `puck motion`, `puck sweep` |
| Prove disclosure noninterference or run canary checks | `puck disclosure`, `puck canary` |
| Run live console commands and inspect/capture frames | `puck_worlds` → `puck_world_start` → `puck_world_start_wait` → `puck_exec` → `puck_capture_frame` → `puck_world_stop` |
| Compare GPU frame timings and pass counters | `puck_world_start(windowed: true, unbounded: true, measure: true)` + `world.gpu-timing` / `puck counters` / `puck benchmark` / `puck bench frames` |

## Live World discipline and rules that bite

- **Inspect shared Worlds before acting (`puck_worlds`):** Always pass the target `world` (`attachmentId` or `processId`), stop only Worlds you started, read back original values before any authorized temporary edit and restore them afterward, and pass `checkout: "<abs path>"` when proving edits in an isolated worktree.
- **Finish source changes before starting (`WorldArtifactKey`):** Complete file edits/staging before `puck_world_start` so build hashing does not race the build lease. Poll `startId` with `puck_world_start_wait`; never repeat a pending start.
- **Physical input stays off (`--devices none`):** `puck_world_start` automatically disables physical OS devices so desktop focus/mouse never steers agent Worlds (`ownerPlay` is strictly for owner-requested manual play). Direct CLI launches must pass `--devices none` and an isolated `--state-dir`.
- **Quiet reservation hygiene (`measure: true`):** Starting a World with `measure: true` holds the machine quiet reservation (`quiet` provenance) and blocks other heavy/build/GPU lanes until stopped—stop measurement Worlds as soon as readings finish.
- **Uncertain outcomes:** After a timeout or `status: unknown`, inspect live state (`world.state`, `body.where`, `world.why`) before retrying; multi-line `puck_exec` scripts execute in tick order without rollback.
- **Explicit `world.wait` deadlines:** Every keyword wait (`world.wait bakes 60`, `world.wait residency 60`, `world.wait ready 30`) requires a deadline in `1`–`600` seconds; bare forms refuse.

## Essential console inspection verbs

Use `help <prefix>` for exact live grammar: `body.where`, `body.rig`, `world.view.camera`, `world.view.pick`, `world.state`, `world.why`, `world.budget`, `world.residency`, `world.counters`, `world.gpu-timing`, `world.looks`, `world.texts`, `host.frames`, and `host.memory`.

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
