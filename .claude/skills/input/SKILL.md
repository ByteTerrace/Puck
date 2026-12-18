---
name: input
description: >-
  Use when modifying Puck.Input or seat input channels, modes, ingress epochs,
  inputPatterns, bindings, overlays, pointer capture, controllers, or haptics.
  Not for .puck syntax.
---

# Input

## Current terrain

| Area | Primary owners |
|---|---|
| Channels & modes | `WorldChannelTable`, `WorldInputCatalog`, `WorldInputOwner.Switch` (defaults in `worlds/standard/inputs.puck` and `worlds/standard/contexts/`). |
| Simulation ingress & gestures | `WorldInputProducer`, `WorldInputBatch`, `WorldInputRuntime`, `CompiledWorldInputPattern`. |
| Bindings & always-active plane | `WorldBindingComposer`, `WorldSeatBindings`, `InputRouter`, `IAlwaysActiveInputBindings` (defaults in `worlds/standard/controls.puck`). |
| Pointer capture & surfaces | `WorldPointerRayCapture`, `WorldPointerSurfaces`, and authored screen routes ([authority](../puck-world/references/authority.md#boundary-handoff-and-control)). |
| Physical devices & haptics | `GamepadManager`, `InputArbiter`, `IGamepadOutput` in `Puck.Input`; native transport in `Puck.Platform*` ([input reference](../../../docs/reference/input.md)). |
| Linux controller paths | `LinuxGamepadRule`, `LinuxGamepadDirectory`, `EvdevGamepadSource`, `SteamDeckMotionLink`, `SteamSharedWrites` ([one path for each controller](../../../docs/reference/input.md#linux-one-path-for-each-controller)). |

## Determinism & ingress invariants

- **Intra-tick order & epochs:** Preserve sample order and producer input epoch at ingress. A mode switch consumes the switch edge, rejects prior-epoch input, and releases held actions unless the authored transition explicitly preserves them.
- **Two writers, one ordered history:** `WorldInputOwner.TryAdmit` admits producer profiles while `WorldInputRuntime.TryPress` buffers owner `body.press` inputs (admitted once per tick before body steps via `WorldInputRuntime.AdmitScripts`). Non-owner presses, tapes, and scoped replays admit on the body through `WorldBody.AdmitBodyScripts`. Every entry orders via `WorldInputOwner.Place`, nothing publishes mid-kit-step, and bodies read only admitted images (`WorldInputRuntime.OwnScriptImage` vs. the tick pass).
- **Authority gestures vs. host bindings:** Put authority-judged taps, holds, chords, and axis sequences in `inputPatterns` (shared consumption group for competing gestures; `inputMatch` reads, `consumeInput` claims only on committed firing). Binding activators stay host-side mappings in `WorldBindingComposer`.
- **Pointer capture frame-timing trap:** A pointer press retains its landing context until release. Because `WorldPointerRayCapture` turns a presented frame into seat input (ray, contacts, `pointer` context flips), any seat driven by a deterministic program or route must yield from it (`YieldSeat`) so tick-N input depends only on document, program, and tick.

## Controller hazards

- Most pad bindings in `worlds/standard` are deliberately left unbound for the owner to assign.
- **One controller, one path:** Linux shows a controller as `hidraw`, evdev and Steam's virtual pad at once. Decide only in `LinuxGamepadRule`; a source that judges for itself makes two pads of one.
- **Steam's controller is Steam's:** The raw Deck stream goes on behind a Steam menu and ignores the player's layout, so take no controls from it. `GamepadManager.Drain` withholds Deck motion until a focused seat opts in. A touch-opened menu can be invisible. The host log holds bounded signed IMU observations. `HidWriteScope` stops every other write at the transport, the parser's `Dispose` included.
- **Steam's variables do not say whether Steam Input is on:** They are the same either way and list controllers that are not plugged in. Trust the virtual pads, Steam's listing and `localconfig.vdf`.
- **Deck ownership is Linux-only:** `Win32HidDeviceSource` leaves the built-in Deck alone. Windows has no Steam ownership rule for that controller and gives its HID parsers unrestricted writes.

The installed [Setup check](../../../src/Puck.Launcher.Setup/README.md#checking-the-installed-release)
uses an embedded world with private controls. The Linux suite compiles the same `UinputPad` driver.
Keep the device name visible through the kernel and check movement and camera rotation separately.

## Verify

Inspect live channels with `world.affordances` and active binding pages with `player.bindings`. When modifying mode switches or gestures, script the same action across a mode boundary and test competing tap/hold patterns in one consumption group.

## Route adjacent work

| Skill | Use when the task involves |
|---|---|
| [puck-dsl](../puck-dsl/SKILL.md) | Authored channel, binding, and rule grammar. |
| [puck-world](../puck-world/SKILL.md) | Seats, presentation, and native OS input seams (`references/media-and-platform.md`). |
| [world-operator](../world-operator/SKILL.md) | Live World runs and scripted input verification. |
| [state](../state/SKILL.md) | Rule firings and journaled input consumption. |
