---
name: input
description: "Maps Puck input channels, modes, sub-tick ingress, inputPatterns, bindings, overlays, pointer capture, controller devices, haptics, and the always-active plane."
---

# Input

| Task | Start here |
|---|---|
| Name an authored action or assign a mode | `WorldChannelTable`, `WorldInputCatalog` and `WorldInputOwner.Switch`. See `worlds/standard/inputs.puck` and `worlds/standard/contexts/`. |
| Submit or match input in simulation | `WorldInputProducer`, `WorldInputBatch`, `WorldInputRuntime` and `CompiledWorldInputPattern`. |
| Add a physical binding or context page | `WorldBindingComposer` builds the per-seat profile for `WorldSeatBindings` and `InputRouter`. See `worlds/standard/controls.puck`. |
| Route mouse, touch or pen into a surface | `WorldPointerRayCapture`, `WorldPointerSurfaces`, and the authored screen route. [Control applications](../puck-world/references/authority.md#boundary-handoff-and-control) |
| Add a device or haptic output | `GamepadManager`, `InputArbiter` and `IGamepadOutput` in `Puck.Input`. The native transport lives in the platform project. [Device input](../../../docs/reference/input.md) |

## Contracts that bite

- Preserve intra-tick sample order and the producer's input epoch at ingress. A mode switch releases held actions unless the authored transition keeps them, consumes the switch edge, and rejects input from the prior epoch.
- Use `inputPatterns` for authority-judged taps, holds, chords and axis-crossing sequences. A binding activator is a host mapping. Give competing gestures one consumption group. `inputMatch` reads, and `consumeInput` claims the span only with a committed firing.
- An input owner admits two streams through `WorldInputOwner.TryAdmit`: its producer's profile, and its script stream, which the authority produces from the body's timed presses and tape when the actor is the owner itself (`WorldInputRuntime.AdmitScriptSnapshot`). Each stream is checked against its own image and event order; the history and holds follow the two images composed. Any other actor scripts through its own controller session. A body reads a scripted level only as admitted (`WorldBody.AdmitScriptInput`), never from the lane timer. [Input decisions](../../../docs/decisions/input-channels.md)
- Binding contexts are selected per seat. Keep page composition in `WorldBindingComposer`. Use `IAlwaysActiveInputBindings` for commands that must reach the host across pages.
- A pointer press retains the context it landed in until release. Follow `WorldPointerRayCapture` for when the authored view aims from the eye or uses the cursor.
- `WorldPointerRayCapture` is the one producer that turns a presented frame into a seat's input (its ray, its contacts and its `pointer` context, whose flip releases held actions the new context no longer binds), so what it sends depends on frame timing. A seat a program plays must yield from it (`YieldSeat`, called by the route player as it arms) so that program's input at tick N is a function of the document, the program and N alone.

## See it work

Inspect channel names with `world.affordances` and the current binding page through `help bindings`. Script the same action before and after a mode switch. Check held actions and the first accepted fresh edge. Use a tap and a hold against the same consumption group when changing gesture recognition. [Input decisions](../../../docs/decisions/input-channels.md)

## Route adjacent work

| Skill | For |
|---|---|
| [puck-dsl](../puck-dsl/SKILL.md) | Authored channel, binding and rule syntax. |
| [puck-world](../puck-world/SKILL.md) | Seats, view overrides and World runs. |
| [state](../state/SKILL.md) | Rule firings and journaled consumption. |
| [platform](../platform/SKILL.md) | Device discovery, native input and window events. |
