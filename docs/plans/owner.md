# For the owner

What needs the owner's decision or review, kept by the lead. The lead adds an item when it arises, rewrites it as it changes, and deletes it once the owner has ruled, writing the ruling into its owning home (AGENTS.md rule 9). Open work belongs in [open items](open-items.md) and the current wave in [the wave](wave.md); this page holds only what waits on the owner.

A call here is what the engine should do, or an owner-only action. A look value is not a call (AGENTS.md, "Authors rule"): the owner corrects the worlds' looks as their art lead in the sittings below, and no step waits for a sitting. An engineering call is the lead's and sits in its packet as a "Decide" line.

## Decide

- **The Mesa ACO spill bug.** The cause is Mesa's scheduler and the report is drafted ([the upstream page](../upstream/mesa-aco-gradient-spill.md)). File it upstream with the reproduction, or leave it.
- **The mirror construct.** G16 stands as built: each limb is a template over `side`, with nothing new in the language (`pilotArm` and `pilotLeg` in `worlds/gallery/avatars/moth/body.puck`, `suitArm` and `suitLeg` in `worlds/standard/equipment/power-suit/chassis-shapes.puck`). Or the [modeling authoring plan](modeling-authoring.md)'s `mirror` block, lowered through `CreationMirror`, on the evidence that three lanes hand-mirrored three creatures; it would supersede G16 and the templates would be rewritten through it. It rides on the owner's review of that plan, whose language constructs (the `mirror` block and decision 2's builtins) wait for it before their slices are dispatched.
- **The chase camera with its back to the stair wall**: swing the boom, rise over the wall, or switch to first person there ([motion](open-items.md#dual-stick-play-and-the-moths-motion)). Beside it, the owner's side-by-side playtest of `fade` against `cutaway` in the lift and the stairwell settles which occlusion treatment is the default ([the chase camera](../decisions/play.md#the-chase-camera)).
- **GameInput**: ship or require its redistributable, which the Share button, the Elite paddles and more than four pads need, or stay on the inbox runtime ([input](open-items.md#input-channels)).
- **Feet inside session scenes.** Bodies in screens and portals plant their feet, which adds surface probes to those scenes, or stay as today with no field (`WorldSessionStampSource`).
- **A cube projection for screens on shapes**, beside the sphere the owner asked for, or sphere and cylinder alone ([screens](open-items.md#screens-on-curved-and-general-sdf-surfaces)).
- **The lift**: go on its displays as one emulated machine and its ride as an authored motion program, or leave both as they are ([debug world content](open-items.md#debug-world-content)).
- **An animation lane for the Moth**, judged through `puck motion` contact sheets: go, or wait ([motion](open-items.md#dual-stick-play-and-the-moths-motion)).
- **Eval cases cut from real lane transcripts**: allowed, or hand-written transcripts only, since session transcripts are sensitive ([agent tooling](open-items.md#agent-tooling-and-skills)).
- **A companion's wait at a door.** A companion whose hop home stays `Pending` past the destination's lease crosses later or not at all: the player may wait at the door for it, or goes on alone and is told, as today's design has it ([custody protocol](companion-redesign.md#10-owner-calls)).
- **Transmission's calls**, the design's choices first: a body's own overhangs shadow its dark side, an unresolved receiver reads dark, wrap stays thickness-independent, and `solid` is author-facing vocabulary; then the Steam Deck's budgets, which the owner confirms or sets once `transmit-identity` measurements exist on the hardware ([the plan's calls](transmission.md#the-owners-calls)). Transmission's looks are authored values the lead sets and the owner corrects as art lead.
- **The moon door's content.** The valley-to-moon door across a change of gravity is built as debug-world content on the moving-door mechanism once the owner approves its content ([portals in play](portals-in-play.md#build-order), step 15).
- **The full-size entry puzzle.** The toybox plan proposes that the flaw remembers your size, replacing the free level-3 wonder key; the flaw itself is tabled until the owner directs its route ([the proposal](toybox.md#proposed-the-flaw-remembers-your-size)).
- **Ambertide's two questions**: whether the Survey's machines move further toward the Moth suit's look, and whether a match should be shorter (seed 3 runs about twenty minutes) ([Ambertide](../../worlds/ambertide/README.md)).
- **Bake memory's next round** waits on the owner's go: attributing every native allocation to its owner, the crossings stage's storage, the mesh store's write queue and contouring in chunks ([the wave's bake-memory row](wave.md#items)).
- **The portal plaques in the gallery.** The portals lab shows the plaque; the gallery's level-3 portals take one only when the owner says how ([the wave's row](wave.md#items)).

## Owner-only actions

Beyond pushing `main`. The [security review](open-items.md#security-review)'s remainder blocks admitting players to the hosted world, not a development deploy.

- **Reporting the .NET 11 JIT GC-hole** to dotnet/runtime, with the BCL-only reproduction ([the upstream page](../upstream/dotnet-jit-inline-pinvoke-gc-info.md)).
- **An Azure OpenAI chat and embedding deployment**, which real-model runs of the agent harness and embeddings need ([debug world content](open-items.md#debug-world-content)).
- **Restoring test requirements** and the suite's keep-list: which deleted guards over non-code files return, if any ([tests](open-items.md#tests-suspended)).
- **Calling for qualification**, which returns the [quarantined gates](open-items.md#quarantined-gates).
- **Hardware for the rendering measurements**: a Steam Deck and an HDR display, once the engine meets both bars on the RTX 4070. No fundamental work waits for them.
- **Playing with real devices.** Every agent's World boots with `--devices none`, so the press's keyboard lamps and the bard's pad pulse on the beat have been read, never felt; both show in a World the owner starts with `--devices all`.

## Sittings

Each is the owner's eye on a running World.

- The Moth and the swallow, in a pair session ([the visual bar](open-items.md#the-visual-bar)'s held item), including gloves or bare hands on the off-suit pilot (sheet 04 draws gloves).
- The outdoor lighting direction: sky colour and fill, sun colour and height, shadow softness and haze ([lighting](open-items.md#lighting-and-gi)).
- Feel: the Moth's walk, run, turn and lean values, the dash, first person in the lift and stairwell ([motion](open-items.md#dual-stick-play-and-the-moths-motion)).
- Looks: the faerie; the board room and the card tables, card faces included; the lift panel and reach boxes; the gallery inspection lever's values; the glass exhibit on both backends; whether `motion-pulse` reads right now that its petals and core blend in their own groups; the bloom's scatter of 0.04 and radius of 0.08; how strongly distance fades toward blue ([terrain pass](terrain-pass.md)).
- The benchmark watched in a window: `puck benchmark --route gallery-quick --loops 2` on both backends ([the benchmark](benchmark.md)).

## Ideas awaiting review

Ideas discussed with the owner and not yet queued; none starts until the owner reviews it and says so.

- **A portal placed on a moon.** A player puts one portal on the ground and its pair on the moon, run with rather than a set piece. The moon in the sky is the moon one visits ([valley and moons](valley-and-moons.md)), so it needs a portal pair opened at runtime by a player's action as an authored rule, aim at a surface rendered at astronomical distance, and a crossing between different gravities; whether the moon admits a visitor's portal is its own grant. [Portals in play](portals-in-play.md) designs the mechanism (the moon offers sockets and grants a visitor's offer).
- **A maths room** in the gallery: a 2D grid board and a 3D floating lattice whose cells `Puck.Maths` computes in the simulation; audience, animation, interactivity and which maths leads are the owner's questions.
- **An optional self-restricting addon** that detects whether a player is automating their gameplay with Puck, identifying the game from an external catalog and judging through the addon system's observation grants; opt-in.

## Deferred

Each waits for the system it depends on; no step waits on it.

- **What a screen shared by several local seats draws.** The owner ruled that a local screen draws as the recipient its seats are, and named the one-seat case ([disclosure](disclosure.md#a-local-screen-draws-as-its-seats)). With two or more seats at one screen (a couch game of Crazy Eights), it could draw what every seat may read (the overlap of their views, each player's own hand on a private surface such as their console), fall back to the operator's view, or split the screen so each region draws its own seat's view. The owner deferred this question: it is settled later, and the one-seat step does not wait on it.
- **Three calls deferred until their systems mature**, each with its engineering consequence and the condition that brings it back in [the register](../decisions/worlds-and-federation.md#the-owners-deferred-calls): the casino product (table-local score, earned or purchased chips, tradeable stakes or real money, and for whom); whether Puck builds dealing that hides cards even from the dealer; and how the standard's layer move feels (a transition area out of combat, or a countdown in place with a rising cooldown).
- **The streaming plan's two questions**, which have defaults and block no step: how pressure feels on a turn, and what a character shows at its floor ([the plan](streaming-and-memory.md#the-owners-questions)).
- **The moons' place in the sky and the ascent**: whether the moons dominate the day or the night, and how long the ascent is, for when the moon work reaches them ([valley and moons](valley-and-moons.md#the-owners-rulings)).
- **The rebuilt debug world's route chapters and length**, reviewed after the benchmark's stage 4 ([the benchmark](benchmark.md#open-questions)).
