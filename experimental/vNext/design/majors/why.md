# Asking why

**This page ends** when it stands in the compiler's [README](../../bootstrap/Compiler/README.md).

Every run repeats bit for bit, so the question "why is this 7 at tick 812?" has an answer, and hardly any language can give it.

```text
> puckc why worlds/nightshift Shift.broken --tick 2205
Shift.broken is 2 since tick 2205 (1 before)
  shift.puck:41   broken += 1                      in tick, at 2205
    because lamps[3].heat was 0                    since tick 2191
      lamps.puck:58   heat = max(heat - 180, 0)    heat was 140
  ...
```

**What to build**
- Play the world in the interpreter from its last save, or from the start with `--dice`, to the tick asked, without a trace. Then the last tick again with one: for each write to memory, the line, the value and what it was made from. When the field was last written earlier, go back to that tick (saves,
  or play again: it is quick; `Ticked` in `CallRecords.cs` plays 600 ticks in a second or two).
- The answer is a chain: the write, the condition that led to it, the values that it used, and where those came from, as far as it says something new. Judge what to leave out; a screen of it must be worth reading. `--deeper` for more.
- A name of a field, an element, a member; "never written" is an answer too. Two runs compared (`--against` another dice or an edited source): the first tick and line at which they part.

**How:** hooks in the interpreter beside `Calling`, `Chose` and `Turned`; the spans that Lowering keeps for `prices`. Your own file, `Products/Why.cs`. No new thing in the language, and nothing slower when it is not used.

**Take care of:** worlds with ports and asks (the recording holds what came from outside); a value from before the last migration; loops that write a place many times in one tick.

**Measure:** three real questions from the authors' reports: the ball that gained speed, the scoop that scored in a loop (`worlds/pinball/authoring.md`), the shelter that fell from 256 moths to 68 in one tick (Night Shift's history). Each answered by one command.
