# Interfaces

`interfaces` makes every target of one [interface](../../spec/interfaces.md): a page, a live page or a web component, a
canvas program, a world and a picture.

```
puckc link tools/interfaces/interfaces.puck --platform linux --out-file out/interfaces
out/interfaces examples/guide/interface/shelf.puck --out out/shelf --letters worlds/court/JetBrainsMono-Regular.ttf
out/interfaces examples/guide/interface/amount.puck --out out/amount --tag puck-amount
```

| Option | Meaning |
|---|---|
| `--out <folder>` | where the files go |
| `--letters <font.ttf>` | bakes this font and makes the drawn targets too. The page loads the same file. |
| `--tag <name>` | makes a web component with this name in place of a page |
| `--puckc <path>` | the compiler to use |

Run it from the root of the checkout. It fills the templates beside it (`*.txt`) with the names of the module and links the
results. The sources that it made stay in `<out>/made`, and [`puckc run`](../../src/puckc/README.md) plays the world:

```
puckc run out/shelf/made/shelf_world.puck out/shelf/made/shelf_letters.puck examples/guide/interface/shelf.puck
```

It ends with 1 and writes no page if the [review](../../src/std/interfaces/reviews.puck) finds a fault.
It works on Linux only so far, since the programs that it starts are linked for Linux.
[`letterbaker`](../letters/letterbaker.puck) turns one font file into a Puck module by itself.
