# The GPU

The Vulkan 1.3 executor ([`spec/frame.md`](../../spec/frame.md)), one image of each module for every OS. What it needs of the platform comes
through the [Os](../os/os.puck) interface.

| Module | What it does | Who calls it |
|---|---|---|
| [`gpu`](gpu.puck) | the frame session: open, pace, begin a frame, present it, close; its `Block` holds the others' | the platform thread opens and closes, the frame thread the rest |
| [`device`](device.puck) | the instance, the device (discrete before integrated, virtual, other) with its commands, what the two and the surface can do, and the format | the platform opens and closes it. Only the worker can replace a lost surface |
| [`swapchains`](swapchains.puck) | built and retired, handed over at a frame boundary | the swapchain worker (`work`), the frame thread's side of the handover, the platform thread (`resized`) |
| [`pacer`](pacer.puck) | when each frame starts, from times alone: it imports nothing | the frame thread |
| [`drawing`](drawing.puck) | a frame program's pipelines (`prepare`) and its recording into a view (`execute`) | the worker prepares, the frame thread executes |
| [`vulkan`](vulkan.puck) | module `Vk`: Vulkan's structures, numbers and commands, written by [`bootstrap/Vulkan`](../../bootstrap/Vulkan/engine.txt) | all but the pacer |

**Memory.** Each module exports its `Block`, and says beside each field which thread writes it. `Gpu.Block` holds them all, and whoever hands
over the memory asks for `size(Gpu.Block)` (the node's `Frames`, `room`). A caller passes a module the blocks that the work
touches, so a call says what it may write. The node calls the module whose work it wants done.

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

**Vulkan's names.** A structure is `Vk.ImageViewCreateInfo`, its members as in C, a value `Vk.Format.b8g8r8a8_srgb`, a command
`Vk.createImageView(&d.vk, &info, out)`. `Vk.startImageViewCreateInfo(&info)` makes it all zero but its type, and `Vk.append(tail, next)` chains one
after another. To use more of Vulkan, name it in `bootstrap/Vulkan/engine.txt` and run the tool.

**The shape of a call.** What one command is given lies in one struct on the stack of the function that makes the call
(`PipelineCall`, `Submission`, `Presentation`), and a function that takes it by reference fills it and calls.

## Laws

`gpu/edits` runs the node's own window code over a stand-in for the driver (`bootstrap/Laws/GpuStandIn.cs`) through a session of shader edits.
The stand-in refuses a wait for what nothing will signal, a fence reset while in flight, a second acquire on a signalled semaphore, presenting
the wrong acquired image, and anything that outlives its device. `gpu/values` runs random shaders on the device, and `played/run` the slice in its window.
