# DXC's optimizer deletes a waterfall loop's lane test

**What breaks.** A loop that visits the distinct values of a wave's lanes one at a time, where only
the lanes whose value matches the first active lane's leave the loop, compiles to DXIL with the test
removed. Every lane runs the body together, so a sum meant for one value's lanes covers the whole
wave and is credited to the first lane's value. In Puck this put every bin of the views bins pass
into the `no-program` row of `world.counters gpu pass sdf.world$views-bins` on Direct3D 12, while
the Vulkan build of the same source counted each bin in its own row.

**Where.** DXC v1.9.2609 (`libdxcompiler.so: 1.9(5512-01b62ad4)`), the release
`.github/actions/setup-dxc/action.yml` pins, compiling `cs_6_6` at `-O3`. `-O0` keeps the test. The
SPIR-V target at `-O3` keeps it too (`OpGroupNonUniformBroadcastFirst` survives), so only the DXIL
build is affected. Seen on an RTX 4070 under Direct3D 12; the DXIL disassembly shows it on any host.

**Reproduction.** Compile with `dxc -T cs_6_6 -E CSMain -O3 -Fc out.txt`:

```hlsl
RWStructuredBuffer<uint> counts : register(u0);

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    uint key = (id.x % 4u);

    [loop] for (;;) {
        if (WaveReadLaneFirst(key) == key) {
            uint sum = WaveActiveSum(1u);

            if (WaveIsFirstLane()) {
                InterlockedAdd(counts[key], sum);
            }
            break;
        }
    }
}
```

The output holds no `dx.op.waveReadLaneFirst` call: the loop is gone, `WaveActiveSum` runs over every
lane, and the first lane adds the whole wave to its own key. A lane whose test fails spins in a loop
with no side effect, which the optimizer assumes terminates, so it takes the test to be true.

**What Puck does about it.** Such a loop keeps every lane in it and exits on a wave-uniform value: the
least pending value (`WaveActiveMin`), with each lane's own match folded into the wave operations
(`puckCountDetail` in `ShaderWorkCounters`, `sampleScreenSource` in `sdf-environment.hlsli`). Each
iteration retires at least one lane, so the loop is also bounded by `WaveGetLaneCount()` iterations
and ends on any device even if its wave operations misbehave. The
[rendering skill](../../.claude/skills/rendering/SKILL.md#editing-kernels) lists the form as a
driver hazard. The uniform form costs one more wave operation an iteration, so Puck keeps it after an
upstream fix too, and this page goes when the fix ships.

**Report.** Not filed yet. The draft is this page's reproduction, against the release above.
