# The city

A bustling federated city reached via a gallery portal painting: ~2,000 scheduled citizens, ~100 vehicles, a market, ~500 lights and a day/night cycle in painterly toon style with ink outlines and selective hatching, targeting 60 FPS on RTX 4070 (1440p) and RTX 2060 (1080p), first locally and then against a remote authority. Owned end-to-end by the RTX 2060 partner session; engine gaps go to the lead.

Every citizen and vehicle is a real simulated body (never an animated prop) so players can shift between four interacting perspectives: **city builder** (top-down camera + grant-checked zoning/stall/route mutations), **driver** (possessing vehicles; road crossing rules must still yield to possessed vehicles), **citizen** (possessing scheduled walkers), and **progression-gated shifting**. Districts are authored as a generic `worlds/standard/` zone simulation (residential, commercial, industrial, agricultural, civic, port) plus a **platform-generated district** fed by hosting observation rows (storage -> warehouse stock, traffic -> vehicle flow, queues -> market lines, compute -> factory activity) with zero provider nouns in engine or world syntax.

## What the owner asked for

- **What:** a bustling city, a stress test of how Puck scales with content.
- **Where:** its own world, a separate document federated like the garden and
  the night field, reached through a portal painting in the gallery. Crossing
  teaches worlds without exposition, and the painting shows the city from the
  gallery.
- **Scale:** about 2,000 citizens with daily schedules, about 100 vehicles, a
  market, about 500 lights, and a day and night cycle. Every citizen and
  vehicle runs real engine systems (navigation, motion programs, state rules,
  lights), never an animated prop.
- **Look:** at least the quality of The Wind Waker and Borderlands: the debug
  world's painterly toon treatment and held palette, with authored ink
  outlines and selective hatching. One cohesive look with the gallery. Their
  quality is the bar; their look, characters and assets are never copied.
- **Frame bar:** 60 FPS at the highest quality on the RTX 4070 at 2560 by 1440
  and the RTX 2060 at 1920 by 1080, first with the authority in the same
  process, then against a remote authority. It is expected to miss at first;
  the misses are the engine gaps it exists to find.
- **Perspectives** (the owner's ruling): different players see and play the
  same city from different perspectives, through different game systems that
  all interact, and shifting between perspectives is a long-term player
  unlock. So every citizen and vehicle stays a real engine body under real
  systems: anything a player might take over must already run what a player
  would run.

Decided with the lead (standing rulings; the owner corrects if not): the
local topology comes first and the remote topology is stage 5's acceptance; a
player bumps and steps around citizens from stage 2, and trades at the market
from stage 3.

## Stages and acceptance

1. **Blockout and portal.** Four districts (square/market, terraces, works, quay) with separate pavement and road navigation domains, gallery painting portal, arrival/return frames, and a `citySeam` benchmark chapter. *Check:* walk in/out (`body.place`), painting shows square, `world.navigation route` reaches every district.
2. **Citizens at scale.** The standard's citizen module (`worlds/standard/citizen.puck`: the kit with `overlap` contact and `autonomy` batching, a `navigated` producer, clock-driven schedules and modular looks) exists; the city places its crowd with it, over shared district goal fields. *Check:* 2,000 active bodies (in 500-body steps), every citizen visits `>= 2` anchors/day with zero `$nav:<body>:unreachable`, player walks through crowds cleanly, `puck test --reproduce` passes.
3. **Vehicles and market.** The standard's vehicle module (`worlds/standard/vehicle.puck`: road loops as navigated stops or curve-following routes, grip shaping, crossing holds, possession and release) and market (`worlds/standard/market.puck`: stalls that move the price and one item between purse, till, stock and goods in one rule) exist; the city places about 100 vehicles and its market with them, and adds headlights. *Check:* ~100 vehicles lap loops and yield at occupied crossings; stall purchases update purse/goods/stock/till.
4. **Look and night.** ~500 lights (400 fixed + 100 headlights), authored ink/hatching via [ink](ink.md), four-sided noon/dusk/night captures passing look-critic bar beside the gallery.
5. **Remote topology.** Host city on a second authority (~2,100 movers); record `world.tick.interest-bytes` / `interest-bodies` and client frame time in motion through the square.
6. **Perspectives.** Build top-down builder camera/verbs, driving camera/bindings, citizen possession/release resuming schedules, and progression-gated unlock refusals.
7. **Zoned districts.** Move citizens/goods onto standard zone rows (farm -> granary -> market -> home) with demand-driven building level swaps and builder zoning verbs.
8. **Platform-generated district.** Drive the works/warehouses from hosting observation rows (`deal` per observed store, state-driven `inhabit` counts) locally with fixture provider and against hosted deployment; file engine gaps for traffic/queue/compute observers, approved config on federated worlds, and live regeneration without reload.

## Expected engine gaps

1. Local crowd avoidance at density beyond `FixedFlockSteering`.
2. The cost of about 500 lights: the frame's lights are binned in a spatial grid (`SdfLightGrid`) rather than a 128-light mask, so what is left is what that many cost ([illumination](illumination.md)'s direct light at scale).
3. Authored ink/hatching gaps ([ink](ink.md)).
4. Per-recipient placement projection churn (`WorldRecipientView.Placements`).
5. Nested view cost of a crowded painting (`views.nestingDepth`).
8. Per-tick awake-population scans (`WorldRuleHost.DeriveFacts`, perception image; [body-state-door](body-state-door.md) D9).

---

[Plans](README.md) · [Open items](open-items.md#the-debug-world-at-mmo-scale) · [Cross-world](cross-world.md)
