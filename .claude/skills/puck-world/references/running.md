# Running a World

From the checkout being verified, use the Puck Operator. Supply the absolute `checkout` and the `document` to `puck_world_start`. For a pending start, wait on its `startId` with `puck_world_start_wait`. Use the returned attachment ID or PID in `puck_exec`, `puck_capture_frame` and `puck_world_stop`. Stop only an owned World. The start isolates state and takes the GPU lease for a windowed World.

## An agent's World opens no physical device

The Operator starts an agent World with `--devices none`. Scripted commands and MCP can still drive it. Check stderr for the physical-input status. Use the owner-play option only for a run the owner asked to play. For a direct invocation, supply `--devices none` and an isolated `--state-dir`. [Verification](../../verification/SKILL.md#boot-every-world-with---devices-none)

## Habits that keep a run honest

- For a stdin script, use UTF-8 without a BOM and keep stdout and stderr. Use `world.wait` for a tick boundary or named readiness condition. A command receipt and its resulting frame can complete at different times.
- For a repeatable sequence, pause with `world.rate pause`, schedule commands with `world.at`, and resume. Use `world.wait bakes` for the bake and `world.wait residency <seconds>` for GPU landing. Read `world.residency` for what remains.
- Capture a settled still for a look. Capture presented frames for a defect visible in motion. Follow the sorted-tick and GPU evidence rules in the verification skill. [Settled readings](../../verification/SKILL.md#readings-and-measurement)
- Read `host.log` for host output, `host.frames` for completed host iterations and `host.memory` for attribution. Use `help world.at` and `help world.screenshot` for the exact live grammar.
- The C# edit loop uses `dotnet watch`. Code-derived caches must observe `CodeRevision` through the shared cache helpers. [Edit to running](../../../../docs/development/contributing.md#edit-to-running)

## Tick-exact debug capture

Start in lockstep with the authority paused, wait for bakes and residency, and schedule actions and the hold at absolute ticks in one `world.at` script. Capture the completed target tick with `puck_capture_frame` in settled mode. Compare both the pose and pixels. Use `puck motion` for authored motion scenarios.
