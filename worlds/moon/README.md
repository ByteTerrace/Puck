# Borrowed seconds

Pick up the gold surveyor and land between the two green lights. The pad is moving left.
Your best rescue is the one that returns the most fuel. Coast along the white dots.
The blue trail is where you've been, pink where the previous flight went.

| Keyboard | Controller | Action |
| --- | --- | --- |
| Left / right | Left stick | Fire a side jet |
| Space / up | South / stick up | Burn for lift |
| Q | West | Take back two seconds and fly from there |
| Enter | East | Start a fresh manual flight |
| E | North | Watch the pilot again |
| Shift | Either shoulder | Cycle instruments |

Watch the pilot until the surveyor is aboard, then take over with the jets.
The two bars under the fuel tank show vertical and sideways speed relative to the deck.
Brake left before you reach the pad. Start lifting as the vertical needle approaches
green and ease off if it rises again. Get both bars inside the white mark before touchdown.
The lamp at upper right turns gold on pickup, green on landing and red on a miss.

The side jet and lift share a valve. Fire both at once for the price of one.
Brake later to bring back more fuel. **BEST** counts only your own rescues.
**LIFT NOW** uses the remaining distance after braking to the speed limit.
At the ground, read which side you missed on or which speed was too high.
Press Q even after a miss to try the last two seconds again.

The pilot cycles through a rescue, a free fall, late ignition and a reversal.
Five seconds into a rescue it flies 512 possible approaches for up to 600 ticks each.
It picks a safe one by distance from the pad centre plus vertical speed at contact.
It brings home 174 fuel. Can you make 218?

## One flight, two clocks

Follow the white joints along the bottom. For each blue arch at 60 Hz, a second world,
`twin`, flies four gold arches at 240 Hz using the same command. Each gold height
shows the size of the vertical travel remainder after that quarter. **EXACT** counts
confirmed arrivals. A joint requires agreement on both axes, fuel and the command
checksum. The picture waits for those replies only for the trace. The ship responds
to your stick immediately.

Rewind starts a new tape from the retained commands. Twin flies up to 64 commands
per tick to catch up. Watch **NO LINK** clear and the trace fill again. A stale reply
also breaks the trace. **MISMATCH** and a pink lamp point to the first fault in
`moon.wrong` or `twin.report.wrong`. Further failures increase the count.

## Instruments

Try these lines in the console while playing.

```puck
moon.launch(course = .reversal)
moon.dial(branches = 128, horizon = 500)
moon.show(view = .paths)
moon.forecast
moon.wrong
twin.report
```

- `.carries` plots 64 vertical remainders, blue for speed and amber for travel.
- `.paths` circles the best predicted endpoint. The dial runs this extra search every
  flying tick, even with the view off. Each branch tries one timed burn until contact
  or the horizon. `work` counts steps flown. Try up to 4,096 branches and 600 ticks.
  Return to `moon.dial(branches = 1, horizon = 30)` for coast alone.
- `.tape` shows the previous path and samples the commands every five ticks.
  Cyan includes a side jet, amber is lift alone.
- `.none` closes the instruments.

`moon.plan` holds the pilot's choice. Its burn indices start at zero.
For motion faults numbers 0 and 1 mean x and y. Forecast branch i uses 2+2i and 3+2i.
Fuel and free-fall checks give the command index. The tape check names the prefix length.
Flight sums impulses and their time moments in i128. Twin compares raw speeds times
the rate and raw positions times twice the squared rate, each with its remainder,
after scaling both ships to the same denominator.

`moon.digest` covers Flight. The whole-world hash also covers Look, Regolith and console answer rows.
From the checkout root, `./worlds/moon/lenses.ps1` compares the four views at the same ticks.
`brake.replay` takes the stick on tick 421, lifts on 455, rewinds during the burn and
rescues with 218 left. Lifting one tick later with that side burn hits too hard.
On the next flight the controller leaves under thrust.
