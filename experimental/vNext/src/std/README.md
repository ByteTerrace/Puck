# Standard modules

`import Vectors` resolves by module name anywhere under `src/std`.
Folders group related sources. Name files after their modules.
Use `puckc reference src/std` for the [library](../../README.md).

Keep host and OS calls outside this tree. [Paging](../os/paging.puck)
supplies system function addresses to [Pages](memory/pages.puck).
Pass a [memory source](../../spec/lang.md#room-from-a-source) to code
that needs to grow. Its owner controls the allocation lifetime.

Use [P384](hashing/p384.puck) only on public data. Its operations take variable time.
