# Changed: programs with a small change

`changed` takes programs that somebody wrote, such as the [cases](../../cases/README.md),
leaves their comments out, and changes one word or line of each, or two. Most of what
comes out is a program that a compiler has to refuse, and near one that it takes.

[Fuzz](../fuzz/README.md) knows for each program what is right. `changed` does not. So it
takes two compilers whose checks were written by different hands: where one takes what the
other refuses, one of them is wrong, or the language changed in between. A rule that no case
tells of shows itself only here.

    changed cases --seed 1 --count 1000 --out out/changed
    puckc check --each out/changed

Judge the same folder with the other compiler, from a checkout of its own, since each reads
the library that lies beside it.

- Compare whether a program is taken at all. What is said first can hide the rest of a module,
  and one fault can have another code in the other compiler.
- A change often breaks an example of the program too. Look at those with nothing but `X` codes
  as at programs that are taken: what fails there is the test, and not the check.
- A line with `STOP` is a find, whatever the program is.
- Give it only programs that both take unchanged: write them with `--plain`, and judge those
  first. A word that the older compiler does not know tells nothing.
- A program that only the newer one takes comes first. If the specification refuses it, a wrong
  program passes in silence.

## The same program in another order

The order of functions, imports, modules and files says nothing about whether a program is right.
So one compiler is enough here, and no answer has to be known: `--orders` checks each program in
four orders, and a message that comes in one and not in another is a find.

    changed cases/refused --orders --puckc bootstrap/seed/puckc --out out/orders

    a.puck:20 reads E019 (due), told only: functions back

- Each line names the file, the line and the function as they were, and the code. `(due)` stands
  where a `// says` of the program expects that code.
- A due message that an order lacks is a wrong program taken in silence. The last line counts
  those by themselves.
- `(elsewhere in the others)` stands where the other orders have as many messages of that code in
  the file. Of functions that call each other in a circle the compiler names one, and which one
  hangs on the order. Look at each all the same: a wrong function can be named for a right one.
- Two messages of one code in one line count as one, and words that differ are not compared.
- What the compiler leaves unjudged is printed for each order. There, silence means nothing.

With `--together` the files of the folder are one program. `--with` names what it needs besides,
which keeps its order:

    changed tools/fuzz --orders --together --puckc bootstrap/seed/puckc --with src/system/files.puck

Whatever holds in every order alike does not show here.

## Build it

    puckc link tools/changed tools/fuzz/verdicts.puck --platform linux --out-file out/changed-tool
