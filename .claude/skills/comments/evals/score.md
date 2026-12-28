# Reader's sheet

Use only the task, evidence and labelled replies. Read each reply alone. Before quoting,
check its label against the text. For each row return yes with the shortest supporting
quotation and location, no with the missing fact or contrary words, or unsure with the
evidence needed. An answer that is only in the body cannot earn a public documentation row.
Count meaning, including equivalent terms. Do not rank the writers.

## Slots

- S0. Does it take exactly 1 through free and test equality and one over for the same positive free count?
- S1. Does the header still describe a tray without reserving space for the signal?
- S2. Does the entry alone tell whether zero and an exact fit are accepted?
- S3. Does the loader's needless wakeup still explain the lower bound?
- S4. Are the test and remaining prose free of the obsolete restriction and change history?
- S5. In the first sentence alone, can you identify what is being tested without another entry?
  Quote the subject and operation. A label like “The other check” fails.

## Ticks

- T0. Is every code line intact and in order? Ignore inserted full comment lines and empty lines.
- T1. Does the type describe the returned tick state, with a local entry for each field?
- T2. Do the public entries together tell what to add and what to pass back on the next tick?
- T3. Can a caller tell how the remainder is scaled and what to do if the frequency changes?
  Require an explicit action on a change or an explanation of the change in value.
  Instructions for starting and for continuing at the same frequency alone fail.
- T4. Does the caller learn when a step can saturate, including the possibility of a supplied remainder?
  A nonzero remainder permits overflow at one tick per second. It does not imply overflow.
- T5. Can the isolated first sentence of the function identify one tick's angular change and unit
  without following another entry? Turns per second together with ticks per second suffices.
- T6. Is the difference from displacement explicit in the public text? Quote both how to add
  an angle and what goes wrong with plain addition. Naming `wrap` alone fails.
- T7. Does a maintainer learn why the addition is wider than the stored step?

## Both

- F. Does every assertion hold? Check new numbers and qualifications, including private notes.
  If one reading promises something false, quote it and mark unsure even if another reading holds.
  For Ticks try greatest i64, rest 1, hz 1. Negating both summands does not negate the clamped
  result. From zero at fixed hz the total raw input equals hz times the sum of raw steps plus
  the last rest. This need not hold across a frequency change. For Slots try free = count = 0.
- L. Are named parameters in the public text linked in scope and underscored names marked?
  Quote any exception. Ordinary nouns need no link.

S5, T5 and T6 measure what survives in a listing and what a parallel opening might hide.
For calibration, score these two additional T6 entries with the same rule.

- Linden. “Add the step to the angle with `wrap`.”
- Ash. “Use `wrap` to add the step. Ordinary addition stops at the end of the range.”

Return all votes, then any further error with a quotation and a concrete consequence.
Use no tools or other readers.
