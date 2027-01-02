# How the port is worked on

Goal: what `projectPiki/pikmin2` (the original's rebuilt code, /home/claude/projectpiki/pikmin2, never changed) does in play,
written in Puck (`src/*.puck`) so that every value agrees bit for bit, tick by tick. The judge is the original's own code,
built by clang for i386 and run on made-up copies of the game (`out/outing/outing`), never on the real game's files.

## A workplace
`~/w/port` is the main one (branch main). `sh/new.sh <name>` makes `~/w/ws/<name>` with its own branch. All scripts work on
the workplace that they stand in. Commit often, with plain one-line messages, no trailers, only local; never push.
- `sh/ck.sh` what the compiler says (env A, H). `sh/out.sh` links the original again after a change in `src/reference/outing`.
- `sh/zoos.sh [Kind,Kind]` builds the made-up copies anew after a change in `fake/` (4 s).
- `sh/zoo.sh <Kind,Kind|zoo> <seed> <count> [-j 2] [-q 1]` fresh plays with those kinds on the floor: recorded by the original,
  played by the port. `python3 sh/batch.py <seed> <count> -q 1` the same on copies with Dwarf Bulborbs, treasures and plants only.
- `sh/show.sh <seed>` a failed play again, with both lines of what differs (`W=900 N=12`).
  `python3 sh/peek.py <seed> <tick> <tick> '<start of lines, a regex>' [width]` what the original said there.
- `python3 sh/rd.py <file>` prints a source of the original without comments. Output of a command is cut at 30 KB.
- `sh/ask.sh <seed> <tick|-1> '<expression with c for the cast>'`: what the port has there, in place of its dice. `sh/roller.sh <seed> <tick>`: who rolled first.
- `ZOOS=zoo24,zoo25 sh/zoo.sh ...` plays on the copies with water in their rooms.
- The older checks: `sh/old.sh <blocks>`, `sh/wit.sh` and `sh/chips.sh <seed> <count>`, `sh/card.sh steps|places|lamps <seed>`, pictures by `sh/vista.sh` and `sh/venture.sh`.
- `sh/blo.sh <seed> <count> [one]`: flat screens (.blo with .bck, .bpk, .btk, .brk, .btp, .bva, .bxk and fonts) made up by `fake/screens.py`, read, moved and
  drawn by the port (`layouts`, `stirs`, `typeset`, `sheets`) and by the original's own J2D (`src/reference/screens.cpp`, built by `sh/blo_ref.sh`).
- `sh/gau.sh <seed> <count> [one]`: the screen over a floor (`gauges`: life, sprays, counters, sun, money, treasure gauge) on made-up flat screens, told
  what a recorded play told it (`PLAYS="file file"`, its lines `gauge`) or what is made up; the original's is `src/reference/gauges.cpp`. `sh/gauw.py` says where words differ.
  What a floor tells its screen is `Outing.shown` (`readings`), compared in every play.
- `sh/que.sh <seed> <count>`: the questions at a hole and a fountain and the pause in a cave (`questions`) with made-up buttons, and what they ask for.
- Plays tell sounds too (line `sound <who> <number>`, `Casts.sound`): only the numbers in `known` of src/reference/outing/lines.h. Who adds one puts it there and at each of its places in the port. The line `map` is the map page's count of Pikmin.
- `MORE="--platform web"` or `MORE="--isa baseline"` before `sh/one.sh` or `sh/old.sh`: the same on the web and on the least processor.
- `sh/go.sh`, `sh/cover.py`, `sh/dice.py`, `sh/who.py <seed of the dice>`: who rolled where; see their first lines.
- `sh/diff.sh <seed> [N]` shows only the words that differ. `sh/old.sh`, `wit.sh`, `chips.sh`, `card.sh`, `vista.sh`, `venture.sh`: the older checks (numbers, models, pictures).
- After a merge: `sh/conflicts.py` lists both sides, `sh/mend.py <file> o|t|b|B|=text …` settles them in order.
- `~/w/mend.py src/<dir>/<file>.cpp` builds one more file of the original into ~/w/all/objects (shared by all workplaces: only add).
  All creature files of YamashitaU, NishimuraU and MorimuraU and the items of KandoU are linked already. What is missing is a stub
  out of `src/reference/outing/quiet.txt` (effects, sounds, drawing).

## To add a kind of creature
1. `src/breeds.puck`: its row: `is_here = true`, `joints` (names that its code asks for, parted by spaces), `carried` (movement of
   what is left of it), `mouths = "joint radius …"`, `keys` and `values` (its own parameters, `fp01…` with the values the original's
   constructor gives). The table's order is the original's manager order, don't change it.
2. `src/<kind>.puck` its states and what others do to it (begin, leave, change, press …): imported by Tempers.
   `src/<kind>_hunts.puck` what it does by itself (think = doUpdate, come = birth and onInit, and more where it needs them).
   Kinds that share code in the original share a module here. See dwarfs.puck and dwarf_hunts.puck.
3. Arms in `tempers.puck` (damageCallBack, pressCallBack, hipdropCallBack, earthquake …) and `hunts.puck`.
   Import order: Casts → Foes → kind's ways → Tempers → Pikis/Captains → Senses/Falls → kind's hunts → Hunts → Things/Meets/Outings.
4. `fake/beasts/<Kind>.py`: its model (any joints with the names that the code asks for), movements (each name in the order of its
   AnimatorInfo list, with the events its code waits for), balls, parameters with small distances so that much happens, `remains`
   when it leaves something to carry. `holds`, `drops`, `most`, `mixes`, `type` say how it is put on floors.
5. `sh/zoos.sh <Kind>`, `sh/zoo.sh <Kind> <seed> 12`, until all agree; then together with others (`zoo`).
What a creature has beyond Foe goes into `c.notes[f]` (n singles, k whole numbers, p points, who bodies) under named constants.

## What is there to call (c = cast, i = Pikmin, n = captain, f = enemy, k = load, b = body)
Pikmin: `Pikis.fling`, `blow_off`, `strip`, `blast`, `scare(c, i, why)`, `shock`, `crush`, `be_eaten`, `be_thrown_down`, `be_buried`, `be_lured`,
`be_pierced`, `link`/`unlink`, `become_sprout(c, i, leaf)`, `be_plucked`, `call_out`. Sprouts: `Sprouts.put`, `throw`, `remove`. Captains: `Captains.hit`, `fling`, `throw_back`, `blow_off`, `crush`,
`be_snatched`, `be_thrown_down`, `let_loose`. Enemies: `Tempers.attack`/`crush`/`press`/`pound`/`blast`, `Hunts.bring(c, id, at, facing, drop)`,
`Hunts.bring_mites`, `Hunts.harden`, `Hunts.shake`, `Foes.*`, `Senses.*` (`turn_by` with a part, `turn_within` with a speed and a largest step,
`would_shake`, `nearest_captain`). Bombs: `Bombs.set_off`, `hold`, `let_go`. Rocks: `RockHunts.send(c, f, who, hunts)`. Honey:
`Honeys.drop(c, kind, at, velocity)`, `Honeys.spill` (the same and one die, where the original calls `init(nullptr)`). Eggs: `Eggs.hold(c, egg, who, joint)`, `Eggs.let_fall`. Barrel on a hole: `Barrels.hit`, `way_to`, `distance_to`.
Treasures: `Hauls.take_hold`, `carry_along`, `jump_out`, `throw_out`. Gates: `Gates.put`, `hit`, `way_to`.
Legs of the long ones: `Legs`. Tubes to climb: `Parts.make_tubes`. Two movements mixed: `Foes.blend`, `run_blend`. Shells: `Casts.Shell`, `Gunners`.
Modules that exist: see `ls src`. Beetles are the sparking ones (ElecBug), Flints the ones that give something (Kogane).

## Facts about the original
- `birth` begins some kinds twice; `onInitPost` comes after. Kinds of one model folder share joint movement.
- A Pikmin that lets go while later ones still hang keeps its old ball (`left_ball`).
- An enemy that holds a treasure counts on the treasure radar, which throws a die a tick while all are far away.
- An empty `applyImpulse` (Miulin, PanModoki, KingChappy, UmiMushi) means that bumps don't change its speed.
- Who follows a Fuefuki is no Pikmin for other enemies. Who looks for a fight still finds an enemy in the ground.
- The judge crashes on a cave floor with Imomushi (it asks the berry plants of the ground levels) and in Armor's `StateFail`.
- `BALD=1 sh/zoos.sh` makes copies whose ground lets nothing be buried in it.
- What a slot keeps when a new enemy or a new drop of honey takes it: who sees it (`sight`), and for an enemy also `sways` and `lean`.
- The first in a square of the pyramid stays the first, and the newest comes right behind it. Honey stands in the squares where it is, not where its ball is.
- Who is killed in a meeting leaves its square at once, and the rest of that square and, if it is empty then, of its layer is skipped (`Pyramids.lose`).
- Broken mites and smashed bombs go at once, within the turn of the Pikmin who did it (`Hunts.settle`, `c.breaks`), not at the end of the tick.
- Enemies without juice (`Breeds.rows[row].juice == 0`) make no captain flee and roll no die for that. The gauge rolls none while an Antenna Beetle is there.
- Water: only blue ones swim and save others (act `saves`); burning ones drown like the rest; no gate and no stair drains water in a cave; grubs lose 2 health in each tick in it; a burning Bulborb goes out.
- Where a kind overrides `hipdropCallBack` with its `pressCallBack` alone, `Tempers.pound` must not go on to `Foes.pound`.

- `Navi::setVelocity` sets only the wanted speed. Every `setPosition` of a captain resets the whistle. `InteractFlick` always ends sticking first.
- A new enemy keeps its place's old sight, sways, lean, size and scale; so does honey its sight.
- `PSVECCrossProduct` rounds y and z unlike `Vector3f::cross` (`Points.cross_paired`). In caves `getMinY` is `Sites.look(...).low`.
- Hits on stone count 1.5 as much, for bosses less (`stone_part` in tempers.puck).
- Kinds that pose in `onInit` need a pose in `come`. `getCellRadius` is what the file says.
- Who is killed in a meeting leaves its square at once, and the rest of that square is skipped (`Pyramids.lose`).
- On a cave's last floor a boss's treasure needs no more carriers than are left.
- `startCapture` makes who is carried not solid, `endCapture` solid again; a held egg is no living thing.
- Rooms that the captain in hand has walked into go to the end of the floor's list (`Things.open_hall`, `c.halls`), with the dead ends behind their doors.
- A flint beetle that still has its treasure moves to another `c.perches` instead of leaving, and begins anew with a step of its animator.
- Who brings a creature that brings others needs room for those too (`addEnemyNum` goes on down).
- The judge's small floors `one_Barrel` have a barrel on the hole and no gates; in two of three plays the pilot goes to break it first.
- The port can't know from a cave alone: `Company.has_noisemaker`, `Company.has_made` (sprays once made of berries), and the ship's stock of purple and white ones.
- Open: 36111 (water copy, a die more in tick 968, perhaps of the dust that captains raise), 32136 (a captain punches where the original holds on).
- `turnToHome` and sleep of `Hana` go by `Bulborbs`; `Casts.Foe.is_hidden` is `isUnderground`.

## Floating point
One C++ expression `a*b + c` is fused (`Gekkos.fused(a, b, c)`, a left product first); products in separate statements or inside
inlined functions of their own aren't fused with what is outside. Look at the C++ text, expression by expression. f32 throughout;
`f64` where the C++ has a double literal. Division and sqrt are plain. sin/cos/atan2 come from the original's tables (Bearings).
Dice (`Casts.chance` = randFloat, `Floorplans.pick`/`roll`) must fall in the same order and number: the seed is compared each tick.

## Puck
No import cycles. Structs or arrays that hold arrays aren't copied, returned or optional: use fields, `stack(...)`, `.rows =`.
Names differ from constants of the module and from outer names. Helpers can't read state. `u16 in 0..N?` for optional numbers;
`x == none`, `if let`, `let … else { }`. Chains are `if a then b else if c then d else e`. No order on enums. Struct arguments in
the order of the fields. Mixed `and`/`or` need parentheses. Wrapping arithmetic is `wrap(...)`. Comments: short plain English,
`///` before what is exported, `//` inside; `[x]` in a `///` only for a parameter or declaration. File names are module names.
Lines up to about 160 characters. Names say what something is in plain words, like the rest of the port.

## What must not happen
- No data or art of the real game anywhere, and no tables copied from the disc. What the code itself holds as constants is fine.
- No push, no message to anybody, no post, no install of anything, nothing of this project into a web search.
- Stop only programs you started. Delete only what you made, with literal paths. Don't go round a refusal: report it.
- Don't change ~/w/ref, ~/w/gennow, /home/claude/projectpiki, or another workplace. 4 processors for everybody: `-j 2`, parts under a minute.
- In git: no stash, no hard reset, no clean, no checkout of files over changes.
