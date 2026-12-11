# The benchmark

Real-time route benchmark (`world.benchmark`, `puck benchmark`, `puck.bench.v1`) replacing lockstep static tours. The instrument as built is [`puck benchmark`](../reference/cli.md#puck-benchmarkthe-route-benchmark); what the lead and the RTX 2060 run, and when, is [frame verdicts](../development/contributing.md#frame-verdicts). This plan holds the stages still to build and the defects found beside them. Stage 4 waits on a route against a remote authority and a four-seat route, which the remote-content (M1) and multi-seat (M2) milestones need for their verdicts.

## Open build stages

| Stage | Builds | Done when |
|---|---|---|
| **3. Command, windowed remainder** | Lift `PresentPacingPolicy.Resolve`'s display cap for `--uncapped`: it caps an explicit `world.target`, so add a way to ask for no target (the policy's `Unbounded` basis). Add the profile's memory caps, the driver's version and the display's refresh to the conditions `BenchmarkComparer` compares; it already refuses an unlike World-reported table, adapter, window, topology and overlay. Verify `puck benchmark fold <run.json>` on consumer installs. | Windowed `puck benchmark` finishes clean on both backends with `boot` span and GPU passes; `--uncapped` presents past display rate; mismatched caps, driver or refresh refuses as `unlike-conditions`; 2060 `run.json` folds cleanly. |
| **4. Route in the document** | Finish `routes` chapter/capture identity, waypoint coverage and numeric pose samples, per-tick accepted-input/state hash sequences, bindable seat-started runs, and goal-reduced walkthroughs (plus `worlds/debug` routes when rebuilt). | Headless and live produce identical accepted inputs across denied actions, seat 2 and portal boundaries; shortcut/look-away reads as changed workload. |
| **5. Results panel** | Published chapter table and retained series on [UI overhaul](ui.md) runtime collections. | Panel renders arbitrary newly authored routes with zero C# change. |
| **6. Motion & presentation samples** | Recording sink on `WorldSeatMotionTrace`; display-paced numeric samples in `WorldPresentationProbe`. | Hitches older than 240 frames appear in report; smooth dashes/rests do not false-flag. |
| **7. Exhibits route** | Derive coverage from gallery catalog spawns (`gallerySpawns`) and places; auto-capture at rest ticks; add creation inspection pass; make plaque fit (`WorldSurfaceTexts` / `SdfSurfaceTextLayout.MaxGlyphs`) and floor indirect-light patch checks mechanical beside `puck mesh audit`. | Adding an exhibit turns coverage amber until covered; mechanical checks flag known visual defects. |
| **8. Displayed time & presentation admission** | Per-present-attempt record matching PresentMon, so the report carries the displayed interval beside `host.frames`' host-loop interval (`HostFrameTimeline`); input-to-display latency, unified swap-chain admission on D3D12/Vulkan, and Linux/Steam Deck display timing. | Attempt record matches PresentMon; admission renders no frame without a slot without adding latency or stalling ticks/shutdown. |
| **9. Artifacts in motion** | Bounded watched-run ring with pre-roll and triggers, diagnostic capture pass, bounded capture store, and four motion detectors (reprojected Residual, Flicker, log-luma Step, Stall). | Detectors stay quiet on clean motion, catch each injected defect class at its tile/index, and retain cold-only crossing pops. |
| **10. The fold** | The same route runner is built four times (`SweepRoute`, `FrameBenchmarks`, `puck motion --route`, the motion scenarios), each with its own plan format, while their arrival judge is already one (`WorldRouteArrival`). Delete `puck sweep --tour` lockstep/baseline paths, `SweepRoute`, `puck bench frames --window` and `puck motion --route` after stages 3, 4, 7 and 9 cover every behaviour. | `puck search` finds zero `SweepRoute` or retired tour/window flags. |
| **11. Reference metric (conditional)** | FLIP or CGVQM against matched converged references only if stage 9 detectors miss known artifacts or produce >50% false positives. | Decided by stage 9 evidence. |

## Defects beside the stages

- [high] The lift chapter's steps are the route's slowest frames on both
  backends, with isolated simulate spikes around door swaps: rigid surface
  probes and full replica frame serialization (`WorldSessionSink.DeliverState`,
  `WorldDeliveryCursor.FrameMoved`). Profile with `puck benchmark --headless
  --route gallery` and its `frameThread` report, then separate cold rigid
  contact from delivery hitches.
- [high] `world.wait bakes` and `world.wait residency` never settle while the
  device budget presses with the detail bias short of its most: the bake's
  hold counts a bias below `SdfMeshTier.MaxBias` as coarsenable while
  `SdfResidencySelector.Decide` raises the bias only when no residency reports
  spare detail, and a raise may coarsen nothing. Owner: the memory campaign.
- [medium] The four-seat route (`world.benchmark run <route> seats <n>`) plays
  on the minimal lab (`worlds/debug/labs/minimal.puck`), not yet the debug
  world.
- [medium] A seat driver reads a stall from delivered poses, since no delivery
  carries `WorldBody.LastObstructionNormal`: publish it as a body fact
  (`ActionFact`, `BodyFacts`), carried in checkpoint and transfer sections.
- [medium] A headless run's first chapter opens on the boot's settling
  (seconds of `WorldPopulation.SolveRigidContacts` and session sinks
  composing): a windowed run settles and warms up before its first chapter
  (`settled required`), a headless one does not. Arm its first chapter after
  the boot settles, or report the settling as its own span.
- [medium] A replica dealt to a recipient who may not read a cell still carries
  the rules that read it (`WorldStateDisclosure.Disclose`): whether it should
  is [disclosure](disclosure.md)'s.
- [medium] A delta resolves the references its defaults import authors beside
  the delta, not the imported document, so a delta written elsewhere is refused
  for neighbours it cannot find: resolve beside the document that authored them
  (`WorldDefinitionFileSource`), as its file fields are.
- [low] A chapter's control-line refusals are counted at chapter end
  (`WorldSeatDriver.Refused`): count each verdict as it arrives.
- [low] An observer a full queue behind is caught up only by the next delivery
  (`WorldFederationProjectionSink.ResumeDeliveryLimit`), so a paused authority's
  observer shows an older tick; priming it needs a delivery composed outside a
  tick. Check: `puck benchmark --route gallery-quick --remote local
  --jitter-ms <n>` at a queue-filling jitter arrives with no
  `world.observation.backpressure`, and a paused observer shows the paused
  tick once drained.
- [low] Each windowed World prepares its navigation before its first route:
  bake it once into a cache keyed by its inputs.
- [low] A chapter's GPU maximum is the largest rolling window mean
  (`SampleTicks`), not the longest pass.
- [low] The sweep's windowed items about the tour's stills, threshold and
  paired tour ([sweep](open-items.md#sweep-and-visual-checks)) close when
  stage 10 deletes the tour; the crossing-back memory reading stays.
- [medium] A cold `gallery-quick` reached 217 iterations in 600 s and measured
  no chapter (a busy machine, so no verdict): read the fresh World's boot and
  first bake from a timestamped log.
- [medium] Ambertide (`worlds/concept/ambertide`) carries no benchmark route, so a
  reading mid-match is not a verdict: about 20 ms a frame on the Steam
  Machine at 1920×1080, windowed Vulkan, the authority in process, quiet, in a
  window stamped partial (a tier still baking), led by the wait on the GPU.

## Open questions

- Whether temporal resolve exposes motion vectors and validity mask for stage 9 reprojection (otherwise detectors label output uncompensated).
- Paired `puck measure` overhead of the watched-run ring and overlay to decide default-on state.
- Owner review of rebuilt debug-world route chapters and length after stage 4.

---

[Plans](README.md) · [Open items](open-items.md) · [Streaming and memory](streaming-and-memory.md)
