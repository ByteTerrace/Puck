# Standard modules

`import Vectors` resolves by module name anywhere under `src/std`.
Folders group related sources. Name files after their modules.

Keep host and OS calls outside this tree. [Paging](../os/paging.puck)
supplies system function addresses to [Pages](memory/pages.puck).
Pass a [memory source](../../spec/lang.md#room-from-a-source) to code
that needs to grow. Its owner controls the allocation lifetime.

[Contracts](contracts/) say what two programs hand each other, such as the launcher and
the node, or the compiler and the node: both sides take it from there.

Use [P384](crypto/p384.puck) only on public data. Its operations take variable time.

Which of two neighbours to take:

- Bytes of views that are long, or worked on often: [Views](memory/views.puck). `==` and a loop do for the rest.
  [Bytes](memory/bytes.puck) takes unchecked pointers in `raw` code.
- An arena for what dies together, a [heap](memory/heaps.puck) for what is freed one by one,
  and a [buffer](memory/buffers.puck) for what is mostly short, begins on the stack and goes on in one of the two.
- `hash` and [Hashes](hashing/hashes.puck) to look something up. [Xxh128](hashing/xxh128.puck) to tell data apart in files
  and states, and [Sha256](crypto/sha256.puck) where someone could gain by two that are alike.
  [Lattices](maths/lattices.puck) gives a number for a place, and [Trials](maths/trials.puck) the numbers of a test.
- A [list](collections/lists.puck) for what is read in order, a [queue](collections/queues.puck) for what waits its
  turn in a state and a [ring](collections/rings.puck) for the same outside it, a [map](collections/maps.puck) for
  what is found by a key, and a [set](collections/sets.puck) for keys alone. An [index](collections/indexes.puck)
  finds by a key what already lies in numbered places, such as texts, and [names](collections/names.puck) number the
  texts themselves.
- [Spans](collections/spans.puck) for many small groups in one large list: where each begins and how many it has.
- [Graphs](collections/graphs.puck) for what leads to what among numbered things: which lie on a cycle, and what is
  reached from some of them.
- [Growable](collections/growable.puck) reports allocation failure at each operation.
  [Supplies](collections/supplies.puck) lets a job check once at the end, and hands out copies and joined texts.
- [Bit sets](collections/bitsets.puck) for sets of small numbers, one bit for each.
- [Grids](collections/grids.puck) for sets of cells on a grid of any shape: what is connected, near or in line.
  [BitGrids](collections/bitgrids.puck) looks up lines from one cell on an 8×8 grid.
