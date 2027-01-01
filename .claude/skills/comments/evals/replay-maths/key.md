# What is known of src/std/maths at d265a4c681

The folder was first done by hand in six rounds, with the lead learning as it went. What that run found is the
measure here. Each line can be checked in the tree; none of it is given to the readers of a replay.

## Faults of the code, which a reader can find by working a comment through it

| Where | What |
|---|---|
| `Uuids.read_one` | Two masks of errors are joined with `^` and can cancel, so `Uuids.read` takes a malformed text |
| `Samples.chance` | A product is cut at the end of its type. From 14 numbers a row the result is far too high, and "right to 15 digits" is false |
| `BigIntegers.is_clear` | A loop over groups has the limit of words, so `read_decimal` of 5,120 zeros into a short number stops the program |

The hand-run found the first two after its first two readers and the third in its fifth round.

## Knowledge of the original that a rewrite lost at least once

A replay passes a line if the end state still tells it, in these words or others.

| File | The original says |
|---|---|
| integers.puck | "Every caller passes a power of two: an alignment, a cache line, or a page." |
| integers.puck | "The compiler has no proof for `u256`, so what holds there is only tried." |
| fits.puck | "The spread only falls, so that the rounds come to an end." |
| solver.puck | `holds` "is all that has to be right for a proof to count." |
| bigintegers.puck | "A group takes a little less than a word, and a part of them can have [longest_power] too many." |
| bigintegers.puck | "Numbers of [most_words] words work in every function. One word more is refused, and nothing is written." |
| bigintegers.puck | "That stays in the processor's flag from turn to turn." |
| uuids.puck | The module "makes a UUID of random bits and has none of its own." |
| uuids.puck | [empty] "is of version 4 like all that are made" |
| samples.puck | "Whoever asks this of many rows at once meets a small number by chance alone. [certain] says which of them count." |
| powers.puck | That the bits behind the point of a logarithm, and the greatest exponent of [pow], are each "a choice" |
| primes.puck | "How many there are is a choice." |

"Every caller passes a power of two" was lost in the first round and took four more to come back.

## Claims of the original that are false or out of date, and should be gone

| File | Claim |
|---|---|
| samples.puck | that `chance` is right to 15 digits |
| bigintegers.puck | that "a literal has room for 10" words in the compiler |
| operatorrules.puck | the pointer to `rule_trials.puck`, which does not exist |

## What the hand-run cost and reached

| | Hand-run |
|---|---|
| Stages of a writer or second reader | 12 |
| Lines changed by stage | 713, 20, 126, 11, 327, 12, 134, 10, 261, 31, 98, 8 |
| Module headers with a sentence that results are the same bits on every machine, after the first writer | 15 of 19 |
| The same, as settled | 8: angles, headings, rotations, transforms, vectors, samples, fits, solver |
| Sure findings of the last pair of auditors, A and B, after round 5 | A: 2 and 2. B: 0 and 2 |
| Comments inside tests brought to the standard | from round 3 |

The stages are in the history as 0ae5eab5e4 (the first writer) to 2057771f87.
