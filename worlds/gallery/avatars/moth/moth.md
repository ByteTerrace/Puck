# Moth flight studio

[moth.puck](moth.puck) contains a playable SDF character with directly authored
dimensions and rig. The [Moth concept pack](../../../../docs/game/art/moth-concept-pack/README.md)
holds the current visual target and wearer-fit study.

The playable model currently has a flat chest slab and stacked shoulder
plates. Use the [canonical armor turnarounds](../../../../docs/game/art/moth-concept-pack/README.md#canonical-armor)
for the modular suits and the [jetpack turnaround](../../../../docs/game/art/moth-concept-pack/suit-lineup.png)
for the two swept pods.

## Open the studio

Run from the repository root:

```powershell
dotnet run --project src/Puck.World -c Release -- --world worlds/debug/labs/moth.puck --state-dir artifacts/moth-demo/state --exit-after-seconds 0
```

With an existing Release build:

```powershell
dotnet src/Puck.World/bin/Release/net11.0/Puck.World.dll --world worlds/debug/labs/moth.puck --state-dir artifacts/moth-demo/state --exit-after-seconds 0
```

The initial view is the seat's chase camera; 1 switches to the native model's
three-quarter inspection. Inspection layouts switch immediately so a close-up
does not render overlapping camera transitions.

## Controls

While a mouse drag orbits or steers the camera the cursor hides and stays in
the window, so the drag keeps turning however far the mouse travels, Remote
Desktop included; releasing the button shows the cursor again where the drag
began.

The standard's controls are a minimal base
([the decision](../../../../docs/decisions/input-channels.md#the-standards-controls-are-a-minimal-base)): the
keyboard binds the console key, WASD, Left Shift and Space and nothing else, and
every controller page held on a trigger is defined and empty, blank for the
binds the owner fills in. Everything else the Moth does is reached through the
console: `body.press <channel>` presses any channel, and each command is a verb.

| Keyboard and mouse | Gamepad | Action |
|---|---|---|
| W / S | Left stick, d-pad up / down | Move forward / backward |
| A / D | Left stick, d-pad left / right | Strafe |
| Left mouse drag | | Orbit the gameplay camera |
| Right mouse drag | Right stick | Steer: orbit the camera, the body turning to face where it looks |
| Left and right mouse buttons held | | Walk forward while the right button steers |
| Left Shift (hold) | | Run: 10 m/s where she walks at 5, and 10 where she flies at 5 |
| | Left stick press | Switch running on or off |
| | West | Dash along movement, or facing while idle: a 0.2 s burst with a 0.8 s cooldown, torso lean and back-thruster flare |
| Mouse wheel | | Zoom the camera boom between the standard's authored limits; while the play wheel is open its hold page binds scrolling to the ring instead |
| Middle mouse button | | Reset camera angles and boom distance to the authored rig |
| | North | Switch flight mode on or off |
| Space | South | Jump, twice before landing; in flight mode, rise |
| | Right stick press (hold) | Fly: switch flight mode on if it is off and climb; letting go hovers |
| | East | In flight mode, descend and land |
| | RB | Context button: engage the device in reach, and leave it again ([prior-art devices guide](../../../../experimental/debug-world/devices.md#engaging-a-device)) |
| | Start | Start on an engaged device; opens the menu otherwise |
| | Back | Select on an engaged device; the Moth ignores it |
| | LB (hold) | Open the play wheel |
| Backtick | | Show or hide the console |

Out of flight mode, letting go of Space while still rising cuts the jump short.
In flight mode, releasing Space holds altitude. Fly is rise pressed without
jump, which the `fly` rule reads as switching flight mode on, so Space and
South, which press both, stay a jump; `body.press rise` from the console flies
too. The run toggle latches the run channel on the input side: the simulation
reads it as held, and a second press lets go.

The prior-art debug world, the garden and the night field drew these controls on screen
from [`controls.puck`](../../../../experimental/debug-world/controls.puck): the standard controller bar along the
bottom edge (the d-pad diamond with LB and the left stick's press, the face
diamond with RB and the right stick's press, each plate showing its action) and
the play wheel. The bar's View and Debug pages (held on the left and right
triggers) and the bard's instrument page (both triggers) are defined and empty.

The play wheel is one ring: Console, Build, Stop (`body.stop`) and Respawn (back
to the stage). Hold LB and aim the right stick, then release over a sector. Up or
Down on the d-pad or the mouse wheel steps the ring while it is open. Releasing at
the hub cancels. The bar's layout is chosen through `run controls.bar` and
`run controls.bar.compact` ([standard controls](../../../standard/README.md)). The
bar fades after six seconds without input, and the bar and the cursor step aside
while the seat's view frames an engaged screen (the held view of a carried screen
keeps the bar); the bar also steps aside while a wheel is open.

## Edit the native character live

The `moth` creation's `document.shapes`, `palette`, `drivers`, `frames` and
`volumes` are the authoring surface. Shape positions and pivots use a common
rest frame: +Y up, +Z forward, with the sole near Y=0 and the hood crown near
Y=2.06. Parent names carry animation deltas, so child
positions are authored in the common frame rather than relative to a parent.

For a small live change:

```text
world.row creations moth document.shapes[name=shoulder-left]
world.row.set creations moth document.palette[1].roughness 0.34
world.wait 4
world.screenshot artifacts/moth-demo/paint.png
```

Wait for the capture completion message, not just `world.screenshot: pending`.
Two mutations to the same creation row in one tick window collide. Put
`world.wait` between edits, or submit the edited whole row once with
`world.row.set creations <json>`. Read the whole row with
`world.row creations moth`; its echoed JSON is suitable for that command.

For larger edits, edit the canonical `.puck` source and issue `world.reload`. This replaces
the authored geometry, materials and rig without restarting the GPU host. It
also clears the live mutation journal, so preserve live edits before reloading.
The document remains the editable source; no model-generation script is needed
at runtime.

Live look-only edits currently retain the registration's previous lane
expressions. When changing `looks.rows[].motion.lanes`, also change and reload
the creation document, or restart the studio, so the registration is recreated.

For a different close-up, edit the `three-quarter` camera's
`rig.operations`. If copying another camera's whole
row, keep the row name `three-quarter` and give its rig a unique name; duplicate
camera-program names are refused. Reload the world to restore the saved view.
Standalone `face`, `face-side`, `head`, `rear`, `back-close`, `shoulder`, `knee`, `boots`,
`boots-side` and `boots-rear` layouts remain available through `view.override`.
`view.isolate moth thigh-left thigh-right` renders only the legs, both thighs and
everything parented beneath them, still posed and animated by the hidden body;
`view.isolate off` restores the whole Moth.

## Geometry and motion

The power suits (the standard's [equipment kit](../../../standard/equipment/README.md), worn by
[suits.puck](suits.puck)) use superellipsoids for smooth volumes,
convex extrusions for armor plates and quadratic sweeps for digits, the braid's
three twisted strands and facial lines. Plates that flare or arch are prisms
whose outlines carry the shape (a greave is its front outline clipped by its side
outline; a shoulder plate is its arched side outline extruded across the
shoulder), never a flare or shear warp, whose scope asks the bake for cells a
thirty-second of the plate's thickness. Every shape that rides one bone without
a joint of its own joins that bone's bake group, so a limb bakes as one mesh.
Detail that is colour rather than form is paint (`palette[].paints`), drawn crisp
at the pixel and absent from the bake: the hood's ivory trim, the ear mounts'
covers and rings, the chest slab's lavender centre, the shoulder plates' ivory
bands, the gauntlets' lavender inner halves, the greaves' ivory arch bands and
side panels with their seams, the vent slot pairs on the gauntlets and greaves,
the pods' ivory bands, seams and vents, the ankle hubs' bezels and lenses, the
heel jets' steel rings, the boot seams, the mouth, and the upper lids and lashes
where their tubes cross the eye whites. Each band that hugs a cut is the
cutter's own pose written through the standard rig's `poseIn`, so the two never
drift apart. The near-ellipsoidal forms use exponent 2.1, a slightly fuller form
than the ellipsoid (exponent 2).

The scout suit is the same family cut lighter: one shoulder plate a side,
greaves, gauntlets, boots and toe caps a seventh slimmer, a smaller chest slab, a
bone dorsal plate down her back where the mech suit's pods hang, and plain heels
with no jet hardware.

The palette is the concept pack's: lavender plates authored `#744080`, which
the studio's lighting renders at the owner's dusty `#B186B6`, and warm ivory
plates authored `#F2C49A`. The colour-conversion path and the studio's light
brighten and cool both, so judge a palette change from a capture, sampled
against the sheet, never from the hex alone. The plates carry no wear: every
plate's weathering floor is `plateWear`, 0, and lane 0 is constant.

Her head is the [`head.puck`](head.puck) library's `mothHead` template. In a
power suit [suit-wearer.puck](suit-wearer.puck) places it at `mothSuitHeadAt` and scales it by
`mothSuitHeadScale`; the off-suit pilot ([body.md](body.md)) places it at
`pilotHeadAt` and scales it by `pilotHeadScale` (body.puck), a little smaller.
Either scales the head about the face's front at eye level. The template scales
every position, extent, curve, sweep radius and blend radius, and takes the
creation's palette slots. The mouth and lid paints and the blink frame
(`mothBlinkFrame`) live in the creation and scale by the same head scale. Her
power suits wear the head through the standard's wearer contract (the head is
a template the suit calls by name, `mothSuitHead`). Her face sits forward at the hood's rim, in the key light, with the
skin's wrap and warm fill raised so it reads lit inside the hood. The face is
the character's charm, after sheet 03: a small soft nose (a gentle bridge, a
rounded tip with two wings and the nostrils, all in the face's group, each
refining only its own box toward its own detail), almond eyes
in softly rounded sockets, swept brows and a painted smile. Her black hair is a
scalp cut to a soft hairline and four tapering locks smoothly joined to it: a
thick fringe swept from the parting on her left across her forehead to her right
temple, a shorter one back to her left temple, and a lock down each side of her
face. The fringe locks root inside the scalp, so nothing stands up from her
crown on either form. The hood's charcoal interior is its own cut (the cutter's
material), rounded where it meets the face opening, which is itself a rounded
cut, so the rim and the interior bake clean; the ochre collar stands forward
round her neck. The braid roots under her right side lock as one smooth
tapering sweep that becomes the plait below her jaw and leaves through the
hood's front opening.

The torso carries one flat chamfered slab (`chestSlab`), ivory round a painted
lavender hexagon, above the segmented charcoal waist and the ochre belt; the
ochre collar stands above it at the neck. A lavender plate (`pelvicShield`)
narrows below the belt. The slab inherits the torso's breathing and lean; the
belt and pelvic plate inherit the pelvis.

Each shoulder is a stack of two thick slabs on a charcoal superellipsoid pivot,
all riding the upper arm: flat-faced, round-edged superellipsoids (exponent 4)
that a quadratic `shear` curves down over the shoulder at front and back, the
upper slab lavender with an ivory band, the lower one, larger and further out,
ivory above a lavender skirt. The upper slab's inner edge stays outboard of the
hood through the gait and the flight splay. Each hip carries a large charcoal
disc on the hip axis over an ivory guard, both riding the thigh; the thighs are
bare charcoal.

The arm is a short upper arm, an elbow at 1.22 m and a long forearm, as on the
sheets: the charcoal elbow joint shows between the shoulder stack and the
gauntlet, a squared block from below the hinge to the wrist, faced square to the
body rather than the forearm's twist. The gloved hands are a third larger than
the first Moth's, scaled about the wrist.

The pistons need no driver of their own. Each is a satin steel cylinder on the
upper bone and a steel capsule rod on the lower bone, each aimed at the hinge,
so at any bend they meet inside the joint ball and nothing stretches. The
elbow's cylinder runs from under the shoulder stack and its rod from a lug on
the gauntlet's top, inside the bend; the knee's converge behind the knee from
lugs on the thigh and the greave's top.

The greaves flare straight from a narrow top under the knee to a wide foot,
under an ivory knee guard that rides the thigh and stands proud of the greave's
lavender front. The boots are their own lavender blocks through the greave's
arches, each arch framed by a painted ivory band: broad lavender insteps and toe
caps on thick charcoal soles, and split heel pads. Each recessed heel jet points 55 degrees below rearward horizontal in the
boot's rest frame; its lens and exhaust share that axis. The cyan lens and pale
core stay softly lit at rest. An axial clearance cut passes through the cream
instep and rubber ankle behind the nozzle; the raised rear arch clears the barrel.
The two lavender heel guards have softened concave cutouts. The existing airborne
driver splays the outer guards 16 degrees and the inner guards 6 degrees, leaving
space between the boots, and folds the centre tread 60 degrees forward,
sliding it toward the toe, before the second-jump burst. They close again on
landing. Nozzle, ankle and cutouts follow the boot so the passage stays aligned
as it articulates. The [prior-art debug studio](../../../../experimental/debug-world/debug.md#avatar-studio) provided front,
side, low rear and quarter views on a neutral platform, including `studio-jets`
for the nozzle clearance study.

The rig swings the thighs, shins, feet, arms and forearms during walking.
Two surface effectors plant the feet in alternating stride phases. Their target
is the boot origin, held 0.1875 units above the floor, with sole alignment to the
contact normal and replanted steps when the resting stance drifts. The torso has
a small breathing motion.

In flight mode she flies as sheet 10 shows. The airborne `air` driver tucks the
hips and knees for a jump, which flight mode would otherwise hold in a hover, so
the `flight` swings (`airPose`) undo that tuck at zero vertical speed and leave
the legs hanging straight with a slight bend. Moving in flight pitches the whole
body 0.6 rad forward about her middle (the pelvis's `cruise` swing), so the legs
trail; the head looks back up 0.4 rad, and turning banks the torso. The `cruise`
swings use a constant wave: the pitch is a pose, the same at any speed, that the
gate eases in and out. The blink frame hides the open-eye pieces and seats
closed lids in their place, using the existing scheduled `blink` state.

The `flight` and `wings` drivers read `airPose` and `airWings`. Existing server
rules and damped state responses provide takeoff and landing transitions. Each
pod deploys approximately six degrees outward and four degrees aft. No extra
fan blades deploy. Four bounded `flow` volumes supply animated translucent
exhaust: two back pods use lane 1 and two heels use lane 3. Each pod's plume
leaves its nozzle 55 degrees back from straight down and narrows to two and a
half times its mouth, so in a straight-legged hover it passes behind the
greaves rather than over the upper shins, as sheet 10 draws it. The pods' lens emission
uses flight-mode lane 2; the boot pilot lights are independent of that lane.
Lane expressions use keyed state syntax, unlike the
drivers' `state.airPose.$body` binding. Collision and movement controls remain
the world kit's responsibility.

Travel direction turns the gait, and the damped landing driver adds joint bend
and pelvis displacement as the body settles after impact.

The mantle is keyed over the move's progress. The move rises straight up beside
the face before it carries her in over the top. Her rig's `mantle` driver (the
standard rig's `moveLayer`) reads the share of her `mantling` timer gone and
plays it as one turn of the mantle curves in [pilot-rig.puck](pilot-rig.puck), the rows
her unsuited body and her suits share (the gait, mantle and turn-around curves, the followers of her pace, turn, lean
and vertical speed, and the blink; a world expands `pilotRig()` once), taking her
hips, chest, head, arms and legs from every other layer while it runs. The
client runs the timer down between simulation ticks, so the move plays smoothly
at any tick and frame rate. Her turn-around plays the same way, an additive
`turn` layer over her `turning` timer. Her arms snap up for the catch as her chest arches and
her head looks up at the lip. Her palms then plant on the top: a `mantle-hand`
effector per arm (the standard rig's `ledgeHand`) probes forward and down for it,
latches the spot and holds the hand there, weighted by the `mantle-plant` curve.
Her hips drop toward her tucked feet, which ride the move's path, so her
shoulders come low over the lip; her arms push while her chest drives over her
hands and her knees tuck up under her, and her hands let go once her chest is over
them. Then her left leg reaches over the top and her right pushes off, back in her
run's pose as she lands.

## The bell suit

The suits are built from equipment items, not drawn whole. The power suit is the standard's
([equipment kit](../../../standard/equipment/README.md)): `powerSuit(id, set, colourway, wearer)` in
[power-suit.puck](../../../standard/equipment/power-suit/power-suit.puck) joins an equipment set, one item for each
equipment slot, over the chassis ([chassis.puck](../../../standard/equipment/power-suit/chassis.puck): the bone
pivots, swings, drivers, effectors and the 32-slot palette; [chassis-shapes.puck](../../../standard/equipment/power-suit/chassis-shapes.puck):
the bones, the hood, the knee guards, the greaves with their ankle collars and boots, the back plates, the belt and
the gauntlet). An item adds only what makes it that item, and gives the palette its paints through
`suitNoPaints with { ... }`. [suit-wearer.puck](suit-wearer.puck) is her as a suit's wearer (her head, blink frame and
skin, hair and eye surfaces), which another world's suits may wear too, and [suits.puck](suits.puck) is what the
gallery adds: her `mothWearer` (that wearer with the kinds her worn screen lists and the moves her rig plays) and her
three suits. `moth` is the
swept-wing set (`sweptVisor`, `tieredPauldrons`, `heelThrusters`, `sweptWings`: the swept moth-wing pods) in the
lavender and ivory colourway, and `moth-scout` is that set in the bone and teal colourway with no back item.

The bell suit (`moth-bell`, suit register 3) is the bell set, [the bell suit](../../../../docs/game/art/moth-concept-pack/suit-b.png),
in `roundHelmet`, `steppedPlates`, `roundNozzles` and `bell`: a round lavender helmet with a lavender cup on each ivory ear mount and
ivory cheek guards carrying cyan diamonds; a broad ivory chest plate over a lavender band and three ivory waist plates
stepping down it; a lavender dome over a rounded ivory rim on each shoulder with a cyan light under it; lavender
gauntlets under an ivory outer panel; lavender plates over the thighs with an ivory plate and a cyan light above each
knee; and round chrome heel nozzles facing straight back in rounded lavender heel blocks. In place of the pods it carries
one bell jetpack: a lavender egg slung from a charcoal yoke of straps, a bulging ivory collar over a steel bell nozzle
with a cyan glow, and three steel fins in a cyan-lit vent on each side. The pack is set back from the back plates and the
thigh plates are kept shallow, so that the trailing thigh and the swinging hands clear its collar; judge it in a run seen
from the side. Its cyan lights are the accent slot, which a suit that
asks for `lights` makes a constant glow.

## Armour pieces

Every plate of both suits is a piece (`piece { layer, lane, at }` on a shape): it owns a transform slot, follows its bone
exactly, and the shapes parented to it, its cuts and trims included, ride the same slot, so a cutter is never on a slot
of its own and a plate meshes once. A form change sheds pieces by layer, layer 0 first and each later one
`pieceLayerSeconds` after it, and assembles them in the reverse order; a piece rides its parent off while its own layer is
later than the parent's and parts from it in flight otherwise. The layers (`suitDamageLane` in the standard's [chassis.puck](../../../standard/equipment/power-suit/chassis.puck)):

| Layer | Pieces |
|---|---|
| 0 | the jetpack, the pauldrons |
| 1 | the chest plate or yoke, the back plates, the gauntlets, the belt |
| 2 | the sternum shield, the waist plates, the pelvic plates, the thigh plates, the knee guards, the ankle collars, the helmet's brow and cheek guards |
| 3 | the hood, and a plate that rides another piece (the ivory plate on a thigh plate, the thigh vents) |

The body lane `armourDamage` (the suits' look lane 0, `moth.damage <0 to 5>`) takes single pieces off by their step and
puts them back when it falls: 1 the waist plates and belt, 2 the pauldrons and the sternum shield, 3 the chest and back
plates, the gauntlets, the pelvic plates and the ankle collars, 4 the pack, the thigh and knee plates and the brow and
cheek guards, 5 the hood. Her bones, limbs and face are never pieces, so no limb goes with them, and the hood is a piece
riding a small head bone (`helmet`), so it leaves and her head stays. Every piece is one more slot and bake group, so a
part marks only what really separates. `moth.suit` steps her through the mech, scout and bell suits and her own body. A
live edit to a suit she is wearing does not show until she changes form (the held form keeps its meshes), so edit with
another form worn and swap back.

## Verify edits

Check document admission, the bake groups and instructions, and what one Moth
bakes at 4 m:

```powershell
dotnet src/Puck.Cli/bin/Release/net11.0/Puck.Cli.dll creation stats --world worlds/debug/labs/moth.puck --prototype moth
dotnet src/Puck.Cli/bin/Release/net11.0/Puck.Cli.dll mesh audit --world worlds/debug/labs/moth.puck --prototype moth --cpu --eye 16,1.2,-4
```

Then compare the live suit with the turnaround at the sheet's framing, standing
at the stage spawn: `view.override camera orbit 0 1.03 0 7.5 <yaw> 0 19`, yaw
180 front, 90 right side, 0 back and 140 three-quarter. Sheet 10's rear
three-quarter is `view.override camera orbit 0 <her height + 1> 0 7 35 -4 22`
after `body.press flight 1 0.1` and `body.press rise 1 0.7`. Exercise the airborne pose
and landing through the declared jump channel:

```text
body.stop
body.pose 0 0 0 0 0 0
view.override layout flight-stage
body.press jump 1 0.4
world.wait 15
body.where
world.wait 90
body.where
body.stop
view.override layout play
```

The first readback should report `airborne`; the final readback should report
`grounded`. Capture the rear while airborne to inspect exhaust clearance and
pod deployment. Keep cameras matched when comparing against a concept sheet,
and distinguish a pose difference from a geometry difference.
