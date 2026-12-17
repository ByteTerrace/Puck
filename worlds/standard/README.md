# Puck standard library

Reusable `.puck` modules for movement, cameras, skies, physics, UI, avatars, companions, portals, and tabletop games. Instead of reimplementing controls, fall recovery, or lighting in every world, import what you need from `worlds/standard/`.

Every exported template, function, and constant—along with its parameters and defaults—is indexed in the [standard library reference](../../docs/reference/standard-library.md), or searchable from the CLI with `puck library <terms>`.

---

## Quickstart recipes

Because standard modules compose directly into your world document, you can build up capabilities incrementally. The examples below assume your world file lives under `worlds/<your-world>/` (one folder beside `worlds/standard/`).

### 1. Minimal playable world

Importing [`walker.puck`](walker.puck) pulls in [`standard.puck`](standard.puck) (input channels, key bindings, theme, chase camera, in-world editor, physics defaults) along with a 1.7 m walking capsule avatar. Add a floor slab, gravity, spawn point, and seat count to boot a runnable world:

```puck
schema: "puck.world.definition.v1"
documentId: "quickstart-minimal"

import "../standard/walker"
import "../standard/gravity"
import "../standard/bounds"

gravity: uniformGravity()

spawnPoints [
  { id: "start", position [0, 0, 0], yawDegrees: 0 }
]

bodies {
  capacity: 4
  localSeats: 1
  seatSpawns [start]
}

floorSlab(id: "floor", halfX: 16, halfZ: 16)
```

### 2. Sky, fall recovery, and a repeating timer

Layer [`skies.puck`](skies.puck), [`stars.puck`](stars.puck), [`recovery.puck`](recovery.puck), and [`timers.puck`](timers.puck) to add daylight, respawn any body that falls off the platform, and tick a world timer without polling every frame:

```puck
schema: "puck.world.definition.v1"
documentId: "quickstart-sky-timers"

import "../standard/walker"
import "../standard/gravity"
import "../standard/bounds"
import "../standard/skies"
import "../standard/stars"
import "../standard/place"
import "../standard/recovery"
import "../standard/timers"

gravity: uniformGravity()

spawnPoints [
  { id: "start", position [0, 0, 0], yawDegrees: 0 }
]

bodies {
  capacity: 4
  localSeats: 1
  seatSpawns [start]
}

floorSlab(id: "floor", halfX: 12, halfZ: 12)

render {
  lighting { lights [sunlight()] }
  sky { clearDay(cloudiness: 0.35) }
  atmosphere { clearDayAir() }
}

fallRecovery(spawn: "start", floor: -20)
repeatingTimer(name: "bell", period: 5s)
```

### 3. Framed portal door

[`portal.puck`](portal.puck) builds framed doors whose glass renders a live window into another world (or acts as a working reflection mirror when unconnected):

```puck
schema: "puck.world.definition.v1"
documentId: "quickstart-portal"

import "../standard/walker"
import "../standard/gravity"
import "../standard/bounds"
import "../standard/portal"

gravity: uniformGravity()

let portalList = [
  portalOf(
    id: "home-mirror",
    x: 0,
    z: -4,
    yaw: 180,
    look: portalStanding(color: "#245F5C")
  )
]

portalsPlaced(portals: portalList)

spawnPoints: concat(
  [{ id: "start", position [0, 0, 0], yawDegrees: 0 }],
  portalSpawns(portalList)
)

bodies {
  capacity: 4
  localSeats: 1
  seatSpawns [start]
}

floorSlab(id: "floor", halfX: 14, halfZ: 14)
```

### 4. Customising defaults and overrides

Because `.puck` documents compose by row `id` and record merge (`with`), you can start from standard presets and tune individual values without copying whole modules:

```puck
schema: "puck.world.definition.v1"
documentId: "quickstart-custom"

import "../standard/standard"
import "../standard/gravity"
import "../standard/bounds"
import "../standard/collision-policy"
import "../standard/occlusion"
import "../standard/player/player"
import "../standard/player/actions"

let customBody = playerForm(
  name: "body",
  kit: "runner",
  look: "runner",
  height: 1.7,
  radius: 0.3,
  speed: 6,
  actions: [sprintAction(multiplier: 1.75), jumpAction(speed: 7)],
  camera: bodyCamera(1.7)
)

player(avatar: playerAvatar(name: "runner", body: customBody), rig: "runner-camera", wall: null)
collision: bodyCollision

prototypes {
  prototype "runner" {
    occlusion: bodyOcclusion
    document {
      name: "runner"
      schema: "puck.creation.v2"
      palette [{ color: "#5FA8A3", roughness: 0.5, specular: 0.1 }]
      shape Capsule "body" { material: 0, position [0, 0.3, 0], scale [0.3, 2.2, 0.3] }
    }
  }
}

looks [
  { name: "runner", scale: 1, source: creation(prototypeId: runner), motion { replayFrames: false, secondsPerFrame: 0 } }
]

spawnPoints [{ id: "start", position [0, 0, 0], yawDegrees: 0 }]
bodies { capacity: 4, localSeats: 1, seatSpawns [start] }
gravity: uniformGravity()
floorSlab(id: "floor", halfX: 16, halfZ: 16)
```

---

## Module catalogue

### Core, bodies, and world rules

| Module | What it provides |
|---|---|
| [`standard.puck`](standard.puck) | Default bundle importing input, quality tiers, skin, controls, chase camera, editor, companions, physics, visitors, and character defaults |
| [`inputs.puck`](inputs.puck) | Standard movement, camera look, jump, sprint, dash, interact, and UI input channel declarations |
| [`controls.puck`](controls.puck) | Default control bar and context-switching binding overlays (on-foot, piloting, tabletop, menu, tuning) |
| [`pad-kit.puck`](pad-kit.puck) | Shared gamepad modifier/chord layout constants and button labels |
| [`character.puck`](character.puck) | Default local seat spawning, identity template wiring, and movement/look speed tuning |
| [`identity.puck`](identity.puck) | Default account character template (`player`) with home and cross-world persistent record pools |
| [`visitors.puck`](visitors.puck) | Default admission policy allowing remote players to join and control a body |
| [`agreement.puck`](agreement.puck) | Cross-world handshake template for offers, leases, and reciprocal grants |
| [`player-rows.puck`](player-rows.puck) | Lazy-populated per-body `Int`/`Fixed`/`Text` table helper so rules scale cleanly with dynamic player counts |
| [`spread-arrivals.puck`](spread-arrivals.puck) | Fan-out arrival spacing around shared spawn points |
| [`timers.puck`](timers.puck) | Due-list `lapsingFlag` (optional `gatesDrive` input lock) and `repeatingTimer` clocks |
| [`recovery.puck`](recovery.puck) | Out-of-bounds trigger volumes and automatic spawn recovery (`fallDepths`, `fallRecovery`) |
| [`place.puck`](place.puck) | Minimal invisible trigger prototype (`"place"`) for regions and sensors |
| [`reach.puck`](reach.puck) | Proximity interaction zones (`reach`) and `pressing()` edge helpers |
| [`quality.puck`](quality.puck) | Device graphics quality presets (`low`, `medium`, `high`) |
| [`benchmark.puck`](benchmark.puck) | Optional frame-timing benchmark HUD panel and automated `walker` seat program |
| [`seat-programs.puck`](seat-programs.puck) & [`route-steps.puck`](route-steps.puck) | Automated pan/flight seat programs and route-scripting helpers |
| [`motion-watch.puck`](motion-watch.puck) | Movement telemetry assertions for test routes |
| [`chance-tables.puck`](chance-tables.puck) | Exact fixed-point dice, bag/deck hand probability, and fingerprint tables |
| [`utilities.puck`](utilities.puck) | Connected-component supply/demand resource grids (`utilityGrid`, `shareSupply`, `allOrNothingSupply`) |

### Physics, movement, and navigation

| Module | What it provides |
|---|---|
| [`physics.puck`](physics.puck) | Standard world physics tick, solver step, and motion defaults |
| [`collision-policy.puck`](collision-policy.puck) | Standard body collision presets (`bodyCollision`) |
| [`kits.puck`](kits.puck) | Reusable physics capsule, gravity/sink envelopes, walker motion (`walkerMotion`), and rigid prop kits (`pieceKit`) |
| [`motion.puck`](motion.puck) | Grounded walk motion program, step-up curves, slope limits, and `faceAt` steering |
| [`gravity.puck`](gravity.puck) | Uniform gravity (`uniformGravity`), planetary/point attractors, launch pads, and gravity switches |
| [`noclip.puck`](noclip.puck) | Toggleable free-flight debug body mode |
| [`domains.puck`](domains.puck) | Surface navigation domain constructors (`surfaceDomain`, `placeDomain`) and town road/pavement areas |
| [`citizen.puck`](citizen.puck) | Scheduled crowd NPC walkers navigating domain networks |
| [`vehicle.puck`](vehicle.puck) | Autonomous/possessable road carts following curves or domain routes |
| [`ship.puck`](ship.puck) | Boardable flying skiff craft with hover, touchdown flare, gravity alignment, and cross-portal piloting |
| [`size.puck`](size.puck), [`size-hold.puck`](size-hold.puck), [`size-field.puck`](size-field.puck), [`size-tunnel.puck`](size-tunnel.puck) | Dynamic body scaling registers, spatial scaling zones along paths/arcs, and continuous-scale bored tunnels |
| [`time-field.puck`](time-field.puck) | Castable local time-dilation spheres slowing enclosed targets and bodies |
| [`contact-course.puck`](contact-course.puck) | Step-up, slope-angle, and rim geometry test courses |

### Cameras, visuals, environment, and audio/UI

| Module | What it provides |
|---|---|
| [`camera.puck`](camera.puck) | Declarative camera programs (`chaseCamera`, `ridingCamera`, `overviewCamera`, `lookCamera`) and smoothing presets |
| [`free-camera.puck`](free-camera.puck) | Toggleable detached spectator/free camera |
| [`side-on.puck`](side-on.puck) | 2.5D side-scrolling camera framing and movement constraints |
| [`overhead.puck`](overhead.puck) | Strategy/top-down pan camera seat framing |
| [`cinematic.puck`](cinematic.puck) | Smooth cubic-fitted multi-key camera cutscenes (`cinematicShot`) |
| [`lens.puck`](lens.puck) | See-through X-ray camera cutting through intervening walls along the sightline |
| [`skies.puck`](skies.puck) & [`stars.puck`](stars.puck) | Clear/overcast sky presets, fog atmospheres, `sunlight()`, and orbiting stars |
| [`terrain.puck`](terrain.puck) | Sculpted crater/basin wall sectors with fixed-point fBm relief collisions |
| [`water.puck`](water.puck), [`hydrology.puck`](hydrology.puck), [`rainfall.puck`](rainfall.puck) | Conserved water cycle lattice, waterfalls/pools/streams, and rain weather |
| [`foliage.puck`](foliage.puck), [`conifer.puck`](conifer.puck), [`fir-fiber.puck`](fir-fiber.puck), [`limbs.puck`](limbs.puck) | Procedural trees, climbable limbs/walkways, conifers, and fibre-optic lights |
| [`scatter.puck`](scatter.puck) & [`paths.puck`](paths.puck) | Weighted surface scatterers, Bezier/rounded polylines, and path exclusion masks |
| [`wood.puck`](wood.puck), [`colors.puck`](colors.puck), [`shading.puck`](shading.puck), [`styles.puck`](styles.puck), [`ink.puck`](ink.puck), [`tones.puck`](tones.puck) | Colour math, procedural bark/timber, SDF shaders, cel shading, edge ink outlines, and tone curves |
| [`occlusion.puck`](occlusion.puck), [`form-transition.puck`](form-transition.puck), [`rig.puck`](rig.puck), [`mirror.puck`](mirror.puck) | Analytic occlusion proxies, mote/piece body-swap transitions, rig drivers/curves, and left/right mirroring |
| [`bounds.puck`](bounds.puck) & [`architecture.puck`](architecture.puck) | Floor slab helpers, walls/doorways, stairs, windows, plinths, arcade cabinets, TV sets, and lamps |
| [`climbing.puck`](climbing.puck) & [`construction.puck`](construction.puck) | Holdable climbing walls/grips and socketed snap-build plates/diggable blocks |
| [`editor.puck`](editor.puck) & [`look-tuning.puck`](look-tuning.puck) | In-world placement editor (`Build`) and live material/lane tuner (`Tune`) |
| [`flashlight.puck`](flashlight.puck) & [`marks.puck`](marks.puck) | Shared hand torches (`flashlight`), group world pings, and persistent character marks |
| [`displays.puck`](displays.puck), [`skin.puck`](skin.puck), [`inter.puck`](inter.puck), [`maps.puck`](maps.puck) | Self-emissive displays, CRT material, vendored Inter font, and top-down minimaps |
| [`portal.puck`](portal.puck), [`panel.puck`](panel.puck), [`learn-panel.puck`](learn-panel.puck) | Framed portal windows/mirrors, paginated pedestal control panels, and interactive SDF formula UI |
| [`menu.puck`](menu.puck) & [`worn-screen.puck`](worn-screen.puck) | Diegetic forearm menu screen with pages for companions, quests, marks, and notes |
| [`market.puck`](market.puck) & [`sealed.puck`](sealed.puck) | Atomic shopkeeper stalls and seat-disclosed sealed state inboxes |
| [`rhythm.puck`](rhythm.puck), [`instrument.puck`](instrument.puck), [`typing.puck`](typing.puck) | Musical beat-judging rules, wind instrument chords, and keyboard typing minigame |
| [`machines.puck`](machines.puck) & [`learning/text.puck`](learning/text.puck) | Emulator machine configs (`brickMachine`, `advancedBrickMachine`, `deckMachine`) and 8x8 glyph text layout |

### Avatars, fighting, equipment, and companions

| Directory / Module | Guide & Summary |
|---|---|
| [`player/`](player/player.puck) | Avatar-agnostic [`player`](player/player.puck) wiring and composable movement [`actions`](player/actions.puck) (sprint, jump, dash, mantle, climb, jetpack, swim, lock-on) |
| [`walker.puck`](walker.puck) | Ready-to-use 1.7 m capsule walker avatar over [`player/player.puck`](player/player.puck) |
| [`avatar/`](avatar/README.md) | Modular humanoid rig, head, [unsuited form](avatar/humanoid/unsuited.md), appearance roles, and default character (`defaultAvatar`) |
| [`equipment/`](equipment/README.md) | Modular power-suit chassis, detachable armour pieces, colourways, and thruster/helmet sets |
| [`fighting/`](fighting/fighting.puck) & [`combat/`](combat/match.puck) | Melee strike/parry/grab/throw rules (`fighting.puck`, `moves.puck`) and arena matches, power-up gems, and weapon props |
| [`companion.puck`](companion.puck), [`companions.puck`](companions.puck), [`companion-roster.puck`](companion-roster.puck), [`companion-expression.puck`](companion-expression.puck), [`companions/`](companions/kinds.puck), [`quests.puck`](quests.puck), [`lockon.puck`](lockon.puck) | Flying companion actor (`addons/companion.wat`), unlock facts, mood rigs, Mintstitch & Tangerine roster, quests, and camera lock-on |

---

## Playing with a pad

View (Back) switches between play and Build. Hold a trigger to change the
binding bar and release it to return. The letters below use the Deck layout.

| Page | Controls |
|---|---|
| Play | Left stick moves, right stick looks. Click left to toggle run or right to fly. A jumps or rises, B descends, X dashes, Y toggles flight. RB interacts. Hold LB, aim with the right stick and release to use the wheel. |
| Play with LT | D-pad up/down zooms in/out, right stick click resets the camera, X runs while held, View sends Select. LT + Menu toggles the console in play and Build. |
| Play with RT | Move the cursor with the left stick. Press X to tap or hold to drag. Hold A to orbit or B to steer while moving the cursor. |
| Build | Move and look with the sticks. B cycles pieces, A places, Menu removes. D-pad nudges, shoulders turn. Y shows the grid, X toggles snap, left stick click reverses snap while held, right stick click undoes. |
| Build with LT | Y cycles grid mode, X aligns, left/right halves/doubles pitch, up/down nudges vertically, LB/RB shrinks/grows. |
| Build with RT | LB/RB cycles pieces in either direction. A selects, X copies, Y takes, right stick click redoes. Move the cursor with the left stick and hold B over the history row to scrub. |

## Contexts

Inputs and camera modes in Puck switch cleanly by **context** (what a seat is currently doing). Each module under [`contexts/`](contexts/) pairs a binding group with state selectors from [`contexts/modes.puck`](contexts/modes.puck):

| Context | Module | When it activates |
|---|---|---|
| On foot | [`contexts/on-foot.puck`](contexts/on-foot.puck) | Default walking, running, jumping, dashing, and jetpack bindings |
| Piloting | [`contexts/piloting.puck`](contexts/piloting.puck) | Driving/piloting another body (`engagement == "body"`) |
| Swimming | [`contexts/swimming.puck`](contexts/swimming.puck) | While the body is submerged in a world medium (`swimming`) |
| Tabletop | [`contexts/tabletop.puck`](contexts/tabletop.puck) | Seated at an interactive board placement (`engagement == "tabletop"`) |
| Terminal & console | [`contexts/terminal.puck`](contexts/terminal.puck) & [`contexts/terminal-console.puck`](contexts/terminal-console.puck) | Pressing `interact` near a console/panel (`terminalCamera`), plus backtick in-world command line |
| Conversation | [`contexts/conversation.puck`](contexts/conversation.puck) | Pressing `interact` near an NPC speaker for shared dialogue choices |
| Construction | [`contexts/construction.puck`](contexts/construction.puck) | Cycling socketed placement (`construct == 1`) and voxel digging (`2`) tools |
| Fighting | [`contexts/fighting.puck`](contexts/fighting.puck) | Arena combat bindings (light/heavy attack, evade, grab, throw, guard) |

---

## Games

The [`games/`](games/) directory provides decoupled, multi-table `.puck` libraries for full-rule board, card, strategy, and arcade games. Every game separates its authoritative **rules** (`rules.puck` or `<game>.puck`) from its **3D station presentation** (`station.puck` via [`game-station.puck`](game-station.puck), [`game-station-set.puck`](game-station-set.puck), and [`holodeck.puck`](holodeck.puck)) or **phone/web UI**, enforcing strict per-seat disclosure for hidden information.

| Game / Shared Layer | Modules | Highlights |
|---|---|---|
| Shared infrastructure | [`board-door.puck`](games/board-door.puck), [`board-station.puck`](games/board-station.puck), [`table-world.puck`](games/table-world.puck) | Single-request turn mailboxes, shared chair cursor/pick handling, and standalone headless/browser table wrapper |
| Card infrastructure & games | [`cards/deck.puck`](games/cards/deck.puck), [`cards/table.puck`](games/cards/table.puck), [`cards/faces.puck`](games/cards/faces.puck), [`cards/card-station.puck`](games/cards/card-station.puck), [`cards/solitaire-station.puck`](games/cards/solitaire-station.puck) | Shared 52-card prototypes, private hand disclosure (`Held<s>Of` vs masked `Hand<s>Of`), plus **Klondike**, **FreeCell**, **Spider**, **Hearts**, **No-Limit Texas Hold'em Poker**, and **Crazy Eights** (with portrait phone UI) |
| Chess | [`games/chess/`](games/chess/rules.puck) | Full FIDE rules, physical settled-piece judge (`pieces.puck`, `station.puck`), or `digital: true` mode + 1-ply AI |
| Checkers | [`games/checkers/`](games/checkers/rules.puck) | Forced jumps, multi-jump chains, king crowning, and holodeck board |
| Go | [`games/go/`](games/go/rules.puck) | Configurable board size, capture/suicide checks, simple ko, Tromp-Taylor area scoring |
| Backgammon | [`games/backgammon/`](games/backgammon/rules.puck) | Pip races, bar entry, bearing off, doubling cube, gammons/backgammons |
| Reversi, Mancala, Tic-Tac-Toe | [`reversi/`](games/reversi/rules.puck), [`mancala/`](games/mancala/rules.puck), [`tic-tac-toe/`](games/tic-tac-toe/rules.puck) | Physical disc-flipping Reversi, 48-seed Mancala, and NxN / 3D cubic Tic-Tac-Toe |
| Sternhalma & Hidden Ranks | [`sternhalma/`](games/sternhalma/rules.puck), [`hidden-ranks/`](games/hidden-ranks/rules.puck) | 121-hole Chinese Checkers (`boardHops`) and 10x10 two-army concealed-rank strategy with per-seat disclosure |
| Dominoes, Sudoku, Snake | [`dominoes/`](games/dominoes/rules.puck), [`sudoku/`](games/sudoku/rules.puck), [`snake/`](games/snake/rules.puck) | Private domino racks + chain placement, 3-difficulty Sudoku pad, and 1–4 player real-time Snake |
