# Vulkan executor

See the [frame contract](../../spec/frame.md) and [Os](../os/os.puck).
To add a Vulkan command or type, list it in [engine.txt](../../bootstrap/Vulkan/engine.txt)
and run `dotnet run --project bootstrap/Vulkan -c Release` from `experimental/vNext`.
Use the generated start function to initialize each structure's type.

## Swapchain handoff

Follow the [retirement and drain order](../../spec/frame.md#1-the-vulkan-executor).
The frame thread hands ownership to the worker through `go`. The worker
publishes the replacement before returning `turn`. A timeout leaves
ownership with the worker. Publish fence coverage through `use` before
the next acquire. The handoff can outlast the frame gate.

## Program slots

A program slot owns the buffers for shown fields and computed elements. The worker allocates and releases them while no frame draws from that slot. Each frame in flight has its own
room in it, which the frame thread writes after the slot's fence.
The worker fills the spare program slot after `Frames.spare_free`. It publishes the slot number before the scene number in
`Frames.ready`. The frame thread leaves the requested digest, schema and size intact until the worker answers. If a newer
scene overtakes a prepared program before its first use, the frame returns that slot immediately. After three submissions
of a program it did take, the frame thread releases the previous slot.

The caller of `Drawing.prepare` keeps the program bytes until the slot is reused or closed. The node releases each
store view then, or immediately on refusal. The shader bytes can go as soon as Vulkan returns from shader module creation.

## Failed frames

Follow the [submission rules](../../spec/frame.md#5-the-frame-thread).
Between retries never acquire again, wait on the fence or hand over the
chain. At close use a wait-only submission for any outstanding acquire.
An open that fails before the first frame has no queue work and destroys its partial setup directly.
