# The editorial change: `lang.md`, `syntax.md`, `words.md`, `arithmetic.md`

Compared: 3df08eb335 (original) with 7a299b783a (revision). Original line numbers are those of `git show 3df08eb335:spec/<file>`; revised ones those of the file in this worktree. "Probe" is a small file of mine that `bootstrap/seed/puckc.exe check` read, in the scratch folder `editorial-language/`; none lies in the tree.

## spec/lang.md

### E1 · The call-graph condition of `=>` names the wrong function
- Original, line 1619: "The right side calls no function that leads back to the one that is changed."
- Revision, lines 2216-2217: "**Call graph.** No function on the right may lead back to the function being replaced."
- Code: `src/compiler/swaps.puck:796` asks `leads(..., one, name)` for each call that the right side adds, where `name` is the function whose body is being changed, that is the caller ("A function that comes to call itself this way would not end", line 795; `Stays.circle`, line 104; `leads`, lines 1139-1155).
- Which is right: the original. In this section "replaced" is what happens to the call on the left (the heading speaks of "a replacement at a call site"), so the revision now names the callee and not the caller. For the callee the condition is neither what the compiler asks nor what makes it end: a right side that leads back to the caller is what is refused.
- Weight: Medium. Mend: "No function on the right may lead back to the function that contains the call."

### E2 · A write to another value of the same type also ends a payload reference
- Original, line 1403: "any possible write to the enclosing enum/optional **type**, passing writable storage containing it, or calling/forwarding a handed block expires the ref (`E014`)."
- Revision, lines 1935-1937: "A possible write to the enclosing enum or optional invalidates the reference (`E014`). So does passing writable storage containing that value, or calling or forwarding a callback."
- Code: the check goes by type. The message says so: "Something of the type of the optional or enum around it may have been written since. The check does not tell one from another" (`src/compiler/checker/tell_flow.puck:211-214`). `cases/refused/E014-payloads.puck` has it for `v[1] = none` under a reference into `v[0]` (modules `Read`, `Turn`, `Maybe`, `Variant`) and for another struct of the type, `w = Seat()` (`Whole`). Probe: `if let u = &v[0] { v[1] = none  u.hp = 1 }` is refused with `E014`.
- Which is right: the original. By the revision a reader expects `v[1] = none` to be accepted.
- Weight: Medium.

### E3 · A stated gap of the escape check is gone
- Original, lines 1323-1324: "no allocator of a caller may be left over one. In a block **that is not found**: the memory counts as the function's until that returns."
- Revision, lines 1837-1839: "A caller's allocator cannot remain attached to it. For a block, the checker treats this storage as belonging to the enclosing function until it returns."
- Code: probe, with `fn run(do: fn()) { do() }`: a block that opens an arena over its own `stack([u8; 64])`, takes `room` from it and stores the view into a variable of the function is accepted, and the function reads the view behind the call. The same with the bare buffer, `run(do = () { out = stack([u8; 64]) })`, is `E011` "The buffer ends when this call or block ends".
- Which is right: the original told the reader that the mistake is not found. The revision keeps the mechanism without the consequence, directly behind the sentence that such memory "cannot escape" with `E011`; "Limits of the analysis" (line 1893 on) does not have it either, nor any other file of `spec/`.
- Weight: Medium, as it is a gap in a memory-safety promise that no longer is told.

### E4 · Which code may start a script
- Original, line 1090: "`begin` may start scripts. Nothing else starts one, and the check remarks on a script that its module never starts (`E018`)."
- Revision, line 1495: "`begin` can also start scripts. No other code can start one."
- Code: another script can. `src/compiler/said.puck:484`: "A script runs only after `begin`, `tick`, another script or a function of its module starts it." Probe: `script first_one() { wait 1 second() }` passes. The revision itself says so further down ("A start from `tick` or an earlier declared script takes effect this tick").
- Which is right: neither to the letter. The original can be read as "none starts by itself"; the revision made a prohibition of it.
- Weight: Low.

### E5 · The exactness of a branch before an `else` is limited to integers
- Original, line 1279: "A **number** there is exact until the whole value has to fit, and whatever else fails there gives the fallback."
- Revision, line 1771: "An **integer** there remains exact until the whole result must fit."
- Code: it holds for fixed-point formulas too. `cases/else-behind-a-match.puck:612-626`: "A formula of fixed-point numbers is rounded once, where its place stores it." Probe: `(if c then p * 0.6 else v[3]) * 2 else 9` with `p` of one raw step gives one step (rounded once), where a rounded branch would give two.
- Which is right: the original. `arithmetic.md` ("Attaching `else` to the entire expression preserves it too, even if a branch can fail") still has the rule for formulas, so it is weakened here and not lost.
- Weight: Low.

### E6 · `R013` no longer stands with two of its three limits
- Original, lines 128-129: "stand in each other up to 64 deep, a number among them (`R013`). Statements and expressions nest up to 100 deep, and at most 1,000 lines of one block may leave it (`R013`)."
- Revision, lines 185-187: the 64 levels have no code; "Statements and expressions can nest up to 100 levels. A block may have at most 1,000 exits (`R013`)." The code now stands in a sentence of its own about exits alone.
- Code: all three are `R013` (`Reasons.deep_types`, `deep_statements`/`deep_expressions`, `deep_ways`, told by `src/compiler/checker/tell_types.puck:34-46`; `cases/refused/R013-deep-types.puck`, `R013-nesting.puck`).
- Weight: Low.

### E7 · `puckc ask positions` loses its sentence
- Original, line 718: one paragraph of prose, "`count`, `sum`, `any`, `all`, `min`, `max`, `first`, `first_position` and `positions` take a loop ...".
- Revision, line 977 (a table row) and line 1105 (a list item): these are the only places outside of code that show `positions`.
- Code: `src/puckc/asking.puck`, `describe` (from line 190), quotes paragraphs of `spec/lang.md` and `spec/arithmetic.md` and passes over those that begin with `|`, `-` or a fence, as the page itself says under "Documentation". I went over both texts with the same rule: `positions` is the only built-in function that had a sentence and has none now. By reading, not by a run: `ask` of the seed stops in this worktree at a missing `src/stub/http.puck`.
- Weight: Low. Mend: name `positions` once in the prose, for example in the paragraph on `first` and `first_position`.

### E8 · A comment in the library names a heading that is gone
- Original, line 1636: "#### Rules of the operators". Revision, line 2239: "#### Operator rewrite rules".
- Code: `src/std/maths/operatorrules.puck:6-7` sends the reader to `"Rules of the operators" in spec/lang.md`. No link, so no link check finds it.
- Weight: Low. Mend: the comment, with the change of the heading.

## spec/arithmetic.md

### E9 · The rule for a constant that a formula cannot equal is only an example now
- Original, lines 76-78: "For equality or inequality against a stored nonconstant, a formula must provably fall on whole raw steps. **A constant that no value of a formula can equal, as in `x + y == 0.1`, is refused (`R017`).**"
- Revision, lines 117-121: "When comparing a formula with a stored **nonconstant** using `==` or `!=`, the checker must be able to prove that the formula lands on a whole raw step. It rejects a comparison such as `x + y == 0.1` (`R017`). The sum of two stored values on the same scale is a whole number of steps, and exactly one tenth falls between steps."
- Code: the rule for constants is one of its own. Probe: `x * y == 0.1` and `x + y == 0.1` are `R017`, `x * y == 0.5` is accepted, though a product does not land on a whole step.
- Which is right: the original. The revision gives the case under a rule about nonconstants, which it does not follow from: that formula does land on whole steps.
- Weight: Low.

## spec/syntax.md

No material fault. What looked doubtful holds: in a call that is no method call a single argument needs its name as well (probe: `half(6)` is `T033`), so the narrower wording for `x.f(y)` is right; the figures of the `Shop` example (20, 2, only the saw counts) are right.

## spec/words.md

No material fault. The table with `players` is new, is called illustrative and is right in itself.

## Totals

| File | High | Medium | Low | All |
|---|---|---|---|---|
| `spec/lang.md` | 0 | 3 | 5 | 8 |
| `spec/arithmetic.md` | 0 | 0 | 1 | 1 |
| `spec/syntax.md` | 0 | 0 | 0 | 0 |
| `spec/words.md` | 0 | 0 | 0 | 0 |
| All | 0 | 3 | 6 | 9 |

## Notes for the consolidator

- Mechanical checks: the fenced code of `lang.md`, `syntax.md` and `arithmetic.md` is the same in both versions, line for line. Of 1,224 relative links in the Markdown files of the worktree, those into `spec/` from `src/`, `cases/` and elsewhere included, none leads to a missing file or anchor in the revised state. No message code of the four files is gone altogether; counts changed only where sentences were joined (E6 is the one that matters).
- E1 to E3 have one cause: a compressed original sentence was opened up without its subject ("the one that is changed", "type", "that is not found"). Other files of the same edit deserve a look for the same.
- Changes of meaning that are corrections, and should stay: the 32-byte comparison limit links to `checker/alike.puck`, where it is (`in_place`, line 32), and no longer to `wordwise.puck`; `book[at..]` in place of `data[at..]` for `data book`; the exception for equally many calls in an `identity` ("reduces the number of calls to the function under test ... every function it calls more often appears earlier") is what `checker/equations.puck:110-111` does; "exceeds both 25% and the minimum difference" is what `weighed.puck` `is_over` does; tied "usual times" is what `weighed.puck` `pays` does; loops over populations also skip members removed before their turn (`checker/peopled.puck:771`); atomics need natural alignment and return the old value (`spec/pir.md:264`).
- Not a fault of the edit: E4's sentence was loose before.

## What was read

- Read whole: the diffs of all four files (`lang.md` in eight parts, first line to last), each changed passage against its original.
- Read only in part: unchanged passages of `lang.md` and `arithmetic.md` beyond two lines around each change, which I opened where a comparison needed them.
- Checked against the code: the entries above and the corrections in the notes. The other reworded statements were compared with their originals only; where original and revision agree, I did not ask whether the code does.
