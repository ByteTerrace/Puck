# Things that take time

**This page ends** when scripts stand in [`spec/lang.md`](../../spec/lang.md).

"Open the door, wait two seconds, close it" is a counter, a flag and three `if` today; Night Shift and the pinball table are full of them. It should be three lines.

```puck
script knock(at: u32 in 0..doors) {
  open[at] = true
  wait 2 seconds
  open[at] = false
  wait until far(at = at)
  shut += 1
}
tick { if pressed and not knock.running { knock(at = near) } }
```

**What it means**
- A script runs up to its next `wait` and goes on from there in a later tick. `wait n` counts ticks, `wait n seconds` the world's rate, `wait until c` asks at each tick. Between two
  waits it is ordinary code of the module: it reads and writes state, draws, calls.
- Where it stands and what its locals hold is state: saved, hashed, replayed, carried by an edit. One instance of each script at a time; it can be asked `running` and told to `stop`. (Several at once
  belong to a population: write down how the two would join.)
- After a `wait` nothing is known of the state any more, for others have run. The locals keep their declared ranges.
- An edit that changes the script while it waits: say what happens to one that stands at a wait which is still there, and to one whose wait is gone. The author must be told, not surprised.

**How:** expand it in the checker into a state field (an enum of the places to stand, with the locals that live over that wait as its payload, which the language has) and a `match` that the tick runs at a fixed
place. Loops around a `wait` are the hard part: the paper shows one. No threads, no stack that is saved, nothing new after the checker.

**Take care of:** the order of several scripts and the tick; a script that starts itself; `return` in the middle; a `wait` inside a function that is called (refuse it, with a good message); the price of a tick
that only looks whether it is time.

**Measure:** the scoop, the ejector and the multiball of the pinball table, and the shift of Night Shift, written with it.
