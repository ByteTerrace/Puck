# Eleven major things, built side by side

**This page ends** when its eleven parts are built or dropped. What is true of each then stands in `spec/`.

The owner's aim (12-21): most of this built in one stretch, then tested and mended in the next, by people who are experts before they begin. An author
should be able to say things that they cannot say today, and what is written already should run faster.

| | Part | Who | Page |
|---|---|---|---|
| 1 | Things that come and go: populations | the 2060 | [populations](populations.md) |
| 2 | Things that take time: scripts that wait | `time`, on the 4070 | [time](time.md) |
| 3 | Facts that cross a function, and hold in a struct | the Steam Machine | [facts](facts.md) |
| 4 | Behaviour handed to a function | the Steam Machine | [behaviour](behaviour.md) |
| 5 | Loops that work on several elements at once | the Deck | [lanes](lanes.md) |
| 6 | One tick on several cores | `two-worlds`, on the 4070, after 5 | [cores](cores.md) |
| 7 | Code for the processor that runs it | `both-ends`, on the 4070 | [ends](ends.md) |
| 8 | The graphics card works, not only draws | `gpu-work`, on the 4070 | [gpu](gpu.md) |
| 9 | Asking why | `why`, on the 4070 | [why](why.md) |
| 10 | The compiler in Puck, its first part | `self`, on the 4070 | [self](self.md) |
| 11 | The same code for any type (added 09:14) | `any-type`, on the 4070 | [things](things.md) |

**What it is for:** [the gallery, crossings and very many players](for.md). Read it before your paper, and hold your part against it.

## First the paper, then the code

Nobody writes code before their paper is read. It takes ten to fifteen minutes and shows that you know the ground. Answer in your own words, from the
code and not from this page:

1. **The path.** One construct that is close to yours, through every stage that yours will pass, with `file:line` for each. (For 1: a state array of structs.
   For 2: `begin` and the state that it leaves. For 3: a parameter's range. For 4: a generic function's version. And so on.)
2. **What an author writes.** Three programs that show the feature at its best, one of them a piece of Night Shift or the pinball table written again, with
   the lines before and after. Two mistakes that they will make, each with the message that they get.
3. **What it becomes.** The same programs in what the compiler has today: Bound forms, PIR, or state layout. Say which stage expands it. Earlier is better:
   what is expanded in the checker works in the interpreter, in machine code, in shaders, in trials and in planting without another line.
4. **Files** that you will change, and for each shared one what you change there.
5. **How it can be wrong.** Three faults that you will plant, and the law that catches each. A rule that trusts something proved gets one that is wrong *by a little*.
6. **What this page has wrong**, and what you would decide otherwise. Say it now.

At most 900 words, programs apart. Then stop and hand it in. The lead reads all ten together, settles what meets, and says go.

## The ground

| Stage | Where | What to know |
|---|---|---|
| Text to tree | `Front/Lexer.cs`, `Parser.cs`, `Syntax.cs` | A new form also needs `Formatter.cs`, and `Symbols.cs`, `Rename.cs`, `Reference.cs` where it names something |
| Meaning | `Front/Checker*.cs` | `Checker.cs` declares (state, functions, headers); `.Statements`, `.Expressions`, `.Calls`, `.Loops`, `.Views` bind; `Flow` at the head of `.Expressions` holds what is proved at a point; `.Generics` makes versions |
| Checked form | `Front/Bound.cs`, `Types.cs` | 40 expressions, 11 statements. Reuse them before you add one: a new one is a case in Lowering, RangeWitness, Escapes, HeldPlaces and Usual |
| Machine-neutral code | `Lower/Lowering.cs`, `spec/pir.md` | Then `Inliner`, `Values`, `Unroll`, `Lanes`, `Carried`. PIR loops are structured and bounded |
| Reference run | the PIR interpreter | The judge of all machine code. What it cannot run, no law can hold |
| Machine code | `X64/` | `Tier.Low` and `Tier.Upper`; `Allocator`, `Emitter`, `Cost.cs` prices it |
| Shaders | PIR to SPIR-V, `spec/pir.md` §5, §6 | `Where.Shader` in the checker says what they may not do |
| Between modules | `Products/Interface.cs`, `Relied.cs`, `Front/Doors.cs` | What another module can see, and what makes it build again |
| Saves | `bootstrap/Formats/Layout.cs`, `Migration.cs`, `spec/layout.md`, `spec/plan.md` §6 | A live edit migrates state by these rules |
| Worlds | `Products/Compose.cs`, `LocalPlayer.cs`, `Serve.cs`, `src/node` | |

Learned here the hard way:
- **Kept bodies.** An edit checks only the function that it changed (`Checker.Kept.cs`). All that a body reads must be in its `Key`, and all that it makes in its
  module must be a `Deed`. `front/one-declaration` finds it within half a minute.
- **Trials.** `Quiet()` binds without a trace. Binding twice at each level is exponential (`front/lets-chains`).
- **Never refuse without a word.** `UnknownValue` without a message throws "refused without a word" on the first random program that meets it.
- **Ranges are trusted by everything after the checker.** `front/ranges-hold` runs drawn programs and holds each claim to the values. Add your kind of program and your
  plant there (`WitnessLaws.cs`, `RangeWitness.cs`, `Plants`). The back end has a bound of its own (`X64/Quotients.cs`, `Bound`).
- **std and the worlds must check with formulas split into one piece only** (`front/ranges`), so do not lean on the finest proof.
- **Fixed values:** `Fixed` in `Laws/ExtractionLaws.cs`: a program, its answer for n in 0..=9, or null where it is refused. Cheap, and run each time. Refusals: `FrontLaws.cs`.
- **Every code of a message** has its smallest program in `Explain.Codes.cs`. Wording: `spec/words.md`.

## What is settled

These meet in more than one part, so they are decided here. Argue in your paper, not in the code.

- **The words:** `where` for facts (3) beside its use for types; `fn(...)` as the type of a parameter (4); a block after a parameter list as the argument (4);
  `script` and `wait` (2). (1) proposes its own two: how a population is declared, and what names one of its members.
- **Everything is state.** A script that waits, a population, a name of a member: all of it is saved, replayed bit for bit, hashed, and carried by a live edit. Nothing
  lives in the node.
- **Nothing depends on the machine.** Lanes, cores and the end of the processor change the time and never a bit. The interpreter says what is right.
- **No cost where it is not used.** Images of std, node and worlds do not change by a feature that they do not use. That is your proof that you broke nothing.
- **An author never has to ask for speed.** 5, 6 and 7 need no word in the source.
- **Whose file:** `Types.cs` (1), `Interface.cs` (3), `Checker.Generics.cs` (4), `Lower/Apart.cs`, new, what steps of a loop touch (5; 6 uses it), `Tier.cs` and the stub's `Cpu` (7),
  the shader half of the checker (8). Others may add a case there, and say so.
- **Night Shift and the pinball table are the measure.** Each part is used in one of them before it is done, and says the lines and the time before and after.

## How it comes together

| When | What |
|---|---|
| Paper | read together; one answer to each |
| Building, about an hour | commits on your branch, small, as soon as a piece stands. Say at once when you need something of another part |
| Merging, by the lead | 3, 1, 2, 4, 5, 7, 8, 9, 10, then 6. Merge the tip when the lead says so, not on your own |
| Testing, two hours | each expert attacks a part that is not theirs, by writing programs that its author did not think of; random programs learn the new forms; then what was found is mended by its owner |

Work under the usual rules: builds and laws under a lease where there is one, small commits by explicit path, no records, no prices, no push to the shared branch, no window. Stop only
what you started, by its id. If a permission check refuses something, do not look for another way: say it.
