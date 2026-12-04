# Instrument and dance play

An active bard play style in `worlds/standard/` and `worlds/debug`: playing a worn wind instrument (analog breath trigger + four vent buttons) and dance-fighting in time to the world's shared `MusicClock`, with phrases mixing notes and moves. Built: `MusicClock`, sub-tick `$clock:<music>:phaseErrorAt` (`WorldInputMusicClock`), `player.calibrate`, `inputPatterns`, `CreationRig` / `CreationClip` pose clips and own-body effector targets (`WorldRigReads`), owning-seat pose guess (`WorldSeatInput.TryLead`), and `WorldHapticRow` / `WorldHapticDirector` (`instrument-beat-{seat}`).

## What the owner asked for

The owner's words, verbatim, kept as evidence beside the intent:

- "Our avatar should be able to play some sort of wind instrument, like an
  Ocarina (mentioned here only so you understand what I mean, DO NOT copy the
  design). This should push our rendering in the sense that our avatar will
  have to properly articulate and have nice visual fidelity in the
  finger/hand/arm/body motions required for interesting stylized animations.
  The player will press buttons in time to some music and when they do the
  avatar will move as one might expect. This is work that goes across several
  systems in order to prove/stretch Puck's capabilities. Consider an active
  bard play style, in an action MMO setting, modernized for the futuristic
  sort of design that we're going for with moth (FireFall, MegaMan, and
  Anthem) also come to mind which should be obvious from our current moveset
  and action controls."
- "Dance fighting is a hilarious concept that the bard should employ to act as
  an additional expression which might interplay with the instrument. Also
  stresses the kinematics nicely."

The intent, in this plan's words:

1. The avatar visibly plays. Each press moves the finger, hand, arm and body
   that a player would expect it to move, and the motion holds up close.
2. Playing is timed. The player presses in time to music the world is
   playing, and the timing matters.
3. It is a way to play an action game, used while moving and fighting, and it
   sits beside the dash and the existing controls.
4. Dancing is a second expression of the same rhythm. Dance moves are attacks,
   they are funny, and they trade off with the instrument.
5. The instrument and the moves are original and belong to the Moth's
   futuristic direction. No existing instrument or game is copied.
6. The work is meant to load several systems at once and show where they must
   improve.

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

The bard is the first of [the play expressions](../decisions/play.md#play-expressions),
whose register holds the owner's answers. The pose-clip and delivered-cue
designs above are written for the whole family. The order is by what each
concept forces the engine to become, weighed against what it waits on; by the
owner's first answer, alchemy goes ahead of fitting.

| Order | Concept | What it forces |
|---|---|---|
| 1 | The bard, with a dance step that truly strikes | Rig layers masked by body part, a hand that reaches a point on its own body, a press that moves a finger before the authority's answer is shown, a rule's sound that crosses the wire, a limb whose sweep the simulation knows |
| 2 | Fitting, on a structure first and then on a body | Geometry that changes during a fight at a cost that follows the size of the change, contact that reads the change, a hand that reaches a body chosen a moment ago, a measure of fit between two fields. A structure first (a gate hinge, a breach in a wall) is one instance the existing cutter may draw, though contact would not yet feel the fit; forty bodies with forty different wounds need the new design |
| 2, beside it | Action alchemy on the ground | Lattices under many moving bodies at fight pace, per-player state in pools, the hand-off. It shares no gap with fitting, is nearly all authored data, and is the first test of slots and calls on something other than the bard |
| 3 | The dealer, table play leaving the table | Views that differ by recipient for forty moving players, a picture drawn for one viewer only, a hand-off of something hidden; it waits on [disclosure](disclosure.md)'s open work |
| 4 | Calculating by the player | Little new: mostly authored rules and a test of feel, playable early to learn whether calculating in a fight feels like being perceptive |
| Later | An echo, a body partly through a portal, worlds at two rates sharing music, geometry some viewers do not have | Each waits on a design that does not exist, and is that design's forcing function when the lead opens it |

The first tools may meet at one place, a moving gate a newcomer watches,
crosses and then helps the next person through. The design for geometry that
changes on a body is the longest piece of work here; it opens as a design lane
without waiting for the bard to finish.

---

[Plans](README.md) · [Play](play.md) · [Open items](open-items.md#dual-stick-play-and-the-moths-motion)
