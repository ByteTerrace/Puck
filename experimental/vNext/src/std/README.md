# Standard modules

From `experimental/vNext`, run `puckc reference src/std` for signatures and examples.
Write `import Vectors` and `puckc` finds the module and its imports
automatically, in whichever folder it lies. The folders are for readers, and no import names one.
Name each new file after its module.
See [shader overloads](../../spec/lang.md#built-ins) for float calls.

| Folder | What is in it |
|---|---|
| `maths` | whole numbers, bits and primes; angles, vectors and rotations; random draws and noise |
| `physics` | solids and how they touch, sweep and spring; which bodies are near each other, and flocks |
| `text` | bytes read and written as text, UTF-8, and the automata that search it |
| `memory` | views and bytes, and room from the system: pages, arenas, heaps |
| `collections` | lists, maps, queues and populations, sorting, and grids of bits |
| `hashing` | SHA-256, SHA-384 and XXH3, and the check of a P-384 signature |

What fits none of them lies beside this page: what the node and the launcher share, the processor's features, and gamepads.

Memory that grows while the code runs comes from a source, [`Memory.Source`](memory/memory.puck), which code is handed as
`from: &Memory.Source` and asks with [`room`](../../spec/lang.md#room-from-a-source).

| Module | What it is |
|---|---|
| [Memory](memory/memory.puck) | the source: what gives room, whoever it is |
| [Arenas](memory/arenas.puck) | room taken piece by piece and given back all at once, from the system or out of a buffer |
| [Heaps](memory/heaps.puck) | room of any size, taken and given back piece by piece in any order |
| [Rooms](collections/rooms.puck) | the lists of [Lists](collections/lists.puck) and the maps of [Maps](collections/maps.puck), growing by themselves from a source |
| [Pages](memory/pages.puck) | addresses and pages from the system, which an arena stands on |

Which of two neighbours to take:

- Bytes of views that are long, or worked on often: [Views](memory/views.puck); `==` and a loop do for the rest.
  [Bytes](memory/bytes.puck) is for `raw` code that has addresses and no lengths.
- An arena for what dies together, a heap for what is freed one by one.
- A [list](collections/lists.puck) for what is read in order, a [queue](collections/queues.puck) for what waits its
  turn, a [map](collections/maps.puck) for what is found by a key.

Keep these modules independent of the host and OS. Pages is handed the addresses of the system's functions, and a node
finds them with [Paging](../os/paging.puck). Use [P384](hashing/p384.puck) only
for public data. Its operations take variable time.
