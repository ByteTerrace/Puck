# Night Shift

Light all six greenhouses and draw enough moths into the light. When the exit in the southwest turns green, walk onto it. Each win raises the next shelter target by eight moths, from 128 up to 208. A shift ends after ten minutes or when your heat runs out. The next shift starts three seconds later.

## Play

Connect a pad before starting. Move the blue keeper with the left stick. The top and bottom rows connect through the easternmost pair of houses.

- Walk over a purple depot to take up to four cells. Step onto an amber socket to install up to two. Light spreads through doorways. A lamp with one cell stays dark.
- Stand in the light to warm up. Hold the south button to shield yourself from red beetles at the cost of heat. An unguarded hit stuns you for a second, costs six seconds of heat and breaks one carried cell if you have one.
- Press the east button to burn one carried cell for up to fifteen seconds of heat. A full heat bar lasts thirty seconds in darkness without the shield.
- Every 45 seconds each depot regains one cell and a surge knocks out one lit lamp if any are burning. Take a cell back to repair it.

The bars below the floor show heat, carried cells, sheltered moths against the target and time before the surge. All four turn green on a win or red on a loss.

## Watch a shift without a window

From `experimental/vNext`, use [the Release compiler](../../spec/author.md#set-up). The first command replaces the save under `out/watch`. The second resumes it.

```powershell
puckc run worlds/nightshift --out out/watch --fresh --dice 1234 --ticks 1017
puckc run worlds/nightshift --out out/watch --ticks 576
```

An empty pad slot starts the scripted stick. It alternates between a shielded delivery route and an unguarded walk into a patrol. Check `Shift.phase`, `Moths.safe`, `Keeper.heat` and `Keeper.broken`. The counters `Shift.wins`, `Shift.losses` and the fastest winning time `Shift.best` in ticks survive the restart. Once a pad takes control, disconnecting it leaves the keeper still.
