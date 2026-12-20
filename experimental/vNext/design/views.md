# Reviewing a view

[Language §11](../spec/lang.md) defines what the checker proves.
Review the boundary where an address becomes a view. Check the allocation,
the element count and the last use before release. In particular, a view
can stay in bounds and still start at the wrong field of a record.

Treat two views as possibly overlapping when moving loads past stores.
The byte limit lets a single counted loop cover the entire view.
