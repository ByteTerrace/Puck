# The graphics card works, not only draws

**This page ends** when it stands in [`spec/lang.md`](../../spec/lang.md) and [`spec/frame.md`](../../spec/frame.md).

A pass is `graphics`, and a shader may not use `fixed64`, 128 bits or most of std. So nothing of a game's logic can run there.

**Two steps; the first is worth landing alone.**
1. **The same arithmetic.** `u64`, `i64`, `fixed64`, `unit64` and what they need of 128 bits work in shaders, with the same bits as on the CPU: products rounded once, ties to even, `clamp`, `sat`, `wrap`. With that most of std's functions can be called there. The device must have 64-bit integers;
   say what a machine without them is told. `spirv/values` compares with the interpreter, `gpu/values` on the device.
2. **A pass that computes.** `compute` beside `graphics`: a kernel for each element of a grid, reading state as a drawing pass does, writing an array on the card that other passes read. (Form: yours to propose, close to the passes that exist.) What it writes can be drawn at once. Whether it may come back into
   state is the question of the paper: whole numbers and fixed-point are exact on every card, so it could, some ticks later; say what replay, a machine without the card and a world without a window would need.

**Take care of:** what the drivers of NVIDIA (here, the 2060), RADV (Steam Machine, Deck) and Intel do with 64 bits; the time that a shader takes to compile; bounds, which are proved and need no check on the card.

**Measure:** the light of Night Shift or the cave as a kernel. No window: `gpu/values` and the headless passes of `src/gpu` are enough; ask for a look at a picture when there is one.
