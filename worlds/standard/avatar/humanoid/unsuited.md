# The unsuited form

[unsuited.puck](unsuited.puck) is the humanoid outside any power suit: the 1.68 m figure of the
[concept pack](../../../../docs/game/art/moth-concept-pack/README.md)'s
[off-suit turnaround](../../../../docs/game/art/moth-concept-pack/04-offsuit-turnaround.png) (sheet 04), a grounded,
athletic working woman, never sexualized. The form wears a charcoal work undersuit with full sleeves and a high collar,
straight-cut work trousers, soft knee and elbow pads, a contact harness with an ochre plate between the shoulder blades,
small lavender shoulder patches, a belt with an ochre buckle and flat ankle boots. The hands are bare, four fingers and
a thumb each, so they hold the 75 × 133 mm handheld of
[sheet 06](../../../../docs/game/art/moth-concept-pack/06-handheld-scale.png) at true scale. Sheet 04 draws gloves;
whether the form wears them is an open look call for the owner, with no ruling recorded.

The head is the humanoid's ([the head](../README.md#the-head)) at `unsuitedHeadScale`, a little smaller than a suit's
`wearerHeadScale` and about 0.26 m from crown to chin, placed at `unsuitedHeadAt` so the eyes sit 1.527 m up: a power
suit's eye line less its 0.208 m footbed. The blink frame and the mouth and lid paints are placed at that head the same
way. A thick braid roots under the lock beside the right cheek as one smooth tapering root, then plaits as three twisted
strands over the right collarbone to an ochre tie and a short tassel.

The menu rides a slim worn screen on each bare forearm (`unsuitedWristMount` and `unsuitedScreenShape`, glass in
palette slots 27 and 28), raised to read as the suits' screens are.

## Dress it

The clothes and trim are named colours of the creation (`unsuitedOutfitColours`), so an attachment can recolour them:
`cloth` (the undersuit, sleeves and trousers), `clothDeep` (the knee pads' straps), `webbing` (the harness), `lavender`
(the shoulder patches and the worn screens' covers), `brass` (the buckles, the harness plate and the braid tie),
`padding` (the pads), `boots`, `soles`, `belt` and `collar` (the collar and the cuffs). The skin, hair and eyes are the
appearance's named colours ([appearance](../README.md#appearance)), so the same attachment mechanism recolours them. The
handheld's colours stay literal. The
[attachment guide](../../../../docs/rendering/sdf/handbook/authoring-scenes.md#attachments-compose-a-creation-at-runtime)
says how an attachment is written.

## Wear it

`humanoidCreations` ([humanoid.puck](humanoid.puck)) writes the form's creation with `humanoidUnsuitedCreation`, in the
character's appearance, its feet probing above the form's own step height. The player module wears it through the
character's unsuited form while the body's `suit` register is 0. The default character's is `defaultUnsuitedForm`
([contract.puck](../default/contract.puck), whose header lists what each form grants): the `unsuited` kit and the
`default-unsuited` look on a capsule 0.25 m in radius and 1.68 m tall. It has no flight mode: the `fly` rule switches
flight mode on only in a suit that grants the jetpack, and the `suit-off-flight` rule ends flight mode a body wore when
it came out of one.

The `suit` channel's press steps a standing body to its next form, the unsuited form after the last suit. No key binds
it in the debug world set; from the console:

```text
body.press suit 1 0.2 0
body.state 0
```

The register is the body's own, so a saved world keeps it and a crossing carries it. A body keeps its other forms
resident while it wears one, so a change composes and bakes nothing. The humanoid lab binds the press to the pad and to
`humanoid.suit` ([the lab](../../../debug/labs/README.md#humanoid)).

## Hold the handheld

While the body's `holdingHandheld` cell holds 1, the `hold` driver brings the upper arms forward and in, bends the
elbows and tips the head down, and the look's `hold` frame seats the handheld in the hands with its screen tilted
30 degrees toward the eyes: its lower half between the palms, the fingers behind it and the thumbs on its face. At rest
the handheld sits hidden inside the chest.

The handheld is the Humble Gaming Brick, 75 × 133 × 27.5 mm: a faithful simplified copy, since a look wears one
creation. Its shell and battery bay are the device's atomic-orange acrylic glass, so its pale green board, processor,
cartridge and two blue cells read through the orange; the dark lens, the picture's box (`brickPicture`, the device's
44 by 39.6 mm glass), the d-pad on the face's left as the holder looks at it, the smoked A and B, select, start and the
red power light sit on its face. A frame poses each shape it names and not the shapes riding it, so the hold frame poses
every part of the brick with the shell.

What sets the cell is the world's. In the prior-art debug world, engaging the real brick set it through
[devices.puck](../../../../experimental/debug-world/devices.puck)'s `brick-pick-up` rule, and the device's screen `carry`
put its live picture on `brickPicture` in the hands
([prior-art devices guide](../../../../experimental/debug-world/devices.md)). Setting the cell by hand holds the brick
the same way:

```text
world.state.cell.set holdingHandheld 0 1
```

The look's first holding pose wins, so the eyes do not blink while the handheld is held.

## How it moves

The form rides the drivers, followers and foot effectors every form shares
([how the forms move](../README.md#how-the-forms-move)) at its own joints: hips at 0.86 m, knees at 0.475 m, ankles at
0.085 m, shoulders at 1.355 m and elbows at 1.068 m. Its stride reads its own `unsuited-stride` curve, the power suit's
rate scaled by the suit's 1.03 m hip over this 0.85 m one (unsuited.puck's `unsuitedStridePaces` comment gives the step
rates). `humanoidUnsuitedCreation`'s `moves` carries what differs by form: the seconds its mantle and turn layers play
over and the tallest riser its feet probe above.

The pelvis carries the form; the torso, collar and head undo part of its turn, the thighs stride in the plane of
travel, and each boot is a foot effector's tip with its origin on the sole's top, so the effector's standoff is
0.025 m. In the air the legs tuck and the arms open; landing, the form crouches and springs back. Swings compose in list
order, then the parent's delta, which is how the hold pose was solved.

Holding a face it cannot stand on (the `HoldingUnwalkable` fact: a wall slide or the climb) plays the `cling` pose, a
replacing layer that takes the arms, legs, chest and head from every driver before it. The form faces the wall: the left
hand reaches high on it and the right lower, each forearm up the face with its palm to it, the chest leans a little back
from it on the arms, the left knee is higher than the right and each boot stands flat against the face, and the head
looks up and turns a little toward its right. Unlike a suit, the form has no climbing cycle or swim stroke of its own:
it keeps the cling pose as the body moves up a face.

## Geometry

The torso is one smoothly blended group (torso, waist, chest and trapezius) riding the torso shape; two hip masses ride
and blend into the pelvis so the hips flow into the trouser legs. Limbs are tapered sweeps. The front harness straps are
thin boxes; the shoulder and back straps, the knee-pad straps, the strap buckles and the shoulder patches are paint. A
paint sits in its parent shape's own frame. The outfit's charcoals are authored darker than the sheet reads, since the
studio's light lifts them as it lifts the suit's lavender. Which parts share a bake group, and why the small ones bake
alone, is unsuited.puck's comment above `upperArmGroup`.

[unsuited.puck](unsuited.puck) is a library: it emits nothing until a world expands `humanoidUnsuitedCreation`, and its
rig reads the rows of `humanoidRig()`, so check it through a world that seats a character, such as the humanoid lab,
never alone. What the form bakes:

```powershell
dotnet src/Puck.Cli/bin/Release/net11.0/Puck.Cli.dll creation stats --world worlds/debug/labs/humanoid.puck --prototype default-unsuited
```
