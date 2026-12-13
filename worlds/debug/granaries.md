# Granary board lab

The [granary board lab](labs/granaries.puck) represents each storage account in
the host's feed as a timber store on a 4 by 4 tabletop grid. The store's look
shows the account kind. A lectern at the far edge of the table reads the
name, region, kind and SKU of the piece under the seated cursor.
[`granaries.puck`](granaries.puck) supplies the table and its rules.

## The feed

An observation reads an approved collection into state rows and nothing else
([extension configuration](../../src/Puck.World.Server/ExtensionConfiguration.md#observe-a-collection)).
The board's rows are `granaryNames`, `granaryResources`, `granaryRegions`,
`granaryKinds` and `granarySkus`, one cell per account keyed by its name, plus
`granaryFeed.status`, which the host keeps with the feed's state:

| `granaryFeed.status` | Meaning | The lectern's feed line |
|---|---|---|
| 0 | No feed is configured, or no read has finished | `FEED  NONE  AZURE NOT CONNECTED` |
| 1 | The last read succeeded | `FEED  LIVE`, or `FEED  LIVE  NO STORAGE ACCOUNTS` for an empty group |
| 2 | The last read failed: the provider is unavailable or unauthorised | `FEED  OFFLINE  UNAVAILABLE OR UNAUTHORISED` |

A World boots with no feed and shows the first line. Three host-approved
configurations sit in [`worlds/hosting`](../hosting), outside the package, because
the file is host approval and never imported world content:

| File | Provider | Use |
|---|---|---|
| `granaries.extensions.json` | `azure.resource`, `azureCli` | The resource group `byteterrace`'s partition storage accounts (`bytrcstp*`, all but `bytrcstp000`), read live |
| `granaries.fixture.extensions.json` | `observation.fixture` | Six synthetic accounts in four kinds, for tests and headless runs |
| `granaries.offline.extensions.json` | `observation.fixture` | A provider that fails every read, to show the offline line |

The live configuration commits no credential. It names the resource group by its
absolute ID, the authored subscription included (the engine never discovers a
subscription); the provider signs in as the person who runs the World (`azureCli`:
`az login`) or, in a deployment, as a managed identity. The `observation.fixture`
provider is built in to every World host; `azure.resource` is not. It comes from
the `Puck.World.Azure` [extension](../../docs/reference/extensions.md), which no
host references: install it under `extensions` in the directory the World runs
from, once and again after the engine's sources change (an installation built
against older engine assemblies can fail to load against the World's own). Without
it the boot refuses with `Provider 'azure' selects uninstalled type
'azure.resource'` and exits 1.

```text
dotnet publish src/Puck.World.Azure -c Release -nodeReuse:false -o extensions/Puck.World.Azure
dotnet run --project src/Puck.World -c Release -- --world worlds/debug/labs/granaries.puck --devices all --extensions-config-file worlds/hosting/granaries.extensions.json
```

The World then reads the partition accounts every 1,800 ticks; `world.extensions.catalog`
lists `Puck.World.Azure: … WorldExtensionProviderType azure.resource` once it is
installed. `extensions/` is ignored, so the installation is never committed.
Headless and test runs use the fixture instead:

```text
dotnet run --project src/Puck.World -c Release -- --world worlds/debug/labs/granaries.puck --devices none --headless --extensions-config-file worlds/hosting/granaries.fixture.extensions.json
```

## How the board is dealt

`granaryStores` is a placement carrying a `deal` facet: a template whose children
are dealt from the keyed text row `granaryNames`, one child per cell, over the
template's own `distribution` region, here a 4 by 4 lattice of cell centres in the
table's frame (the lattice runs rows first, so slot `4 * row + column` is board
cell `4 * row + column`). A child is an ordinary placement row named
`granaryStores/<accountName>`, parented to the table at the offset it was dealt,
carrying the template's prototype and occupation volume. The template renders
nothing. `deal.variants` reads `granaryKinds` at the same key and maps the kind to
a piece: `StorageV2`, `BlobStorage`, `BlockBlobStorage` and `FileStorage` each deal
their own colours, and any other kind deals the grey plain piece.

The server's per-tick sweep (`WorldTick.SweepPlacementDeals`) re-deals only when
the source row, the variant row or the template changes. A cell that arrives takes
the lowest free `dealSlot`; a cell that leaves frees its slot and moves no
sibling; a re-authored variant re-deals that one child in place. Children land as
ordinary placement mutations under the world principal, so they journal,
`world.undo`, and replay through the one placement door.

## Reading the board

`granaryBoard` is the board facet's own row, over the grid `granaryGrid`: 1 on a
cell a piece stands on. The pieces are not bodies, so a rule finds the cell a piece
stands on from the volumes under it. Each of the 16 tiles carries influence
volumes on the channels `tile` and `bit0` to `bit3` (the bits of its own ordinal),
and a piece's reads of those channels add up to its cell; `granaryCellOf` holds
that cell plus one per account, and the occupancy row follows it.

Water and power are two providers at the board's rims, each an influence volume on
its own channel whose extents are bound to a stage row (`state.granaryIrrigationSelected`,
`state.granaryPowerSelected`). Three stages cover the corner cell, the 2 by 2 block
and the 3 by 3 block:

```text
granary.water 2
granary.power 1
world.state granaryWaterCoverage
world.state granaryPowerCoverage
```

Ordinary rules read `influence(water, granaryStores)[$each]` to address a dealt
child. The result counts distinct other providers covering the centre of the
target's first occupation volume, several matching volumes from one provider count
once, a missing target reads absent and a present target outside coverage reads
zero. The board's rules run one phase a tick in a cycle of twelve (`granaryPhase`:
clean the stale cells, find the pieces, follow the occupancy, read the water and
power coverage, count the tallies, read the piece under the cursor), because the
engine prices a tick's rule work as the dearest of rules gated on different
values of one slot; a change to the feed or a stage settles within one cycle,
0.4 s. Coverage rows write only when a value changes, and an account that leaves
has its cells cleaned on the cycle after its piece goes.

A placement's `spatial` array describes named local volumes. `Occupation` reserves
the piece's space, `Clearance` reserves access around it, and `Influence` is
nonblocking coverage on an author-defined channel. They use finite boxes or spheres
with height, local offsets, placement scale and yaw. A volume whose extents read a
state row is compiled again when the row changes. A deal's `preserve` and `reflow`
settings (not used by this board) let an instance own its transform and facets and
let a guarded, undoable batch rearrange footprints
([placement deals](../../src/Puck.World.Schema/WorldPlacementDeal.cs)).

## Playing at the table

The default character starts at the table's south edge, close enough to sit. Press the context
button (E or the pad's RB) to sit facing the lectern and look down at the board.
The [tabletop controls](../standard/contexts/tabletop.puck) apply while seated.

| Device | Move the cursor | Stand up |
|---|---|---|
| Mouse | Point at a cell | E |
| Keyboard | W A S D or the arrows | E |
| Pad | Left stick or d-pad | RB |

A blue outline marks the cursor's cell, starting at cell 0. The lectern screen
shows the feed line, account, water and power tallies, and the cursor's cell.
When the cell holds a piece, the lectern shows its name, region, kind and SKU.

| To | Console line |
|---|---|
| Put the cursor on a cell | `world.state.cell.set granarySeat cursor <0..15>` |
| Read the pieces and cells | `world.state granaryNames`, `world.state granaryCellOf`, `world.state granaryBoard` |
| Read the account under the cursor | `world.state granarySel` |
| Read the feed and the tallies | `world.state granaryFeed`, `world.state granaryNote`, `world.state granaryTally` |
| Read what the host reports about the feed | `world.extensions` |
| Stage a provider | `granary.water <0..2>`, `granary.power <0..2>` |

## Tests

[Prior-art `granaries-tests.puck`](../../experimental/debug-world/granaries-tests.puck) seeded the feed rows as the
observation would and checked the cells, the coverage, the inspected piece, a
provider shrinking back, an account leaving and the not-connected board.
`GranaryContentLawTests` (`tests/Puck.World.Games.Tests`) locks the authored
structure and the deal sweep's quiet tick.
