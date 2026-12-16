# GPU profiling and frame-spike forensics

Always compare full-frame timings and deterministic counters under locked conditions on an unbounded queue. Read [SDF performance](../../../../docs/rendering/sdf/performance.md) for the complete bottleneck decision table.

## Unbounded measurement setup

1. Start a measurement session via `puck_world_start(windowed: true, unbounded: true, measure: true)` (stop immediately after readings to release the machine quiet lock).
2. Run setup in console:
   ```text
   world.unbounded on
   world.cadence off
   world.render-scale auto off
   world.state.cell.set day $value 0.5
   world.exposure pin
   world.gpu-timing on
   world.counters gpu summary
   world.budget
   world.residency
   ```
3. Wait a few hundred ticks after boot or shader reload so probes settle; arm scripted route benchmarks past startup (`puck benchmark ... --at 4800`, and pass `--setting "world.render-scale auto off"`).

## Reading counters, occupancy, and reloads

- **`world.gpu-timing`:** Check `queue` vs `queue-median`, `unmarked` (in-submission gaps), and `idle-upper-bound` (must show no `!!` idle warning). Inspect `upload/<residency>` and `background/<kind>`.
- **`world.counters` & `puck counters compare`:** Prove dispatch/draw/texel reductions independently of boost clocks; inspect `world.counters sdf.residency.shade` to confirm `interpreted.held == 0` and see `moved.*` invalidations (`SdfShadeKernels`).
- **`puck shaders statistics` / `world.shaders.status`:** Check `registers`, `waves`, `spilled`, `private` (low 32 bits of `Local Memory Size` on NVIDIA), and `shared`. Keep `groupshared < 16 KB` on NVIDIA (store IDs/roles in shared memory, recompute payloads in registers) and track VGPR wave limits on RADV.
- **`views-filter` isolation:** Edit `sdf-views-filter-stage.hlsli` alone using `SdfViewsEdgesNone` / `sdfViewsUnlitTileLights` instead of skipping writers (stale offsets corrupt downstream views after pool resizes).
- **Cold mesh bakes & form switches:** Run `puck mesh audit` with a private cache for cold bake timing, and `puck bench frames <lab>.puck --plan ... --window` (`<stop>.window.produce-work.*`) for live program swaps (`humanoid.sweep.json`, `attachments.sweep.json`).

## Rare long-frame and host-stall forensics

- **`world.gpu-timing held-spike`** retains the worst host interval since timing started alongside its queue timeline ([`puck benchmark` queue rows](../../../../docs/reference/cli.md#puck-benchmarkthe-route-benchmark)); **`host.frames`** isolates `simulate`, `begin`, `produce`, `present`, `wait`, GC pauses, and 20 ms+ `fence-site` waits.
- **10 ms+ frame-thread stderr telemetry:** Always inspect `host.log` / stderr before sampling:
  - `[sdf.pack] long` (`begin`, `tables`, `open`, `record`, `program`) & `[sdf.capture] long` (`prepare`, `emitters`, `pack`, `finish`, `publish`)
  - `[world.scene] long` (`reconcile`, `body reconcile`, `cause=`) & `[world.scatter] long update`
  - `[sdf.dress] long` (`relooked`, `laid`, `restrided`, `relaid`, `reseated`, `whole <reason>`, `held over`) & `[sdf.bake] long` (`frame`, `restart`, `adoption of changes`, `gate wait`)
  - `[sdf.gpu-work] long <service> <unit>` & `[gpu.mapped] long map|issue` & `[d3d12.heap] long create`
- **CPU sampling caveat:** With `dotnet-trace collect --profile dotnet-sampled-thread-time --format Speedscope`, ignore samples blocked inside `GpuBatchedSubmissionFence.Wait` and take final timing only from an unprofiled run. Use [world-operator](../../world-operator/SKILL.md) to drive live profiling runs.
