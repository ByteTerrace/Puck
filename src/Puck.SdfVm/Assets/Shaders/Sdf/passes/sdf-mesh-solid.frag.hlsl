// The mesh pass's early-depth fragment stage: the mesh stage's output (sdf-mesh.frag.hlsl) for a view no fragment of which
// can be discarded, which the recorder decides from what the pass block writes (SdfWorldPassRecorder.SolidMeshes: no
// preview copy, no form band, no fade below opaque, no view clip). With nothing to discard, the depth test runs before the
// stage, so a hidden fragment neither shades nor counts its work, which the fragment work counter's write would otherwise
// forbid the hardware to assume.
#include "../isa/sdf-mesh.interface.hlsli"
#include "../frame/sdf-viewport.hlsli"
#include "../frame/sdf-mesh.hlsli"
#include "../frame/sdf-mesh-raster.hlsli"

[earlydepthstencil]
float4 PSMain(MeshRasterVertex input, uint primitive : SV_PrimitiveID) : SV_Target0 {
    ViewportData view = worldView();
    float3 relative = (input.world - view.position.xyz);

    puckCountFragmentWork(0u, 1u);

    return float4(length(relative), float(input.draw + 1u), float(sdfMeshRasterTriangle(input, primitive)), dot(relative, view.forward.xyz));
}
