# Standard modules

`import Vectors` resolves by module name anywhere under `src/std`.
Folders group related sources. Name files after their modules.
Use `puckc reference src/std` for the [library](../../README.md).

Keep host and OS calls outside this tree. [Paging](../os/paging.puck)
supplies system function addresses to [Pages](memory/pages.puck).
Pass a [memory source](../../spec/lang.md#room-from-a-source) to code
that needs to grow. Its owner controls the allocation lifetime.

Use [P384](hashing/p384.puck) only on public data. Its operations take variable time.

Which of two neighbours to take:

- Bytes of views that are long, or worked on often: [Views](memory/views.puck). `==` and a loop do for the rest.
  [Bytes](memory/bytes.puck) is for `raw` code that has addresses and no lengths.
- An arena for what dies together, a [heap](memory/heaps.puck) for what is freed one by one,
  and a [buffer](memory/buffers.puck) for what is mostly short, begins on the stack and goes on in one of the two.
- `hash` and [Hashes](hashing/hashes.puck) to look something up. [Xxh3](hashing/xxh3.puck) to tell data apart in files
  and states, and [Sha256](hashing/sha256.puck) where someone could gain by two that are alike.
  [Lattices](hashing/lattices.puck) gives a number for a place, [Trials](hashing/trials.puck) the numbers of a test,
  and [ElfHashes](hashing/elfhashes.puck) the hash that a file format prescribes.
- A [list](collections/lists.puck) for what is read in order, a [queue](collections/queues.puck) for what waits its
  turn in a state and a [ring](collections/rings.puck) for the same outside it, a [map](collections/maps.puck) for
  what is found by a key, and a [set](collections/sets.puck) for keys alone. An [index](collections/indexes.puck)
  finds by a key what already lies in numbered places, such as texts.
- [Grids](collections/grids.puck) for sets of cells on a grid of any shape: what is connected, near or in line.
  [BitGrids](collections/bitgrids.puck) has faster tables for the lines from one cell on 8x8 cells.
