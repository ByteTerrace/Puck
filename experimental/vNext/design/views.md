# Views: addresses that carry their length

[`spec/lang.md` §11](../spec/lang.md) has the rules; this says why they are so. The first design, the review's 12 changes, the programs that were timed and the
six pieces stand in history: `git show 5788abf252:experimental/vNext/design/views/README.md`.

2,487 raw `load`s and `store`s stood in `src/` and nothing checked one. `puck head <server> test <known> 0` copied `<known>` into a buffer of 256 bytes
by a function that took no size, and 264 characters of it ran into the path beside it. Nothing had said so, and `puckc` could not have.

## Why so

- **Proved, or an `else` that leaves.** A check that stops the program (Rust, Ada) has no place in a stub, and one that depends on how the program was
  built (Zig) is no check. An `else` is one compare, and the author says what happens.
- **One kind of fact,** `a + k <= b` of two `u64`s with names. The first version had twenty-three ways to learn or to ask one. Each was turned off in turn, and all of
  `src/` that has views checked again (2026-12-19): nothing there needed a sum taken some times over, a name through a conversion, a difference or a greatest of two,
  what a value is at least, what an `else` had asked, or a subtraction proved by facts. One of those had been wrong (`x - y` of a negative `y`).
  A chain of facts and ranges is searched by Bellman and Ford's rounds, with no solver, so every compiler answers alike.
- **2^32 − 1 bytes at most,** which is what a loop may count. With 2^47, as it was, `for i in 0..length(v) bound 4294967295` stopped short in silence.
- **Views may lie over one another.** Nothing checks that they do not, so nothing may rest on it. Vectors need not either: they load and store where they are written.
- **A place has one origin,** and a buffer of the function's own is followed to where it goes, inside one function. A call is taken to store whatever it is given wherever it may, so
  no lifetime stands in a type or an interface.
- **No way from bytes to a struct.** `load` takes any address. A typed view of bytes had to ask where they lie, which differs from machine to machine, and nothing used one.

## Who doubts the proofs

- `front/view-facts` tells of two numbers and a length in every way there is, and asks every use: 2,175 programs. A use is taken exactly when counting shows that it lies
  inside, so the facts prove neither too much nor, but for the three things the law names, too little.
- `front/views-hold` grows random functions, and the interpreter puts every access that was proved to its values: 14,383 of them in 80 programs, 2,199 with nothing to spare.
  The views lie over one another in a third of the runs, and the emitted code has to give what the interpreter does.
- `front/wrong-views` is the table of what must not pass, each with its code, and with a fix that checks.

## The first module: `src/stub/http.puck`

It reads what a network sends. Behind a scripted network and store it answered as the old file did in 600,000 cases of random addresses, names, damaged heads, ranges
and receive sizes (by the first version of views; the stub's laws ask the same since).

| | before | as views |
|---|---|---|
| lines of code | 312 | 280, and what `std.Texts` has for every module |
| `load` and `store` | 74 | 0 |
| `claim` | none to count | 3, where a caller still has a bare address |
| a head of 286 bytes read | 1,006 to 1,024 ns | 701 to 703 ns |
| a head's request written, up to the send | 993 to 998 ns | 877 to 889 ns |

i5-8400, 4 to 5% load, medians of 61 trials, the lowest and highest of three runs, at 5788abf252; not timed again since.

What is clumsy, worst first: a function's promise about its result is lost, so its callers ask again; an `else` that cannot happen still has to say something; nothing is known after a
loop; a place whose views all write cannot keep one that only reads; a cursor begins in two statements; there is no copy from view to view.

## What it would not catch

A wrong `claim`, and each `load` and `store` through a `ptr` that is left. Memory that is gone, such as an object after `host.release`. The wrong place inside: `head[34..]` for
`head[42..]` is proved. A `bound` that the author wrote too small.
