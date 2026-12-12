# The tolerance and its measure

What a view's tolerance does not yet decide, and what its measure does not yet read. The settled rule is in [rendering decisions](../decisions/rendering.md#quality-is-a-tolerance-against-the-reference-image): quality is how far a picture may stand from its reference in the display's own units, a view meets its tolerance when at most one in a hundred of its pixels lies outside it, and no quality table names a count a tolerance decides.

## Counts a tolerance should decide

A quality table still authors each of these as a count. Each row is converted by giving its consumer an estimate of the error it shows, in pixels or levels, and admitting the cheaper answer while the estimate stays inside the member.

| Authored today | Member | The estimate it needs |
|---|---|---|
| `shadowTexels`, `distantShadows.texels` | edges, light | A texel's size on screen against the pixel at a contact and against the penumbra elsewhere |
| `farShadows.hertz`, `distantShadows.turnDegrees`, the nested table's `refreshHertz`, `indirectBudget.age` | lag | How far the picture moves a frame while the value stands still, so a held value is redrawn when its error would pass the member |
| `indirect` tier and `indirectLevels`, `skyFieldScale`, `bloom` | light | The pitch each samples at against the cell the member shares a term across |
| The nested table's `renderScale` and `shadows`, a `views.quality` row's `renderScale` | edges | Nothing new: a nested view is already measured on the pixels it is seen at, so each row should be the same tolerance applied to that view |
| `renderScaleFloor`, `dynamicResolution` | all | A controller that raises the scale under load between the look's own values and a ceiling a table sets for each member, moving only the members whose decisions change within a frame |

## What the readings found

Each row is a view that stands outside its tolerance, a cost the tolerance has not earned, or a decision the measure has not cleared.

| Step | What it found | What closes it |
|---|---|---|
| A view onto another view | At the official world's portals two stills of one configuration disagree on an eighth to a half of the picture, so the view has no verdict, and of what is left the frames the display shows stand a fifth outside the bound: a nested view renders at its own rate and meters its own exposure | Hold every view the picture shows for a reading's span, and read a nested view against its own reference |
| A light term's taps at the bound | At one level of value every sampled term reads the count that holds a level (32 rays, 32 shadow taps, 16 frost taps), which costs the surface pass about half as much again as the counts the standard authored. The lower tables keep their old cost by widening `value` | A term that reads taps where its estimate needs them: none where a blocker search finds a pixel lit or dark, and fewer where the light at stake is a small share of the pixel |
| The reflection march's budget | A ray that traces marches the whole budget, 256 reads, which costs the reflection pass about a third more than the 40 reads the standard authored, for rays under a fifth of a percent of the picture | A march whose finest level is the light cell's, so a ray reads the picture at the pitch its tolerance shares a term across |
| The tile hold at rest, on other curves | A held tile restarts where the display would show its light move `value` levels, read through the world's tone curve. It is measured only in the gallery, which authors no curve, and only on Direct3D 12 | The same check (`puck look --here --against "world.tolerance lag 1" --restore "world.tolerance lag 4"`) in a concept world that authors a tone curve, and on Vulkan |
| The hold in motion | With the standard's `detail` and `lobe` a moving view licenses no tile: about half fall to the view bound and a third are still gathering | Restate the two bounds as estimates of error in levels against `value`, as the restart at rest now is, and read the rows per chapter from the benchmark |
| Contact shading under the arcade cabinet | On the Steam Machine the floor strip under the night arcade's cabinet front shows striped contact shading, and the measure's error gathers there. The reference shows the stripes too, so no tolerance causes them. On the RTX 2060 under Direct3D 12 the same pose leaves that floor clean in the error map, whose misses lie on the wall band behind the cabinet screens | A pick of the strip names its placement and material; then the shadow's contact floor and the cascade's texel are read there on the Steam Machine against the RTX 2060 |
| A tier's cell | Unread. A cell of half a pixel bounds the smallest feature kept; the error a contoured surface shows is smaller. Whether a cell of a whole pixel still measures inside half a pixel of place decides whether the bake samples eight times what a display can show | Bake one world cold at `form` 0.5 and 1 into private stores and measure each against the other |
| Triangles a view cannot show | At the stations a view draws 15 million vertices for 3.7 million pixels at the bound. A mesh under the clustering size takes one level for all of it, from its nearest point | A level's triangles should follow the pixels it covers as well as its error ([visibility](visibility.md)) |

## What the measure does not read

| Step | Lands | Check |
|---|---|---|
| In motion | A frame presented while the view moves, against the reference of the same instant. The instant must stand while the reference is taken: a camera eases on in presentation time after the simulation is held, so a still taken later shows another pose. Lockstep holds presentation on a tick, which is the hold this needs, but a frame presented under lockstep loses its screen reflections some ticks after lockstep turns on, while the reflection pass still runs, so its frames are not a player's | Fix lockstep's presented frames. Then a move played in lockstep and held on a tick reads its first presented frame against the reference of that tick; a move that goes nowhere must read as the view at rest does |
| Which edge | An edge pixel's cause (a silhouette, a line, a shadow's contact) from the frame's own identity buffers, so `form` and `edges` are read apart and a sharp shadow edge is judged by `light` | A still whose only change is a level reads as form alone |
| What moves by itself | The simulation's pause stops the boot instance; a hosted machine's screen and a nested view still play and read as unstable, and a day clock is held by hand (`world.timeline hold`) | The portals read under half a percent unstable |
| A pinned exposure | A pin adapts nothing locally, so a pinned view shows another picture than a player's and eases to it over seconds. The measure leaves exposure alone and relies on its two stills to catch a meter that travels | A reading that holds exposure and its local adaptation as the view had them |
| Lag | The frames a changed input takes to show within a level, the irradiance volume under a moving day among them | A lamp switched in a still room reads its frames |
| Where a verdict is taken | The benchmark's chapters and the tour's stops carry the readings beside their timings, so a frame verdict and its tolerance come from one run | A chapter's report names its verdict |
| The other worlds and devices | The official world's four chapter ends are read on the RTX 4070 under Direct3D 12 and on the Steam Machine and the RTX 2060 at their own tables. On the Steam Machine the glass stands within, the stations and the night arcade read just outside (1.0 to 1.6 % of pixels against the bar's 1 %, five to six in a hundred of the edge pixels), and the portals have no verdict; the stations' still is partial, since the relight under that device's allowance never catches a held day. On the RTX 2060 every settled still reads outside: the glass 1.3 %, the arcade by day 2.2 %, and the stations 1.4 % and the portals 6.5 % with no verdict, 14 and 17 % of their pixels unstable. Its presented frames read 45 % outside at the glass and 80 % at the portals, against 1.3 and 6.5 % settled, and at the portals and the stations turning the reference on held the World baking and relighting past the look's 90 s. The look did not then name whether the World had settled under each capture. The concept worlds and the moon are unread | Each verdict world reads its route's stops; the Steam Machine's two misses are read by which edges fail (the far window frames and the foliage at the stations) before its table's `value` moves; the RTX 2060's chapters are read again now that the look waits for the World's own work and names each capture's settled stamp, so a presented miss is told from a relight still running |

---

[Plans](README.md) · [The GPU frame's budget](frame-budget.md) · [Visibility](visibility.md) · [Rendering](rendering.md)
