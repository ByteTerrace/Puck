# Standard modules

From `experimental/vNext`, run `puckc reference src/std` for signatures and examples.
Write `import Vectors` and `puckc` finds the module and its imports
automatically. Name each new file after its module.
See [shader overloads](../../spec/lang.md#built-ins) for float calls.

Keep these modules independent of the host and OS. Use [P384](p384.puck) only
for public data. Its operations take variable time.
