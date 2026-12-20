# Vulkan executor

See the [frame contract](../../spec/frame.md) and [Os](../os/os.puck).
To add a Vulkan command or type, list it in [engine.txt](../../bootstrap/Vulkan/engine.txt)
and run `dotnet run --project bootstrap/Vulkan -c Release` from `experimental/vNext`.
Use the generated start function to initialize each structure's type.

**Ownership.** The platform thread opens before the helpers start and closes after they join. While they run, a resize can only request
a check. The frame thread hands a swapchain to the worker by writing `go` when it has no image to submit. The worker
publishes the next chain before it gives the `turn` back. A timeout ends the wait, with the chain still in the worker's hands.
The frame thread says through `use` that the screen needs a retiring chain no more. Each slot remembers what its submission
fence covers: the previous presentation of the image it acquired and waited on, and with it earlier chains on the same queue.
The frame publishes this as soon as it waits successfully, before trying to acquire again. Aligned reads of those
words follow [PIR §3.4](../../spec/pir.md). The worker destroys released chains before building during handover.
Between handovers it must take the frame gate to destroy. The handover can outlast the gate.

A program slot owns the buffer of what it shows, made and freed by the worker while no frame draws from that slot. Each frame in flight has its own
room in it, which the frame thread writes after the slot's fence.
The worker fills the spare program slot after `Frames.spare_free`. It publishes the slot number before the scene number in
`Frames.ready`. The frame thread leaves the requested digest, schema and size intact until the worker answers. If a newer
scene overtakes a prepared program before its first use, the frame returns that slot immediately. After three submissions
of a program it did take, the frame thread releases the previous slot.

The caller of `Drawing.prepare` keeps the program bytes until the slot is reused or closed. The node releases each
store view then, or immediately on refusal. The shader bytes can go as soon as Vulkan returns from shader module creation.

**Failed frames.** On recoverable failures the frame thread retries recording into the same acquired image until submission consumes the semaphore.
There is no second acquire, fence wait or handover in between. A failed attempt does not advance the node's count of frames in flight.
At close, a wait-only submission consumes any outstanding acquire. A submit reporting device loss may already have
consumed it, so the node stops without resubmitting. The platform drains the device before destroying the chains,
semaphores and views. A failed idle wait leaves them intact for retry unless the device is lost.
An open that fails before the first frame has no queue work and destroys its partial setup directly.
