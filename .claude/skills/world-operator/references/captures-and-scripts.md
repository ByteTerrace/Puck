# Captures, scripts, and headless runs

Operational recipes for `puck_operator` MCP sessions and scripted `Puck.World` launches. Full MCP contract: [`Puck.Mcp` tools](../../../../src/Puck.Mcp/README.md#tools-and-results).

## Scripted `puck_exec` calls and filters

- **Multi-line scripts:** Send newline-delimited commands (up to 8,192 chars, 64 nonblank/noncomment lines) in one `puck_exec` call rather than one command per round trip. Blank lines and `#` comments are ignored; each queued line waits for the prior line's settlement and continues after individual refusals (`commands[]`).
- **Narrow large outputs:** Pass `lines` (`"1-20,40,60-"`), `match` (`"wall|cpu"`), `fields` (keys of `key=value` or JSON properties), or `maxBytes` (256–1,048,576) to prevent client truncation, and use `--json` verbs (`world.at --json`, `world.debug-view report contacts --json`) to receive structured `data`.

## Capturing frames (`puck_capture_frame`)

- **`mode: "settled"` (default):** Holds simulation at the armed tick (`tick` pins an exact future tick via `world.wait until <tick>`), finishes pending bakes/shader specialization/temporal convergence, and returns an inline PNG alongside `settled` vs. `partial(...)`, tick, `hash`, and `pose`.
- **`mode: "presented"`** reads back the display without holding it. `frames: 1` returns one inline PNG with no file path. `frames: 2..120` keeps the PNGs in a temporary directory and reports their paths and per-frame luma differences (`region: { x, y, width, height }` restricts the diff box). Use presented mode for temporal or motion flicker and settled mode for look, color or geometry inspection.

## Tick-exact debug capture

To reproduce exact animation or physics frames deterministically across runs:

1. Start paused in lockstep (`puck_world_start(paused: true, lockstep: true)` or `world.rate pause`).
2. Wait for initial bakes and residency (`world.wait bakes`, `world.wait residency`).
3. Schedule every input, command, and target hold tick in a single `world.at` script, resume playback, and capture with `puck_capture_frame(mode: "settled", tick: <target>)` (or wait via `world.wait until <tick>` before capturing).
4. Compare both pose (`body.where`, `body.rig`) and rendered pixels. Use `puck motion` for multi-tick motion contact sheets.

## An agent's World opens no physical device

The Operator passes `--devices none` automatically (logged on stderr as `[world.host] physical input devices are off`), dropping OS keyboard/pointer/gamepad events while leaving stdin, `puck_exec`, `player.signal`, `body.*`, and schedules active. Set `ownerPlay: true` only when the user asks for interactive play. Direct CLI launches must pass `--devices none` and an isolated `--state-dir`.

## Drive a whole script through stdin

For repeatable headless automation outside MCP (note windowed CLI launches require `puck lease gpu`; `--headless` takes no window or GPU):

```text
dotnet run --project src/Puck.World -c Release -- --world <world.puck> --devices none --headless --exit-after-seconds N --state-dir <tmp> < script.txt > out.log 2> err.log
```

Encode `script.txt` as UTF-8 without a BOM, end with `quit`, and check both stdout (command answers) and stderr (refusals, narration, capture logs). Use `world.wait` for the condition you mean inside stdin scripts. Omit seconds to wait until the condition holds, or name a limit of 1–3600 seconds.

## Live-edit and performance measurement recipes

- **Live field edits (`world.row.set`):** Run `world.row.set creations <id> document.shapes[name=<shape>].<field> <json>`, read back via `world.row`, then wait on `world.wait residency` before calling `puck_capture_frame`.
- **Unbounded GPU timings:** Start via `puck_world_start(windowed: true, unbounded: true, measure: true)`, run `world.unbounded on`, `world.cadence off`, `world.render-scale auto off`, freeze day/exposure (`world.exposure pin`), read `world.gpu-timing` / `world.counters gpu`, and call `puck_world_stop` immediately when done.
