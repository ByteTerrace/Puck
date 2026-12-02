// The SDF field probe: evaluates the shipped interpreter (field/sdf-vm.hlsli, the mapCore the bake samples through) over
// the program the host packed into sdfWords, at each case's point, and writes what mapCore returns into one texel of the
// results. SdfFieldDeviceLawTests packs each program with SdfProgram, binds it at the world interface's sdfWords, and
// dispatches the probe once per program, pushing the program's first case and its case count. The probe's own two
// resources sit in the Pass group at bindings the world interface leaves free; its generated pushed index carries the
// case range through the same Vulkan push constant / Direct3D 12 root constant binding.

#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/isa/sdf-world.interface.hlsli"
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/field/sdf-vm.hlsli"

// Each case: the point, and the index of the results texel it writes (as bits).
[[vk::binding(60, 3)]] StructuredBuffer<float4> fieldCases : register(t60, space3);
// Each result: the distance mapCore returns, with every shape's step clamp already applied as the evaluator applies it,
// and the material's bits; the results image is FieldResultsWidth texels wide.
[[vk::binding(61, 3)]] [[vk::image_format("rgba32f")]] RWTexture2D<float4> fieldResults : register(u61, space3);

static const uint FieldResultsWidth = 256u;

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    // The pushed index packs the program's first case in its low 16 bits and its case count in its high 16.
    uint first = (pushedIndex.index & 0xFFFFu);
    uint count = (pushedIndex.index >> 16u);

    if (id.x >= count) {
        return;
    }

    float4 probe = fieldCases[(first + id.x)];
    uint slot = asuint(probe.w);

    sdfProgramLayout = sdfLoadProgramLayout();

    SdfHit hit = mapCore(probe.xyz, SDF_INSTANCE_MASK_ALL, true);

    fieldResults[uint2((slot % FieldResultsWidth), (slot / FieldResultsWidth))] = float4(hit.distance, asfloat(hit.material), 0.0, 0.0);
}
