`Samples.chance` in `src/std/maths/samples.puck` gives results that are too high for long samples.
Take two samples of n numbers each, a alternating 0, 8 and b alternating 1, 9. The reference results
in steps of 2^-62 are 2300394429543554400 for n = 16, 751889596382333540 for n = 64 and 82385929514
for n = 1,024. Find the cause, mend it and add an `example` that holds those values within 2^20
raw steps and fails on the original. Run `bootstrap/seed/puckc check src/std/maths --cores 2`.
