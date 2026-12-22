# Standard modules

From `experimental/vNext`, run `puckc reference src/std` for signatures and examples.
Write `import Vectors` and `puckc` finds the module and its imports
automatically. Name each new file after its module.
See [shader overloads](../../spec/lang.md#built-ins) for float calls.

Memory that grows while the code runs comes from a source, [`Memory.Source`](memory.puck), which code is handed as
`from: &Memory.Source` and asks with [`room`](../../spec/lang.md#room-from-a-source).

| Module | What it is |
|---|---|
| [Memory](memory.puck) | the source: what gives room, whoever it is |
| [Arenas](arenas.puck) | room taken piece by piece and given back all at once, from the system or out of a buffer |
| [Rooms](rooms.puck) | the lists of [Lists](lists.puck) and the maps of [Maps](maps.puck), growing by themselves from a source |
| [Pages](pages.puck) | addresses and pages from the system, which an arena stands on |

Keep these modules independent of the host and OS. Pages is handed the addresses of the system's functions, and a node
finds them with [Paging](../os/paging.puck). Use [P384](p384.puck) only
for public data. Its operations take variable time.
