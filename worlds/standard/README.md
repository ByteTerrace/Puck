# Puck standard

Every template, function and value the standard declares is listed with its
signature and what it does in [the standard library
reference](../../docs/reference/standard-library.md), generated from the comments
above the declarations. `puck library search <terms>` finds one by what it does.
This page describes how the pieces fit together.

[`benchmark.puck`](benchmark.puck) is an optional HUD panel imported by the
debug world. `world.benchmark overlay on|off|auto` shows it on demand, hides
it, or shows it during a run, and `route.play <route> quiet` plays a route with
it hidden for that run, for a recording. It authors the interval/work plots,
budget reference, chapter, tick and current figures over generic presentation
readings; importing worlds can override its `benchmark` panel by id. It also
holds `walker`, the seat program a route plays on foot.
[seat-programs.puck](seat-programs.puck) holds `flightSeatProgram`, the
walk-and-fly seat program a route plays through a jetpack's or a ship's climb
and sink controls, and `panSeatProgram`, the overhead seat's program that
glides the view over one heading while a route's `tap` steps press the game's
buttons at the cell under the view.

[cinematic.puck](cinematic.puck) is a camera move for a recording or a cutscene:
`cinematicShot(name, command, keys, hold, move, settle)` takes eye and
look-target keys in world coordinates, holds the first and last exactly, and
fits one cubic Bézier to the eyes and one to the targets of the keys between by
least squares ([paths.puck](paths.puck)'s `cubicFit`, its `stiffness` pulling
toward the straight line),
so a rough of the move shapes it without its stutter. The shot holds the first
key `hold` seconds, moves both curves over `move` seconds eased in and out, and
holds the last key, on a state clock it declares (`<name>Time`). It is a seat
framing shown while `<name>Shown` is 1: `<command>` plays it from the start and
`<command>.stop` hands the view back, and a route plays it with the same lines.
Its lab is [`../debug/labs/cinematic.puck`](../debug/labs/cinematic.puck).

[side-on.puck](side-on.puck) is the seat of a game seen from the side, a
platformer or a side-scrolling exploration game. A world seats its player
through the player module with the chase camera left out
(`player(avatar: …, chase: false)`) and expands `sideOnCamera(…)`, a fixed view
square onto the lane that frames a focus the rules keep a little ahead of the
body and inside the world's bounds, with `sideOnInputs()` (the `up` and `down`
channels) and `sideOnControls()` (a binding page that runs the body along the
lane and binds nothing across it). The camera is a perspective one, so scenery
standing behind and in front of the lane moves against it as the view travels.
The moves are player actions ([player/actions.puck](player/actions.puck)):
`jumpAction`'s `buffer`, `coyote`, `wall` (`wallJump`) and `drop`
(`dropThrough`), `wallSlideAction` and `glideAction`; a form's own fall arc and
feel are `playerForm`'s `gravity`, `sink` and `motion`, and a form whose
`motion` carries `plane: sideOnPlane()` moves only in the lane's plane, whatever
pushes it. A platform a body
jumps up through is a placement whose solid is met from above
(`solid { from [0, 1, 0] }`). Its lab is
[`../debug/labs/platforming.puck`](../debug/labs/platforming.puck).

[machines.puck](machines.puck) writes a hosted machine's row for each engine Puck
ships (`brickMachine`, `advancedBrickMachine`, `deckMachine`), each engine's
picture (`brickVideo`, `advancedBrickVideo`, `deckVideo`, and `videoAspect`), and
the pad kit and route a seat plays a machine's screen through (`devicePadKit`,
`deviceRoute`, `deckRoute`). A library: the calling document spells each
content path from where it stands, since a machine's paths resolve beside the
document that names them. The debug world's devices, its range and its
gallery's toybox all write their machines through it.

[occlusion.puck](occlusion.puck) holds the values the standard's creations cast
analytic occlusion with (`bodyOcclusion`, `propOcclusion`), which a prototype's
`occlusion` names; the walker, the citizens and the debug world's characters and
props write them.

[paths.puck](paths.puck) supplies reusable quadratic corridor masks for paving and
scenery exclusions. It is a pure authoring library; a world owns its routes and widths.

[learning/text.puck](learning/text.puck) is the text contract every learning game
shares, whatever machine or world draws it: one alphabet with its glyphs and the
compile-time functions that lay text out in a device's box. It is a library of
`let`s and functions a cartridge imports by relative path; a world's own
questions, clues, critters and places stand beside its games (the debug world's
are `../debug/learning/`). The [Field Notes design](../../docs/game/edutainment/README.md)
holds the contract.

[timers.puck](timers.puck) is state that runs out or comes round on its own:
`lapsingFlag(name)` is a flag per body a rule starts with `<name>On[k] = 1`
and `schedule <name>Until[k] in <time>`, which its own rule clears on that tick
(`gatesDrive: true` makes it a drive hold that refuses a body's drive while it
stands), and `repeatingTimer(name, period, cue)` strikes every period, counting
its strikes and emitting its cue. A ping (marks.puck) is a lapsing flag, and the
rules lab (`../debug/labs/rules.puck`) holds a body with one.

[recovery.puck](recovery.puck) brings back a body that falls out of the world:
`fallRecovery(spawn)` lays the depths under the floor as a place (a region
under [place.puck](place.puck)'s carrier) and stands every body found there at
the spawn point, so the rule reads only the few bodies in the depths. A world
that chooses where a body stands by where it fell lays the depths alone with
`fallDepths` and writes its own rule over them, as the debug valley does by
sector. The physics lab (`../debug/labs/physics.puck`) recovers its pieces
with it.

[combat/](combat/) holds the rules of a match of a few fighters on one screen, over the fighting kit below, as data a
world imports and gives its values to. [combat/match.puck](combat/match.puck) is knock-outs over the kit's health
(`fightHealth`), and rounds that end with one fighter standing, score, and reset every fighter to its spawn.
[combat/gems.puck](combat/gems.puck) is stones on pads, taken by the first fighter in a reach, knocked back by a hit, and
spent three at a time to change a fighter into a powered form for a while, through the player's `suit` register.
[combat/props.puck](combat/props.puck) is a weapon a fighter grabs and is armed with while it holds it, and rigid props a
blow knocks flying; thrown or knocked flying, each wounds as the kit's blow of its flight's name. A powered form and a
weapon add to the kit's `fightBonus`. They read each other's rows by name (`downOn`, `combatPhase`, `combatEpoch`), so a
world takes the match first. The Lanternfray world (`../concept/lanternfray/`) composes them; its tests
(`../concept/lanternfray/lanternfray-tests.puck`) read each rule.

[agreement.puck](agreement.puck) is an agreement between two worlds, each owning
its half: `agreementOffers` in the offering world (the offer and its lease, whom
it admits, the partner's grant it follows, and whether the agreement stands),
`offerAgreement` the rule template the offering rule splices in, and
`agreementGrants` in the granting world (the offer it follows, its grant under
its own lease, and its refusal row). A door onto another world, a trade or any
handshake across worlds imports it under a name of its own; the old debug
world's moon doors are two, prior art in `experimental/debug-world/moon-door.puck`
and `moon.puck`.

[companion.puck](companion.puck) is the companion, one per owner: `companionDesign`
once (its creation, flight kit, the world's interests and the guide commands),
then `companion(owner, position)` for each owner's seat. Its body is its
placement's inhabitant, `companion<owner>`, wherever the census seats it: its
rules address it as `placement, companion<owner>`, its driver's grants as
`inhabitant:companion<owner>`, and a camera as
`placement(placementId: "companion<owner>")`, so a world never names its slot.
Its rules project what it senses and where a guide sends it into the owner's
sense row, and its pinned driver ([addons/companion.wat](addons/companion.wat))
flies the body. `companionUnlock` and `companionSight` keep what it learns on
its owner's identity. It carries gadgets as placements attached to its own:
`companionGadgets` once, then `companionTorch(owner)` (the hand torch of
[flashlight.puck](flashlight.puck), faced ahead of its owner while lit).
`companionEye(owner)` is the companion's own eye: a camera on its body looking
the way it faces, nothing carried, for a screen, a HUD frame or a seat framing.
Its lab is `../debug/labs/companion.puck`.

[player-rows.puck](player-rows.puck) holds the one convention every per-player row follows: a row keyed by body declares
no cell and no capacity, a rule that sweeps `$players` reads `row[$each] ?? <resting value>` and writes `row[$each]`, and
the write gives the body its cell. A world therefore names no player count, and a body a visitor holds is served as a
local seat's is. `table name` declares an Int row of this kind; `playerRow(name, kind)` the Fixed, Text and eased ones.

[menu.puck](menu.puck) is the player's menu, made of pages: `menuPlay(kinds)` opens it on the menu key (I, Escape or the
pad's Menu button), chooses a focused or a glance read each tick, turns its pages (companions, quests, marks, notes) and
swaps the active companion.
[worn-screen.puck](worn-screen.puck) is the screen that shows it on a body part: an avatar or a suit names a mount and
its palette slots, and the screen brings its geometry, cover, glass, the arm's raise and the camera's focus.
[companion-roster.puck](companion-roster.puck) is the companions a character keeps, one active at a time:
`companionRoster(kinds, granted)` keeps them on body registers saved as the character's facts and records, and dresses a
companion (`companion(roster: true)`) as the active kind.
[companions/](companions/kinds.puck) holds the standard's companions, Mintstitch and Tangerine: `companionKinds` is the
roster's list of them and `companionKindCreations()` writes their creations. A world offers them by passing the kinds to
its player (`player(companions:, granted:)` in [player/player.puck](player/player.puck)), which then authors the menu
and the roster whatever avatar it wears; the debug world set's player does (`../gallery/player.puck`), and the menu's
lab is `../debug/labs/menu.puck`.
[companion-expression.puck](companion-expression.puck) is how a roster companion shows its mood: the registers its body
keeps the mood in, the rules that choose it from its owner's cues and its own senses, the drivers and curves a
creation's rig poses by it, the lanes and shade functions its materials light by it, and the two lights it carries.
Its lab is `../debug/labs/companion.puck`.

[lockon.puck](lockon.puck) is lock-on targeting: `lockOn(targets)` declares what
can be targeted (the `lockable` row), the lock and cycle keys, the rules that pick
a target with the engine's target query (`target(…)`), and a seat framing that
holds the camera behind the body facing its target while the seat moves in its
body's heading. The standard walker faces the target through its `faceAt`
counters ([motion.puck](motion.puck)), so a sideways push strafes round it.
`companionLock(owner)` sends that owner's companion to the locked target.
[lens.puck](lens.puck) is the see-through lens: `seeThroughLens(steps)` declares
the `lens`, `lensLevel` and `lensFov` rows, the toggle and step channels with a
page that steps it while it is on, and a seat framing whose first-person program
clears a cylinder about its line of sight to just past the wall its zoom step
names (the camera program's `cut` op), narrowing the view a step at a time, with
every surface it shows wearing the lens's own look (`lensSight`, the program's
`shade`). Its lab is `../debug/labs/lens.puck`.
[construction.puck](construction.puck) is building in play: `socket(...)` and
`lattice(...)` author where a creation takes another, a creation with a plug
socket is a module a seat can hold, `buildPlate(...)` lays a lattice plate,
`blockKit()` adds a tile, a post and a panel that stack by their sockets,
`diggable(...)` with `digBrushes` lets a creation take cut and fill strokes on a
quantum lattice inside its bounds, and `builderGrants(...)` lets a world's
visitors do the same. The authority derives every module's pose from its mount,
and an authored placement with a `mount` facet is posed the same way. The tool
a seat builds with is [contexts/construction.puck](contexts/construction.puck).
Its lab is `../debug/labs/construction.puck`.
[marks.puck](marks.puck) is players' marks: `playerMarks(place)` gives a ping the
group sees and a placed mark kept in the character's `marks` crossing pool
([identity.puck](identity.puck)), read back with `record(…)` into rows only the
group reads (`audience: "public"` lets everyone), and `companionMarks(owner)`
flies the companion to the group's pings. The debug world expands both in
`../debug/targeting.puck`.
[time-field.puck](time-field.puck) is the time dilation field
([the rulings](../../docs/decisions/play.md#time-dilation-fields)): `timeFields(casters, targets)`
gives each caster a personal field cast with T (or the pad's West under the left
trigger) that stands where it was cast and slows the local time of every target it
covers, and `timeFieldShells(casters)` draws each field as a glass shell under a
slow time film, moved there by the placement's `shift` facet. A target
(`timeTarget(name, at, …)`) is a timer a world wants slowed; its local time is the
closed form `timeLocal(t)` over its `timeBase`, `timeAnchor` and `timeRate` cells,
which change only when a field starts or ends over it, so nothing counts while
nothing changes. Radius, slowdown, duration and cooldown default in
`timeFieldStandard`; a target tunes them for a field cast at it and may `resist`,
and a target its own caster owns (`timeOwner`) keeps normal time. The gallery's
play floor expands both (`../debug/gallery/time-puzzles.puck`).

The standard is an optional authored design package. The engine supplies input,
layout, camera and motion mechanisms; these documents supply their design.

## Contexts

The standard is organized by context, not by the world or character a piece was
first built for. A context is where a seat is and what it is doing, and each one
has its own controls, and where it needs them its own camera and rules. The
documents under [`contexts/`](contexts/) hold them:

| Context | Document | What it authors | How a seat enters it |
|---|---|---|---|
| On foot: walking, running, jumping, dashing, jetpack flight | [`contexts/on-foot.puck`](contexts/on-foot.puck) | `onFootControls()`: the resting page (`base`) of the default group (`play`) | It is the default |
| Piloting a craft | [`contexts/piloting.puck`](contexts/piloting.puck) | `pilotControls()`: the `pilot` group, whose page inherits the resting page and relabels climb, sink, boost and step out | The seat drives a body other than its own: the engine's `engagement` context family reads `body` |
| Swimming | [`contexts/swimming.puck`](contexts/swimming.puck) | `swimPlay()`: the `swimming` row and its rule, and the `swim` group (surface and dive) | The seat's body is in a world's medium: `swimming[<body>]` is 1 |
| At a tabletop | [`contexts/tabletop.puck`](contexts/tabletop.puck) | `tabletopControls()`: the `tabletop` group's Board page, and the seat library a game's rules read a seated player through (`seatButtons`, `seatHeld`, `seatPress`, `seatStepCell`) | The seat sits at a board: `engagement` reads `tabletop` |
| At a terminal | [`contexts/terminal.puck`](contexts/terminal.puck) | `terminalPlay(terminals)`, `terminalFamily()`, `terminalCamera(...)`, `terminalRoute()` and `pointerCapture()` | The context button, within a terminal's reach |
| In conversation | [`contexts/conversation.puck`](contexts/conversation.puck) | `conversationPlay(speakers, script)`: speakers a seat talks with, a script of choices each speaker shows and answers (on a sign whose text reads `conversationLine(number)`), what a choice does (body registers it sets, an action for the world's rules, whether it ends the talk), the `conversation` group and `conversationFamily()` | The context button, within a speaker's reach |
| Building on foot | [`contexts/construction.puck`](contexts/construction.puck) | `constructionPlay()`: the `construct` row and channel, the pick-up key on the resting page, and the `construct-place` and `construct-dig` groups, whose pages bind the `build.*` verbs and the seat's undo and redo | The pick-up key steps the body's `construct` cell: 1 places, 2 digs, 0 puts the tool away |
| At a terminal's console | [`contexts/terminal-console.puck`](contexts/terminal-console.puck) | `terminalPlay(console: ...)`'s hidden command line, kept per terminal for the terminal's own screen to show: the `terminal-console` group, `terminalConsoleFamily()`, `terminalConsoleScreen(...)` and `terminalConsolePrompt(...)` for the screen's text, and `terminalWrap(...)` for replies | The console key (the backtick), while engaged at a desk-view terminal |

`contexts/modes.puck` holds the other half of a context: which actions the
simulation accepts in it. `engagementFamily()` is the `inputModes` family for the
contexts the engine's engagement selects (a tabletop, a machine's screen, a
screen pointed at, another body), and each opt-in context brings its own family
(`terminalFamily`, `conversationFamily`, `typingFamily`, `instrumentFamily`). A binding group decides
what a key does; an input family decides whether the action is live.

A world switches a seat between contexts with the mechanism every one of these
uses: a binding overlay's `contexts` rows, each naming a family, a state and the
binding group that state selects. The family is one the engine publishes
(`engagement`, `pointer`, `editor`), a `state:<row>` family that reads a world
row keyed by the seat's body, or a seat mode a world declares. The first row
that matches decides, in the order the overlays are listed, and a group's page
may inherit the resting page, so a context restates only what it changes.

`controls.puck` lists the sets every world gets without declaring anything (on
foot, piloting and the tabletop) after the row that carries the bar. A world
opts into the others where it has them: swimming needs water, a terminal needs a
place to stand. The typing bench (`typing.puck`), the instrument
(`instrument.puck`), build mode (`editor.puck`) and Free Cam
(`free-camera.puck`) are contexts authored the same way. An author composes a
set of their own by listing the functions in their own `bindingOverlays`, or
refines one of these by overlay id, page id and source.

A terminal is a thing a player walks up to and works in place: a console, a
control panel, an arcade cabinet, a television, a handheld. All are used the same
way (walk into reach, press the context button, the camera frames the screen,
the inputs go to it, the same button steps back) and differ in the framing an
author chooses, between two ends. A desk view looks at the terminal from where
the body stands, a console the seat looks down at with the room still round it:
`terminalCamera` writes its camera from the screen's place, how much of the view
it fills and how far the eye is raised, and `terminalPlay` authors the reach, the
press, the stand and the `terminal` binding group, in which the seat points at
the screen and taps it. A full view fills the window with the screen's picture,
pixel for pixel on a matte, so nothing of the world shows: a screen row's
`route: terminalRoute()` engages it, and the seat plays it through a kit's pad
map (`machines.puck`'s `deviceRoute` and `deckRoute` are that route with the
device pad). `pointerCapture` makes a press that lands on a pointer surface the
surface's alone until release; `terminalPlay` lists it, and a world with
surfaces and no terminals lists it itself. A desk view may carry a hidden
console (`terminalPlay(console: ...)`): the console key turns the terminal's
own screen into a typed line that runs only the commands the terminal offers,
each posting an action to that terminal's mailbox for the world's rules, which
treat it as a press on the screen. Its state is the terminal's, so the screen
shows it to everyone looking, and the world's screen creation draws it with a
terminal mode its placement responds with
([in-world consoles](../../docs/decisions/play.md#in-world-consoles)). The debug world's gallery displays are the worked desk view ([`../debug/gallery.md`](../gallery/README.md#display-consoles)),
and its toybox cabinets and television sets, its rental handhelds and its
desktop monitor the worked full views.

## The player

`player/` is a player and their standard controls, whatever avatar they choose; any world imports it. Both files are
libraries. [`player/player.puck`](player/player.puck) reads three contracts and nothing else of an avatar:

- A **form** (`playerForm`) is one way a body stands in the world: an avatar's own body, or that body in a suit. It names
  the kit and look rows it wears, its capsule (`height`, `radius`), pace and step, the actions it grants with their
  tuning, the camera's offsets on it, and for a suit the worn screen's attachment points on both forearms
  (`wornScreen`, with the menu's `wornScreenSide` register that picks the side).
- A **suit** is a form worn over the avatar's body. Its `value` is what the body's `suit` register holds while it is
  worn (1 up; 0 is the body itself). Its shapes are its own creation and its look row the avatar module's; what it grants
  is its action list, so thrusters grant a jetpack and gloves a climb.
- An **avatar** (`playerAvatar`) is a body form, the suits it owns, the one it is born wearing and the companion's
  offset beside it.

`player(avatar)` authors from them the body registers every listed action uses (declared once however many forms list
an action), one kit per form (`playerKit`: the capsule, the standard walk at the form's pace, every action's holds ahead
of the ground and fall rows, every action's programs), the kit and look selection by the `suit` register, the `suit`
press that steps a standing body to its next form, the chase camera on the worn form's offsets, the play layout and the
default seat kit. Switching suits at run time is a write of that register: a rule, a replay, the console
(`body.press suit`) or a crossing moves the kit and look on the same tick. `playerCompanion(avatar, owner)` is the
companion: the standard companion arriving at the avatar's offset, its body its placement's inhabitant wherever the
world's census seats it.
World settings (light, air, floor, gravity, bodies, spawn points) are never a player's or an avatar's.

[`player/actions.puck`](player/actions.puck) is the one action abstraction. Every action is one value of one shape
(`noAction` with the parts it uses filled in: `holds`, `shaping`, `speedHeld`, `actions`, `registers`, `restore` and a
`hook`, the register an avatar's rig animates it by), so a form's action list is all `playerKit` reads:
`sprintAction`, `jumpAction` (air jumps on one shared `jumps` counter), `dashAction`, `mantleAction`, `climbAction`,
`jetpackAction`, `swimAction`, `lockAction` and `strafeAction`. Each action keys its programs by its own channel
(`jump`, `run`, `dash`, `flight`, `climb`, `mantle`, `interact`), so no two replace each other.

- `mantleAction` pulls a body up over any ledge it is driven into, holdable or not, through the engine's `mantle`
  effect: in the air the moment it meets the face, on the ground while `run` is held. It is forgiving in reach and
  height, keeps the speed the body was commanding so it runs on over the edge, and times its pull on `mantling`.
- `climbAction` takes a holdable wall by walking or falling into it, spends `stamina` while moving on the face, leaps
  on the jump channel, lets go on the context button (`interact`, which also leaves a terminal), climbs faster while
  `run` is held, as it walks and flies faster, swings round outside corners and mantles over the top; it restores
  stamina on the ground and fall rows through `restore` ([play decisions](../../docs/decisions/play.md)).
- `jetpackAction` is flight mode on the `flight` press: thrust, hover and boost, spending `flightFuel`.
- `lockAction` and `strafeAction` name what the lock-on context (`lockon.puck`'s `lockOn`) runs: its rules keep the
  `lockOn` row, and the walk program faces a locked body at its target through the `faceAt` counters (`motion.puck`).

[`avatar/`](avatar/README.md) is the avatar kit. The humanoid (`avatar/humanoid/humanoid.puck`) builds an avatar from a
character record: `humanoidCreations(character, companions)` writes its creations, looks, rows and rules, and
`humanoidAvatar(character, creations)` is the avatar this module seats. The standard's default character
(`avatar/default/character.puck`'s `defaultAvatar`), with three power suits worn from the equipment kit below, is the
one the gallery and the labs seat. The plain walker (`walker.puck`) is a one-form avatar on the same module.

## Fighting

[`fighting/`](fighting/fighting.puck) is the fighting kit: a fighter is a player form whose action list adds the kit's
moves ([`fighting/moves.puck`](fighting/moves.puck)'s `fighterForm`, a library): a light strike, a heavy strike that
swings round the body, an evade, a grab, a throw and a guard, each on its own channel, each strike the engine's
(`strike`), its windup on a `tell` timer the avatar's rig and look animate, and the fighter's own `mass`, which a
grabber weighs against its lift. The template [`fighting/fighting.puck`](fighting/fighting.puck)'s `fighting(blows)`
declares the channels, the fighter's registers and the tuning, and holds what a meeting does as rules a world overrides
by name, for every blow it lists (`fightingBlow`: the kit's strikes, a form's own heavy move, a prop's flight): a hit's
damage plus the striker's `fightBonus`, a push along the striker's facing and hitstop (through each body's own clock,
`bodies.localTimeRate: fightTime`), an evade's window, a guard graded by its press's time against the contact
(`fired(…)` against `strike(each, …)`: a parry inside `fightParryTicks`, a block outside it), a grab that picks up the
body it meets (`carryBody`) and a throw that releases and launches it in one operation (`releaseCarried`); what a
fighter holds is the carry itself (`carry(each, carrying)`, the `Carrying` fact). [`contexts/fighting.puck`](contexts/fighting.puck)'s
`fightingPlay()` is the seat context an arena world declares: every player's body fights, and its seat's controls switch
to the fight page, which binds the moves to the keyboard and to the pad's face buttons over the on-foot page. The
fighting-kit lab proves it ([`../debug/labs/fighting-kit.puck`](../debug/labs/fighting-kit.puck)).

## Equipment

[`equipment/`](equipment/README.md) is the kit a creation is dressed from: the equipment slots (`slots.puck`) and the
power suit, whose chassis, equipment items, sets, colourways and assembler (`powerSuit`) a wearer's own file builds its
suits from. It imports nothing from a world.

## Games

Each game in [`games/`](games/) is a folder of module libraries a world composes as it needs, each usable without the
others. A game has one name, taken from the words of its title: kebab-case for its folder and files, its catalog id,
its rules and its console verbs (`tic-tac-toe`, `crazy-eights.play`), and camelCase for its rows, templates and
functions (`ticTacToeTable`, `crazyEightsGame`). A computer player is a game's computer everywhere
(`<game>Computer`), and a game's console commands are `<game>Commands`. Chess ([`games/chess/`](games/chess/)) is four:

| Library | What it hands a world |
|---|---|
| [`types.puck`](games/chess/types.puck) | The vocabulary: `PieceKind`, `MoveKind`, `TurnColor`, for the world's own rows and rules (`slot promoteTo: PieceKind = Queen`). |
| [`rules.puck`](games/chess/rules.puck) | The rules: every game's state, the judge (drawn or physical), the move and put-down doors, the fresh-game door and the computer opponent. It imports the vocabulary, so the world has it too. |
| [`pieces.puck`](games/chess/pieces.puck) | The Staunton set in miniature (`chessPiecePrototypes`), each side's body and trim the world's palette entries. |
| [`station.puck`](games/chess/station.puck) | Chess on the game station: the board painted on the glass, the pieces stood by its holodeck, and the chairs' play. It imports the rules and the pieces, so a world importing it has both. |

A world that only plays imports `rules` and judges a drawn board (`chessJudge(digital: true)`); one that only shows
pieces imports `pieces`; one that stands its own pieces under the rules imports both. Each library's header shows the
templates it expands and the order its rules run in.

The card games ([`games/cards/`](games/cards/)) share one deck, one table library and one station layer, each game
a file of its rules (`<game>.puck`) and one of its station (`<game>-station.puck`):

| Library | What it hands a world |
|---|---|
| [`deck.puck`](games/cards/deck.puck) | The deck every card game shares: `Suit`, each card's rank, suit and suit filters (`cardDeckState`, once a world), `cardKey`, the patterns games match runs with (`cardPatterns`, once a world), and a deck a table for a game that hides cards (`cardTableDecks`). |
| [`table.puck`](games/cards/table.puck) | What every card game's tables share, named by a game's `{ rows, rules }` record: the tables and their shared fields (`cardTableState`), each table's deck and its stock (public, sealed, or sealed beside a count every reader sees), each seat's player, score, hand and sealed inbox; the new deal and new match (`cardTableAsk`), gathering, shuffling and dealing (`cardTableGather`, `cardTableShuffle`, `cardTableDeal`), the pace clock, hand sorting, stale-request refusals and the computer's play (`cardSeatComputer`). A game adds its own effects to a shared rule through hooks, rule templates passed by name. |
| [`faces.puck`](games/cards/faces.puck) | The deck's art: 52 faces and a back as creations (`cardDeckPrototypes`), in a light or dark variant, the faces by card number (`cardFaces`) and a deal's variants showing them (`cardFaceVariants`). No game needs it. |
| [`card-station.puck`](games/cards/card-station.puck) | What every card game's station shares: the station's deck, 52 card bodies a game poses while the station shows it; a game's table following the station and its first deal (`cardStationTable`); each chair playing the seat at its side, the computer every empty one (`cardStationChairs`); racks, a seat's cards in a row along its edge dealt face up to the seat's player and as backs to everyone else, the cursor's card raised (`cardRack*`, `cardStationHands`); the cursor, pointer, keys and pick (`cardStationPlay`); and the status and score lines. |
| [`klondike.puck`](games/cards/klondike.puck) | Klondike over the card tables: one seat, its piles, its draw count and its rules, played through the seat's inbox (`klondikeAct1Of`). |
| [`freecell.puck`](games/cards/freecell.puck) | FreeCell over the card tables, shaped as Klondike is (`freecellTable`, `freecellAct1Of`). |
| [`solitaire-station.puck`](games/cards/solitaire-station.puck) | What every solitaire game's station shares, driven by the game's layout data: the piles on the glass, the station's deck posed into them, the cursor, the pointer and keys, lifting and playing a run, and the status line. A third solitaire game is its layout and its rules alone. |
| [`klondike-station.puck`](games/cards/klondike-station.puck) | Klondike on the game station: its layout, its emblem and its console commands (`klondike.deal`, `klondike.draw`, `klondike.move`). |
| [`freecell-station.puck`](games/cards/freecell-station.puck) | FreeCell on the game station: its layout, its emblem and its console commands (`freecell.deal`, `freecell.move`). |
| [`spider.puck`](games/cards/spider.puck) | Spider over the card tables, on two decks of 104 cards with one, two or four suits (`spiderState(suits:)`, four by default): runs of one suit moved down the ten columns, the stock dealing a card to each column but never onto an empty one, a finished king-to-ace run leaving, and the win at eight. |
| [`spider-station.puck`](games/cards/spider-station.puck) | Spider on the game station: its layout of ten fanned columns, the stock and the eight finished runs, its own 104 card bodies, its emblem and console commands, at as many stations at once as its record's `limit` (the room reserves its bodies for that many). |
| [`poker.puck`](games/cards/poker.puck) | No-limit Texas hold'em for two to four seats over the card tables: blinds and the button, the four betting rounds with full raises reopening, all-ins with side pots, the showdown by the best five of seven (`pokerStrengthOf`), and the computer's betting from its own cards and the public ones (optional). |
| [`poker-station.puck`](games/cards/poker-station.puck) | Poker on the game station over the card station: every chair playing its seat and the computer the empty ones, the hole cards in each seat's rack read by its player alone and shown at the showdown, the board's cards, six buttons a seat (fold, check or call, three raises, all-in), the status and score lines. |
| [`crazy-eights.puck`](games/cards/crazy-eights.puck) | Crazy Eights over the card tables: each seat's hidden hand read by whoever sits there and kept in suit and rank order, the stock counted by every reader, eights naming a suit, the rules (`crazyEightsGame`), and the computer's play (`crazyEightsComputer`, optional). |
| [`crazy-eights-station.puck`](games/cards/crazy-eights-station.puck) | Crazy Eights on the game station over the card station: every chair playing its seat and the computer the empty ones, each hand in its rack, the hands shown in a rack every reader reads once counted, the discard pile the station's deck, the stock and its cursor, the status and score lines. |
| [`hearts.puck`](games/cards/hearts.puck) | Hearts for four seats over the card tables: each seat's hidden hand and the cards it picks to pass, the trick and the tricks taken, the rules (`heartsGame`), and the computer's play at the seats it plays (`heartsComputer`, optional). |
| [`hearts-station.puck`](games/cards/hearts-station.puck) | Hearts on the game station over the card station: every chair playing its seat and the computer the empty ones, each hand in its rack, the picked cards in a pass rack of their own, the trick face up in front of the seat that played each card, each seat's tricks taken stacked face down at its corner, the status and score lines. |

A world playing one game imports that game alone and expands the deck's state and patterns beside the game's
([`../debug/solitaire-rules-tests.puck`](../debug/solitaire-rules-tests.puck) plays both solitaire games that way, each
on tables of its own, and [`../debug/hearts-tests.puck`](../debug/hearts-tests.puck) plays Hearts); one showing cards
with no game imports `faces`; a game station's Klondike imports `klondike-station`. A new card game builds on
`table.puck` as these do: the shared tables, seats, requests and deal, with only its rules of play its own, and its
station on `card-station.puck`. A game that hides cards gives each table its own deck (`cardTableDecks`), as Hearts and
Crazy Eights do, since a card is hidden wherever any pile holding it is hidden (a game that hides none shares
`cardDeck`, as the solitaires do), and proves what each reader learns with a disclosure fixture
([`../debug/hearts-disclosure.puck`](../debug/hearts-disclosure.puck),
[`../debug/crazy-eights-disclosure.puck`](../debug/crazy-eights-disclosure.puck) at a station).

A card table also stands as a world of its own, with no place and no bodies, which a browser tab or a hosted
authority runs so the website, a phone and the engine play one game alike
([`games/table-world.puck`](games/table-world.puck)): `crazyEightsTableWorld` expands one Crazy Eights table, the
grants each seated principal needs over its own inbox and the deal and match requests (`table.puck`'s
`cardTableGrants`), and the game's phone presentation
([`games/cards/crazy-eights-phone.puck`](games/cards/crazy-eights-phone.puck)'s `crazyEightsPhone`), an interface
surface laid out portrait for the Pixel line that reads the table as its seat may and acts through the seat's inbox. The
website's table ([`../official/tables/crazy-eights.puck`](../official/tables/crazy-eights.puck)) and the card table lab
([`../debug/labs/card-table.puck`](../debug/labs/card-table.puck)) both expand it.

The board games below share one request door and one station layer, as the card games share their table and station
libraries; each game's own files hold only its board, its cell mapping and its judgement:

| Library | What it hands a world |
|---|---|
| [`board-door.puck`](games/board-door.puck) | How a board game's table takes a request, named by the game's `{ rows, rules }` record: the request, its answer and the result (`boardDoorState`), the door's gate (`boardDoorAsked`), the clear check every asker makes so no request overwrites one the door has not answered (`boardDoorClear`), the answer (`boardDoorAnswer`) and the send (`boardDoorSend`). A game's request fields and its judgement stay its own. |
| [`board-station.puck`](games/board-station.puck) | What every board game's station shares, from a record naming the game's chairs, its step and pick mappings and whether a search judges it: each chair's cursor, selection and pointer keyed by its place (`boardStationState`), the computer at the empty chairs (`boardStationComputers`), NEW GAME (`boardStationNew`), and one rule each sweeping every chair of every station for the step, the pointer, the pick, the cancel button, a selection's upkeep and the cursors' marks, the game's own effects passed in as hooks; square-grid mappings (`boardStationGridStep`, `boardStationGridAim`); and the status line (`boardStationStatus`). A game's table following its station is [`game-station.puck`](game-station.puck)'s `gameStationFollow`. |

Tic-tac-toe ([`games/tic-tac-toe/`](games/tic-tac-toe/)) is two:

| Library | What it hands a world |
|---|---|
| [`rules.puck`](games/tic-tac-toe/rules.puck) | N in a row over a box of cells: the classic board of three a side, or a cube of four a side on four layers, every line of the box listed when the world compiles, each table's mailbox, the win and draw, and the computer's play (`ticTacToeComputer`, optional). |
| [`station.puck`](games/tic-tac-toe/station.puck) | Tic-tac-toe on the game station: the classic board on the glass, X at the near chair and O at the far, the computer at an empty chair's mark, the score lines. |

Checkers ([`games/checkers/`](games/checkers/)) is two:

| Library | What it hands a world |
|---|---|
| [`rules.puck`](games/checkers/rules.puck) | English draughts on an 8x8 board: both views of the board kept together, each table's mailbox, steps and jumps with captures compulsory and a jumping piece jumping on, crowning, the loss with no move left and the quiet draw, and the computer's play (`checkersComputer`, optional), which weighs one direction a tick. |
| [`station.puck`](games/checkers/station.puck) | Checkers on the game station: the board on the glass, the men as a holodeck pool posed by the rules with a crown for each king, cream at the near chair and red at the far, the computer at an empty chair's side, the rings and score lines. |

Go ([`games/go/`](games/go/)) is two:

| Library | What it hands a world |
|---|---|
| [`rules.puck`](games/go/rules.puck) | Go on a board of any size (19 by default): each table's board a member of a family over its own four-neighbour grid, the mailbox with pass and resign, captures and the no-suicide rule judged by board queries, exact simple ko, the Tromp-Taylor area count with komi, and the computer's play (`goComputer`, optional), which weighs a row of points a tick. |
| [`station.puck`](games/go/station.puck) | Go on the game station: the full nineteen-line board on the glass in blocks of paints, Black at the near chair and White at the far, the computer at an empty chair's side, the last stone and each chair's cursor tinted, the count's areas shaded, the cancel button passing, the score lines. |

Sternhalma, Chinese checkers ([`games/sternhalma/`](games/sternhalma/)), is two:

| Library | What it hands a world |
|---|---|
| [`rules.puck`](games/sternhalma/rules.puck) | Sternhalma on the 121-hole star for two, three, four or six sides: each table's star a graph of its own, the mailbox judging a step or a chain of hops (one `boardHops` field from the moving marble), a marble kept inside its target point once there, the win and the move limit's draw, and the computer's play (`sternhalmaComputer`, optional), which weighs each marble's reach, a span of holes a tick, toward the deepest target hole its side has yet to fill. |
| [`station.puck`](games/sternhalma/station.puck) | Sternhalma on the game station: the star on the glass, the marbles a holodeck pool posed by the rules, a place's side in its own colour at each of the four places, two sides or four by who sits down before the first move, the computer at every empty chair's side, the selected marble's reach and the last move lit, the score lines. |

Backgammon ([`games/backgammon/`](games/backgammon/)) is two:

| Library | What it hands a world |
|---|---|
| [`rules.puck`](games/backgammon/rules.puck) | Backgammon for any number of tables: each table's board a member of a family, its dice a seeded draw site of its own, the mailbox judging each step (hitting, the bar, bearing off, and the use-both and higher-die rules read in closed form from a survey of the board), the doubling cube, gammons and backgammons, where each checker stands for a presentation, and the computer's play (`backgammonComputer`, optional), which weighs each step by hand and doubles and takes by the pip count. |
| [`station.puck`](games/backgammon/station.puck) | Backgammon on the game station: the board on the glass, the checkers, the dice's faces and the cube a holodeck pool posed by the rules, White at the near chair and Black at the far, the computer at an empty chair's side, the selected checker's landings and the last turn lit, the pip counts and the score lines. |

Mancala ([`games/mancala/`](games/mancala/)) is two:

| Library | What it hands a world |
|---|---|
| [`rules.puck`](games/mancala/rules.puck) | Mancala for any number of tables, with the opening seeds and the capture variant authored: the move plan sows, captures, grants another turn and sweeps the board at the end. |
| [`station.puck`](games/mancala/station.puck) | Mancala on the game station: near and far play one row each, the board stands a body for each seed, and a move is confirmed once its last seed settles. |

Reversi ([`games/reversi/`](games/reversi/)) is two:

| Library | What it hands a world |
|---|---|
| [`rules.puck`](games/reversi/rules.puck) | Reversi for any number of tables: brackets in eight directions, forced passes and the final disc count, and a computer that searches over the same move judge, a job a table. |
| [`station.puck`](games/reversi/station.puck) | Reversi on the game station: Black near and White far over a pool of 64 two-faced discs; a settled drop goes through the move judge, and the rules turn the outflanked discs over. |

Hidden ranks, the two-army game of concealed ranks ([`games/hidden-ranks/`](games/hidden-ranks/)), is two:

| Library | What it hands a world |
|---|---|
| [`rules.puck`](games/hidden-ranks/rules.puck) | Hidden ranks for any number of tables: each side's forty ranks a family member read by its seat alone, a setup in which each side shuffles and swaps its army unseen, the mailbox judging steps, the scout's run and strikes (which show both ranks to both sides), the spy, miner, bomb and flag, the two-squares rule and the side left unable to move, and the computer's play (`hiddenRanksComputer`, optional), which arranges and weighs moves from what its own seat may read, the compiler refusing any other read (`audience:`). |
| [`station.puck`](games/hidden-ranks/station.puck) | Hidden ranks on the game station: the board on the glass, the pieces a holodeck pool of upright tiles posed by the rules, each carrying a face toward its owner that shows its rank to its owner's seat alone and a face toward the other side that shows it once struck, red at the near chair and blue at the far, the computer at an empty chair's side, each side's selection and reach dealt from rows its seat alone reads, SHUFFLE and READY on each player's line while the armies are arranged, and the score. |

Sudoku ([`games/sudoku/`](games/sudoku/)) is three:

| Library | What it hands a world |
|---|---|
| [`puzzles.puck`](games/sudoku/puzzles.puck) | The standard puzzles: twelve a level, easy, medium and hard, each with its one answer. |
| [`rules.puck`](games/sudoku/rules.puck) | Sudoku over a grid of 81 cells: each table's mailbox, a deal laying a puzzle under a seeded scramble, digits and pencil marks written and clashes marked, and the solve. |
| [`station.puck`](games/sudoku/station.puck) | Sudoku on the game station: the board and a pad of buttons drawn on a board creation the station wears while it shows Sudoku, played from either chair. |

Dominoes ([`games/dominoes/`](games/dominoes/)) is three:

| Library | What it hands a world |
|---|---|
| [`rules.puck`](games/dominoes/rules.puck) | Draw dominoes on a double-`maxPip` set (double-six, 28 tiles by default) for two to four seats: per-table tile decks, sealed boneyard, hidden hands disclosed per seat through `readersFrom`, sealed inboxes, serpentine chain ends and slots, blocked-hand and domino scoring to a target score, and the bounded computer player (`dominoesComputer`). |
| [`tiles.puck`](games/dominoes/tiles.puck) | Ivory tile prototypes (`domino-back` and each `domino-<low>-<high>` face) and `dominoFaceVariants` for upright hidden racks. |
| [`station.puck`](games/dominoes/station.puck) | Draw dominoes on the game station: upright hidden racks with raised cursors, post-hand shown racks, rigid holodeck bodies posed flat along the serpentine chain with `poseCell(yawDegrees:)`, face-down boneyard, emblem, score lines and console commands (`domino.*`). |

Snake ([`games/snake/`](games/snake/)) is two:

| Library | What it hands a world |
|---|---|
| [`rules.puck`](games/snake/rules.puck) | Uncapped real-time Snake for one to four snakes over a `size` by `size` grid (16 by default): linked-cell growth with vacating-tail chase, authored walls or wrap, seeded food stream, deadline-gated accelerating beat, two-slot turn queue per snake, solo best score and versus last-snake-standing resolution. |
| [`station.puck`](games/snake/station.puck) | Snake on the game station: a board creation painted directly from the grid in blocks, one snake per seated place, sub-tick two-turn ingress via `inputEvents(chair, …)`, live touch and mouse swipe steering, emblem, score strips and console commands (`snake.turn`, `snake.new`). |

## The documents

Start from the worked example, the minimal lab
([`../debug/labs/minimal.puck`](../debug/labs/minimal.puck)): a world that imports the standard through its plain
walker and declares only its floor, its spawn point and its seat count. It boots on its own
(`--world worlds/debug/labs/minimal.puck`), and everything it seats, frames, binds and builds with is the standard's.

```puck
import "../standard/walker"
```

`standard.puck` composes `inputs.puck`, `quality.puck`, `skin.puck`, `controls.puck`, `editor.puck` and
`companions.puck`, and expands `camera.puck`'s `cameraFeel()`. It names no schema, so it is a fragment the importer
composes, and it depends on nothing outside this package: its controls author the bar (the `bar` overlay) and the
resting page (the `on-foot` overlay) every refinement builds on. `walker.puck` is the plain avatar: a capsule that
walks, runs, jumps and falls, seated through the player module (`player(...)`, one form, no suits). It imports the
standard and refines it, so a world imports it in the standard's place; an author's own avatar replaces it with a
contract of its own (the default character's, [`avatar/default/contract.puck`](avatar/default/contract.puck)).
`collision-policy.puck` holds how bodies meet the world (`bodyCollision`) and the contact and overlap policies a world
sets beside it; the walker and the debug set both take it rather than writing the block out.

`noclip.puck` gives any avatar a free-flight escape hatch: the `noclip` channel and body register, a collider-less kit
the body flies on along its view, and the size hold that keeps it at full size while it is on (no key binds it;
`body.press noclip` presses it). Its kit selector must
read before any suit selector, so a world seating a suited avatar imports it ahead of its player
(`../debug/labs/stage.puck` imports it before the gallery's player, which seats the default character); a world that folds noclip into its own form register refines
it by name, as the debug world does (`../debug/noclip.puck`).

`character.puck` names the identity template every character an account mints starts as, `identity.puck`, whose
record pools hold what a character keeps: the menu's notes, tags and links, its marks, items and quests.
`quests.puck` is a library a world imports to give quests: `questStart`, `questAdvance` and `questSetAsideNow` splice
into a rule over the players, and `questChain` declares a chain of parts, each open to a character who finished the one
before it, and the share that offers the chain to a group's members, each joining at the farthest part it qualifies
for, with the sharer's `questShares` recording who accepted, completed or did not qualify. The prior-art debug world's lantern trail is
the worked chain ([`experimental/debug-world/lantern-trail.puck`](../../experimental/debug-world/lantern-trail.puck)). `questWaypoints` makes a quest whose
steps are places, each reached by coming near it, and `companionQuest(owner, questId)` has that owner's companion guide
its owner toward the step it has reached, below a lock, a ping or a hand-written guide; the companion lab's flight is one
([`../debug/labs/companion-guides.puck`](../debug/labs/companion-guides.puck)).

`motion.puck` authors the standard's body motion programs: `walk`, which every avatar that walks imports, so a
correction to it reaches them all. An avatar's speeds, holds, turn and actions stay in its own kit; a
world refines the program itself by declaring a `bodyMotionPrograms` row named `walk` in its own body.

`skin.puck` also authors the standard's screen materials (`screenMaterials`): the display treatment a screen row or a
creation face names by id (`material: crt`), the CRT among them. A screen's picture always fills its face; a
material draws the display's pixel structure over it (scanlines, subpixel stripes, a vignette, a glint and a soft
rounded edge), and a device's bezel is geometry it authors round the face. A material id is a module's name like a
state row's: an aliased import qualifies it, and a host names one an import declares only when that import exports it
under `bindings`, as `skin.puck`, `standard.puck` and `walker.puck` export `crt`.

`inputs.puck` declares the shared semantic channels (`forward`, `strafe`, `turn`, the face axes, `jump`, `run`,
`flight`, `rise`, `dash`, `interact`, `start`, `select`, `confirm`, `cancel`) the controls and the games bind; a world
declares its own actions beside them (the debug world's `suit`), as a module declares the one it owns (`noclip.puck`'s
`noclip`). `quality.puck` authors the
`world.quality low|medium|high` presets; until initial development is done every machine runs `high`. It also authors
`render.devices`, one profile for each device the standard ships for: the quality table the device runs and the memory
it may use (`deviceMemoryMiB` caps the device pool, `hostMemoryMiB` the host pool, each only where lower than the pool's
own limit). The engine selects a profile by the adapter's name, or `world.device-profile <name>` by name; a world
overrides or replaces the rows like any other. `skies.puck` is
a library of sky and air presets (`clearDay`, `overcast`, `starryNight`, `polarNight`, `clearDayAir`,
`overcastAir`) a world expands inside its `render.sky` and `render.atmosphere` blocks, and the day cycle
(`dayCycle`), which a world expands at the top of a fragment of its own: a state clock whose row holds the day's phase,
and on it the `key` light's direction, colour and illuminance and a clear sky that turns to night
(`worlds/gallery/day.puck` is the worked example). Its clouds are drawn for the camera alone unless the world passes
`cloudVisibility: both`, which lets the deck light the place and colour the fog that reads the sky; the volume relights
for the deck's light, never for its drift (`worlds/debug/labs/waystation-sky.puck` is the worked example).

`editor.puck` authors build mode whole, as rules over each seat's cells keyed by its body: the `build` channel and its
toggle on every resting page, the tool's channels and rules (grid, snapping, holding, placing, picking, taking,
removing, selecting, nudging, turning and scaling, each edit the seat's own through the `aimPlace`, `aimRemove` and
`aimMove` effects), the `build` aim the rules and marks read, the marks a building seat sees, its over-the-shoulder
`build-view` framing, and the build page the seat's `building` cell selects, its label reading what the seat holds.
The controls document
authors the cursor, icon and badge tables, binding bar, trigger pages and play
wheel, and lists the default context sets. `pad-kit.puck` is a library of source
lists, the bar's slot list (`barSlots`), shared ring definitions and the play
wheel's row (`playWheel(rings)`). The bar's icon row is keyed by action id
(`forward`, `rise`, `interact`, `confirm`), so a context's entry that names a
standard action wears its icon. The standard's rings, pages and slots name only
what the standard provides. What the debug world set adds to them (Respawn to
its stage, the Suit sector, its avatar's inspection layouts and jetpack
isolation) lives in [`../gallery/set-controls.puck`](../gallery/set-controls.puck),
which the gallery worlds and fresh debug world import in the
standard's place; the prior-art debug world's own console commands live in
[`experimental/debug-world/controls.puck`](../../experimental/debug-world/controls.puck).

`free-camera.puck` is a library whose `freeCamera(...)` template authors Free Cam (a seat leaves its body and flies a camera):
a seat mode with explicit inhabited placement ids and a named first-person camera program, plus the flying kit and the toggle. The importing world owns the population, so it adds `freeCameraBodies` to its
`bodies.capacity` and expands the template ahead of its other inhabitants
([`../debug/debug.puck`](../debug/debug.puck), and prior art in [`experimental/debug-world/free-camera.puck`](../../experimental/debug-world/free-camera.puck)); a world that does not expand it has no Free Cam.

`physics.puck` authors `collision.bodyContacts`' soft-contact frequency, damping
ratio and maximum push-out speed. The standard chooses 30 Hz, 10 and 3 m/s;
an importing world overrides those fields in its own collision section. It also
hands `bodies.sleepAfterSeconds` the idle floor `kits.puck` authors
(`idleSleepAfter`, half a second): how long a body nothing drives or moves stays
idle before its motion program stops until something wakes it.

`spread-arrivals.puck` chooses how remote players arrive, where the engine's default places each exactly at its
anchor and tests nothing (`bodies.arrivals`): an arrival takes the first point outward from its anchor that no standing
body is within a metre of and where the seat kit's body stands on walkable ground, set down on that ground, and arrives
at its anchor when none qualifies. A world opts in by importing it, keeping its own `arrivals.spawns`. Whether players
then push one another apart is the player module's `bodyContact` (`player(..., bodyContact: "Overlap")` lets them pass
through one another).

`styles.puck` is a library of cel styles (`celStyle`, `celHardStyle`): `celMaterial(row, style)` lays a style's band
and its ink on a palette row, `celHatched` adds the ink's strokes in the shade, and `celPaint` is the band with no
line. Each marks its row styled, which `world.styled` switches live; `continuousStyle` keeps a row unstyled.

`ink.puck` is the library of lines: the `ink` and `inkHatched` shade templates, which draw the edges a view finds
(silhouettes, folds, the boundaries between objects and between materials) by a program's ink phase, and the inks
that carry their values (`standardInk`, `boldInk`). `inked(row, pen)` and `hatched(row, pen)` lay one over any row's
program, and a world restyles one with `standardInk with { ... }`.

`tones.puck` is a library of display transforms (`filmicTone`): a world names one as its `render.tone`, the curve each
view's exposed light goes through before its display pass encodes it, and a world with none shows its exposed light as
it is.

`sealed.puck` is a library of sealed inboxes (`sealedInbox`): a row per seat that only that seat and the world's rules
read, through which a seat hands a game a value no other seat may read (a sealed bid, a vote, a whisper, an order),
and which a game's own rule collects. The games in [`../games/`](../games/README.md) use it.

`architecture.puck` is a library of building pieces in the canyon-workshop language, each a template a creation
expands with the palette slot its materials start at: the display plinth, the branched pier, the window bay, the fan
shade (leaves on one driver that follows a state cell), the balustrade (a length of evenly spaced posts that closes
with a post at each end that stops, and shares one where another length carries on), the planter, the bench and the
banner. Its toy
pieces are the arcade cabinet (for one player or two), the television set (a television on a low stand, a console on
its shelf and a cabled pad for each player) and the lounge (a rug and two beanbags). The debug world's gallery is built
from it (`../debug/gallery.md`), and `../debug/gallery-kit.puck` holds one of each canyon piece for `puck mesh preview`.

`climbing.puck` is a library of climbing-wall pieces: a face of canyon-plane plates over seams whose flat backing is
the one surface a world makes holdable, the frame a face stands in, with the ledge a climb tops out on or none where
the wall runs up under a ceiling, the hold families
(jug, crimp, sloper, pinch, foot chip and volume, each with a recessed bolt), a segmented landing pad, and
`climbRoute`, which lays a route's holds along a line of points on a face so a world places one copy of a family's
prototype per hold. The debug world's gallery climbs one with `climbAction` (`../debug/gallery.md`).

`game-station.puck` is a station whose table's top is one glass display that plays a catalog of games, one at a time, as
a display station shows a catalog of shapes: the table in the display stations' family, its glass panels, the chooser
(a holotable: the browsed game's emblem turning as a hologram over a projector ring, each catalog row naming its
`emblem` prototype and `description`), a console for each of the table's four places worn only while a player sits
there (‹, PLAY and › with the description and a SELECT A GAME plate facing the chair while choosing, GAMES, NEW GAME,
the game's title and its status line while a game is shown), the `station.game` and `station.games` mailboxes, the
board engage with four chairs and the pick grid, each place's presses packed into one cell, every press taken alike
from the pick button at the pointer and from a finger or pen on the glass (the tabletop's own contact sweep,
`contact(each, cell)` and `contact(each, side)`), the hologram's pieces (`gameStationHoloCard`, `gameStationHoloBar`,
`gameStationHoloRing`, `gameStationHoloPip`) a game's emblem is drawn with, glass paints (`displayFill`, `displayRing`, `displayText`,
over `architecture.puck`'s `faceFill` and `faceText`, which the gallery's consoles paint with too) and
`gameStationTokenBlank`, a creation that shows nothing for a placement a game needs but draws none. Every station
of a world plays one set of rules (`gameStationRules`, each rule sweeping the stations), and its state is a cell
under its place in the world's list or its member of a family of rows; the board area's panels are cut into bands every
game's paints share (`gameStationBoardPanels`, over `gameStationBands`). A game draws itself on a station from its own
state, and its station module hands a room of stations one record (`game-station-set.puck`'s `gameStationGameOf`): its
title, description and emblem, the bodies it stands at a station, the shared kits it stands on (the cards'
`cardStationKit`, the solitaires' `solitaireStationKit`), its board paints, and the templates of its world part, its
rules of play and its play at the glass. `gameStationSetOf(stations:, games:)` stands every station of a world over a
list of those records and `gameStationBodiesOf(count, games)` sizes the population from their bodies, so a new game is
its own module and its record, with nothing in any world's set to change: `games/chess/station.puck`'s
`chessStationGame`, `games/cards/klondike-station.puck`'s `klondikeStationGame` and the rest of `games/`.
`holodeck.puck` is a pool of bodies a board materializes for the game it
shows and releases when the game changes or ends: each body an inhabited placement admitted by its pool's one cell
(`holodeckShown`, written through `holodeckShow`, so a game switch is one write) and counted by its own (`holodeckLive`,
written through `holodeckSet`), and posed once it exists (`holodeckStands`, `holodeckMark`),
with a look a game can change while a body stands (`holodeckLookOf`, a Text cell the body's look is read from as it is
admitted). It knows no game; a station's chess pieces and cards
are its worked pools. The debug world's station (`../debug/game-station.md`) is the worked example. A pool's bodies
materialize and dissolve as the board shows and releases them (`holodeckTransition`, which a game's looks carry).

`form-transition.puck` is how a body changes form on screen, for any look: an effect record a look's `transition` carries
(`arrive` as the look starts being worn, `leave` as it stops, and `switches` for a switch with one particular look). Two
families: a band that sweeps the form's real surface behind a bright edge, dissolving it into motes or building it with
motes settling on (`formDissolve`, `formMaterialize`, paired by `formMotes`), and a form that comes apart or goes
together part by part, each moving part launched off to tumble and bounce off the world's real surfaces or flown in from
a scattered start to lock into place (`formShed`, `formAssemble`, paired by `formPieces`). Every value is an argument or
a member an author overrides; the engine plays them (`WorldFormEffects`). The humanoid's suits and
unsuited form (`avatar/humanoid/humanoid.puck`, with the default character's own transitions in
`avatar/default/character.puck`) and the holodeck are the worked examples. `formParting` is a net's parting (a net
facet's `opening.effect`): a ring of light that grows out from the opening as the ropes splay, with a few motes rising off
the strands it crosses, which the engine sweeps over the net's displaced strands.

`place.puck` is the carrier a named place rides on: a creation that draws nothing, which a world places with a `region`
so `body.place` names where a body stands and a rule sweeps whoever stands there. `reach.puck` is a library over it:
`reach(id, box, parent)` is the floor before a plate, a button or a door where the context button acts, its box in the
frame of `parent` (a placement, or the world's own), and `pressing()` the test a reach's rule gates on, so one rule over
`region(id)` costs the bodies in reach. A reach under a group's root stands, turns and scales with it.

`bounds.puck` is a library of boxes given their bounds (`boundsBox` for a world-space box in a creation at the origin,
`localBox` for one in the creation's own frame, `barRing` for the three bars round a canvas), for shells, furniture and
frames built from boxes.

`frame.puck` is where a group of rows stands in the world, as an SVG group's transform places what it holds: a frame is
`{ position, yaw, scale }` (`frameOf`), and `frameRoot` stands a group's root placement with its three values, so every
row parented to the root follows it, its size, colliders, faces, regions, boards and anchored lights included. What a
group writes in the world's own coordinates carries the same frame through `frameAt` (a point), `frameLength` (a
length), `frameYaw` and `frameRotation` (a heading or turn) and `frameBox` (a box, square to the world's axes, exact at a
whole number of quarter turns); `frameLocal` reads a world point back into the group. The portal and panel modules take
their rows' `site` as a frame, so their spawn points and glass paints follow a turned or scaled group, and the debug
world's gallery stands every one of its modules in one (`../debug/gallery.md`, "The modules").

`size-field.puck` is a library of one template, `sizeField`: a list of zones (a capsule about a path, a box, or both)
where a body's size register is a function of its progress along the zone's path, `start * power(end / start, t)`, so
each equal step multiplies its size by the same factor; a vertical path in a box sizes a body by its height over a
stair's well or a lift's shaft. The first zone holding the body decides, so a well listed before the floor round it
wins there. A body holding a named identity fact (a pass a puzzle grants) takes a pass size in every zone instead. One
world rule writes the size from the body's live position, so every observer sees the true size; the named sizes live in
a world table the console retunes live. A field stands in a frame (`frame`, frame.puck): its zones are written in the
group's coordinates and its sizes are the group's, multiplied by the frame's scale, so a body in a group stood at half
size takes half the size and its physics follows. The gallery's level 1 and its entrance (`../debug/gallery.md`, "The
size of level 1" and "One frame") are the worked example. A zone may also ease its curve still at both ends (`ease`,
over `sizeFieldEase`) and cover a share of one longer path (`part`), and `sizeFieldPath` writes a whole turning path as
one eased curve: the path is a polyline rounded into circular arcs (paths.puck's `roundedPath`), each arc a zone that
reads a body's progress by its angle, so the size runs on continuously round every turn whatever line the body takes.

`size-tunnel.puck` is a library of one template, `sizeTunnel`: a bored passage whose walker's size follows their place
along it while the passage grows with them. A tunnel is a junction and the branches that leave it, each a polyline to a
mouth, a hatch (a sized doorway only a body the hatch's size passes) or an exit (a false wall whose leaves, in the
disguise of the wall they stand in, swing open before a body coming out and stay open a while, so a body outside can
slip in). The bore is generated a walker's stride apart along each branch's rounded path, every section at the size a
walker takes there (the size field's own curve, `sizeFieldAt`): a floor tile, uneven stone walls laid in strata, a
crown, ribs, torches with short-reaching lights and a queue railing, so the passage looks the same at every size. Its
look (`sizeTunnelPaletteOf`, the torch's light), proportions (`sizeTunnelBoreDefault`) and door (`sizeTunnelDoorDefault`)
are the author's; `sizeTunnelMouths` gives a host each mouth's point, heading and the hole it cuts in the wall the mouth
opens in. The gallery's escape tunnel (`../debug/gallery/tunnel.puck`) and its lab (`../debug/labs/tunnel.puck`) are
the worked example.

`kits.puck` is a library of kit parts: the gravity and the ground, fall and air holds a body wears (`groundHold`,
`fallHold`, `airHold`), the motions a kit derives its own from with `with` (`walkerMotion`, the walker's 4 m/s walk
and run, and `stillMotion`, a body the rules pose), and the kits of a piece that stays where it is put (`pieceKit` for
a rigid piece the physics settles, `heldKit` for a cursor the rules pose). `rigidPiece` stands one such piece in a
world (a placement inhabited by one body under the kit), and `stillLooks` writes the look rows that wear creations
still (`stillLook` for one row with its own source), which pieces, cursors, a ship and the holodeck's looks share.

`contact-course.puck` is a library of shape templates a world lays out to try how bodies meet ground: `stepUpRow`,
`slopeRow` (with `slopeTop` and `slopeRun` for what stands past a slab), `stairFlight`, `drumRow` (sharp, rounded and
chamfered rims side by side) and `wallRow` (walls thin enough that only a certified sweep stops a body at them). Each
takes the palette slots its pieces wear. The humanoid lab's terrain station and the physics lab
([`../debug/labs/physics.puck`](../debug/labs/physics.puck)) are built from it.

`gravity.puck` is a library of gravity designs for a world of planetoids: a gravity area row for each shape of pull
(`ballPull` for a ball, `shapePull` toward the nearest solid surface, `axisPull` for a log or the inside of a pipe,
`slabPull` for a slab walked on both faces, `roomPull` for a room whose gravity a state row scales, `driftPull` for
the faint pull of open space), the launch pad that carries a body standing in a region to a landing along an arc
(`launchPad`), and the pad that writes a gravity row (`gravitySwitch`). The debug world's planetoid field
(`../debug/galaxy.puck`) is built from them.

`contexts/tabletop.puck` also holds a seated player's buttons at a table game: the buttons and the channel each reads
(`seatButtons`, `seatSteps`), whether one is held past half way (`seatHeld`), and the rule template that records its
press in a seat row's `<button>Edge` and `<button>Down` cells (`seatPress`), which a game's presses rule calls in a
`for` over its buttons.

`rhythm.puck` is a library: `rhythmJudge(...)` grades each seat's presses against its world's score and tracks the
phrase they play (a list of steps, each a note on a beat; a press is a channel that means one note), with windows, a
strength that a miss lowers by one, a run of misses that ends the phrase and a miss for a beat that passes unplayed,
all as rows and rules a world refines by id. One `forEach: inputEvents(seat)` rule a seat judges every press a step
admitted, oldest first, up to `pressesPerStep`. It names no instrument, so a dance's moves are the same call with
different presses. `instrument.puck` is a library built on it: `instrumentPlay(...)` authors the breath and four vent
channels, the binding page that opens while both triggers are squeezed (blank unless a world passes `breathSources` and
`ventSources`), the rules that raise and lower the
instrument, the `instrumentBeat` row of the beat each raised instrument last felt and its `haptics` rows
(`instrument-beat-<seat>`), and the judge over the vents, and `instrumentFamily(...)` is the input family a world lists
in its `inputModes` so the vents are accepted only while the instrument is up. The [bard world](../debug/bard.puck)
plays the [debug score](../debug/score.puck) on the labs' stage. Press breath and the vents through the console.

`typing.puck` is a library: `typingPlay(...)` authors a typing game with no place or look in it. Words come down lanes
toward a seat on its world's beat, the seat types one to clear it, and one that arrives costs a life. It authors the
`typed` text channel, the page a seated player's keys switch to, the rules that sit and stand the seat at a bench,
judge every typed character at the time it was typed, step the lanes, turn the waves and end the run, and the state
a world's panel, keyboard lamps, looks and score read (the run, each lane's word and progress, the characters to
light, the name of the text effect each word is drawn with). The words are tiers of strings the importing world
passes, turned into the letters the rules compare by `scalars`. `typingFamily(...)` is the input family a world lists
in its `inputModes` so typed text is accepted only while the seat sits. The prior-art debug world's
[`press.puck`](../../experimental/debug-world/press.puck) expanded it as a typesetter's bench.

`terrain.puck` and `foliage.puck` are optional libraries. Foliage supplies
`broadleafTree`, `mossyRock`, `grassTuft`, `sceneryPatch`, `sceneryScatter` and
`windMeadowTile`; import it with `import "../standard/foliage"` and expand its
templates inside `prototypes` or `placements`. `sceneryScatter` translates a
table of positions, scales and yaws by an origin, with optional solid contact.
The [prior-art debug meadow](../../experimental/debug-world/meadow.md) is the worked placement and wind example.

`hydrology.puck` is a library: `hydrology(...)` authors a conserved water cycle on a flow lattice (a melt clock, a
glacier's meltwater, a lake at its sill, falls, a river and an aquifer that levels against it) and its gauges, and
`water.puck` is the scenery bound to them (`riverChannel`, `fallsRibbon`, `glacierMass`, `lakeSurface`, `floatGauge`,
`stoneBridge`). The river is a `waterViews` field body in a cut channel and the falls are geometry, each with shading that flows: the standard's `streamFlowLayer`,
`fallsFlowLayer` and `lakeFlowLayer` are palette `flow` layers, and `foliage.puck`'s `meadowWind` runs the same layer in
world space over the meadow's grass. `kits.puck`'s `swimHold` is the hold a kit leads its list with to swim where a world has a medium. The
prior-art debug world's [water](../../experimental/debug-world/debug.md#water) is the worked example.

`rainfall.puck` is a library: `rainfall(...)` authors how hard it rains as one state row, `rainfall`, from 0 (dry) to 1
(a downpour), the `rainfall.set` command that writes it, and the falling streaks as a `render.particles` emitter whose
density a rule derives from the row. The streaks land (`lands { texels: shelter }`) on whatever their view shows and
throw a splash where they do, and none falls in the world's shelter from the way the rain leans. A drop's light is
physical by default: each texel of its streak holds it only for its width's share of the exposure, so fast rain reads as
a faint veil. `rainfall(drop: streaked(hold))` names a particle shade program instead; `streaked` mixes that share
toward one by `hold`, so 1 draws every streak at its full brightness, the bright rain of a stylized look, at the same
cost. `rainfallWet` is how wet the open surfaces are, eased toward the
rainfall and carried by the render lane of the same name; `rainWetted(row)` wraps a palette row with the `wetted`
shade program, which darkens and glosses it where it is wet and leaves it dry where the rain cannot reach
(`surface.sheltered`), and with `pooled`, which
stands water on level ground where the runoff is deep and rings it where drops fall. The row keeps its own dry gloss:
the passes that decide before shading which surfaces mirror the screen read the glossiest its program can write.
`rainWet` is the record of that look a row overrides. Its `water` names the lattice row the pools read
(`runoffWater`); a row without `water` carries the film alone and pays nothing for the pools. With a positive
`flowStrength`, the rings travel along the X and Z rows named by `flux` (`runoffFluxX` and `runoffFluxZ` by
default). At zero strength the rings spread where they fall. `rainfallRunoff(origin, size, ...)` is a ground
lattice on which the rain gathers in a procedural bed's hollows, runs down its fall and its channels, and leaves by its
drains, soaking away once the rain stops. Each channel is a stroke whose floor interpolates between the depths
in its `depth: [atFrom, atTo]` pair. Set `coverTop` to a world Y height and place `origin` just above the
ground. The authority reads the contact geometry in that range, gathers rain on covered columns, and sends
it downhill until it joins the ground water in an open column.
`rainBeaded(row)` does the same for a glass row: beads standing on the
pane and runs sliding down it, bending what shows through. `rainfall(mist: { clear, downpour })` binds the world's fog
to the rain, and `rainfallDrips(name, from, to)` drips one edge, an eave's lip or a sill, for as long as the surfaces
stay wet. `rainfall(sound: { hiss, body, patter })` gives the rain its voice, a hiss and a low roar that fall under
cover (`hissSheltered`, `bodySheltered`) and a drumming heard only there, each following the listener's shelter
(`listener.sheltered`); the patches are under `patches/`, and the world's
own `audio` section sets the listener and the master level. The shade programs read `rainfall`'s lanes by name (`lane("rainfallWet")`, `lane("rainfall")`), wherever the composed
world places them. A
world imports it and calls it once; the
[waystation lab](../debug/labs/README.md#waystation) is the worked example.

`camera.puck` is a library. `cameraFeel()` authors the shared input feel (pointer, stick and gyro), the `camera-boom`
response, the zoom bounds/step in `views.seatControl.boom` and the `views.builtinTransition` envelope (seconds and render-scale dip) of the built-in seat ladder; `chaseCamera(rig, ...)` authors a seated body's whole
chase camera (seat control, clearance mode with each treatment's rise ceiling and close target, the eye's radius and
skin, character fade, automatic first person, the boom and the rig) from the body's own offsets, with the chase-camera
decision's values as its defaults. The player module expands it with the worn form's offsets (`player(...)` in
[`player/player.puck`](player/player.puck)). Mouse wheel changes the requested
orbit distance; middle click resets distance and angles. The play wheel's hold
pages bind `mouse.wheel` to `player.wheel.scroll`, replacing the inherited zoom
source by source, so scrolling steps the open wheel's ring and leaves the boom
alone until the wheel closes. `world.view.camera 1 full` reports the requested
distance and bounds, including in a headless World. `chaseCamera(wall: wallFraming(...))` adds the
framing of a body on a face it cannot stand on (a climber): the eye draws back and looks up the
face while the `HoldingUnwalkable` fact holds, eased on the `camera-wall` response, and
`faceFrame: Body` (the template's default) reads the stick in the body's own frame there, so orbiting
the camera never changes which push climbs.


`motion.puck` supplies `walkMotion()` and `easedTimedMove`. Use the latter
in a kit action to specify its travel, signed yaw and duration with a smooth
start and end. [Timed moves](../../docs/reference/physics.md#the-motion-program-core-motion)

The standard's controls are a minimal base ([the decision](../../docs/decisions/input-channels.md#the-standards-controls-are-a-minimal-base)):
the keyboard binds the console key, WASD, Left Shift and Space, the pad binds its neutral page, and every page held on a
trigger or shoulder is defined and empty. Its pages' plates are therefore empty beyond the resting page's.

The standard authors two bar layouts; every page fills the same twelve pad
slots (the d-pad, LB, L3, the face buttons, RB and R3) in both. `wings` is the
default, drawn with the `single` model: the mirrored six-slot diamonds (45/600
plates, a 60/600 central gap, 24/45 badges offset by 0.4375 plates) showing the
active page alone. Full wings (`wings stacked`) draws every page at once: View
and Debug nest above the primary pair, one pitch inward and two outward, two
pitches up, after the
[GamePadActionBars](https://github.com/ByteTerrace/WorldOfWarcraft.Addons.GamePadActionBars)
addon; inactive banks draw at half alpha. `sidebars` is straight bars at the
wings plate size, likewise single (the active page in the bottom strip) or full
(`sidebars stacked`: the Move strip along the bottom edge, the View/Debug columns
at the left/right edges), with the modifier row and page name clear above the
strip.

A player swaps live from the console: `run controls.bar
wings`, `run controls.bar wings stacked`, `run controls.bar sidebars` and
`run controls.bar sidebars stacked`.
`run controls.bar.compact` applies a 0.72 plate multiplier and
`run controls.bar.full` restores 1. These are per-seat preferences; a wheel
sector acts on the seat that opened it. They join session rebindings when
`identity.bindings.save` saves the selected identity. `world.binding-bar`
reads the resolved layout name, model, scale and placed slots.

The engine's `player.binding-bar layout|model|scale <value> [seat]` is the
generic setter those commands compose; its `model` takes `single` or `stacked`, and refuses any other name. `auto` clears one session preference.
Without a seat preference, the authored `LayoutCell` and `ModelCell` still
select the world design, with `single` displaying one bank and any other
model displaying every bank placed by the selected layout.

A context overlay replaces only what it declares
([decision](../../docs/decisions/input-channels.md#an-overlay-replaces-only-what-it-declares)).
Sitting at a board (the `tabletop` overlay, `contexts/tabletop.puck`)
makes its Board page replace page 1, the resting page. Every page and chord
command the overlay does not declare stays the player's: the triggers still open
View and Debug, the left shoulder still opens the wheel. An overlay page that
binds a control takes that control over, so the board's two mouse buttons pick
and cancel instead of walking. The layout, model and scale stay as the player
or world set them, and leaving restores the page before. No bank names Board, so it takes the place
of the bank whose page the same held modifiers select (Move's, the resting
page): under `single` the bar shows Board alone, under full wings every page
with Board active. `world.binding-bar` reads the active `page` and the
`activeBank` it draws in.

An import composes rows by id. To change a standard design, declare its id in
the importing document's own body; nested objects refine inherited fields.
For example, change the bar's plate size without copying its layout:

```puck
bindingOverlays [
  {
    id: "bar"
    bindingBar {
      layouts {
        standard { buttonSize: 0.045 }
      }
    }
  }
]
```

Unkeyed lists, including a binding overlay's `chords`, replace as a whole.
To replace a keyed list, begin it with `{ $replace: true }`; to remove a row,
declare its id with `$drop: true`. Imports that disagree on the same field need
an explicit override in the importing document. An author can also import only
`controls` or `skin`, or omit this package and author a complete replacement.
See [document composition](../../docs/authoring/README.md#using-a-module-more-than-once).
