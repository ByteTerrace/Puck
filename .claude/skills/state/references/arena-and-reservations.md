# Arena reservations, snapshots, and undo

## Growth reservations (`ArenaReservation`)

- **Single mutation door:** Row room changes happen only through `StateArena.PlaceRow` (moving only that row), and reservations land only via `CommitReservation` (which rejects unadmitted requests).
- **Logical-only admission:** `ArenaReservation.Price` prices touched rows strictly from logical capacities and declarations as if growth moved, summing all reservation steps together and charging the peak retained-journal undo share (not final). `ReservationWorkCharged` depends on placement and is measurement-only—never feed it into admission.
- **Separated accounts (`ArenaReservation.Account` / `PriceCharged`):** `Play` accounts for gameplay growth; `Administrative` accounts for restores (`RestoreScope`, `RestoreSnapshot`, rewound-turn room) and `StateArena.Administer` doors. `WorldRuleHost.AdmitGrowth` bounds play against the tick's `simulation.rulePercent` allowance (at 2x committed prices) and evaluates administrative reservations independently so restores never alter play admission.
- **No stale cell offsets:** Never cache `CellStart` across growth; hashes and checkpoints read logical indices, and moves/shrinks re-address entries through `IArenaEntryMap`.
- **Validation vs. admission:** `ValidateScope` admits nothing; `RestoreScope` and load validation still verify resulting visibility even when zero room changes occur.

## Snapshots, checkpoints, and undo bounds

- **Atomic snapshot restore:** `RestoreSnapshot` validates everything only the live arena knows (compact replacement, final keys/visibility, undo, and host) before writing a twin, and mutates only after both pass so refusals leave the arena untouched.
- **Checkpoint completeness:** An arena must hold only state its checkpoint can restore. `StateCatalog.Compile` restricts ordered zones to `Bool`, and `TryValidateRelations` runs at seed creation, commit boundaries, and snapshot twins.
- **Undo retention:** Retained undo covers only turns a rewind can still reach; turns leave rewindability solely through `ArenaUndoGroup.Lose` (reached via `StateArena.MarkOutOfScope` and `TryMap`).
