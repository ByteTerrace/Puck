# A sentence that holds for every input

[`spec/lang.md`](../spec/lang.md) (Documentation) has `every` as it is: a sentence after a function, tried at its edges on each save. This says what it finds, and what a second step would add.

## What it finds

Every mistake of one kind, one at a time, in five functions of std: an operator for its neighbour, a number one off. 196 of them change what a function gives.

| | mistakes | the examples find | `every` finds | both together |
|---|---|---|---|---|
| `Boxes.crossed` | 42 | 30 | 38 | 40 |
| `Angles.sincos` | 60 | 57 | 53 | 57 |
| `Bits.ceil_power` | 14 | 10 | 14 | 14 |
| `Texts.number` | 27 | 14 | 25 | 25 |
| `Vectors.unit` | 53 | 32 | 33 | 39 |
| all | **196** | **143** | **163** | **175** |

So it does not replace an example where a function computes a curve. It does where code asks "less, or equal?": `ceil_power` and `number` have none any more. Their column is what the examples found that
they had.

- **It does not know what is right.** The author says it: by the way back, by a rule, or by a slow plain version. A loose sentence lets small mistakes through: 14 of the 21 that nothing found are in
  `unit`, in the rounding of the last digit.
- **A sentence has to be true at the ends too.** The first one for `crossed` took twice a way that has no double. A range says where it holds: `by: fixed64x2 in -1000000000..=1000000000`.
- **A better sentence does more than more inputs.** Four times as many found 36 mistakes in `crossed` for 35; another sentence found 38 with the same 400.

## The second step: blessed, not built

When asked (`puckc bless Bits`), or when a change lands, `puckc` would go through every input where there is a way to. The function is then *blessed*. Any other stays *tried*, with the number of inputs.
The compiler picks the way and names it:

| Way | When | In a trial |
|---|---|---|
| all of them | 32 bits or fewer go in | `spread3`: 4,294,967,296 inputs in 20 s on six cores |
| bit by bit | the code only moves and flips bits, so 65 inputs settle all 2^64 | `gather3`: 12 ms |
| range by range | the code gives one answer over a whole range | `ceil_power`: 2,081 ranges cover all 2^64, 0.4 s |
| by order | the code only compares its numbers and picks among them | not tried; would fit the boxes in the plane |

A blessing is one line in one file that nobody edits: the function, the way, the number, and a hash of its machine code, of all that it calls and of the sentence. While the hash stays, nothing runs again.
In these three functions 39 mistakes were planted, and none was blessed.

- **Only the first way runs every input through the processor.** The others prove what the code means, and run the machine code at the inputs that settle it. The line says which.
- **Most functions cannot be blessed.** Of the 70 in std that take numbers alone, 10 look as if they can be, and 7 more by order. The others stay tried, mostly because they multiply 64-bit numbers.
- **No shader can.** Each graphics driver compiles it anew.

It waits for generic maths: one sentence then serves a function for each type it is compiled for, and more of them take 32 bits or fewer.

## What others do that we do not

- QuickCheck has you write how to make an input of your own type. Here the type says it.
- Hypothesis draws new inputs each run and keeps its finds in a folder. Here one save gives one answer, and a find becomes a line of your example.
- Kani tries to prove everything, and can take minutes over one multiplication. Here what is not settled quickly is called tried.
