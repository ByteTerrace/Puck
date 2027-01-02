# Interfaces

`interfaces` makes every target of one [interface](../../spec/interfaces.md): a page, a live page or a web component, a
canvas program, a world and a picture.

```
puckc link tools/interfaces/interfaces.puck --platform linux --out-file out/interfaces
out/interfaces examples/guide/interface/shelf.puck --out out/shelf --letters worlds/gloves/JetBrainsMono-Regular.ttf
out/interfaces examples/guide/interface/amount.puck --out out/amount --tag puck-amount
```

| Option | Meaning |
|---|---|
| `--out <folder>` | where the files go |
| `--letters <font.ttf>` | bakes this font and makes the drawn targets too. The page loads the same file. |
| `--bold-letters <font.ttf>` | bakes the bold face alongside `--letters` and uses it for weights of 600 and above |
| `--texels <count>` | how fine the letters are baked, 48 texels to an em if it is left out. Corners are as round as a texel: fewer take less room, and more suit large titles. |
| `--image <file.png>` | adds a PNG that a later view can show. Repeat the option for more images. |
| `--with <path>` | a file or a folder with modules that the interface imports. Repeat the option for more. |
| `--tag <name>` | makes a web component with this name in place of a page |
| `--puckc <path>` | the compiler to use |
| `--cores <count>` and `--cache-at <folder>` | pass these options to the compiler when linking each target |

Run it from the root of the checkout. It fills the templates beside it (`*.txt`) with the names of the module and links the
results. The sources that it made stay in `<out>/made`, and [`puckc run`](../../src/puckc/README.md) plays the world:

```
puckc run out/shelf/made/shelf_world.puck out/shelf/made/shelf_letters.puck examples/guide/interface/shelf.puck
```

It ends with 1 and writes no page if the [review](../../src/std/interfaces/reviews.puck) finds a fault.
On Windows use `--platform windows` and give the executable a name ending in `.exe`.

With `--letters`, the tool takes the image paths from the initial view and adds those given by `--image`.
Use a path beneath the module's folder with forward slashes, portable file names and no `#` or `%`.
The tool copies the PNGs to the page folder and bakes the pixels for all three drawn targets. It accepts
non-interlaced 8-bit PNG files of up to 16 MiB and 1,048,576 pixels each. The world's memory budget must
also hold its images and fonts. Pass the generated `*_pictures.puck` and `*_bold_letters.puck` files
to `puckc run` when present.

[`letterbaker`](../letters/letterbaker.puck) turns one font file into a Puck module by itself.
