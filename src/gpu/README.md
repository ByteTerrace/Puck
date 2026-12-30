# Cards

[Cards](cards.puck) says what the [node](../node/frames.puck) needs of a graphics card. The declaration of a node names
the one that it has: [VulkanCard](vulkan/card.puck) on Windows and Linux, and [WebCard](web/card.puck) in a
[page of the web](../../spec/web.md#6-the-picture). They share how a [frame program](../../spec/frame.md#4-the-frame-program)
is read and which bytes a pass gets. Under Vulkan this side keeps the swapchains, the pace, the barriers and what a frame
still uses, and a browser keeps these from a page.

[SoftwareCard](software/card.puck) draws on the processors, for a machine with no card that a node knows, and where
`puckc run --card software` asks for it. The stages of its frame programs are machine code
([frame programs](../../spec/frame.md#4-the-frame-program)), which the launcher maps as it maps the code of a world.
It draws into the `gpu` pool of the node, which [Cards](cards.puck) hands over with `lend`, and puts each band of the
picture where `Os.frame_buffer` says. Where the system names no such place, the picture stays with the card, and the
last one is stored as a file when it closes.

The rest is about Vulkan. Its [bindings](vulkan/vulkan.puck) come from [engine.txt](../../tools/bindings/vulkan/engine.txt)
and the matching SDK registry. Change the list and run
[puck-vulkan](../../tools/bindings/vulkan/vulkan.puck) in the checkout.
Each structure sets its own type, and every member that a call does not name is zero.

## Swapchain handoff

Follow the [retirement and drain order](../../spec/frame.md#1-the-vulkan-executor).
The frame thread hands ownership to the worker through `go`. The worker
publishes the replacement before returning `turn`. A timeout leaves
ownership with the worker. Publish fence coverage through `use` before
the next acquire. The handoff can outlast the frame gate.

## Stills

`begin_still`, `still`, `read_still` and `end_still` draw one frame into an image of their own and copy it to memory that this
side reads, with a fence of its own and in the queue of the frames. One is under way at a time. A page has none.

## Program slots

Wait for the frame fence before writing its [slice](../../spec/frame.md#4-the-frame-program).

Keep the requested digest, schema and size fixed until the worker answers.
The worker clears `spare_free` of the [scene](../node/scenes.puck)
before filling the inactive slot. Publish `ready_slot` before
`ready`. Return a slot overtaken before first use immediately. After a switch,
release the previous slot on the third submission of the new scene.

Keep program bytes pinned until slot reuse or close. A refusal releases them
immediately. Shader bytes can go as soon as Vulkan creates the shader module.
