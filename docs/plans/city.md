# The city

A bustling federated city reached via a gallery portal painting: ~2,000 scheduled citizens, ~100 vehicles, a market, ~500 lights and a day/night cycle in painterly toon style with ink outlines and selective hatching, targeting 60 FPS on RTX 4070 (1440p) and RTX 2060 (1080p), first locally and then against a remote authority. Owned end-to-end by the RTX 2060 partner session; engine gaps go to the lead.

Every citizen and vehicle is a real simulated body (never an animated prop) so players can shift between four interacting perspectives: **city builder** (top-down camera + grant-checked zoning/stall/route mutations), **driver** (possessing vehicles; road crossing rules must still yield to possessed vehicles), **citizen** (possessing scheduled walkers), and **progression-gated shifting**. Districts are authored as a generic `worlds/standard/` zone simulation (residential, commercial, industrial, agricultural, civic, port) plus a **platform-generated district** fed by hosting observation rows (storage -> warehouse stock, traffic -> vehicle flow, queues -> market lines, compute -> factory activity) with zero provider nouns in engine or world syntax.

## Stages and acceptance

1. **Blockout and portal.** Four districts (square/market, terraces, works, quay) with separate pavement and road navigation domains, gallery painting portal, arrival/return frames, and a `citySeam` benchmark chapter. *Check:* walk in/out (`body.place`), painting shows square, `world.navigation route` reaches every district.
2. **Citizens at scale.** `worlds/standard/citizen.puck` kit (`overlap` contact, `autonomy`), `navigated` producers over shared district goal fields, clock-driven anchor schedules, and modular looks. *Check:* 2,000 active bodies (in 500-body steps), every citizen visits `>= 2` anchors/day with zero `$nav:<body>:unreachable`, player walks through crowds cleanly, `puck test --reproduce` passes.
3. **Vehicles and market.** `worlds/standard/vehicle.puck` (`across` shaping, road loops, headlights, crossing holds) and escrow-based market stalls. *Check:* ~100 vehicles lap loops and yield at occupied crossings; stall purchases update purse/goods/stock/till; move vehicles onto `CurveFollow` once curve followers support stand-down/resume.
4. **Look and night.** ~500 lights (400 fixed + 100 headlights), authored ink/hatching via [ink](ink.md), four-sided noon/dusk/night captures passing look-critic bar beside the gallery.
5. **Remote topology.** Host city on a second authority (~2,100 movers); record `world.tick.interest-bytes` / `interest-bodies` and client frame time in motion through the square.
6. **Perspectives.** Build top-down builder camera/verbs, driving camera/bindings, citizen possession/release resuming schedules, and progression-gated unlock refusals.
7. **Zoned districts.** Move citizens/goods onto standard zone rows (farm -> granary -> market -> home) with demand-driven building level swaps and builder zoning verbs.
8. **Platform-generated district.** Drive the works/warehouses from hosting observation rows (`deal` per observed store, state-driven `inhabit` counts) locally with fixture provider and against hosted deployment; file engine gaps for traffic/queue/compute observers, approved config on federated worlds, and live regeneration without reload.

## Expected engine gaps

1. Serial kit-body advance (2,000 serial transactions/tick; [engine job system](engine-job-system.md)).
2. Rules cannot designate a point (`WorldBodyDesignationKind` only allows `Body` and `Clear`, not `WorldTargetDesignation.AtPoint`).
3. Local crowd avoidance at density beyond `FixedFlockSteering`.
4. Many-lights ceiling (128/frame vs ~500; [illumination](illumination.md#the-build-order)).
5. Authored ink/hatching gaps ([ink](ink.md#build-order)).
6. Per-recipient placement projection churn (`WorldRecipientView.Placements`).
7. Nested view cost of a crowded painting (`views.nestingDepth`).
8. Per-tick awake-population scans (`WorldRuleHost.DeriveFacts`, perception image; [body-state-door](body-state-door.md) D9).

---

[Plans](README.md) · [Open items](open-items.md#the-debug-world-at-mmo-scale) · [Cross-world](cross-world.md)
