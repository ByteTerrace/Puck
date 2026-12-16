# Lanternfray

A four-fighter arena brawl in a lantern court, a world of its own, where fighters are drawn to light. Four local seats
share one screen under one camera, each in a fighter of its own: the lead, the standard's default character, and Tallow,
Cinder and Gnat. Boot it with `--world worlds/concept/lanternfray`.

Power Stone is the benchmark for how it plays: four fighters in a compact, fully 3D arena, scenery to climb, props and
weapons to take, gems that change whoever holds three of them, rounds of health and knock-outs. The benchmark is for how
the game plays and never for its look, names, characters, stages or assets; everything here is Puck's own.

## What is its own

**The court is lit by paper lanterns and moves.** A 28 m square of dark indigo stone under a low sun, walled on three sides,
with a raised terrace across its whole north strip. A bamboo-and-paper screen, the shutter, glides the plaza's width and
back on rails, across the lane to the way up, and the lamp on the end it travels towards lights while it moves.

**The way up is the trellis.** The terrace's face is plain stone that cannot be held, except where a trellis of bamboo,
lashed with brass, stands in it. A fighter walks into the trellis, climbs it with the standard's climb and tops out onto the
terrace; the way down is a jump. The trellis is the arena's one route between its two levels, so the shutter that crosses
its foot decides who gets up.

## Look intent

Nothing in this world is taken from another world of this repository. It imports the standard's mechanisms and its
default character, and sets every look value itself.

**The place is a courtyard at golden hour.** Dark indigo stone, a paler trim and a ring of lamp-light inlaid round the
plaza's middle; warm lamp-paper lit from within on posts at the corners and along the terrace; bamboo and brass. The
big masses at the distance the game is played from: indigo floor, amber lamps, pale paper screen. A fighter is told from
the floor by being lit: warm against the cool stone.

**The cast is told apart by silhouette before colour.**

| Fighter | Silhouette | Colours |
|---|---|---|
| The lead | the standard's default character in its unsuited form | its own |
| Tallow | tall, slender and straight: a candle in a long wax robe, a flame crest, thin long arms | wax white, rust trim, a lit flame |
| Cinder | low, wide and domed: a shell-backed brawler on six short legs, a small head between two mandibles | deep red shell, soot joints, vents lit from within |
| Gnat | small and light: a big-eyed head, two long antennae, a pair of paper wings, thin legs | teal and pale wings, lit eyes |

A fighter that wears its powered form gains a halo of light a hand over its head and a glowing belt; the lead takes the
form change into its mech suit, which the default character's own looks already play.

## How it plays

Four seats play a match of rounds. Each seat stands at a corner of the court's diagonal (the lead south-west and Tallow
south-east on the plaza, Cinder north-west and Gnat north-east on the terrace) and the camera fits all four.

Every fighter fights with the standard's fighting kit (`worlds/standard/fighting/`), on the standard's fight page, which
every seat's controls switch to (`worlds/standard/contexts/fighting.puck`'s `fightingPlay`):

| Input (pad, keyboard) | What it does |
|---|---|
| Left stick or WASD, South or Space, left shift | Walk, jump (and the powered form's air jump) and run. A push into the trellis climbs it. |
| West, J | The light strike: a quick jab at chest height. |
| North, K | The heavy strike: a wide swing round the front with a long windup; the powered form's is the nova, a burst of light. |
| East, U | The grab: picks up the fighter, the globe or the pole it meets; with something held, the throw. |
| Left shoulder, I | The guard, held: a blow that meets it is blocked for a point, or parried when the guard went up just before it. |
| Right trigger, L | The evade: a quick step back that blows pass through. |

- **A hit.** The engine reports where each blow first meets a body (the tick's strikes), and the kit's rules grade it and
  take the damage off the fighter it met: a light strike 8, a heavy 14, a nova 20, a thrown globe or pole 12, and 6 more
  for a fighter in its powered form and 4 for one holding the pole. The struck fighter is shoved along its striker's
  facing and frozen for a moment: hitstop is the struck body's own clock (`fightTime`, `bodies.localTimeRate`), so
  everything else runs on. A guard blocks or parries, an evade lets the blow pass, and each strike's windup shows on the
  striker's body first (the lead leans into its back pods; Tallow draws its arm back, Cinder gapes, Gnat spreads its
  wings).
- **A grab and a throw.** A grab picks up what it meets, if the grabber can lift it (three times its own weight; Cinder
  is heavy, Gnat light), and the throw sends it forward and up. A thrown fighter flies and lands; a thrown globe or pole
  flies and wounds whoever it meets, its thrower the striker.
- **A knock-out and a round.** A fighter at no health is out until the round resets: its drive is held. A round ends when
  one fighter or none stands; the last standing wins it. Three seconds later every fighter stands at its spawn point at
  full health and every gem is back on its pad. A fighter that wins two rounds wins the match, and the next round starts a
  new one.
- **Gems.** Six gems lie on pads, three on the plaza and three on the terrace. The first fighter into a pad's reach takes
  its gem; two fighters in one reach in one tick take it once. A fighter holds at most three, and a hit on one that holds
  any knocks the last taken back onto its pad, where it stays out of reach for a second while the fighter is shoved clear.
- **The powered form.** A fighter that holds three gems spends them and changes form for twelve seconds: its kit, its look
  (with the form-transition and the halo attachment) and its blows follow, and the status panel counts the seconds down.
  When they run out it changes back, its blows return to their ordinary damage, and the gems stay spent until the next
  round puts them back.
- **The pole.** A staff with a lamp stands at the plaza's south end. A fighter that grabs it is armed while it holds it;
  thrown, it flies and wounds. A round's reset stands it at its pad again.
- **The globe.** A paper lantern globe rests on the plaza, a rigid body that a blow knocks flying along the striker's
  facing, or a fighter grabs and throws. Flying faster than four metres a second, it wounds whoever it meets.
- **The status panel** at the top of the screen reads the round, the last round's winner and each fighter's health, gems,
  seconds of power left and rounds won.

## How it is built

| File | What it holds |
|---|---|
| `lanternfray.puck` | The root: the gallery's set, the seats and spawn points, the court and the game. |
| `lantern.puck` | A library of the world's shared values: the court's measures and places, the colours, what each blow wounds for. |
| `arena.puck` | The court: floor, terrace, walls, trellis, lanterns, and the shutter with the rules that glide it. |
| `cast.puck` | The lead's two forms (the default character's unsuited form and mech suit on the kits `lantern-lead` and `lantern-lead-power`), three fighters' creations, forms and looks, the powered form's halo attachments and nova, and the avatar the standard player seats, with the menu its worn screen shows and its companion roster. |
| `rules.puck` | The game, over the cast it imports and refines: the standard's fighting kit and combat modules composed with this court's values, the gem and pole prototypes, the globe, the shared camera, the layouts that show it at every seat count and the status panel. |
| `dusk.puck` | The hour: the standard's day cycle held at golden hour. |
| `lanternfray-tests.puck` | The checks: `puck test worlds/concept/lanternfray/lanternfray-tests.puck --reproduce`. |

Every rule that another world could use is the standard's, as data a world imports and gives its values: the fighting
kit (`worlds/standard/fighting/`: the moves, and the rules that grade a blow, wound, push, hold the clock, grab and
throw), its controls (`worlds/standard/contexts/fighting.puck`), and `worlds/standard/combat/`: `match.puck`
(knock-outs and rounds over the kit's health), `gems.puck` (gems, taking them, knocking them loose and the powered form)
and `props.puck` (the weapon a fighter holds and throws, and the prop a blow knocks flying). The one shared view is the
standard's `groupCamera` over the four fighters' bodies.

## The benchmark route

The route `lanternfray-brawl` plays the lead through a brawl, for the frame bar
(`puck bench route --world worlds/concept/lanternfray --route lanternfray-brawl`, or `world.benchmark run lanternfray-brawl`
in a running World). It uses the standard walker ([benchmark.puck](../../standard/benchmark.puck)) on seat 1 and presses
each blow, grab and throw on its channel, so the fighting kit's rules do all the work. It poses nobody and begins where the
match's first tick stands each fighter. With `--seats 4` every seat walks the same points, which gathers the four fighters
at them. The shared camera frames all four whatever the route does.

| Chapter | The view | What moves |
|---|---|---|
| three gems on the plaza | The court at rest, then the lead taking the plaza's three gems | The shutter and its lamp; the third gem changes the lead into its powered form |
| the powered form's blows | The lead and the southeast fighter | A knocked globe, jabs and the nova, hits and their hitstop |
| the pole, grabbed and thrown | The plaza's south end | The pole grabbed, carried and thrown at the southeast fighter |
| two laps of the plaza | The plaza's edge, the lead at a run | The view follows the fighters' spread as the lead moves |
| the court at rest, every lamp lit | The whole court, still for fourteen seconds | The shutter's glide and every lamp |

## What is open

- The shutter's path is not drawn from its own motion. The play plan's predicted sweep of a whole moving part, and its
  presentation read, are open (the plan's readable interaction); until then the shutter's lamp shows the way it goes and
  nothing shows where it will be.
- The grab reaches at chest height, so a globe or pole lying on the floor is knocked about by a blow but not picked up; a
  grab that reaches for what it aims at is open.
- Foreground scenery can still cover a fighter the shared camera frames, which the camera's occlusion handling does not
  yet answer.
