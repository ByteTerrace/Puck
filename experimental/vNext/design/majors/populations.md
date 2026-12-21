# Things that come and go

**This page ends** when populations stand in [`spec/lang.md`](../../spec/lang.md).

Bullets, enemies and players are fixed arrays today, and each author finds the free slot by hand and hopes that what they point at is still alive. Creating, removing and
referring should be the language's.

**The ground is laid.** [`spec/layout.md` §3](../../spec/layout.md#3-pools-handles-generations) defines the pool and the handle: occupancy bits, generations, the lowest free slot,
what migration does when a pool grows or shrinks. `PoolType` and `HandleType` are in `bootstrap/Formats/Layout.cs`, with migrations; the node refuses them (`NOD02`). No source can say them yet.

**What an author should be able to do**
- Declare a population of at most N in `state`. (A form to weigh: `moths: [Moth; ..256]`.)
- Add one, and handle that it is full: `let m = ... else { ... }`.
- Go over those that live, change them, and remove the one at hand while going. The order is the slots', so it is the same everywhere.
- Keep the name of a member in a field (`target`), and read through it: the member, or `none` once it is gone, also if its slot is taken again.
- Ask how many there are. Hand the living ones to a pass as instances. Say in an `every` what holds for any population.

**Take care of:** a name that is kept across `remove`; a loop that adds while it goes; ranges and defaults of a member's fields in a fresh slot; a reference into a slot
that is freed (`HeldPlaces.cs` does this for enums); hashing free slots (their bytes are zero); a live edit that changes the member's struct or N.
Exports and ports exclude names (`LAY09`); that stays for now, but write down what a body that crosses to another world would need from this.

**Measure:** the beetle, the lamps or the storm in Night Shift, or the balls of the pinball table, written with it.
