`Uuids.read` in `src/std/maths/uuids.puck` accepts some malformed texts. Write a valid UUID,
flip the high bit of one hyphen and replace one other byte by an invalid digit. For some
positions the reader still returns a value. Find the cause, mend it and add a `property`
that fails on the original. Run `bootstrap/seed/puckc check src/std/maths --cores 2`.
