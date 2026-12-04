# Instrument and dance play

An active bard play style in `worlds/standard/` and `worlds/debug`: playing a worn wind instrument (analog breath trigger + four vent buttons) and dance-fighting in time to the world's shared `MusicClock`, with phrases mixing notes and moves. Built: `MusicClock`, sub-tick `$clock:<music>:phaseErrorAt` (`WorldInputMusicClock`), `player.calibrate`, `inputPatterns`, `CreationRig` / `CreationClip` pose clips and own-body effector targets (`WorldRigReads`), owning-seat pose guess (`WorldSeatInput.TryLead`), and `WorldHapticRow` / `WorldHapticDirector` (`instrument-beat-{seat}`).

## Remaining engine gaps

- **Body render lanes (gap D):** expand beyond 4 per-body render lanes (`SdfLanes`, 3 already used on the Moth) so four vents, breath and beat pulse can drive separate emissives.
- **Small-joint blended seams (gap E):** measure finger/knuckle skinning on the bare pilot hand once modeled (current moving-blend envelope allows <= 60° turn and 2-owner blends).
- **Present-latency measurement (gap H):** offer an automatic calibration starting value once [benchmark](benchmark.md#open-build-stages) stage 8 records input-to-display latency.
- **Delivered rule cues & music conditions (gaps I–K):**
  - Collect one-tick gameplay cues via `RuleEvaluator.Commit` / `WorldRuleHost.FireGameplayCue` carrying name, optional text, optional integer argument (opt-in millihertz pitch on synth patches or same-named look frame), source tick and body generation.
  - Materialize cues only on recipient snapshot delivery filtered by `WorldRecipientView` rule footprint and visible target entity (never in primers, never carried past their tick).
  - Let `puck.music.v1` scores match `cue:<name>` after recipient disclosure, propagate authored layer gain to bed emitters, and update `VoiceSynth` voice stealing (live and offline) to replace lowest gain-weighted envelope (oldest on ties) past 32 voices.
- **Crowd & per-body dependencies:** skinned/multi-slot draw bounds & coarser levels ([virtual geometry](virtual-geometry.md) D2), GPU/compiled rig motion ([visibility](visibility.md) V2), keying Moth ability pose cells by body instead of body 0, physical-pad haptics feel pass, and limb-accurate strikes/telegraphs/parries ([play](play.md#active--near-term-packages) readable interaction).

## Open stages (stages 0–1 rhythm judge & haptics exist)

- **Stage 2 — The hands play:** sculpt worn gauntlet vents on the Moth, add close hand cameras, verify `puck motion` sheets (`play-idle`, `play-walk`, `play-run`, four-note phrase), 8-frame burst without temporal trail/flicker, close finger shadows, and `puck mesh audit`.
- **Stage 3 — Sound & music answer:** wire delivered note cues with pitch arguments, music layer gain/embellishments, and beat haptics; verify `capture.start` clip and remote-authority `speaker.state` parity.
- **Stage 4 — The body dances:** author dance input mode and three moves (step, spin, leap) using `easedTimedMove` + `setVerticalVelocity`, active-tick beat-graded strikes, `puck motion` stance/camera bursts, and `--reproduce`.
- **Stage 5 — One rhythm:** author mixed note+move phrases, finisher moves, and playing-while-dancing arm/leg layering with ally haste/shield and enemy resonance effects.
- **Stage 6 — The places:** build gallery call-and-response exhibit (no HUD tutorial text), valley stage, benchmark route chapter, and full D3D12/Vulkan capture review.
- **Stage 7 — A crowd:** measure 8, 32 and 128 performers at 2560×1440 on RTX 4070 (and 32 remote) checking per-performer draws, vertices, field queries, rule work and voices scale linearly.

## The play expressions

The bard is the first of [the play expressions](../decisions/play.md#play-expressions):
the owner's answers and the order the rest are built in live there. The
pose-clip and delivered-cue designs above are written for the whole family.

---

[Plans](README.md) · [Play](play.md) · [Open items](open-items.md#dual-stick-play-and-the-moths-motion)
