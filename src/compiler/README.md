# The compiler

It takes modules, tells what is wrong with them, and makes programs of those that are right. It lies in this folder,
one folder for each part. The modules beside the folders are what the parts share: grammar, literals, ranges,
[PIR](../../spec/pir.md), its verifier and its interpreter.

```text
source -> tree -> READER -> core -> PROVER -> facts -> CHECKS -> STEPS -> PIR -> passes -> TARGETS -> link
                     |                 |                  |                |
                     '---- mistakes ---'------------------'                '-> verifier, interpreter -> constants
```

| Part | Folder | Reads | Writes |
|---|---|---|---|
| Reader | [`reader`](reader) | the tree | declarations and core: the program as it was meant, in the types of its source |
| Prover | [`prover`](prover) | core | facts: what a number can be, which checks hold, how often a loop turns |
| Checks | [`checks`](checks) | core, facts | lifetimes, effects and secrets, and at the end a look at the machine code for secrets |
| Steps | [`steps`](steps) | all of these | PIR, the form of the machine level |
| Passes | [`passes`](passes) | PIR | better PIR |
| Targets | [`targets`](targets), [`native`](native), [`web`](web), [`shaders`](shaders) | PIR only | code |
| Link | [`link`](link) | code | a program or a module of a running one |
| Prices | [`prices`](prices) | linked code | what it takes on a processor, and whether a line with `=>` pays |
| Tests | [`tests`](tests) | blocks | inputs for properties, and the smallest one that fails |
| Worlds | [`worlds`](worlds) | world files | the plan of a node |
| Whole | [`whole`](whole) | everything | the order of it all, the store, and the commands |

## Rules

- **One scale in a step.** Operands and result of a sum or a comparison count in one unit. Only the step `scale` converts,
  exactly. A number that is exact in the source is exact here, until the source itself wraps, saturates or rounds.
- **Not known is `none`**, never 0 and never the greatest number. Whoever gets `none` asks the check, refuses, or says
  that a fault of the compiler was met. A part that gives up says what and where.
- **A secret follows from what made the value**, not from the type of a value in the middle of code. `reveal` ends it.
- **A proof leaves a trace**: a `prove` in PIR in front of the step that rests on it. The interpreter refuses a false one.
- **No common desk.** A function takes the few things that it needs. It reads what another one declares and the summary
  that a part published of it, never its body. Callees come before callers, and a cycle of calls is one.
- **The reader never runs code.** `whole` reads an item, proves it, makes its steps, runs it, and goes to the next.
- **The unit of work is one function.** It writes into its own arena, and all is put together in the order of the source,
  so any number of cores gives the same bytes. No number in the output hangs on who came first.

## Passes

A walk over the code needs one of four reasons, else it is a rule in a walk that is there: the code changes its form; what
is asked comes from behind; a whole has to be known before its first part; a check may not believe what it checks.
Facts that help each other belong into one walk, since together they find what no order of two walks finds. No rule turns a
choice by a secret into a branch, drops an `erase` or gives another number.

A pass or an allocator is near linear. What it costs to compile and what it gains at the run stand side by side as two
counts, and what makes no code (`check`, `rename`, `ask`) never pays for it. A limit of a pass is set by an experiment:
one that is never reached goes, one that is reached often shows a poor algorithm, and only what lies between is tuned.

## Targets

x86-64, ARM64, WebAssembly and shaders are equals. Nothing in front of [`Targets`](targets/targets.puck) knows which
one it is for: what differs is a function or a number of its row. Each target answers each step of PIR in a `match` without
`else`, so a step that somebody adds is missing in all of them until it is written, and all give the same result to the bit.
The order of memory is what PIR says, and not what one processor happens to do.

## Mistakes

A mistake is told where it is met, with a code, a place, a sentence and where possible a fix. What it is about is *broken*
from there on, and nothing is told of what only follows from that. So one function can tell several mistakes.

This holds across modules. A mistake takes the code of the functions that it breaks and of no others: constants of other
modules still run what is whole, and what a whole function does with memory is still summed up for its callers. Of a
function that lacks a part, or calls one that does, nobody knows that. The memory check says nothing of such a function
and names it in one line.

## Prices

The price model runs linked machine code on a model of the pipelines of a processor ([`costs.puck`](prices/costs.puck),
[`pipelines.puck`](prices/pipelines.puck)), with the times of [`cores.puck`](cores.puck). [`weighed.puck`](prices/weighed.puck)
makes each side of a line with `=>` a function, passes and links it and has both priced
([reference](../../spec/lang.md#what-the-arrow-changes)).

## Lines with `=>`

[`upholding.puck`](whole/upholding.puck) decides which lines hold and marks their functions.
[`swaps.puck`](passes/swaps.puck) takes their right sides in front of the passes, where they pay.
What came of that shows in the steps and the code that `puckc ask` shows ([what a program uses](../puckc/README.md#what-a-program-uses)).

## Tests

Tests stand beside the code. "It makes itself" means that `puckc` made by itself makes the same bytes again, with the
passes, on any number of cores. A change of machine code is counted in instructions, frame accesses and bytes of that link.

The [cases](../../cases) are programs with their verdict, and `puckc explain` shows one for
each code. Where a case and the compiler differ, the [language reference](../../spec/lang.md) decides.
