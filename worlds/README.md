# Writing `.puck` files

Use these defaults for new code. When conventions conflict, preserve behaviour
and public names first. Then match the surrounding family of declarations. Use this guide to settle
the choices that remain. The [language reference](../docs/reference/dsl.md) defines what Puck accepts.
The [formatter](../docs/reference/cli.md) handles spacing and wrapping.

A good test for a library is whether someone can add one more item by following its neighbours.
In the gallery, adding a lift should start with the list of cars. Calling the north lift should
still work if another author changes the order of that list.

## Start with the part that changes

- **A world** chooses what to include. Put `schema` and `documentId` first when present, then imports,
  the world's settings, and the calls that assemble it. Keep the differences between variants easy
  to see, as in the [half-size](gallery/gallery-half.puck) and [double-size](gallery/gallery-double.puck) galleries.
- **A library** supplies reusable declarations. Open with what the caller gets, where to call it,
  and any required imports or assumptions. Keep a helper beside the feature that uses it. A small
  example call often explains more than a list of every parameter. See [reach.puck](standard/reach.puck).
- **A test** names an observable outcome. Use `given` for starting state, `when` for actions and
  elapsed ticks, and `expect` for the result. Include the neighbour that should stay unchanged
  when testing isolation.

Keep related declarations together. Give a shared fact one owner. For example, build the
choices for a visibility command from the features the current world actually presents.
Check the [empty shell](gallery/gallery-shell.puck) as well as the [full gallery](gallery/gallery.puck).
Both use the same package, but only one includes game stations.

## Give each name a job

| What the reader is looking for | Default spelling | Example |
|---|---|---|
| File or directory | Lowercase words separated by hyphens | `lift-route.puck` |
| Value, function, template, parameter, local or state row | Lower camel case | `liftCars`, `liftPoint`, `liftTargetLevel` |
| Declared type | Upper camel case | `WonderSwitch` |
| Rule, prototype or placement ID | Lowercase words separated by hyphens | `lift-accept-call`, `lift-car-north` |
| Console command | Dotted path with hyphenated words inside each part | `gallery.lift`, `crazy-eights.play` |

Use the same subject across a feature's names. The [gallery plan](gallery/building/layout.puck)
names the list `galleryLiftCars`, one element `car`, its count `liftCarCount` and a lookup
`liftCarById`. The [template that builds the lifts](gallery/building/lifts.puck) is `galleryLifts`.
Use short names like `i` for a nearby index. Distinguish `seatIndex` from
`bodyIndex` when both occur in the same calculation.

Use the vocabulary's spelling for fields, enum members and builtins. In a new public name,
prefer a whole word a reader can search for. Follow the [standard library](standard/README.md)
when the same concept already has a name.

Give a request and the state it changes distinct names, such as `passRequest` and `passActive`.
Avoid making capitalization or call parentheses carry that distinction. Follow an existing protocol
where one applies, such as the board games' [Request, Applied and Result](standard/games/board-door.puck)
rows. Preserve names that commands, saved state, bindings or other worlds already use until their
consumers can change together. Check strings too. The [Wonder command](gallery/building/wonder.puck)
forms the row name `wonderpass` from `wonder{setting}`. The plan calls this row `wonderPassRequest`
so it reads differently from the body's `wonderPass` register.

## Put information where the reader needs it

Skip fields that don't apply. In a list of records, keep the same fields in the same places so
the differences are easy to spot.

| Construct | Reading order |
|---|---|
| Function or template | Required inputs first, then options with defaults. Keep related inputs together. |
| Call | Follow the declaration. Name arguments that a reader could swap, particularly coordinates, flags and counts. |
| Record | Identity, description, then the data that varies. |
| Input binding | `id`, then `channel` or `command`, options, then `sources`. See the [walking controls](standard/contexts/on-foot.puck). |
| Grant | `grantee, capability, subject`, then any `kindMask` and `budget`. Read it as who can do what to which resource. |
| Dynamics | `name, f, r, zeta`. Keep the name first so the reader can find a response by name. |
| Box | `x0, x1, y0, y1, z0, z1`, as in [boundsBox](standard/bounds.puck). A ground footprint uses `x0, x1, z0, z1`. |
| Placement | Prototype, parent or attachment, presentation frame, position, rotation, scale, then behaviour. |
| Shape | Identity and grouping, material, position, rotation, scale, then primitive and blend settings. |
| World rule | Iteration and limits, locals, gate, firing mode, then effects. |

Use positional arguments for familiar short calls such as `frameAt(frame, point)`. For a longer call,
`reach(id: "lift-pad", box: padBounds, parent: "gallery")` reads in the order of the
[declaration](standard/reach.puck) with the default capacity omitted. Keep positional arguments
ahead of named ones.

Name the coordinate system when a value crosses a boundary. A point relative to the building and
the same point in the world can both look like `[2, 0, 0]`. Use the [frame helpers](standard/frame.puck)
at the conversion. Use units on physical quantities where the field accepts them, such as `250ms`
or `90deg`. For a value stored as a plain number, make the unit clear at its definition.

## Read a world rule from the outside in

1. **What does it run over?** Put `forEach` and any `maxFirings` first so `$each` has a meaning
   before the first read.
2. **What does it need?** Give intermediate values names with `local`. Declare each before the
   locals that read it.
3. **When does it act?** Write the condition in `when`. Use the left side of `and` to guard a
   read on the right, as in `held > 0 and rentalShown[held] == rentalInHands`.
4. **How often?** Show `mode: Level` for each evaluation while the gate holds, or `mode: Edge`
   for the transition to true. Prefer an explicit mode on a standalone rule. A group can supply
   the mode once for all its members.
5. **What changes?** Keep effects in the order they must happen.

This is a reading order. The [rule evaluator](../docs/reference/state/rules.md) can defer a local
until it is needed.

### A small example to run

Save this as `lift-calls.puck` and run `puck test lift-calls.puck --reproduce`. The example models
just the handoff from a call to a target. Level zero is a valid request, so the idle value has a
name of its own.

```puck
schema: "puck.world.definition.v1"
documentId: "lift-calls"

let liftCars = ["north", "south"]
let noCall = -1

state {
  world {
    table liftCallLevel capacity(auto) {
      for car in liftCars {
        [car] = noCall
      }
    }
    table liftTargetLevel capacity(auto) {
      for car in liftCars {
        [car] = 0
      }
    }
  }
}

rule "lift-accept-call" {
  forEach: liftCallLevel
  local requested = liftCallLevel[$each]
  when requested != noCall
  mode: Level
  liftTargetLevel[$each] = requested
  liftCallLevel[$each] = noCall
}

test "a call to level zero changes only the north car" {
  given {
    liftTargetLevel.north = 2
    liftTargetLevel.south = 1
    liftCallLevel.north = 0
  }
  when {
    ticks 1
  }
  expect {
    liftTargetLevel.north == 0
    liftTargetLevel.south == 1
    liftCallLevel.north == noCall
  }
}
```

Try swapping `"north"` and `"south"` or adding `"east"`. The `for` loops build both tables at compile
time. At runtime one rule visits the keys in `liftCallLevel`. Each key names a car, so the test
can still ask for the north car. The full [gallery lifts](gallery/building/lifts.puck) also have
numeric keys used by commands. Keep that public mapping explicit.

## Choose what to generate

- Use `let` for a shared value, a `function` for a calculation and a `template` for a group of
  statements. Use `module` and `use` when callers need typed inputs or distinct named instances.
- Use `map` or `filter` to produce a collection, and `for` to emit repeated declarations. Use a
  keyed table and `forEach` when the same behaviour applies to each key. Separate rules make
  sense when their triggers or effects differ.
- Use `slot` for one value, `table` for keyed cells, `pile` for ordered tokens and `grid` for a
  lattice. Omit the default `: Int` in a simple integer table. Show it alongside other kinds
  when the contrast matters. For a fixed, nonempty set of authored cells, `capacity(auto)` follows
  the count. For state that grows as players arrive, see [player-rows.puck](standard/player-rows.puck).
- Keep the time of evaluation clear. An `if` decided by the configuration can omit a feature
  entirely. An `if` that still reads live state in a rule selects effects at runtime. A short
  fold over a known list can still generate a state read per item.

Cartridges share the naming and call conventions. Follow the [cartridge vocabulary](../docs/emulation/shared/cartridge-dsl.md)
for rule steps and runtime `repeat`.

## Before changing existing code

**Preserve meaningful order.** A later rule can see an earlier rule's writes in the same tick.
The [lift rules](gallery/building/lifts.puck) collect calls before choosing the next stop. The
[exhibit catalogue](gallery/shapes.puck) uses list position as identity. Imports can contribute
ordered rows, and the order of shapes can change a blend. Keep those sequences intact and explain
the dependency beside them. Move an `allow` directive with the exact member it describes.

For a readability change, check the formatted source, validate the world that imports it and
run the relevant scenarios. For a configurable feature, include a world with it disabled.

```text
puck format worlds/gallery --check --only puck
puck lint worlds/gallery/gallery.puck
puck lint worlds/gallery/gallery-shell.puck
puck test worlds/gallery --reproduce
```

Casing and field order help readers. The number of generated rules and the work each one does
affect the tick budget. When in doubt, inspect the compiled rule costs with
`puck compile <world.puck> --output <scratch>/<world>.world.json --budget 10` (a document written
outside the source tree keeps it clean). Keep the clearest expression of the behaviour
as the baseline for measuring alternatives.
