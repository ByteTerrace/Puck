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

The pilot cycles through a rescue, a free fall, late ignition and a reversal.
Try these lines in the console while playing.

```puck
moon.launch(course = .reversal)
moon.dial(branches = 128, horizon = 500)
moon.lens(mode = 2)
moon.forecast
moon.wrong
```

Lens 1 plots the last 64 vertical remainders, blue for speed and amber for travel.
Lens 2 circles the best predicted endpoint. Each branch tries a timed burn until
ground contact or the horizon. `work` counts steps actually flown. The dial runs
independently of the lens. Return to `moon.dial(branches = 1, horizon = 30)` for coast alone.
The search gives in first: at horizon 600 a tick of the laptop with the least card takes 13 ms for 2,048 branches and
26 ms for 4,096, and a tick has 16.7.
Lens 3 shows the previous path and samples the command tape every five ticks.
Cyan includes a side jet, amber is lift alone. Lens 0 closes the instruments.

`twin` is a second world that flies the tape at 240 ticks a second and compares its place with the lander's to the last
remainder. `twin.report` counts how often. Since thrust stays the same within a tick, no rate may come to anything else.

A bright pink lamp means `moon.wrong` or `twin.report` has a first fault. The count keeps rising on
further failures. For motion checks numbers 0 and 1 are the real x and y axes.
Forecast branch i uses 2+2i and 3+2i. Tape fuel and free-fall checks give the command index.
`moon.digest` covers Flight. The whole-world hash also covers Look and console answer rows.
From the checkout root, `./worlds/moon/lenses.ps1` compares the four views at the same ticks.
`brake.replay` takes control of the rescue, rewinds and lands again from the retained tape.
