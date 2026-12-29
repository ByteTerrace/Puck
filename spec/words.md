# Puck style standard

Write for any programmer, from an intelligent high school student who knows the basics to an engineer from any
language. Use active voice, present tense and American English everywhere, from comments to commits.

## Keep every fact and every reason

This rule comes first. List the original conditions, numbers, units, exceptions, effects and reasons. Point to each
in the revision. Keep the links between them, including “because”, “so”, “unless”, “only if” and “at most once per”.
Cut words only if every item survives, including special cases. If you cannot explain a clause, keep it and ask.
Check the promise against the code. Report disagreements and preserve the intended contract.

In the examples, join wrapped comment lines with a space and omit the repeated comment marker.

- Before (`src/std/collections/queues.puck:112–113`) `// The count first, so that nothing has to outlive the loop. It is no element, so a source in this queue reads the same.`
- Wrong `// Update the count first. The count is not an element.` Both reasons disappear.
- After `// Update the count first so no value needs to stay live past the loop. The count is separate from the elements, so updating it leaves [items] unchanged even if it views this queue. Overlapping reads can still see earlier element writes.`

## Vocabulary

Use the established term for what the code counts, tests or changes.
Distinguish bytes from elements, ticks from frames and loop iterations from game turns.
Apply each replacement only in the stated sense. Keep literal names, commands and case markers such as `// says`.

| In prose | Use in this sense | In prose | Use in this sense |
|---|---|---|---|
| `turn`, `turns` of a loop | iteration, iterations | `way`, `choice` in control flow | path or branch, conditional or selection |
| `behind` in a sequence or address | after, at a byte offset of … from … (for bytes) | `in front of` in a sequence | before |
| `whole number`, `truth value` as types | integer, boolean | `letter` as a unit of text | byte, code point or character as appropriate. Keep “letter” for alphabetic characters. |
| `lies`, `stands` at a location | is, appears, is stored | `mistake`, `mend` | error for the defect, diagnostic for the report, fix for the correction |
| `says`, `tells` | declares in source, reports a result, prints text | `room` for storage | space, capacity, memory or buffer. Keep `room` for the built-in or a place in a game. |
| `gives` a result, `given back` (resource) | returns a result, released | `stretch`, `meets`, `apart` in liveness analysis | segment of a live range, overlaps, disjoint |
| `asks`, `question` | tests, condition for a branch. Use request or question for a port call. | `left open` | generic (for a type, constant or function parameter) |
| `work out`, `hangs on` | compute, depends on | `step` in intermediate code | instruction when it denotes one. Keep `step` for the named operation. |
| `trial` in testing, `anew` | test run, again (rebuilt only for a rebuild) | `held against` in a comparison | compared with |

Keep the following terms in their Puck senses. For players, describe the effect. A fault during a world tick stops that
world at its last completed tick. Other worlds continue.

| Term | Meaning | Term | Meaning |
|---|---|---|---|
| `world` | Simulation with its own state, tick rate and budget. Worlds share no mutable state. | `population` | Fixed-capacity collection `[T; ..=N]` with IDs for live members. Local populations and inner populations cannot run member scripts. |
| `node` | System-specific program that manages pools, devices and worlds. | `seat` | Named world input for commands. A seat can have several player places or carry data such as datagrams. |
| `tick` | One deterministic simulation step with sealed input. | `port` | World input that samples another world's exported state field or requests a call to an exported function or script. |
| `script` | Module routine that can suspend across ticks with `wait`. | `fault` | Failure that interrupts execution, for example an explicit `fault` or an exceeded loop bound. Without protection the process exits. |
| `view` | Non-owning access to elements, read-only (`[T]`) or writable (`&[T]`), also with fixed length. | `lane` | One component of a vector. A loop can process several iterations in parallel across lanes. |
| `cell` | Writable 64-byte block aligned to 64 bytes. The host zeroes it at mapping and owns it until unmapping. | | |

- Before (`src/compiler/native/allot.puck:1`) `/// Gives each value of [Lir] code a place: a register, or a slot of the frame.`
- After `/// The register allocator assigns each live [Lir] value to a CPU register or a stack frame slot.`

## Doc comments

Use `///` for modules, interfaces, exports, interface functions and exported members, variants and state fields.
Make the first sentence stand alone. Can a caller choose the operation from its signature and that sentence?
`puckc ask Module` shows the module comment and lists exports with signatures and summaries. For each summary
it joins ordinary wrapped lines. The first remaining newline or period followed by a space ends the summary.
If neither occurs, it shows the whole comment. Avoid abbreviations that cut the summary short.

End with a period. Avoid opening with the name already in the signature.
Start function summaries with a third-person verb (`Returns`, `Removes`, `Appends`, `Returns whether` for predicates).
Give modules and types a complete sentence. Say what each field, variant or constant represents.

- Before (`src/compiler/passes/guards.puck:76–77`) `/// Makes two loops of each small one of [c] without another in it that asks something in each turn whose answer no turn changes. Nothing is asked in either then, and what stands in front of them asks once. Returns whether there was one.`
- After `/// Splits each eligible small innermost loop in [c] into two copies by testing a loop-invariant condition once before the loop instead of on each iteration. Neither copy repeats that test. Returns whether it split any loop.`

Use short paragraphs for details. Include units, rounding, special values, capacity, side effects and failure
conditions where they apply. Say when a call returns `none` or `false` and what changes or stays unchanged.
Describe any fault. Keep implementation details that callers need. Try an empty view, zero, equal endpoints and
the largest legal input. State the result at each boundary where it changes.

Link names in scope as `[name]`, `[Module.name]` or `[Module.Struct.member]` in either kind of comment. Backticks
and a following `(` suppress resolution. In `///`, link or backtick names containing `_` unless all capitals.
Put runnable `example` and `property` blocks beside the code. Add an indented snippet to a module or operation
when the reader needs to see how to call it.

- Before (`src/compiler/reader/addressing.puck:231–233`) ``/// Tells `E020` at [node] if a cell begins at the address [at], or so many bytes before it, and [bytes] of [type] go past its end. Only an address of which this function shows that is known: one that it was given, or read, can be any.``
- After ``/// Reports `E020` at [node] and returns `true` if it traces [at] to a cell and the byte offset plus [bytes] for [type] exceeds 64. It recognizes the cell address or the address of its first element, directly or through up to 15 constant offsets. Returns `false` otherwise, including for parameters, loaded addresses and incomplete traces.``

## Implementation comments

Use `//` to explain why a bound, ordering, invariant or workaround matters. Keep the short proof or counterexample
that prevents someone from undoing it. Put caller guarantees in `///`. Delete restatements such as
`// Lines of text.` above `struct Lines { text: [u8] }` in `src/compiler/passes/polishing.puck:72–73`.

- Before (`src/compiler/passes/freeturns.puck:105–106`) `// What a loop or a branch within the turn hands on is the turn's own too, and another number in each: taken for one that no turn changes, the count of an inner loop that goes down fell out, and its turns looked free.`
- After `// Parameters of nested loops and branches belong to the outer iteration and can vary between iterations. Treating them as invariant dropped a decreasing inner counter from the analysis and made dependent outer iterations look independent.`

## Messages

- **Problem (`problem`).** Name the operation, object and mismatch on one line without a final period. Start with a capital
  letter unless code comes first. Quote code in backticks. Use the author's names, exact ranges and units.
- **`note:`** Give evidence or context in complete sentences ending with periods. Say “cannot prove” for a missing
  proof, even when a counterexample looks plausible.
- **`help:`** Put the next action or choice here. Use one imperative sentence ending with a period.
  Keep uncertainty explicit when a spelling match only suggests what the author meant.

- Before (`src/compiler/reader/cycles.puck:699`) ``"`{a}` keeps its caller, since it does more behind the call of `{b}`\nnote: Without a `depth` every call is a tail call.\nhelp: Give back what the call gives, or add `depth`."``
- After ``"`{a}` must keep its frame because it has work after calling `{b}`\nnote: Every call on a cycle without `depth` must be a tail call.\nhelp: Return the result of `{b}` directly, or add a `depth` limit."``
- Before (`src/compiler/reader/conforming.puck:67`) ``"Unknown interface `{a}`\nhelp: Did you mean `{b}`?\nsuggestion: {b}"``
- After ``"Cannot implement unknown interface `{a}`\nhelp: Use `{b}` if you meant that interface.\nsuggestion: {b}"``

**Edits.** Leave permissions, overflow policy and data loss to the author. Never mark those choices `fix`.

| Edit | Promise |
|---|---|
| `fix` | Preserves meaning and qualifies for `puckc check --fix`. |
| `suggestion` | May change behavior. The author chooses. |
| `placeholder` | Illustrates an edit. JSON includes it. Plain diagnostic output omits the edit. |

The least trusted edit sets the level for the group. `--fix` skips files with `// says` and can skip conflicting edits.
The case directive `// edits mend it` applies non-overlapping edits at all three levels, including placeholders.
`// says` matches diagnostics by file, start line and code. It checks the edit level or `no edit` only when specified.
Each quoted fragment must occur in the problem, note, help or text for another location. Update affected expectations
when changing a message. Check punctuation yourself unless a case explicitly tests it.

**Tool output.** Start new `puckc` error messages with `puckc:` followed by a space and a lowercase clause naming the failed action,
target and cause. Keep command help active and in the present tense. Report unfinished checks as failures.
Give the count and names of unchecked items when known. Say what remains unknown.

- Before (`src/puckc/overwriting.puck:71–73`) ``Shell.warn("puckc: No files changed: these lie outside of `")``, `Shell.warn(m.within)`, ``Shell.warn("`, where alone this may write:\n")``
- After ``Shell.warn("puckc: no files changed because these paths fall outside the only directory where this command may write, `")``, `Shell.warn(m.within)`, ``Shell.warn("`:\n")``

**Player messages.** Say what happened to the game and saves and what to do next. Put codes and technical
details in the log. Include paths when players need them to recover their files.

- Before (`src/host/installs.puck:741`) `"Another version of Puck has played here. Nothing was changed.\nStart the game with that Puck.\n"`
- After `"Another version of Puck wrote files here. This attempt changed nothing.\nStart the game with that version.\n"`

## Naming

See `src/std/collections` for `Lists`, `Maps`, `Sets`, `Queues` and how `Queues.get` documents invalid indices.

- Use `PascalCase` nouns for types and modules. Pair plural collection modules with singular types (`Queues.Queue`).
- Use `snake_case` for functions and parameters. Use imperative verbs for actions (`push`, `remove_where`, `reserve`),
  `from_` or `to_` for conversions and nouns for accessors (`count`, `capacity`, `first`). Reserve `get` for indexed
  or keyed lookup returning `T?`. Name parameters for their roles in calls (`to`, `from`, `of`, `index`, `key`, `item`).
- Name predicates and boolean fields and locals with `is_`, `has_`, `can_` or a third-person verb (`contains`,
  `intersects`). Keep action verbs when a boolean reports success, as in `Queues.push`.

- Before (`src/compiler/facts.puck:96`) `export positional fn lies(f: &Facts, c: &Edited.Code, value: u32, range: Bounds.Range)`
- After `export positional fn set_range(facts: &Facts, code: &Edited.Code, value: u32, range: Bounds.Range)`

## Commit messages

Write a one-line imperative subject naming the action (`Fix`, `Add`, `Vectorize`). Aim for 50 characters and
use at most 72 including any `area: ` prefix. Omit the final period. For nontrivial changes, leave a blank line and
describe the problem, change and reason. Name a case that fails without it. For landings, report passes, failures and omissions.

- Before (`git show 7e03dc39df`, `src/compiler/native/knownways.puck`) `A jump past a question at the end of a turn takes the step of the counter along, so a short loop asks once, and leaves it out only where the way surely leaves the loop`
- After
  ```text
  native: Carry the counter update past the loop test

  A counter update blocks a jump past a loop-end test whose result
  we already know. Carry the update with the jump so a short loop
  tests once. Omit the update only on a proven exit from the loop.
  In meets(false, false), the continuing path must update the
  counter and jump to the loop head. The exit path skips the update.
  ```
