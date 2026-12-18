# spirv-emit: the slice's shaders from our own SPIR-V emitter

    dotnet run spirv.cs -- out
      vert 908 B, frag 464 B; both emitted in 30.1 us median, 49.6 p90, 21.9 min (200 runs; first, with JIT, 7496 us)
    spirv-val --target-env vulkan1.3 out/shape.vert.spv   -> valid
    spirv-val --target-env vulkan1.3 out/shape.frag.spv   -> valid
    (spirv-val from Vulkan SDK 1.4.363.1, a test-time tool only)

The first run was invalid: `OpConstant` was written with its result id before its result type ("Id 2 is defined more than
once"). spirv-val found it at once; the fix put the operand order in one typed helper. Lesson for the back end: typed
instruction builders (the Forge emitters' discipline) and spirv-val in every back-end test.

Not yet run: creating VkShaderModule and a graphics pipeline from these bytes on NVIDIA (this PC) and RADV (Steam Machine,
Deck); that is slice step 3.
