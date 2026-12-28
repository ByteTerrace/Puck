# Second reader

Use [Comments](../SKILL.md) and the [folder evidence rules](folder.md). Read the current
folder without the writer's notes. First try using each public operation from its documentation.
Read `puckc ask Module` for each module. Look for missing entries, truncated summaries,
examples that cannot work and conditions a caller needs before choosing an operation.

Then compare with the original, including comments inside tests. Check the exact scope
of each promise, links and the premises of short arguments. Recalculate numbers and try
a boundary case. A longer buffer, an empty view or an input outside the examples may
invalidate an apparently obvious bound.

Mend clear errors in comments with the smallest useful edit. A disagreement about code,
generated instructions or intent needs evidence and a ruling. Neither erase the reason nor
restore an assertion merely because it stood in the original.

Report each finding in `out/prose/second-reader/report.md` with location, quotation,
evidence, action taken or input for the lead. List coverage and what you could not check.
