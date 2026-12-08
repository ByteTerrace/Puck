// Early-depth opaque mesh fragment stage: identical output to sdf-mesh.frag.hlsl for views/frames with no active
// stamp fade, preview draws, form bands, or view clip volume, enabling hardware Early-Z and Hi-Z rejection even with
// the fragment work counter UAV bound.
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
