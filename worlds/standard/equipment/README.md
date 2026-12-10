# Equipment

The equipment kit dresses a creation: a wearer's body takes a chassis, and the chassis takes equipment. It holds the
power suit, and imports nothing from a world, so any avatar can wear it. The Moth's three suits are built from it in
[suits.puck](../../gallery/avatars/moth/suits.puck).

| Word | What it is |
|---|---|
| Wearer | The body inside the suit: its head, the surfaces of its skin, hair and eyes, its blink, and the moves its rig plays. The wearer's own file supplies it. |
| Chassis | The bones every power suit stands on, with the swings, drivers, effectors, bake groups, palette roles and damage lane that animate them ([chassis.puck](power-suit/chassis.puck), [chassis-shapes.puck](power-suit/chassis-shapes.puck)). |
| Bone | One of the chassis's named transform slots (`torso`, `upperArm-left`, `helmetShell`). An item rides a bone by name. |
| Equipment slot | A place on the body an item is worn: `head`, `chest`, `legs` and `back` ([slots.puck](slots.puck)). |
| Equipment item | A self-contained unit that fills one slot: its shapes, its paints and the volumes it fires ([items/](power-suit/items/)). |
| Equipment set | One item for each slot ([sets.puck](power-suit/sets.puck)). |
| Colourway | The plates' colours by role ([colourways.puck](power-suit/colourways.puck)). |

`powerSuit(id, set, colourway, wearer)` in [power-suit.puck](power-suit/power-suit.puck) emits one creation prototype.
[chassis.puck](power-suit/chassis.puck)'s header lists the members of a wearer: `head` (the template that emits the
wearer's head, passed by its name: `head: mothSuitHead`), `frames`, `palette`, `styleState`, `screenKinds` and `moves`.

## Add an item

1. Write `power-suit/items/<slot>/<name>.puck`, a pure library importing `../../chassis` and `../../chassis-shapes`.
   Name it for what it is. Its header says the slot, its shape ids and its bake groups.
2. Declare `<name>Paints(colourway)`, which returns `suitNoPaints with { <role> [...] }` for the palette roles the item
   paints (its `colourway` holds the colour roles as references, `colourway.primarySeam` being `@primarySeam`, never a
   colourway's literals), and `<name>Shapes(...)`, a template that emits the shapes riding the chassis's bones by name. A head item's
   template takes `wearerHead` and passes it on to `suitHood`; a legs item's takes `hasHeelJets`. A volume the item
   fires (an exhaust or plume) is a `let`.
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

Write an object in `power-suit/colourways.puck` with the keys `primary`, `primarySeam`, `secondary`, `secondarySeam`,
`accent`, `accentSeam` and `brass` (`suitColourRoles`). `primary` and `secondary` are the two plate colours whatever
their hues. An item's paints and the suit's palette never read these literals: `powerSuit` hands them the roles
(`suitColourRefs`, `@primary` and so on) and declares the colourway the suit is built in as its named colours, so
`powerSuitColourway(id, suit, colourway)` makes any colourway an attachment of colours alone, and a look wears it at
runtime through `suitColourwayChoice(register, cases)`. Switching it recolours the plates and paints and bakes nothing.

## Wear it

The wearer's file builds its wearer, imports `power-suit/power-suit`, a set and a colourway, and calls `powerSuit` once
for each suit it owns. [suits.puck](../../gallery/avatars/moth/suits.puck) is the worked example.
