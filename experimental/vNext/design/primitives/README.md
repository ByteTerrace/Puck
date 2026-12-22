# Primitives and compiler obstacles

**This page ends when** the unbuilt physics primitives below are built or dropped, and the remaining unverified guards in `src/` are audited.

## Open primitives

| Area | Open work |
|---|---|
| Closest points (piece 1) | `Segments.inside_cylinder` (capsule core inside a cylinder). `Boxes.shortest_exit` and `Segments.shortest_exit_from_box` exist; rim chamfers remain intentionally omitted. |
| GJK and EPA (piece 4) | Add oracle `property` checks to `Contacts.gap` against `Boxes.closest_point` and `Segments.closest_to_box`; verify `on_a` and `on_b` lie on their solids; add targeted cases for coplanar tetrahedron and origin-on-face; write fast versions of `Powers` (table and polynomial) and `Contacts` after hardware timing. |
| Unbuilt pieces (5–8) | 15-axis box-box test; inertia (symmetric 3×3 inverse, parallel axis, gyroscopic step); sequential impulses with union-find islands; XPBD nets. |
| Unverified guards in `src/` | 47 remaining `wrap`/`sat`/`max(..., 1)` guards check without the guard but change emitted code (list and tools in `design/clock/guards` on branch `steam-clock-zen4`). |
| Pending `std` cleanup | Narrow `Boxes.Span` (`src/std/physics/boxes.puck`) to `unit64 in 0..=1` and remove the two `clamp` workarounds in `src/std/physics/sweeps.puck` (struct member ranges already work). |

## Compiler obstacles

The obstacles that a program shows are cases in [cases/missing](../../cases/missing), `obstacle-*.puck`, each with the number it had
here. Obstacles 7, 11, 12 and 13 pass today: 7 is [cases/midpoint.puck](../../cases/midpoint.puck), the others are gone. The
formatter's, which no check shows, stands on [design/missing.md](../missing.md).
