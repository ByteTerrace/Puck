# Night Shift

Light all six greenhouses and draw enough moths into the light. When the exit in the southwest turns green, walk onto it. Each win raises the next shelter target by eight moths, from 128 up to 208. A shift ends after ten minutes or when your heat runs out. The next shift starts three seconds later.

## Play

Connect a pad before starting. Move the blue keeper with the left stick. Cross between rows at either end of the greenhouse.

- Walk over a purple depot to take up to four cells. Step onto an amber socket to install up to two. Light spreads through doorways. A lamp with one cell stays dark.
- Stand in the light to warm up. Hold the south button to shield yourself when crossing a red beetle's path. Release it to warm up again. An unguarded hit stuns you for a second, costs six seconds of heat and breaks one carried cell if you have one.
- Press the east button to burn one carried cell for up to fifteen seconds of heat. A full heat bar lasts thirty seconds in darkness without the shield.
- Every 30 seconds each depot regains one cell and a surge knocks out one lit lamp if any are burning. Its light fades over 1.2 seconds. Save a cell for the repair or burn it for heat and detour to a depot.

The floor previews the next step of spreading light. The tick determines actual warmth, lamp replenishment and moth behaviour, including when the world runs without a graphics card.

The bars below the floor show heat, carried cells, sheltered moths against the target and time before the surge. All four turn green on a win or red on a loss.

## Why the west door matters

The first delivery took 34 seconds, beating the old 45-second storm with the shield held down. Now a full bar buys 15 seconds of shielding, and the first storm catches the keeper on the way home. Losing one lamp used to darken every house. Only its pool fades now. With seed `1234` the east detour took longer than the next storm allowed. The west door lets you repair the north row and get home with nearly six seconds to spare.

## Watch a shift without a window

From `experimental/vNext`, use [the Release compiler](../../spec/author.md#set-up). The first command replaces the save under `out/watch`. The second resumes it.

```powershell
puckc run worlds/nightshift --out out/watch --fresh --seed 1234 --ticks 1629
puckc run worlds/nightshift --out out/watch --ticks 576
```

An empty pad slot starts the scripted stick. It alternates between shielding at crossings and walking unguarded into a patrol. The first command wins with 256 moths sheltered. The second loses with two broken cells and no heat. The counters `Shift.wins`, `Shift.losses` and the fastest winning time `Shift.best` in ticks survive the restart. Once a pad takes control, disconnecting it leaves the keeper still.
