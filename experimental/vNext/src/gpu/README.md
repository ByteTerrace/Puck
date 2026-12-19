# The GPU

The Vulkan 1.3 executor ([`spec/frame.md`](../../spec/frame.md)), one image of each module for every OS. What it needs of the platform comes
through the [Os](../os/os.puck) interface.

| Module | What it does | Who calls it |
|---|---|---|
| [`gpu`](gpu.puck) | the frame session: open, pace, begin a frame, present it, close; its `Block` holds the others' | the platform thread opens and closes, the frame thread the rest |
| [`device`](device.puck) | the instance, the device with its commands, what the two and the surface can do, formats and memory types | made at open; read by every thread and written by none after |
| [`swapchains`](swapchains.puck) | built and retired, handed over at a frame boundary | the swapchain worker (`work`), the frame thread's side of the handover, the platform thread (`resized`) |
| [`timing`](timing.puck) | when the surface says a frame was seen, and when a wait for a present came back, told to the pacer | the frame thread; `begin` with the swapchain that the worker builds |
| [`pacer`](pacer.puck) | when each frame starts, from times alone: it imports nothing | the frame thread; `mode_cycle` the platform thread; `begin_display` the worker |
| [`drawing`](drawing.puck) | a frame program's pipelines and resources (`prepare`), its recording into a view (`execute`), and the offscreen view | the worker prepares, the frame thread executes |
| [`vulkan`](vulkan.puck) | module `Vk`: Vulkan's structures, numbers and commands, written by [`bootstrap/Vulkan`](../../bootstrap/Vulkan/engine.txt) | all but the pacer |

**Memory.** Each module exports its `Block`, and says beside each field which thread writes it. `Gpu.Block` holds them all, and whoever hands
over the memory asks for `size(Gpu.Block)` (the node's `Frames`, `room`; law `gpu/block`). A caller passes a module the blocks that the work
touches, so a call says what it may write. There is no facade: the node calls the module whose work it wants done.

**Vulkan's names.** A structure is `Vk.ImageCreateInfo`, its members as in C, a value `Vk.Format.r8g8b8a8_srgb`, a command
`Vk.createImage(&d.vk, &info, out)`. `Vk.startImageCreateInfo(&info)` makes it all zero but its type, and `Vk.append(tail, next)` chains one
after another. To use more of Vulkan, name it in `bootstrap/Vulkan/engine.txt` and run the tool; `vulkan/no-others` refuses what nothing uses.

**The shape of a call.** What one command is given lies in one struct on the stack of the function that makes the call
(`PipelineCall`, `Submission`, `Presentation`), and a function that takes it by reference fills it and calls.

## Laws

`gpu/calls` runs the node's own window code over a stand-in for the driver (`bootstrap/Laws/GpuStandIn.cs`), on any machine, and compares every
call and every byte of every structure with [`spec/vectors/calls`](../../spec/vectors/README.md#calls). An edit that should change nothing
changes no line; where one should, `--write-vectors` writes the recording again and the diff shows a reviewer which calls changed. The
stand-in also refuses a wait for what nothing will signal, a fence reset while in flight, and anything not destroyed once before its device.
`gpu/pace-*`, `gpu/scanout-*`, `gpu/completions-*`, `gpu/no-clock-pace` and `gpu/startup-paced` run the pacer alone, and hold each of its
decisions to a recorded digest; with `PUCK_PACER=<directory>` they write the decisions there, to compare with another revision's.
`measure/gpu-frame` times a frame of the engine's own code. `gpu-win/` and `gpu-linux/` run on the device.
