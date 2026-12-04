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
| A probe reading that camera | probe `screen-meter` (the standard `average` kind) | its run ends at the cut, then starts again on the camera's next frames, which no longer carry the session, and reads the blank screen |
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

1. **The room's light.** Read which buffer lights the room, not its pixels.
   `world.residency` prints a `lighting-bind` line for the boot residency
   (`SdfWorldTables.DescribeLightingBind`): `screen-emission=` names the
   buffer the views bind for the screen's direct light, `published` (the
   reduction of the screen's picture) or `neutral` (zeros, no light), with the
   reduction's `generation=`, its `label=` and whether the frame's latch
   `allowed=` it. `world.probe 0 0.05 -1` ends with the irradiance volume's
   `[sdf.mesh-gi]` line, whose `floor=` and `withdrawals=` say whether the
   volume has withdrawn light it was relit under. Settled before the cut:
   `screen-emission=published`, a generation, `label=spans:<n>` (the spans of
   the session's route: its access and its mirror's ingress) and `allowed=yes`. The screen is a display, whose light is direct
   only, so the volume holds none of it: `floor=0 withdrawals=0`.
2. **The cut and the return.** Cut, then read check 1 again at once and after
   a second. The frame after the cut reads `screen-emission=neutral
   generation=none`, even while the old reduction is still in flight: the
   settle forgot the reduction whose span ended. A later reduction made from
   what the screen shows now (the stand-in) may bind again, at a higher
   generation, with a label naming no ended span (`public`). `floor=` and
   `withdrawals=` do not move, since the volume held none of the display's
   light. Grant again: the picture's light returns only once a reduction made
   from new content has been submitted, at a higher generation again, with
   `label=spans:<n> allowed=yes`. A presented burst
   (`world.screenshot <path.png> presented 8`) shows the stand-in and walls
   without the last picture's colour; judge it only beside the readout.
3. **The probe.** `probe.status screen-meter` reads `state=running` with
   `cycles=` climbing before the cut. At the cut its run ends (`cycles=`
   starts again from zero): the camera's frames that carried the session are
   withheld, so a frame from before the cut is never read. The next frames
   show the stand-in, carry no session and are readable, so a new run reads
   the blank screen within a few ticks (its mean colour falls, on this lab
   from about 0.17 to 0.05), and after the return another new run reads the
   picture again. An idle
   probe always names why: `waiting=` for what is still coming, `fault=` for a
   refusal or a run that ended, and a run that ends or fails to attach also
   writes one `[probe: screen-meter in world '<name>': <fault>]` line to the
   log. The check runs on every host: on Windows the
   kernel runs on a Direct3D 11 device of its own, reading the camera's export
   as a shared texture, and on Linux it runs on the Vulkan render device itself,
   reading the export as one of that device's images.
4. **The comparison.** `world.compare hold` before the cut. After it,
   `world.compare diff` is refused, and a hold taken after the return is
   accepted.

### The cut from the console

The cut is the grantee's `observe all` row revoked in the `shown` world:

```text
world.revoke session:0:1 observe all instance:<instance>
world.grant session:0:1 observe all budget:64 instance:<instance>
```

The trailing `instance:<name>` addresses the `shown` world's table, because
the boot world holds no row for this session. `world.grants instance:<instance>`
lists that table. Stopping the instance (`world.instance.stop <instance>`) is a
terminal cut: it ends the session for good, so nothing returns.
