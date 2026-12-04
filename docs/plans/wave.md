# The current wave

The one plan the three machines work from
([work as one team](../../.claude/skills/orchestration/SKILL.md#work-as-one-team)).
The lead rewrites it at the start of each wave and pushes it; each lead
updates its own rows as work moves. Open work that outlives a wave lives in
[open items](open-items.md).

## Landing

Whatever has reached `origin` at a landing time lands together in one batch
on `lead/winter`. The lead sets the times when the wave starts.

## Items

| Item | Owner | Depends on | State |
|---|---|---|---|
| Shared test scaffolding (the dedup sweep's item 5) | Steam Machine | nothing | in the lane's final build; pushed as soon as it hands back |
| One admission-facts record across tapes and checkpoints | RTX 2060 | nothing | running; lands at the first window after it is pushed |
| Menu rules refused every tick: per-player rows reserve room at layout, and growing one row stops relocating every column ([hand-off](open-items.md#start-here), step 4) | lead | a talk with the owner | not started |
| The moon as its own package, linked by the worlds that show it ([hand-off](open-items.md#start-here), step 4) | lead | a talk with the owner | not started |
| Plans coherence pass over `docs/plans/` | lead | nothing | done on a lane branch; lands at the next window |
| `puck` verb review | lead, with the owner | nothing | not started |
| Azure validation run on `lead/winter`, then `main` | lead | the dedup items above | held |
