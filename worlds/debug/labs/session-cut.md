# The session cut lab

[session-cut.puck](session-cut.puck) is a closed room on the stage, lit only by
a screen that shows another world through a session. That world,
[session-cut-shown.puck](session-cut-shown.puck) (the destination `shown`:
three coloured columns under a held midday), admits the screen's session and
decides what it may see. The lab proves what a viewer loses when that world
stops letting the session see: the
[withdrawal chokepoint](../../../docs/plans/disclosure/withdrawal-chokepoint.md#the-build-order)'s
three offscreen checks.

Everything that shows the session carries the session's right to be seen, and
loses it at the cut:

| What | Where | What the cut does to it |
|---|---|---|
| The screen's picture | screen 0, the session source naming `shown` and its camera `shown` | shows the stand-in until the next delivery |
| The light the picture casts | the room's walls, through the screen's emission | falls to neutral, and returns only after a reduction made from new content |
| A camera filming the screen | camera `screen-eye`, on the room's east side | its exported frames are withheld |
| A probe reading that camera | probe `screen-meter` (the standard `average` kind) | its run ends with "view export withheld" and starts again once the camera's frames are readable |
| A held frame comparison | `world.compare hold` taken while the screen shows the session | refused after the cut |

The seat boots in the room's middle, facing the screen (`hero`).

## Names the recipe needs

The screen's session is admitted by the `shown` world, not by the lab, so it
lives in that world's grant table. Two names identify it, and the authority
narrates both when it opens the session:

```text
[world.screen: boot session 0 -> destination 'shown' resolved to instance '<instance>' generation 1 (new) as session:<n>:<epoch> disclosed Replica]
```

- `<instance>` is the running instance of `shown`; `world.destinations` lists it
  too.
- `session:<n>:<epoch>` is the grantee. The first session a fresh `shown`
  admits is `session:0:1`.

The admission row (`sessionAdmissionRow`,
[visitors.puck](../../standard/visitors.puck)) grants the session
`observe all`, and the session is delivered what it may see only while it holds
that row. Revoking it is the cut; granting it again is the return.

## The checks

Each check starts from a settled lab (the bake's done line printed and the
lighting converged, `world.exposure` steady).

1. **The room's light.** Read it settled: `world.exposure` (its `camera=` is
   the metered exposure, which the walls' light sets) and a presented burst,
   `world.screenshot <path.png> presented 8`. The walls take the columns'
   colours.
2. **The cut and the return.** Cut, then read again at once and after a
   second: `world.exposure` and a presented burst. The screen shows the
   stand-in and the walls lose its light (neutral, not the last picture's
   colour), even while the old reduction is still in flight. Grant again: the
   light returns only once the screen has shown new content and its light has
   been reduced from it.
3. **The probe.** `probe.status screen-meter` reads a run with readings before
   the cut. After the cut it reports the run ended with "view export withheld",
   and after the return a new run.
4. **The comparison.** `world.compare hold` before the cut. After it,
   `world.compare diff` is refused, and a hold taken after the return is
   accepted.

### The cut from the console

The cut is the grantee's `observe all` row revoked in the `shown` world:

```text
world.revoke session:0:1 observe all instance:<instance>
world.grant session:0:1 observe all budget:64 instance:<instance>
```

`world.grant` and `world.revoke` do not take `instance:<name>` yet: they
address the boot world only, which holds no row for this session. Until they
do, stopping the `shown` instance ends the session, which ends its right to be
seen in the same way, though nothing brings it back short of booting the lab
again:

```text
world.instance.stop <instance>
```

Checks 1, 3 and 4 and the falling half of check 2 read the same after either.
