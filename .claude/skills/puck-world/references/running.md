# Running a World

From the checkout being verified, use the Puck Operator. Supply the absolute `checkout` and the `document` to `puck_world_start`. For a pending start, wait on its `startId` with `puck_world_start_wait`. Use the returned attachment ID or PID in `puck_exec`, `puck_capture_frame` and `puck_world_stop`. Stop only an owned World. The start isolates state and takes the GPU lease for a windowed World. A start with `measure: true` takes the machine's quiet reservation instead and holds it until the World stops, so the World's timings stamp `quiet` rather than `no verdict` ([reading provenance](../../../../docs/reference/cli.md#reading-provenance)); it holds back every lane's heavy, build and GPU work meanwhile, so stop it as soon as the readings are in.

Finish staging source files before a start: `WorldArtifactKey` reads Git status as well as file contents, so staging while the start waits for the build lease can invalidate it. Never repeat a start while its `startId` is pending.

## Drive a whole script through stdin

A World driven call by call is a `puck_world_start` World. A whole script piped through stdin, with both streams captured, is this recipe (a windowed boot is a GPU leg under `puck lease gpu`; `--headless` takes no window and no GPU):

```text
dotnet run --project src/Puck.World -c Release -- --world <world.puck> --devices none --headless --exit-after-seconds N --state-dir <tmp> < script.txt > out.log 2> err.log
```

Answers land on stdout; refusals, narration and capture announcements land on stderr. End the script with `quit`.

## An agent's World opens no physical device

The Operator starts an agent World with `--devices none`. Scripted commands and MCP can still drive it. Check stderr for the physical-input status. Use the owner-play option only for a run the owner asked to play. For a direct invocation, supply `--devices none` and an isolated `--state-dir`. [Verification](../../verification/SKILL.md#boot-every-world-with---devices-none)

## Habits that keep a run honest

- For a stdin script, use UTF-8 without a BOM and keep stdout and stderr. Use `world.wait` for a tick boundary or named readiness condition. A command receipt and its resulting frame can complete at different times.
- For a repeatable sequence, pause with `world.rate pause`, schedule commands with `world.at`, and resume. Use `world.wait bakes <seconds>` and `world.wait residency <seconds>`. Every keyword form needs its deadline (1 to 600); a bare form is refused, and a stdin script runs on without waiting. Read `world.residency` for what remains.
- Capture a settled still for a look. Capture presented frames for a defect visible in motion. Follow the sorted-tick and GPU evidence rules in the verification skill. [Settled readings](../../verification/SKILL.md#readings-and-measurement)
- Read `host.log` for host output, `host.frames` for completed host iterations and `host.memory` for attribution. Use `help world.at` and `help world.screenshot` for the exact live grammar.
- The C# edit loop uses `dotnet watch`. Code-derived caches must observe `CodeRevision` through the shared cache helpers. [Edit to running](../../../../docs/development/contributing.md#edit-to-running)

## Tick-exact debug capture

Start in lockstep with the authority paused, wait for bakes and residency, and schedule actions and the hold at absolute ticks in one `world.at` script. Capture the completed target tick with `puck_capture_frame` in settled mode. Compare both the pose and pixels. Use `puck motion` for authored motion scenarios.
