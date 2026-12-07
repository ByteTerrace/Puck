# The benchmark

Real-time route benchmark (`world.benchmark`, `puck benchmark`, `puck.bench.v1`) replacing lockstep static tours.

## The instrument

### What the lead runs

On the RTX 4070, under an exclusive quiet lease, at the start of a session, whenever a campaign says it is near its line, and after each merge batch:

```sh
puck lease quiet --holder lead --wait 600 -- <puck's absolute path> benchmark
puck benchmark compare <earlier report directory> <this report directory>
```

Without `--world` or `--route` the verb opens the [official world](../../worlds/official/official.puck) and plays `gallery-quick` and `gallery`, each in a fresh World on each backend. Use `--route` to run either by itself:

```sh
puck benchmark --route gallery-quick
puck benchmark --route gallery
```

The [gallery guide](../../worlds/gallery/README.md#benchmark-routes) describes the walks. The CLI polls `world.benchmark settled work` (the World's own work, which a paused boot finishes) before arming a windowed route. The run warms up on the route's first pose for a fixed span of running ticks, then reads the whole `WorldMeasurementState` answer once at the first chapter's opening, before it admits the route's first input. If settling times out, or the World's work or GPU clock still stands at the opening, the leg is unrun and reports what was still moving; the device's own state alone (a relight behind its age bound) plays the leg stamped partial, with no verdict.

The final stops hold a stationary view while the World keeps running at its normal pace. The run's `settled` and the closing chapter's `settledAtEnd` read the same closing mark. A detail tier that the walk requested and that still owes a bake at that mark makes the run partial. Its pending work remains visible in the report.

The shared World artifact store keys checkout builds on their source stamp as well as their build inputs. The resolver checks the executable's stamp against the checkout before launch. Remote and four-seat legs are named explicitly (`--route <route> --remote local --seats 4`). On the RTX 2060 consumer install, point the checkout CLI at the installed player artifact and cache (`puck benchmark --world-artifact <install>/Puck.World.dll --world <install>/worlds/gallery/gallery.puck --cache-dir <install>/cache`, or `puck benchmark fold <run.json>`).

Each windowed World opens at its device profile's `frameBar` (2560×1440 on RTX 4070, 1920×1080 on RTX 2060), reports per-chapter frame percentiles/hitches, frame-thread parts (`host.frames`), GPU passes (`world.gpu-timing`), counted work, memory/residency census (flagging duplicate world residencies), and run conditions (`DISTURBED` if contested). `compare` refuses disturbed runs, unlike conditions, different routes or lockstep runs.

## Open build stages

| Stage | Builds | Done when |
|---|---|---|
| **3. Command, windowed remainder** | Lift `PresentPacingPolicy.Resolve` display cap for `--uncapped`; have `BenchmarkComparison` enforce World-reported `profile` table/adapter/caps, topology and overlay; verify `puck benchmark fold <run.json>` on consumer installs. | Windowed `puck benchmark` finishes clean on both backends with `boot` span and GPU passes; `--uncapped` presents past display rate; mismatched table/topology/overlay refuses as `unlike-conditions`; 2060 `run.json` folds cleanly. |
| **4. Route in the document** | Finish `routes` chapter/capture identity, waypoint coverage and numeric pose samples, per-tick accepted-input/state hash sequences, bindable seat-started runs, and goal-reduced walkthroughs (plus `worlds/debug` routes when rebuilt). | Headless and live produce identical accepted inputs across denied actions, seat 2 and portal boundaries; shortcut/look-away reads as changed workload. |
| **5. Results panel** | Published chapter table and retained series on [UI overhaul](ui.md) runtime collections. | Panel renders arbitrary newly authored routes with zero C# change. |
| **6. Motion & presentation samples** | Recording sink on `WorldSeatMotionTrace`; display-paced numeric samples in `WorldPresentationProbe`. | Hitches older than 240 frames appear in report; smooth dashes/rests do not false-flag. |
| **7. Exhibits route** | Derive coverage from gallery catalog spawns (`gallerySpawns`) and places; auto-capture at rest ticks; add creation inspection pass; make plaque fit (`WorldSurfaceTexts` / `SdfSurfaceTextLayout.MaxGlyphs`) and floor indirect-light patch checks mechanical beside `puck mesh audit`. | Adding an exhibit turns coverage amber until covered; mechanical checks flag known visual defects. |
| **8. Displayed time & presentation admission** | Per-present-attempt record matching PresentMon, input-to-display latency, unified swap-chain admission on D3D12/Vulkan, and Linux/Steam Deck display timing. | Attempt record matches PresentMon; admission renders no frame without a slot without adding latency or stalling ticks/shutdown. |
| **9. Artifacts in motion** | Bounded watched-run ring with pre-roll and triggers, diagnostic capture pass, bounded capture store, and four motion detectors (reprojected Residual, Flicker, log-luma Step, Stall). | Detectors stay quiet on clean motion, catch each injected defect class at its tile/index, and retain cold-only crossing pops. |
| **10. The fold** | Delete `puck sweep --tour` lockstep/baseline paths, `SweepRoute`, `puck bench frames --window` and `puck motion --route` after stages 3, 4, 7 and 9 cover every behaviour. | `puck search` finds zero `SweepRoute` or retired tour/window flags. |
| **11. Reference metric (conditional)** | FLIP or CGVQM against matched converged references only if stage 9 detectors miss known artifacts or produce >50% false positives. | Decided by stage 9 evidence. |

## Open questions

- Whether temporal resolve exposes motion vectors and validity mask for stage 9 reprojection (otherwise detectors label output uncompensated).
- Paired `puck measure` overhead of the watched-run ring and overlay to decide default-on state.
- Owner review of rebuilt debug-world route chapters and length after stage 4.

---

[Plans](README.md) · [Open items](open-items.md#the-benchmark) · [Streaming and memory](streaming-and-memory.md)
