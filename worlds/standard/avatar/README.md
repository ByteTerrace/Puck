# Avatar

The avatar kit is the standard's humanoid: one head, one unsuited form, the rig rows every form reads, and the wearer a
power suit takes, all built from one record that says what a character is. `default/` is the standard's default
character, which the gallery and the labs seat. The kit imports nothing from a world, so any world can seat a character
built on it; the power suits it wears are the [equipment kit](../equipment/README.md)'s.

The [concept pack](../../../docs/game/art/moth-concept-pack/README.md) holds the visual target for the humanoid and its
suits. The [humanoid lab](../../debug/labs/README.md#humanoid) is where its look, motion and camera are judged and edited
live.

| Word | What it is |
|---|---|
| Character | A record naming the avatar, its appearance, its unsuited form, the power suits it owns and how its moves play (`defaultCharacter`). |
| Avatar | The person a character appears as: its appearance and the forms it can take. `humanoidAvatar` builds the one the standard player module seats. |
| Appearance | The colours of the skin, hair and eyes, by role (`humanoidAppearanceRoles`). |
| Form | One way an avatar stands in the world: its kit, look, capsule and actions (`playerForm`). |
| Unsuited form | The avatar outside any power suit ([unsuited.md](humanoid/unsuited.md)). "Body" means only the engine's simulated body. |
| Power suit | A form the avatar steps into: the equipment kit's chassis with the avatar's head in its helmet. |
| Wearer | The avatar inside a power suit: its head, blink, skin, hair and eye surfaces, appearance colours and moves (`humanoidWearer`). |

The words follow [play's vocabulary](../../../docs/decisions/play.md#the-words).

## What each file holds

| File | What it holds |
|---|---|
| [humanoid/appearance.puck](humanoid/appearance.puck) | The appearance's colour roles (`humanoidAppearanceRoles`), the standard's appearance (`defaultAppearance`) and `humanoidAppearanceColours`, which turns an appearance into a creation's named colours. |
| [humanoid/head.puck](humanoid/head.puck) | The head every form wears (`humanoidHead`), its paints, its hair and eye surfaces, and its blink frame (`humanoidBlinkFrame`). |
| [humanoid/unsuited.puck](humanoid/unsuited.puck) | The unsuited form's creation (`humanoidUnsuitedCreation`), its capsule (`unsuitedHeight`, `unsuitedRadius`), its worn screen (`unsuitedWornScreen`) and its outfit colours (`unsuitedOutfitColours`). [unsuited.md](humanoid/unsuited.md) describes it. |
| [humanoid/rig.puck](humanoid/rig.puck) | The rows every form's rig reads (`humanoidRig`): the gait, mantle and turn-around curves, the followers and the blink. |
| [humanoid/wearer.puck](humanoid/wearer.puck) | The humanoid as a power suit's wearer (`humanoidWearer`, `humanoidWearerHead`), and what a suit form takes from it: the chase camera's offsets (`humanoidSuitCamera`) and the worn screen's mount (`humanoidSuitWornScreen`). |
| [humanoid/humanoid.puck](humanoid/humanoid.puck) | `humanoidCreations(character, companions)`, which builds a character's creations, looks, rows and rules, and `humanoidAvatar(character, creations)`. Its header lists a character record's members. |
| [default/contract.puck](default/contract.puck) | The default character's forms: `defaultUnsuitedForm`, `defaultMechSuit`, `defaultScoutSuit` and `defaultBellSuit`, each with what it grants. |
| [default/character.puck](default/character.puck) | The default character (`defaultCharacter`), its creations template (`defaultCharacterCreations`) and its avatar (`defaultAvatar`). |

## A character and what it builds

A character is a record: its name, its appearance, its unsuited form, the suits it owns (each a form with the equipment
set and colourway it is built in, and optionally a form transition), the suit value it is born wearing, the colourways
its suits may be worn in at runtime, and the seconds its mantle and turn-around take.
[humanoid.puck](humanoid/humanoid.puck)'s header lists the members, and `defaultCharacter` is the worked example: the
unsuited form, the mech suit it is born in (the swept-wing set in lavender and ivory), the scout suit (that set with no
back item, in bone and teal) and the bell suit (the bell set), wearable in either of the standard's colourways.

`humanoidCreations(character, companions)` writes everything that character needs into the document of the world that
seats it, `companions` being the kinds the worn screens list (null for forms with no worn screen):

- **The rig's rows.** `humanoidRig()`, once, and the suits' own followers (`flight-pose`, `wing-deploy`, `boot-boost`)
  and curves (the standard rig's `travelCurves` and the chassis's `powerSuitCurves`).
- **The unsuited form's creation**, the prototype its form's look names, in the character's appearance.
- **One power suit for each suit**, built by the equipment kit's `powerSuit` over one wearer: `humanoidWearer` in the
  character's appearance, shaded by the `avatarStyle` row, its worn screens listing `companions`, its foot probes lifted
  over the tallest riser any suit form steps.
- **One colourway attachment for each suit and colourway**, `powerSuitColourway`, named `<suit look>-<colourway name>`
  (`default-mech-lavender`, `default-mech-bone-teal`).
- **A look for each form.** A suit's look wears its creation with the colourway choice on the `suitColourway` register
  (0 wears the colourway the suit was built in) and plays its form transition, plates shed and assembled
  (`formPieces`) unless the suit names its own; the unsuited look dissolves into motes and rebuilds (`formMotes`). The
  looks' lanes are described under [how the forms move](#how-the-forms-move).
- **The rows and rules its poses need.** `holdingHandheld`, `avatarStyle`, `armourDamage`, the `suitColourway` body
  register, and one eased cell per seat's body (the first four) for the dash's lean, the flight pose, the back item's
  deploy and the heel jets' boost, with the rules that set them (`fly`, `suit-off-flight`, `airborne-on`,
  `airborne-off`, `boot-boost-on`, `boot-boost-off`, `dash-pose-on`, `dash-pose-off`).
- **Two console verbs.** `avatar.style Plain|Cel` switches the painted slots between plain shading and the standard's
  cel look and bakes nothing, and `suit.damage <0 to 5>` takes the worn suit's armour off piece by piece
  ([armour pieces](../equipment/README.md#armour-pieces)).

It authors no kit, camera, seat, light, air or floor: the player module and the world do. `humanoidAvatar(character,
creations)` hands the player module the character's forms, the one it is born in and `creations`, a template that
expands `humanoidCreations` for the character; the module expands that template once with the menu's companion kinds.

### Add a character

1. Write its forms with `playerForm`, as [contract.puck](default/contract.puck) does. The unsuited form has the value 0,
   the humanoid's capsule (`unsuitedHeight`, `unsuitedRadius`) and `wornScreen: unsuitedWornScreen`. Each suit form has
   a value from 1 up, `camera: humanoidSuitCamera` and `wornScreen: humanoidSuitWornScreen`. Each form names its kit
   and a look of its own.
2. Write the character record, as [character.puck](default/character.puck)'s `defaultCharacter` does: a set from the
   equipment kit's `sets.puck` and a colourway for each suit, the value it is born wearing, its runtime colourways (each
   a `suitColourway` value from 1 up, a name and a colourway), and `moves`, whose `mantleSeconds` and `turnSeconds` are
   the seconds its forms' mantle and turn-around actions run for.
3. Declare a template that expands `humanoidCreations(character, companions)`, and pass it to
   `humanoidAvatar(character, <template>)`.
4. Seat it with the player module, `player(avatar: <avatar>, ...)`, as
   [the gallery's player](../../gallery/player.puck) seats `defaultAvatar`.

## Appearance

An appearance is a record with one colour for each role of `humanoidAppearanceRoles`: `skin`, `skinShade` (the warm fill
of the skin's shaded side), `lip`, `hair` (with the brows, lids and lashes), `eyeWhite`, `iris`, `pupil` and
`catchlight`. `defaultAppearance` is the standard's: warm brown skin, black hair and brown eyes. To give a character
another, write a record with every role and name it as the character's `appearance`.

Every form declares the appearance as named colours (`humanoidAppearanceColours`): the unsuited form beside its outfit's
colours, and each power suit beside its colourway's, through the wearer's `colors`. Every skin, hair and eye surface and
paint names a role (`@skin`, `@hair`) rather than a colour, so one appearance colours every form.

Because they are named colours, an attachment can redefine them at runtime. The engine composes an attachment's colours
over its base's by name (`CreationAttachments.Compose`): each colour the attachment carries replaces the base's colour of
the same name, and the validator refuses one the base does not name. An attachment prototype that `attachesTo` a form's
creation and carries only `colors: humanoidAppearanceColours(<appearance>)` therefore recolours that form's skin, hair
and eyes, and bakes nothing. A look wears an attachment through an attachment choice on a body register; the suit looks
carry one such choice, the colourway (`humanoidColourwayChoice`), and an appearance choice is written the same way. The
[attachment guide](../../../docs/rendering/sdf/handbook/authoring-scenes.md#attachments-compose-a-creation-at-runtime)
says how an attachment is written.

## How a power suit wears the humanoid

A power suit is the equipment kit's chassis with a wearer inside it, and the chassis reads nothing of the wearer but the
members its header lists ([chassis.puck](../equipment/power-suit/chassis.puck)). `humanoidWearer(appearance, styleState,
screenKinds, moves)` supplies them:

- `head: humanoidWearerHead`, the template the hood calls with its bone and the palette slots it keeps for the wearer.
  It places `humanoidHead` at `wearerHeadAt`, scaled by `wearerHeadScale`.
- `colors`, the appearance's named colours, which the suit declares beside its colourway's.
- `frames`, the blink frame at the suit's head.
- `palette`, the skin, hair, eye-white, lip, iris, pupil and catchlight surfaces, all but the catchlight shaded plain
  or cel by the row `styleState` names. The skin inside the hood has its wrap and warm fill raised so the face reads lit
  inside it, and carries the mouth and lash-line paints.
- `styleState`, `screenKinds` and `moves`, passed through: the style row, the kinds the worn screens list, and the move
  timings and foot lift the suit's rig plays.

A suit form takes two more things from the humanoid: the chase camera's offsets on it (`humanoidSuitCamera`) and where
its worn screen mounts (`humanoidSuitWornScreen`, the chassis's own mount on each gauntlet). Another world's power suits
can wear the humanoid the same way, by calling `humanoidWearer` with their own appearance and rows.

## The head

[head.puck](humanoid/head.puck) is one head model for every form. `humanoidHead(s, at, ...)` writes it in the power
suit's rest frame about `humanoidHeadPivot`, the face's front at eye level: it places that pivot at `at` and scales
every position, extent, curve, sweep radius and blend radius by `s`, but no rotation. At `s` = 1 it is a chibi head; at
0.68 it is a real head, about 0.26 m from crown to chin. A suit wears it at `wearerHeadScale` and the unsuited form at
`unsuitedHeadScale`, a little smaller. The palette slots are parameters, since each creation's palette differs, and the
creation also places the head's paints in its own palette, scaled by the same `s`: the mouth and the closed lids' lash
lines on its skin (`humanoidSkinPaints`), and the upper lids and lashes where they cross the eye whites
(`humanoidLidPaints`).

The face is a small soft nose (a gentle bridge, a rounded tip with two wings and the nostrils, all in the face's bake
group, so each refines only its own box), almond eyes (each white clipped to an almond opening) in softly carved
sockets, swept brows and a painted mouth. The hair is a scalp cut to a soft hairline and four tapering locks smoothly
joined to it: a thick fringe from the parting on the left across the forehead to the right temple, a shorter one back to
the left temple, and a lock down each side of the face in front of the ear. The fringe locks root inside the scalp, so
nothing stands up from the crown on either form. The head's shape ids and bake groups 6 to 9 are its own; the chassis
leaves them to the wearer's head.

The blink frame (`humanoidBlinkFrame`) seats a closed lid over each eye and parks the open eye's pieces behind the face.
Each white and its almond opening stay where they are under the closed lid: a frame gives every shape it poses a slot of
its own, and an opening on another slot from its white would re-mesh the eye at every blink.

## How the forms move

Every form's rig reads the rows of [rig.puck](humanoid/rig.puck): the gait curves (`gait-swing` scales the stride
swings from half at a walk to whole at a run, `gait-run` fades in what only a run has), the mantle and turn-around
curves, the followers `gait-pace`, `body-turn`, `body-lean`, `body-air` and `body-land`, and the blink. A world
expands `humanoidRig()` once, so each row has one home. Each form's stride is its own curve, π(base + growth·v)/v
radians a metre (the standard rig's `strideCurve`): the power suit's `power-suit-stride` and the unsuited form's
`unsuited-stride`, quicker by the ratio of the suit's 1.03 m hip to the unsuited form's 0.85 m. A suit's drivers and
effectors are the chassis's (`suitDrivers`, `suitEffectors`); the unsuited form's are its own, with the same names
([unsuited.md](humanoid/unsuited.md#how-it-moves)).

**Walking.** The `pace` driver reads the body's speed through `gait-pace`, and the `stride` cycle turns at that pace's
stride curve; the stride swings ride it, weighted by `gait-swing`, and the run's lean, bent elbows and bob by
`gait-run`. A suit plays one stride cycle for each travel direction, weighted by the travel's component along it, so a
diagonal blends a forward stride and a sidestep. Two surface effectors plant the feet in alternating halves of the
stride, each sole aligned to the ground, and step again when the planted point drifts too far from the stance. Each
foot's probe starts `footLift` above the boot, the tallest riser the form steps up (for the suits, the tallest any of
them steps), so a boot the walk swings into a stair's next riser lands on its tread. The hips trail a turn (up to 6 rad/s of it, so a
turn-around's spin does not wind them behind), the body leans into its acceleration, the torso breathes while it stands,
and the underdamped `land` follower crouches it on touchdown and springs it back.

**In the air.** The `air` follower reads the vertical speed, tucking the hips and knees as the body rises and reaching
for the ground as it falls. In flight mode, which only a suit that grants the jetpack enters (the `fly` rule), the
`airborne-on` rule eases `airPose` and `airWings` in: the `flight` swings undo the jump's tuck at zero vertical speed,
leaving the legs hanging nearly straight, and the `wings` swings deploy the back item. Moving in flight pitches the
whole body 0.6 rad forward about its middle (the pelvis's `cruise` swing) so the legs trail, and lifts the head
0.4 rad back up; `cruise` is a constant wave, a pose the same at any speed that its gate eases in and out. Turning in
flight banks the torso. The drivers read the cells as `state.airPose.$body`; the look's lane expressions read them as
keyed state, `airPose[$body]`.

**Lights and exhaust.** A suit look's lanes carry what its parts light. Lane 0 is armour damage. On a suit with a back
item, lane 1 is the jets (dark out of flight mode, a pilot flame at a fifth with flight mode on, full burn in flight),
which the back item's exhaust burns on; lane 2 is flight mode itself, which lights the thrusters' lenses and cores; and
lane 3 is the heel jets' flame under the air jump, which lights the heel glows and fires their plumes. On a suit with no
back item only the dash lights lanes 1 and 2. The dash also leans the torso forward through the eased `dashPose` cell.

**The mantle and the turn-around.** Each plays keyed over its move: the `mantle` layer (the standard rig's
`moveLayer`) reads the share of the body's `mantling` timer gone and plays the standard rig's `mantleCurves` once,
taking the hips, chest, head, arms and legs from every other layer while it runs. The client runs the timer down
between simulation ticks, so the move plays smoothly at any tick and frame rate. A `mantle-hand` effector per arm (the
standard rig's `ledgeHand`) plants the palm on the top and holds it there, weighted by the `mantle-plant` curve; the left
leg leads over the top and the right pushes off. [The standard rig](../rig.puck)'s `mantleCurves` describe the whole
move. The turn-around is an additive `turn` layer over the `turning` timer, so the stride carries on under it.

**On a wall and in water.** Holding a face it cannot stand on, a suit poses its arms and legs against it (`cling`) and
climbs with hand and toe effectors planted on the `climb` cycle; in a medium it plays the `swim` stroke. The unsuited
form's wall pose is its own ([unsuited.md](humanoid/unsuited.md#how-it-moves)).

**The blink.** Two rules in `humanoidRig` close the eyes for 0.12 s after a random rest of 75 to 150 ticks; each look's
`blink` pose plays the blink frame from the cell. The unsuited look lists its `hold` pose first, and the first holding
pose wins, so the eyes stay open while the handheld is held.
