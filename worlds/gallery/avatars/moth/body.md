# The Moth out of her suit

[body.puck](body.puck) is the woman inside the Moth's suit: the
1.68 m pilot of the [concept pack](../../../../docs/game/art/moth-concept-pack/README.md)'s
off-suit turnaround (sheet 04), a grounded, athletic working woman, never
sexualized. She wears a charcoal work undersuit with full sleeves and a high
collar, straight-cut work trousers, soft knee and elbow pads, a contact harness
with an ochre plate between her shoulder blades, small lavender shoulder
patches, a belt with an ochre buckle and flat ankle boots. Her hands are bare,
four fingers and a thumb each, so she can hold the 75 × 133 mm handheld of
sheet 06 at true scale. Sheet 04 draws gloves; whether she wears them is the
owner's open look call (no ruling is recorded), taken in the Moth's pair
session.

Her head is the suited Moth's own: the [`head.puck`](head.puck) library's
`mothHead` template at `pilotHeadScale` (body.puck; a little smaller than the
suit's `mothSuitHeadScale` in [suits.puck](suits.puck), about 0.26 m crown to
chin), placed at `pilotHeadAt` so her eyes sit 1.527 m up, the suited eye line less sheet 05's 0.208 m
footbed. Its mouth and lid paints and its blink frame (`mothBlinkPose`) are
placed at her head the same way. A thick braid roots under the lock beside her
right cheek as one smooth tapering root, then plaits as three twisted strands
over her right collarbone to an ochre tie.

Her menu rides a slim worn screen on each bare forearm
([contract.puck](contract.puck)'s `mothBodyWristMount` and `mothBodyScreenShape`),
raised to read as the suits' screens are, and her mantle plays the suits' keyed
pull-up at her own joints.

## Dress her

Her clothes and trim are named colours of the creation, so an attachment can
recolour them: `cloth` (the undersuit, sleeves and trousers), `clothDeep` (the
knee pads' straps), `webbing` (the harness), `lavender` (the shoulder patches and
the worn screens' covers), `brass` (the buckles, plate and braid tie), `padding`
(the pads), `boots`, `soles`, `belt` and `collar` (the collar and cuffs). Her skin,
hair and eyes stay literal, and so does the handheld. The palette's last two
slots (30 and 31) are open: no shape of hers wears them, and an attachment
defines its own materials there (and in the two worn-screen glass slots, 27 and
28, when a world builds her without screens). The
[attachment guide](../../../../docs/rendering/sdf/handbook/authoring-scenes.md#attachments-compose-a-creation-at-runtime)
says how an attachment is written; Undermoon's pieces
([pieces.puck](../../../undermoon/moth/pieces.puck)) are a worked example.

## Wear her

Her avatar document ([moth.puck](moth.puck)) expands her creation with `pilotBody`,
and the player module
wears it through her contract ([contract.puck](contract.puck)). A body whose `suit` register is 0 runs the
`pilot` kit (a walker at the suit's 5 m/s, running at 10 with the run channel
held, with one grounded jump of 3.7 m/s, which lifts her feet 0.56 m where the
suit clears 1.1 m, and no flight mode, so fly does nothing for her and the
`suit-off-flight` rule keeps flight mode off; its capsule 0.25 m in
radius and 1.68 m tall) and wears the `moth-pilot` look. In the debug world, T,
or South while the right trigger is held (K while X is held; the bar's Debug
page, `SU`), flips the register while she stands, as does the play wheel's Suit
sector; from the console:

```text
body.press suit 1 0.2 0
body.state 0
```

The register is her own, so she walks through a painting into the garden or
the night field and back in the form she left in. The first time she is worn
in a run, her meshes bake for a moment; every later toggle swaps forms on the
next frame. `world.reload` resets the register to 1.

## Inspect her

The prior-art avatar studio ([debug.md](../../../../experimental/debug-world/debug.md#avatar-studio)) framed her like sheet 04:

```text
body.stop 0
body.pose 48 0.33 -48 0 0 0 0
body.press suit 1 0.2 0
view.override camera orbit 48 1.17 -48 6.2 180 0 19
```

Yaw 180 is her front, 90 her right side, 0 her back and 140 the three-quarter
front. `view.override camera orbit 48 1.36 -48 7.8 <yaw> 0 19` frames both
forms at the same scale, as sheet 05 compares them. Walk and run across a side
view with `view.override camera orbit 48 1.0 -47.5 8 90 0 26`,
`body.pose 48 0.33 -45.6 0 0 0 0` and `body.press forward 0.6 2` (a walk) or
`body.press run 1 1` with `body.press forward 1 1` (a run).

## Hold the handheld

While her body's `pilotHold` cell holds 1, the `hold` driver brings her upper
arms forward and in, bends her elbows and tips her head down, and the look's
`hold` frame seats the handheld in her hands with its screen tilted 30 degrees
toward her eyes: its lower half between her palms, her fingers behind it and
her thumbs on its face. At rest the handheld sits hidden inside her chest.

The handheld is Wonderland's Humble Gaming Brick ([prior-art devices guide](../../../../experimental/debug-world/devices.md)),
75 × 133 × 27.5 mm: a faithful simplified copy, since a look wears one creation.
Its shell and battery bay are the device's atomic-orange acrylic glass, so its
pale green board, processor, cartridge and two blue cells read through the
orange; the dark lens, the picture's box (`brickPicture`, the device's 44 by
39.6 mm glass), the d-pad on the face's left as she looks at it, the smoked A and
B, select, start and the red power light sit on its face. A frame poses each
shape it names and not the shapes riding it, so the hold frame poses every part
of the brick with the shell.

She picks the real brick up to play it. Out of the suit and at her full size,
engaging it (E or the pad's RB beside it) sets her `pilotHold` cell through
`devices.puck`'s `brick-pick-up` rule, which reads the engagement as
`engaged(each, 0)`. The brick's placement then shows nothing on its rest, and
screen 0's `carry` puts the device's live picture on `brickPicture` in her
hands. The engagement starts on a view of her holding it (the `brick-hold`
camera, which the carry names), and the Frame control (`L`, or the pad's East with the left trigger held) goes
to the picture alone and back ([prior-art devices guide](../../../../experimental/debug-world/devices.md)). Leaving puts it back on
its rest and lowers her arms. In the suit, or at a quarter her size, she plays it where it
stands. Setting the cell by hand holds the brick the same way, its live picture
included:

```text
world.state.cell.set pilotHold 0 1
view.override camera orbit 48 1.45 -48 3.2 160 -6 30
```

The look's first holding frame wins, so she does not blink while she holds it.

## How she moves

She rides the suited Moth's drivers, followers and foot effectors
([moth.md](moth.md#geometry-and-motion)) at her own joints: hips at 0.86 m,
knees at 0.475 m, ankles at 0.085 m, shoulders at 1.355 m and elbows at
1.068 m. Her stride reads her own `pilot-stride` curve (the standard rig's
`strideCurve`), π(1.5 + 0.6v)/v radians per metre: 1.8 steps a second at
0.5 m/s rising to 4.5 at 5 m/s and 6 at 7.5, the power suit's rate scaled by its
1.03 m hip over her 0.85 m one. The curve and the rest of the rows her rig reads
(the gait weights `gait-swing` and `gait-run`, the mantle and turn-around curves,
the dynamics rows, the blink) live in [pilot-rig.puck](pilot-rig.puck), which the
suits ride too, so each has one home; a world expands `pilotRig()` beside
`pilotBody(...)`. The `pilotBody` arguments carry what differs by world: the
seconds her mantle and turn layers play over, the tallest riser her feet probe
above, and optionally a wall jump's timer seconds, `glide: true` and
`wornScreens: false`. A creation cannot read a body register its world does not
declare, so her wall-jump kick and her glide pose exist only where the world's
form declares `wallJumping` and `gliding`. The
pelvis carries the body; the torso, collar and head undo part of its turn, the
thighs stride in the plane of travel, and each boot is a foot effector's tip
with its origin on the sole's top, so the effector's standoff is 0.025 m. In
the air her legs tuck and her arms open; landing, she crouches and springs
back. Swings compose in list order, then the parent's delta, which is how the
hold pose was solved.

Holding a face she cannot stand on (the `HoldingUnwalkable` fact: a wall slide
or the climb) plays the `cling` pose, a replacing layer that takes her arms,
legs, chest and head from every driver before it. She faces the wall, as a
body does in both: her left hand reaches high on it and her right lower, each
forearm up the face with its palm to it, her chest leans a little back from it
on her arms, her left knee is higher than her right and each boot stands flat
against the face, and her head looks up and turns a little toward her right.
The climb has no hand-over-hand cycle of its own: she keeps this pose as the
body moves up.

## Geometry

The torso is one smoothly blended group (chest, waist, chest front and
trapezius) riding the torso shape; two hip masses ride and blend into the
pelvis so her hips flow into her trouser legs. Limbs are tapered sweeps. The
front harness straps are thin boxes; the shoulder and back straps, the knee-pad
straps, the strap buckles, the shoulder patches and the handheld's picture are
paint. A paint sits in its parent shape's own frame. The palette's
charcoals are authored darker than the sheet reads, since the studio's light
lifts them as it lifts the suit's lavender. She stamps 128 of her own 367
shapes:

```powershell
dotnet <cli>/Puck.Cli.dll creation stats --world worlds/debug/debug.puck --prototype moth-pilot
```

`body.puck` is a library: it emits nothing until a world expands `pilotBody`, and
her rig reads the rows of `pilotRig()`, so validate her through a world that
expands both ([moth.puck](moth.puck), or Undermoon's
[sheet](../../../undermoon/moth/sheet.puck)), never alone.
