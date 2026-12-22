# Vulkan executor

[Vulkan bindings](vulkan.puck) come from [engine.txt](../../bootstrap/Vulkan/engine.txt)
and the matching SDK registry. Change the list and run
`dotnet run --project bootstrap/Vulkan -c Release` from `experimental/vNext`.
Each structure sets its own type, and every member that a call does not name is zero.

## Swapchain handoff

Follow the [retirement and drain order](../../spec/frame.md#1-the-vulkan-executor).
The frame thread hands ownership to the worker through `go`. The worker
publishes the replacement before returning `turn`. A timeout leaves
ownership with the worker. Publish fence coverage through `use` before
the next acquire. The handoff can outlast the frame gate.

## Program slots

Each program owns separate slices for two [frames in flight](../../spec/frame.md#4-the-frame-program).
Wait for the frame fence before writing its slice.

Keep the requested digest, schema and size fixed until the worker answers.
After `spare_free` the worker fills the spare slot. Publish `ready_slot` before
`ready`. Return a slot overtaken before first use immediately. After a switch,
release the previous slot on the third submission of the new scene.

Keep program bytes pinned until slot reuse or close. A refusal releases them
immediately. Shader bytes can go as soon as Vulkan creates the shader module.
