`BigIntegers.read_decimal` in `src/std/maths/bigintegers.puck` stops the program when the longest
text it allows, 5,120 zeros, is read into a number of one word or no words. Both should return
`true`. Find the cause, mend it and extend the existing example on a long text of zeros to cover
both. Run `bootstrap/seed/puckc check src/std/maths --cores 2`.
