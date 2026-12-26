# Editorial review: worlds

Compared `spec/` at 3df08eb335 with 7a299b783a. Read only. The only tool of the project that was run is
`two links` ("1280 links in 2873 files, and each leads somewhere"). No probe was compiled and no suite was run.

## spec/input.md

The whole diff was read. No material fault found.

## spec/plan.md

The whole diff was read. No material fault found.

## spec/layout.md

The whole diff was read. No material fault found.

## spec/release.md

The whole diff was read.

### E1 · `aside` is said to hold only what this boot rejected
- Kind: not borne out by the code
- Severity: Low      - Confidence: high
- Original: `spec/release.md:265-269` at 3df08eb335: "Boot offers `newer` and `older`." and the row "| newer | new, newer, aside |". It gives no definition of `aside`.
- Revised: `spec/release.md:353-354`: "An entry in `aside` preserves a checkpoint that this boot rejected."
- Code: `src/stub/saves.puck:341-344`: `aside` changes only when the run did not go on from `newer`. Otherwise it stays in the entry, so it can come from an earlier boot. The log at `src/stub/saves.puck:401-402` says "set aside earlier". The first row of the same table keeps it too, so the new sentence contradicts the table.
- Mend: "`aside` names a checkpoint that this boot or an earlier one rejected. It stays until another one displaces it."

## spec/channel.md

The whole diff was read. No material fault found.

## spec/identity.md

The whole diff was read.

### E2 · "Once" no longer says that a refusal is not tried again
- Kind: changed
- Severity: Low      - Confidence: medium
- Original: `spec/identity.md:49-50` at 3df08eb335: "It answers a condition that does not hold as `unmet`, a read of what did not change as `unchanged`, and a refusal as `refused`, once."
- Revised: `spec/identity.md:87-89`: "Report the outcome once. Use `unmet` if a precondition fails, `unchanged` for a conditional read when the object hasn't changed and `refused` when the service denies the operation."
- Code: `src/std/net/storage.puck:18`: "A no is told as it is: [Jobs.Why.refused] with what the service calls it, and nobody tries it again." So "once" is about not repeating a refused operation. The revision makes it a rule about the number of reports. The rule can still be inferred from the retry list in §2, which has no 401 or 403. The original wording was terse, hence the medium confidence.
- Mend: drop "Report the outcome once." and end with "`refused` when the service denies the operation, without trying again."

## spec/budget.md

The whole diff was read. No material fault found.

## Totals

| File | High | Medium | Low | Kinds |
|---|---:|---:|---:|---|
| input.md | 0 | 0 | 0 | |
| plan.md | 0 | 0 | 0 | |
| layout.md | 0 | 0 | 0 | |
| release.md | 0 | 0 | 1 | not borne out by the code |
| channel.md | 0 | 0 | 0 | |
| identity.md | 0 | 0 | 1 | changed |
| budget.md | 0 | 0 | 0 | |
| All | 0 | 0 | 2 | |

## Notes for the consolidator

- Neither E1 nor E2 has an entry in `out/discrepancies.md`.
- Message codes, numbers and backticked names were extracted from both versions of each file. No message code vanished. `W017` is new in input.md, and `src/compiler/said.puck:667` and `cases/refused/W017-6.puck` bear it out.
- Renamed headings: every `<file>.md#anchor` for these seven files in code and other documents was listed by search, and `two links` passes. The numbers of the sections did not change, so comments such as "`spec/layout.md` §9" still hold.
- New claims that the code bears out, so that nobody has to check them again:
  - plan.md: the order of an interface's bytes, with the memory rows before the retained views (`src/compiler/interfaces.puck:829-850,895-933`).
  - budget.md: the required pools, units and duplicate rules (`src/compiler/worlds.puck:1300-1327,1347-1438`), and the marks `by N` and `turn` (`spec/prices.txt:4`).
  - release.md: the link for the plan closure now goes to `src/channel/channel.puck`, where `collect` is. The old link to `publishing.puck` was the wrong one.
  - identity.md: `download_file` asks for the metadata first and requires an `ETag` (`src/std/net/storage.puck:520-542`).
  - input.md: rows are given before the shuffle (`src/node/scheduler.puck`, `pose`, then `shuffle`).
  - input.md: the motion pairs (`src/std/input/devices.puck:165-168,997-1012`) and the names of `How` (`src/std/input/bindings.puck`).
- Many sentences of these files where text and code disagree were already so in the original. They are in `out/discrepancies.md` (W, R, C and I entries) and are not counted here.
- Not measured or run: the audio delays, the 4 ms polling and the platform table of input.md §7. They were compared with the original text, and only partly with the drivers.
