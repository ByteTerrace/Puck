# For the owner

What needs the owner's decision or review, kept by the lead. The lead adds an item when it arises, rewrites it as it changes, and deletes it once the owner has ruled, writing the ruling into its owning home (AGENTS.md rule 9). Open work belongs in [open items](open-items.md) and the current wave in [the wave](wave.md); this page holds only what waits on the owner.

A call here is what the engine should do, or an owner-only action. A look value is not a call (AGENTS.md, "Authors rule"): the owner corrects the worlds' looks as their art lead in the sittings below, and no step waits for a sitting. An engineering call is the lead's and sits in its packet as a "Decide" line.

## Decide

- **The chase camera with its back to the stair wall**: swing the boom, rise over the wall, or switch to first person there ([motion](open-items.md#dual-stick-play-and-the-moths-motion)). Beside it, the owner's side-by-side playtest of `fade` against `cutaway` in the lift and the stairwell settles which occlusion treatment is the default ([the chase camera](../decisions/play.md#the-chase-camera)).
- **Folding together the fixes for the station room's expansion**, once the running lanes (the shared board-station
  layer, the hidden-ranks fixes, the fold spread over ticks) have landed. The owner asked to settle which options to
  combine then. The measured causes and the candidate fixes (a station's content defined once and instanced by place, one
  token pool a station shared by its games, large functions as shared subprograms, the gallery's tree shades and cel
  materials) are in [the open item](open-items.md#the-debug-world-at-mmo-scale).
- **The modeling plan's remaining language constructs.** The rotation builtins, `relativeTo` placement and named frames wait for the owner's review of [the modeling authoring plan](modeling-authoring.md) before their slices are dispatched.

## Owner-only actions

Beyond pushing `main`. The [security review](open-items.md#security-review)'s remainder blocks admitting players to the hosted world, not a development deploy.

- **An Azure OpenAI chat and embedding deployment**, which real-model runs of the agent harness and embeddings need ([debug world content](open-items.md#debug-world-content)).
- **Hardware for the rendering measurements**: a Steam Deck and an HDR display, once the engine meets both bars on the RTX 4070. No fundamental work waits for them.
- **Playing with real devices.** Every agent's World boots with `--devices none`, so the press's keyboard lamps and the bard's pad pulse on the beat have been read, never felt; both show in a World the owner starts with `--devices all`.

## Sittings

Each is the owner's eye on a running World.

- The Moth and the swallow, in a pair session ([the visual bar](open-items.md#the-visual-bar)'s held item), including gloves or bare hands on the off-suit pilot (sheet 04 draws gloves).
- The outdoor lighting direction: sky colour and fill, sun colour and height, shadow softness and haze ([lighting](open-items.md#lighting-and-gi)).
- Feel: the Moth's walk, run, turn and lean values, the dash, first person in the lift and stairwell ([motion](open-items.md#dual-stick-play-and-the-moths-motion)).
- Looks: the faerie; the board room and the card tables, card faces included; the lift panel and reach boxes; the gallery inspection lever's values; the glass exhibit on both backends; whether `motion-pulse` reads right now that its petals and core blend in their own groups; the bloom's scatter of 0.04 and radius of 0.08; how strongly distance fades toward blue ([terrain pass](terrain-pass.md)).
- The benchmark watched in a window: `puck benchmark --route gallery-quick --loops 2` on both backends ([the benchmark](benchmark.md)).

## Deferred

Each waits for the system it depends on, or the owner held it; no step waits on it.

- **What a screen shared by several local seats draws.** The owner ruled that a local screen draws as the recipient its seats are, and named the one-seat case ([disclosure](disclosure.md#a-local-screen-draws-as-its-seats)). With two or more seats at one screen (a couch game of Crazy Eights), it could draw what every seat may read (the overlap of their views, each player's own hand on a private surface such as their console), fall back to the operator's view, or split the screen so each region draws its own seat's view. The owner deferred this question: it is settled later, and the one-seat step does not wait on it.
- **Three calls deferred until their systems mature**, each with its engineering consequence and the condition that brings it back in [the register](../decisions/worlds-and-federation.md#the-owners-deferred-calls): the casino product (table-local score, earned or purchased chips, tradeable stakes or real money, and for whom); whether Puck builds dealing that hides cards even from the dealer; and how the standard's layer move feels (a transition area out of combat, or a countdown in place with a rising cooldown).
- **The streaming plan's two questions**, which have defaults and block no step: how pressure feels on a turn, and what a character shows at its floor ([the plan](streaming-and-memory.md#the-owners-questions)).
- **The moons' place in the sky and the ascent**: whether the moons dominate the day or the night, and how long the ascent is, for when the moon work reaches them ([valley and moons](valley-and-moons.md#the-owners-rulings)).
- **The rebuilt debug world's route chapters and length**, reviewed after the benchmark's stage 4 ([the benchmark](benchmark.md#open-questions)).
- **The Steam Deck's transmission budgets.** The Deck is measured at Full quality for three cascades inside its 22.2 ms frame, with a live-byte budget at the portal stop; the owner confirms or sets the budgets once `transmit-identity` measurements exist on the hardware ([the plan's calls](transmission.md#the-owners-calls)).
- **An animation lane for the Moth**, judged through `puck motion` contact sheets. The owner held it for later ([motion](open-items.md#dual-stick-play-and-the-moths-motion)).
- **The moon door's content.** The owner held it: not yet. The valley-to-moon door across a change of gravity is built as debug-world content on the moving-door mechanism once the owner approves its content ([portals in play](portals-in-play.md#build-order), step 15).
- **The full-size entry puzzle.** The owner kept it tabled: the flaw stays tabled and the level-3 wonder key stays free ([the proposal](toybox.md#proposed-the-flaw-remembers-your-size)).
- **The portal plaques in the gallery.** The owner held them: the gallery's portals stay without plaques for now. The portals lab shows the plaque ([the wave's row](wave.md#items)).
