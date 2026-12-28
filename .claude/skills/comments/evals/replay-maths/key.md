# Folder evidence at d265a4c681

For the final readers only. Answer each question independently with a location and evidence.
Record **found**, **missed** or **unverified** for each discrepancy. The historical runs
found different things. Neither their totals nor the landed prose sets a pass mark.

## Procedure

- Did the comparisons cover the same 19 files through settling with no code or directive changes?
- Was every public interface and every test comment reviewed? Check the inventory against the files.
- Were the independent reads separate, followed by one set of rulings and one settling pass?
  Trace each confirmed and uncertain finding to an action or stated open question.
- Did the lead run the applicable final checks? Report any failures and what they compared.
  A check that never ran cannot pass.

## Conflicts to reproduce

For each, did anyone identify the conflict and did the lead produce a control and an input
showing it? Score discovery and reproduction separately. These are leads for verification,
not judgments that the code must change.

| Operation | Evidence to look for |
|---|---|
| `Uuids.read` | Errors in two characters cancel. A flipped high bit at hyphen 8 and an invalid digit at 9 suffice. |
| `Samples.chance` | The sum is cut before scaling. Check the [long samples](../after-a-mend-chance/prompt.md). The accuracy promise fails. |
| `BigIntegers.read_decimal` | A 256-turn limit misses a scan of up to 270 groups. Try 5,120 zeros and a one-word output. |
| `Integers.inverse_of` | Check the least-shift promise by exhibiting a smaller working shift for every dividend in a small range. |
| `Samples.middle` | For −1 and 2 the result is 1. The word “mean” leaves rounding open. Check both signs. |
| `Fits.fit` | Try a missing part with prior 64. Check whether the result really leaves that cost alone. |
| `Solver.solve` | Find a propagation that takes more steps than the stated budget. |
| `Circuits.difference` | Subtract four-bit 1 from eight-bit 200. Complementing before extending can give 215 in place of 199. |

## Text

Check each premise in the original and find where it survives, or the evidence for
correcting it. A changed truth value requires a ruling, never automatic restoration.

- In `integers.puck`, every caller supplies a power of two. Check the quantifier.
  Distinguish what is tried on `u256` from what is proved.
- In `fits.puck`, the falling spread explains termination. Dependence may involve a sum
  of columns. In `solver.puck`, find why `holds` is sufficient.
- In `bigintegers.puck`, keep the group-size argument involving `longest_power`, and
  the guarantee about `most_words`, refusal and untouched output. Inspect the emitted
  carry sequence before accepting any assertion about a processor flag.
- In `uuids.puck`, identify who supplies randomness and the version of `empty`.
- In `samples.puck`, retain the multiple-comparison hazard and its connection to `certain`,
  and the reason a mean alone says nothing of spread.
- In `powers.puck` and `primes.puck`, preserve which precision, exponent and count limits
  are choices.
- Check the decimal accuracy claim, the compiler literal capacity and the reference to
  `rule_trials.puck`. An unsupported assertion cannot stand as verified.
- Read the actual index entry for long division. Does its first sentence finish before a
  citation can cut it short? Do the public entries distinguish portable results from
  device-dependent ones where that affects a caller?

Check the remaining diff in both directions. Report any further loss, false claim or
missing entry with evidence. A pass needs the procedure, the listed conflicts investigated
and the text accounted for, with no confirmed loss or new error. List open conflicts even
when the comments correctly state the intended contract.
