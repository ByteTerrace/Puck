// The hit record, the point transforms, the per-invocation map channels and the fold planes' axes.
#ifndef FIELD_SDF_POINT_HLSLI
#define FIELD_SDF_POINT_HLSLI

// round() selects the even index on a half-cell tie. The reciprocal and multiply together can move a quotient
// by at most two ulps around that tie, where division recovers the same choice as rounding p / spacing.
precise float sdfLimitedRepeatIndex(float p, float spacing, float inverseSpacing, float start, float stop) {
    precise float quotient = p * inverseSpacing;
    float guard = max(1.0, abs(quotient)) * 2.384185791015625e-7;
    if (inverseSpacing < 1.175494351e-38 ||
        ((quotient > start - 1.0) && (quotient < stop + 1.0) &&
            (abs(frac(quotient) - 0.5) <= guard))) {
        quotient = p / spacing;
    }
    return clamp(round(quotient), start, stop);
}
// The winning candidate's instance and dynamic frame travel with its material.
// The gradient walk (SDF_FIELD_DUAL) carries the field's gradient at the sample beside its distance.
struct SdfHit {
    float distance;
    int material;
    int instanceIndex;
    int frameSlot;
#ifdef SDF_FIELD_DUAL
    float3 gradient;
#endif
};

SdfHit sdfIsaErrorHit() {
    SdfHit result;
    result.distance = 0.0;
#ifdef SDF_FIELD_DUAL
    result.gradient = float3(0.0, 0.0, 0.0);
#endif
    result.material = SDF_ISA_ERROR_MATERIAL;
    result.instanceIndex = -1;
    result.frameSlot = SDF_TRANSFORM_SLOT_NONE;
    return result;
}

#include "sdf-quaternion.hlsli"
#include "Shared/component.hlsli"

float2 sdfSinCos(float angle) {
    float sine, cosine;
    sincos(angle, sine, cosine);
    return float2(sine, cosine);
}

#ifdef SDF_DYNAMIC_TRANSFORMS
float3 sdfPointInSlot(float3 positionToTransform, uint slot) {
    float4 position = sdfDynamicTransformRow(3u * slot);
    float4 orientation = sdfDynamicTransformRow(3u * slot + 1u);
    return rotatePointByInverseQuaternion(positionToTransform - position.xyz, orientation);
}
#endif

// A sample's last dynamic root. The generic walk, rigid leaves and compiled parts all ask for the
// same world point in a slot before applying any shape-local transforms.
struct SdfDynamicRoot {
    int slot;
    float3 localPosition;
};

#ifdef SDF_DYNAMIC_TRANSFORMS
float3 sdfWorldPointInSlot(float3 world, uint slot, inout SdfDynamicRoot root) {
#ifdef SDF_BAKE_VALUE
    return sdfPointInSlot(world, slot);
#else
    if ((int)slot != root.slot) {
        root.slot = (int)slot;
        root.localPosition = sdfPointInSlot(world, slot);
    }
    return root.localPosition;
#endif
}
#endif

// The two axes of the plane a RotatePlane's Shape lane or a WallpaperFold's Blend lane names, which their formulas
// (sdfRotatePlanePoint, sdfWallpaperFoldPoint) read: u is Y in the YZ plane and X otherwise, v is Y in the XY plane and
// Z otherwise (SdfFieldEvaluator.PlaneAxes).
uint sdfPlaneU(uint plane) {
    return ((plane == SDF_PLANE_YZ) ? SDF_AXIS_Y : SDF_AXIS_X);
}
uint sdfPlaneV(uint plane) {
    return ((plane == SDF_PLANE_XY) ? SDF_AXIS_Y : SDF_AXIS_Z);
}
// The fold plane (u, v) a RepeatPolar's Shape lane (an SDF_AXIS_*) names, which its formula (sdfRepeatPolarPoint) folds:
// (Y, Z) about X, (X, Y) about Z, (X, Z) about Y (SdfFieldEvaluator.PolarAxes).
uint sdfPolarU(uint axis) {
    return ((axis == SDF_AXIS_X) ? SDF_AXIS_Y : SDF_AXIS_X);
}
uint sdfPolarV(uint axis) {
    return ((axis == SDF_AXIS_Z) ? SDF_AXIS_Y : SDF_AXIS_Z);
}

// GLSL-style FLOOR modulo. HLSL's fmod truncates toward zero, so it disagrees with GLSL's mod for negative operands,
// where a sector index taken by a trunc-mod would mis-fold (sdfStar2D's sectors).
float sdfFloorMod(float x, float y) {
    return (x - (y * floor(x / y)));
}

// The farthest fold-plane coordinate SDF_OP_WALLPAPER_FOLD's hex lattice reads, per axis (Puck.SignedDistance's
// SdfFieldFormulas.WallpaperHexPoint). SYNC with SdfWallpaperFold.MaximumHexCoordinate, which derives it: with a
// reciprocal of at most 1e18 the axial sums stay under float's finite range for every point within it, so a point
// beyond it folds as the point on this bound, per axis.
#define SDF_WALLPAPER_HEX_COORDINATE_MAX 1.0e19

#endif
