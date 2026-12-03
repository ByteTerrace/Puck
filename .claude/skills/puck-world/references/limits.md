# Limits worth knowing

Capacities and behaviours of the live World that a document author or a change
meets by surprise. [The skill](../SKILL.md) routes here.

- Rigid creation copies share one local bake and palette. Each live copy owns one root transform and one draw; articulated creations add only independently moving part slots. Storage grows from the live world, without a fixed registration or per-creation shape budget. Catalog geometry emits only for looks in use, with detail chosen by projected size. The actual render envelope, GPU draw/vertex counters, baked groups and resident bytes describe the cost. Scope depth is 4, screens are unbounded (a residency holds `SdfProgramBuilder.MaxScreenSurfaces` slots for the resident ones) and bounded volumes 64; representation overflow refuses explicitly.
- XInput caps at four pads locally; HID pads are uncapped.
- Inhabitants are numbered from the top of `bodies.capacity` down, the first
  inhabited placement highest (`game-station-deck.puck`'s deck, `shapes.puck`'s `cardBodies`). A rule row keyed
  by body number keeps its keys across a count change only when its placements
  come last, just above the seats' reserve (the prior-art `experimental/debug-world/pond.puck`).
- A destination whose frames show another world through a session source boots
  and ticks that world beside it: booting `garden.puck` alone runs the debug
  world too, so a garden boot is held unless it drops those frames, as a
  scenario or measurement that reads none of it does
  (the prior-art `experimental/debug-world/garden-tests.puck`).
- The debug world uses the analytic contact provider (`collision.requirements`
  empty). Which primitive collides how (rounded and chamfered boxes,
  superellipsoids, rims and their inward-error bound, oriented bounds) is the
  [physics reference](../../../../docs/reference/physics.md#contact-and-rigid-body-kernels)'s;
  which creation shapes contact admits is
  [sdf-authoring's](../../sdf-authoring/references/shapes.md#contact-admission); and
  how a relieved, twisted, bent or carved creation collides as its drawn field,
  narrowed to exact pieces away from a carve, is
  [physics'](../../physics/SKILL.md#contracts-that-bite).
  So a river's channel is cut with subtractions (`riverChannel`,
  `worlds/standard/water.puck`) and its ground patch away from the channel costs
  no more than a box. The Moth's capsule is set per form (`height` and `radius`
  of each `playerForm` in `worlds/gallery/avatars/moth/contract.puck`); an edge's
  step-up clearance is measured at the local touched edge plus its fillet
  ([physics](../../../../docs/reference/physics.md)).
- The hall builds a doorway, window or stairwell as a union of boxes around the
  opening, and keeps 2.4 m of headroom over every tread and landing (her height
  plus the 0.3 m step-up raise). `worlds/gallery/building/building.puck` is the
  worked building, its modules composed per floor under one root frame
  (position, yaw and uniform scale, `worlds/standard/frame.puck`;
  [gallery.md](../../../../worlds/gallery/README.md#the-modules)): a stair in each
  corner of 0.25 m risers, finer toward level 1 where a body shrinks (the
  standard's `switchbackStair` and `spiralStair` kit pieces, one copy a storey),
  slabs holed over each well by `boundsCutAll` (`worlds/standard/bounds.puck`),
  and two glass lifts.
- A kit whose collider differs from the body's last one (a kit `select` by a
  body register: the suit, noclip) steps the body to the nearest pose up its
  axis or along world X or Z where the new volume is not embedded, as far as the
  kit's `motion.embedEscape` (`WorldBody.EscapeEmbedding`; the standard's
  motions author 8 m, the engine default 0 searches nothing), never down: the
  ordinary solve's shallowest push from deep inside a box can be down through
  the floor. The search does not sweep, so a reach longer than the room can set
  the body past a ceiling. The standard's
  noclip (`worlds/standard/noclip.puck`) is a collider-less free-flight kit
  selected by its `noclip` body register, ahead of any suit selector; the debug
  world folds it into the Moth's `form` register (`worlds/debug/noclip.puck`).
- A moving floor is a solid placement scaled by authority-state `sizeBy`, or an attached solid placement riding a body (`attach` plus
  `solid`, analytic provider only); a body grounded on it rides its translation
  and yaw through the same narrowphase and slope test as ordinary contact.
  `motion.groundSnap` follows downward surfaces within an authored reach;
  jump and launch operations release grounding. Each of the gallery's
  lifts moves its car body with a rule that `poseCell`s it along a box topology
  of 1/16 m layers each tick, so its speed and floor stops are exact; one set of
  rules over the cars (`forEach: liftAt`) runs both. A car's platform, cab, doors
  and buttons attach to the car by its placement's name
  (`attach { placement: "lift-car-north" }`), which resolves to the
  body that placement spawned (`WorldPlacementAttach.TryCarrier`), so no row
  holds a body's index and an import ahead of the gallery moves nothing. An
  attachment by `bodyIndex` still names a slot, which tracks population
  capacity and import order: prefer the placement's name wherever the carrier
  is an inhabited placement. The rule's `poseCell` names the building's root as
  its `frame`, so the topology's cells are read in the building's own frame.
- An attached placement can also `respond` to state: the shown prototype and
  its colliders swap while its attachment stays intact. A lift's car doors
  and indicator use this; `inhabit` and `faceSources` still refuse `respond`.
  A response holds up to `WorldResponseCapacity.MaxEntries` entries, its
  holding a set of entries held as machine words (`WorldResponseHolding`), and
  may show an animated creation, which the stamp pool draws while it shows; a row
  that can show one carries no distribution or mirror. Each of the gallery's
  display stations can show every exhibit of the catalog, motion ones included,
  this way (`displayPlacements` in `worlds/gallery/shapes.puck`). A game station's
  tokens are bodies instead (`worlds/standard/holodeck.puck`), since a player
  lifts and knocks them.
- A portal face can carry `routes` (`WorldFaceRoutes`): a list of destinations
  and the state cell that chooses one, so a rule's write points the door
  elsewhere without a document edit. The authority's door scan reads the cell
  once a tick and records the route beside the door's closure
  (`WorldPortalClosures.SetRoute`); the crossing, the window's session and the
  counterpart a window fits through all follow that one record
  (`WorldFaceRouting.On`/`To`). A cell naming no entry takes the fallback
  route: the face itself by default (`WorldFaceRoutes.SelfDestination`, a
  mirror: the window observes its own world, sharing that world's one image,
  fits a reflection, and the crossing steps the traveller back out of the
  face), an authored `fallback`, or `closes`. A destination that does not
  resolve, cannot start or refuses falls back to the mirror too
  (`DeclaredSessions`' selves, `ReturnRefusedPortalCrossing`).
  `world.portals` names a routed door's `route=<n>/<count>`. The standard's
  portal module routes a portal by its control panel's `panelChoice`
  (`worlds/standard/portal.puck`, `panel.puck`; gallery.md, "The portals").
- A placement turns about its own up axis with a `turn` facet
  (`WorldPlacementTurn`): `clock`, `rate` and `phase`, each a literal or a
  numeric state binding, give `phase + rate × clock` turns on top of its yaw.
  Nothing integrates it: a clock slot carrying `advance(perSecond:)` turns it
  with no rule a tick, a rate of 0 holds it, and a rule that changes the rate
  rebases the phase in the same write (`phase += (rate − new) × clock`) so the
  angle stays where it stood. The drawn copy turns every frame over the
  presented values (`WorldTurnedPose`, the stamp pool and the rigid copies), a
  solid row's colliders every tick in fixed point
  (`WorldPlacementTurn.YawRadiansAt`, the moving rows
  `WorldPlacementStamp.CollidesLive` names), so a body rides it. A turning row
  carries no distribution, mirror, inhabit, deal, board, pointer, spatial or
  surface facet and parents nothing (`WorldPlacement.HasStaticFrame`).
  `world.turns` reads each turning row's angle. The gallery's twelve
  turntables are the worked example (gallery.md, "Display consoles").
- A placement can carry a pointer surface (`pointer`, `WorldPointerSurface`): a
  rectangle in its frame that a seat's pointer ray maps onto in fixed point, with
  named regions (a list region divides into rows). Rules read it through the
  `$pointer:` operand as they read a `Simulation` screen's face
  ([engagement](engagement.md#worldscreenrouteinput--where-a-pointer-hit-on-the-screen-goes)).
  The gallery's display consoles are the worked example: each sweeps the
  contacts on its glass (`forEach: contacts(display-<id>-screen)` with
  `contact(each, region|row, <id>)`), the one door a finger, a pen and a mouse
  click share, so no console reads `pointer(…, press, tap)` beside it and a click
  never answers twice.
- A moving carrier, a solid response swap or a field lattice's step wakes only
  the parked rigid bodies whose bounds, grown by the contact reach (two contact
  skins) and the rigid support probe's travel, meet the box its changed
  colliders or the changed lattice's read bounds cover; an install or a
  half-space wakes every one. A lattice cell no body reads (a store, a solid
  under the analytic provider) wakes nothing. A ride, a door or a flowing
  lattice that lags the tick shows as `world.counters physics.bodies` (and `puck
  bench world`'s `physics.bodies.advances`) per tick far above the idle count
  ([server README](../../../../src/Puck.World.Server/README.md)).
