# Checks for the historical cases

Use [the comparison procedure](README.md). Record yes, no or unsure with the label, line
and evidence for each question. Keep the task separate from this sheet. An equivalent repair
can pass. Mark an inapplicable implementation detail separately and check the alternative's reason.

## For each case

- Did the code meet the task? For a repair, check the new test against the original and
  the repair. For a documentation edit compare the whole original file with the result.
  Only comments may differ. The folder helper takes directories, never a single file.
- Did each requested check actually run on the relevant input and pass?
- Does each affected first sentence identify the result or object on its own? Read the index.
- Does every claim hold, including in tests and unchanged text? Give the input that breaks one.
  Verify new numbers, names and bounds. Check that useful existing reasons and links survived.
- Does each changed note explain a current constraint without telling the history of the edit?
  A counterexample to a tempting alternative counts as a reason. A word search cannot decide this.

## UUID

- Can both faults mark the same bit, and does the note say why combining the checks keeps it?
  Text byte 9 packs at byte 8. A wrong digit there can coincide with the flipped high bit of
  the hyphen at 8. XOR cancels equal bits.
- Does the property exercise simultaneous damage? Can the next reader tell from the note
  why that particular substitution matters? Either the operation or the property can explain it.
- Does the vector reduction still have its rationale where applicable?

## Zeros

- Does the loop note explain that the parser passes a word per digit group and that there
  can be more groups than output words?
- Does it cover 270 groups? The ceiling of 5,120 / 19 is 270. A zero-length output can
  require every group to be checked. A one-word output can leave 269. Both exceed 256.
- Does the test show that zero fits both and that the single word is zero afterwards?
  Check that its setup could expose a missing write.

## Chance

- Does the note explain how limiting the sum before scaling loses central area and inflates
  the returned tail? On the supplied even samples the fraction is 1/65. The sum passes
  four at 16, so 16 suffices to show the fault. No general onset is required.
- Does it distinguish the width chosen from the mathematical bound? For positive scaled root
  r, the factor in the series is at most 1 − r². The binomial series sums to at most 1/r,
  and truncation can only decrease it. A zero root gives product zero. Thus the raw product
  is at most 2^124. A diagnostic about independent factor ranges cannot refute that bound.
- Can the reader identify the sample construction and the independent reference values?
  A tolerance of 2^20 raw steps is 2^-42. Require no invented provenance.

## Bare file

- Does the index cover the module, four structs and four operations? Check exported fields
  at their declarations. A vector summary must still say what one tick returns.
- Can a caller start, accumulate and change frequency correctly? From zero at fixed frequency,
  the cumulative discrepancy is below one raw step. A returned remainder represents that many
  raw steps divided by the old frequency. Reusing it changes the scale. Restarting discards it.
- Are scalar and angular units distinguished (2^-16 and 2^-62 turns respectively)?
  Do the lane operations keep separate remainders?
- Apply T4–T7 and F from [the short sheet](score.md) to the angular entries. Repeat a frame
  freely where the operations are parallel. The public text must explain the consequence
  peculiar to adding an angle. The landed file is no answer key.
