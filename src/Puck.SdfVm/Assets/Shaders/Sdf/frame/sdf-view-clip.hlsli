#ifndef FRAME_SDF_VIEW_CLIP_HLSLI
#define FRAME_SDF_VIEW_CLIP_HLSLI

// The view's clip (passGroup.viewClip, SdfViewClip): a volume about the view's centre ray, from the eye to x along the
// forward axis, whose radius is y at the eye and grows by z a unit of depth. The opaque mesh raster discards every surface
// inside it, before the depth test writes, so what stands behind those surfaces is the pixel's nearest and every later
// pass (the surface record, shading, the resolve's receiver check, picking) sees it as the view's own surface. Surfaces
// outside the volume, the floor beside the line of sight among them, draw as usual. A zero depth clips nothing, and the
// test is one uniform branch.
void sdfViewClip(float3 world) {
    float4 clipVolume = passGroup.viewClip;

    [branch] if (clipVolume.x <= 0.0) {
        return;
    }

    ViewportData view = worldView();
    float3 relative = (world - view.position.xyz);
    float depth = dot(relative, view.forward.xyz);
    float radius = max((clipVolume.y + (clipVolume.z * depth)), 0.0);
    float off = (dot(relative, relative) - (depth * depth));

    clip(((depth > 0.0) && (depth < clipVolume.x) && (off < (radius * radius))) ? -1.0 : 1.0);
}

#endif
