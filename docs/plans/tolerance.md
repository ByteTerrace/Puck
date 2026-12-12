# The tolerance and its measure

What a view's tolerance does not yet decide, and what its measure does not yet read. The settled rule is in [rendering decisions](../decisions/rendering.md#quality-is-a-tolerance-against-the-reference-image): quality is how far a picture may stand from its reference in the display's own units, and no quality table names a count a tolerance decides.

## Counts a tolerance should decide

A quality table still authors each of these as a count. Each row is converted by giving its consumer an estimate of the error it shows, in pixels or levels, and admitting the cheaper answer while the estimate stays inside the member.

| Authored today | Member | The estimate it needs |
|---|---|---|
| `surface.aoSamples`, `shadowSearchTaps`, `shadowFilterTaps`, `glassFrostTaps` | light | The noise a tap count leaves in a term of known range, after the frames the history averages: a closed form from the term's variance |
| `reflections.steps` | light | The reach a march covers at a pixel's roughness before the irradiance volume answers within a level |
| `shadowTexels`, `distantShadows.texels` | edges, light | A texel's size on screen against the pixel at a contact and against the penumbra elsewhere |
| `farShadows.hertz`, `distantShadows.turnDegrees`, the nested table's `refreshHertz`, `indirectBudget.age` | lag | How far the picture moves a frame while the value stands still, so a held value is redrawn when its error would pass the member |
| `indirect` tier and `indirectLevels`, `skyFieldScale`, `bloom` | light | The pitch each samples at against the cell the member shares a term across |
| The nested table's `renderScale` and `shadows`, a `views.quality` row's `renderScale` | edges | Nothing new: a nested view is already measured on the pixels it is seen at, so each row should be the same tolerance applied to that view |
| `renderScaleFloor`, `dynamicResolution` | all | A controller that raises the scale under load between the look's own values and a ceiling a table sets for each member, moving only the members whose decisions change within a frame |

## Decisions the measure has judged

| Step | What it found | What closes it |
|---|---|---|
| The tile hold at rest, on other curves | A held tile restarts where the display would show its light move a level, read through the world's tone curve. It is measured only in the gallery, which authors no curve, and only on Direct3D 12 | The same check (`puck look --here --against "world.tolerance lag 1" --restore "world.tolerance lag 4"`) in a concept world that authors a tone curve, and on Vulkan |
| The hold in motion | With the standard's `detail` and `lobe` a moving view licenses no tile: about half fall to the view bound and a third are still gathering | Restate the two bounds as estimates of error in levels against `value`, as the restart at rest now is, and read the rows per chapter from the benchmark |
| What is left of the value error | At the stations the picture as played stands more than a level from its reference in 2.6 % of smooth pixels, two levels at the ninety-ninth percentile, and a light cell of one pixel does not move it | The tap counts and the reflection march a table still authors (the first table above) |
| A tier's cell | Unread. A cell of half a pixel bounds the smallest feature kept; the error a contoured surface shows is smaller. Whether a cell of a whole pixel still measures inside half a pixel of place decides whether the bake samples eight times what a display can show | Bake one world cold at `form` 0.5 and 1 into private stores and measure each against the other |
| Triangles a view cannot show | At the stations a view draws 15 million vertices for 3.7 million pixels at the bound. A mesh under the clustering size takes one level for all of it, from its nearest point | A level's triangles should follow the pixels it covers as well as its error ([visibility](visibility.md)) |

## What the measure does not read

| Step | Lands | Check |
|---|---|---|
| In motion | A route played in lockstep twice: each presented frame against the settled still of the same tick, which reads what reuse costs while the view moves | The two readings at rest agree with `puck look --reference`; a moving chapter prints place and value per frame |
| Which edge | An edge pixel's cause (a silhouette, a line, a shadow's contact) from the frame's own identity buffers, so `form` and `edges` are read apart | A still whose only change is a level reads as form alone |
| What moves by itself | The simulation's pause stops the boot instance; a hosted machine's screen still plays and reads as unstable. Hold every instance the view shows | The stations read under half a percent unstable |
| Lag | The frames a changed input takes to show within a level | A lamp switched in a still room reads its frames |
| Where a verdict is taken | The benchmark's chapters and the tour's stops carry the two readings beside their timings, so a frame verdict and its tolerance come from one run | A chapter's report names its place and value error |
| The other devices | Each partner reads its own table against its reference | The RTX 2060 and the Steam Machine report the same readings at their scales |

---

[Plans](README.md) · [The GPU frame's budget](frame-budget.md) · [Visibility](visibility.md) · [Rendering](rendering.md)
