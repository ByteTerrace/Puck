# Puck.World.Interface

Puck.World.Interface runs a world document's `interface` section, the retained
UI tree ([the UI decisions](../../docs/decisions/ui.md)), for one reader:

- `InterfaceView` holds the rows a surface reads as its reader may read them,
  built only through the disclosure door (`WorldStateDisclosure.Compose`), so
  nothing a surface draws, labels or names holds a cell its reader may not
  read. A back the reader is shown is a hidden cell with no key.
- `InterfaceSurface` instances a surface against a view: a collection repeats
  its child for each cell (a back identified by its place, never a card), a
  template fills from the reader's cells (`{state.row.key}`, `{count.row}`,
  `{$key}` and the other collection names), and a node shows while its
  `state(...)` condition holds. It lays the tree out for a viewport (fixed,
  fit and fill sizes, padding, gaps, alignment) and emits an `InterfaceFrame`:
  each node's rectangle, paint commands, role, label, enabled state and focus
  order. `Activate` resolves a node against the current view to the write its
  button dispatches, or nothing when the view no longer stands it.
- `InterfaceFont` measures and places text from a font file, so a host draws
  each glyph where the surface placed it.

The browser engine hosts it for a table world (`Puck.World.Browser`'s
`TableFrame` and `TableActivate`); the desktop presentation is to share it
([the web and phone plan](../../docs/plans/web-and-phone.md), step 2a).

## Documentation

📚 [The UI decisions](../../docs/decisions/ui.md) · 🗺️ [Project map](../../docs/project-map.md)
