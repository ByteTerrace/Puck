# Second reading of eleven findings (group first-language)

Read at 3df08eb335: its `spec/` by `git show` ("original" below), the code in this worktree. Small probes were run with `bootstrap/seed/puckc.exe check` only, from `<scratch folder of the reader>\first-language\`. They are named where they decide something. The seed (e980f77fbf) is a little older than the sources, so each probe was held against the source too. No suite ran, no world was composed or played.

### L2 · Introductory syntax conflicts with language rules
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: `spec/syntax.md:88,90,142` (same words in the original); original `spec/lang.md` §1, §4, §6; `cases/refused/S010-1.puck`; `src/compiler/checker/copies.puck`; probes `syn/a.puck`, `syn/b.puck`, `syn/c.puck`
- Reasoning: All three entries are wrong or too broad. Probed: `let c = 'a'` then `c * 1000 == 97000` holds, so `'a'` is no `u8`. `a and b or not c` is refused with S010. `b = a` of a struct with an array copies it. Of the third entry "or returned" is right (T011), so only "not copied" falls.
  Against Medium: nothing goes wrong silently. S010 comes with an automatic fix, a literal still fits wherever a `u8` is due, and the third entry only makes somebody avoid an assignment.
- Recommendation: The audit's is right. It is three words of `syntax.md`, no decision: "`'a'` is a number (97)", `(a and b) or not c`, and "is not returned, and is passed by address".

### L3 · Arrays inside seat records
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: original `spec/lang.md:117`; original `spec/input.md` §7 (table of seats, `NOD03`); `src/compiler/worlds.puck:443-455`; `src/compiler/interfaces.puck:298-301`; `src/std/input/textinput.puck:18-19`; `src/std/datagrams.puck:21-26`; `cases/seat-with-arrays.puck:1`
- Reasoning: `is_given` lets `.place` (arrays) through, and the case says so in its first line. The audit missed that two of the five seats of `input.md` hold arrays: `TextInput.Text` too. So this is a plain contradiction and no ambiguity: no design rule against arrays exists anywhere in the code.
  The second half of the audit's consequence (which types a live device fills) is already settled by `input.md`: "Only recordings admit other seat types (`NOD03`)".
- Recommendation: Drop the words "array-free" from §3 and link the table of `input.md` §7. The audit's alternative, to enforce the restriction, would refuse two of the engine's own seats.

### L5 · Recursion through a function table
- Verdict: partially upheld
- Confidence: high
- Severity: Low -> Low
- Sources: `src/compiler/checker/recursion.puck:169-179, 219-230`; `src/compiler/checker/tell_types.puck:14-20, 75-79`; `src/compiler/checker/tell_recursion.puck:11-22, 52-56`; `src/compiler/checker/checker.puck:522-526`; `cases/tables-that-come-back.puck`; probes `rec/r.puck`, `rec/t.puck`
- Reasoning: Stands: the depth is doubled, and the limit for formulas through a table is 32,768 where `lang.md` says 65,536. Probed: `n in 0..=32767` passes, `n in 0..=32768` does not.
  Falls: "The checker emits `E017`". It stops with "CHK01: The checker stops, which is a fault of puckc ... not proved". `Recursion.hold` runs after all bodies and calls `TellTypes.stop`, whose `start` says nothing there. Its neighbours use `final_fault`. So the text of E017 at line 175 is never shown, and no case asks for it.
  Of the cited cases `recursive-choice.puck` is about a type from a list and has no table. The right one is `tables-that-come-back.puck`.
- Recommendation: Mend the message first (`final_fault`, with a case under `cases/refused/`). Then one sentence in "Functions in constants" is enough. Rejecting only what exceeds 65,536 calls of the author's own functions would need twice the stack, so documenting is right.

### L6 · When view equality needs the library
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: original `spec/lang.md:922-924`; `src/compiler/checker/alike.puck:31-34, 98-137, 186-206`; `src/compiler/checker/places.puck:43-57`
- Reasoning: The thresholds are as the audit says: 32 bytes where a length is known, 128 where the type of either side says it. The rule is too strict in both halves: `[u8; 64] == [u8; 64]` needs no `Views.equal`, and neither does `word == "or"` for a `word` of variable length, the example at the head of `alike.puck`.
  Too strict is the harmless side: whoever follows it has `Views` among the inputs and loses nothing. The module is among the standard ones that `puckc` brings. The revision already mended the link, which led to `wordwise.puck`, where none of this is.
- Recommendation: Simpler than the audit's: "The compiler may call `Views.equal` for this, so that module has to be among the inputs", without a threshold.

### L7 · Population capacity differs by a factor of eight
- Verdict: upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: original `spec/lang.md:1028`; `src/std/contracts/measures.puck:13, 118-143`; `src/compiler/checker/expressions.puck:874, 960, 1094-1103`; `src/compiler/checker/types.puck:539-544`; `src/compiler/checker/peopled.puck:210-227`; `src/compiler/layout_writer.puck:326`; `src/std/contracts/layouts.puck:132, 639`; probes `pop/p131073.puck`, `p1048576.puck`, `p1048577.puck`
- Reasoning: Counted: `1 << 20` = 1,048,576 = 8 x 131,072. Checker, layout writer, layout reader and migration all take that one constant, and nothing on the way has a smaller one. Probed in a world: 131,073 and 1,048,576 pass, 1,048,577 is refused with R008 "a constant count in `1..=1048576`". 131,072 is the number of BYTES of the occupancy bits of a full pool (2^20 / 8), which may be where the number came from.
  Against Medium: the page promises less than there is, so no program that follows it breaks, and the compiler names the right limit. The tool that refuses such a layout is supposed: `layout.md` §3 states no such cap, and `Layouts` takes the constant.
- Recommendation: Write 1,048,576. "Agreeing on one limit shared with the layout library" is done already, so no decision is open.

### L8 · Borrowed views at the world input boundary
- Verdict: upheld (and what the audit left open is so, as far as `check` and the sources show)
- Confidence: high for what is accepted, medium for the effect at run time (read, not run)
- Severity: High -> High, for another reason than the audit's
- Sources: original `spec/lang.md:1064-1069, 1317`; `src/compiler/checker/feeds.puck:119-124`; `src/compiler/worlds.puck:480-484, 1135-1143`; `src/compiler/composer.puck:607-614`; `src/node/plans.puck:972-984, 1004-1012`; `src/node/scheduler.puck:1547-1582`; `src/puckc/running.puck:1144-1185`; probe `data/probe.puck`
- Reasoning: The conflict of texts is real and by itself Low: "Data" is the special rule beside a general sentence.
  The High part is the code. `is_bytes` asks only for a plain type of one byte. Probed: a world with `data map` bound to `input map: [u8 in 0..=3]`, and others to `[bool]` and `[i8]`, passes `check`, with `for c in map { grid[c] = table[c] }` and no `else`. `is_data` asks only for a view, the composer drops the type, and `show` hands over the address and length of the file as they are. No step looks at a byte.
  So a player's file with a byte 255 breaks a proved range, and the write behind it, which has no check, lands outside of `grid`. An example cannot show it, since there the values are drawn from the type.
- Recommendation: Refuse all but a `u8` without a range in `Feeds.typed` (kind `.u8`, no declared limits). The message of T009 already says "an input of the type `[u8]`". Then add "but for `data` and the arrays of a port" to the general sentence. No decoding of other types.

### L9 · Upper limit on waits
- Verdict: upheld
- Confidence: high
- Severity: Low -> Low
- Sources: original `spec/lang.md:1087`; `src/compiler/checker/statements.puck:3351-3397`; `src/compiler/checker/scripts.puck:38-40, 180, 216-228, 462-474`; `src/compiler/checker/tell_ranges.puck:184-200`; probes `wait/w.puck`, `wait/v.puck`, `wait/u.puck`
- Reasoning: The limit of 4,294,967,295 ticks is there and in no page. `wait 4294967296` gives T002, not the message that the audit cites, which is for seconds.
  The audit missed the limit that people meet. A module does not know its rate, so seconds are checked at 50,400 ticks each: the most is 85,217 seconds, under 24 hours. Probed: `wait 86400 seconds` is refused (R015) also in a source whose only world has `rate 60`, where it is 5,184,000 ticks.
  The message states the limit and what to write, so Low stays.
- Recommendation: Document both numbers, the one in seconds first. Better: work seconds out as `u64`, as the deadline is one, and only `ticks_left` stops at the greatest `u32`, as it does already (`scripts.puck:470-473`).

### L10 · Effects of pause across targets
- Verdict: partially upheld
- Confidence: high
- Severity: Low -> None
- Sources: original `spec/lang.md:978`; original `spec/pir.md:202`; `src/compiler/selection.puck:4146-4147`; `src/compiler/interpreter.puck:1982-1985`; `src/stub/team.puck:426-428`
- Reasoning: Falls: that `lang.md` promises to give the core "to another thread". Its words are "leaves its core to the thread beside it", which is the second hardware thread of the core. `team.puck:426` says it out: "A thread beside this one on its core has all of it meanwhile". That is what PAUSE does. It promises no yield and no particular thread, so there is no ambiguity of scheduling.
  Stands: "lets a little time pass" has no exception there, while `pir.md` says "(interpreter, WebAssembly: no time)". The exception is documented, only not linked. One place in the sources calls it, and that relies on no time.
- Recommendation: A link to the row of `pir.md`. No decision.

### L11 · Ownership on resize
- Verdict: partially upheld
- Confidence: high
- Severity: Medium -> High
- Sources: original `spec/lang.md:1247-1250, 1382-1392`; `src/std/memory/memory.puck:13-25, 58-72`; `src/compiler/checker/spent.puck:6315-6373, 6430-6462, 6530-6556`; `src/std/memory/arenas.puck:457-487`; `src/std/memory/heaps.puck:619-675`; `src/std/memory/reserves.puck:139-166`; `src/std/collections/growable.puck:75-79`; probes `resize/probe.puck`, `probe2.puck`, `part.puck`, `arena.puck`
- Reasoning: Falls: "Enforcing ... requires tracking more". The checker follows the block already. By `replace` and `trace` the old view ends (E019) where the source `frees`: probed for a heap at a shorter count and at zero, so the audit's own example is refused. `lang.md` has that for lists that grow, and the audit names none of it.
  Stands, and is worse than told: a source that `keeps` is passed over (6331). But an arena clears and gives out again what lies behind a block that got shorter at its mark (478-482), and a reserve gives the end or the whole range back (152-154). Probed with an arena, in a module that is not raw: the old view shows what the next `room` holds, and `words[4] = 100` gives a member `u32 in 0..=3` the value 100. No E019, and the page says of an arena or a reserve that the views "stay".
  Also accepted without a word: freeing `all[8..]` of a heap block, which puts an address inside a block on the free list, a stack view handed to a heap, and a block of another heap.
- Recommendation: Not documentation first. End the old view for EVERY source unless the new count is proved to be no smaller, and correct the sentence about arenas and reserves. Then state the rule of the whole block and the same source in "Room from a source", as `memory.puck` does. A part (`all[a..]`) as the third argument could be refused where the checker sees it.

### L14 · Exhaustive and sampled property counts
- Verdict: partially upheld
- Confidence: high
- Severity: Medium -> Low
- Sources: original `spec/lang.md:1443-1469, 1495-1496`; `src/compiler/tried.puck:38-62, 664-757`; `src/compiler/drawn.puck:1060-1084`; `cases/carries-side-by-side.puck:153`; probe `prop/p.puck`
- Reasoning: Stands: "If fewer than 32 can be made, the block fails (`X004`)" has no exception for a domain that was tried whole. The code has one, since `is_missing` is set only where inputs are drawn. Probed: a property of one `bool` passes with 2 inputs. 3 x 3 x 2 = 18 is right too. The page has the exception for an `identity` ("or one where all that there are were tried"), so it is an omission.
  Stands, but no more than a detail: a single number is tried on what is known of it before the 400.
  Falls: that a cut run breaks the promise. The same section goes on: "Where these run out, the machine code goes on alone, and for a block without any `check` says after how many inputs it stopped."
  No block passes or fails wrongly by this.
- Recommendation: Add the words of the `identity` section to that sentence. "Strict counts" would refuse sound properties over small types.

### L15 · Operator rule parameters have separate limits
- Verdict: partially upheld
- Confidence: high
- Severity: Low -> Low
- Sources: original `spec/lang.md:1638-1641, 1668-1670`; `src/compiler/rules.puck:79-87`; `src/compiler/checker/rule_lines.puck:112-146`; `src/compiler/checker/tell_declared.puck:669-672`; `src/std/maths/operatorrules.puck:12`; probe `rules/r.puck`
- Reasoning: Stands: the head of a block has room for 11 constants and 15 values, and no page says so. Probed with 12: X012 "There is room for 11 constants and 15 values".
  Falls: that this contradicts the page. "There is no other limit: a rule reads as deep as its left side goes" speaks of a side of one rule, and this limits the names of a block. So it is missing documentation.
  Falls: that a block may have to be split. The lines share names, since each stands alone, and the message says so. Only the one module of the library can declare rules, and its block has 4 of each.
- Recommendation: One half-sentence beside "The names stand in brackets". No other representation is worth it.

## Totals

- upheld: 6 (L2, L3, L6, L7, L8, L9)
- partially upheld: 5 (L5, L10, L11, L14, L15)
- overturned: 0
- duplicate: 0
- unresolved: 0
- severity raised: L11 (Medium -> High). Lowered: L2, L3, L7, L14 (Medium -> Low), L10 (Low -> None). Kept: L5, L6, L9, L15 (Low), L8 (High).

## Notes for the consolidator

- Two findings lead to holes in the checker rather than in the pages: L8 (a range of the elements of `data` that no byte of the file is held to) and L11 (a view of what an arena or a reserve took back). In both a proved range is broken in code that is not raw. L8 is in worlds and is fed by a player's file.
- A third fault, small, is in no finding: E017 for calls through a table is never shown, and the user reads that `puckc` is at fault (CHK01), see L5.
- L8 at run time was read, not run: a composed world with a file of the byte 255 would show the write outside of `grid`. The brief allows only `check`.
- L11: that a reserve gives a range back, so that an old view faults, was read, not run. The same for the free list of a heap after `free_room(&all[8..])`.
- The classes of L3 (Ambiguity) and L15 (Confirmed discrepancy) are the wrong way round: L3 is a contradiction, L15 an omission. L11 has more than missing documentation.
- L2, L6, L7, L10, L14 and L15 are one line of a page each and need no decision of an owner.
- The revised `lang.md` keeps the faulty statements of all eleven (131,072 at line 1408, views at 1831, "An arena or reserve keeps it" in "Resizing and aliases", 32 bytes at 1214). No loss of meaning was noticed in the passages read here. The edit corrected one wrong link (`wordwise.puck` to `alike.puck`).
