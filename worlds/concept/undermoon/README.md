# Undermoon

Undermoon is a side-on exploration game in a slot canyon at night, and a world of its own
([undermoon.puck](undermoon.puck)). A body runs, jumps and climbs along one lane seen from the side, the canyon
standing in depth behind and in front of it. Boot it with `--world worlds/concept/undermoon`.

The benchmark for the genre is the side-on exploration game as Hollow Knight, Silksong, Metroid Dread and Ori play
it: movement that answers at once and forgives a late or early press, one connected place that opens as the player
earns a new way to move, and a picture built in layers of depth. Metroid Prime and Silksong are the benchmark for
mood. The benchmark is for how the game moves and how much there is to look at, never for its look, names or assets:
everything here is Puck's own.

**Its roots (owner).** Undermoon is an independent game. Its avatar is a pilot in a power suit, alike enough to the
gallery's to sell a crossover between the two, and "Moth" is the name of that suit's design and nothing more: no
insect is the subject of this world's art. The root its direction is seeded from is a hybrid: Metroid Prime, FireFall,
Dragon Ball Z, Anthem, Earthsiege, Power Stone and Command & Conquer: Tiberian Sun. That is armour and machines at
a person's scale and above it, flight on thrust and energy, power that is seen when it is used, and a strange land
with something growing in it that should not be. They are roots for what kind of thing belongs here, never a source
of looks, names or assets.

| File | What it holds |
|---|---|
| [undermoon.puck](undermoon.puck) | The world: its seat, its camera and where the zone, the rules and the scenery are expanded |
| [set.puck](set.puck) | What the world stands on before its content: the night's exposure, tone, bloom and air, the contact policy and the 60 Hz tick |
| [sky.puck](sky.puck) | The held night: the two moons as lights, and the sky behind the canyon |
| [zone.puck](zone.puck) | The zone as a body meets it: every piece of footing and wall by its bounds in the lane |
| [play.puck](play.puck) | The rules: the pack, the dial, the fall back to it, and the rising air |
| [rock.puck](rock.puck) | The canyon's stone as a material, and the pieces the scenery is laid out of |
| [scenery.puck](scenery.puck) | What stands behind and in front of the lane, in layers by depth, room by room |
| [works.puck](works.puck) | The instrument's pieces in old bronze: the armillary, the quadrant, the gnomon, the ribs, the dial, the lamps, the cradle the pack rests on; [works-sheet.puck](works-sheet.puck) stands them in a row |
| [crystal.puck](crystal.puck) | The crystal, the one thing that grows here and should not: clusters of glass shards lit a cold green from inside |
| [pilot/](pilot/pilot.puck) | The pilot: her suit's set and colours (`outfit.puck`, `suit.puck`), her form and its moves (`contract.puck`), her looks with and without the pack and the light that rides her (`pilot.puck`), her seat, and a studio sheet to judge her on (`sheet.puck`) |

## What is its own

**The place is under the canyon country, at night, under two moons.** The gallery stands in a valley of warm
stratified cliffs under two moons, one pale and one dark. Undermoon is a slot the water cut down through that same
stone, far from the valley's lamps, and at its foot an instrument an earlier people built to follow the moons. Nobody
is there now.

**The pack.** The one thing the player earns here is the suit's back item, a jet pack: worn, a press in the air
lights it and the body glides on its thrust. It is equipment, so earning it changes what the pilot's suit wears, and
the place is laid out so that two things first seen from the wrong side (a gap of open air, and a shaft where the
air rises) become ways through.

## Look intent

The game has a direction of its own inside the direction Puck's art is heading
([the visual bar](../../../docs/game/art/README.md#the-visual-bar)): painterly, banded light, a held palette. Nothing
is copied or restyled from another world of this repository; the world imports the standard's mechanisms and sets
every look value itself.

**Seen against the light.** The pale moon stands behind the canyon, above the picture and to its left, and is the
place's one shadow light. The place is therefore seen against it: what lies level and what faces left is a pale
rose-cream, every face turned toward the viewer is a deep violet shade, and the cel band holds each form in those two
values with a soft edge between them. Its light reaches the lane only over what is low in the wall behind it and
through the gaps in that wall, so each room has its own share: the way in is open to it, the hall has one window
whose light falls across the dial, and the roost has none. The dark moon hangs in the picture, low over the far rim.

**The stone is bedded.** The canyon is one warm sandstone laid down in beds, each bed its own value, the pile
dipping a few degrees so no band rules a level line. Every mass is a pile of thicker beds, each a little wider or
narrower than the one under it and turned a few degrees, so a wall steps in and out and each step casts a line of
shade; wind and water have worn every edge round. What lies level wears pale dust, which also marks where a body
can stand.

**Depth in steps of air.** The lane's own stone is the warmest and the most contrasted. A mist lies in the canyon's
depths, so what is low and far sinks into one dim blue-violet; above it the air takes a little of the towers in the
middle distance and most of the far rim, toward the glow along the horizon. What stands in front of the lane is near
black.

**The works are teal.** Everything the earlier people built is one old bronze gone teal, so a made thing reads at
once against the stone. A slat of it is a deck a body can jump up through and drop down through, a value lighter than
the instrument behind it.

**Three lights, three colours.** The moons' light is pale and cool. The lamps of the works, and the pilot's own
lights, are warm. The crystal that grows here glows a cold sea-green: it is the colour of what is strange in the
place, and nothing else wears it.

**References** (the world outside the repository; each named by its source). Places and made things are taken from;
other games are a benchmark for how much reads at once, never a source of looks.

| Reference | Traits to take |
|---|---|
| Antelope Canyon and the other Navajo sandstone slots (photographs) | Smooth flowing faces, columns and flutes the height of the wall, bands that follow the bedding across every curve, light that falls in from a narrow sky. |
| The Wave, Coyote Buttes (photographs) | Beds a hand to a stride thick in one warm colour, each a different value, with thin dark partings. |
| The Siq at Petra | A made thing met at the foot of a narrow canyon: architecture cut into and set against water-worn rock. |
| Jantar Mantar, Jaipur | Instruments for the sky at the scale of buildings: stairs to nowhere, great arcs and rings a person walks under. |
| Weathered bronze (statues, ship fittings) | Deep teal patina, with the metal showing only where it is worn. |
| Moonlit desert photographs | Two clear values, cool shade with colour in it, a sky lighter at the horizon than overhead. |
| Side-on exploration games of 2017 to 2025 | The benchmark only: a readable lane, dark shapes in front of it, and layers behind it that fade with distance. |

## How it plays

The zone is one connected place of three parts, left to right ([zone.puck](zone.puck) holds every piece):

- **The slot.** The way in: a ledge high on the canyon wall, two steps down, then a chimney between two walls. A body
  slides down it, and coming back jumps up it from wall to wall.
- **The works.** The hall of the instrument. The moon dial stands on its floor. Two slats climb to a gallery on the
  west wall. A second gallery stands 14 m east across open air, and past it a shaft where air rises out of a pit in
  the floor; the rim is at the shaft's top.
- **The roost.** A low chamber east of the hall, past the pit, where the pack rests on its cradle.

The pack makes the place whole: from the west gallery a jump and a glide reaches the east one, and a glide in the
shaft rides the rising air to the rim.

| Do | Keyboard | Pad |
|---|---|---|
| Run | A, D | Left stick, d-pad |
| Jump; held longer, higher | Space | South |
| Jump off a wall | Space while sliding down it | South |
| Drop through a slat | S and Space | Down and South |
| Glide (with the pack) | Space again in the air, held | South again in the air, held |
| Take the pack, rest at the dial | E | North |

- **The run and the jump.** She reaches her pace of 7.5 m/s and stops in under a tenth of a second and turns on the
  spot. A held jump tops out about 3 m up; a tap is a hop. A press up to a tenth of a second early jumps on landing,
  and one up to a tenth of a second after running off an edge still jumps.
- **Walls.** Driven into a wall she can hold, she slides down it at 3 m/s; a press there jumps off it.
- **The dial.** Resting at the dial lights it and saves the world. A body that falls out of the zone stands at the
  dial again, or where it came in if it has not rested.
- **Kept on the character.** A seat playing under a character keeps the pack and the dial on it
  ([play.puck](play.puck)), so they are there on its next visit. A seat under no character keeps them while the world
  runs.

## From the console

- `body.pose <x> <y> 0 -90 0 0` stands the body anywhere in the lane; `body.where 0` reads where it is and what it
  is doing.
- `body.press <channel> <value> <seconds>` presses `strafe`, `jump`, `glide`, `down` or `interact` as a seat does.
- `world.state packHeld`, `dialRested` and `dialLit` read what has been earned.

## What it proves

- **A different genre in `.puck` alone, at 60 Hz.** The moves are the standard's player actions and the seat is the
  standard's side-on seat ([../../standard/side-on.puck](../../standard/side-on.puck)); the rules are a page.
- **Platforms met from one side** (`solid { from [0, 1, 0] }`), a press that is a wall jump or a ground jump by what
  the body is doing, a seat camera that takes no look input, and motion held to the lane's plane
  (`motion { plane }`): four engine pieces this world asked for, each proven first in the
  [platforming lab](../../debug/labs/platforming.puck).
- **Depth from the scene itself.** The camera is a perspective one, so the walls behind the lane and the shapes in
  front of it move against it as the view travels, with no layer faked.

## What is open

- **The pilot's suit is the standard's** ([../../standard/equipment/power-suit/](../../standard/equipment/power-suit/sets.puck)),
  in this world's colours. She is seen running and gliding on her sheet and in the hall. Not judged yet: her wall
  slide and landing in the suit, the pack's own paints (its hatches keep the standard item's lavender and cyan at
  any colourway), and the boots of the suit without a pack, whose mesh shows open edges in a still preview. Taking
  the pack plays no transition: it is simply worn.
- **The look does not meet the visual bar.** A look critic failed it twice, the second time with the suited pilot,
  the crystal and the ringed moon in the picture. What it still fails on, in the critic's order of worth:
  - **The stone is slabs.** The footing reads as table tops with counter lips, stumps under them and joints where
    two meet; walls end in ruled vertical edges; the roost's ceiling and back wall show straight seams and panels.
    A water-worn slot has irregular plans, undercut and fluted fronts and no straight edge anywhere.
  - **Nothing reads as rock in front of the lane.** The hall's lower third is a dark void, and the dark shapes at
    the picture's foot read as blobs. The near layer is to be fluted columns and lips with a rim of light or haze.
  - **The crystal reads as lit tubes.** Each shard is one flat colour with no facets, and every cluster is the same
    six blades. It is to read as glass, in clusters that differ, with its light on the stone about it.
  - **The pilot and her pack.** Her pale legs merge with the dust she stands on and her outline breaks against the
    works; on her sheet the whites clip and her arms hang in the glide. The pack on its cradle does not read as a
    jet pack at a glance.
  - **The night.** The sky is still a mid lavender, brighter than most of the land; the far rim ends in a level
    line like a sea; the works are dark navy with no worn metal showing.
  Its judgement of the pilot in the roost was of a capture taken before her light stood on both sides of her.
- **The dark moon is drawn, not seen.** It is three discs of the sky. It is to be the moon's own world seen in this
  sky (`moonView` in [../../moon/frame.puck](../../moon/frame.puck)).
- **Light does not fall in shafts.** The air takes no shadow, so the window's light lies on the floor and is not
  seen crossing the hall.
- **The pack leaves its cradle when anyone takes it,** for every player at once.
- **Nothing on screen says what the context button does** at the dial or the cradle.
- **Depth layers as other worlds.** Each layer of scenery is to be a module in its own frame, so that one can later be
  another world seen from here (the moon the dark moon's disc stands for). Today each layer is a frame of this world
  that its pieces are placed under.
- **A seat under no character cannot be told from one under a character** by a rule, so the one write its earning
  attempts is refused and counted (`world.rule.failures`).
- **The frame bar is read on one device and one topology.** The route `zone` runs the body through every room
  (`world.benchmark run zone`). On the Steam Machine at 1920×1080 on Vulkan, in process, it holds 60 with the
  device's own quality table ([../../standard/quality.puck](../../standard/quality.puck)); the lighting was still owed
  work through the run, so the reading is a partial one, and the pose cuts between chapters each cost a long frame.
  The other devices, Direct3D 12 and a remote authority are not read.
