# MangoHud's logger thread outlives its unloaded layer

## What breaks

A Puck World running with MangoHud's Vulkan layer active can end with SIGSEGV (exit 139) after its normal
shutdown lines when it quits. On the Deck, release 0.1.0-test.29959119 started with `--frame-bar steamdeck` and
`world.render-scale auto on` crashed this way on `quit`; the same release without the frame bar and auto scale
quit cleanly.

MangoHud's logger runs on a `std::thread` that sleeps in `nanosleep` for the log interval. The Vulkan loader
unloads the layer's library at `vkDestroyInstance`, while the thread is still asleep inside it; when the thread
wakes, it returns into code that is no longer mapped. Both crash frames resolve against one base of
`/usr/lib/libMangoHud.so`: frame 1 is libstdc++'s `execute_native_thread_routine` (a static copy inside the
layer), frame 0 the return from `nanosleep` in a `sleep_for` loop. The core shows frames "in no named module"
because the library is gone by the time the thread runs.

## Where

- MangoHud `0.8.3.rc1.r24.g33c2c7dd-4` (SteamOS package), its Vulkan layer.
- Seen on a Steam Deck (SteamOS 3.9.8). On a Steam Machine (AMD NAVI33, SteamOS 3.9.8, the same MangoHud) the
  same release, frame bar and auto scale quit cleanly six times (desktop session and nested gamescope), so the
  crash depends on the logger's timing against the unload.

## Reproduction

Start a World with MangoHud's layer loaded and its logger running, then quit it while the logger sleeps:
`MANGOHUD=1 Puck.Launcher.Stub --frame-bar steamdeck --devices none`, send `world.render-scale auto on`, then
`quit`. It is timing-dependent; the Deck's core (`coredumpctl info Puck.World`) shows the two frames above.

## What Puck does about it

Nothing: the World destroys its Vulkan instance at quit as it must, and the layer, not the application, owns its
threads. The fix belongs in MangoHud: join (or stop and join) the logger thread before the layer can be unloaded,
for example from its `vkDestroyInstance` hook.

## Report

Not filed: filing is the owner's call.
