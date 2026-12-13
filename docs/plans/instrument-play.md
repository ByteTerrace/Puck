# Instrument and dance play

An active bard play style in `worlds/standard/` and `worlds/debug`: playing a worn wind instrument (analog breath trigger + four vent buttons) and dance-fighting in time to the world's shared `MusicClock` (`WorldInputMusicClock`, `CreationRig`, `CreationClip`, `WorldHapticDirector`), with phrases mixing notes and moves. One feature lead lane holds every lane of this plan to its stage's checks; the work is owner-requested and high priority.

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
5. The instrument and the moves are original and belong to the avatar's
   futuristic direction. No existing instrument or game is copied.
6. The work is meant to load several systems at once and show where they must
   improve.

The feature is accepted only by stage 6's end-to-end capture series, judged
against the owner's words and [the concept pack](../game/art/instrument-play-pack/README.md).

## Remaining engine gaps

- **The research round:** readable hand and finger animation and procedural
  against authored layering have no synthesis in the tree;
  [pose clips](instrument-play/pose-clips.md#what-the-research-round-could-change)
  names the choices it could overturn.
- **Body render lanes (gap D):** expand beyond 4 per-body render lanes (`SdfLanes.SlotCount`; a power suit with a back item uses all four) so four vents, breath and beat pulse can drive separate emissives.
- **Small-joint blended seams (gap E):** measure finger/knuckle skinning on the unsuited form's bare hand once modeled (current moving-blend envelope allows <= 60° turn and 2-owner blends).
- **Present-latency measurement (gap H):** offer an automatic calibration starting value once [benchmark](benchmark.md#open-build-stages) stage 8 records input-to-display latency.
- **The pose clips' remaining steps:** step 8's windowed readings, and step 9, the avatar's hand, which is stage 2 below ([pose clips](instrument-play/pose-clips.md#steps-each-with-its-check)).
- **Delivered cues' remaining defects** are [media and capture](open-items.md#media-and-capture)'s: a late listener is not primed with the score's state, and a cue, beat or bar boundary defeats a projection's throttle.
- **Crowd & per-body dependencies:** skinned/multi-slot draw bounds & coarser levels ([virtual geometry](virtual-geometry.md#open-build-order) G3a and G3b), GPU/compiled rig motion ([visibility](visibility.md) V2c), the humanoid's ability pose cells for every body rather than the first four seats' ([the avatar modules](open-items.md#the-avatar-modules)' per-body presentation state), physical-pad haptics feel pass, and limb-accurate strikes/telegraphs/parries ([play](play.md#readable-interaction) readable interaction).
- **The rig's cost to other clients:** the rig's caps are off and a world's creations pay a counted cost (`sdf.creations.terms.evaluated`, `sdf.creations.effectors.solves`). A visiting look's rig is work another client must do, and admitting it waits on a budget the plan that admits visiting looks owns.
- **The debug tooling's Go and Tour pages:** the bard holds both triggers, so bringing those pages back needs another modifier or a context (a small authored-controls lane).
- [low · unconfirmed] In `puck test` a press scheduled in tick T landed in the judge's interval T+2: find whether the harness or the ingress adds the tick.

## Open stages (stages 0–1 rhythm judge & haptics exist)

- **Stage 2 — The hands play:** sculpt worn gauntlet vents on the default character's suits, add close hand cameras, verify `puck motion` sheets (`play-idle`, `play-walk`, `play-run`, four-note phrase), 8-frame burst without temporal trail/flicker, close finger shadows, and `puck mesh audit`. The art pack's chase view hides the instrument's vent lights at four metres: this stage places or lights the deck so a chase camera reads it.
- **Stage 3 — Sound & music answer:** wire the instrument's notes as delivered cues with pitch arguments (the engine side, `emitCue` and `pitchFromCueArgument`, is in [the audio reference](../reference/audio.md#delivered-rule-cues)), music layer gain/embellishments, and beat haptics; verify `capture.start` clip and remote-authority `speaker.state` parity.
- **Stage 4 — The body dances:** author dance input mode and three moves (step, spin, leap) using the `timedMove` effect + `setVerticalVelocity`, active-tick beat-graded strikes, `puck motion` stance/camera bursts, and `--reproduce`.
- **Stage 5 — One rhythm:** author mixed note+move phrases, finisher moves, and playing-while-dancing arm/leg layering with ally haste/shield and enemy resonance effects.
- **Stage 6 — The places:** build gallery call-and-response exhibit (no HUD tutorial text), valley stage, benchmark route chapter, and full D3D12/Vulkan capture review.
- **Stage 7 — A crowd:** measure 8, 32 and 128 performers at 2560×1440 on RTX 4070 (and 32 remote) checking per-performer draws, vertices, field queries, rule work and voices scale linearly. It waits on [virtual geometry](virtual-geometry.md)'s bounds for many-part bodies and the benchmark's remote route.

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

[Plans](README.md) · [Play](play.md) · [Open items](open-items.md)
