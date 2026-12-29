# Puck style standard

Write for any programmer, from an intelligent high school student who knows basic programming to an experienced engineer
from any language. Use one consistent voice across documentation, comments, diagnostics, tool output and commits, with
active voice, present tense and American English.

## 1. Keep every fact and every reason

This rule comes before all others. When you reword a text, list what the old one says, then check that the new one still
says each item: every condition, number, exception, unit and reason. "X, because Y" and "X, so Y" must not become "X", or
two sentences without the link between them. If two facts belong together, keep the word that joins them (`because`,
`so`, `unless`, `only if`, `at most once per ...`). If you do not understand a clause, keep it and ask.
If the text disagrees with the code, do not reword it: report a bug.

- Before (`src/std/collections/queues.puck:112`): `// The count first, so that nothing has to outlive the loop. It is no element, so a source in this queue reads the same.`
- Wrong: `// Update the count first. The count is not an element.` Both reasons are gone.
- After: `// Update the count first so that no value has to stay alive past the loop. The count is not an element, so [items] still reads the same values even if it is a view of this queue.`

Shorter is better only when nothing is lost. A special case that a caller can meet always stays.

## 2. Vocabulary

Use established programming terms in their accepted meanings; invent none. The table lists the words found most often.
The rule holds for every other word like them. Distinguish `bytes` from `elements`, `ticks`
from `frames`, and loop `iterations` from game `turns`.

| Replace in prose | Use instead | Replace in prose | Use instead |
|---|---|---|---|
| `turn` / `turns` (loop) | `iteration` / `iterations` | `way` / `choice` | `branch`, `path`, `case` / `conditional` |
| `behind` (order/offset) | `after`, `following`, `at offset` | `whole number` / `truth value` | `integer` / `boolean` |
| `in front of` | `before` | `letter` (in text) | `character` or `byte` |
| `lies` / `stands` (located) | `is`, `is stored`, `appears` | `mistake` / `mend` | `diagnostic`, `error` / `fix` |
| `says` / `tells` | `declares`, `reports`, `prints` | `room` (general prose) | `space`, `capacity`, `memory`, `buffer` |
| `gives` / `given back` | `returns` / `freed`, `released` | `stretch` / `meets` / `apart` | `live range` / `overlaps` / `disjoint` |
| `asks` / `question` | `checks`, `tests` / `condition`, `query` | `left open` / `work out` / `hangs on` | `generic`, `unresolved` / `compute` / `depends on` |
| `step` (IR) | `instruction` | `trial` / `anew` / `held against` | `test` / `again`, `rebuilt` / `compared against` |

Keep these Puck terms because each names a Puck concept (use `` `room` `` only for the allocator keyword). Use them as
they are in code comments and in the reference, which defines each once. Where text leaves the code (commit messages,
tool output, messages to players), prefer the plain words: "can never stop the program", not "can never fault".

| Puck term | Meaning | Puck term | Meaning |
|---|---|---|---|
| `world` | Isolated simulation with its own state and tick rate. | `population` | Fixed-capacity state collection (`[T; ..=N]`) that can run scripts. |
| `node` | Host program that owns memory pools, OS access, and worlds. | `seat` / `port` | Player input slot (`seat`) / request boundary to a world (`port`). |
| `tick` | One deterministic simulation step, distinct from a rendered `frame`. | `fault` | Runtime abort from a failed check, iteration limit, or `fault`. |
| `script` | State-machine routine that can `wait` across ticks. | `lane` | One element slot of a SIMD vector (use `vectorize`, not "run in lanes"). |
| `view` | Non-owning slice (`[T]` or `&[T]`) into an array or buffer. | `cell` | 64-byte raw atomic storage block (`cell`). |

- Before (`src/compiler/native/allot.puck:1`): `/// Gives each value of [Lir] code a place: a register, or a slot of the frame.`
- After: `/// Assigns each [Lir] value to a CPU register or a stack-frame slot.`

## 3. Doc comments (`///`)

1. **First sentence.** `puckc ask` displays only the first sentence in module listings, so it must stand alone in
   present tense, end with a period, and never start by repeating the item's name. (Choice: no repeated symbol name and
   no fragments—the signature appears directly above in `puckc ask`, a verb or complete sentence is easier for
   beginners to scan, and one rule fits `snake_case` functions and `PascalCase` types alike.) Start functions with a
   third-person singular verb (`Returns`, `Removes`, `Appends`; `Returns whether...` for booleans), start modules and
   types with a complete sentence (`A hash set stores...`), and state what fields, variants, and constants hold.
   - Before (`src/compiler/passes/guards.puck:74-75`): `/// Makes two loops of each small one of [c] without another in it that asks something in each turn whose answer no turn changes. Nothing is asked in either then, and what stands in front of them asks once. Returns whether there was one.`
   - After: `/// Splits each small innermost loop in [c] whose condition does not change across iterations into two loops guarded by one test before both, returning whether any loop changed. Neither copy re-tests the condition.`

2. **Body and examples.** Write follow-up details in short paragraphs rather than fixed `Errors:` or `Panics:` headings
   (Puck reports failure with `bool`/`T?`, so plain paragraphs avoid empty headings). Document units, rounding, special
   values, capacity, side effects, and failure conditions; omit internal algorithms. Say when a result is `none` or
   `false`, and what is unchanged then. Before you finish a new comment, try the smallest inputs against it: an empty
   view, a count of 0, both ends equal, the greatest number. If the result surprises, say so in the comment. Link names in scope as `[name]`
   and quote code in backticks (`spec/lang.md#documentation`). Put runnable `example` and `property` blocks next to
   code instead of snippets on every public item (checked tests stay accurate; add an indented snippet in `///` only on
   modules or non-obvious APIs).
   - Before (`src/compiler/reader/addressing.puck:231-233`): ``/// Tells `E020` at [node] if a cell begins at the address [at], or so many bytes before it, and [bytes] of [type] go past its end. Only an address of which this function shows that is known: one that it was given, or read, can be any.``
   - After: ``/// Reports `E020` at [node] if [bytes] bytes of [type] starting at [at] extend past the 64-byte cell containing [at], returning `true` when reported. Checks only addresses traced to a local cell; parameters and loaded pointers are treated as unknown.``

## 4. Implementation comments (`//`)

Use `//` only to explain **why** a bound, ordering, invariant, or workaround is required, including the short proof or
counterexample that prevents someone from undoing it. Delete comments that restate the code (`// Lines of text.` above
`struct Lines { text: [u8] }` in `src/compiler/passes/polishing.puck:69`), and move caller-facing guarantees to `///`.

- Before (`src/compiler/passes/freeturns.puck:118-119`): `// What a loop or a branch within the turn hands on is the turn's own too, and another number in each: taken for one that no turn changes, the count of an inner loop that goes down fell out, and its turns looked free.`
- After: `// Values carried by an inner loop or branch vary per outer iteration; treating them as constant across iterations canceled out a decrementing inner counter and falsely marked the outer loop independent.`

## 5. Diagnostics, tool output, and player messages

1. **Diagnostic structure.**
   - **Summary line (`problem`)**: Name the operation, object, and mismatch on **one line with no final period**,
     starting with a capital letter unless it begins with backticked code. (Kept from `spec/words.md`; `cases` compare
     message text and sentence case reads naturally after `: ` for beginners.) Quote code in backticks; use the
     author's names, exact ranges, and units. Never put a fix in the summary.
   - **`note:`**: Evidence, context, and facts as complete sentences ending with a period. A missing proof states
     `cannot prove`, even when a counterexample looks plausible.
   - **`help:`**: One actionable imperative sentence ending with a period. Do not ask questions (`Did you mean ...?`
     changes to ``Use `...` instead.``; direct instructions tell beginners what to do, and existing `"Did you mean"`
     cases must update with the change).
   - Before (`src/compiler/reader/cycles.puck:699`): `` "`{a}` keeps its caller, since it does more behind the call of `{b}`\nnote: Without a `depth` every call is a tail call.\nhelp: Give back what the call gives, or add `depth`." ``
   - After: `` "`{a}` cannot tail-call `{b}` because work runs after the call\nnote: Every recursive call without `depth` must be a tail call.\nhelp: Return the result of `{b}` directly, or add a `depth` limit." ``
   - Before (`src/compiler/reader/conforming.puck:67`): `` "Unknown interface `{a}`\nhelp: Did you mean `{b}`?\nsuggestion: {b}" ``
   - After: `` "Unknown interface `{a}`\nhelp: Use `{b}` instead.\nsuggestion: {b}" ``

2. **Edits** (kept from `spec/words.md`; `cases` and `--fix` depend on these exact tiers). The author decides
   permissions, overflow policy, and data loss (never `fix`).

   | Edit (`src/compiler/said.puck`) | Promise |
   |---|---|
   | `fix` | Preserves meaning and qualifies for automatic application (`--fix`). |
   | `suggestion` | May change behavior; the author chooses. |
   | `placeholder` | Illustrates a possible edit in JSON only. |

3. **Tool output (`puckc`).** Prefix errors with `puckc: ` followed by a lowercase clause naming the failed action,
   target, and cause without dialect. Keep command help in active present tense. If a check could not finish, say so and
   give the count and the names.
   - Before (`src/puckc/overwriting.puck:71-73`): ``"puckc: No files changed: these lie outside of `" ... "`, where alone this may write:\n"``
   - After: ``"puckc: no files changed: these paths are outside the allowed output directory `" ... "`:\n"``

4. **Player messages.** Tell players what happened to their game and saves, and what to do next, in plain everyday
   sentences. Put error codes, file paths, and technical details in the log.
   - Before (`src/host/installs.puck:741`): `"Another version of Puck has played here. Nothing was changed.\nStart the game with that Puck.\n"`
   - After: `"This save folder was written by a different version of Puck. Your saves were not changed.\nStart the game with that version.\n"`

## 6. Naming

Follow the conventions established in `src/std/collections`:

- **Modules and types**: `PascalCase` nouns. Use plural names for collection modules (`Lists`, `Maps`, `Sets`, `Queues`)
  and singular names for their primary types (`List`, `Map`, `Set`, `Queue`).
- **Functions**: `snake_case`. Use imperative verbs for actions (`push`, `pop`, `remove`, `swap_remove`,
  `remove_where`, `clear`, `reserve`), `from_`/`to_` for conversions, and nouns without `get_` for cheap accessors
  (`count`, `capacity`, `used`, `first`, `last`), reserving `get` for keyed or indexed lookup returning `T?`. Avoid
  non-standard abbreviations.
- **Parameters**: `snake_case`, chosen to read naturally at named call sites (`to`, `from`, `of`, `into`, `index`,
  `key`, `value`, `item`, `count`, `predicate`).
- **Booleans**: Use `is_`, `has_`, `can_`, or a third-person singular verb (`is_empty`, `is_subset`, `can_undo`,
  `contains`, `intersects`) on functions, fields, and locals. Avoid bare ambiguous adjectives or dialect verbs (`open`,
  `sound`, `turns`, `writes`, `lies`).
- Before (`src/compiler/facts.puck:96`): `fn lies(f: &Facts, c: &Edited.Code, value: u32, range: Bounds.Range)`
- After: `fn set_range(of: &Facts, code: &Edited.Code, value: u32, range: Bounds.Range)`

## 7. Commit messages

Write a one-line **subject** in imperative mood (`Fix ...`, `Add ...`, `Vectorize ...`), aiming for 50 characters (max
72), with no final period and an optional `area: ` prefix (`native: `, `collections: `, `puckc: `). (Choice: imperative
mood matches Git and forces a concrete verb stating what applying the commit does.) For any non-trivial change, add a
blank line and a **body**: describe the current problem in present tense, then what the change does and why, and name a case that
fails without it. The body of a landing also says what was verified, what still fails, and what was not run.

- Before (`git log` `7e03dc39df`, `src/compiler/native/knownways.puck`): `A jump past a question at the end of a turn takes the step of the counter along, so a short loop asks once, and leaves it out only where the way surely leaves the loop`
- After:
  ```text
  native: carry counter update when jumping past loop-end test

  A jump past the loop-end condition currently drops the counter increment,
  forcing short loops to test twice. Carry the increment across the jump and
  omit it only on paths guaranteed to exit the loop.
  ```
