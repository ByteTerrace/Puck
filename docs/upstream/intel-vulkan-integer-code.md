# Intel's Vulkan compiler gets integer code around shifts and quotients wrong

## What breaks

Five patterns give a wrong integer, without an error or a validation message. `gpu/values` of the vNext laws fails on this GPU because of them.

1. **A rotate of a negated or absolute value.** The compiler joins `v << n` and `v >> (32 - n)` into its rotate instruction and drops the sign change of `v`.
2. **A clamp at zero after a right shift by a variable.** The compiler takes `int(x >> n)` for non-negative and drops the clamp, though `n` can be 0.
3. **A loop of five or more turns that only swaps the bytes of a value.** The result mixes bytes from before and after a swap.
4. **An absolute value divided by a variable.** The compiler drops the absolute value.
5. **A quotient beside another expression of the same value.** `p / 0xffffffff` in one branch is wrong if the other branch holds `p - 5`. Alone it is right.

## Where

Intel's Windows Vulkan driver 32.0.101.7085 on Iris Xe Graphics (Core i7-1255U), Windows 11. `gpu/values` holds on the NVIDIA and AMD GPUs that it runs on. No other Intel GPU or driver was tried.

## Reproduction

The first case as a whole fragment shader, compiled with glslang for Vulkan 1.3:

```glsl
#version 450
layout(push_constant) uniform P { vec4 f; uvec4 u; } q;
layout(location = 0) flat in uint k_;
layout(location = 1) flat in uvec4 a;
layout(location = 2) flat in uvec4 b;
layout(location = 3) flat in ivec4 c;
layout(location = 0) out uvec4 o0;
layout(location = 1) out ivec4 o1;
layout(location = 2) out vec4 o2;
void main() {
    uint x = a.x, y = a.y, k = a.z, p = q.u.y, r;
    uint v = 0u - x;
    r = (v << 7) | (v >> 25);
    o0 = uvec4(r);
    o1 = c;
    o2 = vec4(0);
}
```

The other cases replace the two lines that make `v` and `r`:

| Case | Code | Input | Right | Given |
|---|---|---|---|---|
| 1 | as above | `x = 1` | `0xffffffff` | `0x00000080` |
| 2 | `r = uint(max(int(x >> (y & 31u)), 0));` | `x = 0x80000000`, `y = 0` | `0` | `0x80000000` |
| 3 | the loop below | `x = 1`, `y = 1` | `0x01000000` | `0x01000001` |
| 4 | `r = uint(abs(int(x))) / y;` | `x = -6`, `y = 3` | `2` | `0x55555553` |
| 5 | `if (k == 0u) r = p - 5u; else r = p / 0xffffffffu;` | `k = 1`, `p = 0xcc42ecff` | `0` | `1` |

```glsl
for (int i = 0;;) {
    x = (x >> 24) | ((x >> 8) & 0xff00u) | ((x & 0xff00u) << 8) | (x << 24);
    if (++i >= 5 || y == 0u) break;
}
r = x;
```

SPIR-V defines each of these results: the shift counts lie in 0..=31, no divisor is 0, and unsigned arithmetic wraps. `spirv-val` accepts every module.

The random programs of `gpu/values` found all five. They were reduced one operation at a time. `--again gpu/values 5` meets the first, 134597 the first two, 15 the third, 94 the fourth and 88 the fifth.

## What Puck does about it

Nothing. This GPU is no priority, and the shaders of the others do not change for its sake.

These spellings are right:

| Case | Instead of | Right |
|---|---|---|
| 1, 2, 3 | `x >> n` | `bitfieldReverse(bitfieldReverse(x) << n)` |
| 4 | `uint(abs(int(x))) / y` | `((x ^ g) + (x >> 31)) / y` with `g = uint(int(x) >> 31)` |
| 5 | | none found |

With the first in place of every right shift of a value that is not constant, 46 of the seeds 1 to 50 of `gpu/values` hold, and 2 without it. The other four fail only beside other programs in one shader, as case 5 does. The branch `surface-iris-simple` holds that pass.

A compiler pass changes the shaders of every GPU, since the SPIR-V is made before the player's driver is known. A check of the driver needs one of two things:

- a second set of shaders in every world that has any, which is a second code target in the plan format;
- a pass over the SPIR-V words in the node, in front of `vkCreateShaderModule`, which every player's node then carries.

## Report

Not filed yet.
