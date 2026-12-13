# Equipment

The equipment kit dresses a creation: a wearer's body takes a chassis, and the chassis takes equipment. It holds the
power suit, and imports nothing from a world, so any avatar can wear it. The standard's default character owns three
suits built from it ([character.puck](../avatar/default/character.puck), assembled by the
[avatar kit](../avatar/README.md)), and Undermoon's pilot's are built from it in
[suit.puck](../../concept/undermoon/pilot/suit.puck).

| Word | What it is |
|---|---|
| Wearer | The avatar inside the suit: its head, the surfaces of its skin, hair and eyes and the colours they name, its blink, and the moves its rig plays. The wearer's own file supplies it (the humanoid's is [wearer.puck](../avatar/humanoid/wearer.puck)). |
| Chassis | The bones every power suit stands on, with the swings, drivers, effectors, bake groups, palette roles and damage lane that animate them ([chassis.puck](power-suit/chassis.puck), [chassis-shapes.puck](power-suit/chassis-shapes.puck)). |
| Bone | One of the chassis's named transform slots (`torso`, `upperArm-left`, `helmetShell`). An item rides a bone by name. |
| Equipment slot | A place on the body an item is worn: `head`, `chest`, `legs` and `back` ([slots.puck](slots.puck)). |
| Equipment item | A self-contained unit that fills one slot: its shapes, its paints and the volumes it fires ([items/](power-suit/items/)). |
| Equipment set | One item for each slot ([sets.puck](power-suit/sets.puck)). |
| Colourway | The suit's colours by role: its plates, trim and lights, and its exhaust ([colourways.puck](power-suit/colourways.puck)). |

`powerSuit(id, set, colourway, wearer)` in [power-suit.puck](power-suit/power-suit.puck) emits one creation prototype.
[chassis.puck](power-suit/chassis.puck)'s header lists the members of a wearer: `head` (the template that emits the
wearer's head, passed by its name: `head: humanoidWearerHead`), `colors` (the wearer's named colours, which the suit
declares beside its colourway's), `frames`, `palette`, `styleState`, `screenKinds` (null for a suit with no worn
screens) and `moves`, and the rows of body state the suit's rig reads, which the wearer's world declares.

## The standard's sets

Two sets stand in [sets.puck](power-suit/sets.puck), each item's header describing what it looks like:

- `sweptWingSet`: the swept visor, the tiered pauldrons, the heel thrusters and the swept wing pods on the back.
- `bellSet`: the round helmet, the stepped chest plates, the round heel nozzles and one central bell jetpack, the
  [concept pack's suit B](../../../docs/game/art/moth-concept-pack/suit-b.png). The pack stands set back from the back
  plates, so its collar clears the trailing thigh plate and the swinging hands
  ([bell.puck](power-suit/items/back/bell.puck)'s header); judge that fit in a run seen from the side.

The colourways are `lavenderIvoryColourway` and `boneTealColourway`. The
[concept pack](../../../docs/game/art/moth-concept-pack/README.md#canonical-armor)'s canonical armour turnarounds are the
target the sets are built toward, and its [suit lineup](../../../docs/game/art/moth-concept-pack/suit-lineup.png) shows
the jetpacks mounted.

## How the plates are built

The chassis and the items use superellipsoids for smooth volumes, prisms for plates and shells (convex extrusions whose
outlines are written with `symmetricOutline`), and quadratic sweeps for the upper arms, thighs, wrists and thumbs.
Bake groups 6 to 9 are left to the wearer's head. Detail that is colour rather than form is
paint (`palette[].paints`, added by each item's paints function), drawn crisp at the pixel and absent from the bake.
The plates carry no wear: a suit look's lane 0, every weathering's default lane, only takes armour off.

The colour-conversion path and the studio's light brighten and cool an authored colour, so judge a colourway change from
a capture sampled against the concept pack's sheets, never from the hex alone. The lavender to match is the owner's
dusty `#B186B6` as lit.

## Armour pieces

Every plate of a suit is a piece (`piece { layer, lane, at }` on a shape, the engine's `ShapePieceDocument`): it owns a
transform slot and follows its parent exactly, and the shapes parented to it, its cuts and trims included, ride the same
slot, so a cutter never has a slot of its own and a plate meshes once. Every piece is one more slot and bake group, so
a plate is a piece only where it really separates. The bones, the limbs and the wearer's face are never pieces. The
hood is a piece (`helmetShell`) riding a small head bone (`helmet`), so it leaves and the head stays.

A form change sheds the pieces layer by layer, layer 0 first and each later layer the transition's
`pieceLayerSeconds` after it, and assembles them in the reverse order. A piece rides whatever it is attached to until
its own layer comes due: a plate on a pauldron flies off still riding the pauldron when its layer is later, and leaves
the pauldron on the body when it is earlier. The chassis's `suitDamageLane` lists the layers, from the pack and the
pauldrons first to the hood and the plates riding another plate last.

A piece that names a lane also comes off on its own, outside any form change, while that lane reads at or above its
`at`, and goes back on when it falls below. Every suit's pieces name `suitDamageLane`, lane 0, which a suit look carries
as its body's armour damage: the avatar kit's `suit.damage <0 to 5>` writes it, and each step takes more pieces off,
the waist plates and belt first and the hood last, without a limb going with them (the verb's help lists every step).

## Add an item

1. Write `power-suit/items/<slot>/<name>.puck`, a pure library importing `../../chassis` and `../../chassis-shapes`.
   Name it for what it is. Its header says the slot, its shape ids and its bake groups.
2. Declare `<name>Paints(colourway)`, which returns `suitNoPaints with { <role> [...] }` for the palette roles the item
   paints (its `colourway` holds the colour roles as references, `colourway.primarySeam` being `@primarySeam`, never a
   colourway's literals), and `<name>Shapes(...)`, a template that emits the shapes riding the chassis's bones by name. A head item's
   template takes `wearerHead` and passes it on to `suitHood`; a chest item's takes `wornScreens` and passes it on to
   `suitArm`; a legs item's takes `hasHeelJets`; a back item's takes `mount = "torso"`, the shape its outermost shapes
   ride, so a creation showing the pack off its wearer can hang it from a shape of its own. A volume the item fires (an
   exhaust or plume) is a `let` with no `ramp`: the assembler burns it in the colourway's exhaust.
3. Choose shape ids and bake groups that no chassis shape and no item of another slot uses. Items of one slot are never
   worn together, so they may share a bake group; a group only this item uses is declared in its file, and a group
   several items of one slot share is the chassis's.
4. Declare the item itself as a record: `let <name> = { slot: "<slot>", shapes: <name>Shapes, paints: <name>Paints,
   volumes [...] }`. Its shapes template and paints function are written by name, unquoted: the record holds them, and
   the assembler calls them.

## Add a set

Import the items in `power-suit/sets.puck` and name one item record for each slot. A slot a suit leaves unequipped is `null` (a set's `back: null`
gives a suit with no back item and no heel plumes).

## Add a colourway

Write an object with the keys `primary`, `primarySeam`, `secondary`, `secondarySeam`, `accent`, `accentSeam`, `brass`,
`light` and `lightCore` (`suitColourRoles`), and `exhaust`, a volume ramp of up to four stops. `primary` and `secondary`
are the two plate colours whatever their hues; `light` is what the running lights and the thrusters' lenses burn in and
`lightCore` the thrusters' cores. The standard's colourways live in `power-suit/colourways.puck`; a world's own may live
in the world. An item's paints and the suit's palette never read these literals: `powerSuit` hands them the roles
(`suitColourRefs`, `@primary` and so on) and declares the colourway the suit is built in as its named colours, so
`powerSuitColourway(id, suit, colourway)` makes any colourway an attachment of colours alone, and a look wears it at
runtime through `suitColourwayChoice(register, cases)`. Switching it recolours the plates, paints and lights and bakes
nothing; the exhaust stays the one the suit was built in, since a volume's ramp takes no named colour.

## Wear it

The wearer's file builds its wearer, imports `power-suit/power-suit`, a set and a colourway, and calls `powerSuit` once
for each suit it owns. The avatar kit does this for any character built on the humanoid: `humanoidCreations`
([humanoid.puck](../avatar/humanoid/humanoid.puck)) builds the wearer with `humanoidWearer` and one suit for each the
character owns, and [character.puck](../avatar/default/character.puck) is the worked example of a character naming its
sets and colourways. A suit that changes one item by a body register is two `powerSuit` creations of one set, the look
chosen by the register (Undermoon's pilot wears her jet pack this way:
[pilot.puck](../../concept/undermoon/pilot/pilot.puck)).
