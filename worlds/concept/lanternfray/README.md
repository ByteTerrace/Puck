# Lanternfray

A four-fighter arena brawl in a lantern court, a world of its own: the Moth's arena, where fighters are drawn to light.
Four local seats share one screen under one camera, each in a fighter of its own: the Moth, who leads the cast, and
Tallow, Cinder and Gnat. Boot it with `--world worlds/concept/lanternfray`.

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

Nothing in this world is taken from another world of this repository. It imports the standard's mechanisms and the Moth,
and sets every look value itself.

**The place is a courtyard at golden hour.** Dark indigo stone, a paler trim and a ring of lamp-light inlaid round the
plaza's middle; warm lamp-paper lit from within on posts at the corners and along the terrace; bamboo and brass. The
big masses at the distance the game is played from: indigo floor, amber lamps, pale paper screen. A fighter is told from
the floor by being lit: warm against the cool stone.

**The cast is told apart by silhouette before colour.**

| Fighter | Silhouette | Colours |
|---|---|---|
| The Moth | the gallery's pilot in her own body | her own |
| Tallow | tall, slender and straight: a candle in a long wax robe, a flame crest, thin long arms | wax white, rust trim, a lit flame |
| Cinder | low, wide and domed: a shell-backed brawler on six short legs, a small head between two mandibles | deep red shell, soot joints, vents lit from within |
| Gnat | small and light: a big-eyed head, two long antennae, a pair of paper wings, thin legs | teal and pale wings, lit eyes |

A fighter that wears its powered form gains a halo of light a hand over its head and a glowing belt; the Moth takes the
plate-by-plate form change into her mech suit, which her own look already plays.

## How it plays

Four seats play a match of rounds. Each seat stands at a corner of the court's diagonal (the Moth south-west and Tallow
south-east on the plaza, Cinder north-west and Gnat north-east on the terrace) and the camera fits all four.

| Input | What it does |
|---|---|
| Move (left stick, WASD), jump (south button, space), run (left shift) | Walk, jump (and the powered form's air jump) and run. A push into the trellis climbs it. |
| West button | The jab: a straight blow at chest height. |
| North button | The powered form's burst of light (nova). |
| Console `body.press mantle` | The low swing, which also throws the lantern globe. |

The three blows are the arena's stand-ins for the standard's fighting kit (cast.puck's `lanternJab`, `lanternSwing` and
`lanternNova`, the strikes lab's moves on the strike channels the lab uses). They are the only moves written here and are
replaced by the kit when it lands; the swing has no binding today, which the kit's own settles.

- **A hit.** The engine reports where each blow first meets a body (the tick's strikes), and the match's rules take the
  damage off the fighter it met: a jab 8, a swing 14, a nova 20, and 6 more for a fighter in its powered form and 4 for one
  armed with the pole. The struck fighter is shoved back along its facing (forward when met from behind) and frozen for a
  tenth of a second: hitstop is the struck body's own clock (`combatRate`, `bodies.localTimeRate`), so everything else
  runs on.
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
- **The pole.** A staff with a lamp spawns at the plaza's south end from a holodeck pool. The first fighter to its pad takes
  it and is armed for ten seconds; eight seconds after it is taken it stands again.
- **The globe.** A paper lantern globe rests on the plaza, a rigid body that a swing throws along the striker's facing.
- **The status panel** at the top of the screen reads the round, the last round's winner and each fighter's health, gems,
  seconds of power left and rounds won.

## How it is built

| File | What it holds |
|---|---|
| `lanternfray.puck` | The root: the gallery's set, the seats and spawn points, the court and the game. |
| `lantern.puck` | A library of the world's shared values: the court's measures and places, the colours, what each strike wounds for. |
| `arena.puck` | The court: floor, terrace, walls, trellis, lanterns, and the shutter with the rules that glide it. |
| `cast.puck` | The Moth's two forms and three fighters' creations, forms and looks, the powered form's halo attachments, the strike stand-ins and the avatar the standard player seats. |
| `rules.puck` | The game, over the cast it imports and refines: the standard's combat modules composed with this court's values, the gem and pole prototypes, the globe, the shared camera, the layouts that show it at every seat count and the status panel. |
| `dusk.puck` | The hour: the standard's day cycle held at golden hour. |
| `lanternfray-tests.puck` | The checks: `puck test worlds/concept/lanternfray/lanternfray-tests.puck --reproduce`. |

Every rule that another world could use is the standard's, as data a world imports and gives its values
(`worlds/standard/combat/`): `match.puck` (health, hits, hitstop, knock-outs and rounds), `gems.puck` (gems, taking them,
knocking them loose and the powered form) and `props.puck` (the weapon pool and the thrown prop). The one shared view is the
standard's `groupCamera` over the four fighters' bodies.

## What is open

- The fighting kit's moves replace the three stand-in blows, and with them come the grab and the thrown fighter, the
  timed defense and the evade. The prop is thrown by a swing; the standard's carry and the kit's release-and-launch give
  a fighter that picks it up and throws it.
- The shutter's path is not drawn from its own motion. The play plan's predicted sweep of a whole moving part, and its
  presentation read, are open (the plan's readable interaction); until then the shutter's lamp shows the way it goes and
  nothing shows where it will be.
- The keyboard has no binding for the strikes (the pad has).
- A thrown prop does not wound: no witness reports a rigid body's meeting with a fighter yet.
- Foreground scenery can still cover a fighter the shared camera frames, which the camera's occlusion handling does not
  yet answer.
