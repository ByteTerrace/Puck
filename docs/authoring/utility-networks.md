# Utility networks

A utility network is power, water, data or anything else that pools along links:
producers and consumers are ports, cables, pipes and radio hops are links, and
every port a path of switched-on links reaches shares one group whose supply
and demand pool. The standard's [utilities module](../../worlds/standard/utilities.puck)
builds one from rows you declare; the [utilities lab](../../worlds/debug/labs/utilities.puck)
shows three running.

## Declare a grid

You own the inputs, under names of your choosing, so you seed them, grant
their editing and save them:

```puck
import "../standard/utilities"

state {
  world {
    table powerPorts capacity(16) {
      "1" = 1
      "2" = 1
    }
    table powerFrom: Int capacity(32) {
      cable = 1
    }
    table powerTo: Int capacity(32) {
      cable = 2
    }
    table powerSupply: Int capacity(16) bounds(0..1000000) {
      "1" = 60
    }
    table powerDemand: Int capacity(16) bounds(0..1000000) {
      "2" = 30
    }
  }
}

utilityGrid(name: "power", ports: "powerPorts", from: "powerFrom", to: "powerTo", supply: "powerSupply", demand: "powerDemand", capacity: 16)
shareSupply(grid: "power")
```

- **Ports** are the keys of a keyed row, positive whole numbers spelled as keys
  (`"7"`). The value is yours, so a row of the ports' models can be the ports
  row.
- **Links** are keys in two Int rows naming their ends. A link may point at a
  port not yet built, repeat another, or go both ways; it joins its ends
  while both are ports.
- **Supply and demand** are Int rows bounded inside 0..1000000, so every total
  and share fits an Int.

`utilityGrid` declares what it derives, each row named after the grid:
`powerGroup` (each port's group, its least port id), `powerAvailable` and
`powerNeeded` (each group's totals, under its group id), `powerSupplied` and
`powerDemanded` (each port's amounts as the totals counted them),
`powerChanged` (the ports the policy serves next), `powerRevision` and
`powerServed` (what the policy serves). Every derived row is written only by
its rule. The module's header lists them.

## Choose a policy

A policy is an ordinary rule that sweeps `<grid>Changed`, writes
`<grid>Served` and removes each port it handled. The standard has two:

- `shareSupply(grid:)` serves every port all it asks while its group supplies
  enough, and otherwise its demand scaled by supply over demand, rounded down.
- `serveAllOrNothing(grid:)` serves every port all it asks while its group can
  serve every port, and nothing otherwise.

Write your own the same way: read the port's group, the group's totals and the
port's held demand, and handle a port with no group (it left) by removing what
you served it. Only ports whose group, amounts or group totals moved are
marked, so a supply edit wakes one group and a cut wakes only the ports it
moves. Edit a policy and reload: the grid marks every port once, so the new
policy serves them all.

## Switch and reach

Pass an `active` row to `utilityGrid` and a link joins its ends only while its
cell there is positive. `linkReach` writes one from a switch row and, for radio
links, from positions and reach in millimetres: a radio link joins while one
end's reach covers the other, the boundary included. Positions can come from
any rule, so a port can move. The lab's power grid is wired this way.

## Build live and keep it

The console edits ports, links and amounts like any other state
(`world.state.cell.set powerFrom spur 4`), through the same grants and undo.
Write a link's switch last when you build one cell at a time.
`world.save.state powerPorts powerFrom powerTo` writes the named tables' live
cells into the loaded source as their seeds and leaves everything else as
written; `world.save` to a `.world.json` keeps the whole running state
instead.

## What it is and is not

The grouping is the [`components` transform](../reference/state/transforms.md#group-a-graph-with-components),
which pools totals per connected group. It models no pressure, voltage, loss,
per-link capacity or direction: a group's supply serves its whole demand
however the links run. A grid holds at most as many ports and links as a keyed
row holds cells (4,096), and separate grids are separate graphs: to pool across
districts, make each district's group a port of a grid of districts, its supply
and demand that group's totals.
